#define Version "2.0.0"
#define DisplayVersion "2.0.0-preview.4"
[Setup]
AppId=ResDock
AppName=ResDock
AppVersion={#DisplayVersion}
VersionInfoVersion={#Version}.0
DefaultDirName={localappdata}\Programs\ResDock
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
SetupIconFile=Assets\ResDock.ico
UninstallDisplayIcon={app}\ResDock.exe
OutputDir=bin\setup
OutputBaseFilename=Setup
WizardStyle=modern
Compression=lzma2

[Files]
Source: "bin\setup\payload\ResDock.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userdesktop}\{code:DesktopName}"; Filename: "{app}\ResDock.exe"
Name: "{userprograms}\ResDock"; Filename: "{app}\ResDock.exe"

[Code]
var
  ShortcutName: String;

function DesktopName(Param: String): String;
var
  N: Integer;
begin
  if ShortcutName = '' then
  begin
    ShortcutName := GetPreviousData('DesktopName', '');
    if ShortcutName = '' then
    begin
      ShortcutName := 'ResDock';
      N := 1;
      while FileExists(ExpandConstant('{userdesktop}\') + ShortcutName + '.lnk') do
      begin
        ShortcutName := 'ResDock (Installed)';
        if N > 1 then ShortcutName := ShortcutName + ' ' + IntToStr(N);
        N := N + 1;
      end;
    end;
  end;
  Result := ShortcutName;
end;

procedure RegisterPreviousData(PreviousDataKey: Integer);
begin
  SetPreviousData(PreviousDataKey, 'DesktopName', DesktopName(''));
end;
