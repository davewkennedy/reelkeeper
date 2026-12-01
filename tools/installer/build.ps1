# Reelkeeper installer pipeline (Joseph). Builds tools\out\installer\Releases\Reelkeeper-win-Setup.exe.
# Needs: dotnet 10 SDK, the repo-local vpk tool (dotnet tool restore), the LGPL FFmpeg and LibVLC
# folders below (binaries are NEVER committed; they live outside the repo).
# Product id/name live in installer.config.txt (one place; a rename is one edit).
param(
  [string]$Version = '0.1.0',
  [string]$Repo = (Resolve-Path "$PSScriptRoot\..\..").Path,
  # The bin folder of an LGPL shared FFmpeg build (e.g. ffmpeg-n8.1-latest-win64-lgpl-shared-8.1\bin).
  [string]$FfmpegBin = $env:REELKEEPER_FFMPEG_BIN,
  [string]$LibVlcRoot = '',   # NuGet VideoLAN.LibVLC.Windows build\x64 (default: the nuget cache copy)
  [string]$AppPublishDir = '',   # test only: use this publish folder (with Reelkeeper.App.exe) instead of publishing
  [string]$Out = "$Repo\tools\out\installer"
)
$ErrorActionPreference = 'Stop'
$cfg = @{}
Get-Content "$PSScriptRoot\installer.config.txt" | Where-Object { $_ -match '^\s*[^#].*=' } |
  ForEach-Object { $k, $v = $_ -split '=', 2; $cfg[$k.Trim()] = $v.Trim() }

if (-not $LibVlcRoot) {
  $LibVlcRoot = (Get-ChildItem "$env:USERPROFILE\.nuget\packages\videolan.libvlc.windows\*\build\x64" -Directory |
                 Sort-Object FullName | Select-Object -Last 1).FullName
}
if (-not $FfmpegBin) { throw 'pass -FfmpegBin <LGPL FFmpeg bin folder> or set REELKEEPER_FFMPEG_BIN' }
foreach ($p in $FfmpegBin, $LibVlcRoot) { if (-not (Test-Path $p)) { throw "missing: $p" } }

$pub = "$Out\publish"
Remove-Item $Out -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $pub | Out-Null

if ($AppPublishDir) {
  Copy-Item "$AppPublishDir\*" $pub -Recurse
} else {
  dotnet publish "$Repo\src\Reelkeeper.App" -c Release -r win-x64 --self-contained -o $pub
  if ($LASTEXITCODE) { throw 'publish App failed' }
  # The CLI goes in the SAME folder as the App: it shares the runtime (saves ~80 MB) and finds <app dir>\tools and
  # libvlc (the tool locator looks next to the executable; a cli\ subfolder could not see them).
  dotnet publish "$Repo\src\Reelkeeper.Cli" -c Release -r win-x64 --self-contained -o $pub
  if ($LASTEXITCODE) { throw 'publish Cli failed' }
}

# FFmpeg: ffmpeg.exe, ffprobe.exe and the av*/sw* DLLs only (no ffplay).
$tools = "$pub\tools"
New-Item -ItemType Directory -Force $tools | Out-Null
foreach ($f in 'ffmpeg.exe', 'ffprobe.exe') { Copy-Item "$FfmpegBin\$f" $tools }
Get-ChildItem $FfmpegBin -Filter '*.dll' | Where-Object { $_.Name -match '^(av|sw)' } | Copy-Item -Destination $tools

# LibVLC: the trimmed set (make-libvlc.ps1). The App looks for libvlc\win-x64 next to itself (LibVlcPlayer). The
# NuGet package publishes ALL of libvlc there (3 architectures, every plugin, GPL ones included): throw that away
# and ship only the trimmed x64 set.
Remove-Item "$pub\libvlc" -Recurse -Force -ErrorAction SilentlyContinue
& "$PSScriptRoot\make-libvlc.ps1" -Dest "$pub\libvlc\win-x64" -LibVlcRoot $LibVlcRoot

Copy-Item "$PSScriptRoot\NOTICES.txt" $pub

& "$PSScriptRoot\check-bundle.ps1" -Bundle $pub
if ($LASTEXITCODE) { throw 'bundle check failed' }

Push-Location $PSScriptRoot
dotnet tool run vpk -- pack --packId $cfg['PackId'] --packTitle $cfg['ProductName'] --packVersion $Version `
  --packDir $pub --mainExe Reelkeeper.App.exe --outputDir "$Out\Releases"
Pop-Location
if ($LASTEXITCODE) { throw 'vpk pack failed' }
Get-ChildItem "$Out\Releases" | Select-Object Name, @{n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
