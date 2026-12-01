# Licence/contents check for the installer bundle (NF-N-004, SDD 4.13). Exit 1 on any problem.
#   - bundled ffmpeg/ffprobe -version has no --enable-gpl and no --enable-nonfree
#   - no ffplay.exe; NOTICES.txt present
#   - libvlc plugins are exactly the checked-in keep list (no extras, none missing)
#   - no UpdateManager in the shipped app code is checked by the static scan (NF-N-001), not here
param([Parameter(Mandatory)][string]$Bundle)
$bad = @()
$tools = "$Bundle\tools"
foreach ($exe in 'ffmpeg.exe', 'ffprobe.exe') {
  $p = "$tools\$exe"
  if (-not (Test-Path $p)) { $bad += "missing $exe"; continue }
  $v = (& $p -version | Out-String)
  if ($v -notmatch 'configuration:') { $bad += "$exe printed no build configuration (cannot verify its license)"; continue }
  if ($v -match '--enable-gpl') { $bad += "$exe built with --enable-gpl" }
  if ($v -match '--enable-nonfree') { $bad += "$exe built with --enable-nonfree" }
}
if (Test-Path "$tools\ffplay.exe") { $bad += 'ffplay.exe must not ship' }
if (-not (Test-Path "$Bundle\NOTICES.txt")) { $bad += 'NOTICES.txt missing' }

$keep = Get-Content "$PSScriptRoot\libvlc-keep.txt" | Where-Object { $_ -and $_ -notmatch '^\s*#' } |
        ForEach-Object { $_.Replace('/', '\') }
$root = "$Bundle\libvlc\win-x64\plugins"
# No other copy of libvlc may ship (the NuGet package's full, untrimmed set, other architectures).
$copies = Get-ChildItem $Bundle -Recurse -Filter 'libvlc.dll' | Where-Object { $_.DirectoryName -ne "$Bundle\libvlc\win-x64" }
foreach ($c in $copies) { $bad += "extra libvlc copy: $($c.FullName.Substring($Bundle.Length + 1))" }
$have = @()
if (Test-Path $root) {
  $have = Get-ChildItem $root -Recurse -File | ForEach-Object { $_.FullName.Substring($root.Length + 1) }
}
$extra = $have | Where-Object { $keep -notcontains $_ -and $_ -ne 'plugins.dat' }
$missing = $keep | Where-Object { $have -notcontains $_ }
# Defence in depth for NF-N-001: no network, streaming or discovery plugin may ship, even if the keep list
# or a LibVLC flag were wrong. (Local playback needs none of these.)
$netDirs = 'services_discovery', 'stream_out', 'access_output', 'lua', 'keystore'
$netNames = '^lib(access_(http|https|ftp|sftp|smb|nfs|mms|srt|rist|tcp|udp|rtp|satip|sdp|shm)|http|https|ftp|sftp|smb|nfs|tcp|udp|rtp|rist|satip|sdp|live555|dtv|upnp|sap|mdns|bonjour|ssdp|chromecast|demux_chromecast|lua|gnutls|xml|addonsvorepository|fingerprinter)(_plugin)?\.dll$|^libaccess_(http|https|ftp|sftp|smb|nfs|mms|srt|rist|tcp|udp|rtp|satip|sdp)_plugin\.dll$'
foreach ($p in ($have + $keep | Sort-Object -Unique)) {
  $dir = ($p -split '\\')[0]
  $leaf = Split-Path $p -Leaf
  if ($netDirs -contains $dir -or $leaf -match $netNames) { $bad += "network/discovery plugin must not ship: $p" }
}
foreach ($e in $extra) { $bad += "libvlc plugin not in keep list: $e" }
foreach ($m in $missing) { $bad += "libvlc plugin missing: $m" }

if ($bad) { $bad | ForEach-Object { Write-Host "BUNDLE FAIL: $_" }; exit 1 }
Write-Host "BUNDLE OK: ffmpeg/ffprobe LGPL (no gpl/nonfree), $($have.Count) libvlc plugins match the keep list"
exit 0
