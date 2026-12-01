# Frame-coded test videos for the MOM-F-001 frame check (owner: John Redcorn).
# Brightness = 16 + 3 * (frame mod 72). Needs the dev FFmpeg (libx264,
# libx265): REELKEEPER_FFMPEG_DIR or PATH. Writes into .\out (gitignored).
$ErrorActionPreference = 'Stop'
$ff = if ($env:REELKEEPER_FFMPEG_DIR) { Join-Path $env:REELKEEPER_FFMPEG_DIR 'ffmpeg.exe' } else { 'ffmpeg' }
$out = Join-Path $PSScriptRoot 'out'
New-Item -ItemType Directory -Force $out | Out-Null
$geq = "format=gray,geq=lum='16+mod(N\,72)*3'"
& $ff -hide_banner -loglevel error -y -f lavfi -i "color=black:size=64x64:rate=30:duration=8,$geq" -c:v libx264 -qp 0 -pix_fmt yuv420p -g 30 (Join-Path $out 'h264-30.mp4')
& $ff -hide_banner -loglevel error -y -f lavfi -i "color=black:size=64x64:rate=60:duration=4,$geq" -c:v libx264 -qp 0 -pix_fmt yuv420p -g 120 (Join-Path $out 'h264-60.mp4')
& $ff -hide_banner -loglevel error -y -f lavfi -i "color=black:size=64x64:rate=30:duration=8,$geq" -c:v libx265 -x265-params lossless=1:log-level=error -pix_fmt yuv420p -g 60 (Join-Path $out 'hevc-30.mp4')

# Hardware-decodable set for tools\viewer-appcheck (out\hw): 256x256 (and
# 4K) at low QP, not lossless: GPUs don't decode x264's lossless profile, so
# LibVLC would silently decode those in software.
$hw = Join-Path $out 'hw'
New-Item -ItemType Directory -Force $hw | Out-Null
$up = 'scale=256:256:flags=neighbor,format=yuv420p'
foreach ($v in @(@(24, 8, 'h264-24'), @(30, 8, 'h264-30'), @(60, 4, 'h264-60'), @(60, 8, 'h264-60-8s'))) {
    & $ff -hide_banner -loglevel error -y -f lavfi -i "color=black:size=64x64:rate=$($v[0]):duration=$($v[1]),$geq" -vf $up -c:v libx264 -profile:v high -qp 8 -g ($v[0] * 2) (Join-Path $hw "$($v[2]).mp4")
}
& $ff -hide_banner -loglevel error -y -f lavfi -i "color=black:size=64x64:rate=30:duration=8,$geq" -vf $up -c:v libx265 -profile:v main -x265-params qp=8:log-level=error -g 60 (Join-Path $hw 'hevc-30.mp4')
# 4K60 HEVC Main10 (the heavy case; x265 makes open-GOP CRA keyframes, which the frame grabber must handle)
& $ff -hide_banner -loglevel error -y -f lavfi -i "color=black:size=64x64:rate=60:duration=8,$geq" -vf 'scale=3840:2160:flags=neighbor,format=yuv420p10le' -c:v libx265 -preset ultrafast -profile:v main10 -x265-params qp=12:log-level=error -g 60 -tag:v hvc1 (Join-Path $hw 'hevc10-4k60.mp4')
