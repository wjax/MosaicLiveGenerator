<#
.SYNOPSIS
    Measure how fast this machine can compose an N-input mosaic, for each decode strategy.

.DESCRIPTION
    Generates a single-slice H.264 test clip (like most cameras send) and feeds it N times
    into the same filter graph MosaicLiveGenerator builds, as fast as possible (no -re).
    Reports ffmpeg's speed= for each variant. A live mosaic needs speed >= 1.0x, and you want
    headroom (>= 1.5x) because the real process also does network I/O and labels.
    If a live session runs below 1.0x, the backlog builds up in the UDP buffers and latency
    grows without bound.

    Variants:
      old-lowdelay  : software decode with -flags low_delay (the original setting)
      sw-threads    : software decode, -threads 4                 (FfmpegOptions default)
      cuda-download : NVDEC, full frames copied to RAM, CPU scale (for comparison only)
      cuda-scale    : NVDEC + scale_cuda, only tiles copied to RAM (HardwareDecode=true + Nvidia)

.EXAMPLE
    .\scripts\bench-decode.ps1 -Ffmpeg .\lib\ffmpeg.exe
.EXAMPLE
    .\scripts\bench-decode.ps1 -Inputs 6 -InputFps 60 -OutputFps 30
#>
param(
    [string]$Ffmpeg = "ffmpeg",
    [int]$Inputs = 6,
    [int]$InputFps = 60,
    [int]$OutputFps = 30,
    [int]$Seconds = 20,
    [int]$Rows = 2,
    [int]$Cols = 3,
    [string]$Encoder = "h264_nvenc"   # or libx264
)

$ErrorActionPreference = "Stop"
$work = Join-Path ([IO.Path]::GetTempPath()) "mosaic-bench"
New-Item -ItemType Directory -Force -Path $work | Out-Null
$clip = Join-Path $work "in-1080p$InputFps.ts"

& $Ffmpeg -hide_banner -version | Select-Object -First 1

if (-not (Test-Path $clip)) {
    Write-Host "Generating test clip $clip ..."
    & $Ffmpeg -hide_banner -loglevel error -y -f lavfi -i "testsrc2=s=1920x1080:r=$InputFps" -t $Seconds `
        -c:v libx264 -preset veryfast -x264-params "sliced-threads=0:slices=1" -bf 0 -b:v 8M -g $InputFps `
        -f mpegts $clip
    if ($LASTEXITCODE -ne 0) { throw "Could not generate test clip (needs libx264 in this ffmpeg build)." }
}

$tileW = [int](1920 / $Cols); $tileH = [int](1080 / $Rows)
$evenW = $tileW - ($tileW % 2); $evenH = $tileH - ($tileH % 2)

function Build-Graph([bool]$cuda) {
    $parts = @()
    for ($i = 0; $i -lt $Inputs; $i++) {
        if ($cuda) {
            $s = "min($evenW/iw,$evenH/ih)"
            $scale = "scale_cuda=w='trunc(iw*$s/2)*2':h='trunc(ih*$s/2)*2',hwdownload,format=nv12"
        } else {
            $scale = "scale=${tileW}:${tileH}:force_original_aspect_ratio=decrease"
        }
        $parts += "[${i}:v]setpts=PTS-STARTPTS,fps=$OutputFps,$scale,pad=${tileW}:${tileH}:(ow-iw)/2:(oh-ih)/2:color=black[v$i]"
    }
    $g = ($parts -join ";") + ";color=c=black:s=1920x1080:r=$OutputFps[bg]"
    $prev = "bg"
    for ($i = 0; $i -lt $Inputs; $i++) {
        $x = ($i % $Cols) * $tileW; $y = [math]::Floor($i / $Cols) * $tileH
        $next = if ($i -eq $Inputs - 1) { "out" } else { "c$i" }
        $g += ";[$prev][v$i]overlay=x=${x}:y=${y}:shortest=0:eof_action=pass[$next]"
        $prev = $next
    }
    return $g
}

function Run-Variant([string]$name, [string[]]$inputOpts, [bool]$cudaGraph) {
    $ffArgs = @("-hide_banner", "-nostdin")
    for ($i = 0; $i -lt $Inputs; $i++) {
        $ffArgs += @("-fflags", "nobuffer+genpts") + $inputOpts + @("-probesize", "32", "-analyzeduration", "0", "-i", $clip)
    }
    $ffArgs += @("-filter_complex", (Build-Graph $cudaGraph), "-map", "[out]", "-c:v", $Encoder)
    if ($Encoder -eq "h264_nvenc") { $ffArgs += @("-preset", "p1", "-tune", "ll", "-rc", "cbr", "-b:v", "6000k", "-bf", "0", "-zerolatency", "1") }
    else { $ffArgs += @("-preset", "ultrafast", "-tune", "zerolatency", "-pix_fmt", "yuv420p") }
    $ffArgs += @("-r", "$OutputFps", "-f", "null", "-")

    $out = (& $Ffmpeg @args 2>&1 | ForEach-Object { "$_" }) -join "`n"
    $m = [regex]::Matches($out, "speed=\s*([0-9.]+)x")
    if ($LASTEXITCODE -ne 0 -or $m.Count -eq 0) {
        $err = ($out -split "`n" | Where-Object { $_ -match "rror|fail|No such|not found" } | Select-Object -Last 2) -join " | "
        "{0,-14} FAILED  {1}" -f $name, $err
    } else {
        $speed = [double]$m[$m.Count - 1].Groups[1].Value
        $verdict = if ($speed -ge 1.5) { "OK" } elseif ($speed -ge 1.0) { "tight" } else { "FALLS BEHIND (latency drift)" }
        "{0,-14} speed={1,5:N2}x  {2}" -f $name, $speed, $verdict
    }
}

Write-Host "`n$Inputs x 1080p$InputFps -> 1920x1080@$OutputFps, ${Rows}x$Cols grid, encoder $Encoder`n"
Run-Variant "old-lowdelay"  @("-flags", "low_delay") $false
Run-Variant "sw-threads"    @("-threads", "4") $false
Run-Variant "cuda-download" @("-threads", "4", "-hwaccel", "cuda") $false
Run-Variant "cuda-scale"    @("-threads", "4", "-hwaccel", "cuda", "-hwaccel_output_format", "cuda", "-extra_hw_frames", "4") $true
