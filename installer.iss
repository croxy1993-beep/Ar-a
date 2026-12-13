[Setup]
AppName=Aria
AppVersion=0.4
DefaultDirName={autopf}\Aria
DefaultGroupName=Aria
OutputDir=installer
OutputBaseFilename=Aria-Setup
SetupIconFile=Assets\aria.ico
Compression=lzma2
SolidCompression=yes
PrivilegesRequired=lowest
CloseApplications=yes

[Files]
Source: "out\Aria.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\Aria"; Filename: "{app}\Aria.exe"
Name: "{autodesktop}\Aria"; Filename: "{app}\Aria.exe"

[Run]
Filename: "{app}\Aria.exe"; Description: "Aria'yı başlat"; Flags: nowait postinstall skipifsilent
Filename: "{app}\Aria.exe"; Flags: nowait skipifnotsilent
