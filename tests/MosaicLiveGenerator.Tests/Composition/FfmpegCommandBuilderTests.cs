using MosaicLiveGenerator.Composition;
using Xunit;

namespace MosaicLiveGenerator.Tests.Composition;

public class FfmpegCommandBuilderTests
{
    [Fact]
    public void TwoSourceMosaic_ProducesExpectedArgSkeleton()
    {
        var sources = new[] {
            new VideoSource("cam1", new Uri("udp://127.0.0.1:5001"), SourceProtocol.MpegTsUdp),
            new VideoSource("cam2", new Uri("udp://127.0.0.1:5002"), SourceProtocol.MpegTsUdp),
        };
        var options = new MosaicSessionOptions(
            Sources: sources,
            Layout: Layout.Grid(1, 2),
            Output: new OutputOptions(new Uri("udp://127.0.0.1:6000")));

        var (args, _) = FfmpegCommandBuilder.Build(options, sdpDirectory: "/tmp/none");

        // -y for overwrite, -hide_banner first
        Assert.Equal("-hide_banner", args[0]);
        Assert.Equal("-y", args[1]);

        // input args appear twice (one per source)
        Assert.Equal(2, args.Count(a => a == "-fflags"));

        // filter_complex appears once
        Assert.Equal(1, args.Count(a => a == "-filter_complex"));

        // map [out]:v
        var mapIdx = args.IndexOf("-map");
        Assert.Equal("[out]", args[mapIdx + 1]);

        // ends with the output URI
        Assert.EndsWith("?pkt_size=1316", args[args.Count - 1]);
    }

    [Fact]
    public void OneSource_RtpInputAndUdpOutput_HasSdpInputAndMuxdelay()
    {
        var sources = new[] {
            new VideoSource("rtp1", new Uri("rtp://127.0.0.1:5004"), SourceProtocol.RtpH264),
        };
        var options = new MosaicSessionOptions(
            Sources: sources,
            Layout: Layout.Custom(new[] { new NormRect(0, 0, 1, 1) }),
            Output: new OutputOptions(new Uri("udp://127.0.0.1:6000")));

        var (args, _) = FfmpegCommandBuilder.Build(options, sdpDirectory: "/tmp/session-x");

        Assert.Contains("file,udp,rtp,crypto", args);
        Assert.Contains("/tmp/session-x/src-0.sdp", args[args.IndexOf("-i") + 1]);
        Assert.Contains("-muxdelay", args);
    }

    [Fact]
    public void Build_ReturnsRectsForCallerToLog()
    {
        var sources = new[] {
            new VideoSource("a", new Uri("udp://127.0.0.1:5001"), SourceProtocol.MpegTsUdp),
            new VideoSource("b", new Uri("udp://127.0.0.1:5002"), SourceProtocol.MpegTsUdp),
        };
        var options = new MosaicSessionOptions(
            Sources: sources,
            Layout: Layout.Grid(1, 2),
            Output: new OutputOptions(new Uri("udp://127.0.0.1:6000")));

        var (_, placements) = FfmpegCommandBuilder.Build(options, "/tmp");

        Assert.Equal(2, placements.Count);
        Assert.Equal(0, placements[0].Rect.X);
        Assert.Equal(960, placements[1].Rect.X); // 1920/2
    }

    private static MosaicSessionOptions TwoSources(HwAccel hw, FfmpegOptions? ffmpeg = null) => new(
        Sources: new[] {
            new VideoSource("a", new Uri("udp://127.0.0.1:5001"), SourceProtocol.MpegTsUdp),
            new VideoSource("b", new Uri("udp://127.0.0.1:5002"), SourceProtocol.MpegTsUdp),
        },
        Layout: Layout.Grid(1, 2),
        Output: new OutputOptions(new Uri("udp://127.0.0.1:6000"), HwAccel: hw),
        Ffmpeg: ffmpeg);

    [Fact]
    public void NvidiaOutput_HardwareDecodeOptIn_DecodesEveryInputWithCuda()
    {
        var (args, _) = FfmpegCommandBuilder.Build(
            TwoSources(HwAccel.Nvidia, new FfmpegOptions(HardwareDecode: true)), "/tmp");

        Assert.Equal(2, args.Count(a => a == "-hwaccel"));
        Assert.Equal(2, args.Count(a => a == "-hwaccel_output_format"));
        Assert.Equal(4, args.Count(a => a == "cuda")); // -hwaccel cuda + -hwaccel_output_format cuda, per input
        // all -hwaccel flags are input options: they precede the filter graph
        Assert.True(args.ToList().LastIndexOf("-hwaccel") < args.ToList().IndexOf("-filter_complex"));
        var graph = args[args.ToList().IndexOf("-filter_complex") + 1];
        Assert.Contains("scale_cuda=", graph);
    }

    [Fact]
    public void IntelOutput_HardwareDecode_UsesCpuGraph()
    {
        var (args, _) = FfmpegCommandBuilder.Build(
            TwoSources(HwAccel.Intel, new FfmpegOptions(HardwareDecode: true)), "/tmp");

        var graph = args[args.ToList().IndexOf("-filter_complex") + 1];
        Assert.DoesNotContain("scale_cuda", graph);
        Assert.Contains("auto", args);
    }

    [Fact]
    public void HardwareDecodeOffByDefault_KeepsSoftwareDecode()
    {
        var (args, _) = FfmpegCommandBuilder.Build(TwoSources(HwAccel.Nvidia), "/tmp");

        Assert.DoesNotContain("-hwaccel", args);
        Assert.Contains("h264_nvenc", args); // encode still on GPU
        Assert.DoesNotContain("scale_cuda", args[args.ToList().IndexOf("-filter_complex") + 1]);
    }

    [Fact]
    public void SoftwareOutput_NoHwaccel_DefaultDecoderThreads()
    {
        var (args, _) = FfmpegCommandBuilder.Build(TwoSources(HwAccel.None), "/tmp");

        Assert.DoesNotContain("-hwaccel", args);
        var list = args.ToList();
        var t = list.IndexOf("-threads");
        Assert.Equal("4", list[t + 1]);
    }

    [Fact]
    public void DecoderThreads_FromFfmpegOptions()
    {
        var (args, _) = FfmpegCommandBuilder.Build(
            TwoSources(HwAccel.None, new FfmpegOptions(DecoderThreads: 2)), "/tmp");

        var list = args.ToList();
        Assert.Equal(2, list.Select((a, i) => (a, i)).Count(x => x.a == "-threads" && list[x.i + 1] == "2"));
    }

    [Fact]
    public void FfmpegOptions_FifoAndHwFrames_ReachEveryInput()
    {
        var (args, _) = FfmpegCommandBuilder.Build(
            TwoSources(HwAccel.Nvidia, new FfmpegOptions(HardwareDecode: true, UdpFifoSize: 5300, ExtraHwFrames: 8)), "/tmp");

        Assert.Equal(2, args.Count(a => a.Contains("fifo_size=5300&")));
        var list = args.ToList();
        Assert.Equal(2, list.Select((a, i) => (a, i)).Count(x => x.a == "-extra_hw_frames" && list[x.i + 1] == "8"));
    }
}
