; Cariñitos installer (Inno Setup 6+)
; Build with Inno Setup: open this file and press "Compile" (or run: iscc Carinitos.iss)
; IMPORTANT: keep this file saved as UTF-8 so the "ñ" shows correctly.

#define MyAppName "Cariñitos"
#define MyAppVersion "1.27"
#define MyAppExe "panialera.exe"
; Publish folder (relative to this .iss).
#define PublishDir "bin\Release\net9.0-windows\win-x64\publish"

[Setup]
; Fixed AppId: lets Inno recognize previous installs and UPDATE them in the same folder
; instead of creating a new install. DO NOT change it between versions.
AppId={{8F3B2A10-5C4D-4E9A-9B21-7A6E1C0D4F55}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=Cariñitos
; Default install folder (only used on the FIRST install).
; On an update, Inno reuses the folder where it was already installed.
DefaultDirName={localappdata}\Carinitos
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
; If already installed, skip the folder question (reuse the existing one).
DisableDirPage=auto
; Per-user install, no administrator prompt (double click and done).
PrivilegesRequired=lowest
OutputBaseFilename=Carinitos-Setup
OutputDir=installer-output
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=appicon.ico
WizardStyle=modern

[Languages]
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"

[Files]
; Only the PROGRAM. appsettings.json and logs are excluded: the installer NEVER touches
; the customer's settings or data. An update overwrites the binaries and leaves the
; machine's existing appsettings.json intact.
Source: "{#PublishDir}\*"; Excludes: "appsettings.json,logs\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion

; The distributor sync (scrapper\Scrapper.exe plus its scraper.settings.json) already comes
; inside the publish folder: the .csproj copies it there. Publish the Scrapper project BEFORE the app.

; (OPTIONAL) WebView2 runtime. Download "MicrosoftEdgeWebview2Setup.exe" from Microsoft
; and place it next to this .iss to have it installed automatically. Skipped if missing.
Source: "MicrosoftEdgeWebview2Setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall skipifsourcedoesntexist

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"
Name: "{group}\Desinstalar {#MyAppName}"; Filename: "{uninstallexe}"

[Run]
; (OPTIONAL) Installs WebView2 silently if its installer was included above.
Filename: "{tmp}\MicrosoftEdgeWebview2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "Instalando componente WebView2..."; Flags: waituntilterminated skipifdoesntexist
; Open the app when finished.
Filename: "{app}\{#MyAppExe}"; Description: "Abrir {#MyAppName}"; Flags: nowait postinstall skipifsilent
