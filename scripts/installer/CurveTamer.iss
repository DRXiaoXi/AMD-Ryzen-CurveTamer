; SPDX-License-Identifier: GPL-3.0-only
#if VER < EncodeVer(6,3,0) || VER >= EncodeVer(7,0,0)
  #error Inno Setup 6.3 or later in the 6.x series is required
#endif

#ifndef ReleaseVersion
  #define ReleaseVersion "1.0.1"
#endif
#ifndef NumericVersion
  #define NumericVersion "1.0.1.0"
#endif
#ifndef ChineseFile
  #define ChineseFile "scripts\installer\Languages\ChineseSimplified.isl"
#endif

[Setup]
SourceDir=..\..
AppId=DRXiaoXi.CurveTamer
AppName={cm:AppDisplayName}
AppVersion={#ReleaseVersion}
AppVerName={cm:AppDisplayName} {#ReleaseVersion}
AppPublisher={cm:AppPublisherName}
AppPublisherURL=https://github.com/DRXiaoXi/AMD-Ryzen-CurveTamer
AppSupportURL=https://github.com/DRXiaoXi/AMD-Ryzen-CurveTamer/issues
AppUpdatesURL=https://github.com/DRXiaoXi/AMD-Ryzen-CurveTamer/releases
VersionInfoVersion={#NumericVersion}
VersionInfoCompany=DRXiaoXi
VersionInfoDescription=CurveTamer Bilingual Setup (ZH / EN)
VersionInfoProductName=CurveTamer
VersionInfoProductVersion={#ReleaseVersion}
VersionInfoCopyright=Copyright (c) 2026 CurveAlign contributors
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
PrivilegesRequired=admin
DefaultDirName={autopf}\CurveTamer
DefaultGroupName={cm:AppDisplayName}
DisableDirPage=no
UsePreviousAppDir=yes
DisableProgramGroupPage=yes
LicenseFile=LICENSE
SetupIconFile=src\CurveAlign.App\Assets\logo.ico
UninstallDisplayIcon={app}\AMD-Ryzen-CurveAlign.exe
UninstallDisplayName={cm:AppDisplayName} {#ReleaseVersion}
#ifdef WizardImage
WizardImageFile={#WizardImage}
#endif
#ifdef WizardSmallImage
WizardSmallImageFile={#WizardSmallImage}
#endif
WizardStyle=modern
WizardResizable=no
CloseApplications=yes
CloseApplicationsFilter=*.exe
RestartApplications=no
Compression=lzma2/ultra64
SolidCompression=yes
LanguageDetectionMethod=uilanguage
UsePreviousLanguage=no
ShowLanguageDialog=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "zh"; MessagesFile: "{#ChineseFile}"

[CustomMessages]
; --- Simplified Chinese ---
zh.AppDisplayName=CurveTamer · 笔电也驯龙
zh.AppPublisherName=逐梦之子-晓夕
zh.TaskDesktopIcon=创建桌面快捷方式(&D)
zh.TaskStartMenuDocs=在开始菜单中创建使用说明与更新日志快捷方式(&M)
zh.ShortcutReadme=使用说明 (README)
zh.ShortcutChangelog=更新日志 (CHANGELOG)
zh.ShortcutUninstall=卸载 CurveTamer
zh.EnvPageTitle=运行环境检测
zh.EnvPageSubtitle=安装前检查 CurveTamer 所需的系统与驱动依赖。
zh.EnvPageIntro=CurveTamer 用于 AMD Ryzen 处理器逐核电压对齐与 CO 调校。以下组件并非强制阻止安装，但运行软件前需要就绪：
zh.EnvOsLabel=Windows 10 / 11 (64 位)
zh.EnvDotNetLabel=.NET 10 Desktop Runtime (x64)
zh.EnvPawnIoLabel=PawnIO 官方驱动
zh.EnvStatusOk=已就绪
zh.EnvStatusInstalled=已安装
zh.EnvStatusMissing=未检测到（可在安装前或安装后下载）
zh.EnvDownloadDotNet=下载 .NET 10...
zh.EnvDownloadPawnIo=下载 PawnIO...
zh.EnvRefreshCheck=重新检测
zh.EnvAllReadyNote=所有运行依赖均已就绪，单击“下一步”继续安装。
zh.EnvMissingNote=提示：缺少的依赖不会阻止本次安装，您可以现在点击上方按钮下载，或在安装完成后再补装。
zh.DirSecurityNote=安全建议：建议保留默认的 Program Files 等仅管理员可修改的目录，以便开机自动应用任务安全运行。
zh.LaunchApp=启动 CurveTamer · 笔电也驯龙
zh.ViewReadme=查看使用说明 (README.md)
zh.UninstallDataPrompt=是否同时删除位于 %ProgramData%\CurveAlign\Local 的本机配置、历史记录与备份数据？%n%n选择“否”将保留您的调校历史与配置（推荐）。

; --- English ---
en.AppDisplayName=CurveTamer
en.AppPublisherName=DRXiaoXi
en.TaskDesktopIcon=Create a &desktop shortcut
en.TaskStartMenuDocs=Create Start &Menu shortcuts for README and Changelog
en.ShortcutReadme=README
en.ShortcutChangelog=Changelog
en.ShortcutUninstall=Uninstall CurveTamer
en.EnvPageTitle=Environment & Prerequisites Check
en.EnvPageSubtitle=Verify required runtime and driver components before installing CurveTamer.
en.EnvPageIntro=CurveTamer tunes per-core Curve Optimizer (CO) and voltage alignment on AMD Ryzen CPUs. Missing items below will not block setup, but are required to run the app:
en.EnvOsLabel=Windows 10 / 11 (64-bit)
en.EnvDotNetLabel=.NET 10 Desktop Runtime (x64)
en.EnvPawnIoLabel=Official PawnIO Driver
en.EnvStatusOk=Ready
en.EnvStatusInstalled=Installed
en.EnvStatusMissing=Not detected (can be installed before or after setup)
en.EnvDownloadDotNet=Download .NET 10...
en.EnvDownloadPawnIo=Download PawnIO...
en.EnvRefreshCheck=Re-check
en.EnvAllReadyNote=All prerequisites are ready. Click Next to continue.
en.EnvMissingNote=Note: Missing prerequisites do not block installation. You can open the download pages above now or install them after setup finishes.
en.DirSecurityNote=Security tip: Installing into an administrator-protected folder such as Program Files is recommended for boot-time scheduled tasks.
en.LaunchApp=Launch CurveTamer
en.ViewReadme=View README (README.en.md)
en.UninstallDataPrompt=Do you also want to delete local settings, history, and backup data in %ProgramData%\CurveAlign\Local?%n%nSelect No to preserve your tuning history and settings (recommended).

[Tasks]
Name: "desktopicon"; Description: "{cm:TaskDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "startmenu_docs"; Description: "{cm:TaskStartMenuDocs}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{commonprograms}\{cm:AppDisplayName}\{cm:AppDisplayName}"; Filename: "{app}\AMD-Ryzen-CurveAlign.exe"; WorkingDir: "{app}"
Name: "{commonprograms}\{cm:AppDisplayName}\{cm:ShortcutReadme}"; Filename: "{app}\README.md"; Languages: zh; Tasks: startmenu_docs; Check: FileExists(ExpandConstant('{app}\README.md'))
Name: "{commonprograms}\{cm:AppDisplayName}\{cm:ShortcutReadme}"; Filename: "{app}\README.en.md"; Languages: en; Tasks: startmenu_docs; Check: FileExists(ExpandConstant('{app}\README.en.md'))
Name: "{commonprograms}\{cm:AppDisplayName}\{cm:ShortcutChangelog}"; Filename: "{app}\CHANGELOG.md"; Languages: zh; Tasks: startmenu_docs; Check: FileExists(ExpandConstant('{app}\CHANGELOG.md'))
Name: "{commonprograms}\{cm:AppDisplayName}\{cm:ShortcutChangelog}"; Filename: "{app}\CHANGELOG.en.md"; Languages: en; Tasks: startmenu_docs; Check: FileExists(ExpandConstant('{app}\CHANGELOG.en.md'))
Name: "{commonprograms}\{cm:AppDisplayName}\{cm:ShortcutUninstall}"; Filename: "{uninstallexe}"
Name: "{commondesktop}\{cm:AppDisplayName}"; Filename: "{app}\AMD-Ryzen-CurveAlign.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
Root: HKLM; Subkey: "Software\DRXiaoXi\CurveTamer"; ValueType: string; ValueName: "InstallDir"; ValueData: "{app}"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\DRXiaoXi\CurveTamer"; ValueType: string; ValueName: "Version"; ValueData: "{#ReleaseVersion}"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\DRXiaoXi\CurveTamer"; ValueType: string; ValueName: "Language"; ValueData: "{language}"; Flags: uninsdeletekey

[Run]
Filename: "{app}\AMD-Ryzen-CurveAlign.exe"; Description: "{cm:LaunchApp}"; Flags: postinstall nowait skipifsilent shellexec unchecked; Check: HasDesktopRuntime
Filename: "{app}\README.md"; Description: "{cm:ViewReadme}"; Languages: zh; Flags: postinstall nowait skipifsilent shellexec unchecked; Check: FileExists(ExpandConstant('{app}\README.md'))
Filename: "{app}\README.en.md"; Description: "{cm:ViewReadme}"; Languages: en; Flags: postinstall nowait skipifsilent shellexec unchecked; Check: FileExists(ExpandConstant('{app}\README.en.md'))

[Code]
var
  EnvPage: TWizardPage;
  OsStatusLabel: TNewStaticText;
  DotNetStatusLabel: TNewStaticText;
  PawnIoStatusLabel: TNewStaticText;
  EnvNoteLabel: TNewStaticText;
  DotNetBtn: TNewButton;
  PawnIoBtn: TNewButton;
  RefreshBtn: TNewButton;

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

function HasPawnIO: Boolean;
begin
  Result :=
    RegKeyExists(HKLM64, 'SYSTEM\CurrentControlSet\Services\PawnIO') or
    FileExists(ExpandConstant('{pf64}\PawnIO\PawnIO.sys')) or
    FileExists(ExpandConstant('{sys}\drivers\PawnIO.sys'));
end;

procedure OpenUrlAsUser(const Url: String);
var
  ErrorCode: Integer;
begin
  ShellExecAsOriginalUser('open', Url, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
end;

procedure OnDownloadDotNetClick(Sender: TObject);
begin
  OpenUrlAsUser('https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe');
end;

procedure OnDownloadPawnIoClick(Sender: TObject);
begin
  OpenUrlAsUser('https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe');
end;

procedure RefreshEnvStatus;
var
  HasNet, HasPawn: Boolean;
begin
  HasNet := HasDesktopRuntime;
  HasPawn := HasPawnIO;

  OsStatusLabel.Caption := '[OK] ' + ExpandConstant('{cm:EnvOsLabel}') + '  —  ' + ExpandConstant('{cm:EnvStatusOk}');
  OsStatusLabel.Font.Color := $001E7E34;

  if HasNet then begin
    DotNetStatusLabel.Caption := '[OK] ' + ExpandConstant('{cm:EnvDotNetLabel}') + '  —  ' + ExpandConstant('{cm:EnvStatusInstalled}');
    DotNetStatusLabel.Font.Color := $001E7E34;
    DotNetBtn.Enabled := False;
  end else begin
    DotNetStatusLabel.Caption := '[!] ' + ExpandConstant('{cm:EnvDotNetLabel}') + '  —  ' + ExpandConstant('{cm:EnvStatusMissing}');
    DotNetStatusLabel.Font.Color := $00005BB5;
    DotNetBtn.Enabled := True;
  end;

  if HasPawn then begin
    PawnIoStatusLabel.Caption := '[OK] ' + ExpandConstant('{cm:EnvPawnIoLabel}') + '  —  ' + ExpandConstant('{cm:EnvStatusInstalled}');
    PawnIoStatusLabel.Font.Color := $001E7E34;
    PawnIoBtn.Enabled := False;
  end else begin
    PawnIoStatusLabel.Caption := '[!] ' + ExpandConstant('{cm:EnvPawnIoLabel}') + '  —  ' + ExpandConstant('{cm:EnvStatusMissing}');
    PawnIoStatusLabel.Font.Color := $00005BB5;
    PawnIoBtn.Enabled := True;
  end;

  if HasNet and HasPawn then
    EnvNoteLabel.Caption := ExpandConstant('{cm:EnvAllReadyNote}')
  else
    EnvNoteLabel.Caption := ExpandConstant('{cm:EnvMissingNote}');
end;

procedure OnRefreshCheckClick(Sender: TObject);
begin
  RefreshEnvStatus;
end;

procedure InitializeWizard;
var
  IntroLabel: TNewStaticText;
  DirHintLabel: TNewStaticText;
  TopPos: Integer;
begin
  EnvPage := CreateCustomPage(
    wpLicense,
    ExpandConstant('{cm:EnvPageTitle}'),
    ExpandConstant('{cm:EnvPageSubtitle}')
  );

  IntroLabel := TNewStaticText.Create(EnvPage);
  IntroLabel.Parent := EnvPage.Surface;
  IntroLabel.Left := 0;
  IntroLabel.Top := 0;
  IntroLabel.Width := EnvPage.SurfaceWidth;
  IntroLabel.WordWrap := True;
  IntroLabel.AutoSize := True;
  IntroLabel.Caption := ExpandConstant('{cm:EnvPageIntro}');

  TopPos := IntroLabel.Top + IntroLabel.Height + ScaleY(14);

  OsStatusLabel := TNewStaticText.Create(EnvPage);
  OsStatusLabel.Parent := EnvPage.Surface;
  OsStatusLabel.Left := ScaleX(4);
  OsStatusLabel.Top := TopPos;
  OsStatusLabel.Width := EnvPage.SurfaceWidth - ScaleX(8);
  OsStatusLabel.Font.Style := [fsBold];

  TopPos := TopPos + ScaleY(26);

  DotNetStatusLabel := TNewStaticText.Create(EnvPage);
  DotNetStatusLabel.Parent := EnvPage.Surface;
  DotNetStatusLabel.Left := ScaleX(4);
  DotNetStatusLabel.Top := TopPos;
  DotNetStatusLabel.Width := EnvPage.SurfaceWidth - ScaleX(8);
  DotNetStatusLabel.Font.Style := [fsBold];

  TopPos := TopPos + ScaleY(26);

  PawnIoStatusLabel := TNewStaticText.Create(EnvPage);
  PawnIoStatusLabel.Parent := EnvPage.Surface;
  PawnIoStatusLabel.Left := ScaleX(4);
  PawnIoStatusLabel.Top := TopPos;
  PawnIoStatusLabel.Width := EnvPage.SurfaceWidth - ScaleX(8);
  PawnIoStatusLabel.Font.Style := [fsBold];

  TopPos := TopPos + ScaleY(34);

  DotNetBtn := TNewButton.Create(EnvPage);
  DotNetBtn.Parent := EnvPage.Surface;
  DotNetBtn.Left := 0;
  DotNetBtn.Top := TopPos;
  DotNetBtn.Width := ScaleX(132);
  DotNetBtn.Height := ScaleY(26);
  DotNetBtn.Caption := ExpandConstant('{cm:EnvDownloadDotNet}');
  DotNetBtn.OnClick := @OnDownloadDotNetClick;

  PawnIoBtn := TNewButton.Create(EnvPage);
  PawnIoBtn.Parent := EnvPage.Surface;
  PawnIoBtn.Left := DotNetBtn.Left + DotNetBtn.Width + ScaleX(10);
  PawnIoBtn.Top := TopPos;
  PawnIoBtn.Width := ScaleX(132);
  PawnIoBtn.Height := ScaleY(26);
  PawnIoBtn.Caption := ExpandConstant('{cm:EnvDownloadPawnIo}');
  PawnIoBtn.OnClick := @OnDownloadPawnIoClick;

  RefreshBtn := TNewButton.Create(EnvPage);
  RefreshBtn.Parent := EnvPage.Surface;
  RefreshBtn.Left := PawnIoBtn.Left + PawnIoBtn.Width + ScaleX(10);
  RefreshBtn.Top := TopPos;
  RefreshBtn.Width := ScaleX(96);
  RefreshBtn.Height := ScaleY(26);
  RefreshBtn.Caption := ExpandConstant('{cm:EnvRefreshCheck}');
  RefreshBtn.OnClick := @OnRefreshCheckClick;

  TopPos := TopPos + ScaleY(38);

  EnvNoteLabel := TNewStaticText.Create(EnvPage);
  EnvNoteLabel.Parent := EnvPage.Surface;
  EnvNoteLabel.Left := 0;
  EnvNoteLabel.Top := TopPos;
  EnvNoteLabel.Width := EnvPage.SurfaceWidth;
  EnvNoteLabel.WordWrap := True;
  EnvNoteLabel.AutoSize := True;

  RefreshEnvStatus;

  // Add a subtle security recommendation on the Select Destination Location page.
  DirHintLabel := TNewStaticText.Create(WizardForm.SelectDirPage);
  DirHintLabel.Parent := WizardForm.SelectDirPage;
  DirHintLabel.Left := WizardForm.DirEdit.Left;
  DirHintLabel.Top := WizardForm.DirEdit.Top + WizardForm.DirEdit.Height + ScaleY(14);
  DirHintLabel.Width := WizardForm.SelectDirPage.Width - DirHintLabel.Left - ScaleX(8);
  DirHintLabel.WordWrap := True;
  DirHintLabel.AutoSize := True;
  DirHintLabel.Caption := ExpandConstant('{cm:DirSecurityNote}');
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = EnvPage.ID then
    RefreshEnvStatus;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usPostUninstall then begin
    DataDir := ExpandConstant('{commonappdata}\CurveAlign\Local');
    if (not UninstallSilent) and DirExists(DataDir) then begin
      if MsgBox(ExpandConstant('{cm:UninstallDataPrompt}'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataDir, True, True, True);
    end;
  end;
end;
