# AF.SCREENRECORDER (AF.DVR - 1) – Screen Recorder & Video Editor (WPF, .NET 10)

Bildschirmbereich aufnehmen, danach in einem Timeline-Editor schneiden, anordnen, mit Übergängen versehen,
Text-Overlays und Hintergrundmusik hinzufügen und als MP4 exportieren. Oberfläche auf Englisch, jedes
Bedienelement mit SuperToolTip (Caption, Beschreibung, Tipp, ggf. Tastenkürzel).

## Screenshots 

#### Anwendungsfenster mit geladenem Projekt
<picture>
  <img src="docs/screenshot1.png" alt="AF.ScreenRecorder" width="100%">
</picture>

#### Erweiterte Bearbeitung der Sprecherstimmen-Spur
<picture>
  <img src="docs/screenshot2.png" alt="Voce enhancements">
</picture>

## Voraussetzungen

* Windows 10 (2004+) / Windows 11, Visual Studio 2026 oder .NET 10 SDK
* **FFmpeg** (wird für Aufnahme, Vorschau und Export verwendet, ≥ 5.0, empfohlen 7.x):
  * `winget install Gyan.FFmpeg` **oder**
  * `ffmpeg.exe` nach `src/AF.ScreenRecorder/ffmpeg/` legen – wird beim Build neben die EXE kopiert.
  * Alternativ fragt die App beim ersten Bedarf nach dem Pfad (wird gespeichert).

```
dotnet build -c Release          # baut die App und das Setup
dotnet run --project src/AF.ScreenRecorder
```

## Funktionen

| Bereich | Umsetzung |
|---|---|
| Bereichsauswahl | Overlay pro Monitor (Per-Monitor-DPI v2): Rechteck aufziehen, Fenster anklicken (Snap auf Fensterrahmen), Desktop anklicken = ganzer Monitor; Anfasser zum Nachjustieren, Größenanzeige in echten Pixeln. **16:9-Knopf** (Taste A) passt den Rahmen pixelgenau auf 16:9 an (Breite und Mitte bleiben, Größe in 32×18-Schritten). **Mehrstufige Aufnahmen:** Beim nächsten „Record“ in derselben Sitzung ist der Bereich der letzten Aufnahme pixelgenau vorausgewählt („Last area“) – Enter startet sofort an gleicher Stelle |
| Aufnahme | FFmpeg `gdigrab` → H.264 (ultrafast, CRF 16) in MKV; Countdown, Pause/Fortsetzen (jede Pause = eigener Clip), globale Hotkeys Ctrl+Shift+F9/F10; Rahmen und Steuerleiste sind per `WDA_EXCLUDEFROMCAPTURE` unsichtbar für die Aufnahme |
| Ton bei der Aufnahme | **Systemton** (WASAPI-Loopback, „was du hörst“) und **Mikrofon** (WASAPI, Gerät wählbar) – eigene COM-Interop, keine Fremdbibliothek. Beide werden live über Named Pipes in denselben FFmpeg-Prozess wie das Bild gespeist und landen synchron als zwei getrennte Tonspuren in der MKV. Stille im Systemton wird mit Nullen aufgefüllt, damit die Spur nie verrutscht. Pegelanzeigen in der Aufnahmeleiste |
| Mausklick-Effekte | Während der Aufnahme protokolliert ein systemweiter Maus-Hook jeden Klick (Zeit + Position, Doppelklick-Erkennung mit der Windows-Doppelklickzeit; Klicks auf die Aufnahmeleiste werden ignoriert). Im Video erscheint ein animierter Ring: **Linksklick** blau, **Doppelklick** orange mit zwei Ringen, **Rechtsklick** pink mit gestricheltem Ring. Farben, Größe und Ein/Aus in den Projekteinstellungen; die Effekte folgen allen Schnitten, sind in der Vorschau sichtbar und als farbige Punkte auf der Timeline markiert |
| Videospur | Clips nacheinander; Kanten ziehen = schneiden, Clip seitlich ziehen = umsortieren, Split am Playhead, Filmstreifen-Thumbnails |
| Übergänge | 19 Effekte (Crossfade, Fade Black/White, Wipes, Slides, Circle, Radial, Pixelize, Zoom …) über den runden Marker zwischen zwei Clips; Dauer pro Übergang |
| Textspur | Textboxen als Clips (Dauer = Länge auf der Spur), Breite/Höhe/Position, Hintergrund- und Textfarbe (mit Deckkraft, **Pipette**: Farbe von einem beliebigen Bildschirmpunkt übernehmen – eingefrorener Bildschirm mit Lupe), 9 Ausrichtungen, Innenabstand, Eckenradius, Ein-/Ausblenden. **Schriftgröße automatisch** maximal, ohne Wörter zu trennen. Boxen direkt in der Vorschau verschieben/skalieren (Snapping an Rand/Mitte) |
| Ton im Editor | Der Ton gehört zum Videoclip: er folgt jedem Schnitt, Split und Umsortieren und wird bei Übergängen zusammen mit dem Bild per `acrossfade` überblendet. Lautstärke für Systemton und Mikrofon getrennt pro Clip (0–200 %, „Apply to all clips“), Wellenform im Clip. Importierte Videos behalten ihren Originalton |
| Shapes-Spur | Rechteck, Ellipse, Linie, Pfeil, Doppelpfeil, Spotlight (Rechteck/Ellipse) zum Hervorheben. Figur wählen (Toolbar „Shape“, Taste G, Alt+1…7 oder Doppelklick auf die Spur) und in der Vorschau aufziehen; Klick = Standardgröße, Shift = Quadrat/Kreis bzw. 45°-Schritte. Gefüllt oder ungefüllt, Linienfarbe/-stärke, durchgezogen/gestrichelt/gepunktet, Eckenradius, Schatten, Ein-/Ausblenden. Figuren dürfen sich zeitlich überlappen (Unterzeilen in der Spur; die Shapes-Spur wächst mit der Höhe des Timeline-Bereichs, sodass gestapelte Figuren gut lesbar bleiben); Linien/Pfeile werden an ihren Endpunkten bearbeitet. Der zuletzt verwendete Stil wird im Projekt gemerkt. Stapelreihenfolge: Video → Figuren → Klick-Effekte → Texte |
| Text-Vorlage | Neue Textboxen übernehmen die Einstellungen der zuletzt erstellten/bearbeiteten Textbox (Größe, Position, Farben, Ausrichtung, Innenabstand, Ecken, Ein-/Ausblenden, Dauer). Die Vorlage wird in der Projektdatei gespeichert |
| Musik-Automation | Gelbe Lautstärkekurve über der ganzen Music-Spur, direkt mit der Maus: Ctrl+Klick setzt einen Punkt (Höhe = Lautstärke, Mitte = 100 %, oben = 200 %), Punkte ziehen (Shift = nur Lautstärke, rastet bei 100 % und am Playhead ein), Doppelklick löscht; Rechtsklick-Menü: Punkt hinzufügen/löschen, Kurve leeren; Zurücksetzen-Knopf im Spurkopf „Music“ löscht alle Punkte auf einmal. Beim Export werden alle Musikclips zu einem Musik-Bus gemischt und mit `volume=eval=frame` zeitgenau geregelt (lineare Übergänge zwischen den Punkten); Clip-Ton und Voice bleiben unberührt |
| Musik an Stimme angleichen | Knopf im Spurkopf „Music“ (pinke Welle + gelbe Linie), im Eigenschaftsbereich eines Musikclips („Level to voice“) und im Rechtsklick-Menü der Music-Spur. Voraussetzung: Voice-Spur und Musik. Beide Spuren werden per FFmpeg dekodiert (mono, 8 kHz, Hochpass 100 Hz, inkl. Clip-Lautstärken) und in 0,1-s-Schritten gemessen; Kurzzeit-Lautheit = Median über 1 s, Sprechpausen (25 dB unter den lauten Stellen der Stimme) zählen nicht. Die Musik wird so geregelt, dass sie etwa so laut ist wie die Stimme (−30 … +6 dB). Eine Änderung gibt es nur, wenn die Stimme mehr als 3 dB lauter/leiser ist und das länger als 3 s Sprechzeit anhält; dann weicher Übergang über 1,5 s. In Pausen bleibt der Pegel stehen. Ersetzt die vorhandene Kurve (ein Undo-Schritt), Punkte lassen sich danach von Hand nachziehen. Code: `Services/AutoLevel.cs` |
| Kamera-Spur (Bild im Bild) | Schalter „Camera“ in der Leiste unter dem Aufnahmebereich (neben „Voice track“, wird gemerkt; grau = keine Kamera gefunden). Kamera und Auflösung (Default / 640×480 / 1280×720 / 1920×1080, Fallback auf das Kamera-Standardformat) samt Testbild in den Aufnahme-Optionen. Die Kamera läuft als eigener FFmpeg-Prozess (DirectShow) in eine eigene Datei `rec_…camera.mkv` – fällt sie aus, läuft die Bildschirmaufnahme weiter. Der Versatz zwischen Kamera und Bildschirm wird wie beim Klick-Timing über `-progress` gemessen; Feinkorrektur „Lip sync → Delay“ (±2 s) pro Aufnahme. Im Editor erscheint direkt unter der Videospur die Spur „Camera“: jeder Teil ist mit seinem Videoclip verknüpft (Schneiden, Teilen, Umsortieren, Löschen wirkt mit), lässt sich trimmen, teilen (S), ausblenden (H) und löschen. Position und Größe in der Vorschau ziehen (Seitenverhältnis fest, Einrasten an Rändern/Mitte) oder in den Eigenschaften setzen; Ecken-Schnellknöpfe, Form Rechteck/abgerundet/Kreis, Zoom 1–3×, Spiegeln, Rahmen, Ein-/Ausblenden (nur dort, wo das Overlay wirklich erscheint/verschwindet). „Apply to all camera parts“ überträgt Platzierung und Look; die zuletzt bearbeitete Einstellung gilt für die nächste Aufnahme. Mute-Knopf im Spurkopf = Overlay komplett aus. Export: Kamera-Input mit `-ss`, `crop`/`scale`/`hflip`, Form per `alphamerge` mit Masken-PNG, Rahmen-PNG, Alpha-Fades, `overlay … enable=` – unter Figuren, Klicks und Texten |
| Voice-Spur | Optional: Schalter „Voice track“ in der Leiste unter dem gewählten Aufnahmebereich (vor „Record“, wird gemerkt). Das Mikrofon bleibt als eigene Tonspur in der Aufnahmedatei (immer synchron), erscheint im Editor aber auf einer eigenen Spur. Jeder Voice-Teil ist mit seinem Videoclip verknüpft: Kürzen, Teilen, Umsortieren und Löschen des Videos schneidet die Stimme an derselben Stelle. Zusätzlich lässt sich die Stimme allein trimmen, teilen, in Teilen löschen, in Lautstärke und Blenden ändern; an Video-Übergängen wird sie mit überblendet. Bestehende Aufnahmen: „Move mic to voice track“ im Videoclip |
| Voice-Klangverbesserung | Fader-Knopf im Spurkopf „Voice“ (oder „Voice enhancement…“ in den Eigenschaften eines Voice-Clips) öffnet ein nicht-modales Fenster, das vor dem Editor bleibt (optional „Keep on top“). Einstellungen gelten pro Voice-Clip für den ganzen Clip; „Apply to all“ kopiert sie. Kette wie im Rundfunk: High-Pass (Rumpeln) → De-Hum 50/60 Hz (4 Kerbfilter) → Rauschunterdrückung (`afftdn`, adaptiv) → De-Click (`adeclick`) → Noise-Gate (`agate`) → De-Plosive (`mcompand`, nur das Band unter 150 Hz) → De-Esser (`deesser`) → EQ (Wärme 150 Hz, Mulm 300 Hz, Präsenz 3,5 kHz, Luft 10 kHz) → Kompressor (`acompressor`) → Leveler (`speechnorm`) → Gain → Limiter (`alimiter`, latenzkompensiert). Presets: Natural, Podcast, Broadcast, Noisy room, Soft & warm, Clean only. „Auto setup“ misst Grundrauschen und Sprachpegel des Clips (RMS-Perzentile) und stellt Rauschunterdrückung/Gate darauf ein, „Normalize“ misst die Lautheit (EBU R128, `ebur128`) und setzt den Gain auf −14/−16/−19/−23 LUFS. Bypass (B) für A/B-Vergleich, Doppelklick auf einen Regler = Standardwert. **Live:** Solange das Fenster offen ist, wird die Vorschau ohne Stimme gerendert und die Voice-Spur parallel von FFmpeg mit exakt der Export-Kette als PCM erzeugt und über winmm/waveOut abgespielt; jede Änderung startet den Stimm-Stream an der aktuellen Position neu (≈0,2 s), die Synchronität zum Bild wird laufend nachgeführt. Export und Vorschau nutzen dieselbe Kette (`RenderService.AppendVoiceChain`), mit 1 s Vorlauf, damit Rauschfilter/Gate/Kompressor am Clipanfang schon eingeschwungen sind |
| Lücken & Schwarzclips | Videoclip auf der Videospur nach rechts ziehen (ohne den nächsten Clip zu überholen, oder mit gedrückter Shift-Taste beliebig weit) zieht eine schraffierte Lücke auf; beim Loslassen wird dort automatisch ein „Black“-Clip eingefügt. Er verhält sich wie jeder andere Clip (verschieben, trimmen, teilen, löschen, Übergänge – z. B. Fade aus Schwarz); Länge im Eigenschaftsbereich oder am rechten Rand. Rechtsklick auf einen Clip: „Insert Black Clip Before/After“, auf leere Videospur: „Add Black Clip at End“. Ein Schwarzclip hat keinen Ton – die Voice-Spur ist dort still. Export: `-f lavfi color=c=black`, gleiche Normalisierung wie Aufnahmen |
| Voice verschieben | Voice-Clips lassen sich jetzt seitlich ziehen, z. B. auf einen Schwarzclip. Der Clip unter der neuen Position (größte Überlappung) wird zum Anker: die Stimme wandert mit ihm und wird an seinem Ende abgeschnitten (abgeschnittener Teil blass angezeigt); ragt sie über einen Schwarzclip hinaus, wird der Schwarzclip automatisch verlängert. In der Nähe der Originalposition rastet sie wieder synchron ein; alternativ „Back in sync“ im Eigenschaftsbereich. Alt = ohne Einrasten |
| Musikspur | MP3 (auch WAV/M4A/…) importieren oder per Drag & Drop; Lautstärke 0–200 %, Offset, Fade-in/out, Wellenform-Anzeige |
| Vorschau | Bearbeitungsmodus: exaktes Einzelbild am Playhead + live gerenderte Textboxen. **Play** rendert einmalig eine schnelle 720p-Vorschau des echten Ergebnisses (inkl. Übergängen und Musik) und spielt sie ab – nach jeder Änderung neu, sonst sofort |
| Standbild (PNG) | Kamera-Knopf neben den Abspieltasten (Taste P): speichert das fertige Bild an der Abspielposition als PNG in Originalgröße des Videos – mit Figuren, Klick-Effekten und Texten. Ctrl+Shift+C kopiert es in die Zwischenablage. Das Videobild kommt in voller Auflösung aus der Quelle, die Annotationen zeichnen dieselben Renderer wie der Export; mitten in einem Übergang berechnet FFmpeg genau dieses Mischbild |
| Export | MP4 (H.264 + AAC), Qualität und Auflösung wählbar, Fortschritt mit Restzeit. Ausgabeordner sichtbar und wählbar (Standard: Windows-Ordner „Videos“), wird gemerkt |
| Startbildschirm | Neben „New Recording“, „Import Video“ und „Open Project“ die bis zu drei zuletzt verwendeten Projekte als Schaltflächen (Name, Ordner, Datum); Rechtsklick: im Explorer zeigen / aus Liste entfernen. Nicht mehr vorhandene Dateien werden ausgeblendet |
| Arbeitsordner | In den Recording Options wählbar (Standard `%LocalAppData%\AF.ScreenRecorder`): dort liegen Aufnahmen, Vorschau-Dateien und Caches (`Recordings`, `Temp`, `Cache`), mit Anzeige des freien Speichers. Bestehende Aufnahmen bleiben, wo sie sind |
| Info-Dialog | Info-Symbol in der Toolbar (F1): 600 × 500 (DIP, skaliert mit Windows-DPI), links die Grafik (3×-Auflösung, scharf bis 300 %), rechts Titel/Version und ein langsam nach oben laufender Text mit Highlights, Freeware-/Open-Source-Hinweis und Dank an das FFmpeg-Team; Endlosschleife, pausiert beim Überfahren mit der Maus |
| Auto-Zoom (Zoom-Spur) | Eigene Spur „Zoom“ unter der Kamera-Spur. Doppelklick oder Z = Zoom am Playhead, Knopf „Auto“ im Spurkopf erzeugt aus den aufgenommenen Klicks automatisch Zooms (Klicks in kurzem Abstand werden zu einem Zoom zusammengefasst, Faktor in den Projekteinstellungen, Standard 1,8×). Manuell angelegte oder bearbeitete Zooms werden von „Auto“ nie ersetzt. Ist ein Zoom ausgewählt, zeigt die Vorschau das ganze Bild mit einem Rahmen: Rahmen ziehen = Bereich, Ecken ziehen = Faktor. Weiches Hinein-/Herausgleiten (Smoothstep, „Glide“). Klick-Effekte, Cursor und Zensur-Bereiche zoomen korrekt mit; Texte, Figuren, Tastenanzeige und Kamera bleiben fest. Export: `scale=…:eval=frame` + `crop` mit zeitabhängigen Ausdrücken pro Clip (vor den Übergängen) |
| Zensieren | Figuren „Blur“ (Alt+8) und „Pixelate“ (Alt+9): Bereich aufziehen, alles darin ist in Vorschau, Standbild und Export unkenntlich; Stärke 1–10. Export: `split` → `crop` → `boxblur` bzw. `scale` (area/neighbor) → `overlay enable=` |
| Tastenkürzel-Anzeige | Option „Record keyboard shortcuts“: ein systemweiter Tastatur-Hook merkt sich nur Kombinationen mit Ctrl/Alt/Win (optional zusätzlich Enter, Esc, Tab, Del, F-Tasten) – normales Tippen und Passwörter werden nie aufgezeichnet. Im Video erscheinen Tastenkappen (Position, Größe, Anzeigedauer einstellbar; Wiederholungen als „×3“) |
| Kapitel | Taste C, Doppelklick auf das Lineal oder Ctrl+Shift+F8 / Knopf in der Aufnahmeleiste während der Aufnahme. Marker auf dem Lineal verschieben, Doppelklick = umbenennen. Export schreibt die Kapitel in die MP4 (`-map_chapters`) und legt `<Video>.chapters.txt` mit der YouTube-Liste daneben; Prüfung der YouTube-Regeln (0:00, ≥ 3 Kapitel, ≥ 10 s). „Copy chapter list“ in den Projekteinstellungen |
| Cursor | Option „Record cursor separately“ (Standard): der Mauszeiger wird nicht ins Video gebrannt, sondern mit Position (≈ 66 Hz) und Form (Alpha über Schwarz/Weiß-Rendering) gespeichert. Im Editor: vergrößern, glätten (Klicks bleiben exakt), bei Ruhe ausblenden; zoomt mit der Zoom-Spur. Export: Cursor-PNGs + `sendcmd`-Datei für `overlay` |
| Brand Kit | Toolbar-Knopf: Farben, Schrift, Logo, Name/Rolle, Website, Intro-/Outro-Titel (als `.afbrand` teilbar). Ein Klick: Intro (Farbclip + Titel + Logo, alles andere rückt nach hinten), Outro, Bauchbinde (Lower Third) am Playhead, Logo-Wasserzeichen über das ganze Video, Schrift/Farbe auf alle Texte. Neue Figur „Image / Logo“ (Alt+0), Schriftart und Fett für Textboxen, Farbclips statt nur Schwarz |
| Kamera-Hintergrund (KI) | In den Eigenschaften eines Kamera-Teils: „Analyse background (AI)“ trennt Person und Hintergrund mit Robust Video Matting (ONNX Runtime, CPU, lokal – kein Upload; Modell ≈ 15 MB wird einmal von GitHub geladen, GPL-3.0). Ergebnis: verlustfreie Graustufen-Maske `…camera.mask.mkv` (15 fps). Hintergrund: Original, Blur (Stärke), Color, Remove (nur die Person über dem Bildschirm) |
| Absturzsicherheit | Autosave alle 45 s (bei Änderungen) nach `%LocalAppData%\AF.ScreenRecorder\Autosave`, wird beim normalen Beenden/Speichern gelöscht; nach einem Absturz Angebot zur Wiederherstellung. Aufnahme-Journal: während der Aufnahme sind die laufenden Dateien protokolliert; nach Absturz/Stromausfall werden die (MKV-)Aufnahmen per Stream-Copy repariert und auf Wunsch in die Timeline übernommen |
| Sonstiges | Undo/Redo (alles), Projekte speichern/laden (`.afdvr`, JSON; Doppelklick im Explorer öffnet das Projekt), Snapping auf Playhead/Clipkanten (Alt = aus), Zoom (Ctrl+Mausrad) |

## Setup (Inno Setup 7)

Jeder **Release-Build** in Visual Studio (oder `dotnet build -c Release`) erzeugt nach dem Build automatisch
`installer\Output\AF.ScreenRecorder-Setup-<Version>.exe` (Target `CreateSetup` in der `.csproj`, läuft nach dem PostBuild-Event).

* **Voraussetzung:** [Inno Setup 7](https://jrsoftware.org/isdl.php) und die **Umgebungsvariable `INNOSETUP_ISCC`**.
  Der Pfad zu `ISCC.exe` wird ausschließlich aus dieser Variablen gelesen. Erlaubt sind der volle Pfad zur `ISCC.exe`
  oder der Inno-Setup-Ordner, Anführungszeichen werden ignoriert. Einmalig setzen und Visual Studio danach neu starten:
  ```
  setx INNOSETUP_ISCC "C:\Program Files (x86)\Inno Setup 7\ISCC.exe"
  ```
  Ist die Variable nicht gesetzt oder zeigt sie auf keine vorhandene Datei, gibt der Build eine Warnung aus und erstellt kein Setup.
* **ffmpeg.exe** wird ins Setup gepackt. Liegt sie nicht in `src\AF.ScreenRecorder\ffmpeg\`, lädt
  `tools\Get-FFmpeg.ps1` automatisch den statischen „release essentials“-Build von gyan.dev herunter (inkl. Lizenztext).
* Der Release-Build ist **self-contained (win-x64)** – auf dem Zielrechner muss kein .NET installiert sein.
* Das Setup ist ein echter 64-Bit-Installer (`SetupArchitecture=x64`), Wizard in Hell/Dunkel nach Windows-Einstellung,
  Deutsch/Englisch, optional Desktop-Symbol und Dateizuordnung für `.afdvr`; Installation für alle Benutzer oder nur für mich.
* Setup ohne Neubau überspringen: `-p:BuildSetup=false`.
* Version: `<Version>` in `AF.ScreenRecorder.csproj` – sie landet in EXE, Setup-Dateiname und Systemsteuerung.

**Lizenzhinweis:** Die gyan.dev-Builds von FFmpeg stehen unter der GPL. `FFmpeg-LICENSE.txt` wird mitinstalliert;
prüfe vor einer kommerziellen Weitergabe die Lizenzbedingungen (ggf. LGPL-Build verwenden).

## Branding / Assets

* `src/AF.ScreenRecorder/Assets/AppIcon.ico` – Programm-, Fenster- und Setup-Icon (16–256 px, kleine Größen mit eigener, kräftigerer Zeichnung)
* `src/AF.ScreenRecorder/Assets/AppLogo.png` – Logo in der Toolbar
* `src/AF.ScreenRecorder/Assets/AboutSide.png` – Grafik des Info-Dialogs (600 × 1500 px, angezeigt in 200 × 500)
* `installer/Images/` – Assistentenbilder für 100/150/200 % DPI
* Neu erzeugen: `python tools/make_assets.py` (Pillow)
* Produktnamen zentral in `AppInfo.cs`

## Tastenkürzel

Space Play/Pause · S Split · H Kamera-Teil aus-/einblenden · Del Löschen · T Textbox · G Figur · Alt+1…7 Figur direkt · Alt+8 Blur · Alt+9 Pixelate · Alt+0 Bild/Logo · Z Zoom · C Kapitel · M Musik · P Standbild speichern · F1 Info · Ctrl+Shift+C Standbild kopieren · ←/→ Frame (Shift = 1 s) · Home/End ·
Ctrl+Z/Y Undo/Redo · Ctrl+D Duplizieren · Ctrl+S/O/N Projekt · Ctrl+R Aufnahme · Ctrl+E Export · Ctrl+0 Timeline einpassen
Während der Aufnahme: Ctrl+Shift+F9 Pause · Ctrl+Shift+F10 Stopp · Ctrl+Shift+F8 Kapitelmarker

## Architektur

```
src/AF.ScreenRecorder
├─ AppInfo.cs       Produktnamen, Dateiendung
├─ Assets/          Icon, Logo
├─ Models/          Project, VideoClip, TextClip, AudioClip, CameraClip/CameraMath, VoiceEnhancement, Transitions, TimelineMath (einzige Wahrheit für Clip-Positionen)
├─ Services/        Ffmpeg (Suche/Ausführung), ScreenRecorder, Audio/ (WASAPI-Capture, Geräteliste, Pipe-Feeder), RenderService (Filtergraph), TextBoxRenderer,
│                   CameraCapture (Kameraliste, Kamera-Aufnahme), CameraOverlayRenderer (Bild im Bild),
│                   VoiceAnalysis (Rauschen/Lautheit), LiveVoicePlayer (Live-Vorhören der Voice-Kette),
│                   MediaServices (Probe, Thumbnails, Wellenform, Frame-Grabber), UndoManager, AppSettings
├─ Controls/        TimelineControl (selbst gezeichnet), PreviewCanvas, SuperToolTip, NumericBox, ColorPicker, AlignmentPicker
├─ Views/           RegionOverlayWindow (Auswahl), RecordingFrameWindow, RecordingToolbar, ExportWindow
├─ Native/          Win32-Interop (Monitore, Fenster, Display-Affinity, Hotkeys)
└─ Themes/          Dark Theme, SuperToolTip-Stil
```

**WYSIWYG für Texte:** Dieselbe Methode (`TextBoxRenderer.Draw`) zeichnet die Box in der Vorschau und beim Export
(als PNG, das FFmpeg mit Alpha-Fades überlagert). Daher sehen Schriftgröße und Umbruch exakt gleich aus.

**Figuren:** `ShapeRenderer` zeichnet Vorschau und Export identisch; beim Export wird jede Figur in Exportauflösung als knapp zugeschnittenes PNG gerendert (Spotlights bildfüllend) und mit Alpha-Fades per `overlay … enable=` eingeblendet.

**Klick-Effekte:** `ClickEffectRenderer` zeichnet die Animation; für den Export wird sie pro Klickart einmal als kurze PNG-Sequenz gerendert und je Klick per `-itsoffset` + `overlay … eof_action=pass` an Klickzeit und -position eingeblendet (max. 400 Effekte pro Export). Die Klicks liegen als `*.clicks.json` neben jeder Aufnahme.

**Render-Pipeline:** Jeder Clip ist ein eigener FFmpeg-Input (schnelles Seeking), wird auf Ausgabegröße/-FPS normalisiert
und exakt auf seine Länge getrimmt; Clips werden mit `xfade` (Übergang) bzw. `concat` (harter Schnitt) verkettet,
Texte per `overlay … enable='between(t,a,b)'`. Der Clip-Ton wird pro Clip getrimmt, gemischt (System + Mikrofon) und mit `acrossfade`/`concat` genauso verkettet wie das Bild; Musik kommt per `adelay` + `amix` dazu. Der Graph wird als Skriptdatei übergeben
(`-/filter_complex` ab FFmpeg 7, sonst `-filter_complex_script`).

## Hinweise / Grenzen

* Systemton nimmt immer das Standard-Ausgabegerät von Windows auf.
* Ohne Headset nimmt das Mikrofon auch den Systemton aus den Lautsprechern mit (Echo).
* Im Bearbeitungsmodus zeigt die Vorschau Übergänge nicht animiert; sie sind beim Abspielen und im Export zu sehen.
* Live-Vorhören der Voice-Klangverbesserung: Bild und Stimme laufen auf getrennten Uhren und werden laufend abgeglichen; kleine Versätze (< 0,12 s) sind beim Vorhören möglich, der Export ist sample-genau.
* Die Kamera zeigt während der Aufnahme kein Live-Bild (nur das „CAM“-Zeichen in der Aufnahmeleiste); das Testbild in den Aufnahme-Optionen prüft Bild und Licht vorher. Die Kamera darf nicht gleichzeitig von einem anderen Programm benutzt werden.
* Alle Videos werden auf die Größe der ersten Aufnahme gebracht (andere Seitenverhältnisse mit schwarzen Rändern).
