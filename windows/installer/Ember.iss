#ifndef AppBuild
  #define AppBuild "0"
#endif

[Setup]
AppId={{DB6776C9-1CBE-4A60-AA21-0C808034B4B2}
AppName=Ember
AppVersion=1.0.{#AppBuild}
AppVerName=Ember build {#AppBuild}
AppPublisher=on1yphoen1x
DefaultDirName={localappdata}\Programs\Ember
DefaultGroupName=Ember
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=lowest
OutputDir=..\..\dist
OutputBaseFilename=EmberSetup
SetupIconFile=..\Ember\Assets\Ember.ico
UninstallDisplayIcon={app}\Ember.exe
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
CloseApplications=force
RestartApplications=no
WizardStyle=modern

[Files]
Source: "..\..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Ember"; Filename: "{app}\Ember.exe"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "Ember"; Flags: uninsdeletevalue dontcreatekey

[Run]
Filename: "{app}\Ember.exe"; Description: "Open Ember"; Flags: nowait postinstall

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM Ember.exe"; Flags: runhidden; RunOnceId: "StopEmber"
