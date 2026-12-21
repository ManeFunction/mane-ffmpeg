# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/),
and this project adheres to [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [3.2.2] - 2026-12-21

### Added
- **Settings → Uninstall…** removes Mane FFmpeg and everything it made: the right-click menu items of every preset, the
  `.mfvp` file type, presets and settings, caches, logs and temporary files, and the app itself, once it has quit. A
  checkbox keeps the presets and settings. ffmpeg, libmpv and other tools stay, and so do projects and videos.
- `--uninstall` does the same from a terminal, after two [y/n] questions: keep presets and settings, and go ahead.

### Fixed
- The presets window now warns when a preset's Quick Action or right-click menu item couldn't be renamed with the
  preset or removed when the preset was deleted. Before, the preset changed and the old menu item stayed with no
  warning; the error only went to the log.
- The preview no longer misses the end of loading a small file that opens before mpv has reported its playlist
  entry. When that happened, the preview played the file's first audio stream instead of the chosen one, and stayed
  marked as still loading.

## [3.2.1] - 2026-12-18
### Fixed
- Linux: a preset whose id has a line break no longer breaks its Dolphin and Nemo right-click menu entries, or adds
  lines of its own to them.
- Videos sent from the right-click menu to an already open conversion window are no longer converted twice when that
  window was slow to answer.
- A copy of the app that has no videos of its own to convert no longer accepts videos handed over by another copy and
  then drops them.
- Linux: the main window no longer takes dropped videos while a question is open inside it, as it already didn't
  behind a dialog window.

## [3.2.0] - 2026-12-18

Convert videos with a preset straight from the right-click menu of Linux file managers and Windows Explorer.

### Added
- Linux: *Add to right-click menu* in the presets window puts a preset in the right-click menu of Files (Nautilus),
  Dolphin, Nemo and Caja, like Finder's Quick Actions on macOS. Select videos, right-click, and choose the preset
  (under *Scripts → Mane FFmpeg* in Files and Caja, *Mane FFmpeg* in Dolphin) to convert them all next to the
  originals. The button only shows when one of these file managers is installed.
- Windows: *Add to right-click menu* puts a preset in Explorer's right-click menu for videos, in a *Mane FFmpeg*
  submenu (under *Show more options* on Windows 11). Videos selected together are converted in one window.
- Copies of the app started for the same preset at about the same time now pass their files to the first one, so one
  window converts them all instead of one window per file.

### Changed
- The conversion window started from a Quick Action says *Show in folder*, like the main window, instead of
  *Show in Finder*.

### Fixed
- Linux: every question and message box (*Save changes?* when closing a project, *An export is still running*,
  removing a file, About, errors) now appears inside the window that asks it, as the presets and setup windows' questions
  already did. On Hyprland, *Save changes?* in a window of its own could pull the cursor to its center and lose focus
  when the cursor touched the main window. While a question is open, the window's shortcuts (Space, Delete, Ctrl+S,
  Ctrl+Z…) wait for the answer.

## [3.1.0] - 2026-12-13

New Export frames mode to save marked frames as pictures, and an easy way to install an ffmpeg that writes WebP and JPEG XL.

### Added
- **Export frames**: a fourth, orange mode of the export button that saves frames of the video as pictures. In this
  mode, M (or *Mark frame* on the timeline's toolbar) marks the frame at the playhead with an orange pin
  on the ruler; M on a marked frame unmarks it, a click on a pin goes to its frame, and *Clear marks* removes them all.
  Marks are undoable and saved with the project (project format 5), and they stay on their frame when its clip is moved,
  trimmed or split. The export button then opens a dialog for the picture format (PNG, JPEG, WebP, AVIF, JPEG XL, TIFF
  or BMP; formats your ffmpeg can't write are greyed out), quality, size (original, half, quarter, or at most 3840,
  2560, 1920, 1280 or 640 px wide), cropping like the exported video, and the folder. Each picture is exactly the frame
  the preview showed, with square pixels, named after its video and its time in it (`holiday_00-01-23.456.png`);
  existing files are never replaced. The project is read-only while frames are exported, as it is while a tool runs.
- **ffmpeg with WebP and JPEG XL**: the Export frames dialog's *Install…* button (shown for a format your ffmpeg can't
  write) and Settings' *Upgrade…* button install an ffmpeg that writes both. On macOS that's Homebrew's `ffmpeg-full`,
  installed next to the standard ffmpeg; it's ready-made on Apple Silicon and built from source on Intel Macs, which can
  take several hours. The first-run install dialog on macOS offers it next to the standard ffmpeg, which stays the
  default, with the difference explained. On Windows it installs Gyan's full build, which already has both, and points
  Settings at it when another ffmpeg is found first. On Linux, Settings and the dialog say to install the
  distribution's ffmpeg package, which has both.

## [3.0.0] - 2026-12-03

New audio conversion mode for bunch conversion, audio de-sync repair tool (experimental) to fix stream records gaps and lags, and hude UI improvement for Linux, especially on Hyprland!

Minimal ffmpeg version moved from 5.0 to 5.1.

### Added
- **Repair de-sync** (*Tools* menu): finds the places where a video's audio timestamps break and cuts the clips
  around them, so the sound stays in sync with the picture in the preview and in every export. Breaks are gaps in
  the audio, and audio squeezed into a moment, which recorders write when they re-send a second of sound after a
  hiccup. From such a place on, the sound used to play seconds late. A gap gets one cut right after it. The piece over
  squeezed audio plays the clean sound just before it instead, slipped by the piece's length. It also finds stretches a
  recorder wrote twice with ordinary timestamps (repeated audio packets, and the picture replayed with them), after
  which picture and sound go on shifted by different amounts: the repeated picture is cut out and the sound after it is
  slipped back in sync, also in later clips of the same video. While *Snap to keyframes* is on, cuts land on keyframes
  like any split, so the repeated picture stays and only the slip is applied. One Undo reverts the whole repair.
- **Convert audio**: a third, purple mode of the export button that converts every file on the *Audio* tab to another
  format: MP3, AAC, Opus, Ogg Vorbis, WMA, AC-3, E-AC-3, MP2, FLAC, ALAC, WavPack, WAV or AIFF. A dialog sets the
  quality (bitrate, VBR level, bit depth or compression), sample rate, channels, the folder (or next to each file) and
  how many files convert at once. Below 32 kHz, MP3 and MP2 offer only the bitrates that sample rate allows (MP2 gains
  160 kbps), and a file kept at its own low rate is converted at the highest bitrate it allows. The folder must be a
  full path (`~` is your home folder). Each file shows its own progress bar and result on its row. Existing files are never
  replaced, and the originals stay as they are. While the mode is on, the Files panel stays on the *Audio* tab. If the
  mode switched to that tab itself, it goes back to *Video* when you leave the mode. The project is read-only while
  files convert.
- With ffmpeg 9.1, the main window and Settings warn about its AAC encoder hang. See *Known issues* in the README.

### Changed
- *Check clipping* moved into the new *Tools* menu next to the timeline's duration. While a check runs, the *Tools*
  button shows its progress, and choosing the check again in the menu cancels it.
- While a tool runs (*Check clipping*, *Repair de-sync* or *Convert audio*), the project is read-only. You can't move, trim, split or
  delete clips, slip audio, change volumes, crop, add or remove files, or undo, so the result always matches the
  timeline it was made for. You can still play, seek, zoom, and select clips and tracks to see their settings.
  Only one of them runs at a time; cancel it (from the *Tools* menu, or the export bar for *Convert audio*) to edit
  again.
- Gray buttons have the same shade everywhere. They used to be see-through, so they looked lighter on panels than in
  dialogs or on the timeline's header. Labels on the timeline's toolbar now share one line (*Tools* and the buttons
  right of it sat a pixel lower than *Split*; on Linux, *Split* itself was taller with its label lower, because its ✂
  came from a fallback font and is now a drawn icon), and buttons that fill a column centre their label (*Add*, *Duplicate*,
  *Delete* in the presets window, *Reset* and the frame and *Use this … for all clips* buttons in the selection
  panel).
- ffmpeg 5.1 or newer is needed; with 5.0 the app warns that some features may fail.

### Fixed
- Linux: dialogs (About, Settings, Presets, Convert audio, updates and message boxes) now tell the window manager
  they are modal. Before, moving the mouse over the main window while a dialog was open could make the dialog flicker
  between focused and unfocused, and on Hyprland the cursor jumped back to the dialog's center. Window managers can
  now keep focus on the dialog and keep it above the main window.
- Linux: questions asked by the presets and setup windows (*Save changes?* on close, *Restore the built-in presets?*,
  *Stop installing?*) appear inside that window instead of in a window of their own. On Hyprland a dialog over a
  dialog couldn't keep focus: the cursor stuck to its center while focus blinked between the two windows, and if the
  cursor got out, the question's buttons stopped reacting to clicks.
- Linux: tooltips, menus and dropdowns are drawn inside the window. As separate windows, a window manager could
  focus each one as it opened (Hyprland does), so the main window flickered while you hovered over buttons. A popup
  now can't extend past the window's edge: near an edge it moves inward, and in a small window a long dropdown scrolls.
- An ffmpeg that stops making progress for 2 minutes is stopped, and the export or conversion fails with an error
  instead of running forever. ffmpeg 9.1's AAC encoder hangs this way on some audio (mono at 192 kbps).

## [2.5.0] - 2026-11-25
### Added
- **Finder Quick Actions (macOS):** a new *Add to Quick Actions* button in the presets window, for video and audio
  presets. Right-click videos in Finder → *Quick Actions* → the preset's name converts each whole video with it, in
  the same folder (`clip.mov` → `clip.mp4`, or `clip-2.mp4` if that exists). A small progress window with Pause and
  Cancel shows while it runs, and a notification says when it's done. The button turns into *Remove from Quick
  Actions*; renaming a preset renames its Quick Action, and deleting the preset removes it. Quick Actions are enabled
  as soon as they're added, with a speaker icon for audio presets, and are listed in the order they were added.

### Changed
- The app remembers the last video and audio presets you chose, and whether the export button was on *Export video*
  or *Extract audio*, and starts with them after a restart. A project you open still uses the video preset saved in it.

## [2.4.0] - 2026-11-23
### Added
- On Windows and Linux, a *Help* menu at the end of the menu bar with *Check for Updates…* and *About Mane FFmpeg*,
  which only the macOS app menu had.
- Double-clicking a clip on the timeline (V1, A1 or A2) zooms and scrolls so that clip fills the visible width, the
  way *Fit Timeline* does for the whole project.

### Changed
- Once the clipping check has marked the timeline, its button turns into *Clear clipping*, which removes the marks.
- Slipping a clip's audio on A1 with Shift held now snaps where the audio starts or runs out (or loops) to the clip's
  start or end. Fine steps (a tenth of the pointer's speed) moved from Shift to Alt (Option on macOS).

## [2.3.0] - 2026-11-20
### Added
- **Extract audio:** the export button has a dropdown arrow, that switches it to "Extract audio"
  mode. In that mode the preset menu lists audio presets, and the button saves only the timeline's audio.
- Audio presets, on a new Audio tab in the presets window. Built-in: "extract audio (as is)", "m4a (AAC 256k)" and
  "mp3 (V0)". "extract audio (as is)" copies a single clip's own audio without re-encoding, into the file type its
  codec belongs in (.m4a for AAC and ALAC, .mp3, .flac, .opus, .wav…; .mka for anything else). Several clips,
  replaced audio, or offsets that need silence are encoded losslessly to FLAC. A file name you chose is checked against
  what will be written: audio that the file type can't hold is encoded with the preset's fallback, or the export
  says which file type to use.
- **A2: a second audio track** under A1, for background music and voice-overs. Drag an audio file from the Audio tab (or
  from Finder or Explorer) onto the A2 row to mix it in at that point. A2 clips can be moved, trimmed, split and
  deleted; hold Shift while moving a clip or dragging an edge to snap it where the playhead snaps (clip and audio
  edges).
- Volume for each clip: Selection has a 0–200 % slider for the selected V1 or A2 clips, a 100 % reset, and a button
  that applies the volume more widely. For a clip playing its own sound it reaches the other clips of that video
  that still play their own sound (not those whose sound was replaced). For an audio file it reaches every place
  that file plays, on A1 and A2. A changed volume shows as a
  badge on the clip and scales its waveform. The preview applies it live while the slider moves. Audio whose volume
  is changed is re-encoded, using the preset's audio fallback where the preset copies audio.
- **Level meters** left of the timeline: one peak bar per channel of what the preview plays (clip volumes and A2
  included, the preview's own volume not), on a dBFS scale with a peak-hold tick. A red marker on top of a bar lights
  up when that channel clips (reaches full scale) and stays lit until you click the meters. The strip is as wide as
  the channels need: mono, stereo, 5.1…
- **Track volume:** the A1 and A2 labels on the timeline are buttons. Clicking one selects that whole track, and
  Selection then has a 0–200 % volume for it. The track volume is applied on top of each clip's own volume, so an 80 %
  clip on a 50 % track plays at 40 %. It is part of the project (undoable, saved) and is applied in the preview,
  the level meters, the waveforms and the export.
- **Quick mute:** click the speaker icon next to the preview's volume slider to mute or unmute the preview. Unmuting
  returns to the volume it had before; if the slider was dragged down to 0 %, it goes back to 100 %. While muted, the
  icon shows a crossed-out speaker.
- **Check clipping:** a button above the timeline checks the whole timeline's audio for clipping, mixed exactly as it
  would be exported, with every clip, A1 and A2 volume applied. Only the audio is decoded, so it runs at hundreds of
  times real time (a 20-minute timeline takes about 2 seconds). Clipped places are marked red on the ruler and over the
  audio rows, and the status line gives how many there are and the loudest peak. After an edit the marks fade until
  the next check. Click the button again while it runs to cancel.

### Changed
- Projects with clip or track volumes or A2 clips are saved as format 4, which older versions refuse to open rather than
  silently dropping them.
- The presets window has Video and Audio tabs. Existing presets are video presets; the built-in audio presets are
  added after them. If an older version saves the presets file in between, the built-in audio presets come back as
  audio presets.
- Hearing A2 in the preview needs a libmpv built on FFmpeg 4.4 or newer. With an older one the preview plays A1 alone
  and says so; the export still mixes A2.
### Fixed
- On a busy machine the preview could put the playhead on the next keyframe (up to a GOP later) after loading a
  timeline with changed clip volumes or A2, or after a change to the mix. It now checks where the preview landed and
  seeks back again.

## [2.2.2] - 2026-11-18
> [!IMPORTANT]
> ⚠️ **If you are on Windows, please update to this version manually!**
> Previous releases have broken built-in updater.

### Fixed
- Windows: a downloaded update now installs wherever the app was unpacked (the Desktop, Downloads, any folder).
  Started from Explorer, the app passed its own folder to the update as the current folder, and Windows won't rename
  a folder that is in use that way. So the old version stayed, and the same update was offered again after the
  restart. The update now starts outside the app's folder. When something else still holds the folder (a Command
  Prompt opened there, OneDrive), it replaces the files inside the folder instead, and puts the old ones back if a
  file stays locked. update.log now says which file couldn't be moved, and why.

## [2.2.1] - 2026-11-18
### Added
- Settings has a "Check Now" button next to "Check for updates at startup". It runs the same check as the menu's
  "Check for Updates…", and the update window opens over Settings.
- Windows: when the app runs as administrator, the Files panel warns that files can't be dropped from Explorer
  (Windows blocks that), and suggests "Add videos…" or starting the app normally.

### Changed
- Clicking a clip on the timeline (V1 or A1) only selects it and leaves the playhead where it is; clicking an empty
  part of the track rows clears the selection without seeking. The playhead now moves only from the ruler above V1.

### Fixed
- In Settings, the Register/Unregister button keeps its width when its label changes, so the buttons beside it no
  longer jump.
- In the "Install Missing Components" window, the installer's output wraps long lines instead of needing a
  horizontal scroll to read them.
- Windows: installing ffmpeg no longer fails with "exit code -1978335189" when winget already has it. winget
  reports that as "no newer version"; the app now treats it as installed. The app also finds a winget ffmpeg that was
  added to PATH after the app started, or that was unpacked without its shortcut in WinGet\Links (which happens without
  admin rights or Developer Mode), so it no longer has to be restarted as administrator.

## [2.2.0] - 2026-11-18
**🎊 First Windows release! 🎊**

### Added
- The audio row (A1) shows a small animated "Loading…" while a clip's file is analyzed and its waveform is built,
  instead of staying empty until the waveform appears.
- Windows builds (`win-x64`, `win-arm64`) with every feature of the macOS and Linux ones: preview with a bundled
  libmpv, export with pause and resume, keeping the computer awake, notifications, the `.mfvp` file type and updates
  that install themselves. When ffmpeg is missing, the app offers to install it with winget.

### Changed
- Everything that differs between macOS, Linux and Windows now sits behind one platform layer
  (`src/ManeFfmpeg.Core/Platforms`), with one implementation per system.
- Projects store the relative paths of their media with `/` on every system, so a project made on Windows still
  finds its media on macOS and Linux.
- Tooltips show shortcuts the way the system writes them: ⇧⌘C on macOS, Ctrl+Shift+C on Linux and Windows.

### Fixed
- During playback near the end of the project, the timeline no longer scrolls the end to the left edge and leaves
  the rest of the view empty. It scrolls only while clips lie past the right edge, and stops with the project's end
  at the right edge.
- The audio row's waveform lines up with the sound you hear and ends where the audio ends. For files whose audio
  timestamps have gaps or bursts of packets (some recorders write them), it drifted later than the sound and ran
  past the clip's end. Waveforms cached by earlier versions are rebuilt.
- With ffmpeg 9, exporting a single clip whose AAC audio is copied without re-encoding no longer plays the audio
  about a frame (~30 ms) early.
- Exporting a single clip whose audio is copied without re-encoding no longer plays the audio up to one audio packet
  early (up to 85 ms for ALAC, up to 21 ms for AAC).

## [2.1.1] - 2026-11-12
### Changed
- While cropping, the preview's close button (✕) cancels the crop: it goes back to the crop and shape you entered
  crop mode with, and the crop changes made meanwhile leave the undo history, while the steps before stay. Outside crop
  mode it still hides the preview. Hiding the preview while cropping (the *Hide preview* button or ⇧⌘C) cancels the
  crop the same way, instead of keeping it.

### Fixed
- The crop rectangle can be dragged from anywhere inside it to move it, and its edges grabbed from inside; only
  the border line and the handles reacted to the mouse.
- The crop size shown on the rectangle, in the preview title and in the status bar is the size exported. For
  videos with non-square pixels (anamorphic HDV/DV) and odd sizes it showed the size on screen instead.
- Projects exported with your own *plane copy but mp4* preset open with *copy to mp4 (w/o encode)*, which it became
  in 2.0.0, instead of asking to add it again. Any project whose preset got another id finds a preset with exactly
  the same options.
- *Edit → Reset Crop* is disabled while nothing is cropped, instead of reporting "Crop removed".

## [2.1.0] - 2026-11-12
### Added
- Crop the picture right on the preview: click *Crop* (or press C), then drag the rectangle, its edges or corners, or
  drag outside it to draw a new one. Hold Shift to keep its shape, or pick *Original*, 16:9, 9:16, 4:3, 4:5 or 1:1.
  The rectangle shows the output size in pixels. *Done* (Enter or Esc) shows the cropped picture, rendered larger so it
  stays sharp. *Edit → Crop Picture* and *Reset Crop* do the same from the menu, and each drag can be undone.
- Exports cut the crop from the joined picture (after clips of other sizes are fitted to the first) with ffmpeg's
  `crop`, before the preset's own `-vf`. Presets that copy video refuse a cropped project. Projects with a crop are
  saved as format 3, which older versions refuse to open instead of silently dropping the crop.

### Fixed
- Labels in dropdown lists are centred in their rows; they sat 1.5 to 2.5 px high.

## [2.0.0] - 2026-11-05
**♬ You can import end edit audio now! ♬**

### Added
- **Files** panel (was *Videos*) with *Video* and *Audio* tabs. Audio files get their own pastel colors. Add them with
  *+ Add audio…* or *File → Add Audio…* (⇧⌘I), or drop them on the window. Dropped files without video go to the
  *Audio* tab, and videos dropped on the *Audio* tab are added for their sound. Double-click an audio file to hear it.
- Replace a clip's sound: drag an audio file from the *Audio* tab, or straight from Finder, onto a clip. It starts at
  the clip's start and replaces only that clip; split a video first to replace the sound of just a part. Drag the
  audio row to shift it, as with a clip's own audio. Splitting continues the sound on both halves.
- *Loop audio* in *Selection* repeats a replaced sound so the clip has no silence, even when it is shifted.
  *Use original audio* (also in the *Edit* menu) brings the clip's own sound back with its offset.
- Replaced audio is exported sample-exactly, looped or not, and is re-encoded when the preset copies audio. Projects
  that use audio files are saved as format 2, which older versions refuse to open instead of silently dropping the
  replaced sound.
- Hold Shift while dragging the playhead to snap it to clip edges and audio edges: where a clip's sound starts or runs
  out inside it (shifted audio, or audio shorter than the clip) and where looped audio starts again. Pressing or
  releasing Shift mid-drag snaps or lets go at once.
- **copy to mp4 (w/o encode)** built-in preset: stream copy into an MP4. A preset of your own named *plane copy but mp4*
  becomes this one.

### Changed
- Built-in presets are renamed: *for storage (balanced)*, *for share (compatibility)* (was *share*, now second in the
  list), *harsh compression* and *copy (w/o encode)* (was *plane copy*). Existing presets files are updated, except
  names you edited yourself.

### Fixed
- Exports that join clips with different audio formats keep the best of them: the highest sample rate and the widest
  channel layout. Before, everything was converted to the first clip's format, so a mono or low-rate first clip (or an
  audio file dropped on it) downgraded the sound of the whole export.
- *Check for Updates…* could stay greyed out for the rest of the session when something failed at launch between
  finding an update and showing it.
- Restarting for an update no longer stops a running export in one window when a later window answers *Cancel*: exports
  stop only once every window has agreed to close.
- A possible crash when closing a window while the preview was still waiting on a slow seek.

## [1.0.0] - 2026-11-02
### Added
- **share** built-in preset for everyday video to post or send: H.264 + AAC in an MP4 that plays on any phone or
  browser. Existing presets files gain it after *harsh*.
- Updates: at launch the app looks for a newer release on GitHub and shows what changed since your version. It
  downloads and installs the update and restarts, asking to save open projects first and reopening them afterwards,
  or installs it when you quit. "Do not remind for this version" skips a release until the next one, and Settings can
  turn the check off. *Check for Updates…* in the app menu looks right away (even with the automatic check off, and
  even for a release you skipped) and is greyed out as *Checking for Update…* until the check or the update window is done.

### Fixed
- The UI no longer freezes while the preview plays: buttons like play/pause could take seconds to respond on older
  Macs. Drawing a frame no longer blocks the UI, and 1080p60 video plays at close to its full frame rate instead of
  about 22 fps.
- Dragging the playhead along the timeline now updates the preview while the pointer moves. Before, video with long
  gaps between keyframes (H.265 from *for storage*, camera footage) showed no new frame until the pointer stopped,
  because each new position cancelled the one mpv was still decoding.

## [0.9.0] - 2026-10-26
### Added
- First release: a small macOS/Linux video editor on top of the system ffmpeg, with a libmpv preview.
- Timeline with a video row and a linked audio row with waveforms: split, delete, reorder and trim clips on whole
  frames, with undo/redo, zoom and scroll.
- Audio offsets that slip a clip's audio without moving its edges, per clip or for every clip of a video.
- Preview of the whole timeline as it will be exported, and of a single source with In/Out marks.
- Editable ffmpeg presets with three built-ins (*for storage*, *harsh*, *plane copy*), and an export bar with
  progress, ETA, pause/resume and cancel. A notification appears when an export ends, and the computer stays awake
  while it runs.
- `*.mfvp` projects as readable JSON that survive moving the project folder, with relinking of missing files.
- Compact mode, several windows, and an offer to install a missing ffmpeg or libmpv with Homebrew on macOS.
- Downloads on the GitHub releases page: a macOS app (Apple Silicon and Intel) and a Linux tarball (x64 and arm64).
