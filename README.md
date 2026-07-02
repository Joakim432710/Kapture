# Kapture

A fast, GPU-accelerated screenshot, annotation and screen-recording tool for Windows.

Kapture captures and composites on the GPU (Direct3D 11 / Direct2D via [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) and DXGI Desktop Duplication), so the freeze-frame overlay and annotation canvas stay instant and pixel-crisp even across several 4K monitors in a mixed-DPI layout.
It takes the parts of ShareX that matter for everyday capture - region select, annotate, copy/save - and adds region screen recording, then moves all of it onto the GPU.

This is a clean-room implementation: it mirrors the behaviour and UX of tools like ShareX but shares no code with them.

## Features

- **Capture modes** - region (rubber-band on a frozen snapshot), fullscreen, active window, and per-monitor, all via silent DXGI Desktop Duplication (no yellow border, no consent prompt).
- **Mixed-DPI, multi-monitor correct** - a single Per-Monitor-V2 overlay renders 1:1 physical pixels across a 100%/150%/200% monitor mix, with a dimmed backdrop, crosshair, live dimension readout and a nearest-neighbour magnifier loupe.
- **Annotation editor** - rectangle, ellipse, arrow, line, freehand, text (DirectWrite), numbered step badges, highlighter, blur and pixelate redaction, and crop, with select/move/resize handles and undo/redo.
- **Screen recording** - record any region to **MP4** (H.264/AAC), **WebM** (VP9/Opus) or **GIF**, with **system audio + microphone** (mixed by ffmpeg), a live on-screen HUD (dim frame, elapsed time, mute toggles, stop/discard) and a pre-record setup bar for audio, format and fps - none of the chrome shows up in the recording.
- **Output** - encode once with WIC to PNG/JPEG/BMP, copy to the clipboard in transparency-preserving formats (registered `PNG` + `CF_DIBV5` + a white-composited legacy bitmap), token-based file naming, and configurable after-capture actions.
- **HDR & secure desktop** - HDR outputs are tonemapped to SDR so captures aren't washed out, and UAC/secure-desktop capture is supported.
- **Tray + hotkeys + settings** - lives in the system tray with global hotkeys and a dark, themed settings window.

## Download

Grab the latest build from the [Releases page](../../releases), unzip it, and run `Kapture.exe` - there is no installer.

Requirements:

- Windows 11 (x64).
- For **recording only**: [ffmpeg](https://ffmpeg.org/) on your `PATH`, or an `ffmpeg.exe` placed next to `Kapture.exe`.

## Default hotkeys

The defaults mirror ShareX's out-of-the-box Print Screen bindings:

| Action | Shortcut |
| --- | --- |
| Region capture / annotate | `Ctrl+PrintScreen` |
| Fullscreen capture | `PrintScreen` |
| Active window capture | `Alt+PrintScreen` |
| Record a region | `Shift+PrintScreen` |

Per-monitor capture is available from the tray menu; it has no default hotkey (ShareX doesn't bind one), but you can assign one in Settings.
All hotkeys, the output folder, formats and audio/recording options are configurable in Settings (right-click the tray icon).

## Build from source

Requires the [.NET 9 SDK](https://dotnet.microsoft.com/download) on Windows (x64).

```sh
git clone https://github.com/<your-account>/Kapture.git
cd Kapture
dotnet build Screenshotter.slnx -c Release
dotnet run --project src/Screenshotter.App -c Release
```

To produce a self-contained folder you can zip and share:

```sh
dotnet publish src/Screenshotter.App -c Release -r win-x64 --self-contained true -o publish
```

## Architecture

The solution is split into focused projects under `src/`:

- **Screenshotter.Core** - shared virtual-desktop model, coordinate math, enums and settings types.
- **Screenshotter.Capture** - DXGI Desktop Duplication, monitor/DPI management, cursor compositing and HDR tonemapping.
- **Screenshotter.Overlay** - the single Per-Monitor-V2 overlay window, flip-model swapchain and Direct2D selection/annotation UI.
- **Screenshotter.Editor** - the retained-mode shape document, command/undo stack and the annotation tools.
- **Screenshotter.Output** - WIC encoding, the clipboard format set and token file naming.
- **Screenshotter.Recording** - the ffmpeg pipeline, DXGI capture loop and WASAPI audio.
- **Screenshotter.App** - the tray app, global hotkeys, settings window and the recording HUD.

`tools/` holds small standalone spikes used while building the capture, overlay and recording paths.

## Built with

- [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) - Direct3D 11 / DXGI / Direct2D / WIC.
- [NAudio](https://github.com/naudio/NAudio) - WASAPI loopback and microphone capture.
- [ffmpeg](https://ffmpeg.org/) - video/audio encoding and muxing (not bundled).

## License

[MIT](LICENSE). Inspired by [ShareX](https://getsharex.com/); no ShareX code is used.
