# QuietTube

A small native Linux desktop client for watching one YouTube video at a time. It has no homepage, recommendation feed, Shorts feed, sidebar, or embedded YouTube website.

## Technology

- **C# / .NET 10** — application and playback-control logic.
- **GTK# 3** — native GTK desktop window and controls.
- **mpv** — embedded video/audio output and playback engine.
- **mpv's built-in yt-dlp hook** — resolves YouTube media streams and exposes available formats.
- **mpv JSON IPC** — play/pause, seek, metadata, duration, quality-track selection, playback speed, volume, and mute state.

The video is rendered by an mpv child window embedded into a GTK `EventBox` using its X11 window ID. It is not a browser control and does not load the YouTube website. The app sets `GDK_BACKEND=x11`; under a Wayland desktop it therefore needs XWayland.

## Project layout

```text
QuietTube/
├── Core/
│   └── YouTubeUrl.cs          # URL validation and canonicalization
├── Playback/
│   ├── MpvPlayer.cs           # mpv process + JSON IPC client
│   └── VideoTrack.cs          # available video-quality model
├── UI/
│   └── MainWindow.cs          # GTK interface and control wiring
├── packaging/
│   └── quiettube.desktop
├── Program.cs
├── QuietTube.csproj
├── install.sh
└── README.md
```

## 1. Install Arch Linux dependencies

```bash
sudo pacman -Syu --needed dotnet-sdk gtk3 mpv yt-dlp xorg-xwayland
```

`mpv` uses the installed `yt-dlp` executable through its built-in YouTube-DL hook. Keep both packages updated:

```bash
sudo pacman -Syu
```

On a Wayland session, XWayland must be running. On an X11 session, no compatibility layer is required.

## 2. Build

From the project directory:

```bash
dotnet restore
dotnet build -c Release
```

## 3. Run from the source directory

The app needs the X11 backend for mpv's embedded-window support:

```bash
GDK_BACKEND=x11 dotnet run
```

## 4. Install for the current user

```bash
./install.sh
```

This publishes the application to `~/.local/opt/quiettube`, installs a launcher at `~/.local/bin/quiettube`, and adds a desktop entry under `~/.local/share/applications`.

Make sure `~/.local/bin` is on `PATH`, then launch with:

```bash
quiettube
```

## Usage

1. Open QuietTube.
2. Paste a `youtube.com/watch`, `youtu.be`, or `youtube.com/shorts` URL.
3. Press **Play** or Enter.
4. Use the playback button and timeline to control playback.
5. Choose **Auto** or an available resolution from the quality menu.
6. Choose a playback rate from **0.25×** through **3×** using the Speed menu.
7. Adjust the **Volume** slider from **0%** (silent) to **100%** (normal maximum), or use **Mute / Unmute**.
8. Use **Fullscreen**, F11, or Escape to manage fullscreen.
9. Use the keyboard shortcuts below for quick playback control.

The application only loads a video after the user presses Play. Playlist parameters are removed during URL normalization, so the app requests one video rather than a playlist.

## Quality switching and timestamp behavior

mpv's `ytdl_hook` can expose YouTube formats as individual tracks. QuietTube reads video-track IDs and their dimensions from mpv's `track-list` property. Selecting a resolution sends `set_property vid <track-id>` over mpv IPC. It does **not** call `loadfile` again, so it does not intentionally restart playback or reset the playback timestamp. The Auto option restores mpv's automatic video-track selection.

Some videos or stream types may expose fewer selectable tracks. In that case, the quality menu only lists formats mpv actually reports.

## Playback speed

The Speed menu provides **0.25×, 0.5×, 0.75×, 1×, 1.25×, 1.5×, 1.75×, 2×, 2.5×, and 3×**. The default is **1×**. Changing speed updates mpv's `speed` property over JSON IPC; it does not reload the video, so playback continues from its current timestamp. A speed selected before loading a video is applied to the next playback session. mpv's audio pitch correction is left enabled so audio generally retains its pitch when playback speed changes.

## Volume control

The Volume slider controls mpv's audio volume continuously from **0%** to **100%**. The adjacent percentage label shows the current level, and the **Mute / Unmute** button toggles mute without discarding the selected volume. Moving the slider above 0% automatically unmutes playback. Volume changes use mpv's `volume` property over JSON IPC and do not interrupt or reload the video.

## Notes and limitations

- This implementation uses GTK3 because the stable `GtkSharp` NuGet package targets GTK3. The embedding mechanism uses X11 window IDs; Wayland sessions run the app through XWayland.
- It does not embed a browser, render YouTube page chrome, or show recommendation surfaces.
- YouTube availability can change. Private, region-restricted, age-restricted, livestream, or otherwise protected videos may fail to load. An up-to-date `yt-dlp` and network connection are required.
- The app itself has no ad or recommendation UI. It does not promise to remove advertising that may be part of a source stream.
- The project source is provided, but it has not been compiled or runtime-tested in this environment because the .NET SDK, GTK3, mpv, and yt-dlp are not installed here. Run the build commands above on Arch Linux and report any compiler output to continue debugging.

## Keyboard shortcuts

| Key | Action |
|---|---|
| `Space` | Play / pause |
| `↑` Up Arrow | Increase volume by 5% |
| `↓` Down Arrow | Decrease volume by 5% |
| `→` Right Arrow | Seek forward 5 seconds |
| `←` Left Arrow | Seek backward 5 seconds |
| `F11` | Enter or leave fullscreen |
| `Escape` | Leave fullscreen |
| `Enter` | Play the URL from the input field |

Playback and volume shortcuts are active when the URL field is not focused. This leaves the arrow keys and Space available for normal text editing while entering a link. Volume is clamped between 0% and 100%, and seeking is clamped between the beginning and end of the current video.

## Useful upstream documentation

- [mpv manual](https://mpv.io/manual/stable/)
- [mpv JSON IPC](https://mpv.io/manual/stable/#json-ipc)
- [mpv yt-dlp hook](https://github.com/mpv-player/mpv/blob/master/player/lua/ytdl_hook.lua)
- [GtkSharp](https://github.com/GtkSharp/GtkSharp)
- [yt-dlp](https://github.com/yt-dlp/yt-dlp)
