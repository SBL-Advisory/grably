# Grably v1 - implementation plan

This is the plan the v1 build follows, approved on 2026-11-14. The status and the implementation notes below are kept up to date as milestones land; everything after them is the plan as approved (with the test command corrected, see the notes).

## Status

Each milestone is one GitHub issue and one stacked PR (each branch starts from the previous milestone's branch). Merge the stack bottom-up with merge commits.

- [x] M0 Logo and brand assets - issue #1, PR #2
- [x] M1 Scaffold - issue #3, PR #4
- [x] M2 Screenshot capture - issue #5, PR #6
- [x] M3 Annotation editor - issue #7, PR #8
- [x] M4 Library and Settings UI - issue #9, PR #10
- [x] M5 OCR and scrolling capture - issue #11, PR #12
- [x] M6 Recording engine, video only - issue #13, PR #14
- [x] M7 Audio and recording UX - issue #15, PR #16
- [x] M8 Cursor effects and webcam - issue #17, PR #18
- [x] M9 Trim editor and export - issue #19, PR #20
- [x] M10 Packaging, updates, release - issue #21, PR #22
- [x] M11 Hardening pass - issue #24, PR #25
- [x] Release 1.0.0 - issue #26 (release notes in `docs/release-notes/`, tag `v1.0.0`)
- [x] Release 1.0.2 - issue #32 (SBL colours and credit #28, another copy of Grably #30; tag `v1.0.2`)
- [x] Release 1.0.5 - issue #41 (default microphone and shared camera #34, RTMP streaming #36, go live on YouTube #38; tag `v1.0.5`)

After v1 (stacked PRs, like the milestones):

- [x] The default microphone and a camera a call is using - issue #34, PR #35
- [x] Live streaming engine (RTMP, live sound mix, ffmpeg with networking) - issue #36, PR #37
- [x] Go live on YouTube from the app (stream key, Settings, pre-live bar, live control bar) - issue #38
- [x] Go live on YouTube by signing in with Google (broadcasts made through the YouTube API, LIVE when YouTube says so) - issue #45
- [x] Library sidebar (type and app filters with counts), sorting, grid and list views, tile sizes - issue #47
- [x] Apps by name and icon (Store apps included), and the app kept through exports, frames and recovery - issue #49
- [x] Save a recording's sound only, as M4A (trim editor format, Library "Save sound only", a "Sound" type) - issue #51
- [x] A dragged area records exactly that area, not the window under it - issue #53
- [x] Release 1.0.11 (YouTube sign-in, Library layout, app names and icons, sound only, the dragged-area fix) - issue #56

## Grably 1.1

The 1.1 plan (the Daylight redesign and 14 features chosen on 2026-12-07) is in [PLAN-1.1.md](PLAN-1.1.md). Stacked PRs again, starting from `main` after 1.0.11.

- [x] D1 Daylight colours, shared styles and the Library - issue #58, PR #59
- [x] D2 Daylight for every other window - issue #60
- [x] F1 Delay countdown, repeat last area, fixed sizes - issue #62
- [x] F2 Colour picker and ruler - issue #64
- [x] F3 Pin to screen - issue #66
- [x] F4 After-capture actions and file name patterns - issue #68
- [x] F5 Upload and share link (custom uploader)
- [x] F6 QR code reader
- [x] F7 Editor canvas, Beautify and new tools
- [ ] F8 Smart redact
- [ ] F9 Combine images
- [ ] F10 Step capture
- [ ] F11 Draw while recording
- [ ] F12 Captions and transcript
- [ ] Release 1.1.0

Decisions made while building 1.1:

- **Daylight** (D1) is a colour set plus shared styles, on top of WPF-UI rather than replacing it. `Theme/DaylightLight.xaml` and `Theme/DaylightDark.xaml` hold the same keys (`Dl*Brush`, the card and dock shadows); `ThemeController.ApplyDaylight` swaps them whenever the WPF-UI theme changes, and `Theme/Daylight.xaml` styles (chips, round icon buttons, the orange action, the dock, the search pill) read every colour with `DynamicResource`. Daylight windows set `WindowBackdropType="None"` and the ground brush, so the look is the same on every PC instead of following the wallpaper through Mica.
- **Shadows** are drawn by a shape of their own behind the card or pill, never by an effect on the element holding text: WPF renders text under an effect without ClearType.
- **Font:** the mock used Inter; the app keeps WPF-UI's Segoe UI, which Windows 11 renders natively and which needs no licence notice or bundled files. The look comes from the colours, shapes and spacing.
- **Every window** (D2) uses the Daylight ground instead of Mica, and the Daylight colour sets also redefine WPF-UI's own `ApplicationBackgroundBrush`, card, stroke and text brushes, so WPF-UI controls match without restyling each one. A global implicit style for `ui:CardControl` in `App.xaml` broke its template (headers and backgrounds disappeared), so Settings keeps its card shape in its own window-level style. Each window's main action uses the orange action style (Capture, the editor's Save, the trim editor's Export, Settings' Save). The recording bars, the scrolling capture panel and the corner preview are see-through windows holding a rounded card.
- **Library:** no day groups. Grouping would stop VirtualizingWrapPanel from virtualising the grid, so the heading names what is shown ("GIFs from Google Chrome") and how many in what order instead. Sort and tile size moved into a popup under one button; Ctrl+K or Ctrl+F goes to the search, Esc there clears it. The dock also offers scrolling capture and Copy text, which hide the Library first like Capture.
- **Capture quick wins** (F1): the remembered area lives in a new `capture` settings section that `WithChangesFrom` never copies, like `library`, so the settings window cannot undo it. It is stored as "x,y,w,h" with a key naming every monitor's bounds, and is only repeated on the same layout and when it is still wholly on the desktop; otherwise the overlay opens with a notification saying why. A fixed size is centred on the pointer and pushed back onto the desktop at full size (cut only when larger than the desktop); dragging moves it rather than drawing a new area, and it is never a window pick, so a recording does not follow the window under it. The delay countdown shows over the work area of the monitor under the pointer and is excluded from the capture like the recording countdown. The Settings "Wait before capturing" delay applies to every screenshot hotkey; the tray and dock delays apply to region captures only.
- **Colour picker and ruler** (F2): `RegionSelection.Purpose` (Capture, PickColour, Measure) changes what the same overlay does instead of adding new overlays. Neither dims the screen while pointing, so colours look as they are, and neither snaps to windows. Picking: a click ends, Shift+click keeps going, Esc keeps what was already picked; the colours go to the clipboard one per line. Notifications say only "Colour copied", because tray messages are logged when no tray icon exists and colours come from the screen's content. The ruler's guides come from `EdgeFinder` on the frozen image (same colour within 12 per channel), so pointing inside a button measures it; measuring is always in adjust mode, Enter copies "W × H". The tray menu is now rebuilt whenever settings are saved, so new hotkeys, the fixed size and the recent colours show at once.
- **Pins** (F3) are see-through WPF windows (`AllowsTransparency`, needed for Ctrl+wheel opacity) placed in physical pixels with `ScreenPointer.PlaceTopmost` like the corner preview, so a pin covers exactly the pixels it was captured from at any scaling. They are not excluded from capture. Locking adds `WS_EX_TRANSPARENT` (`WindowActions.SetClickThrough`); a locked pin cannot be clicked, so "Unlock pins" and "Close all pins" are in the tray menu while they apply (the tray menu now also rebuilds when pins change). "Capture and pin" saves nothing; the other ways in pin an existing image. Images pinned from the Library or the editor go in the middle of the monitor under the pointer, shrunk to 80 % of it when larger.
- **File names** (F4): `CaptureNaming.Format` fills `{date} {time} {app} {kind} {width} {height} {n}` (any case); unknown tokens keep their text without the braces, characters Windows refuses (and control characters) are dropped, ends are trimmed of spaces and dots, names stop at 120 characters, and a reserved device name gets a leading underscore. The default pattern `Grably_{date}_{time}` gives exactly the old names. `{n}` is one running number in the `capture` settings section, shared by screenshots and recordings, and only goes up when a pattern uses it. Copying the path puts it on the clipboard as text beside the image (one clipboard item), so pasting into a text field gives the path and into an image app the picture. The after-capture order is save, clipboard, library, pin, then the editor, preview or notification; upload (F5) goes after pin.
- **Custom uploader** (F5): the whole uploader (address, headers, fields, link rules) is one DPAPI-encrypted JSON file, `uploader.bin` in the local data folder with its own entropy, like the stream key, because any part of it can carry a token. Settings shows header and field values masked, and a line left masked keeps its saved value. Link rules use ShareX's syntax (`{json:path}`, `{regex:pattern|group}`, `{response}`, `{filename}`, and the older `$json:...$`) so .sxcu files work unchanged; only image and file uploaders import, sent as a multipart form or a raw body (ShareX's URL-encoded form body is refused). The link must be an http(s) address. http is allowed only to this PC. Only the size and the status code are logged. A content header set in the uploader (Content-Type) replaces the file's own. The link is kept on the item (library schema 4, `share_url`); several items upload one after another, with Stop uploading in the tray while they run, and their links are copied together, one per line.
- **QR codes** (F6): ZXing.Net reads QR codes only (no other barcode kinds, to avoid false finds in text), with `DecodeMultiple`; that call ignores `TryInverted`, so a dark-mode code gets a second pass on the inverted image, and an image up to 1600 px that gives nothing is tried once more at twice the size for codes with 2-pixel modules. `AutoRotate` stays off (the QR detector finds codes at any angle, and turning the image made a capture without a code about six times slower), and images over 16 million pixels (long scrolling captures) are not searched. The two readers fail independently: one failing never loses what the other found. Capture text runs OCR and the QR reader together and also works without an OCR language when the area holds a code. The clipboard gets the codes first, one per line, then a blank line and the text. Tray notifications have no buttons, so instead of offering Copy and Open the code is copied and a link is shown in full (up to 200 characters) for the user to open themselves; Grably never opens it. Only counts are logged.
- **Beautify and new tools** (F7): a document is written as version 2 only when it uses a frame, a spotlight, a magnifier or a stamp, so everything else stays readable by 1.0 builds; a newer version is refused with the "newer Grably" message, and items of unknown kinds or with values this build does not know are skipped (counted in the size line and logged once), and an unreadable frame is dropped, instead of failing the file. The frame grows the output around the view area, so annotations keep their image coordinates; the background is a solid colour when `backgroundEnd` is null, which is written out explicitly so it does not come back as the default gradient. All spotlights are dimmed as one layer (where the lowest spotlight sits in the stack, so reordering one spotlight changes nothing) so overlapping ones do not darken each other, and only a spotlight's edge is clickable so what it highlights stays selectable. The magnifier reads the original pixels, like redaction, scaled nearest-neighbour, but only inside the crop and with every redaction drawn into it, so a lens never reveals what was hidden or cut away; with a frame, redactions are clipped to the picture. Stamps are vector shapes, and their words and ?/! are turned into geometry from Segoe UI each time, so the screen and the saved file match. Frame changes are one undo step per control (a slider drag, typing a watermark); the watermark is kept as typed and trimmed only when drawn. A scrolling capture never gets the new-capture frame, and if framing fails the plain screenshot is saved; a framed pin is placed so the screenshot sits where it was taken. "Use for new captures" is applied in `CaptureDelivery` before the file is written, and a project file is saved beside it so the frame stays editable. The tool buttons now wrap to a second row in narrow windows.

## Implementation notes

Decisions made while building, which take precedence over the plan text below:

- **Solution file** is `Grably.slnx` (the .NET 10 default format), not `Grably.sln`.
- **Tests** use xUnit v3 on Microsoft.Testing.Platform, opted in through `global.json`. The filter syntax is xUnit's, not VSTest's: `dotnet test --solution Grably.slnx --filter-not-trait "Category=Desktop"` (or `--filter-trait` to run only the desktop tests).
- **Win32 interop** is generated by Microsoft.Windows.CsWin32 from `src/Grably.Platform/NativeMethods.txt`; add API names there instead of writing `DllImport`s.
- **Package versions:** Microsoft.Extensions.* stay on the 10.0.x line to match the .NET 10 runtime, even though 11.0 packages exist.
- **H.NotifyIcon:** `TaskbarIcon.ForceCreate()` turns on Windows Efficiency Mode by default, which throttles the whole process; always call `ForceCreate(enablesEfficiencyMode: false)`.
- **Default hotkey conflict:** on the development machine `Alt+PrintScreen` (capture active window) is already registered by another app (Win32 error 1409). Registration failures are logged and kept in `HotkeyController.Registrations` so the M4 settings page can show them.
- **Isolated runs:** setting `GRABLY_HOME` puts settings, data and logs under one folder; tests, DevCli checks and end-to-end runs use it so the real profile is never touched.
- **Region capture finishes on mouse release** by default (like Snipping Tool). Resize handles, arrow-key nudging and Enter/double-click confirmation are the optional `screenshot.adjustBeforeCapture` setting; the recording overlay (M7) will use that mode. Clicking without dragging captures the hovered window, or the monitor when no window is under the pointer.
- **Full-screen capture** takes the monitor under the pointer. **Window capture** crops the frozen desktop to the foreground window's visible frame, so anything covering that window is included (what you see is what you get).
- **Overlay logic** lives in `Grably.Core/Capture/RegionSelection` (unit-tested state machine); the WPF overlay only draws it and feeds it physical pointer positions from `GetCursorPos`.
- **End-to-end checks** drive the real app with `grably-dev send-keys`, `wait-window` and `mouse` (which refuses to click unless a named Grably window is visible). Verified on a two-monitor 100 %/125 % setup: a drag across the monitor seam captures the exact pixel area.
- **Overlay pointer positions** come from each mouse event (`PointToScreen`), not `GetCursorPos`: a late-handled mouse-down otherwise starts the selection where the cursor has moved to (found by the M3 end-to-end run).
- **Editor logic** lives in `Grably.Core/Annotations/AnnotationEditor` (tools, gestures, selection, z-order, styles, crop, undo), unit-tested without WPF. The WPF `EditorCanvas` draws and forwards input; one `AnnotationRenderer` draws both the screen and the export.
- **Projects are created on first save,** not at capture time: until the image is annotated, the saved PNG is itself the original. A `.grably` zip holds `original.png`, `document.json` and `project.json` (the flattened image's path). `Grably.exe <file>` opens an image or project in the editor (forwarded to the running instance).
- **Blur and pixelate** are computed in Core (`ImageFilters`) from the original pixels, so redaction never reveals other annotations and re-renders identically.
- **Soft shadow** is drawn as three offset, very transparent copies of the shape (no bitmap effects), so it is identical on screen and in exports.
- **Last-used style per tool** is kept in `settings.editor.toolStyles` and saved when an editor closes.
- **Never losing or misplacing work:**
  - Tray Exit asks every edited editor first (`CloseCoordinator`) and aborts on Cancel, because WPF ignores Cancel during `Shutdown`.
  - Windows sign-out keeps unsaved annotations in their projects without asking.
  - Save only overwrites captures, Save as results, and project image paths inside a screenshots folder or recorded by Grably's own projects.
  - An opened image file is never overwritten: its first save is a Save as.
- **End-to-end scripts** live in `tests/E2E` (scratch copies get wiped between sessions). Run them after changes to capture or the editor.
- **Library** (`Grably.Core/Library/LibraryRepository`): SQLite with WAL and `PRAGMA user_version` migrations; a newer schema than the app knows is refused rather than guessed at. Search is an FTS5 external-content table over title, app, window title and OCR text, kept in step by triggers; each search word is a prefix match. File paths are unique (case-insensitive). An item has a file, a project, or both: annotations kept at sign-out for an image Grably may not overwrite become a project-only item.
- **`LibraryService`** keeps the library in step with captures, editor saves and kept projects, and owns the 360x240 JPEG thumbnails. Library failures are logged and never fail a capture or a save; opening the database is retried on the next use, and a damaged database (found on opening by `PRAGMA quick_check`, or by a query error) is moved to `library.db.broken-*`. A new library, on first run or after that, is filled from disk (`LibraryScanner`): every project (which records its image) and every image in the screenshots folders, so no annotations become unreachable. It only ever deletes thumbnails inside its own folder.
- **Library actions:** Delete sends the image to the Recycle Bin, then its project once the image is gone; for a file that cannot be recycled (network share, removable drive) Windows asks before destroying it, and an item whose image is kept keeps its project and stays in the library. An item open in an editor cannot be renamed or deleted. Rename also updates the project's image path and is undone if the library cannot be updated. The grid checks files in the background (network folders can be slow), keeps the selection across refreshes and shows up to 20,000 items.
- **Library layout** (#47): a sidebar filters by type and by the app a capture came from (`source_app`), each entry with its count; the type counts follow the chosen app and the app counts follow the chosen type, and an app with nothing left to show falls back to "All apps". Apps whose names differ only in case are one app, named as on its newest item; items without one (a whole screen, a file found on disk) are "Other", listed last. Sorting (date, name, size, type, app, length; items without an app or a length last either way) and filtering run in SQLite (`LibraryQuery`, schema 2 adds indexes on `kind` and `source_app`). The grid has three tile sizes, and a list view shows one row per item whose column headers sort. View, tile size and sort are saved in `settings.library` (not part of the Settings window, so saving it never undoes them); the type and app choice are not, so the Library opens on everything.
- **App identity** (#49): when a capture or recording has a window, `AppIdentityResolver` (Platform) names its app once, after the screen is taken: a Store app's window belongs to `ApplicationFrameHost`, so the app is the process of its child window from another process, named from its package (`AppInfo.GetFromAppUserModelId`); other apps are named by their executable's "File description" (what Task Manager shows), then the process name. Schema 3 adds `source_app_name` and rebuilds the search index to cover it, so "visual studio" finds VS Code captures. Grouping stays on the process name; an app is called by the name on its newest item that has one, so older items (saved without a name) take it too, in the sidebar, the list and the App sort. `AppSources` (App) keeps one 32 px PNG icon per app in `<data>/app-icons` (the executable's icon, or a Store app's logo), written once on the app's first capture; a generic icon shows until then. The app is carried where it was lost before: in `session.json` (a recovered recording keeps it), from a recording to its trim exports, and to a frame opened in the editor (kept on its first Save as). App and process names may be logged; window titles stay out of the log. Known limits: apps that share a process name (`java`, `python`, Electron apps renamed only in their window) are one app with one icon, and an icon once saved is kept (an app update's new icon is not picked up).
- **Sound only** (#51): `ExportFormat.Audio` cuts and joins only the sound (`atrim`/`concat v=0:a=1`, the picture never decoded) and encodes AAC 192 kb/s, as in the MP4s. The bundled ffmpeg has no `ipod` muxer (the one ffmpeg picks for `.m4a`), and does not need one: the export names the `mp4` muxer and sets the `M4A ` brand (`-brand`), which is what `ipod` writes, so `tools/ffmpeg/build.sh` is unchanged. The trim editor offers it as a third format (disabled for a recording without sound); the Library's "Save sound only" exports the whole sound of the chosen recordings, one after another, beside them. A sound joins the library as `LibraryItemKind.Audio` (stored as text, so no migration; an older Grably reads it as a screenshot) with a waveform thumbnail (`showwavespic`), its length and the recording's app, opens in the default player, and is never sent to text recognition. `VideoTools.ProbeAsync` reads a file with sound and no picture (`MediaInfo.HasVideo` false); the trim editor and the MP4/GIF exports refuse such a file. An export name whose `.part` is still being written counts as taken, so two exports never write one file; the Library's sound saves are asked about on quit like a trim window's export, and stopped (with their `.part` removed) at quit or sign-out.
- **Area or window** (#53): `RegionSelection.SourceWindow` is the window an area shows (clicked, or under a dragged area's centre) and only names the capture's app. `ClickedWindow` is set only when a window was clicked and confirmed unchanged; only that makes a recording or a live stream follow the window (`CaptureTarget.ForWindow`). A dragged, moved, resized or nudged area is recorded as that area, or as a whole monitor when it is exactly one.
- **After a capture** the options are: open the editor (default), a corner preview (`CapturePreviewWindow`: edit, copy, show in folder, drag the file out; it hides after 7 s unless the pointer is on it), or only copy and save.
- **Settings** edit a copy (`AppSettings.Clone`) until Save, which writes only the sections the window shows (`WithWindowSectionsFrom`) so changes made elsewhere meanwhile, such as editor tool styles, survive. While a shortcut box is listening Grably's own hotkeys are released (`HotkeyController.Suspend`), so pressing PrintScreen there records it instead of capturing; after recording the box stops listening. A shortcut needs Win, or two of Ctrl, Alt and Shift (one being Ctrl or Alt), unless its key is PrintScreen, Pause, Scroll Lock or F13-F24 (`HotkeyGesture.IsSafeAsGlobalHotkey`), so it can never take a letter, Ctrl+C or Alt+F4 from other apps. Save reports duplicate shortcuts and shortcuts another app owns; a taken PrintScreen shows a hint with a button to Windows' keyboard settings. Recording settings arrive with recording (M7).
- **Start with Windows** is the HKCU Run value `Grably` (`"<exe>" --background`). Settings only writes it when the choice changes, so saving settings from a development build never repoints an installed Grably's entry. At startup, when the value names another `Grably.exe` (another build folder, a portable or moved copy), a Release build points it at itself and logs both paths, so the copy the user last ran is the one that starts at sign-in; a Debug build only logs it (`StartupRegistration.Follow`, #30).
- **A second launch of a different `Grably.exe`** (#30) does not hand over silently, because an older copy would otherwise take every launch without anyone noticing (`Shell/RunningCopy`):
  - The same executable (full paths, ignoring case, both read with `QueryFullProcessImageName`) and every `--background` launch hand over as before.
  - The running copy is identified through its launch pipe (`GetNamedPipeServerProcessId`). That connection must carry a launch, because an empty one opens the Library in every version, so it sends `--background`, which every version ignores (`SingleInstanceGuard.FindPrimary`).
  - Since 1.0.2 the running copy also listens on a close pipe (`<launch pipe>.close`). A launch that finds none is talking to 1.0.1 or earlier and asks the user to quit that copy from its tray icon (or opens it). Otherwise it asks whether to close the running copy; that copy then asks the Exit questions (recording, export, unsaved editors), answers, and only then quits.
  - The new launch waits up to 2 minutes for the answer and 30 s for the exit, then takes the single-instance lock (retrying for 5 s). A refusal, a timeout or a lock taken meanwhile ends the launch with a message, so two copies never run.
- **OCR** (`Platform/Text/OcrService`) uses `Windows.Media.Ocr` in the user's profile languages. Windows OCR misses text in tall, mostly empty images long before its 10,000-px limit (a 10,000-px strip with one line returns nothing), so `Core/Text/OcrLayout` reads every image in overlapping strips of at most 2,000 px, enlarges narrow images 2x strip by strip, and keeps each line from the one strip that owns its centre. Recognised text is never logged.
- **Text features:** Capture text picks an area (the overlay with its own hint, `RegionSelection.Hint`) and copies its text. The editor's Copy text (Ctrl+Shift+C) reads the original image inside the crop, not the annotations. `TextIndexer` reads library screenshots in the background, newest first. It reads each file into memory and closes it at once, so saves, renames and deletes never wait on it, then decodes it with Windows imaging: whole up to 16 Mpx, strip by strip beyond. It stores `ocr_text` (empty means read, nothing found) only if the item has not changed since it was read. An editor save clears the text so it is read again. `screenshot.makeTextSearchable` turns it off. OCR calls are serialized strip by strip, so a user's text capture never waits long behind indexing.
- **Scrolling capture** (`ScrollingCaptureService`) turns the wheel over the centre of the picked area. After each turn it waits for the area to change (apps repaint late) and then to settle. It adapts the number of notches so each step moves about half the area, waits for held modifier keys (Ctrl or Shift would zoom or scroll sideways), and stitches off the UI thread.
- **`Core/Imaging/ScrollStitcher`** compares rows on a band of columns without the scrollbar strip. Rows count as the same only when nearly every pixel matches: sampled columns made lines that differ in one digit ("Line 001", "Line 004") look identical, so sticky bands grew into the content and the capture stopped after one step (found in review; `ScrollStitcherTextTests` covers it with rendered text). A quick search on sampled columns proposes offsets, and full rows confirm them. A match tolerates up to 15 % differing rows (a hover highlight, a caret) and ignores single-colour rows, preferring the expected distance when repeating content allows several. Sticky headers and footers appear once.
- **Scrolling capture endings:** the bottom of the page (no movement twice), Esc or Stop, the pointer leaving its resting spot, a held key, repeated mismatches (it steps back and halves the step first), or 30,000 px. Early endings are explained in a notification. The status panel sits outside the area and is excluded from capture (`SetWindowDisplayAffinity`).
- **Known limit:** apps that scroll by fractional device pixels (browsers at 125 % scaling) re-render text slightly differently at each position. Such pages may stitch with mismatches, to be checked in the M11 hardening pass.
- **ffmpeg** (until M10) was the LGPL v3 shared build `n9.0.2-39-g7adfbe40dc` from the FFmpeg-Builds month-end release of 2026-10-31, pinned in `tools/fetch-ffmpeg.ps1`; that script stays for quick developer setups. Since M10 the shipped one is Grably's own minimal build (see "Minimal ffmpeg" below). Either is copied next to `Grably.exe`, `grably-dev` and the tests. `FfmpegLocator` uses it, an explicit override, or PATH only with `GRABLY_FFMPEG_ALLOW_PATH=1`.
- **Encoders** are chosen by a real 5-frame encode at the output size (`EncoderProbe`), in the order NVENC, QSV, AMF, Media Foundation, then HEVC, then smaller sizes. OpenH264 was dropped from the plan's list: Cisco's patent licence covers only Cisco's own binaries, not one built into ffmpeg, and Media Foundation (part of Windows) is the licensed software fallback. On the development machine NVENC and AMF are listed but fail, and QSV wins. Quality options come from `ffmpeg -h encoder=...` (QSV `-global_quality`, Media Foundation quality mode, OpenH264 a bitrate from the pixel rate).
- **Recording engine** (`Platform/Recording`):
  - Capture: Windows.Graphics.Capture copies each frame into its own texture.
  - Compositor: a thread draws frame N at time N / fps with Direct2D (crop, scale, letterbox).
  - Readback: the GPU video processor converts to NV12 (BT.709, limited range); BGRA is read back when it cannot.
  - Writing: a buffer pool of about 128 MB feeds ffmpeg's stdin. Late frames are repeated (`FramePacer`), and when the encoder falls behind the newest frame is repeated instead of read back, so the duration always matches the clock.
  - Output: a Matroska intermediate in `sessions/{id}`, remuxed to MP4 with `+faststart`.
- **COM and WinRT interop** for capture is in `WinRtInterop.cs`: function pointers on the COM vtables (IGraphicsCaptureItemInterop, IDirect3DDxgiInterfaceAccess) and a raw-pointer `CreateDirect3D11DeviceFromDXGIDevice` import. CsWin32's projection would hand back its own COM types where the device is a Vortice object.
- **Licensing of the shipped ffmpeg (settled in M10):** the FFmpeg-Builds package bundles about 40 libraries whose licences would need notices and, for LGPL and MPL parts, source. Grably ships its own minimal LGPL build instead (below).
- **Recorder robustness:**
  - Stop never hangs: a writer stuck on a full pipe gets ffmpeg killed, and what was written stays playable.
  - Dispose joins the worker threads before freeing GPU objects.
  - A capture callback racing Dispose is a no-op.
  - The recorder raises `Failed` when ffmpeg dies mid-recording.
  - A failed start leaves no orphaned ffmpeg and no "recording" session.
  - Odd sizes are cropped by a pixel, never resampled.
  - Window titles go into the session only, never the log.
- **Capture exclusion works for layered WPF windows** (checked first, as planned, by `grably-dev exclusion-test`): `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` keeps both layered and opaque windows out of GDI screenshots and Windows.Graphics.Capture recordings. So the control bar, countdown and area outline are ordinary WPF windows; the outline also sits just outside the area.
- **Recording clock** (`Core/Recording/RecordingClock`): one pausable clock on the performance counter in 100-ns ticks, the unit of WASAPI's packet timestamps. The frame pacer runs on it, and every audio packet is placed on the timeline by its own capture timestamp (`AudioTimeline`). Gaps (loopback sends nothing during silence, a device switch) become silence, drift beyond 20 ms drops the overlap, and packets captured during a pause are left out. This replaces the plan's end-of-recording drift correction: tracks are already on the clock.
- **Audio** (`Platform/Recording/AudioCapture`): NAudio 3.3's `WasapiRecorder`, whose packets carry the QPC timestamp. Tracks are forced to 48 kHz stereo float (Windows converts) and written raw (`*.f32`), so a crash loses nothing and there is no 4 GB limit. Devices are always opened by id (`WithDevice`). With no device chosen, or a chosen microphone that is unplugged, the Windows default is used and followed: the stream reopens when the default changes (checked every second). NAudio's stream routing (`WithDefaultDeviceStreamRouting`) is not used: its recorder can only be built asynchronously, and `Build()` always threw, so the default microphone never recorded before #34. Mute writes silence. A source that cannot start becomes a warning, and the recording goes on.
- **Mux:** video stream-copied, tracks mixed with `amix normalize=0` and a limiter, AAC 192 kb/s, `apad` + `-shortest` so the video decides the length, `+faststart`.
- **Sync, measured with `grably-dev synctest`** (a white flash and a 1 kHz beep at the same recording times, from a generated track that travels the same path as WASAPI packets):
  - 10 s: audio 1 to 9 ms from video.
  - With a 2-second pause: the pause is left out of the duration and sync is unchanged.
  - The real WASAPI latency on speakers is a manual check.
- **Recording flow** (`App/Recording/RecordingController`):
  - Picking: the overlay picks the target. A clicked window is recorded as a window (followed if it moves), a whole screen as a monitor, anything else as a region on one screen.
  - Before recording: the pre-record bar has PC sound, microphone with a live level, effects, camera, fps, Record and Cancel. The countdown runs while the encoder is probed, so recording starts the moment it ends.
  - The microphone and camera each have a menu to pick the device (saved like the Settings choice). A device that fails turns its switch off, says why in its label and tooltip, and is logged. That "off" is not saved as the user's choice (`DeviceChoice.Remembered`), so the device is tried again next time (#34).
  - While recording: the control bar has the timer, pause, mute, stop and discard. The pause hotkey is registered only while recording, and the tray shows the recording icon.
  - When stopped: the MP4 is saved to the videos folder (`Grably_yyyy-MM-dd_HH-mm-ss.mp4`) and added to the library with a thumbnail and duration, the session folder is removed, and the trim editor opens on it.
  - Interrupted recordings: sessions with a video but no saved MP4 are offered at startup (save, delete, or ask again).
  - Library: recordings open in the trim editor, GIFs in the default viewer.
- **Interruptions and errors:**
  - Exit asks to stop and save a running recording. Sign-out closes the recording files properly; the recording is offered back at the next start.
  - The recovery prompt has explicit Save / Delete / Later buttons, and Delete uses the Recycle Bin.
  - A saved session records its `outputPath` before it is removed, so it is never saved twice.
  - An audio source that fails to start, or a failed output-device switch, becomes a warning instead of aborting the recording or crashing Grably (the switch is retried every second).
  - A failure after the recorder started stops and saves it, never leaving it running invisibly.
  - Discard pauses while it asks.
- **Audio timestamps:** a packet with no or an absurd timestamp is taken to end now. Quiet tracks are filled with silence as time passes (up to 300 ms behind), never in one huge write when sound returns.
- **Settings merge** became value by value (`AppSettings.WithChangesFrom`): the Settings window applies only what it changed, so pre-record bar choices made while it was open survive.
- **Recording visibility:** the screenshot overlay and the corner preview are also excluded from capture, so a screenshot taken mid-recording is not in the video. WPF-UI's styles gave plain windows a minimum size, which made the small panels (scrolling capture, preview, recording bars) far too big; they now set `MinWidth`/`MinHeight` to 0.
- **Cursor effects:**
  - `Core/Recording/EffectTimeline` keeps clicks and keys on the recording clock: a ring grows for 550 ms; a caption shows for 1.6 s and fades for the last 0.3 s, and typed letters build a word.
  - The pointer highlight is a ring, so the pointer keeps its colours.
- **Keys never leak typed text:** `KeystrokeFormatter` ("shortcuts only") takes what the user's own keyboard layout types for the key (`KeyText`, from `ToUnicodeEx` with flag 4 so dead keys still work). It shows only Ctrl/Alt/Win chords and keys that never type. Anything that types text, anything with AltGr (right Alt, which Windows reports as Ctrl+Alt: AltGr+Q is @ on German keyboards), numpad keys and Alt codes are left out. Found in review: a US-only key list let these through.
- **Input comes from Raw Input, not hooks** (`Platform/Input/InputMonitor`): a message-only window with `RIDEV_INPUTSINK` on its own thread, used only while a recording with clicks or keys runs.
  - Raw Input is told after the fact: nothing the user does waits for Grably. Low-level hooks would stall input during a GC pause, and Windows silently removes hooks that time out.
  - Held modifiers are followed from the input stream itself (left and right separately), since asking the keyboard later is wrong for quick shortcuts.
  - Keys count only while the window in front overlaps what is recorded, and clicks only inside it.
  - Keys are never logged.
- **Overlays** (`Platform/Recording/OverlayRenderer`) are drawn by the compositor in Direct2D, mapped from screen pixels through the capture's crop and scale. A window target's frame is read each frame with one DWM call, outside the GPU lock, so effects follow a moving window. DirectWrite comes with `Vortice.Direct2D1` (there is no separate 3.x package).
- **Webcam:**
  - `WebcamSource` uses WinRT `MediaCapture` with a BGRA frame reader, at least 24 fps and up to 1280x720.
    - Alpha is forced opaque, padded rows are packed, and three buffers are reused in turn.
    - It falls back to shared, read-only access when another app has the camera. Any step of the exclusive attempt can be where that shows (opening, setting the format, starting the reader), and with a call holding the camera Windows can report the exclusive reader as started yet never deliver a picture. So an exclusive opening must give a picture within 2.5 s, or it is released and the camera opened shared (#34). `grably-dev devices --hold-camera` checks this with a second process holding the camera.
    - Any failure leaves the camera out with a clear message (privacy permission, in use) and never stops the recording.
  - The camera opens with the pre-record bar, so the bubble can be placed before recording and does not delay the start.
  - The same frames feed the on-screen `WebcamBubble` and the compositor. The bubble is a mirrored circle or rounded rectangle in three sizes, draggable and excluded from capture. The compositor draws the picture centre-cropped into a geometry mask where the bubble is.
- **Testing without the user's devices:** `grably-dev effects-test` records the test pattern with scripted pointer, click and shortcut input and a generated camera picture (`SyntheticWebcam`), then checks each effect in frames from the video. `grably-dev devices` opens every real microphone and camera and checks that sound and pictures arrive.
- **Measured on the development machine (Intel QSV, 3440x1440 at 125 %):** 30 fps native with no drops and 9.5 ms per frame; 60 fps native with 1 late frame in 8 s; the BGRA fallback keeps up at 30 fps after 3 start-up drops. Test-pattern colours come back within 2 levels on both paths. Captures have no yellow border: borderless capture is granted to the unpackaged app.
- **UI snapshots** for the Library, Settings and the empty Library use throwaway sample data in a temporary folder, never the user's library: `--ui-snapshot Library|LibraryEmpty|Settings|SettingsConflict`, and the Library's other looks with `LibraryList|LibrarySmall|LibraryLarge|LibraryFiltered` (these never read or change the saved view). `--ui-snapshot Trim` makes a 12-second test video with a tone (needs the bundled ffmpeg) and shows it with two edits, a selection and the playhead on an exact frame.
- **Trim editor** (`App/Trim`):
  - Edits are an `EditList` (Core) of kept parts in the recording's own time. Trimming, cutting and moving a handle each return a new list, so undo and redo walk a list of versions. The recording file is never changed. Saved edits reopen as one step on top of the whole recording, so undo still brings back what was cut.
  - A trim handle dragged outwards brings that end back (`EditList.WithEnds`); cuts in between stay.
  - Edits and the playhead snap to frame starts (`VideoFrames`). When paused, the preview is the exact frame from ffmpeg: seeked a quarter of a frame early, a BMP through a pipe, at most 1600 px wide, the last 30 kept. So what is on screen is exactly where an export cuts. While scrubbing, the newest wanted frame is decoded next and the ones passed over are skipped.
  - Playback uses `MediaElement`, followed every 15 ms; it jumps over a removed part when the next tick would land in it, so removed frames do not show. If Windows cannot play the file, the window still steps through it frame by frame.
  - Closing the window stops its ffmpeg work (frames, thumbnails, sound wave), so the video is free for a rename or delete at once.
  - The timeline's thumbnails (keyframes only past two minutes) and sound wave (square-root scale, so quiet sound shows) are made by ffmpeg each time the video opens.
  - Edits are saved after every change in `<local>/trims/<hash of the path>.json`. They are ignored when the video's length has changed, follow a rename in the library, and are deleted with the video.
  - A recording opens in the trim editor when it is saved and from the library. "Edit this frame" sends the full-size frame to the image editor as a new picture.
  - Decoded pictures are copied out of their decoder (`BitmapConversion.Decode`): a frozen `BitmapFrame` still belongs to the thread that decoded it, and cropping it on the UI thread throws.
- **Export** (`Platform/Recording/VideoExporter`):
  - Always re-encoded: each kept part goes through `trim`/`atrim`, then `concat`, so cuts are exact to the frame. MP4 uses the probed encoder and AAC. GIF gets its own palette (`palettegen` in diff mode, Bayer dithering) and has no sound.
  - The picture is cut half a frame before each edit, between two frames. Recordings pass through Matroska, whose time stamps are whole milliseconds, so frame 1 sits at 0.033 s, before 1/30 s; cutting at the exact time started a third of all cuts one frame late (found in review). Sound is cut at the exact times.
  - Exports go next to the recording as `..._edited.mp4` or `.gif` and join the library; GIFs are listed as GIF items.
  - Progress comes from `-progress pipe:1`. The file is written as `name.mp4.part` and renamed when complete, so a crash or sign-out never leaves a broken video under the real name. Cancelling, closing the window or quitting kills ffmpeg at once and removes the part; closing or quitting during an export asks first, and sign-out stops it without asking.
  - Checked with `grably-dev export`: exports of the test video and of a QSV test-pattern recording are the kept length to the millisecond, at full size and 720p, and GIFs decode. The test video is made through Matroska like a recording, and each part of an export starts on exactly the recording's frame at its cut, including cuts on frames 1, 31 and 277.

- **Minimal ffmpeg** (`tools/ffmpeg/build.sh`, run in Docker by `tools/ffmpeg/build.ps1` and in the release workflow):
  - The unmodified FFmpeg 9.0.2 release, cross-compiled with MinGW-w64 in a digest-pinned `ubuntu:24.04` image. Every source is pinned: SHA256 for tarballs, commits for git tags.
  - Configured with `--disable-everything --disable-autodetect`, LGPL 2.1 or later. It enables only:
    - the hardware and Media Foundation encoders
    - AAC, MPEG-4 (test videos), PNG, BMP and GIF
    - Matroska, MP4, GIF and image pipes
    - the filters, lavfi sources and bitstream filters Grably uses
  - Its extra libraries are permissive:
    - zlib and libvpl, linked in statically
    - nv-codec-headers 12.2 (NVIDIA drivers from 550; newer headers would need newer drivers) and AMF headers 1.5.2 (the minimum for ffmpeg 9)
    - the MinGW runtime, linked statically, so only Windows system DLLs are imported. The script fails if anything else is.
  - 14 MB instead of about 180 MB, so the installer went from 145 MB to 86 MB. Licences (including the MinGW-w64 runtime's) and `BUILD.txt` (versions, configure line) ship next to it.
  - The build records its script's SHA256 (`BUILD-SCRIPT.sha256`). `build.ps1` reuses a build only while `build.sh` is unchanged, and `pack.ps1` refuses one made by another version of it.
  - Anything new Grably asks of ffmpeg must be added to the lists in `build.sh`. Building it showed two gaps:
    - the lavfi test sources need the `wrapped_avframe` decoder
    - the `metadata` filter links against libavformat without declaring it, so `grably-dev synctest` now reads brightness from `showinfo` instead of `signalstats`
  - All checks pass on it: encoders (QSV and Media Foundation here), `record --pattern` colours, `export --sample` with frame-exact cuts, GIF, `synctest` with a pause (within 1 ms), `effects-test`, the unit tests and the Trim snapshot.
- **Packaging** (`build/pack.ps1`):
  - A self-contained win-x64 publish, with LICENSE and the notices, packed by Velopack (`vpk` 1.2.161, a local dotnet tool).
  - The package id `SBLAdvisory.Grably` installs to `%LocalAppData%\SBLAdvisory.Grably`, away from Grably's data folder, with a Start menu shortcut only. Uninstalling never touches the user's library.
  - The script refuses the developer ffmpeg (`-AllowDevFfmpeg` only for local tries).
- **Updates** (`App/Shell/UpdateService`):
  - `VelopackApp.Build().Run()` runs first in `Main`. Its uninstall hook removes the start-with-Windows entry.
  - Velopack's own install-at-startup is off. A downloaded update is installed only once the single-instance lock is held (`UpdateService.InstallPendingAtStartup`). Found in review: otherwise a second launch, which only hands its arguments to the running Grably, would swap the files under it mid-recording.
  - Checks run 30 seconds after startup, then every 12 hours (30 minutes after a failure) while the setting is on, and on request from the tray and from Settings (About).
  - A newer version downloads in the background. The tray item then becomes "Restart to update to X". It runs the usual exit questions (recording, unsaved editors, exports), then hands the update to Velopack's updater, which installs it and restarts Grably in the background. If the user doesn't restart, it installs at the next start. The "ready" balloon is never shown during a recording.
  - `GRABLY_UPDATE_FEED` points updates at a folder or URL instead of GitHub Releases, for testing. Failures are logged and shown only when the user asked.
- **Release** (`.github/workflows/release.yml`, on a `v*` tag matching `<Version>`):
  - The ffmpeg job builds the minimal ffmpeg.
  - The tag is checked against `<Version>` first.
  - The Windows job:
    - builds and tests
    - runs the fresh ffmpeg through `grably-dev export --sample` as a GIF (MP4 too when the runner has an H.264 encoder)
    - downloads the previous release for a delta (none for the first release)
    - packs and uploads a draft release
    - attaches the exact FFmpeg source tarball (LGPL) and only then publishes. A failed step stops it, and a re-run can finish a half-made release.
  - `ffmpeg.yml` rebuilds ffmpeg and runs the same check on pull requests that change its build script.
- **Checked with `tests/E2E/install.ps1`:**
  - Setup installs 0.1.10, which starts, finds 0.1.1010 in a local feed and downloads it.
  - Starting it again installs 0.1.1010 first.
  - Uninstalling removes the app, the shortcut, its Installed apps entry and its start-with-Windows entry, and leaves the user's data. The script puts back a developer's own start-with-Windows entry.
  - A silent Setup does not start the app; a normal one does.
- **About** in Settings says Grably uses FFmpeg under the LGPL and has a Licenses button that opens the installed `THIRD-PARTY-NOTICES.md`.
- **SBL colours and credit (1.0.1, #28):**
  - Grably's teal became the colours of Strategies Beyond Limits (SBL), its builder. `tools/brand/build_brand.py` draws the logo in SBL navy `#243E8A` and orange `#F38120`; recording red is unchanged.
  - **UI accent:** SBL navy, set as WPF-UI's four accent shades explicitly in `ThemeController`. WPF-UI 4.3 fills buttons with the Primary shade in the light theme and the Secondary shade in the dark one, and picks the text on the accent from the brightness of Secondary. So the light theme fills with navy itself (white text), and the dark theme with the light navy `#8FA6E8` (black text). Deriving the dark shades from navy, as WPF-UI does by default, gave a greyish `#818EB5`.
  - **Marks drawn over screenshots and video** are orange (`ThemeController.Mark`): selection outlines and handles, the editor's crop and text box, the trim selection, handles and sound wave, and left-click rings in recordings. Right-click rings are a light navy, so red still only means recording. The overlay's size label and loupe are navy.
  - **Credit:** "Built By" and SBL's logo at the end of Settings link to `AppInfo.CreditUrl`. SBL's own PNGs live in `assets/brand/sbl/` (not generated). `ThemeController` puts the one for the current theme in the `SblLogo` application resource on every theme change: white on dark, colour on light.

- **Hardening (M11).** The manual checks of PRs #4 to #22 are collected in [RELEASE-CHECKLIST.md](RELEASE-CHECKLIST.md), and what could be automated was. Two defects turned up and are fixed:
  - **A closed window did not end its recording.** The recording ran on with its last picture until stopped by hand. Windows' capture-item Closed event did not arrive when the recording was started from a thread without a message loop. `ScreenCaptureSource` now also checks every 250 ms that the window still exists. `grably-dev window-test` records its own test window while it grows, is minimised, restored and closed: it ends 0.17 s after the close, keeps the minimised stretch, and shows the picture throughout.
    - Found in review: a window closed while recording was still starting was reported before anyone listened. The controller now checks `IsSourceClosed` right after subscribing. A close after Stop or Discard no longer claims the recording was saved, and a listener failing on the timer thread can no longer crash Grably.
  - **A crash a few seconds into a recording left an empty file.** The Matroska muxer kept up to five seconds (a cluster) in memory, and the start of the file in its write buffer. The recording now closes a cluster every second and flushes after every packet (`-cluster_time_limit 1000 -flush_packets 1`), so a crash loses about a second. `grably-dev recovery-test` kills a recording mid-way and saves it as the startup offer does: 3.2 of about 4 seconds come back.
  - **OCR:** the self-test now reads dark-theme, small, dim and button text. White text on a blue button at 12 px loses punctuation ("0.1.5" as "O. 1.5"); 13 px and up is read correctly. Grey contrast-stretched input and 3x enlargement did not help (3x made it worse), so neither was kept.
  - **Copy text** reads only the crop (`EditorService.TextSource`, unit-tested).
  - **Library:** recordings show a play mark with their length, and GIFs show "GIF".
  - **README:** screenshots rendered by Grably itself (`--ui-snapshot LibraryShowcase|Editor|Trim`, `tools/readme-images.ps1`), never from the screen.
  - **Encoders above 4096 px:** on this Intel machine QSV H.264 fails, and Grably picks Media Foundation's software H.264 before hardware HEVC, as planned. Whether it keeps up on a real 5K monitor is on the checklist; `bench --pattern` cannot tell, because its own GPU work is the limit at that size.
  - **Measured with a projector driver active:** recording was much slower (12 to 25 fps at 1920x1200) than in M6, with the old ffmpeg as well. This is on the checklist rather than changed.

- **Live streaming to YouTube (after v1).** Decided with the user on 2026-11-28: the user pastes a **stream key** from YouTube Studio (no Google sign-in, so no Google Cloud project or app verification), and a local copy is saved by default, with a switch to turn it off.
  - **Engine (#36):**
    - One encode, split by ffmpeg's `tee` muxer into the stream (FLV with AAC over RTMP or RTMPS) and the usual video-only Matroska file (`FfmpegArguments.Stream`). The local copy of a live session therefore has the stream's bitrate.
    - The stream goes through the `fifo` muxer: packets queue on its own thread and are dropped rather than waited for, and it reconnects every 2 s after any error with no limit (`-fifo_options` at tee level, `use_fifo=1` only on the stream). The encoder and the local copy never wait for the network, and `onfail=ignore` keeps the local copy going if the stream fails for good. `tee` reads its output list with escapes, so the local path is written with forward slashes.
    - Live encoder settings (`VideoEncoder.LiveOptions`): constant bitrate, a keyframe every 2 s, no B-frames, H.264 only. The probe tests the live settings, and HEVC is never picked for a stream. Qualities (`StreamQuality`): 720p30 at 4 Mb/s, 1080p30 at 6 Mb/s, 1080p60 at 9 Mb/s.
  - **Live sound:** each `AudioTrackWriter` also hands its timeline-placed samples to `LiveAudioMixer`. `LiveAudioFeed` writes the mix 200 ms behind the clock to a named pipe that ffmpeg reads as raw 48 kHz stereo float, so sample N is recording time N / 48000, like frame N at N / fps. The track files are unchanged, so the local copy is muxed at stop as before. A muted microphone or silent PC adds silence, so the stream always has sound.
  - **Health (`StreamHealth`):** ffmpeg says nothing when RTMP publishing starts. So the stream counts as live once TCP has connected ("Successfully connected", verbose level) and 2 s of output have gone by without an error. Errors and the fifo's "Recovery failed" mean reconnecting, and "Recovery successful" means live again. Output alone proves nothing, since the fifo queues while connecting. With `tee`, ffmpeg reports no bitrate. YouTube accepts the connection for a wrong key and closes it at publish, so many failures without ever going live point to the key (`FailuresSinceLive`).
  - **Pause** is ignored while streaming: a live stream's time cannot stand still. Mute still works.
  - **The key never reaches a log:** `FfmpegProcess` masks secrets in every error-output line before keeping or passing it on (ffmpeg prints the URL in several places). `stream-test` checks every log line.
  - **ffmpeg build** `grably-ffmpeg-9.0.2-2` adds `--enable-network --enable-schannel`, the protocols `tcp,tls,rtmp,rtmps`, the muxers `flv,tee,fifo` and the `flv` demuxer (for the local check). It still imports only Windows DLLs. `build.sh` now fails when configure ignores a component name or a streaming component is off. Component flags are in `config_components.h`, not `config.h`.
  - **In the app (#38):**
    - **Stream key:** encrypted with DPAPI for the Windows user (`StreamKeyStore`, `ProtectedData` from the Windows Desktop runtime, with Grably's own entropy) in `stream-key.bin` in the local data folder. It is never in `settings.json` (plain text, roaming) or the log. Settings shows "Saved" and never the key, and Remove takes effect at once.
    - **Settings:** `StreamingSettings` (server, quality, keep a local copy) merges value by value like the other sections.
    - **Go live:** in the tray, a hotkey that is not set by default (going live by accident would be public), and a Go live button in the Library next to Record. The button shows only once a stream key is saved, and is checked again whenever the Library is activated (so saving or removing the key in Settings updates it). It runs the recording flow in a live mode. The pre-live bar swaps the frame rate for "Save a recording", since the quality sets the frame rate and size. The live control bar shows Connecting, LIVE or Reconnecting, with no pause or discard.
    - **Stopping:** the record hotkey or End stream stops. A kept local copy is saved like a recording; otherwise the session is deleted.
    - **Messages:** the user is told when the stream drops, comes back or stops. After 3 refusals without ever going live, Grably suggests checking the key (and that live streaming is turned on for the channel, which YouTube can take 24 hours to do the first time). Refusals while already reconnecting change no state, so this is also checked on the control bar's tick.
  - **Checked:** `grably-dev stream-test` streams to a local RTMP listener: H.264 and AAC, 2 s keyframes, sync within 15 ms, and a complete local copy. `--drop` kills the server mid-stream: reconnecting, then live again, and the local copy has no gap. `--no-local` writes no local file. RTMPS through Schannel to YouTube's ingest completes TLS and the RTMP handshake; YouTube then refuses a made-up key at publish.

- **Go live by signing in to YouTube (#45).** Decided with the user on 2026-12-06, reversing the stream-key-only decision above: going live with a stored key did not always work, and Grably could not see why, since it never talked to YouTube. Going live now works like Zoom's: sign in with Google in the browser and pick the channel there, then Grably makes the broadcast itself. The stream key stays as the second way (any RTMP service, and builds without a Google client).
  - **The Google client is not in the repository.** The user creates the Google Cloud project and its "Desktop app" OAuth client ([YOUTUBE-SETUP.md](YOUTUBE-SETUP.md)). The id and secret reach the build as the MSBuild properties `GrablyYouTubeClientId` and `GrablyYouTubeClientSecret`: from `build/youtube-oauth.props` (git ignores it) on a developer PC, from repository secrets in the release workflow. `Grably.App` keeps them as assembly metadata (`YouTubeClientConfig`). A build without them offers only the stream key. Google treats a desktop client's secret as not confidential, but it is still kept out of the source and the logs.
  - **Sign-in (`GoogleOAuth`, Core):** the authorization code flow for installed apps, with PKCE (S256) and a random state, scope `youtube`, `access_type=offline`, `prompt=select_account consent`. The browser comes back to `http://127.0.0.1:<free port>/`, served by a plain `TcpListener` (`LoopbackHttp`), so no administrator rights or URL reservation are needed, and each connection is answered on its own so a silent spare connection from the browser cannot hold up the real one. A reply with another state is answered and ignored. A sign-in waits at most 5 minutes; starting another abandons it. If the user unticks the YouTube permission, the sign-in is refused with an explanation.
  - **Tokens:** the refresh token and the channel are kept like the stream key: DPAPI for the Windows user with Grably's own entropy, in `youtube-token.bin` in the local data folder (`YouTubeTokenStore`). Access tokens stay in memory and are refreshed a minute before they expire, or once when the API refuses one. When Google refuses the refresh token (`invalid_grant`), the sign-in is forgotten, so the next Go live asks again. Sign out revokes the token at Google and deletes the file.
  - **The API (`YouTubeLiveClient`, Core):** Grably creates one reusable stream titled "Grably" (its ingest address and key) and reuses it. Each Go live inserts a broadcast with the title and privacy from the pre-live bar, "made for kids" from Settings, and auto-start and auto-stop on, then binds it to that stream. A broadcast that cannot be bound is deleted. Ending completes a live broadcast and deletes one that never went live, so a failed start leaves nothing in the channel. Errors become plain messages: live streaming not turned on, the daily quota, the sign-in expired, no channel. Only the call and Google's status code are logged, never a body, token or key.
  - **In the app:** Go live while signed out opens the sign-in in the browser and goes on to pick the area once it is done. The pre-live bar gets a row with the channel, the title (the last one, selected) and who can watch. The broadcast is made during the countdown, alongside the encoder probe; a failure stops the start with YouTube's reason. While live, YouTube is asked about the broadcast and its stream every 3 s until it is live, then about the broadcast alone once a minute. The bar shows LIVE only once YouTube says the broadcast is live (until then it shows Connecting, even if ffmpeg is connected). After 60 s without that, Grably says whether YouTube is receiving the stream. A broadcast ended in YouTube Studio ends the stream. On stop, the broadcast is completed; if that fails, auto-stop ends it.
  - **Settings:** "How to go live" (sign in to YouTube, or a stream key), shown only when the build can sign in. Signed in, it shows the channel with Sign out (which takes effect at once), who can watch and "made for kids". The stream key and server cards show for the stream key. Settings schema 2: a version 1 file whose server is not YouTube's keeps the stream key.
  - **Quota:** the project's default allowance is 10,000 API units a day, shared by everyone using the client. Going live costs about 115 units (the stream list 1, the broadcast 50, binding 50, about 14 for the status checks until live; 50 more the first time, for the stream), each minute live 1, and ending about 51. An hour-long stream is about 230, so about 40 a day fit. Ask Google for more before a wide release ([YOUTUBE-SETUP.md](YOUTUBE-SETUP.md)).
  - **Checked:** unit tests drive the sign-in through the real loopback listener with a stubbed token endpoint (PKCE, a forged state, a refusal, a missing permission) and the API client with stubbed replies. `grably-dev youtube-test` runs the whole flow against `fake-youtube`, a fake Google on 127.0.0.1, and a local RTMP server. `tests/E2E/youtube-live.ps1` drives the app against the same fake through `GRABLY_GOOGLE_ENDPOINTS`, which only Debug builds follow.

## The plan

Audience: the Opus agent that will implement this, working mostly unattended from a terminal in `d:\repos\grably`.

### Context

Grably is a new Windows 11 desktop app for taking screenshots, annotating them (arrows, shapes, text, blur and so on) and recording the screen to video, in the spirit of TechSmith Snagit/Camtasia. The repo (`https://github.com/SBL-Advisory/grably`) contains only a one-line `README.md`, so everything is greenfield. The goal of v1 is a free, open source (MIT), installable app with auto-update that a normal user can rely on daily for capture, annotate, record, trim and share.

Machine facts checked on 2026-11-14: .NET SDK 10.0.402 (and 9.0.306), Visual Studio 2022 and 18, Node 24, ffmpeg on PATH (a gyan.dev full build - GPL, includes libx264, must not be what tests or the shipped app use). No Rust. The dev machine is Intel-only graphics (QSV, no NVENC/AMF hardware) with a 3440x1440 display, so local runs exercise the QSV and software encoder paths only.

A design review with web lookups and local benchmarks was done on 2026-11-14; its findings are folded in below. Points it could not confirm are marked "verify".

### Decisions already made with the user (do not reopen)

| Topic | Decision |
|---|---|
| Stack | C# on .NET 10, WPF, x64, Windows 11 only (build 22000+) |
| Video scope | Record, then trim ends and cut out sections, export MP4 or GIF. No multi-track timeline in v1 |
| Always included | Region / window / full-screen capture, system audio + microphone, GIF export, annotation editor |
| Extras in v1 | Webcam overlay, cursor highlight + click ripples + keystroke display, scrolling capture, OCR, capture library with re-editable annotations |
| After a screenshot | Open the editor, with the image already on the clipboard and saved to the library (changeable in Settings) |
| Distribution | Free public release, installer + auto-update from GitHub Releases, no licensing system |
| Source | Public repo, MIT license |
| Branding | Design a proper logo first with the `logo-design:logo-design` skill, user picks a concept |
| Delivery | Stacked PRs, one per milestone, agent does not wait for merges |

### How to work

**Process.** Follow the user's `change-workflow` skill for every milestone (issue -> branch `<issue#>-<slug>` -> implement -> `code-review` skill -> version bump -> commit -> push -> PR written with `gh-pr-desc`, never merge, never commit to `main`). One deviation, approved by the user on 2026-11-14: branches are **stacked**. The first milestone branches from `main` with PR base `main`; every later milestone branches from the previous milestone's branch tip and its PR base is that previous branch, so each PR shows only its own milestone. Do not wait for merges, do not force-push, and fix earlier-milestone bugs on the current branch rather than rewriting older branches. Say in each PR body that the stack should be merged bottom-up with merge commits (squash-merging a stack causes conflicts above it).

**Writing rule.** The user's global rule: never use the em dash character anywhere (code, comments, UI strings, commits, issues, PRs, docs). Use " - ".

**Persist the plan.** In M1 copy this plan to `docs/PLAN.md` with a milestone checklist and tick items off as PRs open, so a fresh session can resume from the repo alone. Also create a project `CLAUDE.md` with build, test, run and DevCli commands.

**Verify APIs instead of trusting memory.** Several libraries have moved on (NAudio is at 3.x, WPF-UI at 4.x, Velopack 1.x, Vortice 3.x). Before using an API from one of them, read the package's XML docs or current README. Use the latest stable versions compatible with `net10.0`, pinned through central package management.

**Self-verification is a design requirement.** The agent cannot watch the screen, so every engine feature must be drivable from a console harness and checkable from files:
- `tools/Grably.DevCli` (console app, not shipped) exposes each capability as a command (list in "Verification").
- Check videos with `ffprobe -of json`, pull frames with `ffmpeg -ss T -i x.mp4 -frames:v 1 f.png` and look at them with the Read tool.
- `Grably.exe --ui-snapshot <Window> --out file.png` (Debug only) opens a window with sample data, renders its root visual with `RenderTargetBitmap`, saves and exits, so layouts can be reviewed as images.
- Anything that still needs a human goes into a "Manual checks" list in the PR body.

### Solution layout

```
Grably.sln
Directory.Build.props        nullable, implicit usings, warnings as errors, <Version>0.1.0</Version>
Directory.Packages.props     central package versions
src/Grably.Core/             net10.0 - no UI, no Win32: models, settings, edit list, ffmpeg arg builders,
                             scroll stitcher, library repository, naming, interfaces
src/Grably.Platform/         net10.0-windows10.0.26100.0 - Win32/WinRT/D3D: screen capture, monitors, windows,
                             hotkeys, input hooks, recorder, compositor, audio, webcam, OCR, ffmpeg process
src/Grably.App/              WPF exe (assembly name Grably): tray, overlays, editor, library, trim, settings
tools/Grably.DevCli/         console harness over Core + Platform
tests/Grably.Tests/          xUnit: Core unit tests, annotation render tests (STA), desktop tests tagged Category=Desktop
tools/fetch-ffmpeg.ps1       downloads the pinned lgpl-shared ffmpeg build, verifies SHA256, into src/Grably.App/ffmpeg/ (gitignored)
tools/bump-version.ps1       bumps <Version>; wrapped by .claude/commands/bump-version.md so change-workflow step 6 applies
build/pack.ps1               publish + Velopack pack
.github/workflows/           ci.yml (build + test), release.yml (tag v* -> pack -> GitHub Release)
assets/brand/                logo SVG master, .ico, tray icons
docs/PLAN.md, LICENSE (MIT), THIRD-PARTY-NOTICES.md
```

Libraries: CommunityToolkit.Mvvm, Microsoft.Extensions.Hosting (DI + lifetime), Serilog (rolling file), WPF-UI (Fluent windows, controls and compile-checked `SymbolIcon` names), H.NotifyIcon.Wpf (tray), Vortice.Direct3D11 / DXGI / Direct2D1 / DirectWrite, NAudio (WASAPI), Microsoft.Data.Sqlite, Velopack. All are MIT or Apache-2.0.

Cross-cutting rules:
- **Coordinates.** All capture geometry is in physical pixels of the virtual desktop (`PixelRect`, `PixelPoint` in Core). Convert to WPF DIPs only at the view boundary. App manifest declares PerMonitorV2 DPI awareness and Windows 10/11 `supportedOS`.
- **Target framework.** Windows-specific projects use `net10.0-windows10.0.26100.0`. Never use a `.1` revision of the Windows TFM: that opts into the CsWinRT 3 preview, which drops the `As<I>()` helper the capture interop relies on. Keep all WinRT/COM interop for capture in one file (`WinRtInterop.cs`) so it is easy to fix in one place.
- **Data locations.** Settings `%AppData%\Grably\settings.json`. Library DB, thumbnails, editable projects, recording sessions and logs under `%LocalAppData%\Grably\`. Outputs default to `Pictures\Grably` and `Videos\Grably`, named `Grably_yyyy-MM-dd_HH-mm-ss`. Give the Velopack package an id (for example `SBLAdvisory.Grably`) whose install folder cannot collide with the data folder - verify where Velopack installs.
- **App model.** Single instance (named mutex + pipe to forward a second launch), lives in the tray, custom `Program.Main` (needed for Velopack), main window is the Library.
- **Privacy.** No telemetry. Keystrokes from the keyboard hook are only ever drawn into video frames, never logged or stored.

### Component design

#### 1. Shell, tray, hotkeys, settings
- Tray menu: Capture region, Capture window, Capture full screen, Scrolling capture, Capture text, Record screen, Open library, Settings, Check for updates, Exit. Tray icon switches to a recording state.
- Global hotkeys via `RegisterHotKey` (with `MOD_NOREPEAT`) on a message-only window. Defaults, all rebindable: `PrintScreen` region, `Ctrl+PrintScreen` full screen, `Alt+PrintScreen` active window, `Ctrl+Shift+PrintScreen` scrolling, `Ctrl+Alt+T` capture text, `Shift+PrintScreen` start/stop recording, `Ctrl+Alt+P` pause/resume (registered only while recording). When registration fails (Windows 11 can reserve PrintScreen for Snipping Tool) show the conflict in Settings with a button that opens `ms-settings:easeofaccess-keyboard`.
- Settings (versioned JSON with migration): hotkeys, save folders, after-capture action, image format, include cursor in screenshots, capture delay, recording fps / resolution cap / quality, audio devices, countdown, cursor-effect and webcam defaults, start with Windows (HKCU Run), theme, last-used style per editor tool.

#### 2. Screenshot capture
- On trigger, grab the whole virtual desktop once with GDI `BitBlt` (`CAPTUREBLT`) into a frozen bitmap, then show one borderless topmost overlay window **per monitor** displaying that monitor's part of the frozen image at 1:1 device pixels. Never span one WPF window across monitors with different DPI; position each with `SetWindowPos` in physical pixels after `SourceInitialized`.
- Selection state is shared across overlays in virtual-desktop pixels; each overlay draws its own intersection, so a drag can cross monitors.
- Overlay features: dimmed surround, drag to select, resize handles, size label, magnifier loupe with pixel grid + coordinates + hex colour, arrow keys nudge by 1 px, Enter/double-click confirm, Esc/right-click cancel, hover window-snap (top-level windows in z-order via `EnumWindows`, bounds from `DWMWA_EXTENDED_FRAME_BOUNDS`, skip cloaked/minimised/own windows) so a click captures that window.
- The same overlay is reused with a mode flag for Screenshot, Record target, Capture text and Scrolling capture.
- Full-screen and active-window hotkeys skip the overlay and crop the frozen bitmap directly. Record the foreground window title and process name with each capture for the library.
- Result: clipboard gets the image (PNG stream plus standard bitmap format), file saved, library item created, editor opened - per the after-capture setting.

#### 3. Annotation editor
- **Model (Core, WPF-free, JSON-serialisable with `System.Text.Json` polymorphism):** `AnnotationDocument { Version, BaseSize, Crop?, Items[] }`. Item types: Arrow, Line, Rectangle, Ellipse, Pen (freehand), Highlighter, Text, Step (auto-incrementing numbered badge), Blur, Pixelate. Geometry is in base-image pixel coordinates; z-order is list order.
- **Rendering (App):** one `AnnotationRenderer` draws any item to a `DrawingContext`. The on-screen layer (a custom `FrameworkElement` with one `DrawingVisual` per item inside a zoom/pan host) and the flattened export (`DrawingVisual` -> `RenderTargetBitmap` at image pixel size, 96 DPI) both go through it, so export always matches the screen. Blur/Pixelate compute a cached bitmap from the base image pixels under their rect.
- **Interaction:** tool strip (Select, Arrow, Line, Rectangle, Ellipse, Pen, Highlighter, Text, Step, Blur, Pixelate, Crop), contextual property bar (colour swatches + hex + recent colours, thickness, opacity, fill, font, size, shadow), selection handles, move/resize, endpoint drag for arrows and lines, Shift to constrain, in-place `TextBox` for text editing, z-order, duplicate, copy/paste, delete, nudge, Ctrl+wheel zoom, Space-drag pan, fit/100%.
- **Undo/redo:** snapshot-based - after each completed gesture push the serialised item list (documents are tiny). Simple and hard to get wrong.
- **Crop:** non-destructive `Crop` rect on the document; export applies it; "Reset crop" restores.
- **Commands:** Copy, Save (overwrites the flattened library file), Save as PNG/JPG, Copy text (OCR), open image file, paste image from clipboard as a new document, drag the result out to other apps.
- **Re-editable projects:** each screenshot keeps a sidecar zip `%LocalAppData%\Grably\projects\{id}.grably` containing `original.png` and `document.json`. The library file is the flattened render.
- Default look: red stroke, 4 px, soft shadow. Shortcuts: V A L R E P H T N B X C, Ctrl+Z/Y/C/V/S/D, Delete.

#### 4. Library
- SQLite at `%LocalAppData%\Grably\library.db`, schema versioned with `PRAGMA user_version`. Table `items` (id, kind screenshot|recording|gif, file_path, project_path, thumb_path, title, source_app, created_utc, width, height, duration_ms, bytes, ocr_text) plus an FTS5 table over title, source_app, ocr_text.
- Library window (WPF-UI `FluentWindow`): filters All / Screenshots / Recordings / GIFs (a sidebar with app filters since #47), search box, thumbnail grid (WPF has no built-in virtualizing wrap panel - use the `VirtualizingWrapPanel` package or incremental paging), capture buttons in the header.
- Item actions: open (screenshot -> editor, recording -> trim editor), copy, copy path, show in Explorer, rename, delete to Recycle Bin, drag out as a file. Items whose file vanished are flagged and can be purged.

#### 5. OCR
- `Windows.Media.Ocr.OcrEngine` from user profile languages; if unavailable, explain how to add a language OCR capability. Respect `OcrEngine.MaxImageDimension` (tile or scale), upscale small regions 2x before recognition, keep line breaks.
- Three uses: "Capture text" (region -> text on clipboard -> small confirmation popup), "Copy text" in the editor, and background indexing of every screenshot into `ocr_text` for library search (setting, default on).

#### 6. Scrolling capture
- User picks the scrollable region. Loop: capture the region (GDI), send wheel input at the region centre with `SendInput`, wait until two consecutive captures are identical (or 500 ms), capture, stitch. Start with one notch, measure the offset, then adapt the notch count so each step moves about half the region height.
- `ScrollStitcher` lives in Core as pure code: detect static header/footer bands shared by consecutive frames, find the best vertical overlap, append only new rows. Exact whole-row hashes will not match in practice (the scrollbar thumb moves every frame and hover states change), so match on a central column band that excludes the right-hand scrollbar strip, with a small per-pixel tolerance and a minimum-confidence threshold. Unit-test it with synthetic tall images (with and without a sticky header, with repeated rows, with a moving scrollbar drawn in).
- Stop on: no movement twice in a row, Esc, Stop button, or 30,000 px height. Result goes through the normal after-capture flow. Document it as best effort (lazy-loading pages and animated content can defeat it).

#### 7. Recording engine (Platform)
Pipeline: **Windows.Graphics.Capture -> D3D11 compositor at fixed fps -> readback -> ffmpeg stdin -> intermediate file -> mux with audio -> MP4.**
- **Capture:** `GraphicsCaptureItem` for a monitor or window through `IGraphicsCaptureItemInterop`, `Direct3D11CaptureFramePool.CreateFreeThreaded`, `IsBorderRequired = false`, cursor drawn by WGC. A region is a monitor capture plus a crop (for recording, clamp the region to one monitor). Handle window resize (`Recreate` the frame pool when `ContentSize` changes, scale/letterbox into the fixed output size), minimised windows (no frames arrive - keep repeating the last frame) and window close (stop cleanly). Call `ID3D11Multithread.SetMultithreadProtected(true)` because frame-pool callbacks and Direct2D share the device. Inside `FrameArrived`, copy the frame into a texture the engine owns and dispose the frame immediately. Whether an unpackaged app must call `GraphicsCaptureAccess.RequestAccessAsync(Borderless)` is unclear (verify): call it, ignore the result, and assert in a harness test that the captured frame has no border pixels.
- **Compositor:** dedicated thread ticking at the target fps (30 default; 15/60 optional) from one `Stopwatch` clock shared with audio. Each tick draws onto an output texture with Direct2D: latest captured frame (cropped/scaled), then cursor highlight, click ripples, keystroke pill, webcam bubble. Animations advance even when the screen is static. Output width and height are forced even.
- **Encoding:** read the composed frame back through a staging texture (respect `RowPitch`) and write raw frames to ffmpeg's stdin as constant frame rate: emit frame N when the clock passes N/fps, duplicating or dropping to stay on the clock. A bounded queue separates compositor and pipe writer so a slow encoder never blocks capture.
- **Pixel format is a parameter of the frame sink from day one.** Benchmarks on this machine showed the limit is ffmpeg's CPU colour conversion, not the pipe: piped BGRA managed about 89 fps at 3440x1440 and 46 fps at 4K, piped NV12 about 167 and 107 fps. So: build the BGRA path first (it stays as the fallback where no video processor exists, such as VMs), then in the same milestone add GPU BGRA -> NV12 conversion with `ID3D11VideoProcessor` before readback and make it the default. Gate it with a DevCli `bench` command that reports achieved fps and dropped frames, and assert colour values from an extracted frame of a known test pattern to catch colour-range mistakes. Do not use a Media Foundation SinkWriter: it is not crash-safe by default and much harder to debug headlessly.
- **Encoder choice:** order `h264_nvenc`, `h264_qsv`, `h264_amf`, then software `h264_mf`, then `libopenh264`. Never `libx264` (absent from the bundled LGPL build). An encoder being listed proves nothing - this Intel-only machine lists nvenc and amf - so probe with a short real encode **at the actual output size** and cache the result per size. H.264 NVENC rejects widths above 4096 (a 5120-wide monitor fails): on failure fall back to the next encoder, then to `hevc_*`, then to downscaling. Take exact rate-control flags from `ffmpeg -h encoder=<name>`, not from memory. Keyframe every 1 s so trim preview seeks well. `yuv420p` output for player compatibility.
- **Crash safety:** encode to a crash-tolerant intermediate (MKV) in `%LocalAppData%\Grably\sessions\{id}\` beside a `session.json`. On startup, offer to recover unfinished sessions.
- **Audio:** NAudio WASAPI loopback (system) and capture (mic), each written to its own file with its start offset on the shared clock. Write raw PCM plus a small format sidecar, not WAV (WAV headers are left unfinalised by a crash and hit the 4 GB limit on long multichannel recordings). Sample count is not a clock: per packet, compare cumulative samples with the shared `Stopwatch` and pad silence when the stream falls behind by about 20 ms (this also covers loopback delivering nothing during silence; rendering silence to the device is an optional extra). At mux time correct each track by its measured samples-per-elapsed-second ratio to remove drift. Reopen capture when the default device changes mid-recording (`MMDeviceEnumerator` notification client). Mic mute writes silence. On stop, one ffmpeg pass does video stream-copy + `amix` of the offset-aligned tracks -> AAC -> MP4 with `+faststart`. NAudio 3 changed this API surface (`WasapiCapture`/`WasapiLoopbackCapture` are marked obsolete in favour of `WasapiRecorderBuilder`, events fire per WASAPI packet) - read its 2-to-3 migration guide before writing this.
- **Pause/resume:** freeze the frame clock and discard audio for the paused interval.
- **State machine:** Idle -> Countdown -> Recording <-> Paused -> Finalizing -> Completed | Failed, with progress events for the UI.
- **ffmpeg:** bundle the win64 `lgpl-shared` build from FFmpeg-Builds (the BtbN repo now redirects to `FFmpeg-Builds/FFmpeg-Builds`); the shared variant is roughly half the size of the static exe. Daily builds are deleted after 14 days and `latest` changes daily, so pin a month-end build (kept for two years) by exact URL + SHA256 in `tools/fetch-ffmpeg.ps1`, or mirror that zip as a release asset in the Grably repo. Never commit the binaries. Resolution order: bundled -> explicit settings override. PATH is used only when `GRABLY_FFMPEG_ALLOW_PATH=1` is set; tests, DevCli checks and CI always run against the bundled build, because the PATH build here is GPL with libx264 and would hide encoder mistakes. One `FfmpegRunner` handles process start, stderr capture to the log, `-progress pipe:1` parsing and cancellation.

#### 8. Recording UX (App)
- Start: overlay in Record mode (drag a region, click a window, or click a monitor) -> pre-record bar with toggles for system audio, microphone (level meter), webcam, cursor effects, keystrokes, fps -> Record -> 3-2-1 countdown (can be disabled).
- During: thin frame around the region, floating control bar (timer, pause/resume, stop, mic mute, discard), optional webcam bubble. All of these windows call `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` so they never appear in the video. Whether that works on WPF `AllowsTransparency` (layered) windows is unconfirmed (verify): make it the first harness test of the milestone - show the chrome, capture a frame, assert it is absent. If it fails, build the chrome from non-layered windows (opaque bar, frame made of four thin opaque windows).
- Stop: finalise, save to `Videos\Grably`, add to library, open the trim editor.
- **Cursor effects:** `WH_MOUSE_LL` and `WH_KEYBOARD_LL` installed only while a recording with effects is running, on a thread with a message loop, with the delegates kept alive in fields. Highlight = translucent disc under the pointer position at frame time; click = expanding ring (different colour for right click); keystrokes = pill at bottom centre. Defaults: highlight on, clicks on, keystrokes off, with keystroke mode "shortcuts only" unless the user chooses "all keys".
- **Webcam:** WinRT `MediaCapture` + `MediaFrameReader` (pick a format up to 720p30, BGRA). One `WebcamSource` holds the latest frame; the on-screen bubble window (draggable, mirrored, circle or rounded rectangle, three sizes, excluded from capture) shows it, and the compositor draws the same frame at the bubble's position relative to the capture rectangle. Clear error when camera access is denied.

#### 9. Trim editor and export
- Preview: WPF `MediaElement` for playback only (play/pause, speed). It cannot frame-step and gives no seek-completed signal, so whenever the user is paused, scrubbing or stepping, show an image of the exact frame decoded by ffmpeg at `N/fps` (debounced, cached) instead of the `MediaElement` surface. The 1-second keyframe interval keeps those decodes fast.
- Timeline: ffmpeg-generated thumbnail strip and waveform image, playhead, draggable start/end handles, "Cut selection" to remove a middle range, undo/redo. Playback skips removed ranges.
- `EditList` (Core, pure, unit-tested): kept segments -> ffmpeg `filter_complex` (`trim`/`atrim` + `setpts`/`asetpts` + `concat`). v1 always re-encodes for frame accuracy, using the probed encoder, with a progress dialog and cancel.
- Export targets: MP4 (source / 1080p / 720p, quality preset) and GIF (`palettegen` + `paletteuse`, fps and width presets). "Save frame as image" sends the current frame to the screenshot editor. Exports become new library items; the original recording and its edit list (sidecar JSON) are kept so trimming can be reopened.

#### 10. Packaging, updates, release
- `dotnet publish -c Release -r win-x64 --self-contained`, then Velopack `vpk pack` with the app icon; ffmpeg is included in the package.
- `Program.Main`: `VelopackApp.Build().Run()` first, then single-instance check, then host + WPF app. Update check in the background at startup and from Settings/tray, using the GitHub Releases source for `SBL-Advisory/grably`; prompt to restart when an update is ready.
- `release.yml` on tag `v*`: restore, build, test (non-Desktop), fetch ffmpeg, publish, `vpk download github` (needed so deltas can be built), `vpk pack`, `vpk upload github --publish`. `ci.yml` on PRs: build + unit tests.
- Binaries are unsigned at first: README explains the SmartScreen prompt. Add LICENSE (MIT) and THIRD-PARTY-NOTICES.md (ffmpeg LGPL text, the exact build and source link, NuGet licenses). Follow-ups to list in the README roadmap: free OSS code signing (SignPath Foundation) or Azure signing, winget manifest.

### Milestones (one issue + one stacked PR each)

| # | Milestone | Done when |
|---|---|---|
| M0 | **Logo** (interactive, before the unattended run). Run the `logo-design:logo-design` skill: name Grably, capture/grab idea, must read at 16 px in the tray on light and dark taskbars. Show concepts, wait for the user's pick, then produce `assets/brand/` (SVG master, multi-size `.ico`, idle and recording tray icons, README image, accent colour). | User has chosen; assets committed |
| M1 | **Scaffold.** Solution, projects, props, manifest, DI host, logging, settings store, single instance, tray, hotkey service, empty Library window, `--ui-snapshot`, DevCli skeleton, `docs/PLAN.md`, `CLAUDE.md`, bump-version command, `ci.yml`, LICENSE. | Build clean, tests green, app starts to tray, hotkey event logged, UI snapshot of Library renders |
| M2 | **Screenshot capture.** Virtual desktop grab, monitor/DPI/window services, per-monitor overlay with loupe and window snap, three capture modes, clipboard + file output. | DevCli `screenshot` output matches monitor pixel sizes; overlay snapshot looks right; manual multi-monitor/mixed-DPI check listed |
| M3 | **Editor.** Document model, renderer, all tools, properties, undo/redo, crop, save/copy, sidecar project round-trip. | Render tests pass per item type; DevCli `render` of a sample document matches expectations when viewed; JSON round-trip test |
| M4 | **Library + Settings UI.** SQLite repository with migrations and FTS, thumbnails, library window and actions, full settings window, start with Windows. | Repository tests green; captures appear in the library and reopen with annotations editable |
| M5 | **OCR + scrolling capture.** OCR service and its three uses, stitcher, scrolling flow. | Stitcher tests green; DevCli `ocr` reads a rendered text image; DevCli `stitch` reproduces a synthetic page |
| M6 | **Recording engine, video only.** fetch-ffmpeg script, WGC capture, compositor (frame only), BGRA then NV12 readback, ffmpeg runner, real-encode probe, CFR clock, crash-safe intermediate, `bench`. | DevCli `record --monitor 0 --seconds 5` on the bundled ffmpeg: ffprobe shows H.264, requested fps, duration within 0.2 s; extracted frame shows the desktop with no capture border; window and region targets work; `bench` at native resolution reports no dropped frames at 30 fps; test-pattern colours are correct |
| M7 | **Audio + recording UX.** Exclude-from-capture test first, then loopback + mic, drift handling, mux, pause/resume, countdown, region frame, control bar, session recovery, library integration. | Control bar and frame absent from extracted frames; DevCli `synctest` (white flash + beep at the same instant, first white frame compared with the `silencedetect` onset) shows A/V offset under 80 ms at the start and end of a 5-minute recording; pause test duration is correct |
| M8 | **Cursor effects + webcam.** Hooks, highlight, ripples, keystroke pill, webcam source, bubble window, compositing. | Extracted frames show highlight, a ripple after a synthetic click, a keystroke pill, and the webcam bubble (skip gracefully with no camera) |
| M9 | **Trim editor + export.** Preview, timeline, edit list, MP4/GIF export, save frame. | EditList tests green; DevCli `export --keep ...` output duration equals the sum of kept ranges within one frame; GIF opens; trim window snapshot looks right |
| M10 | **Packaging + updates + release.** Pack script, Velopack integration, update UI, `release.yml`, README, notices. | Local `build/pack.ps1` produces a Setup exe that installs, runs and uninstalls; a locally served newer package is detected and applied |
| M11 | **Hardening pass.** Walk every "Manual checks" list with whatever automation is possible, fix defects, tidy README with screenshots made by Grably itself. | No open defects from earlier lists; version set for the first public tag |

### Pitfalls to design around

- Mixed-DPI multi-monitor setups are the top source of capture bugs: keep everything in physical pixels and test with `--ui-snapshot` plus DevCli numbers.
- Low-level hook delegates get garbage collected unless stored in fields; hook callbacks must return quickly.
- WASAPI loopback delivers nothing during silence, and capture formats differ per device - resample to one format before mixing.
- ffmpeg stdin pipes: always drain stderr on another thread or the process deadlocks; close stdin to finish the file.
- Width/height must be even for `yuv420p`.
- `RenderTargetBitmap` and WPF bitmap work must run on an STA thread (tests included).
- Bundle only an LGPL ffmpeg build. The PATH build on this machine is GPL with libx264, so `-c:v libx264` would pass locally and fail for users - never reference it.
- Overlay, region-frame and control-bar windows are plain `Window`s, not WPF-UI windows. Use WPF-UI theming only; do not also set the built-in `ThemeMode` (still experimental, WPF0001).
- GDI screenshots of HDR monitors come out washed out. v1 documents this as a known limitation in the README.
- GitHub-hosted runners have no usable interactive desktop for WGC - keep `Category=Desktop` tests out of CI.

### Verification

Per milestone: `dotnet build -warnaserror`, `dotnet test --solution Grably.slnx --filter-not-trait "Category=Desktop"`, the DevCli checks in the milestone table, then `Category=Desktop` tests locally.

DevCli commands to build as the features land: `screenshot`, `windows`, `monitors`, `render`, `ocr`, `stitch`, `encoders`, `bench`, `record` (`--monitor|--window|--region`, `--seconds`, `--fps`, `--system-audio`, `--mic`, `--webcam`, `--cursor-fx`, `--keys`), `synctest`, `export` (`--keep a-b,c-d --format mp4|gif`), `library`.

End-to-end before the first release tag: install from the generated Setup exe on this machine; take region, window, full-screen and scrolling captures; annotate with every tool, save, reopen from the library and confirm annotations are still editable; capture text; record a region with system audio, mic, webcam and cursor effects, pause and resume, stop; trim both ends, cut a middle section, export MP4 and GIF and play both; publish a higher test version and confirm the installed app updates itself.

### Out of scope for v1

Multi-track timeline, transitions, zoom-and-pan, video annotations, callout/speech-bubble shapes, cloud upload and share links (a custom uploader came in 1.1), ARM64-native build, localisation (keep UI strings in resources so it can be added), HDR-correct capture, code signing.
