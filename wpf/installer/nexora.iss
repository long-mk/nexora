; NEXORA (WPF) — Inno Setup script.
; Build the self-contained app first:
;   dotnet publish wpf/Nexora.App/Nexora.App.csproj -c Release -r win-x64 --self-contained true \
;     -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o wpf/publish/win-x64
; Then compile this script with ISCC.exe (Inno Setup 6):
;   ISCC.exe wpf/installer/nexora.iss
; Output: wpf/installer/Output/Nexora-Setup-0.1.0.exe

#define MyAppName "NEXORA"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "long-mk"
#define MyAppExeName "Nexora.exe"
#define PublishDir "..\publish\win-x64"

[Setup]
AppId={{8F3C1B2A-6D4E-4C9A-9E1F-2B7A0C5D3E41}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=Nexora-Setup-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern
PrivilegesRequired=lowest
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"

[Files]
Source: "{#PublishDir}\Nexora.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent
