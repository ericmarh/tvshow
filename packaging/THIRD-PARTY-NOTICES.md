# Third-Party Notices

TVShow bundles or links against the following third-party components:

## FFmpeg 8.1.1 full build (Gyan.dev)

- File: `ffmpeg.exe` (Windows x64 full build, GPL-enabled)
- Source / build: https://www.gyan.dev/ffmpeg/builds/ and https://ffmpeg.org/
- License: GNU General Public License v3 (the Gyan full build is a GPL build; see the FFmpeg source tree for exact terms and source availability).
- Use: desktop capture (`ddagrab`), hardware encoding (`h264_amf`, `hevc_amf`), optional software encoding (`libx264`, `libx265`), and the 4K60 synthetic test source (`testsrc2`, `lavfi`).
- This application invokes `ffmpeg.exe` as a separate process. If you redistribute the package, comply with the GPL, including providing the corresponding source (links above) and license text.

## NAudio 2.2.1

- Project: https://github.com/naudio/NAudio
- License: MIT
- Use: WASAPI loopback capture of the selected Windows render endpoint, and render-device enumeration in Settings.

## Parsec Virtual Display Driver 0.45 (installer bundled in `drivers/`)

- Project / reference control code: https://github.com/nomi-san/parsec-vdd (MIT License, Copyright (c) 2023 Nguyen Duy) and https://github.com/VirtualDrivers/Virtual-Display-Driver.
- Bundled file: `drivers/parsec-vdd-0.45.0.0.exe` (signed Parsec Cloud, Inc. installer, from https://builds.parsec.app/vdd/parsec-vdd-0.45.0.0.exe). License text of the reference project is in `drivers/parsec-vdd-LICENSE.txt`.
- Use: optional external virtual display. The driver is installed separately by the user with administrator rights; TVShow talks to its IOCTL interface. It is not required for ordinary casting.
- The driver installer remains subject to Parsec's own license terms; no ownership is claimed.

## VB-CABLE 46 (optional; original archive bundled in `drivers/` for manual installation)

- Project: https://vb-audio.com/Cable/ (VB-Audio Virtual Cable, Vincent Burel). Donationware.
- The original, unmodified official archive `VBCABLE_Driver_Pack46.zip` is included at `dist/TVShow-Sender/drivers/` (and `packaging/drivers/`) for the user to extract and install manually. TVShow does not invoke its installer or integrate it into any automated installation procedure. Its readme prohibits integrating the package into another software installation procedure without the author's agreement; the archive is provided as-is with attribution to VB-Audio / Vincent Burel. Users may instead download it from https://vb-audio.com/Cable/. See `readme.txt` inside the archive for the author's terms and disclaimer.
- Use when the user wants an independent virtual playback device as TVShow's WASAPI loopback source. Windows default audio routing is not changed by TVShow.

## Android / .NET

- The Android receiver uses only the Android framework APIs (no AndroidX or other third-party libraries).
- The Windows sender uses the .NET runtime and Windows Forms; self-contained .NET runtime files are bundled by `dotnet publish --self-contained` under the MIT license of .NET.

No warranty is provided. Use only on networks and devices you are authorized to use.
