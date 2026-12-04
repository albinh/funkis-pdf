; Installer for Funkis PDF (Inno Setup 6).
; Build: first  dotnet publish ... -o publish/installer  (see README), then
;       ISCC installer\FunkisPdf.iss /DAppVersion=0.9.0
;
; Installs per user in %LOCALAPPDATA%\Programs without admin rights
; (an administrator can choose "for all users"). Registers the program for .pdf so that
; it shows under "Open with" and in Default apps. Windows does not let a program make
; itself the default – the user chooses that.

#ifndef AppVersion
  #define AppVersion "0.9.0"
#endif
#define AppName "Funkis PDF"
#define AppPublisher "Albin Holmgren"
#define AppExe "FunkisPDF.exe"
#define ProgId "FunkisPDF.pdf"
#define RegName "FunkisPDF"
#define Src "..\publish\installer"

[Setup]
AppId={{6F1C2A0E-4B7D-4E59-9C3A-2D8B5E7F1A44}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL=https://funkispdf.se
AppSupportURL=https://github.com/albinh/funkis-pdf/issues
AppUpdatesURL=https://funkispdf.se
AppCopyright=Copyright (C) 2026 {#AppPublisher}. GPL-3.0-or-later.
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\Funkis PDF
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=yes
DisableReadyPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ChangesAssociations=yes
CloseApplications=yes
RestartApplications=no
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
SetupIconFile=..\assets\app.ico
WizardStyle=modern
WizardSizePercent=100
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=Output
OutputBaseFilename=FunkisPDF-{#AppVersion}-setup

[Languages]
; Swedish is not in every Inno Setup installation: without it the installer is in English only.
#ifexist "compiler:Languages\Swedish.isl"
  #define HaveSwedish
Name: "sv"; MessagesFile: "compiler:Languages\Swedish.isl"
#endif
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
#ifdef HaveSwedish
sv.DefaultApps=Välj {#AppName} som standard för PDF-filer (öppnar Windows inställningar)
#endif
en.DefaultApps=Make {#AppName} the default for PDF files (opens Windows Settings)
#ifdef HaveSwedish
sv.LaunchApp=Starta {#AppName}
#endif
en.LaunchApp=Launch {#AppName}
#ifdef HaveSwedish
sv.PdfDocument=PDF-dokument
#endif
en.PdfDocument=PDF document
#ifdef HaveSwedish
sv.Description=Snabb, avskalad PDF-läsare för ritningar: mät, sök och ändra sidor.
#endif
en.Description=Fast, minimal PDF viewer for drawings: measure, search and edit pages.

[Files]
Source: "{#Src}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"

[Registry]
; ProgId: how .pdf is opened with this program.
Root: HKA; Subkey: "Software\Classes\{#ProgId}"; ValueType: string; ValueName: ""; ValueData: "{cm:PdfDocument}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\{#ProgId}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"",0"
Root: HKA; Subkey: "Software\Classes\{#ProgId}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""
; Name and icon in the "Open with" dialog (Windows 8 and later read these from the ProgId).
Root: HKA; Subkey: "Software\Classes\{#ProgId}\Application"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#AppName}"
Root: HKA; Subkey: "Software\Classes\{#ProgId}\Application"; ValueType: string; ValueName: "ApplicationIcon"; ValueData: """{app}\{#AppExe}"",0"
Root: HKA; Subkey: "Software\Classes\{#ProgId}\Application"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "{cm:Description}"
Root: HKA; Subkey: "Software\Classes\{#ProgId}\Application"; ValueType: string; ValueName: "ApplicationCompany"; ValueData: "{#AppPublisher}"
; Listed in "Open with" for .pdf (doesn't take over the default).
Root: HKA; Subkey: "Software\Classes\.pdf\OpenWithProgids"; ValueType: string; ValueName: "{#ProgId}"; ValueData: ""; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "{#AppName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".pdf"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""
; Shown in Settings > Default apps.
Root: HKA; Subkey: "Software\{#RegName}\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#AppName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\{#RegName}\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "{cm:Description}"
Root: HKA; Subkey: "Software\{#RegName}\Capabilities"; ValueType: string; ValueName: "ApplicationIcon"; ValueData: """{app}\{#AppExe}"",0"
Root: HKA; Subkey: "Software\{#RegName}\Capabilities\FileAssociations"; ValueType: string; ValueName: ".pdf"; ValueData: "{#ProgId}"
Root: HKA; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "{#RegName}"; ValueData: "Software\{#RegName}\Capabilities"; Flags: uninsdeletevalue

[Run]
Filename: "ms-settings:defaultapps?registeredAppUser={#RegName}"; Description: "{cm:DefaultApps}"; Flags: postinstall shellexec skipifsilent nowait unchecked; Check: not IsAdminInstallMode
Filename: "ms-settings:defaultapps?registeredAppMachine={#RegName}"; Description: "{cm:DefaultApps}"; Flags: postinstall shellexec skipifsilent nowait unchecked; Check: IsAdminInstallMode
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchApp}"; Flags: postinstall nowait skipifsilent
