# Release checklist

Everything that still needs a person, or hardware the development machine does not have, before a public release. It collects the "Manual checks" of the milestone PRs (#4 to #22); the PR number is in brackets. Items that could be automated were turned into checks and are listed at the end.

Set `GRABLY_HOME` to a scratch folder first for anything run from a terminal, so the real settings and library are not touched.

## 1. On an idle desktop

These scripts click and type, so nobody may use the PC while they run. See [tests/E2E/README.md](../tests/E2E/README.md).

- [ ] `tests/E2E/capture.ps1`: capture sizes, library, clipboard, cancelling (#6, #10)
- [ ] `tests/E2E/editor.ps1`: draw, save, re-render, reopen (#8, #10)
- [ ] `tests/E2E/scrolling.ps1`: a 400-line Notepad file, capture text (#12)
- [ ] `tests/E2E/recording.ps1`: hotkey to library and the trim editor, with sound (#16, #20)
- [ ] `tests/E2E/streaming.ps1`: Go live through the app to a local RTMP server, the saved recording, the key in neither settings.json nor the log (#38)
- [ ] `tests/E2E/youtube-live.ps1`: Go live with a YouTube account against a fake Google: the broadcast made, LIVE when "YouTube" says so, completed at the end, no token or key in settings.json or the log (#45)
- [ ] `tests/E2E/install.ps1`: install, update from a local feed, second launch, uninstall (#22)
- [ ] `tests/E2E/second-copy.ps1`: a different Grably.exe asks first, No hands over, Yes replaces the running copy; the same exe and `--background` hand over without asking (#31)

## 2. By hand

- [ ] **Tray:**
  - click the icon and every menu item
  - switch the taskbar between light and dark
  - start Grably twice: the Library comes to the front (#4)
  - the SBL-coloured icons: the orange idle piece and the red recording dot are easy to tell apart at 100 % and 150 % scaling, on both taskbars (#28)
  - the navy app icon stands out on a dark taskbar, in Alt+Tab and in the Start menu: navy itself is only 1.65:1 on #202020, so the white frame and orange piece carry it (#28)
- [ ] **Capture:**
  - region, window and full screen on each monitor
  - the loupe and handles
  - paste into Paint, Word and a browser
  - "Capture window" from the tray takes the app you were in
  - the Library's Capture button hides the Library (#6)
- [ ] **Editor:**
  - every tool and the property bar
  - text edited in place
  - Space-drag and Ctrl+wheel
  - the close prompt, and tray Exit with an unsaved editor
  - dragging the image into a chat app (#8)
- [ ] **Settings:**
  - record PrintScreen and Alt+PrintScreen in a shortcut box, Save, and press them
  - Start with Windows shows in Task Manager's Startup apps, then turn it off
  - switch the theme with the Library and an editor open (#10)
  - the "Built By" SBL logo switches with the theme (also when following Windows), Tab reaches it with a visible focus ring, and Enter or a click opens sbladvisory.com in the browser (#28)
  - Narrator reads the credit as "Built By Strategies Beyond Limits" (#28)
- [ ] **Library layout** (#47), with a few hundred real captures:
  - the sidebar's type and app entries filter the items, their counts add up, and a new capture updates them while the Library is open
  - each sort and direction, and clicking the list view's column headers
  - scrolling quickly through the grid at each tile size and through the list stays smooth
  - the list's column headers stay over their columns when the scrollbar appears and when the window is resized
  - selecting several items, the context menu, Delete, F2, Enter and dragging files out work in both views
  - close and reopen the Library (and Grably): the view, tile size and sort come back, and the Library shows all types and apps
  - keyboard: Tab reaches the sidebar, the toolbar and the items, and Narrator names the view and size buttons
- [ ] **App names and icons** (#49):
  - capture a window and record a window of a few Win32 apps (a browser, Office, VS Code) and Store apps (Calculator, Photos, Settings): each shows under its name with its own icon, in the sidebar and in the list's App column, at 100 % and 150 % scaling
  - an app's icon appears in the open Library right after its first capture
  - an older library (from before #49) still lists its items under the process name until a new capture of that app names it, then all of that app's items take the name
  - trim a recording of an app and export it as MP4 and GIF, and save a frame from the trim editor: each keeps the app
  - kill Grably while recording a window, start it again and save the recording: it keeps the app
- [ ] **Sound only (M4A)** (#51):
  - export "Sound only (M4A)" from the trim editor with a few cuts: play it in Media Player and on a phone (iPhone and Android): the sound is there, the cuts fall in the right places, the length is the kept length
  - right-click two recordings in the Library, "Save sound only": both M4As appear under "Sound" with a waveform and their length, and open in the default player
  - a recording without sound: "Sound only" is disabled in the trim editor with its hint, and "Save sound only" says it has no sound
  - "Copy image" is not offered on a sound, and Ctrl+C on one explains why
- [ ] **Recording an area or a window** (#53), also for going live:
  - drag an area over part of a window, record, then move and resize that window: the video is only the dragged area (the end-to-end check covers its size), and the item shows that window's app
  - with "adjust before capture", click a window, then nudge or resize the selection before Enter: the area is recorded, not the window
  - click a window without changing it, record, then move it: the video follows the window
- [ ] **Scrolling capture** of a browser page, a chat and a code editor, also at 125 % scaling. This is a known limit: pages that scroll by fractional pixels may stitch with mismatches (#12).
- [ ] **Recovery:** kill Grably mid-recording, start it again, and try the Save / Delete / Later prompt (#16). Saving a killed recording is automated: `grably-dev recovery-test`.
- [ ] **Effects:**
  - record with real clicks and typing in "shortcuts only" and "all keys"
  - type in another app on a second screen while recording a window: nothing may show
  - record a window with effects while it is moved (#18)
- [ ] **Trim editor** on a real recording:
  - playback jumps the cuts without a flash
  - 0.5x and 2x
  - scrubbing, frame steps and both handles
  - MP4 and GIF export, including Cancel midway (no file left), then Play and Show in folder; the export is in the library
  - closing the window or quitting during an export asks
  - "Edit this frame" (#20)
- [ ] **Updates:** "Restart to update" from the tray, also during a recording (it must ask first) (#22)
- [ ] **Another copy of Grably** (#31):
  - with an installed Grably running, start a portable copy: the dialog is readable and names both copies' versions and folders
  - choose Yes while the running copy has an unsaved editor: its save prompt comes to the front; Cancel there gives "stayed open" and only the old copy runs; Yes there starts the new copy
  - choose Yes during a recording: the running copy asks, saves the recording, then the new copy starts
  - with 1.0.1 running, start this version: the dialog explains how to quit the old copy from its tray icon, and Yes opens the old copy
- [ ] **Start with Windows after switching copies** (#31): turn it on in one Release copy, run another Release copy from a different folder, sign out and in: the copy run last starts, and its log names the rewritten entry
- [ ] **Installer:** a normal (not silent) Setup.exe shows the SmartScreen prompt, then Grably opens its Library (#22)
- [ ] **Live stream to YouTube** (#36): with a real key and the stream set to Unlisted, `grably-dev stream-test --url rtmps://a.rtmps.youtube.com/live2 --key <key> --seconds 60` goes live, and YouTube Studio shows the picture and the beeps, with no warning about the keyframe interval or the codec. Pull the network cable for 10 seconds mid-stream: Studio shows the stream coming back, and the log says reconnecting, then live.
- [ ] **Go live from the app on a real channel** (#38):
  - paste the key in Settings > Live streaming, Save, reopen Settings: it says "Saved" and never shows the key
  - the Library shows a Go live button once the key is saved, and it goes away after Remove (switch back to the Library to see it change); the button starts the same flow as the tray item
  - tray > Go live on YouTube, pick a screen, Go live: the bar goes Connecting, then LIVE, and YouTube Studio shows the stream
  - mute the microphone mid-stream: the stream goes silent
  - press the Record hotkey while live: Grably asks before ending the stream, and No keeps it going
  - End stream: the recording opens in the trim editor; with "Save a recording" off, nothing is saved and Grably says the stream has ended
  - with a wrong key: the bar stays at Reconnecting, and after a few tries Grably suggests checking the key
  - Remove the key, then Go live: Settings opens and says why
- [ ] **The Google OAuth client** (#45): the Google Cloud project, consent screen and Desktop app client exist ([YOUTUBE-SETUP.md](YOUTUBE-SETUP.md)), and the repository secrets `GRABLY_YOUTUBE_CLIENT_ID` and `GRABLY_YOUTUBE_CLIENT_SECRET` are set, so the release can sign in. The consent screen links to `sbladvisory.com/work/grably`, its `/privacy` and its `/terms` (live once SBL-Advisory/sbl-advisory#243 is deployed), with sbladvisory.com verified in Search Console. Before a release for everyone: the app is verified by Google and the API quota raised.
- [ ] **Go live by signing in to YouTube** (#45), with a build that has the client:
  - `grably-dev youtube-test --real` signs in, makes a private broadcast, goes live and ends it, and PASSes
  - signed out, Go live from the tray: the browser opens Google's page; pick the account and the channel; the browser says "You are signed in", and Grably goes on to pick the area with no trip to Settings
  - the pre-live bar shows the channel, the last title (selected) and who can watch; Go live: the bar shows Connecting, then LIVE once YouTube Studio shows the stream live, with that title and privacy
  - End stream: the broadcast is over in Studio within seconds. Cancel during the countdown: no broadcast is left in Studio
  - end the broadcast in Studio while streaming: Grably stops the stream and says why
  - a channel without live streaming turned on: Grably says so plainly, and nothing is left in Studio
  - close the browser tab instead of signing in, then Go live again: a new sign-in opens and works
  - Settings > Live streaming: "Signed in as <channel>"; Sign out, then the account's [third-party access](https://myaccount.google.com/connections) no longer lists Grably; switch "How to go live" to the stream key: the key and server cards show and the stream key path works as before
  - a build without the client (no `build/youtube-oauth.props`): Settings shows only the stream key, as in 1.0.5
- [ ] **Dock tools and Go live** (#88): the dock's Pick a colour and Measure copy a colour and a size; with YouTube chosen and signed out, neither the dock nor the tray offers Go live; sign in from Settings and both show it without restarting; sign out and it goes; with the stream key method, it shows only once a key is saved.
- [ ] **Window placement** (#88): with two screens at different scales (for example 100 % and 150 %), capture and record on each: the editor and the trim editor open centred on that screen with the title bar and close button visible, and the dashed outline before Record sits just outside the chosen area on both screens. Also on a single small laptop screen at 150 % with a full-screen capture.
- [ ] **Editor layout** (#90): in light and dark at 100 % and 150 %, pick every tool and select one annotation of each kind: the inspector shows the right settings without anything cut off; with Beautify on, the inspector scrolls in a small window; the More menu opens with a click and with the keyboard; drag the drag button onto another app.
- [ ] **Release 1.1.0** (#86): after the stack is merged, push the tag `v1.1.0` on main; once the release workflow has published it, give it its notes with `gh release edit v1.1.0 --notes-file docs/release-notes/1.1.0.md`. Update a 1.0.11 install from it: the Library opens with its items, transcripts and share links work, and the README images match the app.
- [ ] **Daylight look** (#59, #61):
  - the Library, Settings, the editor and the trim editor at 100 % and 150 % scaling, in light, dark and Windows' high contrast themes
  - the Library's sort and tile size popup opens and closes cleanly, and Sort by works inside it; Ctrl+K and Ctrl+F go to the search, Esc clears it
  - the dock's scrolling capture and Copy text hide the Library before they start
- [ ] **Capture quick wins** (#62):
  - "Capture after a delay" from the tray and the dock: the overlay opens at once; after the area is picked the countdown shows on that area's monitor, Esc cancels it, and a menu opened during the countdown is in the capture
  - "Repeat last area" takes the same pixels again with no overlay; after unplugging a monitor it asks for a new area
  - a fixed size near each screen edge stays whole; the saved PNG is exactly that size at 100 % and 150 % scaling
- [ ] **Colour picker and ruler** (#64):
  - picking a colour on a 150 % monitor copies the exact pixel (compare with a known colour in Paint), in hex, rgb and hsl
  - Shift+click several colours, then Esc: all are copied, one per line; Recent colours in the tray copies them again
  - the ruler's guides stop at the edges of a button and a text field; dragging shows the size and diagonal, Enter copies it
- [ ] **Pins** (#66):
  - Capture and pin at 100 % and 150 %: the pin sits exactly over the pixels it came from
  - drag, wheel zoom, Ctrl+wheel opacity, double-click and Esc close; the menu's Copy, Edit, Actual size, Close all
  - Lock: clicks reach the app underneath; the tray's Unlock pins makes it clickable again
  - pins show in a screenshot and a recording; Exit closes them
- [ ] **File names and after-capture actions** (#68):
  - a pattern such as `{app} {date} {n}` names a screenshot and a recording as the Settings example says; the number goes up
  - with "Also copy the file path" on: pasting into Notepad gives the path, into Paint the image
  - "Pin every screenshot" pins each capture where it was taken
  - the recording bars, the scrolling capture panel and the corner preview have rounded corners with no dark square behind them, and stay out of recordings (`grably-dev exclusion-test`)
- [ ] **QR codes** (#72): Capture text over a QR code on a real web page (and a phone photo of one) copies what it holds; a link is shown in the notification and nothing opens; the editor's Copy text on a screenshot with a code includes it
- [ ] **Beautify and new tools** (#74): turn on Background in the editor, try each preset, padding, corners, shadow and a watermark, and save: the file matches the screen at 100 % and 150 %; "Use for new captures" frames the next screenshot and its project reopens with the frame; spotlight, magnifier and each stamp look right on a real capture; a project with a stamp opened in Grably 1.0 shows the "newer Grably" message
- [ ] **Smart redact** (#76): on a real screenshot of a mail client, a checkout page and a terminal with an API key, Smart redact hides the addresses, card number and key; switching a kind off and Blur work; one Undo removes them all; a screenshot with none says "Nothing found"; with no OCR language installed it explains how to add one
- [ ] **Captions** (#84): on a PC that never had Grably or the Visual C++ runtime, install and make captions (Setup installs the runtime); make captions for a real recording in English and in Arabic with each model and check the SRT in a player and on YouTube; the download on a slow connection, stopped in Settings and resumed; Remove the model; "Make captions for every new recording"; search the Library for a spoken word; rename and delete a captioned recording (the SRT follows); export a trimmed MP4 and check its captions line up; update a 1.0 install on a PC without the Visual C++ runtime and make captions (if updates do not install the runtime, the message names it)
- [ ] **Draw while recording** (#82): record a browser window at 100 % and 150 %, press Draw and draw with a real mouse and a pen (each tool, a few colours), then Esc: the strokes sit exactly under the pointer on screen and in the saved video, the pointer clicks the page again, typing still goes to the page; Undo and Clear (also while paused); "Fade after 3 seconds", and turning it off after strokes faded; a region on a monitor with another scale; Discard while drawing (the question is clickable); a region capture with Esc while drawing; set a Toggle draw hotkey; the same while live; the control bar and the strokes on screen are not doubled in the video
- [ ] **Step capture** (#80): set a Step capture hotkey, pick a browser window and click through a short task (links, buttons, a menu): each click adds a step (a double-click one), Undo removes the last, the panel stays out of the pictures and the browser stays active (its title bar not greyed); Finish (or the hotkey) opens one guide with numbered markers on the clicks at 100 % and 150 %; Cancel leaves nothing; with "also save each step" each step appears in the Library; keys typed meanwhile are not watched; while recording it says to stop the recording first
- [ ] **Combine images** (#78): select three screenshots of different sizes in the Library, try each Combine layout: the editor opens one picture in the Library's order, nothing blurry at 100 % and 150 %; saving it adds it to the Library; with a recording or a sound in the selection they are left out
- [ ] **Share link with a custom uploader** (#70):
  - import a real service's .sxcu file (or fill in your own server), press Test: the link opens the test picture
  - Share link from the capture preview, the editor and the Library menu copies a link that opens the image; the tile shows the link badge and Copy link copies it again
  - select several items and Share link: Stop uploading in the tray stops the rest; the links of the finished ones are copied
  - a wrong token shows the server's refusal; the log (`<data>/logs`) has the status codes but no token, address query or link
- [ ] **Streaming real screen content** (#36): the bitrate stays near the quality's rate with a busy screen (a video playing). The test pattern is too simple to fill it: about 25 kb/s of the 3000 asked for.

## 3. Hardware this machine lacks

- [ ] **Microphone** (`grably-dev devices` and `record --mic` now check the microphones on the development machine, #34):
  - the level meter moves and mute gives silence
  - the pre-record bar's microphone menu: picking one moves the meter and the recording has that microphone
  - unplugging or switching the default microphone mid-recording keeps recording, on the new default (#34)
  - plugging in headphones mid-recording keeps the PC sound
  - with microphone access off in Windows privacy settings: the switch says "Microphone unavailable" and its tooltip says how to allow it, and the next recording tries again (#34)
  - real speaker latency: record a clap video and compare (#16)
- [ ] **Camera** (`grably-dev devices --hold-camera` checks a camera held by another process, #34):
  - bubble placement, dragging, mirror and shape
  - during a real Meet call in Chrome and a Teams call, with the USB camera in use by the call: the bubble shows the camera (#34)
  - the pre-record bar's camera menu switches the bubble to the picked camera (#34)
  - with camera access off in Windows privacy settings: the switch says "Camera unavailable" with the reason (#18, #34)
- [ ] **NVIDIA and AMD GPUs:** `grably-dev encoders` and `record --pattern` colours (#14). The minimal ffmpeg uses NVENC API 12.2 (drivers from 550) and AMF headers 1.5.2 (#22).
- [ ] **A 5120-wide or larger monitor:** run `grably-dev bench --monitor N`. Above 4096 px, hardware H.264 fails on this Intel machine and Grably falls back to Media Foundation's software H.264 before hardware HEVC, so check that it keeps up (#14).
- [ ] **Mixed-DPI monitors:**
  - a region dragged across two monitors
  - the corner preview on each monitor (#6, #10)
- [ ] **A German or French keyboard layout with AltGr:** in "shortcuts only", typed text never shows (#18)
- [ ] **Deleting an item on a USB stick or network share:** Windows asks before deleting permanently, and No keeps the item (#10)
- [ ] **An HEVC recording:** it plays in the trim editor with the HEVC Video Extensions installed, and falls back to frame stepping without them (#20)
- [ ] **Recording while a projector or screen-mirroring app is active:** on an integrated GPU, frame rates dropped (12 to 25 fps measured in M11), with the old and new ffmpeg alike

## 4. The release

- [ ] Every PR is merged into `main`, and CI is green.
- [ ] Push the tag `v<Version>` (matching `Directory.Build.props`) from `main`.
- [ ] The Release run passes and shows no Node.js 20 deprecation warning (the actions moved to Node.js 24 in #43).
- [ ] The release has the Setup exe, the full package, the release feed files, the portable zip and `ffmpeg-9.0.2.tar.xz`.
- [ ] Install from the release on a clean Windows account. Take every kind of capture, annotate, record with sound and camera, trim, and export MP4 and GIF.
- [ ] Publish a later version and confirm the installed copy updates itself.

## Automated in M11

| Was manual | Now |
|---|---|
| Record a window while it is resized, minimised and closed (#14) | `grably-dev window-test`. Closing the window now ends the recording; before, Windows' event did not always arrive. |
| Kill Grably mid-recording (#16) | `grably-dev recovery-test`. A killed recording now keeps all but about the last second; before, the first five seconds were still in ffmpeg's buffers. |
| Capture text on dark-theme and small UI text (#12) | `grably-dev ocr --selftest` in five looks: dark theme, 11 px, dim text, text on a button. At 12 px, white text on a blue button can lose punctuation (a Windows OCR limit). |
| Copy text in the editor on a cropped screenshot (#12) | `EditorTextSourceTests` |
| CI passes on GitHub (#4) | Green on every PR since #22 |
