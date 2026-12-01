namespace MosaicLiveGenerator;

/// <param name="BinaryPath">Explicit ffmpeg binary path; PATH lookup when null.</param>
/// <param name="LogStderr">Forward ffmpeg stderr lines to the logger.</param>
/// <param name="StartupTimeout">Max wait for the first encoded frame; zero = default 10 s.</param>
/// <param name="DecoderThreads">
/// Threads per input decoder (software decode only). Frame threading adds about
/// (DecoderThreads - 1) frames of fixed decode latency but is needed for high-rate inputs
/// (e.g. several 1080p60 feeds) to keep up in real time. 1 = single-threaded, lowest latency.
/// 0 = let ffmpeg pick (one per core; can add a lot of latency on many-core machines).
/// </param>
/// <param name="HardwareDecode">
/// Opt-in. When <see cref="OutputOptions.HwAccel"/> is not <see cref="HwAccel.None"/>, also decode
/// inputs on the GPU (Nvidia: CUDA/NVDEC; Intel: first working hwaccel, falling back to software).
/// Decoded frames are copied back to system memory at full input resolution for the CPU filter
/// graph; with many high-rate inputs that copy can cost more than software decoding saves
/// (measured on an integrated GPU: 6x 1080p60 went from 3.3x to 1.2x real time). Enable it only
/// if ffmpeg's reported speed= improves on your hardware.
/// </param>
/// <param name="UdpFifoSize">
/// Receive buffer per UDP/MPEG-TS input, in 188-byte packets (ffmpeg <c>fifo_size</c>).
/// Default 1,000,000 (~188 MB): absorbs bursts, but if ffmpeg falls behind real time, the
/// backlog (and so latency) can grow a long way before packets are dropped. Smaller values
/// put a ceiling on that latency at the cost of corrupted frames when overrun.
/// Roughly: packets = bitrate_bps / 1504 * seconds (e.g. 8 Mbps, 1 s => ~5,300).
/// </param>
/// <param name="ExtraHwFrames">
/// Extra GPU decode surfaces per input for the NVIDIA hardware-decode path
/// (<c>-extra_hw_frames</c>). Raise if ffmpeg reports "No decoder surfaces left".
/// </param>
public sealed record FfmpegOptions(
    string? BinaryPath = null,
    bool LogStderr = true,
    TimeSpan StartupTimeout = default,
    int DecoderThreads = 4,
    bool HardwareDecode = false,
    int UdpFifoSize = 1_000_000,
    int ExtraHwFrames = 4);
