; =====================================================================
;  AF.SCREENRECORDER  (AF.DVR)  –  Inno Setup 7 script
;
;  Normally compiled automatically after a RELEASE build (see AF.ScreenRecorder.csproj,
;  target "CreateSetup"), which passes:
;     /DMyAppVersion=<Version>  /DAppBinDir=<bin\Release\...\win-x64>  /DFfmpegExe=<ffmpeg.exe>
;     /DVCRedistExe=<vc_redist.x64.exe>
;  It can also be opened and compiled manually in the Inno Setup IDE (defaults below).
; =====================================================================

#define MyAppName       "AF.SCREENRECORDER"
#define MyAppShortName  "AF.DVR"
#define MyAppExeName    "AF.ScreenRecorder.exe"
#define MyAppPublisher  "Heiko Mueller, Softwareentwicklung"
#define MyAppId         "{{8C2D3A4E-5B1F-4E7A-9D2C-AF0D1E2B3C47}"
#define Root            AddBackslash(SourcePath) + ".."

#ifndef MyAppVersion
  #define MyAppVersion "1.2.0"
#endif
#ifndef AppBinDir
  #define AppBinDir Root + "\src\AF.ScreenRecorder\bin\Release\net10.0-windows\win-x64"
#endif
#ifndef FfmpegExe
  #define FfmpegExe Root + "\src\AF.ScreenRecorder\ffmpeg\ffmpeg.exe"
#endif
#define FfmpegLicense ExtractFilePath(FfmpegExe) + "FFmpeg-LICENSE.txt"
#ifndef VCRedistExe
  #define VCRedistExe Root + "\installer\Redist\vc_redist.x64.exe"
#endif

#if !FileExists(AppBinDir + "\" + MyAppExeName)
  #error "AF.ScreenRecorder.exe not found – build the Release configuration first."
#endif
#if !FileExists(FfmpegExe)
  #error "ffmpeg.exe not found – run tools\Get-FFmpeg.ps1 or copy ffmpeg.exe to src\AF.ScreenRecorder\ffmpeg."
#endif
#if !FileExists(VCRedistExe)
  #error "vc_redist.x64.exe not found – run tools\Get-VCRedist.ps1 or copy it to installer\Redist."
#endif

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} ({#MyAppShortName}) {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppCopyright=© Heiko Mueller
VersionInfoVersion={#MyAppVersion}
VersionInfoProductName={#MyAppName}
VersionInfoDescription={#MyAppName} ({#MyAppShortName}) Setup
DefaultDirName={autopf}\AF.ScreenRecorder
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=AF.ScreenRecorder-Setup-{#MyAppVersion}
SetupIconFile=..\src\AF.ScreenRecorder\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName} ({#MyAppShortName})

; Inno Setup 7: real 64-bit installer (the app is a self-contained win-x64 build)
SetupArchitecture=x64
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 2004+ (needed to hide the recording frame from the capture)
MinVersion=10.0.19041

PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
CloseApplications=yes
ChangesAssociations=yes

; follows the Windows light/dark setting; PNG images in 100 / 150 / 200 % for crisp high-DPI display
WizardStyle=modern dynamic
WizardImageFile=Images\WizardLarge-100.png,Images\WizardLarge-150.png,Images\WizardLarge-200.png
WizardSmallImageFile=Images\WizardSmall-100.png,Images\WizardSmall-150.png,Images\WizardSmall-200.png

Compression=lzma2/ultra64
SolidCompression=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "german";  MessagesFile: "compiler:Languages\German.isl"

[CustomMessages]
english.AssocTask=Open AF.DVR project files (.afdvr) with {#MyAppName}
german.AssocTask=AF.DVR-Projektdateien (.afdvr) mit {#MyAppName} öffnen
english.AssocGroup=File associations:
german.AssocGroup=Dateizuordnungen:
english.ProjectFileType=AF.DVR project
german.ProjectFileType=AF.DVR-Projekt
english.AppComment=Record the screen and edit the video
german.AppComment=Bildschirm aufnehmen und Video bearbeiten
english.VCRedistStatus=Installing the Microsoft Visual C++ runtime …
german.VCRedistStatus=Microsoft Visual C++ Runtime wird installiert …

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "fileassoc";   Description: "{cm:AssocTask}"; GroupDescription: "{cm:AssocGroup}"

[Files]
; application (self-contained .NET 10 runtime included); ffmpeg.exe comes from its own source below
Source: "{#AppBinDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,ffmpeg.exe,ffmpeg\*"; Flags: ignoreversion recursesubdirs createallsubdirs
; FFmpeg – used for recording, preview and export
Source: "{#FfmpegExe}"; DestDir: "{app}"; Flags: ignoreversion
#if FileExists(FfmpegLicense)
Source: "{#FfmpegLicense}"; DestDir: "{app}"; Flags: ignoreversion
#endif

; Microsoft Visual C++ 2015–2022 runtime (x64) for ONNX Runtime – only unpacked when it has to be installed
Source: "{#VCRedistExe}"; DestDir: "{tmp}"; DestName: "vc_redist.x64.exe"; Flags: deleteafterinstall; Check: VCRedistNeeded

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Comment: "{#MyAppShortName} – {cm:AppComment}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Comment: "{#MyAppShortName} – {cm:AppComment}"; Tasks: desktopicon

[Registry]
Root: HKA; Subkey: "Software\Classes\.afdvr"; ValueType: string; ValueName: ""; ValueData: "AF.ScreenRecorder.Project"; Flags: uninsdeletevalue; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\AF.ScreenRecorder.Project"; ValueType: string; ValueName: ""; ValueData: "{cm:ProjectFileType}"; Flags: uninsdeletekey; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\AF.ScreenRecorder.Project\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\AF.ScreenRecorder.Project\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\Applications\{#MyAppExeName}\SupportedTypes"; ValueType: string; ValueName: ".mp4"; ValueData: ""; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Applications\{#MyAppExeName}\SupportedTypes"; ValueType: string; ValueName: ".mkv"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\Applications\{#MyAppExeName}\SupportedTypes"; ValueType: string; ValueName: ".afdvr"; ValueData: ""

[Run]
; Visual C++ runtime first (silent; in a "just for me" installation Windows asks for administrator rights)
Filename: "{tmp}\vc_redist.x64.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: "{cm:VCRedistStatus}"; Flags: waituntilterminated; Check: VCRedistNeeded and IsAdminInstallMode
Filename: "{tmp}\vc_redist.x64.exe"; Parameters: "/install /passive /norestart"; StatusMsg: "{cm:VCRedistStatus}"; Verb: "runas"; Flags: shellexec waituntilterminated; Check: VCRedistNeeded and not IsAdminInstallMode
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
// The Microsoft Visual C++ 2015–2022 runtime (x64) is needed by ONNX Runtime.
// Installed when missing or older than 14.40 (the version the current ONNX Runtime is built with).
function VCRuntimeVersionOk(const RootKey: Integer): Boolean;
var
  Installed, Major, Minor: Cardinal;
  Key: String;
begin
  Result := False;
  Key := 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64';
  if RegQueryDWordValue(RootKey, Key, 'Installed', Installed) and (Installed = 1) and
     RegQueryDWordValue(RootKey, Key, 'Major', Major) and RegQueryDWordValue(RootKey, Key, 'Minor', Minor) then
    Result := (Major > 14) or ((Major = 14) and (Minor >= 40));
end;

function VCRedistNeeded: Boolean;
begin
  Result := not (VCRuntimeVersionOk(HKLM32) or VCRuntimeVersionOk(HKLM64));
end;
