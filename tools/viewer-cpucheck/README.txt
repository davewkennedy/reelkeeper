VIEWER CPU CHECK (owner: John Redcorn)
The CPU cost of each LibVLC decode path on real playback with a real video
window (LibVLC's own Direct3D11 window). Used for the playback-crash
decision (Hank, 2026-11-25; numbers in project MORNING.txt).

usage: CpuCheck <libvlcDir|-> <none|d3d11va|dxva2|any> <video> <fps> [s]
  CPU_OPTS: extra LibVLC options (dxva2 needs "--vout=direct3d9": it can't
  attach to the Direct3D11 output and silently falls back to software).
Prints this process's CPU in cores, displayed and lost pictures, playback
speed, and the LibVLC log lines that show which decoder really ran. Trust
the log ("Using D3D11VA ... for hardware decoding"), not the option asked
for: LibVLCSharp's EnableHardwareDecoding=false overrides it.
