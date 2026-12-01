using MosaicLiveGenerator.Sources;
using Xunit;

namespace MosaicLiveGenerator.Tests.Sources;

public class InputArgBuilderTests
{
    [Fact]
    public void UdpMpegTs_EmitsLowLatencyAndReconnectFlags()
    {
        var src = new VideoSource("cam1", new Uri("udp://239.0.0.1:5004"), SourceProtocol.MpegTsUdp);

        var args = InputArgBuilder.Build(src, index: 0, sdpDirectory: "/tmp");

        Assert.Equal(
            new[]
            {
                "-fflags", "nobuffer+genpts",
                "-probesize", "32",
                "-analyzeduration", "0",
                "-threads", "4",
                "-i", "udp://239.0.0.1:5004?fifo_size=1000000&overrun_nonfatal=1&reconnect=1&reconnect_streamed=1&reconnect_delay_max=2&reuse=1"
            },
            args);
    }

    [Fact]
    public void RtpH264_ReferencesSdpFileAndWhitelistsProtocols()
    {
        var src = new VideoSource("rtp1", new Uri("rtp://127.0.0.1:5004"), SourceProtocol.RtpH264);

        var args = InputArgBuilder.Build(src, index: 3, sdpDirectory: "/tmp/session-abc");

        Assert.Contains("-protocol_whitelist", args);
        Assert.Contains("file,udp,rtp,crypto", args);
        Assert.Contains("/tmp/session-abc/src-3.sdp", args[args.Count - 1]);
        Assert.Equal("-i", args[args.Count - 2]);
    }

    [Fact]
    public void InputArgs_AlwaysStartWithLowLatencyBlock()
    {
        var src = new VideoSource("x", new Uri("udp://127.0.0.1:1234"), SourceProtocol.MpegTsUdp);
        var args = InputArgBuilder.Build(src, 0, "/tmp");

        Assert.Equal("-fflags", args[0]);
        Assert.Equal("nobuffer+genpts", args[1]);
    }

    [Fact]
    public void InputArgs_DoNotSetDecoderLowDelay()
    {
        // -flags low_delay on an input disables H.264 frame threading, which makes
        // high-rate inputs (6x 1080p60) fall behind real time and accumulate latency.
        var src = new VideoSource("x", new Uri("udp://127.0.0.1:1234"), SourceProtocol.MpegTsUdp);
        var args = InputArgBuilder.Build(src, 0, "/tmp");

        Assert.DoesNotContain("low_delay", args);
        Assert.DoesNotContain("-flags", args);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(8)]
    public void DecoderThreads_EmittedBeforeInput(int threads)
    {
        var src = new VideoSource("x", new Uri("udp://127.0.0.1:1234"), SourceProtocol.MpegTsUdp);
        var args = InputArgBuilder.Build(src, 0, "/tmp", decoderThreads: threads);

        var t = args.ToList().IndexOf("-threads");
        Assert.True(t >= 0);
        Assert.Equal(threads.ToString(), args[t + 1]);
        Assert.True(t < args.ToList().IndexOf("-i"));
    }

    [Theory]
    [InlineData(HwAccel.Nvidia, "cuda")]
    [InlineData(HwAccel.Intel, "auto")]
    public void HwAccel_EmitsHwaccelBeforeInput(HwAccel hw, string expected)
    {
        var src = new VideoSource("x", new Uri("udp://127.0.0.1:1234"), SourceProtocol.MpegTsUdp);
        var args = InputArgBuilder.Build(src, 0, "/tmp", hw).ToList();

        var h = args.IndexOf("-hwaccel");
        Assert.True(h >= 0);
        Assert.Equal(expected, args[h + 1]);
        Assert.True(h < args.IndexOf("-i"));
    }

    [Fact]
    public void Nvidia_KeepsFramesOnGpu()
    {
        var src = new VideoSource("x", new Uri("udp://127.0.0.1:1234"), SourceProtocol.MpegTsUdp);
        var args = InputArgBuilder.Build(src, 0, "/tmp", HwAccel.Nvidia).ToList();

        var f = args.IndexOf("-hwaccel_output_format");
        Assert.Equal("cuda", args[f + 1]);
        Assert.Contains("-extra_hw_frames", args);
        Assert.True(f < args.IndexOf("-i"));
    }

    [Fact]
    public void Intel_DownloadsFramesForCpuGraph()
    {
        var src = new VideoSource("x", new Uri("udp://127.0.0.1:1234"), SourceProtocol.MpegTsUdp);
        var args = InputArgBuilder.Build(src, 0, "/tmp", HwAccel.Intel);

        Assert.DoesNotContain("-hwaccel_output_format", args);
    }

    [Fact]
    public void HwAccel_AppliesToRtpInputsToo()
    {
        var src = new VideoSource("r", new Uri("rtp://127.0.0.1:5004"), SourceProtocol.RtpH264);
        var args = InputArgBuilder.Build(src, 0, "/tmp", HwAccel.Nvidia).ToList();

        Assert.True(args.IndexOf("-hwaccel") < args.IndexOf("-i"));
    }

    [Fact]
    public void NoHwAccel_EmitsNoHwaccelFlag()
    {
        var src = new VideoSource("x", new Uri("udp://127.0.0.1:1234"), SourceProtocol.MpegTsUdp);
        var args = InputArgBuilder.Build(src, 0, "/tmp", HwAccel.None);

        Assert.DoesNotContain("-hwaccel", args);
    }

    [Fact]
    public void UdpFifoSize_IsConfigurable()
    {
        var src = new VideoSource("x", new Uri("udp://127.0.0.1:1234"), SourceProtocol.MpegTsUdp);
        var args = InputArgBuilder.Build(src, 0, "/tmp", udpFifoSize: 5300);

        Assert.StartsWith("udp://127.0.0.1:1234?fifo_size=5300&", args[args.Count - 1]);
    }

    [Fact]
    public void ExtraHwFrames_IsConfigurable()
    {
        var src = new VideoSource("x", new Uri("udp://127.0.0.1:1234"), SourceProtocol.MpegTsUdp);
        var args = InputArgBuilder.Build(src, 0, "/tmp", HwAccel.Nvidia, extraHwFrames: 12).ToList();

        Assert.Equal("12", args[args.IndexOf("-extra_hw_frames") + 1]);
    }
}
