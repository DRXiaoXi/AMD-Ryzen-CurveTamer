; SPDX-License-Identifier: GPL-3.0-only
#if VER < EncodeVer(6,3,0) || VER >= EncodeVer(7,0,0)
  #error Inno Setup 6.3 or later in the 6.x series is required
#endif
[Setup]
SourceDir=..\..
AppId=DRXiaoXi.CurveTamer
AppName=CurveTamer · 笔电也驯龙
AppVersion={#ReleaseVersion}
AppPublisher=逐梦之子-晓夕
AppPublisherURL=https://github.com/DRXiaoXi/AMD-Ryzen-CurveTamer
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
DefaultDirName={autopf}\CurveTamer
DisableDirPage=yes
UsePreviousAppDir=no
LicenseFile=LICENSE
SetupIconFile=src\CurveAlign.App\Assets\logo.ico
UninstallDisplayIcon={app}\AMD-Ryzen-CurveAlign.exe
CloseApplications=yes
WizardStyle=modern
SolidCompression=yes
#ifdef ChineseFile
LanguageDetectionMethod=none
UsePreviousLanguage=no
ShowLanguageDialog=yes
#endif

[Languages]
#ifdef ChineseFile
Name: "zh"; MessagesFile: "{#ChineseFile}"
#endif
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{commonprograms}\{#SetupSetting("AppName")}"; Filename: "{app}\AMD-Ryzen-CurveAlign.exe"
Name: "{commondesktop}\{#SetupSetting("AppName")}"; Filename: "{app}\AMD-Ryzen-CurveAlign.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\AMD-Ryzen-CurveAlign.exe"; Description: "{cm:LaunchProgram,{#SetupSetting("AppName")}}"; Flags: postinstall nowait skipifsilent runascurrentuser unchecked; Check: HasDesktopRuntime

[Code]
function HasDesktopRuntime: Boolean;
var
  Root: String;
  Entry: TFindRec;
begin
  Result := False;
  Root := ExpandConstant('{pf64}\dotnet\shared\Microsoft.WindowsDesktop.App\');
  if FindFirst(Root + '10.0.*', Entry) then
  try
    repeat
      if FileExists(Root + Entry.Name + '\PresentationFramework.dll') then begin
        Result := True;
        Break;
      end;
    until not FindNext(Entry);
  finally
    FindClose(Entry);
  end;
end;

function InitializeSetup: Boolean;
var
  Prompt: String;
  Code: Integer;
begin
  Result := True;
  if HasDesktopRuntime or WizardSilent then Exit;
  if ActiveLanguage = 'zh' then
    Prompt := '运行 CurveTamer 需要 .NET 10 Desktop Runtime (x64)。现在打开微软官方下载页吗？选择“否”可继续安装。'
  else
    Prompt := 'CurveTamer requires .NET 10 Desktop Runtime (x64). Open the Microsoft download page now? Select No to continue setup.';
  if MsgBox(Prompt, mbConfirmation, MB_YESNO) = IDYES then
    ShellExecAsOriginalUser('open', 'https://dotnet.microsoft.com/download/dotnet/10.0',
      '', '', SW_SHOWNORMAL, ewNoWait, Code);
end;
