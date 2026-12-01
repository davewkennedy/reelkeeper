VIEWER FRAME CHECK (MOM-F-001 "accurate to within 2 frames")
Owner: John Redcorn. Manual evidence tool; not part of Reelkeeper.sln.
==============================================================================
What it measures: the position the viewer would use for an I/O mark
(LibVlcPlayer.Position, i.e. PlayerClock) against the frame LibVLC actually
shows, for paused seeks, frame steps forward and back, and playback. The
test videos' brightness encodes the frame number; the shown frame is read
through LibVLC's vmem callbacks (software decoding, since vmem can't take
hardware frames).

Run:
    powershell -File tools\viewer-framecheck\make-videos.ps1
    cd tools\viewer-framecheck
    dotnet run -- out\h264-30.mp4 30 8
    dotnet run -- out\h264-60.mp4 60 4
    dotnet run -- out\hevc-30.mp4 30 8
Each prints max/p95/mean error in frames per kind and an OVERALL line.
Positive error = the mark is later than the picture.
Options: FC_SEED=<n> (seek and step points; vary it: a fixed seed repeats
the same 20 seeks), FC_SETTLE=<ms> (wait after a paused seek, default 700),
FC_LOG=1 (per-sample lines), FC_OPTS="--x --y" (extra LibVLC
options), FC_PLAYFROM=<ms> (where playback starts).
Record results in tools/records/manual-evidence.txt (format: tests/README).
