# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/),
and this project adheres to [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Fixed
- An export that fails or is cancelled no longer deletes the file it was going to replace. The new file takes the old
  one's place only when it's completely done.
- Linux: uninstalling deletes only the app's own files. Before, it could delete the whole folder around `app/` with
  everything you keep there, if that folder had any `install.sh` in it.
- Windows: updating and uninstalling leave your own files in the app's folder alone (an `ffmpeg.exe` you put there, for
  example). Before, they were deleted together with the old version. This works for updates from this version on.
- Stream copy refuses to join clips that play back broken or wrong together: HEVC encoded with other settings, another
  rotation or pixel shape. Before, it only compared the codec, size and colors.
- Clips with non-square pixels (most DV and DVD video) no longer come out squeezed when they're joined with clips of
  another size.
- A damaged `presets.json` or `settings.json` no longer resets everything to the defaults. What can be read is kept, the
  app tells you about the rest, and the damaged file is saved next to it as `.bad`.
- Two running copies of the app no longer overwrite each other's presets and settings.
- Closing a window asks to save whenever something would be lost. Before, it didn't ask when the timeline was empty, even
  with imported files or when you had just cleared a saved project.
- Edits you make while a project is being saved no longer count as saved.
- Edits you make while the app looks for keyframes (at the start of a stream copy export) no longer get into that export.
- An export can't replace any of the project's own files. Before, it only checked the files on the timeline and missed
  paths that go through a linked folder.
- Opening the same project twice quickly, or through a linked folder, no longer opens it in two windows.
- Sound that starts later than its video, or has a gap in its timestamps, stays in sync in exports. Before, everything
  after the missing part played too early.
- Stream copy works with AVI videos that have B-frames. Before, the app found no keyframes in them and the export failed.
- When a video's keyframes can't be read, the export says so instead of cutting at the wrong places, and the next try reads
  them again.
- Very slow video encoders (AV1 at its slowest presets in 4K) are no longer stopped after 2 minutes without a new frame.
- Keys pressed in an open dropdown (the preset list, for example) pick from it. Before, the arrows moved the playhead and
  Delete removed the selected clips.
- An update set to install on quit is installed even if you check for updates again or open another copy of the app
  before quitting.
- Uninstalling checks that the app can be deleted before it removes anything. Before, a copy in a read-only folder stayed
  while its settings and menu items were gone.
- Uninstalling on Linux removes the icon and the `mane-ffmpeg` command even when the app menu entry was never installed.
- On Linux with several users, everyone can export. Before, only the first one to use the app could, because its temporary
  files were in a folder in `/tmp` that belonged to them. They're in the app's cache folder now.
- A project saved on a monitor that's no longer connected opens on the main one instead of off screen.
- On Linux, the installer puts the menu entry, icon and `.mfvp` file type where `XDG_DATA_HOME` says, and the menu entry
  works when the home folder has a space in its path.
- Updating on Linux no longer turns the `.mfvp` file type back on after you turned it off. This works from the update after
  this one.
- A waveform that couldn't be read is tried again when the video is opened again. Before, it stayed empty or cut off, even
  after a restart.

## [3.2.2] - 2026-12-21

### Added
- **Settings → Uninstall…** removes Mane FFmpeg and everything it made: right-click menu items, the `.mfvp` file type,
  presets and settings (you can keep these), caches, logs and the app itself. Your projects and videos stay, and so do
  ffmpeg, libmpv and other tools.
- `--uninstall` does the same from a terminal, after two [y/n] questions.

### Fixed
- The presets window now warns you when it can't rename or remove a preset's Quick Action or right-click menu item.
  Before, the old item just stayed there silently.
- The preview no longer gets stuck on loading, or plays the wrong audio stream, when a small file opens too quickly.

## [3.2.1] - 2026-12-18
### Fixed
- Linux: a line break in a preset's id no longer breaks its Dolphin and Nemo menu entries.
- Videos sent from the right-click menu to an already open conversion window are no longer converted twice when that
  window is slow to answer.
- Videos handed over to a copy of the app that has nothing of its own to convert are no longer lost.
- Linux: the main window no longer takes dropped videos while a question is open inside it.

## [3.2.0] - 2026-12-18

Convert videos with a preset straight from the right-click menu of Linux file managers and Windows Explorer.

### Added
- Linux: *Add to right-click menu* in the presets window puts a preset in the menu of Files (Nautilus), Dolphin, Nemo
  and Caja, like Quick Actions on macOS. The button shows up only when one of them is installed.
- Windows: *Add to right-click menu* puts a preset in Explorer's menu for videos, under *Mane FFmpeg* (on Windows 11,
  under *Show more options* first).
- Videos selected together are converted in one window, instead of one window per file.

### Changed
- The Quick Action conversion window says *Show in folder* instead of *Show in Finder*, like the main window.

### Fixed
- Linux: all questions and message boxes now appear inside the window that asks. On Hyprland, a separate *Save changes?*
  window could pull the cursor to its center and lose focus. Window shortcuts wait until you answer.

## [3.1.0] - 2026-12-13

New Export frames mode to save marked frames as pictures, and an easy way to install an ffmpeg that writes WebP and JPEG XL.

### Added
- **Export frames**: a fourth, orange mode of the export button that saves frames as pictures.
  - Press M (or *Mark frame*) to mark the frame at the playhead, and again to unmark it. Marks are undoable, saved with
    the project (format 5) and stay on their frame when the clip is moved, trimmed or split.
  - Choose the format (PNG, JPEG, WebP, AVIF, JPEG XL, TIFF or BMP), quality, size, crop and folder. Existing files are
    never replaced.
  - The project is read-only while frames are exported.
- **ffmpeg with WebP and JPEG XL**: *Install…* in the Export frames dialog and *Upgrade…* in Settings get you an ffmpeg
  that writes both.
  - macOS: Homebrew's `ffmpeg-full`, next to the standard ffmpeg. It's ready-made on Apple Silicon, but on Intel Macs it
    builds from source, which can take several hours. The first-run dialog offers it too.
  - Windows: Gyan's full build.
  - Linux: the app tells you to install your distribution's package, which has both.

## [3.0.0] - 2026-12-03

New mode for batch audio conversion, an experimental de-sync repair tool that fixes gaps and lags in stream recordings, and a huge UI improvement for Linux, especially on Hyprland!

Minimal ffmpeg version moved from 5.0 to 5.1.

### Added
- **Repair de-sync** (*Tools* menu): finds the places where a recording's audio timestamps break and cuts the clips
  around them, so sound and picture stay in sync in the preview and in exports.
  - Fixes gaps, audio squeezed into a moment, and stretches the recorder wrote twice.
  - With *Snap to keyframes* on, repeated picture isn't cut out, only the sound is slipped.
  - One Undo reverts the whole repair.
- **Convert audio**: a third, purple mode of the export button that converts every file on the *Audio* tab.
  - Formats: MP3, AAC, Opus, Ogg Vorbis, WMA, AC-3, E-AC-3, MP2, FLAC, ALAC, WavPack, WAV and AIFF.
  - Set the quality, sample rate, channels, folder and how many files convert at once. Each file shows its own progress.
  - Existing files are never replaced.
- With ffmpeg 9.1, the main window and Settings warn about its AAC encoder hang. See *Known issues* in the README.

### Changed
- *Check clipping* moved into the new *Tools* menu. Choose it again to cancel a running check.
- The project is read-only while *Check clipping*, *Repair de-sync* or *Convert audio* runs, and only one of them runs at
  a time. You can still play, seek, zoom and select.
- Gray buttons have the same shade everywhere, and button labels are aligned.
- ffmpeg 5.1 or newer is needed. With 5.0 the app warns that some features may fail.

### Fixed
- Linux: dialogs now tell the window manager they are modal, so they no longer flicker or pull the cursor back on
  Hyprland.
- Linux: questions of the presets and setup windows appear inside that window. On Hyprland, a dialog over a dialog
  couldn't keep focus, and its buttons could stop reacting to clicks.
- Linux: tooltips, menus and dropdowns are drawn inside the window, so it no longer flickers when you hover over buttons.
- An ffmpeg that makes no progress for 2 minutes is stopped with an error, instead of running forever.

## [2.5.0] - 2026-11-25
### Added
- **Finder Quick Actions (macOS):** *Add to Quick Actions* in the presets window puts a video or audio preset in Finder's
  right-click menu. It converts each selected video whole into the same folder and never replaces existing files. A small
  window shows the progress, with Pause and Cancel. Renaming or deleting the preset updates its Quick Action.

### Changed
- The app remembers the last video and audio presets and the export button's mode after a restart. A project still opens
  with its own video preset.

## [2.4.0] - 2026-11-23
### Added
- Windows and Linux: a *Help* menu with *Check for Updates…* and *About Mane FFmpeg*, which only macOS had.
- Double-click a clip on the timeline to zoom so that it fills the visible width.

### Changed
- After a clipping check, its button turns into *Clear clipping*, which removes the marks.
- Hold Shift while slipping audio on A1 to snap its start or end to the clip's edges. Fine steps moved from Shift to Alt
  (Option on macOS).

## [2.3.0] - 2026-11-20
### Added
- **Extract audio:** a new mode of the export button (in the dropdown next to it) that saves only the timeline's audio.
- Audio presets, on their own tab in the presets window. Built-in: "extract audio (as is)", "m4a (AAC 256k)" and
  "mp3 (V0)". "extract audio (as is)" copies a single clip's audio without re-encoding, and falls back to lossless FLAC
  for several clips, replaced audio or offsets that need silence.
- **A2: a second audio track** for background music and voice-overs. Drag an audio file onto it, then move, trim, split or
  delete its clips. Hold Shift to snap.
- Volume for each clip (0–200 %), with a button that applies it to the other clips of the same video or audio file. The
  preview follows live. Audio with a changed volume is re-encoded.
- **Level meters** left of the timeline: one peak bar per channel. A red marker lights up when a channel clips and stays
  until you click the meters.
- **Track volume:** click the A1 or A2 label to select the whole track and set its volume (0–200 %), on top of the clips'
  own volumes.
- **Quick mute:** click the speaker icon next to the preview's volume slider.
- **Check clipping:** checks the whole timeline's audio as it would be exported and marks clipped places red. A 20-minute
  timeline takes about 2 seconds.

### Changed
- Projects with changed volumes or A2 clips are saved as format 4, which older versions refuse to open.
- The presets window has Video and Audio tabs. Your existing presets are on the Video tab.
- You need a libmpv built on FFmpeg 4.4 or newer to hear A2 in the preview. Exports mix A2 anyway.

### Fixed
- On a busy machine, the playhead could jump to the next keyframe after loading a timeline with A2 or changed volumes, or
  after a change to the mix.

## [2.2.2] - 2026-11-18
> [!IMPORTANT]
> ⚠️ **If you are on Windows, please update to this version manually!**
> The built-in updater is broken in previous releases.

### Fixed
- Windows: updates now install wherever the app was unpacked. Before, the old version stayed and the same update was
  offered again after the restart. update.log now says which file couldn't be moved, and why.

## [2.2.1] - 2026-11-18
### Added
- Settings has a "Check Now" button next to "Check for updates at startup".
- Windows: when the app runs as administrator, the Files panel warns that you can't drop files from Explorer, because
  Windows blocks that.

### Changed
- Clicking a clip on V1 or A1 only selects it, and clicking an empty part of a row clears the selection. Only the ruler
  moves the playhead now.

### Fixed
- The Register/Unregister button in Settings keeps its width, so the buttons beside it no longer jump.
- The installer's output in "Install Missing Components" wraps long lines.
- Windows: installing ffmpeg no longer fails with "exit code -1978335189" when winget already has it.
- Windows: the app finds a winget ffmpeg that was installed after it started or without admin rights, so you don't have
  to restart it as administrator.

## [2.2.0] - 2026-11-18
**🎊 First Windows release! 🎊**

### Added
- Windows builds (`win-x64`, `win-arm64`) with every feature of the macOS and Linux ones. libmpv is bundled, and the app
  offers to install ffmpeg with winget.
- The audio row shows "Loading…" while a clip's waveform is being built.

### Changed
- All the code that differs between macOS, Linux and Windows is now behind one platform layer
  (`src/ManeFfmpeg.Core/Platforms`).
- Projects made on Windows find their media on macOS and Linux.
- Tooltips show shortcuts the way your system writes them.

### Fixed
- The timeline no longer scrolls into empty space when playback gets near the end of the project.
- Waveforms line up with the sound you hear. They drifted for files with gaps or bursts in audio timestamps.
- With ffmpeg 9, a single clip with copied AAC audio no longer plays its audio ~30 ms early.
- A single clip with copied audio no longer plays it up to one packet early (up to 85 ms for ALAC, 21 ms for AAC).

## [2.1.1] - 2026-11-12
### Changed
- While cropping, the preview's close button (✕) cancels the crop instead of hiding the preview. *Hide preview* and ⇧⌘C
  cancel it too, and still hide the preview.

### Fixed
- You can drag the crop rectangle from anywhere inside it. Before, only the border and the handles reacted to the mouse.
- The crop size shown is the size exported, also for videos with non-square pixels and odd sizes.
- Projects that used your own *plane copy but mp4* preset open with *copy to mp4 (w/o encode)*, instead of asking to add
  the old one again.
- *Edit → Reset Crop* is disabled while nothing is cropped.

## [2.1.0] - 2026-11-12
### Added
- Crop the picture right on the preview: click *Crop* (or press C) and drag. Hold Shift to keep the shape, or pick
  *Original*, 16:9, 9:16, 4:3, 4:5 or 1:1. *Done* (Enter or Esc) shows the result, and each drag can be undone.
- Presets that copy video refuse a cropped project. Projects with a crop are saved as format 3, which older versions
  refuse to open.

### Fixed
- Labels in dropdown lists are centered in their rows.

## [2.0.0] - 2026-11-05
**♬ You can import and edit audio now! ♬**

### Added
- **Files** panel (was *Videos*) with *Video* and *Audio* tabs. Add audio with *+ Add audio…*, *File → Add Audio…* (⇧⌘I)
  or by dropping files on the window. Videos dropped on the *Audio* tab are added for their sound.
- Replace a clip's sound: drag an audio file onto the clip, then drag the audio row to shift it. To replace only a part,
  split the video first.
- *Loop audio* repeats a replaced sound, so the clip has no silence. *Use original audio* brings the clip's own sound back.
- Replaced audio is always re-encoded. Projects with audio files are saved as format 2, which older versions refuse to
  open.
- Hold Shift while dragging the playhead to snap it to clip and audio edges.
- **copy to mp4 (w/o encode)** built-in preset: stream copy into an MP4. It takes the place of your own preset named
  *plane copy but mp4*, if you have one.

### Changed
- Built-in presets are renamed: *for storage (balanced)*, *for share (compatibility)* (was *share*),
  *harsh compression* and *copy (w/o encode)* (was *plane copy*). Names you edited yourself stay.

### Fixed
- Exports that join clips with different audio formats use the highest sample rate and the widest channel layout, instead
  of the first clip's format.
- *Check for Updates…* could stay greyed out for the rest of the session.
- Restarting for an update no longer stops a running export when another window answers *Cancel*.
- A possible crash when closing a window during a slow seek.

## [1.0.0] - 2026-11-02
### Added
- **share** built-in preset for everyday video to post or send: H.264 + AAC in an MP4 that plays on any phone or browser.
- Updates: at launch the app looks for a newer release on GitHub, shows what changed, and can install it right away or
  when you quit. You can skip a release, turn the check off in Settings, or use *Check for Updates…* in the app menu.

### Fixed
- The UI no longer freezes while the preview plays, and 1080p60 video plays at close to its full frame rate on older Macs
  instead of about 22 fps.
- Dragging the playhead updates the preview while the pointer moves, also for video with long gaps between keyframes.

## [0.9.0] - 2026-10-26
### Added
- First release: a small macOS/Linux video editor on top of the system ffmpeg, with a libmpv preview.
- Timeline with a video row and a linked audio row with waveforms: split, delete, reorder and trim clips on whole
  frames, with undo/redo, zoom and scroll.
- Audio offsets that slip a clip's audio without moving its edges, per clip or for every clip of a video.
- Preview of the whole timeline as it will be exported, and of a single source with In/Out marks.
- Editable ffmpeg presets with three built-ins (*for storage*, *harsh*, *plane copy*), and an export bar with progress,
  ETA, pause/resume and cancel. You get a notification when an export ends, and the computer stays awake while it runs.
- `*.mfvp` projects as readable JSON that survive moving the project folder, with relinking of missing files.
- Compact mode, several windows, and an offer to install a missing ffmpeg or libmpv with Homebrew on macOS.
- Downloads on the GitHub releases page: a macOS app (Apple Silicon and Intel) and a Linux tarball (x64 and arm64).
