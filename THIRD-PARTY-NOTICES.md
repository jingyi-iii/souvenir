# Third-party notices

## libFLAC 1.5.0

The lossless MKV export uses libFLAC, the FLAC reference codec library.

- Project: https://xiph.org/flac/
- Source: https://downloads.xiph.org/releases/flac/flac-1.5.0.tar.xz
- License: Xiph.Org's BSD-like license (BSD-3-Clause); the complete text ships
  as [`Native/libFLAC-COPYING.Xiph`](Native/libFLAC-COPYING.Xiph).
- Used as an unmodified shared library: `Native/x64/FLAC.dll` (x64, Release,
  built with the static C runtime).
- Invoked through P/Invoke from `Services/FlacEncoder.cs` only for the
  optional `无损 MKV` export.
