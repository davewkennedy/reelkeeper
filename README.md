# Reelkeeper

A video archive and organizer for anyone with a lot of video. It does for
video what a photo library does for photos: one catalog of every clip
across your drives, with ratings, keywords, trips, and the moments inside
each clip, so you can find "the kids at the beach that summer" in seconds.

Reelkeeper catalogs, organizes and finds. It doesn't edit video, and it
never modifies your video files.

**Status:** an early, working Windows desktop app (MVP). It's a personal
open source project; expect rough edges.

![Reelkeeper's library: a grid of video thumbnails with ratings and dates, proposed and accepted trips on the left](docs/screenshot.jpg)

*The library view, shown with the synthetic test videos the test suite
generates.*

## Features

- **Catalog** folders of video from phones, cameras and drives. Imports
  read the files and never write to them. Moved or offline drives are
  tracked, and a moved folder can be relinked.
- **Grid** with thumbnails you can skim by moving the pointer, plus sorting,
  filters and full-text search (names, titles, captions, keywords).
- **Trips**: clips are grouped into proposed trips by date, which you can
  accept, rename, merge, split or dismiss; you can also make trips by
  hand.
- **Moments**: mark in and out points inside a clip and save the part you
  care about as its own item, with its own rating and keywords.
- **Viewer** with frame stepping and an exact paused frame (decoded with
  FFmpeg), so the frame you mark is the frame you see.
- **Ratings, flags, color labels and keywords** (hierarchical, like
  `Places > California > Borrego`), and **smart collections** built from
  rules.
- **Timeline** of clips per day across the whole catalog.
- **Command-line tool** (`reelkeeper`) for everything in the catalog, with
  JSON output for scripting.
- **Backups and export**: one-command catalog backups and a JSON export of
  every record.
- No network access: no accounts, no telemetry, no cloud.

## Requirements

- Windows 10 or 11 (x64)
- To build: the .NET 10 SDK
- FFmpeg and ffprobe: on `PATH`, in a folder named by `REELKEEPER_FFMPEG_DIR`,
  or in `tools\` next to the app (the installer puts them there)
- LibVLC comes from NuGet (VideoLAN.LibVLC.Windows) during the build

## Build and run

```
dotnet build Reelkeeper.sln
dotnet run --project src/Reelkeeper.App
```

The command-line tool:

```
dotnet run --project src/Reelkeeper.Cli -- --help
```

## Tests

`tools\test-all.cmd` runs every test project and prints a table that
checks each requirement in `docs/SRS.txt` against the tests that cover it
(`docs/TRACE.txt`). Some tests need the fixture videos, which a script
generates with FFmpeg:

```
powershell tools\fixtures\make-fixtures.ps1
```

See `tests/README.txt` for how tests are tagged.

A few requirements are checked by hand (installing, keyboard use, frame
accuracy on real hardware); their results are logged in
`tools/records/manual-evidence.txt`. Those entries point at commits from
the project's private development history, which this repository doesn't
include, so `test-all` reports them as unverified here.

## Repository layout

| Folder | What it holds |
|---|---|
| `src/Reelkeeper.Core` | the model and services (no UI, no storage) |
| `src/Reelkeeper.Catalog` | the SQLite catalog |
| `src/Reelkeeper.Media` | FFmpeg and ffprobe: metadata, thumbnails |
| `src/Reelkeeper.Hosting` | Windows file system and startup |
| `src/Reelkeeper.App` | the Avalonia desktop app |
| `src/Reelkeeper.Cli` | the `reelkeeper` command-line tool |
| `tests/` | unit, integration, UI, CLI, performance and static tests |
| `tools/` | test runner, fixture generator, installer pipeline |
| `docs/` | vision, requirements (SRS), design (SDD), traceability |

## License

MIT; see [LICENSE](LICENSE). Third-party components and their licenses,
including the LGPL video libraries, are listed in
[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
