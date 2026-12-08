<p align="center">
  <img src="assets/brand/grably-banner.png" alt="Grably - screenshots, annotations and screen recordings for Windows 11" width="720">
</p>

# Grably

Free, open-source screenshots, annotations and screen recordings for Windows 11.

- **Capture:** a region, a window, the whole screen, or a scrolling page, now or after a countdown, at a fixed size or the last area again. Copy the text and QR codes in any part of the screen, pick a colour, measure, or pin a screenshot on top of everything.
- **Step guides:** click through a task and get one picture with a numbered marker at every click.
- **Annotate:** arrows, shapes, text, numbered steps, highlights, spotlight, magnifier, stamps, blur and pixelate. Smart redact finds and hides emails, phone and card numbers and keys. Beautify puts a screenshot on a background with a shadow. Combine several into one. Annotations stay editable in the library.
- **Record:** the screen with the PC's sound and your microphone, the webcam in a bubble, the pointer, clicks and shortcuts. Draw on the screen while you record.
- **Captions:** make captions and a searchable transcript for a recording, on your PC.
- **Go live:** sign in to YouTube once and pick your channel; Grably creates each broadcast with your title and privacy, and shows LIVE when YouTube does. Or stream to any RTMP service with a stream key. Keep a recording of it too.
- **Trim and share:** cut a recording down and export it as MP4, GIF or sound only. Upload to your own server and get a link, and name files with your own pattern.

<p align="center">
  <img src="docs/images/library.png" alt="The Grably library: screenshots, a recording and a GIF, with search and filters" width="720">
</p>

| Annotate a screenshot | Beautify it |
|---|---|
| <img src="docs/images/editor.png" alt="The annotation editor with a box, an arrow, a text callout, numbered steps, a highlight and a blurred area"> | <img src="docs/images/beautify.png" alt="The editor with Beautify: the screenshot on a blue gradient with padding, rounded corners, a shadow and a watermark, with a magnifier, a spotlight and an APPROVED stamp"> |

<p align="center">
  <img src="docs/images/trim.png" alt="The trim editor with a thumbnail and sound wave timeline, two cuts, a selection, the export panel and the Make captions button" width="720">
</p>

Grably 1.1 adds the Daylight look and fourteen features; see the [releases](https://github.com/SBL-Advisory/grably/releases) for what is new. How it was built is in [docs/PLAN.md](docs/PLAN.md).

## Install

Download `SBLAdvisory.Grably-win-Setup.exe` from the [latest release](https://github.com/SBL-Advisory/grably/releases/latest) and run it.

- Grably installs for your Windows account only, so no administrator rights are needed. It adds itself to the Start menu and starts in the notification area.
- **The installer is not code-signed yet,** so Windows SmartScreen may say "Windows protected your PC". Choose **More info**, then **Run anyway**.
- **Updates:** Grably checks for updates in the background (you can turn this off in Settings). It downloads a new version quietly, then installs it when you choose **Restart to update** in the tray menu, or the next time Grably starts.
- **Uninstall:** use **Settings > Apps > Installed apps**. Your captures, recordings and library stay where they are: `Pictures\Grably`, `Videos\Grably` and `%LocalAppData%\Grably`.

Requires Windows 11 (64-bit).

## Building

Requires Windows 11 and the .NET 10 SDK.

```
dotnet build Grably.slnx
dotnet test --solution Grably.slnx --filter-not-trait "Category=Desktop"
```

Run `src/Grably.App/bin/Debug/net10.0-windows10.0.26100.0/Grably.exe`. Grably starts in the notification area; click its icon to open the Library.

Recording and exporting need ffmpeg in `src/Grably.App/ffmpeg` (git ignores it). There are two ways to get it:

- `powershell -File tools/ffmpeg/build.ps1` builds Grably's own minimal LGPL ffmpeg in Docker. This is what ships.
- `powershell -File tools/fetch-ffmpeg.ps1` downloads a larger ready-made build. It is quicker and needs no Docker, but it is for development only.

### Packaging and releases

- `powershell -File build/pack.ps1` makes the installer and update packages in `artifacts/releases` with [Velopack](https://velopack.io).
- Pushing a tag `v<version>` that matches `<Version>` in `Directory.Build.props` runs `.github/workflows/release.yml`. It builds ffmpeg, tests, packs, and publishes a GitHub release with the FFmpeg source attached.

## Privacy and terms

What you capture stays on your PC unless you upload it to a server you set up, captions are made on your PC, and Grably collects no analytics. What it does with a YouTube sign-in is in the [privacy policy](https://sbladvisory.com/work/grably/privacy); see also the [terms of use](https://sbladvisory.com/work/grably/terms).

## License

[MIT](LICENSE). Grably ships FFmpeg (LGPL) and other open-source components; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
