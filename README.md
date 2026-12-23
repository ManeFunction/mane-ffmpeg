# Mane FFmpeg

A small macOS/Linux/Windows video editor and audio converter on top of your system **ffmpeg**. Load one or more videos, cut and reorder them on a timeline, nudge a clip's audio to fix desync, check the result in the preview and export it with your own ffmpeg presets. Every ffmpeg and ffprobe call goes through [CliWrap](https://github.com/Tyrrrz/CliWrap), and the preview runs on **libmpv**.

It can also save single frames as pictures, extract audio from video files and convert a bunch of audio files at once.

Built with C#, .NET 10 and Avalonia 12.

![](https://raw.githubusercontent.com/wiki/ManeFunction/mane-ffmpeg/mane-ffmpeg-UI.png)

## Features

- **Timeline**
  - A video row (V1), a linked audio row (A1) and a second audio track (A2) for background music, all with waveforms.
  - Split at the playhead (S), delete, drag clips to reorder them and drag their edges to trim. Cuts always land on whole frames.
  - Undo and redo, zoom, and scroll, of course.
- **Files**
  - Videos are on the *Video* tab and audio files are on the *Audio* tab, each in its own pastel color. The app sorts them by what they actually contain. If you only need the sound of a video, drop it on the *Audio* tab or pick it in *Add audio…*.
  - Double-click a file to preview it on its own.
- **Audio replacement**
  - Drag an audio file from the *Audio* tab, or from Finder, onto a clip to play it instead of the clip's own sound. It starts at the clip's start and affects only that clip, so if you want to replace the sound of just a part of a video, split it first.
  - Drag the audio row to shift the new sound, the same way as a clip's own audio. If you split the clip, the sound continues across both halves.
  - *Loop audio* (in *Selection*) repeats the file, so the clip has no silence even when the sound is shifted. *Use original audio* brings the clip's own sound back.
- **A2 and volume**
  - Drag an audio file from the *Audio* tab, or from Finder, onto the A2 row to mix it in over the timeline's own sound (background music or a voice-over, for example). Drag A2 clips to move them and their edges to trim them (hold Shift to snap where the playhead snaps), split them with S and delete them like V1 clips.
  - A2 clips keep their place on the timeline when you edit V1. Everything that runs past the timeline's end is dimmed and isn't exported.
  - *Selection* has a volume slider (0–200 %) for the selected V1 or A2 clips, and a button that applies the volume more widely: to the other clips of the same video that play its own sound or, for an audio file, everywhere that file plays (clips it replaces on A1, and its A2 clips).
  - The preview mixes A1 and A2 and applies the volumes live, so you hear what you'll get in the export.
- **Audio offset**
  - Drag a clip on the audio row, use Alt+←/→, or type milliseconds in the inspector.
  - The offset *slips* the clip's audio: clip edges stay where they are, and the sound comes from slightly earlier or later in the same file, so cuts never open gaps.
  - Silence is added only where the shifted audio runs past the start or end of the file (hatched on A1).
  - "Use this offset for all clips of this video" shifts the whole recording at once.
- **Crop**
  - Click *Crop* above the preview (or press C) and drag on the picture: inside the rectangle to move it, an edge or a corner to resize it, or outside it to draw a new one. Hold Shift to keep its shape, or pick one (*Original*, 16:9, 9:16, 4:3, 4:5, 1:1). The rectangle shows its size in output pixels.
  - *Done* (Enter or Esc) shows the cropped picture in the preview. There is one crop for the whole export, and you can undo each drag.
- **Preview**
  - Smooth playback, exact seeking and frame stepping via libmpv.
  - The timeline plays as a single virtual file (an mpv EDL with separate video and audio streams), so cuts and audio offsets sound exactly as they will be exported.
  - Double-click a video in the list to preview it on its own, mark In/Out (I/O) and add the range (Enter).
- **Presets**
  - Presets are raw ffmpeg output options, and you can edit them in *Presets → Edit Presets…*. Built in:
    - **for storage (balanced)** (default): `-c:v libx265 -crf 23 -preset slow -pix_fmt yuv420p10le -x265-params aq-mode=3:psy-rdoq=1.0:no-sao=1 -c:a copy` → `.mp4`. 10-bit HEVC tuned to keep detail, so moving objects don't smear.
    - **for share (compatibility)**: `-c:v libx264 -crf 20 -preset medium -profile:v high -pix_fmt yuv420p -c:a aac -b:a 192k -movflags +faststart` → `.mp4`. Everyday video for messengers and social media: H.264 + AAC plays everywhere and starts before it finishes downloading.
    - **harsh compression**: `-c:v libx265 -crf 28 -preset slow -c:a copy` → `.mp4`. Smaller files, but softer in motion.
    - **copy (w/o encode)**: `-c:v copy -c:a copy` → same container as the source.
    - **copy to mp4 (w/o encode)**: `-c:v copy -c:a copy` → `.mp4`. The same stream copy, for sources in another container.
  - Add, duplicate and delete presets as you like, you can always restore the built-ins.
  - **Finder Quick Actions (macOS):** *Add to Quick Actions* in the presets window puts the preset in Finder's right-click menu, under *Quick Actions*.
    - It converts each selected video whole with that preset (audio presets save its sound) into the same folder, named like the original (`clip.mov` → `clip.mp4`). An existing file is never replaced, you get `clip-2.mp4` instead.
    - A small window shows the progress with Pause and Cancel, and a notification tells you when it's done.
    - Quick Actions are listed in the order you added them (after the system's own), so to rearrange them, remove them and add them again.
    - Each one is an Automator workflow in `~/Library/Services` that starts the app. It always runs the preset as it is now, follows renames (keeping its place) and is removed with the preset.
  - **Right-click menu (Linux):** *Add to right-click menu* does the same in Linux file managers, and each one you have installed gets its own item.
    - Files (Nautilus) and Caja have it under *Scripts → Mane FFmpeg*, Dolphin under *Mane FFmpeg*, and Nemo at the menu's top level.
    - Dolphin and Nemo show it for videos only. Files and Caja show scripts for any file, so a file without video is refused.
    - The items are small files in `~/.local/share/nautilus/scripts/Mane FFmpeg`, `~/.config/caja/scripts/Mane FFmpeg`, `~/.local/share/kio/servicemenus` and `~/.local/share/nemo/actions`.
  - **Right-click menu (Windows):** *Add to right-click menu* puts the preset in Explorer's menu for videos, under *Mane FFmpeg* (on Windows 11 under *Show more options* first).
    - Explorer starts the app once per selected file, but the copies gather in one window, which converts them all.
    - The items are registry keys under `HKEY_CURRENT_USER\Software\Classes\SystemFileAssociations\video\shell\ManeFfmpeg`, in the order you added them.
- **Export frames**
  - This is the export button's orange mode (in the ▾ next to it). Move the playhead to a frame and press M (or *Mark frame*) to mark it, and the mark shows up as an orange pin on the ruler. Press M on a marked frame to unmark it, click a pin to go to its frame, or use *Clear marks* to remove them all.
  - Marks are undoable and saved with the project. They belong to the video's frame, so they move with their clip when you move, trim or split it.
  - *Export frames* asks for the picture format (PNG, JPEG, WebP, AVIF, JPEG XL, TIFF or BMP, with the formats your ffmpeg can't write greyed out), its quality, the size (original, half, quarter, or at most a width), whether to crop like the exported video, and the folder.
  - Each marked frame is saved exactly as the preview shows it, named after its video and its time in it (`holiday_00-01-23.456.png`). Existing files are never replaced.
  - WebP and JPEG XL need an ffmpeg built with libwebp and libjxl. Homebrew's standard ffmpeg has neither, but Gyan's full build (Windows) and most Linux distributions' packages have both. See [Requirements](#requirements) for the *Install…* / *Upgrade…* buttons.
- **Export**
  - The progress bar, ETA, speed and Cancel button all stay inside the window.
  - You get a system notification when an export finishes or fails.
  - The computer doesn't go to sleep on its own while an export runs, but the display can still turn off.
  - "ffmpeg command" shows the exact commands that will run.
- **Projects**
  - `*.mfvp` files are readable JSON. They store edits, the export choice and the window layout, but no media.
  - Source paths are saved both absolute and relative to the project, so you can move a folder that holds the project and its videos together. And if some files are missing, you can relink them.
- **Compact mode**
  - The *Compact* button or ⇧⌘C hides the video preview and shrinks the window from the top, so the timeline and export controls stay where they are on screen. The video list and the selection inspector sit side by side, with play/pause in the timeline toolbar.
  - Only audio is decoded while compact. The mode is saved with the project.
- **Updates**
  - At launch the app checks GitHub for a newer release and shows the changelog since your version.
  - *Update* downloads it, checks its checksum and restarts into the new version. Each window asks to save first, and saved projects open again. If you don't want to restart right now, *Install on Quit* waits until you quit.
  - "Do not remind for this version" stays quiet until the next release. *Settings → Check for updates at startup* turns the check off, and *Check for Updates…* in the app menu (*Help* on Windows and Linux) looks on demand.
- **Several windows**
  - File → New Window. Each window is its own project with its own player and export, so you can export in one window while editing in another.

## Installation

Download the latest build from the [Releases page](https://github.com/ManeFunction/mane-ffmpeg/releases/latest). The builds are self-contained, so you don't need .NET, but you still need ffmpeg (and libmpv on macOS and Linux), see [Requirements](#requirements).

- **macOS**: `mane-ffmpeg-<version>-osx-arm64.zip` for Apple Silicon or `osx-x64` for Intel. Unzip it and move *Mane FFmpeg.app* to Applications. The app is signed ad hoc but not notarized, so macOS blocks the first start. Run `xattr -dr com.apple.quarantine "/Applications/Mane FFmpeg.app"`, or allow it in *System Settings → Privacy & Security*.
- **Linux**: `mane-ffmpeg-<version>-linux-x64.tar.gz` or `linux-arm64`. Run `tar xf mane-ffmpeg-*.tar.gz && ./mane-ffmpeg/install.sh`. It installs for the current user into `~/.local/opt/mane-ffmpeg`, with a menu entry, the `.mfvp` file type and a `mane-ffmpeg` command in `~/.local/bin`.
- **Windows**: `mane-ffmpeg-<version>-win-x64.zip` or `win-arm64`. Unzip it anywhere you can write to (not *Program Files*, so it can update itself) and run *Mane FFmpeg\ManeFfmpeg.exe*. The app isn't signed, so SmartScreen asks on the first start: *More info → Run anyway*. libmpv comes with it (`libmpv-2.dll`, an LGPL build of mpv, see `THIRD-PARTY-NOTICES.txt`).

### Uninstalling

**Settings → Uninstall…** removes Mane FFmpeg and everything it made. If you plan to reinstall it later, there is a checkbox to keep your presets and settings. The app asks to save open projects first, then quits, and a script finishes the job. The script logs to `mane-ffmpeg-uninstall.log` in a new `mane-ffmpeg-uninstall-…` folder in the temporary folder.

From a terminal, `--uninstall` asks the same in two [y/n] questions: whether to keep presets and settings, and whether to go ahead. With no answer (no terminal), nothing is removed. On Windows it opens a console window for the questions.

```sh
"/Applications/Mane FFmpeg.app/Contents/MacOS/ManeFfmpeg" --uninstall   # macOS
~/.local/opt/mane-ffmpeg/app/ManeFfmpeg --uninstall                     # Linux
"Mane FFmpeg\ManeFfmpeg.exe" --uninstall                                # Windows
```

What goes:
- The right-click menu items of every preset: Finder's Quick Actions, Explorer's *Mane FFmpeg* submenu, and the items in Files, Dolphin, Nemo and Caja.
- The `.mfvp` file type.
- Presets and settings (unless you keep them), caches, logs and temporary files.
- On Linux, the app menu entry, icon and `~/.local/bin/mane-ffmpeg` link. On Windows, the notification entry.
- The app itself: *Mane FFmpeg.app*, the Windows package folder, or the Linux bundle. A copy that doesn't run from a release package (`dotnet run`) keeps its own files.

What stays: ffmpeg, libmpv, Homebrew, winget and any other tools, plus your projects and videos.

The app refuses to uninstall while another copy of it is running, for example a conversion you started from the right-click menu.

## Requirements

| | macOS | Linux | Windows (10, 11) |
|---|---|---|---|
| ffmpeg + ffprobe (5.1+) | `brew install ffmpeg` | `sudo apt install ffmpeg` (or your distro's package) | `winget install Gyan.FFmpeg` (or Scoop, Chocolatey, any build) |
| libmpv (0.33+) for preview; built on FFmpeg 4.4+ to hear A2 there | IINA.app installed (its libmpv is used), or `brew install mpv` | `sudo apt install libmpv2` · `dnf install mpv-libs` · `pacman -S mpv` | included |
| Notifications | built in (`osascript`) | `notify-send` (libnotify) or `gdbus` | built in (toasts through Windows PowerShell) |
| Staying awake during exports | built in (IOKit power assertion) | `systemd-inhibit` (systemd) | built in (power request) |

The app looks for ffmpeg in your PATH and in the usual install folders: `/opt/homebrew/bin`, `/usr/local/bin`, `/usr/bin` and similar on macOS and Linux, and the command folders of winget, Scoop and Chocolatey on Windows. That matters because apps started from Finder don't get your shell PATH. You can also set the paths yourself in **Settings**.

When ffmpeg (or, on macOS, libmpv) is missing, the app offers to install it at startup, or later from **Settings → Install Missing Components…**:
- On macOS it uses Homebrew. If Homebrew itself is missing, its official installer opens in Terminal first, because it asks for your password. Then `brew install` runs inside the dialog, and you see its output. On macOS versions that Homebrew no longer supports, it builds from source, which can take an hour or more.
- On Windows it uses winget, which comes with Windows as *App Installer*. If winget is missing, the Microsoft Store opens on App Installer's page first. Then `winget install Gyan.FFmpeg` runs inside the dialog.

For WebP and JPEG XL pictures in *Export frames*, ffmpeg needs libwebp and libjxl. If yours doesn't have them, the Export frames dialog shows *Install…* and **Settings** shows *Upgrade…*:
- On macOS, Homebrew's standard ffmpeg has neither, so the first-run dialog offers both builds, with the standard one chosen by default.
  - On Apple Silicon the app installs Homebrew's ready-made `ffmpeg-full` and sets its path in Settings. It goes next to the standard ffmpeg and doesn't replace it, so mpv isn't affected. The download is much bigger though, because it brings some 45 libraries the app doesn't need.
  - On Intel Macs Homebrew has no ready-made `ffmpeg-full`, so it builds it and its libraries from source. That can take several hours, so choose it only if you really need these formats. It still installs next to the standard ffmpeg.
- On Windows, Gyan's full build already has both. The app installs it and uses it even when another ffmpeg is found first.
- On Linux, install your distribution's ffmpeg package (Debian, Ubuntu and Arch's have both).

Without libmpv you can still edit and export, the preview pane just shows an install hint.

## Build and run

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download). On Intel Macs Homebrew would compile it, so the official script is the simplest way:

```sh
curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 10.0   # installs to ~/.dotnet
export DOTNET_ROOT=$HOME/.dotnet PATH=$HOME/.dotnet:$PATH
```

```sh
dotnet run --project src/ManeFfmpeg.UI            # run
dotnet test                                        # unit + ffmpeg integration tests
scripts/package-macos.sh                           # → build/macos-<rid>/Mane FFmpeg.app
scripts/package-linux.sh                           # → build/linux-<rid>/mane-ffmpeg-<version>-<rid>.tar.gz
scripts/package-windows.sh                         # → build/windows-<rid>/mane-ffmpeg-<version>-<rid>.zip (needs 7-Zip)
```

The Windows package cross-builds from macOS or Linux. The script downloads the libmpv build pinned at its top and checks its SHA-256.

The preview player's tests run against a headless libmpv and are skipped when it can't be loaded. To use IINA's copy on macOS, start the run with `DYLD_FALLBACK_LIBRARY_PATH=/Applications/IINA.app/Contents/Frameworks:$HOME/lib:/usr/local/lib:/usr/lib dotnet test`.

The packaged apps are self-contained, so you don't need .NET to run them. The macOS bundle registers the `.mfvp` file type, so double-clicking a project opens it.

**Settings** has a button that registers or unregisters `.mfvp` projects with the app:
- On macOS it sets the Launch Services default.
- On Linux it installs the mime type and sets the default app for the current user.
- On Windows it registers the file type for the current user. If you picked another app for `.mfvp` in *Open with*, Windows keeps your choice.

When projects aren't registered, the app offers to do it at startup, after the setup step. That prompt has a "Do not show anymore" checkbox, which you can undo in **Settings**.

## How exports work

The planner (`src/ManeFfmpeg.Core/Ffmpeg/ExportPlanner.cs`) picks one of four strategies. You can always see the exact commands in the export bar.

| Situation | What runs |
|---|---|
| One untouched clip (whole file, no offset) | Your preset as-is: `ffmpeg -i SRC <preset> OUT` |
| One trimmed or offset clip, preset copies audio | The audio is cut losslessly first, then muxed with the encoded video, so `-c:a copy` is kept |
| Several clips or offsets, video encoded | One `-filter_complex` with trimmed inputs, per-clip audio slip (`adelay`/`apad`/`atrim`) and `concat`. `-c:a copy` falls back to the preset's audio fallback (default `-c:a aac -b:a 256k`) |
| Video copied (*copy (w/o encode)*) | ffconcat stream copy. Cuts start on the keyframe at or before each in point (turn on *Snap to keyframes* to see exact cuts). With audio offsets or replaced audio, only the audio is re-encoded |

Some details:
- Clips from differently sized sources are scaled and padded to the first clip's size and frame rate.
- A crop is cut from that joined picture with `crop=W:H:X:Y` (even numbers, because of 4:2:0 encodes), before the preset's own `-vf`. A copied picture can't be cropped, so presets that copy video refuse a cropped project.
- `-tag:v hvc1` and `-movflags +faststart` are added for HEVC in MP4/MOV, so QuickTime can play the file.
- MPEG-TS and other containers with unreliable seeking are handled by seeking early and trimming exactly.
- Replaced audio is always re-encoded, using the preset's audio fallback when the preset copies audio. Audio-only files are decoded from their start and trimmed by sample, because MP3 seeks land on estimated times. Looped audio repeats exactly one file length with `aloop`.
- A clip with a changed volume gets a `volume` filter, and its audio is re-encoded.
- A2 is built over the whole timeline (each clip cut to the sample, silence in between) and added to the clips' audio with `amix=normalize=0`, which is a plain sum, so neither track is turned down. With stream copy, A2 under each clip starts where that clip's copied video starts (its keyframe).

The integration tests check A/V sync of real exports. They take synthetic video with a flash and a beep every 2 s, cut, reorder and offset it, and then measure where the flashes and beeps land.

## Keyboard

| Key | Action |
|---|---|
| Space / K | Play / pause |
| ← / → | Previous / next frame |
| Shift+← / → | ∓1 second |
| J / L | ∓5 seconds |
| ↑ / ↓ | Previous / next cut |
| Home / End | Start / end |
| S (or B) | Split at the playhead |
| Delete / Backspace | Delete the selected clips |
| Alt+← / → | Audio 10 ms earlier / later |
| Alt+Shift+← / → | Audio 1 frame earlier / later |
| I / O / Enter | Mark In / Out / add the range (source preview) |
| C | Crop the picture on the preview; Enter or Esc finishes |
| M | Mark or unmark the frame at the playhead (*Export frames* mode) |
| Esc | Finish cropping / back to the timeline / clear the selection; closes Presets, Settings and message dialogs (as Cancel) |
| ⌘Z / ⇧⌘Z | Undo / redo (Ctrl on Linux and Windows) |
| ⌘N, ⌘O, ⌘S, ⇧⌘S, ⌘E, ⌘W | New window, open, save, save as, export, close |
| ⌘+ / ⌘− / ⌘0, or ⌘/Ctrl+wheel | Zoom in, zoom out, fit |
| ⇧⌘C (Ctrl+Shift+C on Linux and Windows) | Compact mode: hide the video preview (also the *Compact* button) |

Mouse:
- Click the ruler to seek, drag on it to scrub. Only the ruler moves the playhead, clicks on V1 and A1 just select. Hold Shift while scrubbing to snap the playhead to clip edges and to where a clip's audio starts, runs out or loops (shifted or short audio inside a clip).
- Click a clip to select it. Shift extends the selection, ⌘/Ctrl toggles a clip in or out of it.
- Double-click a clip (on V1, A1 or A2) to zoom so it fills the visible width.
- Drag a clip to reorder it, drag its edges to trim, and drag on the audio row to slip its audio (hold Shift to snap where the audio starts or ends to the clip's start or end, Alt/Option for fine steps).
- Drag an audio file from *Files → Audio* (or Finder, Explorer) onto a clip to replace its sound, or onto A2 to mix it in.
- Drag an A2 clip to move it, and its edges to trim it.

## Project layout

```
src/ManeFfmpeg.Core   model, editing, ffprobe/ffmpeg (planner, runner), waveforms, keyframes, libmpv binding, persistence
  Platforms/          everything that differs between systems: IPlatform, with MacPlatform, LinuxPlatform, WindowsPlatform
src/ManeFfmpeg.UI     Avalonia UI: windows, view models, timeline control, mpv video view
tests/                xUnit unit tests and real-ffmpeg integration tests
scripts/              macOS .app, Linux tarball and Windows zip packaging
```

Files on disk:
- Settings and presets: `~/Library/Application Support/Mane FFmpeg/` (Linux: `~/.config/mane-ffmpeg/`, Windows: `%APPDATA%\Mane FFmpeg\`).
- Caches (waveforms, the silence file used by previews): `~/Library/Caches/Mane FFmpeg/` (Linux: `~/.cache/mane-ffmpeg/`, Windows: `%LOCALAPPDATA%\Mane FFmpeg\Cache\`).
- Log: `~/Library/Logs/Mane FFmpeg/app.log` (Linux: `~/.cache/mane-ffmpeg/app.log`, Windows: `%LOCALAPPDATA%\Mane FFmpeg\Logs\app.log`).

## Known issues

- **ffmpeg 9.1: AAC can hang.** ffmpeg 9.1 has a rewritten AAC encoder that loops forever on some audio, for example on mostly-silent mono at 192 kbps. ffmpeg 9.0.2 converts the same file in under a second.
  - The app stops an ffmpeg that makes no progress for 2 minutes and reports the export or conversion as failed.
  - With ffmpeg 9.1, the main window and **Settings** show a warning.
  - Workaround: pick another AAC bitrate, another format, or install ffmpeg 9.0 (`choco install ffmpeg --version 9.0.2` on Windows).

## Notes and limitations

- **libmpv from IINA.** It resolves its dependencies through `@rpath`, so the app needs `DYLD_FALLBACK_LIBRARY_PATH` set when it starts.
  - The packaged app sets it in `Info.plist`.
  - `dotnet run` relaunches itself once with the variable set.
- **Stream-copy cuts.** They can only start on keyframes, and with open-GOP sources you may see a frame of artifacts at the boundaries. That's the price of cutting without re-encoding.
- **Sleeping display.** The app won't start while the display is asleep, because Avalonia's macOS backend needs an active display.
- **Windows, run as administrator.** Windows doesn't let Explorer drop files on an app that runs as administrator, so dragging videos or audio onto the window does nothing, and the Files panel shows a warning. *Add videos…* and *Add audio…* still work. Actually, the app doesn't need admin rights, so just start it normally.
- **Development automation.** Debug builds can be driven by a script (`MANE_FFMPEG_SCRIPT=file`) for end-to-end checks. See `src/ManeFfmpeg.UI/Services/DebugAutomation.cs`.

## Repository info

This repo follows the [Conventional Commits](https://www.conventionalcommits.org/) specification. All the changes are listed in [CHANGELOG.md](CHANGELOG.md).

[![GitHub release (latest by date)](https://img.shields.io/github/v/release/ManeFunction/mane-ffmpeg)](https://github.com/ManeFunction/mane-ffmpeg/releases/latest)
[![GitHub All Releases](https://img.shields.io/github/downloads/ManeFunction/mane-ffmpeg/total)](https://github.com/ManeFunction/mane-ffmpeg/releases)
[![GitHub Sponsors](https://img.shields.io/github/sponsors/ManeFunction?label=Sponsor&logo=GitHubSponsors&style=flat)](https://github.com/sponsors/ManeFunction)
