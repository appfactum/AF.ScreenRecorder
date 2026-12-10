<p align="center">
  <img src="src/AF.ScreenRecorder/Assets/ReadmeHero.png" alt="AF.SCREENRECORDER (AF.DVR) – Record your screen. Explain it clearly. Share it." width="100%">
</p>

# AF.SCREENRECORDER (AF.DVR) – Screen Recorder & Video Editor (WPF, .NET 10)

Record an area of the screen, then cut and arrange it in a timeline editor, add transitions, text overlays and
background music, and export it as MP4. Free and open source. 

   ## HIGHLIGHTS
   #### Record any area an screen
   - a window, a region or the whole screen – on any monitor
   - adjust recording area to various screen aspect ratios (16:9 etc.) with ohne click
   #### System audio and microphone
   - recorded on separate tracks, perfectly in sync
   - advanced audio enhancement techncis and filters to polish your voice
   #### You in the picture
   - your camera as picture-in-picture – placed, sized and shown exactly where you want
   - blur or remove backgrounl with local running ai
   #### Every click visible
   - color-coded rings for left, double and right clicks
   - on screen display of key inputs 
   #### Step by step
   - record several takes in exactly the same area
   #### Edit on a timeline
   - cut, rearrange and blend clips with 19 transitions
   #### Text boxes that always fit
   - the font size is chosen automatically
   #### Arrows, shapes and spotlights
   - point out exactly what matters
   #### Corporate Identity 
   - use the build in 'brand kit' to give your videos allways a professional touch
   #### Background music
   - import MP3 files with fades and volume control
   #### Export in one click
   - MP4 for every player – or any frame as PNG
   #### English and German
   - switch the whole user interface with the globe button in the title bar – instantly, no restart

## Screenshots 
<picture>
  <img src="docs/screenshot1.png" alt="AF.ScreenRecorder" width="100%">
</picture>

## Requirements

* Windows 10 (2004+) / Windows 11, Visual Studio 2026 or the .NET 10 SDK
* End users need nothing else: every build is **self-contained (win-x64)** with the .NET 10 runtime next to the EXE,
  and the setup brings FFmpeg and the Microsoft Visual C++ runtime along (see *Setup*).
* **FFmpeg** (used for recording, preview and export, ≥ 5.0, 7.x recommended):
  * `winget install Gyan.FFmpeg` **or**
  * put `ffmpeg.exe` into `src/AF.ScreenRecorder/ffmpeg/` – it is copied next to the EXE during the build.
  * Alternatively, the app asks for the path the first time it needs FFmpeg (the path is remembered).

```
dotnet build -c Release          # builds the app and the setup
dotnet run --project src/AF.ScreenRecorder
```

## Features

| Area | Implementation |
|---|---|
| Area selection | Overlay per monitor (Per-Monitor DPI v2): drag a rectangle, click a window (snaps to the window frame), click the desktop = whole monitor; handles for fine adjustment, size shown in real pixels. **16:9 button** (key A) adjusts the frame to exactly 16:9 (width and centre are kept, size in 32×18 steps). **Multi-part recordings:** at the next "Record" in the same session, the area of the last recording is preselected pixel-exactly ("Last area") – Enter starts immediately at the same place |
| Recording | FFmpeg `gdigrab` → H.264 (ultrafast, CRF 16) in MKV; countdown, pause/resume (every pause = its own clip), global hotkeys Ctrl+Shift+F9/F10; frame and control bar are invisible to the recording via `WDA_EXCLUDEFROMCAPTURE` |
| Sound while recording | **System audio** (WASAPI loopback, "what you hear") and **microphone** (WASAPI, selectable device) – own COM interop, no third-party library. Both are fed live through named pipes into the same FFmpeg process as the picture and end up in sync as two separate audio tracks in the MKV. Silence in the system audio is filled with zeros so the track never drifts. Level meters in the recording bar |
| Mouse click effects | While recording, a system-wide mouse hook logs every click (time + position, double-click detection with the Windows double-click time; clicks on the recording bar are ignored). The video shows an animated ring: **left click** blue, **double click** orange with two rings, **right click** pink with a dashed ring. Colours, size and on/off in the project settings; the effects follow every cut, are visible in the preview and marked as coloured dots on the timeline |
| Video track | Clips in sequence; drag edges = trim, drag a clip sideways = reorder, split at playhead, filmstrip thumbnails |
| Transitions | 19 effects (crossfade, fade black/white, wipes, slides, circle, radial, pixelize, zoom …) via the round marker between two clips; duration per transition |
| Text track | Text boxes as clips (duration = length on the track), width/height/position, background and text colour (with opacity; **eyedropper**: pick a colour from any point on the screen – frozen screen with magnifier), 9 alignments, padding, corner radius, fade in/out. **Font size automatically** as large as possible without breaking words. Move/resize boxes directly in the preview (snapping to edges/centre) |
| Sound in the editor | The sound belongs to the video clip: it follows every trim, split and reorder and is crossfaded together with the picture at transitions via `acrossfade`. Volume for system audio and microphone separately per clip (0–200 %, "Apply to all clips"), waveform in the clip. Imported videos keep their original sound |
| Shapes track | Rectangle, ellipse, line, arrow, double arrow, spotlight (rectangle/ellipse) for highlighting. Choose a shape (toolbar "Shape", key G, Alt+1…7 or double-click on the track) and drag it in the preview; click = default size, Shift = square/circle or 45° steps. Filled or unfilled, line colour/width, solid/dashed/dotted, corner radius, shadow, fade in/out. Shapes may overlap in time (sub-rows in the track; the shapes track grows with the height of the timeline area, so stacked shapes stay readable); lines/arrows are edited at their end points. The last style used is remembered in the project. Stacking order: video → shapes → click effects → texts |
| Text template | New text boxes take over the settings of the last created/edited text box (size, position, colours, alignment, padding, corners, fades, duration). The template is stored in the project file |
| Music automation | Yellow volume curve over the whole music track, edited directly with the mouse: Ctrl+click sets a point (height = volume, middle = 100 %, top = 200 %), drag points (Shift = volume only, snaps at 100 % and to the playhead), double-click deletes; context menu: add/delete point, clear curve; the reset button in the "Music" track header removes all points at once. On export, all music clips are mixed into one music bus and controlled frame-accurately with `volume=eval=frame` (linear transitions between the points); clip sound and voice stay untouched |
| Level music to voice | Button in the "Music" track header (pink wave + yellow line), in the properties of a music clip ("Level to voice") and in the context menu of the music track. Requires a voice track and music. Both tracks are decoded by FFmpeg (mono, 8 kHz, high-pass 100 Hz, including clip volumes) and measured in 0.1 s steps; short-term loudness = median over 1 s, speech pauses (25 dB below the loud parts of the voice) do not count. The music is set to roughly the loudness of the voice (−30 … +6 dB). It only changes when the voice gets more than 3 dB louder/quieter for longer than 3 s of speaking time, and then with a smooth 1.5 s ramp. During pauses the level is held. Replaces the existing curve (one undo step); points can be adjusted by hand afterwards. Code: `Services/AutoLevel.cs` |
| Camera track (picture in picture) | "Camera" switch in the bar below the recording area (next to "Voice track", remembered; grey = no camera found). Camera and resolution (Default / 640×480 / 1280×720 / 1920×1080, falling back to the camera's default format) plus a test picture in the recording options. The camera runs as its own FFmpeg process (DirectShow) into its own file `rec_…camera.mkv` – if it fails, the screen recording continues. The offset between camera and screen is measured via `-progress`, as for the click timing; fine correction "Lip sync → Delay" (±2 s) per recording. In the editor, the "Camera" track appears directly below the video track: every part is linked to its video clip (trimming, splitting, reordering and deleting apply to it too) and can be trimmed, split (S), hidden (H) and deleted. Drag position and size in the preview (fixed aspect ratio, snapping to edges/centre) or set them in the properties; corner quick buttons, shape rectangle/rounded/circle, zoom 1–3×, mirror, border, fade in/out (only where the overlay actually appears/disappears). "Apply to all camera parts" copies placement and look; the last edited setting is used for the next recording. Mute button in the track header = overlay completely off. Export: camera input with `-ss`, `crop`/`scale`/`hflip`, shape via `alphamerge` with a mask PNG, border PNG, alpha fades, `overlay … enable=` – below shapes, clicks and texts |
| Voice track | Optional: "Voice track" switch in the bar below the selected recording area (before "Record", remembered). The microphone stays a separate audio track in the recording file (always in sync) but appears on its own track in the editor. Every voice part is linked to its video clip: trimming, splitting, reordering and deleting the video cuts the voice at the same place. In addition, the voice alone can be trimmed, split, partly deleted, and changed in volume and fades; at video transitions it is crossfaded too. Existing recordings: "Move mic to voice track" in the video clip |
| Voice enhancement | The fader button in the "Voice" track header (or "Voice enhancement…" in the properties of a voice clip) opens a non-modal window that stays in front of the editor (optionally "Keep on top"). Settings apply per voice clip to the whole clip; "Apply to all" copies them. Broadcast-style chain: high-pass (rumble) → de-hum 50/60 Hz (4 notch filters) → noise reduction (`afftdn`, adaptive) → de-click (`adeclick`) → noise gate (`agate`) → de-plosive (`mcompand`, only the band below 150 Hz) → de-esser (`deesser`) → EQ (warmth 150 Hz, mud 300 Hz, presence 3.5 kHz, air 10 kHz) → compressor (`acompressor`) → leveler (`speechnorm`) → gain → limiter (`alimiter`, latency-compensated). Presets: Natural, Podcast, Broadcast, Noisy room, Soft & warm, Clean only. "Auto setup" measures the noise floor and speech level of the clip (RMS percentiles) and sets noise reduction/gate accordingly; "Normalize" measures the loudness (EBU R128, `ebur128`) and sets the gain to −14/−16/−19/−23 LUFS. Bypass (B) for A/B comparison, double-click on a control = default value. **Live:** while the window is open, the preview is rendered without the voice, and FFmpeg produces the voice track in parallel with exactly the export chain as PCM, played via winmm/waveOut; every change restarts the voice stream at the current position (≈0.2 s), and sync with the picture is continuously corrected. Export and preview use the same chain (`RenderService.AppendVoiceChain`), with 1 s pre-roll so that noise filter/gate/compressor have already settled at the start of the clip |
| Gaps & black clips | Dragging a video clip to the right on the video track (without overtaking the next clip, or as far as you like with Shift held) opens a hatched gap; on release, a "Black" clip is inserted there automatically. It behaves like any other clip (move, trim, split, delete, transitions – e.g. fade from black); length in the properties or at the right edge. Right-click on a clip: "Insert Black Clip Before/After", on an empty video track: "Add Black Clip at End". A black clip has no sound – the voice track is silent there. Export: `-f lavfi color=c=black`, same normalization as recordings |
| Moving the voice | Voice clips can now be dragged sideways, e.g. onto a black clip. The clip under the new position (largest overlap) becomes the anchor: the voice moves with it and is cut at its end (the cut-off part is shown faded); if it extends beyond a black clip, the black clip is lengthened automatically. Near its original position it snaps back into sync; alternatively "Back in sync" in the properties. Alt = without snapping |
| Music track | Import MP3 (also WAV/M4A/…) or drag & drop; volume 0–200 %, offset, fade in/out, waveform display |
| Preview | Edit mode: exact single frame at the playhead + live-rendered text boxes. **Play** renders a fast 720p preview of the real result once (including transitions and music) and plays it – again after every change, otherwise immediately |
| Still image (PNG) | Camera button next to the playback buttons (key P): saves the finished picture at the playback position as a PNG at the video's original size – with shapes, click effects and texts. Ctrl+Shift+C copies it to the clipboard. The video picture comes from the source in full resolution, and the annotations are drawn by the same renderers as the export; in the middle of a transition, FFmpeg computes exactly that blended frame |
| Export | MP4 (H.264 + AAC), selectable quality and resolution, progress with remaining time. Output folder visible and selectable (default: the Windows "Videos" folder), remembered |
| Start screen | Next to "New Recording", "Import Video" and "Open Project", the up to three most recently used projects as buttons (name, folder, date); right-click: show in Explorer / remove from list. Files that no longer exist are hidden |
| Working folder | Selectable in the recording options (default `%LocalAppData%\AF.ScreenRecorder`): recordings, preview files and caches are stored there (`Recordings`, `Temp`, `Cache`), with free space shown. Existing recordings stay where they are |
| About dialog | Info icon in the toolbar (F1): 600 × 500 (DIP, scales with Windows DPI), the graphic on the left (3× resolution, sharp up to 300 %), on the right title/version and slowly upward-scrolling text with highlights, freeware/open-source note and thanks to the FFmpeg team; endless loop, pauses while the mouse is over it |
| Auto zoom (zoom track) | Own "Zoom" track below the camera track. Double-click or Z = zoom at the playhead; the "Auto" button in the track header creates zooms automatically from the recorded clicks (clicks close together are combined into one zoom; factor in the project settings, default 1.8×). Zooms created or edited by hand are never replaced by "Auto". When a zoom is selected, the preview shows the whole picture with a frame: drag the frame = area, drag the corners = factor. Smooth gliding in and out (smoothstep, "Glide"). Click effects, cursor and censor areas zoom along correctly; texts, shapes, key display and camera stay fixed. Export: `scale=…:eval=frame` + `crop` with time-dependent expressions per clip (before the transitions) |
| Censoring | Shapes "Blur" (Alt+8) and "Pixelate" (Alt+9): drag an area, and everything inside it is unreadable in the preview, still image and export; strength 1–10. Export: `split` → `crop` → `boxblur` or `scale` (area/neighbor) → `overlay enable=` |
| Keyboard shortcut display | Option "Record keyboard shortcuts": a system-wide keyboard hook only records combinations with Ctrl/Alt/Win (optionally also Enter, Esc, Tab, Del, F keys) – normal typing and passwords are never recorded. The video shows key caps (position, size and display time adjustable; repetitions as "×3") |
| Chapters | Key C, double-click on the ruler, or Ctrl+Shift+F8 / button in the recording bar while recording. Move markers on the ruler, double-click = rename. The export writes the chapters into the MP4 (`-map_chapters`) and puts `<Video>.chapters.txt` with the YouTube list next to it; checks the YouTube rules (0:00, ≥ 3 chapters, ≥ 10 s). "Copy chapter list" in the project settings |
| Cursor | Option "Record cursor separately" (default): the mouse pointer is not burnt into the video but stored with position (≈ 66 Hz) and shape (alpha from black/white rendering). In the editor: enlarge, smooth (clicks stay exact), hide when idle; zooms with the zoom track. Export: cursor PNGs + `sendcmd` file for `overlay` |
| Brand kit | Toolbar button: colours, font, logo, name/role, website, intro/outro titles (shareable as `.afbrand`). One click: intro (colour clip + title + logo, everything else moves back), outro, lower third at the playhead, logo watermark over the whole video, font/colour for all texts. New shape "Image / Logo" (Alt+0), font family and bold for text boxes, colour clips instead of black only |
| Camera background (AI) | In the properties of a camera part: "Analyse background (AI)" separates person and background with Robust Video Matting (ONNX Runtime, CPU, local – no upload; the model, ≈ 15 MB, is downloaded once from GitHub, GPL-3.0). Result: lossless grayscale mask `…camera.mask.mkv` (15 fps). Background: Original, Blur (strength), Color, Remove (only the person over the screen) |
| Crash safety | Autosave every 45 s (when something changed) to `%LocalAppData%\AF.ScreenRecorder\Autosave`, deleted on normal exit/save; after a crash, the app offers to restore it. Recording journal: while recording, the files being written are logged; after a crash/power failure, the (MKV) recordings are repaired via stream copy and, if wanted, added to the timeline |
| Miscellaneous | Undo/redo (everything), save/load projects (`.afdvr`, JSON; double-click in Explorer opens the project), snapping to playhead/clip edges (Alt = off), zoom (Ctrl+mouse wheel) |

## Setup (Inno Setup 7)

Every **Release build** in Visual Studio (or `dotnet build -c Release`) automatically creates
`installer\Output\AF.ScreenRecorder-Setup-<Version>.exe` after the build (target `CreateSetup` in the `.csproj`, runs after the post-build event).

* **Requirement:** [Inno Setup 7](https://jrsoftware.org/isdl.php) and the **environment variable `INNOSETUP_ISCC`**.
  The path to `ISCC.exe` is read only from this variable. Either the full path to `ISCC.exe` or the Inno Setup
  folder is allowed; quotation marks are ignored. Set it once and restart Visual Studio afterwards:
  ```
  setx INNOSETUP_ISCC "C:\Program Files (x86)\Inno Setup 7\ISCC.exe"
  ```
  If the variable is not set or does not point to an existing file, the build prints a warning and does not create a setup.
* **ffmpeg.exe** is packed into the setup. If it is not in `src\AF.ScreenRecorder\ffmpeg\`,
  `tools\Get-FFmpeg.ps1` automatically downloads the static "release essentials" build from gyan.dev (including the license text).
* **Visual C++ runtime:** the Microsoft Visual C++ 2015–2022 Redistributable (x64), needed by ONNX Runtime for the
  AI camera background, is packed into the setup. If `installer\Redist\vc_redist.x64.exe` is missing,
  `tools\Get-VCRedist.ps1` downloads it from Microsoft (only a file with a valid Microsoft signature is accepted).
  The setup installs it silently, and only if it is missing or older than 14.40; in a "just for me" installation
  Windows asks for administrator rights for this step.
* Every build – Debug and Release – is **self-contained (win-x64)**: the .NET 10 runtime is copied next to the EXE,
  so .NET does not need to be installed on the target computer, even for a build copied over without the setup.
* The setup is a true 64-bit installer (`SetupArchitecture=x64`), wizard in light/dark according to the Windows setting,
  German/English, optional desktop icon and file association for `.afdvr`; installation for all users or just for me.
* Skip the setup without rebuilding: `-p:BuildSetup=false`.
* Version: `<Version>` in `AF.ScreenRecorder.csproj` – it ends up in the EXE, the setup file name and the Control Panel.

**License note:** The gyan.dev builds of FFmpeg are licensed under the GPL. `FFmpeg-LICENSE.txt` is installed as well;
check the license terms before any commercial distribution (use an LGPL build if necessary).

## Branding / assets

* `src/AF.ScreenRecorder/Assets/AppIcon.ico` – program, window and setup icon (16–256 px, small sizes with their own, bolder drawing)
* `src/AF.ScreenRecorder/Assets/AppLogo.png` – logo in the toolbar
* `src/AF.ScreenRecorder/Assets/AboutSide.png` – graphic of the About dialog (600 × 1500 px, shown at 200 × 500)
* `installer/Images/` – wizard images for 100/150/200 % DPI
* Regenerate: `python tools/make_assets.py` (Pillow)
* Product names centrally in `AppInfo.cs`

## Keyboard shortcuts

Space play/pause · S split · H hide/show camera part · Del delete · T text box · G shape · Alt+1…7 shape directly · Alt+8 blur · Alt+9 pixelate · Alt+0 image/logo · Z zoom · C chapter · M music · P save still image · F1 About · Ctrl+Shift+C copy still image · ←/→ frame (Shift = 1 s) · Home/End ·
Ctrl+Z/Y undo/redo · Ctrl+D duplicate · Ctrl+S/O/N project · Ctrl+R record · Ctrl+E export · Ctrl+0 fit timeline
While recording: Ctrl+Shift+F9 pause · Ctrl+Shift+F10 stop · Ctrl+Shift+F8 chapter marker

## Architecture

```
src/AF.ScreenRecorder
├─ AppInfo.cs       Product names, file extension
├─ Assets/          Icon, logo
├─ Models/          Project, VideoClip, TextClip, AudioClip, CameraClip/CameraMath, VoiceEnhancement, Transitions, TimelineMath (single source of truth for clip positions)
├─ Resources/       Strings.de.json (German user interface texts)
├─ Services/        Localization (L, {l:T}), Ffmpeg (locating/running), ScreenRecorder, Audio/ (WASAPI capture, device list, pipe feeder), RenderService (filter graph), TextBoxRenderer,
│                   CameraCapture (camera list, camera recording), CameraOverlayRenderer (picture in picture),
│                   VoiceAnalysis (noise/loudness), LiveVoicePlayer (live monitoring of the voice chain),
│                   MediaServices (probe, thumbnails, waveform, frame grabber), UndoManager, AppSettings
├─ Controls/        TimelineControl (custom-drawn), PreviewCanvas, SuperToolTip, NumericBox, ColorPicker, AlignmentPicker
├─ Views/           RegionOverlayWindow (selection), RecordingFrameWindow, RecordingToolbar, ExportWindow
├─ Native/          Win32 interop (monitors, windows, display affinity, hotkeys)
└─ Themes/          Dark theme, SuperToolTip style
```

**WYSIWYG for texts:** The same method (`TextBoxRenderer.Draw`) draws the box in the preview and on export
(as a PNG that FFmpeg overlays with alpha fades). Font size and line breaks therefore look exactly the same.

**Shapes:** `ShapeRenderer` draws preview and export identically; on export, every shape is rendered at export resolution as a tightly cropped PNG (spotlights full-frame) and shown with alpha fades via `overlay … enable=`.

**Click effects:** `ClickEffectRenderer` draws the animation; for the export it is rendered once per click type as a short PNG sequence and placed at each click's time and position via `-itsoffset` + `overlay … eof_action=pass` (max. 400 effects per export). The clicks are stored as `*.clicks.json` next to each recording.

**Languages (English / German):** The English text is the key. XAML uses `Text="{l:T 'Delete Clip'}"` (a live binding,
so the text changes immediately when the language is switched), code uses `L.T("…")` and `L.F("… {0} …", value)`;
shortcuts go through `L.Keys("Ctrl+D")` (→ "Strg+D"). The German texts are in `Resources/Strings.de.json`
(English → German, embedded in the EXE); a missing entry simply stays English. The language button in the custom title
bar switches it; the choice is stored in the settings (first start: the Windows display language).

**Render pipeline:** Every clip is its own FFmpeg input (fast seeking), is normalized to the output size/FPS
and trimmed exactly to its length; clips are joined with `xfade` (transition) or `concat` (hard cut),
texts via `overlay … enable='between(t,a,b)'`. The clip sound is trimmed per clip, mixed (system + microphone) and joined with `acrossfade`/`concat` exactly like the picture; music is added via `adelay` + `amix`. The graph is passed as a script file
(`-/filter_complex` from FFmpeg 7 on, otherwise `-filter_complex_script`).

## Notes / limitations

* System audio always records the Windows default output device.
* Without a headset, the microphone also picks up the system audio from the speakers (echo).
* In edit mode, the preview does not animate transitions; they are visible during playback and in the export.
* Live monitoring of the voice enhancement: picture and voice run on separate clocks and are continuously aligned; small offsets (< 0.12 s) are possible while monitoring, the export is sample-accurate.
* The camera shows no live picture while recording (only the "CAM" indicator in the recording bar); the test picture in the recording options checks picture and lighting beforehand. The camera must not be used by another program at the same time.
* All videos are brought to the size of the first recording (other aspect ratios with black bars).
