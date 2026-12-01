using System.Text;

namespace MosaicLiveGenerator.Composition;

internal static class FilterGraphBuilder
{
    public static string BuildSourceChain(
        int inputIndex,
        int slotW,
        int slotH,
        int frameRate,
        TileFit fit,
        string backgroundColor,
        string? label,
        int labelFontSize,
        string? labelFontFile = null,
        bool cudaFrames = false)
    {
        var sb = new StringBuilder();
        sb.Append('[').Append(inputIndex).Append(":v]");
        sb.Append("setpts=PTS-STARTPTS,");
        sb.Append("fps=").Append(frameRate).Append(',');

        if (cudaFrames)
            AppendCudaScale(sb, slotW, slotH, fit, backgroundColor);
        else
            AppendCpuScale(sb, slotW, slotH, fit, backgroundColor);

        if (!string.IsNullOrEmpty(label))
        {
            var escapedLabel = label!.Replace(@"\", @"\\").Replace("'", @"\'");
            sb.Append(",drawtext=");
            if (!string.IsNullOrEmpty(labelFontFile))
            {
                sb.Append("fontfile='").Append(EscapeFilterPath(labelFontFile!)).Append("':");
            }
            sb.Append("text='").Append(escapedLabel).Append('\'')
              .Append(":x=10:y=10:fontsize=").Append(labelFontSize)
              .Append(":fontcolor=white:box=1:boxcolor=black@0.5");
        }

        sb.Append("[v").Append(inputIndex).Append(']');
        return sb.ToString();
    }

    private static void AppendCpuScale(StringBuilder sb, int slotW, int slotH, TileFit fit, string backgroundColor)
    {
        switch (fit)
        {
            case TileFit.Letterbox:
                sb.Append("scale=").Append(slotW).Append(':').Append(slotH)
                  .Append(":force_original_aspect_ratio=decrease,");
                sb.Append("pad=").Append(slotW).Append(':').Append(slotH)
                  .Append(":(ow-iw)/2:(oh-ih)/2:color=").Append(backgroundColor);
                break;
            case TileFit.Crop:
                sb.Append("scale=").Append(slotW).Append(':').Append(slotH)
                  .Append(":force_original_aspect_ratio=increase,");
                sb.Append("crop=").Append(slotW).Append(':').Append(slotH);
                break;
            case TileFit.Stretch:
                sb.Append("scale=").Append(slotW).Append(':').Append(slotH);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fit));
        }
    }

    /// <summary>
    /// GPU path for CUDA (NVDEC) frames: resize to tile size with scale_cuda, then download only
    /// the small tile to system memory. Downloading full 1080p frames instead costs more PCIe/copy
    /// time than GPU decoding saves when there are many high-rate inputs.
    /// Aspect fitting uses iw/ih expressions rather than scale_cuda's force_original_aspect_ratio,
    /// which older ffmpeg builds lack. NV12 needs even dimensions, so GPU sizes are kept even and
    /// any odd remainder is fixed on the (tiny) CPU tile.
    /// </summary>
    private static void AppendCudaScale(StringBuilder sb, int slotW, int slotH, TileFit fit, string backgroundColor)
    {
        var evenW = slotW & ~1;
        var evenH = slotH & ~1;
        switch (fit)
        {
            case TileFit.Letterbox:
            {
                // largest even size fitting inside the slot, then pad on CPU
                var s = $"min({evenW}/iw,{evenH}/ih)"; // quoted below, so the comma needs no escape
                sb.Append("scale_cuda=w='trunc(iw*").Append(s).Append("/2)*2'")
                  .Append(":h='trunc(ih*").Append(s).Append("/2)*2'")
                  .Append(",hwdownload,format=nv12,");
                sb.Append("pad=").Append(slotW).Append(':').Append(slotH)
                  .Append(":(ow-iw)/2:(oh-ih)/2:color=").Append(backgroundColor);
                break;
            }
            case TileFit.Crop:
            {
                // smallest even size covering the slot, then crop on CPU
                var s = $"max({slotW}/iw,{slotH}/ih)";
                sb.Append("scale_cuda=w='trunc((iw*").Append(s).Append("+1)/2)*2'")
                  .Append(":h='trunc((ih*").Append(s).Append("+1)/2)*2'")
                  .Append(",hwdownload,format=nv12,");
                sb.Append("crop=").Append(slotW).Append(':').Append(slotH);
                break;
            }
            case TileFit.Stretch:
                sb.Append("scale_cuda=").Append(evenW).Append(':').Append(evenH)
                  .Append(",hwdownload,format=nv12");
                if (evenW != slotW || evenH != slotH)
                    sb.Append(",scale=").Append(slotW).Append(':').Append(slotH);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fit));
        }
    }

    public static string BuildFullGraph(
        IReadOnlyList<SourcePlacement> sources,
        int canvasW,
        int canvasH,
        int frameRate,
        LayoutOptions layoutChrome,
        bool cudaFrames = false)
    {
        if (sources.Count == 0)
            throw new ArgumentException("at least one source required", nameof(sources));

        var sb = new StringBuilder();

        // Per-source chains
        foreach (var s in sources)
        {
            var chain = BuildSourceChain(
                s.InputIndex, s.Rect.Width, s.Rect.Height,
                frameRate, s.Fit,
                layoutChrome.BackgroundColor,
                layoutChrome.ShowLabels ? s.label : null,
                layoutChrome.LabelFontSize,
                layoutChrome.LabelFontFile,
                cudaFrames);
            sb.Append(chain).Append(';');
        }

        // Background canvas
        sb.Append("color=c=").Append(layoutChrome.BackgroundColor)
          .Append(":s=").Append(canvasW).Append('x').Append(canvasH)
          .Append(":r=").Append(frameRate).Append("[bg]");

        // Overlay chain
        var prev = "bg";
        for (var i = 0; i < sources.Count; i++)
        {
            var s = sources[i];
            var isLast = i == sources.Count - 1 && layoutChrome.BorderPx == 0;
            var next = isLast ? "out" : $"c{i}";
            sb.Append(';')
              .Append('[').Append(prev).Append(']')
              .Append("[v").Append(s.InputIndex).Append(']')
              .Append("overlay=x=").Append(s.Rect.X)
              .Append(":y=").Append(s.Rect.Y)
              .Append(":shortest=0:eof_action=pass")
              .Append('[').Append(next).Append(']');
            prev = next;
        }

        // Borders: chain drawbox per source rect, ending in [out]
        if (layoutChrome.BorderPx > 0)
        {
            for (var i = 0; i < sources.Count; i++)
            {
                var s = sources[i];
                var isLast = i == sources.Count - 1;
                var next = isLast ? "out" : $"b{i}";
                sb.Append(';')
                  .Append('[').Append(prev).Append(']')
                  .Append("drawbox=x=").Append(s.Rect.X)
                  .Append(":y=").Append(s.Rect.Y)
                  .Append(":w=").Append(s.Rect.Width)
                  .Append(":h=").Append(s.Rect.Height)
                  .Append(":color=").Append(layoutChrome.BorderColor)
                  .Append(":t=").Append(layoutChrome.BorderPx)
                  .Append('[').Append(next).Append(']');
                prev = next;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Escape a Windows/Unix path for inclusion inside an ffmpeg filter argument.
    /// Backslashes become forward slashes (ffmpeg accepts either on Windows), and
    /// colons get escaped so they aren't read as filter-argument separators.
    /// </summary>
    private static string EscapeFilterPath(string path) =>
        path.Replace('\\', '/').Replace(":", @"\:");
}

internal sealed record SourcePlacement(int InputIndex, PixelRect Rect, TileFit Fit, string? label);
