VIEWER APP CHECK (owner: John Redcorn)
The viewer on the SHIPPED path, for manual evidence (MOM-F-001, the
playback-crash decision): the real ViewerView and ViewerViewModel in a real
window, LibVlcPlayer on hardware d3d11va, and the exact paused frame
(FfmpegFrameGrabber). It opens a visible window; it never writes to a video.

Build:  dotnet build tools\viewer-appcheck\AppCheck.csproj -c Release
LibVLC: pass the trimmed set that ships (tools\installer\make-libvlc.ps1
        -Dest <dir>\win-x64; pass <dir>\win-x64). Snapshots need an image
        encoder, which the trimmed set leaves out: for the "play" column
        pass NuGet's full set (%USERPROFILE%\.nuget\packages\
        videolan.libvlc.windows\3.0.24\build\x64). Decoder and video output
        plugins are the same in both.

stress <libvlcDir> <log> <rounds> "<file>|<fps>|<seconds>" ...
  Per clip and round, six plays with seeks: paused seeks and steps, the
  window minimized, the view hidden (back to the grid), rapid resize,
  unload while a seek is pending, the view detached while playing; at the
  end the window is closed while playing. The log gets a line before each
  step, so a crash names its step. Prints DONE plays=N decoder=...

measure <libvlcDir> <video> <fps> <seconds> <seed>
  Frame-coded videos (brightness 16 + 3 * (n mod 72); make them with
  tools\viewer-framecheck\make-videos.ps1, out\hw: 256x256, not lossless: GPUs
  don't decode x264's lossless profile, LibVLC would fall back silently).
  Paused seeks, steps forward and back: the frame in the picture the viewer
  SHOWS (PausedPicture, once not pending) vs the mark position. Frames are
  identified by a calibration through the same FFmpeg conversion (10-bit
  sources come back a few levels off 16 + 3n). "play": a LibVLC snapshot,
  i.e. the NEXT picture the video output shows after the call, vs the mark
  at the call. It carries the snapshot's own latency (about a frame), so
  compare REELKEEPER_HWDEC=none (vmem-measured in viewer-framecheck) with
  d3d11va rather than reading it alone. APP_LEAD sets PlayingLeadMs.
  The decoder line comes from LibVLC's own log ("Using D3D11VA").
