# Grably 1.1 - the Daylight redesign and 14 new features

## Context

Grably 1.0.11 covers capture, annotation, recording, trim and live streaming. A comparison with Snagit, ShareX, CleanShot X, Screen Studio, Loom, Cap and the Windows Snipping Tool showed gaps, and the user picked 14 of them on 2026-12-07. The user also finds the app's look dated and chose the "A - Daylight" mock (https://claude.ai/artifact/CeE2seDzkiXJ8jfwd6nZwi, artboard `Main`): light by default, with the dark theme restyled to match.

Decisions already made with the user (do not reopen):

| Topic | Decision |
|---|---|
| Design | Daylight: soft light ground, large rounded cards, search pill, floating navy dock. Light default, dark kept |
| Capture | Pin to screen, delayed capture, colour picker and ruler, step capture, repeat last area and fixed sizes |
| Editor | Beautify, smart redact, combine images, more tools (spotlight, magnifier, stamps, watermark) |
| Recording | Draw while recording; captions and transcript. Not chosen: auto zoom, speed/zoom in trim |
| Captions | Whisper on the PC, model downloaded on first use; output is an SRT file and Library search. No burn-in, no transcript panel, no live captions |
| Sharing | Custom HTTP uploader only (ShareX style). After-capture actions with file name patterns, QR reader |

## How to work

- Each milestone below is one issue, one branch `<issue#>-<slug>` and one stacked PR (base = the previous milestone's branch), following the change-workflow skill: code review, `/bump-version patch`, commit, PR, never merge. Merge bottom-up with merge commits.
- Add a "Grably 1.1" section to [docs/PLAN.md](docs/PLAN.md) with this checklist in the first PR, tick items as PRs open, and record decisions under "Implementation notes". Remove "cloud upload and share links" from its out-of-scope list.
- Every feature gets a DevCli command or `--ui-snapshot` name, unit tests in Core, and "Manual checks" copied into [docs/RELEASE-CHECKLIST.md](docs/RELEASE-CHECKLIST.md). Update the command list in [CLAUDE.md](CLAUDE.md) and the feature list in [README.md](README.md) as they land.
- New packages (Whisper.net, ZXing.Net): read their XML docs in `~/.nuget/packages` before use, pin them in `Directory.Packages.props`, add them to `THIRD-PARTY-NOTICES.md`.
- Never log captured text, transcripts, typed keys, upload URLs or headers. No em dashes anywhere.

## Milestones

### D1. Daylight foundations and the Library
- New `src/Grably.App/Theme/Daylight.xaml` (tokens and styles), loaded by `ThemeController`, with a light and a dark set: ground `#F4F6FB`, cards white with 18 px corners and a soft navy shadow, text `#141A2E`, secondary `#5B6478`, navy `#243E8A`, orange `#F38120` (dark text on orange), dock `#16224F`. Dark set: same shapes on a deep navy-grey ground. Keep the existing explicit WPF-UI accent shades logic.
- Font: bundle Inter (OFL, static 400/500/600/700) as app resources; fall back to Segoe UI Variable.
- `Views/LibraryWindow.xaml` re-laid out as in the mock: top bar (logo, search pill with a Ctrl+K hint that focuses it, grid/list toggles, settings), chip-style sidebar (type and apps, counts), tiles as cards with a kind pill, grouped by day ("Today", "Yesterday", date) when sorted by date. Check VirtualizingWrapPanel 2.5 grouping support first; if it cannot virtualise groups, draw day headers as items.
- Floating dock at the bottom centre (in-window overlay): Capture (orange, shows its hotkey), Record, Go live (only when available, as today), then icon buttons for later milestones (hidden until their feature lands). Routes through `Shell/AppCommands`.
- Sort, tile size and list view stay; they move into a compact menu on the top bar.
- Verify: `--ui-snapshot Library|LibraryList|LibrarySmall|LibraryLarge|LibraryFiltered|LibraryEmpty` in both themes, read the PNGs and compare with the mock; existing Library view model tests pass.

### D2. Daylight for every other window
- Settings (one page stays; sections become cards on the ground, a sticky Save bar), editor (floating rounded toolbar and property bar), trim editor, pre-record and control bars, countdown, capture preview, scrolling panel, tray menu, dialogs. Only styles and layout change, not behaviour.
- Verify: every `--ui-snapshot` name in both themes; `tools/readme-images.ps1` re-renders README images; E2E `capture.ps1`, `editor.ps1`, `recording.ps1` still pass (window titles unchanged).

### F1. Capture quick wins: delay countdown, repeat last area, fixed sizes
- Delay: `ScreenshotSettings.DelaySeconds` already exists as a silent `Task.Delay` in `ScreenshotService.CaptureAsync`. Show the existing `CountdownWindow` (excluded from capture, Esc cancels via `RegisterTemporary`) and add "Capture in 3 / 5 / 10 s" to the tray and dock.
- Repeat last area: remember the last region (`PixelRect` plus monitor layout hash) in a new `settings.capture` state section that the Settings window never writes (like `settings.library`). New `HotkeyAction.RepeatLastArea` (no default), following the GoLive pattern (enum, `DefaultHotkeys`, `AppCommands.Execute`, `SettingsViewModel.HotkeyLabels`, tray item). Falls back to picking when the area is off-screen now.
- Fixed sizes: `RegionSelection` gets an optional `FixedSize`: the pointer carries a rectangle of that size (clamped to the desktop), click captures. Presets (1280x720, 1920x1080, custom) in Settings and the dock menu.
- Verify: `RegionSelectionTests` for fixed size; E2E `capture.ps1` gains repeat-area and fixed-size cases checking exact pixel sizes; `--ui-snapshot OverlayFixedSize`.

### F2. Colour picker and ruler
- `RegionSelection.Purpose` (Capture, PickColour, Measure) replaces the hint-only reuse where behaviour differs. PickColour: the loupe (already shows the hex in `OverlaySurface.DrawLoupe`) grows, click copies the colour and ends; Shift+click keeps picking. Measure: drag shows width, height and diagonal in pixels, with guide lines to the nearest edges; nothing is saved.
- Core `Imaging/ColourFormats` (hex, rgb, hsl; chosen format in Settings), last 8 colours kept in `settings.capture`. `HotkeyAction.PickColour` and `Measure` (no defaults), tray and dock entries.
- Verify: unit tests for formats; `--ui-snapshot OverlayPickColour|OverlayMeasure`; E2E clicks a known `SyntheticDesktop` mark and checks the clipboard.

### F3. Pin to screen
- `App/Capture/PinWindow`: borderless topmost image at its capture position, physical-pixel placement like `CapturePreviewWindow`; drag to move, wheel resizes, Ctrl+wheel opacity, double-click or Esc closes, context menu (copy, edit, save, lock = click-through, close). Pins are captured in screenshots and recordings (they are reference material), so no `ExcludeFromCapture`.
- `PinService` tracks pins (closed on exit; not restored). Entry points: `HotkeyAction.CaptureAndPin` (no default), preview window button, Library context menu, editor, dock.
- Verify: `--ui-snapshot Pin`; E2E pins a capture, `wait-window`, then a full-screen grab contains its pixels.

### F4. After-capture actions and file name patterns
- Keep `AfterCaptureAction` (what is shown). Add independent switches in `ScreenshotSettings`: copy image (exists), copy path, pin, upload (F5). `CaptureDelivery.Deliver` runs them in a fixed order after the save; each failure notifies and never loses the saved file.
- `CaptureNaming.Format(pattern, context)` in Core with tokens `{date}`, `{time}`, `{app}`, `{kind}`, `{width}`, `{height}`, `{n}`; invalid file characters stripped, empty result falls back to today's `Grably_...` name; `UniquePath` still adds `_2`. One pattern for screenshots and one for recordings, with a live example in Settings. Default patterns produce exactly today's names.
- Verify: unit tests (tokens, sanitising, reserved names, default equals the old name); E2E capture with a custom pattern.

### F5. Upload and share link (custom uploader)
- Core `Sharing/CustomUploader(HttpClient, UploaderConfig, ILogger)`, modelled on `YouTubeLiveClient.SendAsync` error handling: POST or PUT, multipart field or raw body, extra headers and form fields, link taken from the reply by JSON path or regex, optional deletion URL. Import of ShareX `.sxcu` files. Only the status code is logged.
- `UploaderStore` (DPAPI, own entropy, `<local>/uploader.bin`) holds the whole config because headers carry tokens, like `StreamKeyStore`. Settings card: endpoint, method, headers (masked), link rule, Test button. HTTPS required unless the host is loopback.
- "Share link" on the preview window, Library context menu (multi-select uploads one by one, with progress and cancel), editor, and the F4 switch. The link goes to the clipboard and is kept on the item (library schema 4: `share_url`), shown as a link badge.
- Verify: unit tests with `StubHttpHandler`; `grably-dev upload-test` runs a loopback server (reuse `LoopbackHttp`) and checks multipart, raw, headers, link parsing, failure messages and that no header reaches a log line.

### F6. QR code reader
- Add ZXing.Net (Apache 2.0) to Core; `Text/QrReader.Read(PixelBuffer)` returns every code with its text. "Capture text" also looks for codes: a found code is offered in a notification with Copy, and Open for http(s) links (never opened automatically; the full URL is shown). Editor "Copy text" appends codes too.
- Verify: `grably-dev qr --selftest` renders codes with ZXing's writer (plain, small, rotated, two in one image) and reads them back; unit tests.

### F7. Editor canvas, Beautify and new tools
- Document version 2 (`AnnotationDocument.CurrentVersion`), so older builds show the "newer Grably" message instead of a JSON error. Also make loading tolerant of unknown item kinds from now on (skip and warn once).
- `AnnotationDocument.Frame` (optional): padding, background (solid, two-stop gradient, presets), corner radius, shadow, optional watermark text and corner. `AnnotationRenderer.Flatten` and `EditorCanvas.View/MeasureOverride/ToImage` gain an output rectangle larger than the view area; annotations stay in image coordinates, the frame is drawn outside them. `EditorService.TextSource` and library sizes follow. A Beautify panel in the editor with presets and a "use for new captures" default.
- New kinds, each following the 16-step list the Blur and Step tools already walk (`AnnotationItems.cs`, `AnnotationEditor.cs` tool enum, `DefaultToolStyles`, `Create`, `ToolFor`, `AnnotationGeometry`, `AnnotationRenderer`, `EditorViewModel.Sync`, `EditorWindow` `Tools` array, `UiSnapshot.SampleEditor`, tests):
  - `SpotlightItem : IRectItem` - everything outside all spotlights is dimmed (one combined geometry).
  - `MagnifierItem : IRectItem` - a lens showing the original pixels under its centre at 2x to 4x, from the original `PixelBuffer` like redaction.
  - `StampItem : IRectItem` - built-in vector stamps (tick, cross, question, pointer, thumbs up, labels such as "Approved"), drawn as geometry so screen and export match.
- Verify: `AnnotationModelTests` round trip and version refusal, `AnnotationRendererTests` (output size with padding, spotlight dims outside only, magnifier pixels), `grably-dev render` stays byte-identical for version 1 documents, `--ui-snapshot Editor|EditorBeautify`, E2E `editor.ps1`.

### F8. Smart redact
- `OcrLine` gains `Words` (text and rectangle); `OcrService.ToLine` keeps the word boxes it now drops, and `OcrLayout.Join` maps them through strips and scale.
- Core `Text/SensitiveTextFinder`: emails, phone numbers, card numbers (Luhn), IBANs, IP addresses, long keys and tokens; works on adjacent words so split numbers are found. Returns rectangles with a kind.
- Editor "Smart redact": runs OCR on the original, adds a `RedactItem` per match as one undo step, and shows a bar to switch kinds off and choose blur or pixelate. Says plainly when nothing was found and that the user must still check.
- Verify: unit tests for the finder; `grably-dev ocr --selftest` extended with rendered emails and card numbers whose boxes must cover the text; renderer test that the pixels are redacted.

### F9. Combine images
- Core `Imaging/ImageCombiner`: vertical, horizontal or grid, gap, background, optional same-width scaling; inputs are the flattened images. Library multi-select "Combine" (mirrors `SaveSound_Click` and `LibraryActions.SaveSoundAsync`) opens the result with `EditorService.OpenImage` as a new picture.
- Verify: unit tests on sizes and pixels; `LibraryViewModelTests`.

### F10. Step capture
- `HotkeyAction.StepCapture` (no default). `StepCaptureService`: pick an area or window, show a small excluded panel (count, undo last, finish), run `InputMonitor(mouse: true, keyboard: false)` and on each click inside the area grab it with `ScreenGrabber.Grab` and keep the click point. Finish builds one guide with `ImageCombiner`, a numbered `StepItem` at each click, and opens it in the editor; "also save each step" is a setting. Capped at 50 steps.
- Verify: `grably-dev step-test` drives clicks with `InputSimulator` over its own test window and checks the step count, marker positions and guide size.

### F11. Draw while recording
- Compositor-drawn, like the webcam: an excluded, transparent WPF ink surface over the area collects strokes; Core `Recording/DrawTimeline` (thread-safe, screen pixels, recording-clock times; pen, highlighter, arrow, rectangle; optional fade; undo, clear) is read each frame; `OverlayRenderer.Draw` renders it with D2D path geometries through the existing map, so it works in recordings, streams and for moving windows. `RecorderOptions.Drawings`.
- Control bar gets a Draw button with colour and tool; `HotkeyAction.ToggleDraw` registered only while recording (like pause). Draw mode takes the pointer; Esc or the hotkey leaves it.
- Verify: `grably-dev effects-test` adds scripted strokes and checks their pixels in extracted frames, before and after a fade; `exclusion-test` covers the ink surface; `--ui-snapshot ControlBarDraw`.

### F12. Captions and transcript
- Engine: Whisper.net with its CPU runtime (check licence, native files and package layout first; confirm the self-contained publish and Velopack carry the natives). `Platform/Speech/Transcriber`.
- Model: `SpeechModelStore` downloads a multilingual model on first use into `<local>/models` (base about 150 MB by default, small about 500 MB as "better"), from a pinned URL with a pinned SHA256, resumable `.part`, progress, cancel; Settings shows size and a Remove button.
- Sound: `VideoTools.ExtractSpeechAsync` asks ffmpeg for 16 kHz mono PCM. The shipped build lacks a PCM muxer: add `s16le` (or `wav`) to the muxer list in `tools/ffmpeg/build.sh`, bump the build name to `grably-ffmpeg-9.0.2-3`, rebuild.
- Output: Core `Speech/Transcript` (timed segments) and `SrtWriter`. "Make captions" in the Library menu and the trim editor writes `<video>.srt` beside the recording; a trim export with captions maps times through `EditList.ToEdited` and writes its own SRT. Language: automatic or chosen. Setting "transcribe new recordings automatically", off by default.
- Search: library schema 5 adds `transcript` and rebuilds `items_fts` (the v3 migration pattern in `LibraryRepository.Migrations`). Renaming or deleting a recording moves or recycles its SRT.
- Verify: unit tests (`SrtWriter`, edit mapping, migration, search finds a spoken word); `grably-dev transcribe --selftest [--model path]` speaks a known sentence with Windows speech synthesis into a test video and expects most words back; `export --sample` still passes on the rebuilt ffmpeg; `ffmpeg.yml` runs on the build script change.

### R. Release 1.1.0
- `/bump-version minor`, release notes in `docs/release-notes/1.1.0.md`, README images and feature list, the release checklist walked through, tag `v1.1.0`.

## Order and dependencies

D1, D2, F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12, R. F5 needs F4's switches; F8 and F10 need F7's document version; F10 needs F9; library schema 4 lands in F5 and 5 in F12.

## End-to-end verification

```
dotnet build Grably.slnx -warnaserror
dotnet test --solution Grably.slnx --filter-not-trait "Category=Desktop"
dotnet test --solution Grably.slnx --filter-trait "Category=Desktop"
tests/E2E/capture.ps1, editor.ps1, scrolling.ps1, recording.ps1, streaming.ps1   # with GRABLY_HOME set to a scratch folder
grably-dev upload-test | qr --selftest | step-test | effects-test | transcribe --selftest | ocr --selftest | export --sample
Grably.exe --ui-snapshot <each window> --theme light|dark                           # read every PNG
```

Manual checks that will remain (go into the release checklist): the look on a real 100 % and 150 % display, pin and draw feel with a real mouse and pen, a real uploader endpoint, caption quality on real speech in English and Arabic, model download on a slow connection.
