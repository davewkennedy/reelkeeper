# Builds the TRIMMED LibVLC folder exactly as the installer ships it: <Dest>\libvlc.dll, libvlccore.dll and
# plugins\ with only the plugins in libvlc-keep.txt. Seconds, no publish. Point LibVLC at <Dest> directly
# (LibVLCSharp.Shared.Core.Initialize(<Dest>)). Used by build.ps1 (Dest = <publish>\libvlc\win-x64) and by the
# playback / no-network test, so the test runs on the configuration we ship.
param(
  [Parameter(Mandatory)][string]$Dest,
  [string]$LibVlcRoot = ''   # NuGet VideoLAN.LibVLC.Windows build\x64 (default: the nuget cache copy)
)
$ErrorActionPreference = 'Stop'
if (-not $LibVlcRoot) {
  $LibVlcRoot = (Get-ChildItem "$env:USERPROFILE\.nuget\packages\videolan.libvlc.windows\*\build\x64" -Directory |
                 Sort-Object FullName | Select-Object -Last 1).FullName
}
if (-not $LibVlcRoot -or -not (Test-Path $LibVlcRoot)) {
  throw 'VideoLAN.LibVLC.Windows is not in the NuGet cache (restore Reelkeeper.App first)'
}
Remove-Item $Dest -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$Dest\plugins" | Out-Null
foreach ($f in 'libvlc.dll', 'libvlccore.dll') { Copy-Item "$LibVlcRoot\$f" $Dest }
Get-Content "$PSScriptRoot\libvlc-keep.txt" | Where-Object { $_ -and $_ -notmatch '^\s*#' } | ForEach-Object {
  $src = Join-Path "$LibVlcRoot\plugins" $_
  if (-not (Test-Path $src)) { throw "keep list names a missing plugin: $_" }
  $dst = Join-Path "$Dest\plugins" $_
  New-Item -ItemType Directory -Force (Split-Path $dst) | Out-Null
  Copy-Item $src $dst
}
Write-Host "libvlc (trimmed) ready: $Dest"
