<#
The test-all OF RECORD (owner: Boomhauer): build and test a CLEAN checkout of
a named commit, never the shared working folder (which can hold anyone's
half-done edits).

    tools\run-of-record.cmd [COMMIT]          default: this repo's HEAD

 1. git worktree add --detach <temp>\dr-<sha>   (local only, no network)
 2. generate the fixtures there (tools\fixtures\make-fixtures.ps1; needs the
    dev FFmpeg: REELKEEPER_FFMPEG_DIR or PATH)
 3. dotnet tools\test-all.cs --of-record        (refuses unless the tracked
    files are clean; prints the commit and the machine)
 4. the table is saved OUTSIDE the worktree, beside it:
    <temp>\dr-<sha>.artefacts\table.txt, so `git status` there stays empty.
The worktree is left for inspection; remove it with
    git worktree remove --force <temp>\dr-<sha>
Exit code = test-all's (0 only if every requirement passes).
#>
param([string]$Commit = "HEAD")
$ErrorActionPreference = "Stop"

$repo = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$sha = (& git -C $repo rev-parse $Commit).Trim()
if ($LASTEXITCODE -ne 0 -or -not $sha) { Write-Host "unknown commit $Commit"; exit 2 }
$short = $sha.Substring(0, 10)
$tmp = [System.IO.Path]::GetTempPath().TrimEnd('\')
$wt = Join-Path $tmp "dr-$short"
$art = Join-Path $tmp "dr-$short.artefacts"
New-Item -ItemType Directory -Force $art | Out-Null

if (Test-Path $wt) {
    Write-Host "reusing $wt"
    & git -C $wt checkout -q --detach $sha
} else {
    & git -C $repo worktree add -q --detach $wt $sha
}
if ($LASTEXITCODE -ne 0) { Write-Host "could not set up the worktree"; exit 2 }
Write-Host "COMMIT $sha"
Write-Host "worktree $wt"

# The dev FFmpeg (the shipped LGPL build cannot encode H.264, so fixtures
# need this one): chocolatey's, unless REELKEEPER_FFMPEG_DIR is already set.
if (-not $env:REELKEEPER_FFMPEG_DIR) { $env:REELKEEPER_FFMPEG_DIR = "C:\ProgramData\chocolatey\bin" }
foreach ($exe in "ffmpeg.exe", "ffprobe.exe") {
    if (-not (Test-Path (Join-Path $env:REELKEEPER_FFMPEG_DIR $exe))) {
        Write-Host "REFUSED: $exe not found in REELKEEPER_FFMPEG_DIR=$($env:REELKEEPER_FFMPEG_DIR)"
        Write-Host "(install the dev FFmpeg, e.g. choco install ffmpeg, or point REELKEEPER_FFMPEG_DIR at it)"
        exit 2
    }
}
Write-Host "FFmpeg: $env:REELKEEPER_FFMPEG_DIR"

# fixtures (gitignored output, so generated in the clean checkout)
$gen = Join-Path $wt "tools\fixtures\make-fixtures.ps1"
if (-not (Test-Path $gen)) {
    Write-Host "REFUSED: tools\fixtures\make-fixtures.ps1 is not in commit $short"
    Write-Host "(not committed yet? a run of record cannot proceed without fixtures)"
    exit 3
}
if (Test-Path $gen) {
    Write-Host "generating fixtures ..."
    & powershell -NoProfile -ExecutionPolicy Bypass -File $gen *> (Join-Path $art "fixtures.log")
    if ($LASTEXITCODE -ne 0) {
        Write-Host "FIXTURE GENERATION FAILED (see $art\fixtures.log); no table"
        exit 3
    }
}

Push-Location $wt
try {
    # show it live and keep it as UTF-8 (Tee-Object in Windows PowerShell 5.1 writes UTF-16)
    $lines = & dotnet (Join-Path $wt "tools\test-all.cs") --of-record 2>&1 |
        Where-Object { $_ -notmatch "NU1903" } |
        ForEach-Object { Write-Host $_; "$_" }
    $rc = $LASTEXITCODE
    [System.IO.File]::WriteAllLines((Join-Path $art "table.txt"), [string[]]$lines, (New-Object System.Text.UTF8Encoding($false)))
} finally { Pop-Location }
Write-Host "table saved: $art\table.txt (exit $rc)"
exit $rc
