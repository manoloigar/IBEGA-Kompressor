#define MyAppName "IBEGA Kompressor"
#ifndef MyAppVersion
  #error MyAppVersion tiene que venir de Directory.Build.props. pack.ps1 la pasa como /DMyAppVersion.
#endif
#define MyAppPublisher "IBEGA Development"
#define MyAppExeName "IBEGA.Kompressor.App.exe"
#define MyAppId "{{8E6C2A1F-3B47-4D9E-9C21-6F0A1B8D4E73}"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppCopyright=Copyright (C) IBEGA Development
DefaultDirName={localappdata}\{#MyAppPublisher}\{#MyAppName}
DefaultGroupName={#MyAppPublisher}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\src\IBEGA.Kompressor.App\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
OutputDir=..\artifacts\installer
OutputBaseFilename=IBEGA-Kompressor-Setup-{#MyAppVersion}
ChangesAssociations=yes
CloseApplications=yes
RestartApplications=no
MinVersion=10.0.17763

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "desktopicon"; Description: "Crear icono en el escritorio"; GroupDescription: "Accesos:"; Flags: unchecked

[Files]
Source: "..\artifacts\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Comment: "Compresor local IBEGA"
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{userdesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Classes\.ibk"; ValueType: string; ValueName: ""; ValueData: "IBEGA.Kompressor.ibk"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\IBEGA.Kompressor.ibk"; ValueType: string; ValueName: ""; ValueData: "Contenedor IBEGA Kompressor"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\IBEGA.Kompressor.ibk\DefaultIcon"; ValueType: string; ValueData: "{app}\{#MyAppExeName},0"
Root: HKCU; Subkey: "Software\Classes\IBEGA.Kompressor.ibk\shell\open\command"; ValueType: string; ValueData: """{app}\{#MyAppExeName}"" ""%1"""
; Menú contextual del Explorador: archivos ( * ) y carpetas (Directory).
Root: HKCU; Subkey: "Software\Classes\*\shell\Kompressor"; ValueType: string; ValueName: ""; ValueData: "Comprimir con Kompressor"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\*\shell\Kompressor"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName},0"
Root: HKCU; Subkey: "Software\Classes\*\shell\Kompressor\command"; ValueType: string; ValueData: """{app}\{#MyAppExeName}"" ""--compress:%1"""; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\shell\Kompressor"; ValueType: string; ValueName: ""; ValueData: "Comprimir con Kompressor"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\shell\Kompressor"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName},0"
Root: HKCU; Subkey: "Software\Classes\Directory\shell\Kompressor\command"; ValueType: string; ValueData: """{app}\{#MyAppExeName}"" ""--compress:%1"""; Flags: uninsdeletekey

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Abrir {#MyAppName}"; Flags: nowait postinstall skipifsilent
