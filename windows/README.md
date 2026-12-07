# Ember for Windows

Game clipping for Windows 10 (version 2004 or later) and Windows 11. Ember sits in the tray by the clock and keeps the last 15 to 120 seconds of your screen and game audio in a rolling buffer. Press Alt+Shift+C and that stretch is saved as an MP4, copied to the clipboard and shown in a small panel with Copy and Copy Link buttons.

- 1080p, 1440p or 4K at 60 fps, H.264, encoded on your graphics card (NVIDIA NVENC, AMD AMF or Intel Quick Sync) with a CPU fallback
- Game audio always, microphone optional (saved as a second audio track)
- Alt+Shift+S saves a screenshot of the chosen display
- Copy puts the file itself on the clipboard, so it pastes straight into Discord or Explorer
- Copy Link uploads through the same share Worker as the Mac app and copies a flint.men link
- Updates itself from this repo's `windows-build-N` releases
- No ads, no analytics, nothing leaves the PC unless you press Copy Link

## Installing

1. Open the [releases page](https://github.com/on1yphoen1x/phoenix-rec/releases) and find the newest release called **Ember for Windows build N**
2. Click **EmberSetup.exe** under Assets to download it
3. Open the download. Windows may show "Windows protected your PC" because the installer isn't signed with a paid certificate: click **More info**, then **Run anyway**
4. Click **Install**, then **Finish**. Ember opens and its icon appears in the tray (click the **^** arrow by the clock if you can't see it)
5. To share links, right-click the tray icon, choose **Settings**, paste the upload token from the Mac app into **Upload token** and click **Save**

Ember starts with Windows from then on. Right-click the tray icon for every option; left-click opens your clips.

## How it works

The bundled ffmpeg captures the display with Desktop Duplication (`ddagrab`) and writes five-second MPEG-TS segments to a temporary folder. System audio is captured with WASAPI loopback and the microphone with WASAPI, each streamed to ffmpeg over a named pipe. Saving a clip joins the newest segments, trims them to the clip length from the end and remuxes to MP4 without re-encoding.

Ember also runs a named pipe at `\\.\pipe\ember-bridge` so Flint for Windows can show and control clipping, using the same messages as the Mac bridge.

## Building

The `Build Windows` workflow publishes the .NET app, adds ffmpeg, packs everything with Inno Setup and, on `main`, releases `EmberSetup.exe`. Locally: `dotnet publish windows/Ember/Ember.csproj -c Release -o publish`, then put `ffmpeg.exe` in `publish/ffmpeg/`.
