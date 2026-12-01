namespace MosaicLiveGenerator.Sources;

internal static class InputArgBuilder
{
    public const int DefaultDecoderThreads = 4;
    public const int DefaultUdpFifoSize = 1_000_000;
    public const int DefaultExtraHwFrames = 4;

    /// <param name="source">The source to build input options for.</param>
    /// <param name="index">Input index, used to name the generated SDP file.</param>
    /// <param name="sdpDirectory">Directory holding generated SDP files for RTP inputs.</param>
    /// <param name="hwAccel">
    /// Hardware decode backend, or <see cref="HwAccel.None"/> for software decode.
    /// </param>
    /// <param name="decoderThreads">Per-input decoder thread count; 0 = ffmpeg default.</param>
    /// <param name="udpFifoSize">UDP receive fifo, in 188-byte packets.</param>
    /// <param name="extraHwFrames">Extra GPU decode surfaces (NVIDIA path only).</param>
    public static IReadOnlyList<string> Build(
        VideoSource source,
        int index,
        string sdpDirectory,
        HwAccel hwAccel = HwAccel.None,
        int decoderThreads = DefaultDecoderThreads,
        int udpFifoSize = DefaultUdpFifoSize,
        int extraHwFrames = DefaultExtraHwFrames)
    {
        // NOTE: no "-flags low_delay" here. On the decoder it disables H.264 frame
        // threading, so single-slice streams decode on one core. With several high-rate
        // inputs (e.g. 6x 1080p60) that cannot keep up in real time, the backlog piles up
        // in the UDP fifo, and latency grows without bound. A capped thread count trades a
        // small, fixed decode delay for enough throughput.
        var args = new List<string>
        {
            "-fflags", "nobuffer+genpts",
            "-probesize", "32",
            "-analyzeduration", "0",
            "-threads", decoderThreads.ToString(),
        };

        switch (hwAccel)
        {
            case HwAccel.None:
                break;
            case HwAccel.Nvidia:
                // NVDEC. NVENC already requires a CUDA device, so this cannot fail where encode works.
                // Frames stay in GPU memory (cuda); the filter graph resizes them with scale_cuda
                // and downloads only the tile. Extra surfaces cover frames held by fps/scale_cuda.
                args.Add("-hwaccel");
                args.Add("cuda");
                args.Add("-hwaccel_output_format");
                args.Add("cuda");
                args.Add("-extra_hw_frames");
                args.Add(extraHwFrames.ToString());
                break;
            case HwAccel.Intel:
                // "auto" picks the first working backend (DXVA2/D3D11VA on Windows, VAAPI on Linux)
                // and falls back to software decode instead of failing like an explicit choice would.
                args.Add("-hwaccel");
                args.Add("auto");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(hwAccel), $"Unknown HwAccel {hwAccel}.");
        }
        // Intel: no -hwaccel_output_format, so decoded frames are copied back to system memory
        // and the CPU filter graph (scale/pad/overlay/drawtext) works unchanged.

        switch (source.Protocol)
        {
            case SourceProtocol.MpegTsUdp:
                args.Add("-i");
                args.Add(BuildUdpUri(source.Uri, udpFifoSize));
                break;
            case SourceProtocol.RtpH264:
                args.Add("-protocol_whitelist");
                args.Add("file,udp,rtp,crypto");
                args.Add("-i");
                args.Add(Path.Combine(sdpDirectory, $"src-{index}.sdp").Replace('\\', '/'));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(source));
        }

        return args;
    }

    private static string BuildUdpUri(Uri uri, int fifoSize)
    {
        // Append low-latency query params + reuse=1 (SO_REUSEADDR) so the mosaic
        // can recover from orphan binders, and so multicast inputs can be shared
        // with other listeners (ffplay, recorders, additional mosaics, etc.).
        var baseUri = $"udp://{uri.Host}:{uri.Port}";
        return baseUri + $"?fifo_size={fifoSize}&overrun_nonfatal=1&reconnect=1&reconnect_streamed=1&reconnect_delay_max=2&reuse=1";
    }
}
