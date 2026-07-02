# Screenshotter - engineering notes

Living log of decisions and non-obvious findings. The full roadmap lives in the approved plan
(`~/.claude/plans/we-want-to-make-hashed-cloud.md`); this file records what was learned while building.

## Stack (confirmed)

- **.NET 9** (`net9.0-windows`) - the machine has .NET 9 + .NET 10 SDKs (no .NET 8). Targeting .NET 9.
- **WinUI 3** (Windows App SDK) shell + **Win2D** editor canvas + **Vortice.Windows 3.8.3** for
  DXGI / Direct3D 11 / Direct2D / WIC and **DXGI Desktop Duplication** capture.
- Windows 11, unpackaged exe. Build/run is x64 (`PlatformTarget` in `Directory.Build.props`).

## Solution layout (so far)

```
Screenshotter.sln
  src/Screenshotter.Core      - PixelRect (physical-pixel geometry; handles negative virtual origin)
  src/Screenshotter.Capture   - CaptureEngine, DisplayOutput, CapturedFrame, PointerCapture,
                                CursorCompositor, DpiAwareness, PngWriter (spike-only encoder)
  tools/Screenshotter.CaptureSpike - M0 console runner (saves virtual-desktop.png next to the exe)
```

## M0 - capture spike: DONE ✅

Validated on the real rig that DXGI Desktop Duplication via Vortice works end-to-end:
captured **11520×2160** = three native-4K (3840×2160) monitors stitched into one image, with
**DISPLAY3 at a negative origin (−3840)** placed correctly on the left, no stretching, sharp text.
RowPitch-honoring readback is correct (no skew). Visually verified.

Approach (deliberate for M0): each output is acquired and read back to system memory individually,
then assembled into one virtual-desktop BGRA canvas - correctness-first, works on single- and
multi-GPU rigs. The zero-readback **GPU-stitch** path (keep the composed frame as an
`ID3D11Texture2D` for the overlay to sample) is M1's job; the **WIC** production encoder is M2's.

### Test rig (current dev machine)

3 × 3840×2160 monitors at **150% scale**, laid out left→right as DISPLAY3 (x=−3840), DISPLAY1
(x=0, primary), DISPLAY2 (x=+3840). All adapter 0 (single GPU), landscape. Great mixed-coordinate
test: native 4K textures, fractional-but-uniform 150% scaling, and a negative virtual-desktop origin.

### DPI awareness finding (important, non-obvious)

DXGI desktop coordinates are only in the same physical-pixel space as the captured textures when the
process is **per-monitor DPI aware**. A DPI-unaware/system-aware process sees a 4K@150% monitor as
2560×1440 desktop coordinates while its duplicated texture is the native 3840×2160 - a mismatch that
misplaces and overruns the canvas (this crashed the first spike run).

Observed in this .NET 9 **console apphost**: the process is established as **PerMonitor V1** before
managed code runs (`SetProcessDpiAwarenessContext(PER_MONITOR_AWARE_V2)` returns ACCESS_DENIED - it
cannot be upgraded at runtime), and a hand-rolled manifest declaring `PerMonitorV2` (even with the
`<supportedOS>` Windows-10 block) did **not** flip it to V2. **PerMonitor V1 is sufficient** here:
it already yields physical coordinates, and our overlay is fully self-drawn (no non-client chrome,
child-window DPI notifications, or auto dialog scaling), so V1 vs V2 is functionally irrelevant for
capture and the overlay. The WinUI 3 shell (M2) is expected to be **PerMonitorV2** via the Windows
App SDK - to be confirmed there.

Mechanism in code: `DpiAwareness.EnsurePerMonitorV2()` (runtime call, belt-and-suspenders) plus an
`app.manifest` declaring `dpiAwareness` + `supportedOS` (good practice; deterministic awareness).

### Known M0 follow-ups (not blocking)

- Cursor compositing (`CursorCompositor`) is implemented for all three DXGI shape types but was not
  visibly confirmed in the test capture (no shape delivered that frame). Verify in M1/M2.
- Rotated outputs are recorded but not yet un-rotated during stitch (rig is all landscape).
- Multi-GPU cross-adapter is handled by the per-output CPU readback path; GPU-stitch in M1 will need
  explicit per-adapter handling.

## M1 - region-selection overlay: DONE ✅

`src/Screenshotter.Overlay`: `Direct2DContext` (D3D11 + D2D + DirectWrite, offscreen target + readback),
`OverlayRenderer` (snapshot, dim, un-dimmed selection hole via axis-aligned clip, accent border,
dimension readout, crosshair, nearest-neighbor magnifier loupe), `OverlayState`, `Win32` interop, and
`OverlayWindow` (borderless WS_POPUP spanning the virtual desktop, flip-model swap chain, drag-select).

Verified two ways:
- **Offscreen render** (`OverlaySpike`, default mode) composes the full scene to an offscreen target
  and saves `overlay-preview.png` - drew in ~6 ms at 11520×2160.
- **Live overlay** (`OverlaySpike live`) - dragged a real selection on the left, negative-origin
  monitor (`[-2189,261 1237x987]`), cropped and saved a pixel-sharp `region.png`. Confirms windowing,
  swap chain, input, negative-origin math, and mixed-DPI native-resolution capture all work.

### Findings

- A swap-chain back buffer is render-target-only (no shader-resource bind), so its D2D target bitmap
  must be created with `BitmapOptions.Target | BitmapOptions.CannotDraw` (the offscreen target, which
  also has `ShaderResource`, works without `CannotDraw`). `CreateBitmapFromDxgiSurface` returns
  `E_INVALIDARG` otherwise.
- `CreateOffscreenTarget` keeps `ShaderResource` so test readback works; the magnifier samples the
  same snapshot bitmap with `BitmapInterpolationMode.NearestNeighbor`.
- M1 renders the snapshot from a one-shot CPU capture uploaded to a D2D bitmap (reuses M0). The
  zero-readback GPU-stitch path is still a later optimization; current capture is ~280–390 ms and the
  overlay itself renders in single-digit ms.

### Deferred from M1 to the Output service (M2)

- Clipboard output (registered `PNG` + `CF_DIBV5` + white-composited legacy bitmap) and the WIC
  encoder live in the M2 Output service; M1 proved file output via the spike `PngWriter`.

## M2a - Output service: DONE ✅

`src/Screenshotter.Output`: `OutputService` (the after-capture pipeline), `ClipboardImage`
(registered `PNG` + `CF_DIBV5`; Windows synthesizes `CF_DIB`/`CF_BITMAP`), `FileNamePattern`
(token expansion + collision-free path), `AfterCaptureAction` `[Flags]`, `OutputSettings`.

Verified (`OverlaySpike output`): cropped a 1280×720 region → saved
`Pictures\Screenshotter\Screenshot_2026-06-28_09-06-46.png` (token naming works) AND copied to the
clipboard; `IsClipboardFormatAvailable` confirms an image is present. Saved PNG visually correct.

Reduced first cut per plan: registered `PNG` + `CF_DIBV5` only (opaque RGB via `PngWriter`).
Follow-ups: WIC encoder for JPEG/BMP + alpha PNG, white-composited legacy `CF_DIB`, `CopyFilePath`.

## M2b - integrated tray app: DONE ✅ (core)

`src/Screenshotter.App` (`Screenshotter.exe`, unpackaged): a background tray app. `TrayApp` owns a
message-only window with a global hotkey (**Ctrl+Shift+S**) and a system-tray icon + context menu
(Capture / Open folder / Quit); `Native` holds the Win32 interop. Triggering capture runs the full
pipeline: `CaptureEngine` → `OverlayWindow` → `Crop` → `OutputService` (save + clipboard) → tray
balloon.

Verified live: Ctrl+Shift+S captured a region, saved a token-named PNG and copied to the clipboard;
tray Quit exits cleanly (code 0). Two captures in one session crashed the first build - fixed below.

### Finding - per-instance window class is a trap

`OverlayWindow` is created per capture but the window **class** is process-global. The first build
registered the class with that instance's `WndProc` delegate, so the *second* overlay's messages
dispatched into the first (disposed) instance → `IDXGISwapChain.GetBuffer` NRE. Fix: register the
class **once** with a **static** `WndProc` that routes to `s_current` (safe because the overlay is
modal - only one is ever active). `TrayApp`'s window is a singleton so it's unaffected.

### M2 follow-ups (tracked separately)

- Capture modes beyond Region: Fullscreen / Active Window / Window picker / Monitor.
- JSON settings persistence (hotkey, folder, name pattern, format, after-capture flags) + a config UI.
- WIC encoder (JPEG quality / BMP / alpha PNG).

## Capture reliability fix (important)

DXGI Desktop Duplication's first frame on a **static** desktop comes back blank (earlier milestones
only worked because a game/video was animating). `CaptureEngine` now samples the composited canvas
and, if it's blank, falls back to a reliable **GDI BitBlt** of the whole virtual desktop (`Gdi.cs`)
- the same approach ShareX uses. Alpha is forced opaque for clean clipboard `CF_DIBV5`. Follow-up:
prefer the GPU duplication path when it does deliver a real frame (skip-first-frame / retry).

## M3 - annotation, folded into the overlay (ShareX-style): DONE ✅

Per user feedback, annotation lives **in the capture overlay**, not a separate post-capture window:
one surface where you draw on the frozen screen and select the crop. The shape model moved to
`src/Screenshotter.Editor` (no dependency on Overlay; Overlay references it); the standalone
`EditorWindow` was removed and its logic merged into `OverlayWindow`.

- Shape document (`ShapeDocument`): ordered list = z-order, current selection, explicit
  command/undo stack (`AddShapeCommand`/`DeleteShapeCommand`/`TransformCommand`).
- Shapes: rectangle (rounded), ellipse, line, arrow, freehand **pen**, **text** (DirectWrite, live
  typing), **step** badge (auto-numbered), **highlighter** (translucent fill). Select tool with
  8-handle move/resize + Direct2D-geometry-ish hit testing.
- Floating two-row toolbar (drawn in Direct2D, hit-tested): tools + Undo/Redo + Capture/Cancel on
  row 1; **colour palette + 3 stroke widths** on row 2 (applies to new shapes and the selection).
- Region tool defines the crop; **Confirm flattens snapshot + annotations within the region** into
  the output frame (translate -region origin, draw, read back) → save + clipboard.
- Right-click / Esc **abort the current drag** (region/shape/move/resize); with no active drag they
  cancel the whole capture. Tool hotkeys 1–8; Ctrl+Z/Y undo/redo; Delete removes the selection.
- App is now **WinExe** (no console window); fatal startup errors surface via MessageBox.

Verified: offscreen `shapes` render shows all 10 shape types correct; live capture flow works.

## M4 - redaction effects: blur / pixelate (live GPU effects)

`src/Screenshotter.Editor/Effects.cs`: `BlurShape` (Direct2D `Crop` → `GaussianBlur`) and
`PixelateShape` (`Crop` → `Scale` 1/N → `Scale` N nearest-neighbour). Both are rect-based (8-handle
resize) and sample `EditorDrawContext.Background` (the raw snapshot) so overlying annotations aren't
redacted. Cropping the input first keeps the effect cheap (only the region is processed). Toolbar:
**Blur** / **Pixel**. Verified offscreen: blur renders and is correctly positioned at its bounds.

Crop = the Region tool; highlight done earlier - so M4 (blur/pixelate/highlight/crop) is covered.

Feathered edges (so effects don't read as hard boxes): mask the effect through a blurred copy of the
crop's alpha via `AlphaMask`. Freehand **blur/pixelate brushes** (`FreehandBlurShape` /
`FreehandPixelateShape`) paint redaction along a stroke: the effect is clipped to the widened brush
geometry via `PushLayer` (geometric mask = `path.Widen(brushWidth)`), not a rectangle.

Also fixed: rect-shape draw/resize drifted when dragged in the inverting direction - `DragHandle`
now edits the RAW rect (anchor stays put) and the rect is normalized on release.

### Vortice effects API notes (non-obvious)

- Typed effects live in `Vortice.Direct2D1.Effects` (`GaussianBlur`, `Crop`, `Scale`), constructed
  with the `ID2D1DeviceContext`. Wire inputs with `SetInput(0, bitmap, true)` / `SetInputEffect(0, effect)`.
- `GaussianBlur.StandardDeviation`, `Crop.Rectangle` (Vector4 L,T,R,B), and the Scale factor is
  **`Scale.Value`** (Vector2) - NOT `Scale`/`ScaleValue`; `Scale.InterpolationMode` =
  `ScaleInterpolationMode.NearestNeighbor`. (Found by reflecting the package DLL.)

## Non-rectangular region crops: DONE ✅

`RegionSelection` (Overlay) models the crop as Rectangle / Ellipse / Freehand (lasso) and builds the
Direct2D geometry. The overlay dims everything then **un-dims inside the region geometry** (PushLayer
geometric mask), draws the region outline via `DrawGeometry`, and `Flatten` masks the snapshot +
annotations to the geometry - clearing to transparent so everything **outside the shape is
transparent**. `PngWriter` upgraded to **RGBA** (colour type 6) to preserve it. Toolbar: **Region**
(rect) · **Oval** (ellipse) · **Lasso** (freehand). Verified offscreen: ellipse region → elliptical
RGBA PNG, transparent outside.

## Settings persistence + quick capture modes: DONE ✅

`AppSettings` (App) persists to `%APPDATA%\Screenshotter\settings.json` (output folder, name pattern,
copy/save flags, hotkey modifiers+vk). Loaded at startup; the file is created on first run so it can
be edited (tray → "Open settings file"); restart to apply. The hotkey and after-capture flags now
come from settings. Tray menu adds quick **direct** captures (no overlay): **Fullscreen**, **Active
window** (DWM extended frame bounds, falls back to window rect), **This monitor** (under cursor).

## Settings window + per-mode hotkeys: DONE ✅

The app now uses **WinForms** for just the settings window (`SettingsForm` + `HotkeyBox`); tray + overlay
stay Win32/Direct2D. Entry point is `[STAThread] Program.Main`. `AppSettings` holds a `HotkeyBinding`
(enabled + MOD_* modifiers + vk) per mode - Region/Fullscreen/Active-window/Monitor - each defaulting
to Ctrl+Shift+S/F/W/M. The tray registers all enabled hotkeys (ids 1–4) and dispatches WM_HOTKEY by id,
so e.g. **Ctrl+Shift+W captures the active window without the tray stealing focus**. Tray → "Settings…"
opens the dialog (hotkeys unregistered while open so binding doesn't fire captures); Save re-registers
and rebuilds the output service immediately. `HotkeyBox` captures a combo via ProcessCmdKey/KeyDown.

## Capture latency: BitBlt is now primary ✅

Measured: the duplication path was always hitting the blank-first-frame fallback on a static desktop
(~450 ms, with a wasted full DDA read-back). `CaptureVirtualDesktop` now does **GDI BitBlt directly**
(~215 ms, ~2× faster, reliable, captures the current frame). The DXGI path is preserved as
`CaptureEngine.CaptureViaDuplication()` for a future GPU/continuous-capture option. BitBlt doesn't
include the mouse cursor - generally desirable for screenshots.

## Notification preview + WIC JPEG/BMP: DONE

The "Screenshot captured" balloon now shows a thumbnail of the shot.
`BuildThumbnailIcon` downscales the captured BGRA to a 128px HICON (CreateDIBSection + zeroed mask + CreateIconIndirect) and sets it as the balloon's `NIIF_USER | NIIF_LARGE_ICON` icon; the previous icon is freed on the next capture / on quit.

`WicImageEncoder` (Output) encodes JPEG/BMP via WIC: `CreateBitmapFromMemory(Format32bppBGRA)` then frame `WriteSource`, which converts BGRA to each container's format (24-bpp for JPEG).
PNG still goes through `PngWriter` (RGBA, also used for the clipboard).
Format is chosen in Settings (`ImageFileFormat` dropdown) and persisted; verified JPEG (105 KB) vs BMP (3600 KB) for the same 1280x720 region, JPEG visually correct.
Note for the Vortice WIC API: `CreateNewFrame(out var props)` (the `IPropertyBag2` type is in a non-WIC namespace, so let `var` infer it).

## Format/quality on the capture toolbar + JPEG quality: DONE

`ImageFileFormat` moved to **Core** so the overlay toolbar can use it. Toolbar row 2 now ends with
**PNG / JPG / BMP** + **Q60 / Q85 / Q95** buttons (the active format/quality highlight; a quality
button also flips the format to JPG since quality only applies there). The chosen format/quality is
read off the overlay after `ShowAndCapture` (`ChosenFormat` / `ChosenJpegQuality`), passed to
`OutputService.Process(..., format, quality)`, and promoted to the **session default** (it also
updates `_output.Settings`, so a subsequent fullscreen/window/monitor hotkey capture uses the same
choice). JPEG quality reaches WIC via `IPropertyBag2.Set("ImageQuality", q/100f)` before
`frameEncode.Initialize(props)`.

## Eyedropper (colour picker): DONE

Toolbar tool **Pick** (`EditorTool.ColorPicker`). Clicking reads the frozen snapshot pixel under the
cursor straight from `_frame.Pixels` (BGRA, frame-pixel space = canvas space) and makes it the active
stroke colour (and recolours the current selection, like the swatches). The crosshair + nearest-
neighbour magnifier follow the cursor for this tool so you can target an exact pixel.

## Un-premultiply readback: DONE

`Direct2DContext.ReadbackToFrame` now un-premultiplies the staged pixels (the offscreen D2D target is
premultiplied-alpha; PNG and the clipboard want straight alpha). Fully-opaque (a=255) and fully-
transparent (a=0) pixels are skipped, so opaque rectangular crops are untouched and only feathered /
shaped-region edges change - removing the faint dark fringe.

## M5 - scope resolved (HDR covered, secure-desktop out): DONE

With **BitBlt** as the primary capture path, HDR is handled for free: GDI returns the SDR-composited
image of an HDR display, so there is no FP16 scRGB tonemapping to do (that was a DXGI-Desktop-
Duplication concern). The remaining M5 item - secure-desktop / UAC capture - needs a privileged
`LOCAL_SYSTEM` helper service + IPC; per user decision it is **intentionally out of scope** (niche
capability vs. a SYSTEM service / attack surface). On the secure desktop, capture simply does nothing.

## Toolbar redesign - icons + dark theme + compact controls: DONE

Reworked the floating toolbar from text buttons into an icon toolbar with a dark theme.

- **Vector icons** (`ToolbarIcons.cs`, Overlay): every tool glyph is drawn as Direct2D geometry
  (stroked with a shared round-cap style; dashed for the region "marquee" tools) so the set is one
  cohesive family and stays crisp at any DPI - no raster assets. Region/Oval/Lasso are dashed
  rect/ellipse/blob; Select is a pointer; Pen is a squiggle vs. Highlight's thick swipe; Step is a
  numbered badge; Blur is a droplet, Pixelate a 3×3 mosaic, the brush variants add a wavy underline;
  Undo/Redo are curved arrows; Eyedropper is a pipette.
- **Dark theme:** translucent near-black panel + hairline border, light-grey icons, accent-tinted
  active button, subtle hover fill, group separators.
- **Row 2 is now compact controls,** not rows of buttons: a **colour swatch** that opens a pop-up
  (8×3 palette grid + a "Pick from screen" eyedropper that arms `EditorTool.ColorPicker`); a
  draggable **stroke-width slider** (1–24 px, snaps to 0.5); and a **format dropdown** (PNG/JPG/BMP).
  The Q60/Q85/Q95 quality presets are gone - JPEG quality lives in Settings.
- **Removed Capture/Cancel buttons:** releasing a region drag captures; Esc / right-click cancels
  (and now first closes an open pop-up). The standalone eyedropper tool button is gone (folded into
  the colour pop-up).
- `EditorToolbar` now emits `ToolbarItem`s (Icon / Separator / Color / Width / Format) and exposes
  `ColorRect`/`WidthRect`/`FormatRect` so the overlay can anchor pop-ups and map the slider.
- Verified offscreen: `OverlaySpike toolbar` renders `toolbar-preview.png` (panel + every icon + both
  pop-ups) for eyeballing the glyphs without launching the overlay.

Vortice gotcha: `ID2D1Factory.CreateStrokeStyle(props, dashes)` **NREs on a null `dashes`** even for a
non-custom dash style - pass `Array.Empty<float>()`.

## Style scoping + brush icon + contextual text row: DONE

- **Style changes apply to new shapes only.** `ApplyColor`/`ApplyWidth` no longer rewrite the selected
  (already-committed) shape - changing colour/width affects the *next* shape you draw. The one
  exception is the text **being composed** (`_editingText`): colour/font/size/bold/italic update it
  live, since it isn't committed yet.
- **Pen icon is now a paintbrush** (filled bristle head + handle) instead of a squiggle.
- **Contextual third row** appears only while the **Text** tool is active (`EditorToolbar.Layout` takes
  a `textRow` flag; the overlay re-lays-out on tool change and grows downward). It carries: a **font
  dropdown** (`Popup.Font`, each family previewed in its own typeface), a **size slider** (8-96 px with
  a numeric readout), and **B**/**I** toggles. State lives in a `TextOptions` (family/size/bold/italic)
  carried by `TextShape`, which now builds its DirectWrite format from those (weight Bold/Normal,
  style Italic/Normal). The design generalises - any future tool can opt into the third row.

## Polish pass + full settings: DONE

Correctness:
- **Shaped regions saved as JPG/BMP no longer get black corners.** `WicImageEncoder` now composites the
  BGRA frame over white before `WriteSource` (opaque pixels are untouched), so the transparent area
  outside an oval/lasso flattens to white instead of black. PNG still keeps real alpha via `PngWriter`.
- **JPEG quality is adjustable again** - it was orphaned when the toolbar Q-presets were removed; now a
  Settings field (and `OutputSettings.JpegQuality` flows through `BuildOutput`).

Overlay UX:
- **Cursor states** via `WM_SETCURSOR`: arrow over the toolbar/pop-ups, I-beam for the Text tool,
  crosshair on the canvas (the class cursor stays cross as a fallback).
- **Eyedropper auto-returns** to the previously active tool after one sample (`_toolBeforePicker`).
- **Full tool keyboard shortcuts**: number keys 1-0 follow the toolbar order (Region/Oval/Lasso/Select/
  Rect/Ellipse/Line/Arrow/Pen/Highlight), letters S=Step, T=Text, B/Shift+B=Blur(/brush),
  P/Shift+P=Pixelate(/brush), K=eyedropper. All guarded with `!Ctrl` so Ctrl+Z/Y still work.

Settings everywhere:
- `AppSettings` grew to cover essentially every knob (after-capture flags incl. ShowInExplorer +
  ShowNotification; overlay chrome: ShowCrosshair/ShowMagnifier/MagnifierZoom/MagnifierSize/DimOpacity/
  AccentColor/ToolbarScale; annotation defaults: DefaultTool/Color/StrokeWidth + Font/Size/Bold/Italic).
  Since `AppSettings` IS the JSON, every field is automatically file-editable; the dialog surfaces the
  common ones.
- The overlay reads an **`OverlayOptions`** (Overlay project; `AppShell.BuildOverlayOptions` maps
  settings → it, parsing `#RRGGBB` via `OverlayOptions.ParseColor`). Magnifier zoom/size, dim opacity,
  accent colour, crosshair/magnifier visibility, toolbar scale (folded into `_uiScale`), and the
  default tool/colour/width/text all come from there.
- **`SettingsForm` redesigned** into a tabbed dialog (Capture / Output / Overlay / Annotation) with
  colour-picker buttons (native `ColorDialog`), numeric steppers, the filename-pattern field + token
  hint, and a JPEG-quality field that enables only for JPG. Construction smoke-tested headlessly.
- **No tweakable left hardcoded.** The remaining magic numbers were lifted into `AppSettings` +
  `OverlayOptions`: step-badge radius, redaction-brush width, highlighter opacity, selection-handle
  size (UI), plus the colour-popup **palette** and the overlay **font list** (JSON-only - awkward in a
  simple dialog; the Annotation tab points at `settings.json`). The colour pop-up now lays out any
  palette length (8 per row), so a custom palette just works.

Also fixed a pre-existing CS0108 warning (`HotkeyBox.Capture` hid `Control.Capture` → renamed `CaptureCombo`).

## Settings window redesign - dark, toolbar-matching: DONE

The plain-grey WinForms tabbed dialog was rebuilt into a professional dark UI matching the Direct2D
toolbar. Design was chosen by a 3-way design panel (nav-rail vs segmented vs single-scroll); the
nav-rail won. Files: `Theme.cs`, `ThemedControls.cs`, `ThemedNav.cs`, `SettingsForm.cs`.

- **Fidelity rule (critical):** the toolbar composites translucent brushes over `#1F2126` at paint
  time, so `Theme` stores overlays as real `Color.FromArgb(a,…)` and paints them OVER the panel colour
  (`Theme.On(base, overlay)`) - never pre-baked to opaque (that drifts + wrong values). Tokens map 1:1
  to `OverlayWindow.CreateResources` (PanelBg `#1F2126`, `_icon` `#DEE0E8`, `_sliderFill` `#4D9EFF`,
  `_btnActiveBg` = accent@34%, etc.).
- **Shell:** native `FixedDialog` frame with a **dark caption** via `DwmSetWindowAttribute(20)`; a left
  **NavRail** (Capture/Output/Overlay/Annotation, accent pill + left-bar on the selected row) swaps
  four content pages; a footer with Save/Cancel. No TabControl (its headers don't dark-theme).
- **Owner-drawn controls** replace every native control that resists dark theming: `ToggleSwitch`
  (checkboxes), `ThemedSlider` (all NumericUpDowns - a 1:1 port of the toolbar slider, exposes the same
  decimal Value/Min/Max/Increment/DecimalPlaces), `FlatComboBox` + `ThemedPopupList` (ComboBox; font
  list previews each family), `ColorSwatchButton`, `ThemedTextField` (hosts the reused HotkeyBox),
  `FlatButton`, `SettingsCard`, `ThemedScrollPanel` (overlay thumb, no light native scrollbar).
- **Parity:** `LoadFrom`/`SaveTo` are byte-for-byte the same logic as before - only the member types
  changed. Every field still round-trips through `AppSettings`.

Gotchas:
- **WFO1000** (new .NET 9 WinForms designer-serialization analyzer) errors on public properties of
  code-only controls → disabled via `src/Screenshotter.App/.editorconfig` (`severity = none`).
- **`Control.DrawToBitmap` is unreliable** for verifying this (it skipped the docked footer and showed
  a light caption). Use **`PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT=2)`** on the shown window for a
  faithful capture (correct footer + dark caption). Handy for future WinForms visual checks.

Adversarial review (multi-agent, 12 confirmed findings) drove these fixes:
- **DefaultTool preservation:** a persisted tool not in the dropdown (e.g. `ColorPicker`) no longer
  silently resets to Region on the next Save (`_loadedDefaultTool` + representable flag).
- **Slider wheel:** `ThemedSlider` only eats the wheel when hovered and marks it handled, so wheeling
  over a slider no longer both nudges the value *and* scrolls the page.
- **Font leak:** `SettingsForm.Dispose` disposes the cached per-family preview fonts (guarding the
  shared static fallback).
- **FlatButton** composites hover/pressed/disabled fills over the actual parent surface (Panel/RailBg),
  not a hardcoded FormBg - fixes the wrong hover direction on Browse/Cancel.
- **ToggleSwitch:** focus ring inset so it's visible (was clipped outside bounds); Space toggles once
  on key-up (no auto-repeat flip-flop).
- **Popup:** clamps both axes to the work area; the combo ignores the click that dismissed its own
  dropdown (no reopen flicker). `ThemedTextField` inner padding now DPI-scaled. `OutputFolder` gets the
  same empty-guard as `NamePattern`.
- Known-limitation left as-is: `ThemedPopupList` sizes rows from the owner's DPI, so a dropdown that
  opens onto a *different*-DPI monitor could mis-size (fine on this uniform-150% rig).

## Settings button on the toolbar + rebrand to "Kap": DONE

- **Toolbar gear:** a Settings icon (vector gear - 8 teeth + body ring + hub, `ToolIcon.Settings`) sits
  at the far right of the capture toolbar after Undo/Redo. Clicking it sets `OverlayWindow.SettingsRequested`
  and cancels the capture; `AppShell.DoCapture` then calls `OpenSettings()` (the overlay can't open the
  WinForms dialog itself - it's in the App project - so it signals back rather than nesting modal loops).
- **Rebrand to Kap:** display name is now "Kap" everywhere user-facing - tray tooltip/balloon, settings
  window title, fatal-error box, overlay window title. Storage moved to `%APPDATA%\Kap\settings.json`
  and the default output folder to `Pictures\Kap` (existing `Screenshotter` settings won't carry over -
  fine pre-release). The App assembly is renamed so the built exe is **`Kap.exe`** (`<AssemblyName>Kap</AssemblyName>`);
  internal namespaces/projects stay `Screenshotter.*` (code identity, not user-facing). Process name is
  now `Kap` (matters for `Stop-Process`).

## Kap app icon: DONE

`src/Screenshotter.App/kap.ico` - a **doodle "K"** (chunky, wobbly `AddCurve` strokes, round caps, a
soft sticker shadow) in deep indigo `#362C63` on a rounded pastel-lilac tile (vertical gradient
`#CFC6F9`→`#B7A4F2`, corner radius ~23%). Multi-res PNG-entry .ico (16/24/32/48/64/128/256), rendered
with GDI+. It's `<ApplicationIcon>` (embedded → Explorer/taskbar) and copied next to the exe so the tray
loads it via `LoadImageW(LR_LOADFROMFILE)` (replacing the generic `IDI_APPLICATION`). The generator was a
throwaway `--make-icon` mode (removed); to tweak the icon, re-add a GDI+ renderer with the above spec.

## Video recording (Kap becomes a recorder too)

User picked the full-featured path: **bundle FFmpeg** (MP4/GIF/WebM) + **system audio + mic**. Phased.

### Phase 1 - video-only MP4 pipeline: DONE ✅

`src/Screenshotter.Recording` (`ScreenRecorder`, `RecordingOptions`, `FfmpegLocator`). Continuous DXGI
Desktop Duplication of the monitor that contains the region → GPU-crop via `CopySubresourceRegion` (box
= `Vortice.Mathematics.Box`) → staging readback → BGRA frames **paced to a fixed fps on a capture
thread** (on a static screen the last frame is re-sent, so the timeline stays real-time) → piped as
`rawvideo bgra` to an **ffmpeg child process** (stdin) which encodes. `BuildArgs` already switches
libx264 mp4 / libvpx-vp9 webm / palettegen+paletteuse gif. `FfmpegLocator` prefers a bundled
`ffmpeg/ffmpeg.exe`, else PATH (dev box has ffmpeg 8.1 via winget).

App: **Ctrl+Shift+R** (`RecordHotkey`, id 5) toggles recording the **monitor under the cursor**; tray
menu gets a Record/Stop item; tray tip shows the recording state; `Quit` finalises an in-progress file.
`AppSettings` grew `RecordHotkey`/`RecordFps`/`RecordFormat`.

Verified end-to-end two ways: `tools/Screenshotter.RecordSpike` (1280×720 region → valid H.264, 30fps,
right duration) and the real app via a synthesised hotkey (recorded the 4K monitor → 3840×2160 H.264 @
**30fps sustained even at 4K** on this rig; libx264 veryfast kept up). Files land in `Pictures\Kap`.

Pipeline notes / gotchas:
- rawvideo BGRA over the pipe is ~1 GB/s at 4K@30 - fine here, but region recording (phase 2) and/or a
  hardware encoder (nvenc) matter for weaker CPUs.
- `Stop()` is synchronous on the tray thread (ffmpeg finalise is sub-second for mp4); revisit if a big
  GIF/webm finalise ever janks the UI.

### Phase 2 - region picker: DONE ✅

Reused the overlay's polished selection UI via `OverlayOptions.RegionPickOnly` (no toolbar/annotation;
force the Region tool; releasing the rubber-band sets `OverlayWindow.PickedRegion` in virtual-desktop
pixels and closes). `AppShell.PickRecordingRegion` runs it, then records that rectangle. Verified: a
dragged region recorded to a matching-dimension mp4 (1050×746 physical at 150% DPI).

### Phase 3 - system + mic audio: DONE ✅

`AudioPipe` (NAudio.Wasapi) bridges **WasapiLoopbackCapture** (system) and/or **WasapiCapture** (mic)
to Windows **named pipes** (`\\.\pipe\kap_sys` / `kap_mic`) that ffmpeg reads as raw-float inputs;
ffmpeg resamples + **`amix`** + encodes (AAC for mp4, Opus for webm). `ScreenRecorder` creates the
pipe servers, starts ffmpeg (which connects), then starts capture; on stop it EOFs audio then video so
ffmpeg finalises. Verified: mp4 with h264 + **aac 48k stereo**; webm with vp9 + opus. ffmpeg can't do
WASAPI loopback itself on Windows, which is why we capture it. (A/V sync is real-time-rate based; fine
in practice, tune with `-itsoffset` later if needed.)

### Phase 4 - formats + indicator + settings: DONE ✅

- **Formats**: MP4 (libx264/aac), WebM (libvpx-vp9/libopus), GIF (palettegen+paletteuse) - all verified.
- **Settings**: a new **Recording** nav page in the settings window (record-dot glyph) - record hotkey,
  format dropdown, fps slider, system-audio + mic toggles. `AppSettings` has RecordHotkey/RecordFps/
  RecordFormat/RecordSystemAudio/RecordMicrophone.
- **Indicator**: `RecordingIndicator` - a borderless, non-activating (`WS_EX_NOACTIVATE`), top-most dark
  pill (blinking red dot + elapsed + "◼ Stop"); click stops. Runs fine under the tray's raw message loop.

Recording is fully wired: **Ctrl+Shift+R** → region pick (with pre-record audio toggles) → record →
hotkey/click/tray/Quit stop → file in `Pictures\Kap` + notification. Tray has a Record/Stop item.

### Pre-recording setup toolbar: DONE ✅

The region picker (`OverlayOptions.RecordSetup`) draws a top-centre pill **inside the overlay's own
Direct2D loop** (no fragile second window) with **System audio** + **Mic** toggle chips (accent when on,
slashed glyph when off) and a "Drag to select the area to record" hint. Clicking a chip toggles it
before the drag; `OverlayWindow.RecordSystemAudio/RecordMicrophone` are read back after
`ShowAndCapture` and passed to `BeginRecording(region, sys, mic)` (seeded from settings, overridden per
recording). Glyphs (`DrawSpeakerGlyph`/`DrawMicGlyph`) are drawn inline so no recording concepts leak
into the shared icon set. Verified on the 11520×2160 (3×4K) rig: chip renders centred, clicking Mic
flips it on.

The toolbar also carries a **format dropdown** (MP4/GIF/WebM, reusing the overlay popup pattern -
`Popup.RecordFormat` + `RecordFormatPopupLayout`/`DrawRecordFormatPopup`, hit-tested via
`HandlePopupClick`) and an **fps stepper** (`− 30 fps +`, stepping through `{15,24,30,60}` via
`StepFps`). Format is carried as an int index (`OverlayOptions.RecordFormatIndex`) to avoid an
Overlay→Recording dependency; the App maps it to `VideoFormat` (`(int)`/`(VideoFormat)`, enum order
`Mp4,Gif,WebM`). `BeginRecording(region, sys, mic, fps, format)` uses the picker's choices, not the
persisted settings. Verified E2E: picking **WebM + 60fps** on the toolbar then dragging a region
produced a `.webm` (vp9, `60/1` fps, opus).

### Recording chrome (dim frame + control bar): DONE ✅

Replaced the plain pill with a real recording HUD (`RecordingChrome.cs`):
- **Dim frame** (`RecordingFrame`): a per-pixel-alpha **layered**, **click-through** window over the
  region's monitor - dims everything except the region (region stays bright) with an accent border.
  Built as a `Format32bppPArgb` bitmap (dim black@120, `SourceCopy`-cleared hole, accent border) pushed
  via `UpdateLayeredWindow`.
- **Control bar** (`RecordingBar`): an off-region owner-drawn pill - red dot + elapsed time, a
  **system-audio** toggle (speaker glyph) and **mic** toggle (mic glyph, slash when muted/off), and a
  **Stop** button. Placed just below the region; flips **above** if no room, or pins to the **top** if
  the region fills the screen.
- **Live mute:** `AudioPipe.Muted` writes silence instead of device samples, so toggling is instant.
  `ScreenRecorder` now **arms both** audio sources (when the device exists) muted per settings, and
  exposes `HasSystemAudio/HasMicrophone` + `SystemMuted/MicMuted` for the bar. (Trade-off: the mic is
  read while recording - OS mic indicator shows - even if muted; standard recorder behaviour.)
- **Not in the recording:** both windows call `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)`, so the
  dim/border/bar are visible on screen but **excluded from DDA/PrintWindow capture**. Verified by
  extracting a frame from a real recording - pristine live content, no dim/border/bar.
  (Side effect: capture APIs can't screenshot the chrome either - preview via a `SourceCopy` bitmap /
  a temporary `RenderMode` hook during dev.)
- **Abort/discard** button (trash glyph, red on hover) next to Stop → `ScreenRecorder.Abort()` kills
  ffmpeg and **deletes** the partial file (vs `Stop()` which finalises + saves). The pre-record setup
  toolbar also grew a **gear** → `SettingsRequested`/`OpenSettings()` (consistency with the capture HUD).

### FlatComboBox dropdowns fixed

Settings dropdowns (image/video format, tool, font) opened then **instantly closed**: `OnClick` did
`Open(); Focus();` - the `Focus()` re-activated the settings dialog, deactivating the just-shown popup
(`OnDeactivate → Close()`). Fix: focus **before** opening. Reproduced/verified in-process (a `--combotest`
harness that invokes `OnClick` then checks `Application.OpenForms` for the popup: `False` → `True`).

### HDR tonemapping actually implemented (`Hdr.cs`)

The "M5 HDR" milestone was never wired into real captures: the one-shot path is GDI **BitBlt**, which is
SDR-only and clips the HDR scRGB composition → HDR screenshots came out badly overexposed.
Fix: after the BitBlt, `CaptureEngine.OverlayHdrOutputs` re-captures each **HDR output**
(`IDXGIOutput6.Description1.ColorSpace == RgbFullG2084NoneP2020`) via Desktop Duplication and tonemaps it
over the canvas; SDR monitors and the no-HDR case keep the untouched BitBlt (zero regression, verified
~180 ms for a 3×4K capture).

Mechanics learned the hard way (probed on the live 3-monitor rig, primary = HDR 400-nit):
- Basic `DuplicateOutput`'s returned **format is the tell**: `R16G16B16A16_Float` = scRGB composition
  (HDR live) → tonemap; 8-bit = SDR composition → BitBlt already correct, return fast. (Forcing FP16 via
  `DuplicateOutput1` instead returned black for the full timeout on SDR desktops → an 800 ms stall on
  every capture; rejected.)
- DDA's first frame is an all-black **priming frame**; exclusive-fullscreen / MPO / independent-flip HDR
  also reads black. So: poll ~400 ms skipping blank frames; if only black, fall back to BitBlt.
- Tonemap (`Hdr.TonemapRowToBgra`): clamp negatives → normalise by **SDR white level** (from
  `DISPLAYCONFIG_SDR_WHITE_LEVEL`, default/clamped 200 nits) so SDR white = 1.0 → **filmic highlight
  rolloff on luminance** (knee 0.8, preserves hue) → sRGB encode. Verified via synthetic scRGB: 200-nit
  white → 247, 400-nit highlight → 255 (smooth), black → 0.
- **Not verifiable headlessly** (needs a live HDR window on the HDR display); the user verifies colour.
  Tunables if it looks off: SDR-white source and `Hdr.Knee`.

### Next (roadmap)

- Toolbar hover repaints the whole overlay; fine at 4K but could be dirty-rect limited later.
- Remaining M6 hardening: monitors added/removed mid-session, ruler tool, optional WGC single-window
  capture, broad real-app clipboard paste testing; recolour/re-edit existing annotations.
