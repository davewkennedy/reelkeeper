<#
Project Reelkeeper: synthetic test videos (owner: Dale). SDD 9.

  powershell -ExecutionPolicy Bypass -File tools\fixtures\make-fixtures.ps1 [-Out DIR] [-FFmpeg PATH]

Writes about 25 small generated videos (ffmpeg testsrc2 + a sine tone) into
tools\fixtures\out (gitignored) plus manifest.json: for every file, what a
correct probe must report (capture time and its source, offset, GPS, camera,
duration, display size, codec) and which proposed trip it belongs to. Tests
use the manifest as ground truth. Nothing here is a real recording, and no
real video file is ever touched (generated copies only).

Trips are derivable from the timestamps and GPS (rule proposed in SDD 4.5:
a new group after a gap of more than 30 h, or between consecutive clips
with GPS more than 100 km apart; groups of fewer than 3 are not proposed):
  borrego   iPhone MOV, 2019-03-12..14, GPS near Borrego Springs (5 clips)
  paris     Pixel MP4, 2021-07-04..06, UTC creation_time + GPS (4 clips)
  seattle   iPhone MOV, 2022-05-01 morning, GPS Seattle (3 clips)
  portland  iPhone MOV, 2022-05-01 afternoon, GPS Portland (3 clips): only
            ~4 h after seattle but ~230 km away, so a separate trip
  gopro     GoPro MP4, 2023-08-10..11, local time written as "UTC" (3 clips)
Singles (never a trip), date-source cases, formats and broken files follow.
Every file's modified time is set to 2024-01-15 12:00 local (a "copy date"),
so a probe that falls back to the file time is easy to spot.
#>
param(
  [string]$Out = (Join-Path $PSScriptRoot 'out'),
  [string]$FFmpeg = $(if ($env:REELKEEPER_FFMPEG) { $env:REELKEEPER_FFMPEG } else { 'ffmpeg' })
)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Out | Out-Null
$CopyDate = Get-Date -Year 2024 -Month 1 -Day 15 -Hour 12 -Minute 0 -Second 0 -Millisecond 0

function Iso6709([double]$lat, [double]$lon, [double]$alt) {
  $ci = [Globalization.CultureInfo]::InvariantCulture
  return ($lat.ToString('+00.0000;-00.0000', $ci) + $lon.ToString('+000.0000;-000.0000', $ci) +
          $alt.ToString('+000.000;-000.000', $ci) + '/')
}

# One fixture = a hashtable:
#  name, dur (s), size, codec h264|hevc|mpeg4, rotate (deg), meta (hashtable), streamMeta, kind
#  expect = what the probe must report (captured_local is the wall-clock time; null = depends on the
#  PC's time zone, then captured_utc is given)
$F = @()
function Add([hashtable]$h) { $script:F += $h }

# ---- borrego: iPhone, QuickTime creationdate with offset -0700, ISO6709 GPS
$borrego = @(
  @('IMG_0101.MOV', '2019-03-12T11:00:05', 33.2559, -116.3750, 'h264', 0),
  @('IMG_0102.MOV', '2019-03-12T16:20:40', 33.2601, -116.3802, 'h264', 0),
  @('IMG_0103.MOV', '2019-03-13T09:05:00', 33.1903, -116.2981, 'hevc', 0),
  @('IMG_0104.MOV', '2019-03-13T18:40:12', 33.2410, -116.4005, 'h264', 90),
  @('IMG_0105.MOV', '2019-03-14T10:15:30', 33.2559, -116.3750, 'h264', 0)
)
foreach ($b in $borrego) {
  $utc = ([datetime]$b[1]).AddHours(7).ToString('yyyy-MM-ddTHH:mm:ss.000000Z')
  Add @{ name = $b[0]; dur = 3; size = '640x360'; codec = $b[4]; rotate = $b[5]; qt = $true
    meta = [ordered]@{ 'com.apple.quicktime.creationdate' = "$($b[1])-0700"; 'creation_time' = $utc
                       'com.apple.quicktime.location.ISO6709' = (Iso6709 $b[2] $b[3] 180)
                       'com.apple.quicktime.make' = 'Apple'; 'com.apple.quicktime.model' = 'iPhone XS' }
    expect = [ordered]@{ captured_local = $b[1]; captured_offset_min = -420; captured_src = 'quicktime_creationdate'
                         lat = $b[2]; lon = $b[3]; make = 'Apple'; model = 'iPhone XS'; trip = 'borrego' } }
}

# ---- paris: Pixel, creation_time in UTC only, "location" tag, Android make/model
$paris = @(
  @('PXL_20210704_091500123.mp4', '2021-07-04T09:15:00', 48.8584, 2.2945),
  @('PXL_20210704_170212456.mp4', '2021-07-04T17:02:12', 48.8606, 2.3376),
  @('PXL_20210705_102030789.mp4', '2021-07-05T10:20:30', 48.8530, 2.3499),
  @('PXL_20210706_081000001.mp4', '2021-07-06T08:10:00', 48.8867, 2.3431)
)
foreach ($p in $paris) {
  Add @{ name = $p[0]; dur = 4; size = '640x360'; codec = 'h264'; rotate = 0; qt = $true
    meta = [ordered]@{ 'creation_time' = "$($p[1]).000000Z"; 'location' = (Iso6709 $p[2] $p[3] 35)
                       'com.android.manufacturer' = 'Google'; 'com.android.model' = 'Pixel 6' }
    expect = [ordered]@{ captured_local = $null; captured_utc = "$($p[1])Z"; captured_offset_min = $null
                         captured_src = 'creation_time'; lat = $p[2]; lon = $p[3]; make = 'Google'
                         model = 'Pixel 6'; trip = 'paris' } }
}

# ---- seattle then portland, same day, ~4 h apart but ~230 km apart
$sea = @(
  @('IMG_2001.MOV', '2022-05-01T08:00:00', 47.6062, -122.3321, 'seattle'),
  @('IMG_2002.MOV', '2022-05-01T08:45:10', 47.6205, -122.3493, 'seattle'),
  @('IMG_2003.MOV', '2022-05-01T09:30:00', 47.6097, -122.3422, 'seattle'),
  @('IMG_2004.MOV', '2022-05-01T13:40:00', 45.5152, -122.6784, 'portland'),
  @('IMG_2005.MOV', '2022-05-01T15:05:45', 45.5231, -122.6765, 'portland'),
  @('IMG_2006.MOV', '2022-05-01T19:20:00', 45.5122, -122.6587, 'portland')
)
foreach ($s in $sea) {
  $utc = ([datetime]$s[1]).AddHours(7).ToString('yyyy-MM-ddTHH:mm:ss.000000Z')
  Add @{ name = $s[0]; dur = 2; size = '640x360'; codec = 'h264'; rotate = 0; qt = $true
    meta = [ordered]@{ 'com.apple.quicktime.creationdate' = "$($s[1])-0700"; 'creation_time' = $utc
                       'com.apple.quicktime.location.ISO6709' = (Iso6709 $s[2] $s[3] 50)
                       'com.apple.quicktime.make' = 'Apple'; 'com.apple.quicktime.model' = 'iPhone 13' }
    expect = [ordered]@{ captured_local = $s[1]; captured_offset_min = -420; captured_src = 'quicktime_creationdate'
                         lat = $s[2]; lon = $s[3]; make = 'Apple'; model = 'iPhone 13'; trip = $s[4] } }
}

# ---- gopro: creation_time holds LOCAL time but says "Z" (a known GoPro habit); no GPS in the tags
$gopro = @(
  @('GX010123.MP4', '2023-08-10T07:30:00'),
  @('GX010124.MP4', '2023-08-10T12:10:00'),
  @('GX010125.MP4', '2023-08-11T06:55:20')
)
foreach ($g in $gopro) {
  Add @{ name = $g[0]; dur = 3; size = '640x360'; codec = 'h264'; rotate = 0; qt = $false
    meta = [ordered]@{ 'creation_time' = "$($g[1]).000000Z"; 'firmware' = 'HD9.01.01.60.00' }
    streamMeta = [ordered]@{ 'handler_name' = 'GoPro AVC' }
    expect = [ordered]@{ captured_local = $g[1]; captured_offset_min = $null; captured_src = 'creation_time'
                         lat = $null; lon = $null; make = 'GoPro'; model = $null; trip = 'gopro' } }
}

# ---- singles and date-source cases
Add @{ name = 'VID_20200101_120000.mp4'; dur = 2; size = '640x360'; codec = 'h264'; rotate = 0; qt = $false
  meta = [ordered]@{}; strip = $true
  expect = [ordered]@{ captured_local = '2020-01-01T12:00:00'; captured_offset_min = $null; captured_src = 'filename'
                       lat = $null; lon = $null; make = $null; model = $null; trip = $null } }
Add @{ name = 'holiday.mkv'; dur = 3; size = '640x360'; codec = 'h264'; rotate = 0; qt = $false; container = 'matroska'
  meta = [ordered]@{ 'creation_time' = '2020-12-25T15:00:00.000000Z' }
  expect = [ordered]@{ captured_local = $null; captured_utc = '2020-12-25T15:00:00Z'; captured_offset_min = $null
                       captured_src = 'creation_time'; lat = $null; lon = $null; make = $null; model = $null; trip = $null } }
Add @{ name = 'old_epoch.mp4'; dur = 2; size = '640x360'; codec = 'h264'; rotate = 0; qt = $false
  meta = [ordered]@{ 'creation_time' = '1904-01-01T00:00:00.000000Z' }
  expect = [ordered]@{ captured_local = '2024-01-15T12:00:00'; captured_offset_min = $null; captured_src = 'file_mtime'
                       lat = $null; lon = $null; make = $null; model = $null; trip = $null } }
Add @{ name = 'nodate.avi'; dur = 2; size = '320x240'; codec = 'mpeg4'; rotate = 0; qt = $false; container = 'avi'
  meta = [ordered]@{}; strip = $true
  expect = [ordered]@{ captured_local = '2024-01-15T12:00:00'; captured_offset_min = $null; captured_src = 'file_mtime'
                       lat = $null; lon = $null; make = $null; model = $null; trip = $null } }
Add @{ name = 'long_1080p.mp4'; dur = 6; size = '1920x1080'; codec = 'h264'; rotate = 0; qt = $false; fps = 25
  meta = [ordered]@{ 'creation_time' = '2018-06-01T10:00:00.000000Z' }
  expect = [ordered]@{ captured_local = $null; captured_utc = '2018-06-01T10:00:00Z'; captured_offset_min = $null
                       captured_src = 'creation_time'; lat = $null; lon = $null; make = $null; model = $null; trip = $null } }
# ---- HEVC as phones shoot it: 8-bit (Main) in MP4, and 10-bit (Main 10, iPhone HDR style) in MOV
Add @{ name = 'hevc_8bit.mp4'; dur = 3; size = '1280x720'; codec = 'hevc'; rotate = 0; qt = $false
  meta = [ordered]@{ 'creation_time' = '2022-09-10T16:00:00.000000Z' }
  expect = [ordered]@{ captured_local = $null; captured_utc = '2022-09-10T16:00:00Z'; captured_offset_min = $null
                       captured_src = 'creation_time'; lat = $null; lon = $null; make = $null; model = $null; trip = $null } }
Add @{ name = 'IMG_3001_HDR.MOV'; dur = 3; size = '1280x720'; codec = 'hevc'; pix = 'yuv420p10le'; rotate = 0; qt = $true
  meta = [ordered]@{ 'com.apple.quicktime.creationdate' = '2023-02-14T18:30:00-0500'
                     'com.apple.quicktime.make' = 'Apple'; 'com.apple.quicktime.model' = 'iPhone 14 Pro' }
  expect = [ordered]@{ captured_local = '2023-02-14T18:30:00'; captured_offset_min = -300
                       captured_src = 'quicktime_creationdate'; lat = $null; lon = $null; make = 'Apple'
                       model = 'iPhone 14 Pro'; trip = $null } }
Add @{ name = 'subfolder\nested_clip.mov'; dur = 2; size = '640x360'; codec = 'h264'; rotate = 0; qt = $true
  meta = [ordered]@{ 'com.apple.quicktime.creationdate' = '2017-09-09T09:09:09+0200'
                     'com.apple.quicktime.location.ISO6709' = '+46.5197+006.6323+372.000/' }
  expect = [ordered]@{ captured_local = '2017-09-09T09:09:09'; captured_offset_min = 120
                       captured_src = 'quicktime_creationdate'; lat = 46.5197; lon = 6.6323; make = $null; model = $null
                       trip = $null } }

# ---- daily: 60 days of one short clip a day (2016-03-01..04-29, +0100). No gap is over 30 h, so the
# gap rule never splits it; the 14-day rule (SDD 4.5) splits at the largest internal gap, repeatedly:
# 29 h after day 11, then 28.5 h after day 23, 28 h after day 35, 27.5 h after day 47 -> five parts of
# 12 days, each under 14 days. Every other gap is 24 h (21-22 h next to the four long ones).
$dailyStart = Get-Date -Year 2016 -Month 3 -Day 1 -Hour 0 -Minute 0 -Second 0 -Millisecond 0
$special = @{ 11 = '06:00'; 12 = '11:00'; 23 = '06:00'; 24 = '10:30'; 35 = '06:00'; 36 = '10:00'; 47 = '06:00'; 48 = '09:30' }
for ($d = 0; $d -lt 60; $d++) {
  $hm = if ($special.ContainsKey($d)) { $special[$d] } else { '09:00' }
  $t = $dailyStart.AddDays($d).Add([TimeSpan]::Parse($hm)).ToString('yyyy-MM-ddTHH:mm:ss')
  $part = [int][Math]::Floor($d / 12) + 1
  Add @{ name = ('daily\DAY_{0:D2}.MOV' -f $d); dur = 1; size = '160x120'; codec = 'h264'; rotate = 0; qt = $true
    meta = [ordered]@{ 'com.apple.quicktime.creationdate' = "$t+0100" }
    expect = [ordered]@{ captured_local = $t; captured_offset_min = 60; captured_src = 'quicktime_creationdate'
                         lat = $null; lon = $null; make = $null; model = $null; trip = "daily-$part" } }
}

function Run-FF([string[]]$a) {
  $p = Start-Process -FilePath $FFmpeg -ArgumentList $a -NoNewWindow -Wait -PassThru `
         -RedirectStandardError (Join-Path $Out '.ffmpeg.log')
  if ($p.ExitCode -ne 0) { throw "ffmpeg failed ($($p.ExitCode)): $($a -join ' ')`n$(Get-Content (Join-Path $Out '.ffmpeg.log') -Raw)" }
}
function Q([string]$s) { return '"' + $s.Replace('"', '\"') + '"' }

$manifest = [ordered]@{ about = 'Generated by tools/fixtures/make-fixtures.ps1. Ground truth for probe and trip tests.'
  copy_date_local = $CopyDate.ToString('yyyy-MM-ddTHH:mm:ss'); files = @() }
foreach ($f in $F) {
  $path = Join-Path $Out $f.name
  New-Item -ItemType Directory -Force (Split-Path $path) | Out-Null
  # encode straight into the target container type (an AVI remuxed from MKV gets a 1000 fps time base)
  $tmp = Join-Path $Out $(if ($f.container -eq 'avi') { '.tmp-encode.avi' } else { '.tmp-encode.mkv' })
  $fps = if ($f.fps) { $f.fps } else { 30 }
  $venc = switch ($f.codec) { 'hevc' { @('-c:v', 'libx265', '-x265-params', 'log-level=error', '-tag:v', 'hvc1') }
                              'mpeg4' { @('-c:v', 'mpeg4', '-q:v', '5') }
                              default { @('-c:v', 'libx264', '-preset', 'veryfast', '-crf', '30') } }
  # 1. encode the picture and tone
  $a = @('-y', '-hide_banner', '-loglevel', 'error', '-f', 'lavfi', '-i', "testsrc2=size=$($f.size):rate=${fps}:duration=$($f.dur)",
         '-f', 'lavfi', '-i', "sine=frequency=440:duration=$($f.dur)", '-pix_fmt', $(if ($f.pix) { $f.pix } else { 'yuv420p' })) + $venc +
       @('-c:a', $(if ($f.codec -eq 'mpeg4') { 'mp3' } else { 'aac' }), '-shortest', '-map_metadata', '-1', (Q $tmp))
  if ($f.codec -eq 'mpeg4') { $a = $a -replace '^mp3$', 'aac' }
  Run-FF $a
  # 2. remux with the metadata (and rotation) under test
  $b = @('-y', '-hide_banner', '-loglevel', 'error')
  if ($f.rotate) { $b += @('-display_rotation:v:0', "$($f.rotate)") }
  $b += @('-i', (Q $tmp), '-map', '0', '-c', 'copy', '-map_metadata', '-1')
  foreach ($k in $f.meta.Keys) { $b += @('-metadata', (Q "$k=$($f.meta[$k])")) }
  if ($f.streamMeta) { foreach ($k in $f.streamMeta.Keys) { $b += @('-metadata:s:v:0', (Q "$k=$($f.streamMeta[$k])")) } }
  if ($f.qt) { $b += @('-movflags', 'use_metadata_tags') }
  if ($f.codec -eq 'hevc' -and -not $f.container) { $b += @('-tag:v', 'hvc1') }   # as phones write it (Apple players need hvc1)
  if ($f.strip) { $b += @('-fflags', '+bitexact') }
  if ($f.container) { $b += @('-f', $f.container) }
  $b += (Q $path)
  Run-FF $b
  Remove-Item $tmp -ErrorAction SilentlyContinue
  (Get-Item $path).LastWriteTime = $CopyDate
  $w, $h = $f.size.Split('x')
  if ($f.rotate -eq 90 -or $f.rotate -eq 270) { $w, $h = $h, $w }
  $e = $f.expect
  $e['duration_s'] = $f.dur; $e['width'] = [int]$w; $e['height'] = [int]$h; $e['codec'] = $f.codec
  $e['fps'] = $fps; $e['rotation'] = $f.rotate; $e['bit_depth'] = $(if ($f.pix -like '*10*') { 10 } else { 8 })
  $manifest.files += [ordered]@{ path = $f.name.Replace('\', '/'); broken = $false; expect = $e }
}

# ---- broken files: a truncated MP4 and a text file named .mp4
$src = Join-Path $Out 'long_1080p.mp4'
$bytes = [IO.File]::ReadAllBytes($src)
[IO.File]::WriteAllBytes((Join-Path $Out 'broken_truncated.mp4'), $bytes[0..4095])
[IO.File]::WriteAllText((Join-Path $Out 'not_a_video.mp4'), "This is not a video.`r`n")
foreach ($n in 'broken_truncated.mp4', 'not_a_video.mp4') {
  (Get-Item (Join-Path $Out $n)).LastWriteTime = $CopyDate
  $manifest.files += [ordered]@{ path = $n; broken = $true; expect = $null }
}
# ---- a non-video that import must skip silently
[IO.File]::WriteAllText((Join-Path $Out 'notes.txt'), "Not a video; import skips it.`r`n")

# ---- black_start.mp4: 2 s of black, then the test picture (6 s in all). The default poster skips black
# frames: 10% (0.6 s), 20% (1.2 s) and 30% (1.8 s) are black, so the poster is at 40% (2.4 s).
$bs = Join-Path $Out 'black_start.mp4'
Run-FF @('-y', '-hide_banner', '-loglevel', 'error', '-f', 'lavfi', '-i', 'color=c=black:s=640x360:r=30:d=2',
         '-f', 'lavfi', '-i', 'testsrc2=size=640x360:rate=30:duration=4', '-f', 'lavfi', '-i', 'sine=frequency=330:duration=6',
         '-filter_complex', '[0:v][1:v]concat=n=2:v=1:a=0[v]', '-map', '[v]', '-map', '2:a', '-c:v', 'libx264',
         '-preset', 'veryfast', '-crf', '30', '-pix_fmt', 'yuv420p', '-c:a', 'aac', '-map_metadata', '-1',
         '-metadata', (Q 'creation_time=2015-05-05T12:00:00.000000Z'), (Q $bs))
(Get-Item $bs).LastWriteTime = $CopyDate
$manifest.files += [ordered]@{ path = 'black_start.mp4'; broken = $false; expect = [ordered]@{
  captured_local = $null; captured_utc = '2015-05-05T12:00:00Z'; captured_offset_min = $null; captured_src = 'creation_time'
  lat = $null; lon = $null; make = $null; model = $null; trip = $null; duration_s = 6; width = 640; height = 360
  codec = 'h264'; fps = 30; rotation = 0; poster_s = 2.4 } }

$manifest['trips'] = [ordered]@{ rule = 'gap > 30 h, or consecutive GPS clips > 100 km apart; a group longer than 14 days is split at its largest gap, repeatedly; groups < 3 not proposed'
  expected = @('borrego', 'paris', 'seattle', 'portland', 'gopro', 'daily-1', 'daily-2', 'daily-3', 'daily-4', 'daily-5') }

# ---- relink cases (SDD 4.13), in a SEPARATE folder so importing out\ keeps the trips above clean:
#  same_file_two_paths: a byte-identical copy at another path (same fingerprint)
#  changed: v1\clip.mp4 and v2\clip.mp4 have the same name and different content; a test copies v2 over a
#           temp copy of v1 to make "same location, changed file"
#  moved: a copy of the seattle clips under another folder tree (same fingerprints as out\IMG_200x.MOV),
#         for "locate folder" / relink. A drive-letter change is simulated by the tests (subst or the
#         fake file system's MountVolume), not by a fixture.
$Rel = Join-Path (Split-Path $Out) 'out-relink'
if (Test-Path $Rel) { Remove-Item -Recurse -Force $Rel }
New-Item -ItemType Directory -Force (Join-Path $Rel 'dup'), (Join-Path $Rel 'changed\v1'), (Join-Path $Rel 'changed\v2'),
  (Join-Path $Rel 'moved\2022\seattle') | Out-Null
Copy-Item (Join-Path $Out 'IMG_0101.MOV') (Join-Path $Rel 'dup\IMG_0101 (copy).MOV')
foreach ($v in 1, 2) {
  $p = Join-Path $Rel "changed\v$v\clip.mp4"
  Run-FF @('-y', '-hide_banner', '-loglevel', 'error', '-f', 'lavfi', '-i', "testsrc2=size=320x240:rate=30:duration=$($v + 1)",
           '-c:v', 'libx264', '-preset', 'veryfast', '-crf', '30', '-pix_fmt', 'yuv420p', '-map_metadata', '-1',
           '-metadata', (Q "creation_time=2014-0$v-01T10:00:00.000000Z"), (Q $p))
}
foreach ($n in 'IMG_2001.MOV', 'IMG_2002.MOV', 'IMG_2003.MOV') { Copy-Item (Join-Path $Out $n) (Join-Path $Rel "moved\2022\seattle\$n") }
Get-ChildItem $Rel -Recurse -File | ForEach-Object { $_.LastWriteTime = $CopyDate }
$relink = [ordered]@{ about = 'Relink fixtures (SDD 4.13); see make-fixtures.ps1.'
  same_file_two_paths = @('out/IMG_0101.MOV', 'out-relink/dup/IMG_0101 (copy).MOV')
  changed = [ordered]@{ v1 = 'out-relink/changed/v1/clip.mp4'; v2 = 'out-relink/changed/v2/clip.mp4'; v1_duration_s = 2; v2_duration_s = 3 }
  moved = [ordered]@{ from = 'out'; to = 'out-relink/moved/2022/seattle'; files = @('IMG_2001.MOV', 'IMG_2002.MOV', 'IMG_2003.MOV') }
  drive_letter = 'simulated in tests (subst / FakeFileSystem.MountVolume)' }
[IO.File]::WriteAllText((Join-Path $Rel 'relink.json'), ($relink | ConvertTo-Json -Depth 4) + "`n", (New-Object Text.UTF8Encoding $false))

Remove-Item (Join-Path $Out '.ffmpeg.log') -ErrorAction SilentlyContinue
$json = $manifest | ConvertTo-Json -Depth 6
[IO.File]::WriteAllText((Join-Path $Out 'manifest.json'), $json + "`n", (New-Object Text.UTF8Encoding $false))
$total = (Get-ChildItem $Out -Recurse -File | Measure-Object Length -Sum).Sum
"{0} files in the manifest ({1} broken) + 1 non-video in {2} ({3:N0} KB)" -f $manifest.files.Count, 2, $Out, ($total / 1KB)
