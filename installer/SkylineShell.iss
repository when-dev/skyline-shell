; Skyline Shell installer (Inno Setup 6). Per-user, no administrator rights.
; Build:  installer\build-installer.ps1 (self-contained build in dist\app, version from SkylineShell.csproj, /DAppVersion=...)

#define AppName "Skyline Shell"
#define AppFolder "SkylineShell"
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#define AppExe "SkylineShell.exe"
#define SourceDir "..\dist\app"

[Setup]
AppId={{8F2C6A1E-4B7D-4E59-9C3A-6D1F0B2E7A41}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\{#AppFolder}
; Upgrades from MacBar (same AppId) go to the new folder; the old one is removed in [InstallDelete].
UsePreviousAppDir=no
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=Output
OutputBaseFilename=SkylineShell-Setup-{#AppVersion}
SetupIconFile=..\Assets\SkylineShell.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
ShowLanguageDialog=yes
; Skyline Shell is closed by our own code (it must give the taskbar and the tray icons back first).
CloseApplications=no
RestartApplications=no
SetupLogging=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "uk"; MessagesFile: "compiler:Languages\Ukrainian.isl"

[CustomMessages]
en.TaskGroup=Options:
ru.TaskGroup=Параметры:
uk.TaskGroup=Параметри:
en.TaskAutostart=Launch Skyline Shell at login
ru.TaskAutostart=Запускать Skyline Shell при входе в Windows
uk.TaskAutostart=Запускати Skyline Shell під час входу у Windows
en.TaskDesktop=Create a desktop shortcut
ru.TaskDesktop=Создать ярлык на рабочем столе
uk.TaskDesktop=Створити ярлик на робочому столі
en.LaunchNow=Launch Skyline Shell now
ru.LaunchNow=Запустить Skyline Shell
uk.LaunchNow=Запустити Skyline Shell
en.RestoreShortcut=Skyline Shell - Restore classic Windows look
ru.RestoreShortcut=Skyline Shell - Вернуть классический вид Windows
uk.RestoreShortcut=Skyline Shell - Повернути класичний вигляд Windows
en.ReadmeShortcut=Skyline Shell - Read me
ru.ReadmeShortcut=Skyline Shell - Прочитай меня
uk.ReadmeShortcut=Skyline Shell - Прочитай мене
en.RestoreNote=Create a restore point first; to bring back the classic Windows look run SkylineShell.exe --restore-all
ru.RestoreNote=Сначала создайте точку восстановления; чтобы вернуть классический вид Windows, запустите SkylineShell.exe --restore-all
uk.RestoreNote=Спершу створіть точку відновлення; щоб повернути класичний вигляд Windows, запустіть SkylineShell.exe --restore-all
en.RestoreHow=(or use Start menu > "Skyline Shell - Restore classic Windows look"). Skyline Shell is in:
ru.RestoreHow=(или меню «Пуск» > «Skyline Shell - Вернуть классический вид Windows»). Skyline Shell установлен в:
uk.RestoreHow=(або меню «Пуск» > «Skyline Shell - Повернути класичний вигляд Windows»). Skyline Shell встановлено в:

[Tasks]
Name: "autostart"; Description: "{cm:TaskAutostart}"; GroupDescription: "{cm:TaskGroup}"
Name: "desktopicon"; Description: "{cm:TaskDesktop}"; GroupDescription: "{cm:TaskGroup}"; Flags: unchecked

[Files]
; The macOS cursor pack is never shipped: its licence is unclear ("Apple User Agreement"); local builds only.
Source: "{#SourceDir}\*"; Excludes: "\Cursors\*,\Cursors"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "docs\README.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "docs\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "docs\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autoprograms}\{cm:RestoreShortcut}"; Filename: "{app}\{#AppExe}"; Parameters: "--restore-all"
Name: "{autoprograms}\{cm:ReadmeShortcut}"; Filename: "{app}\README.txt"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Same value Skyline Shell's own "Launch at login" switch uses.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "SkylineShell"; ValueData: """{app}\{#AppExe}"""; Tasks: autostart; Flags: uninsdeletevalue

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchNow}"; Flags: nowait postinstall skipifsilent
; A silent update started by Skyline Shell itself (/SKYLINERESTART=1) starts the new version when it is done.
Filename: "{app}\{#AppExe}"; Flags: nowait runasoriginaluser; Check: RestartAfterUpdate

[InstallDelete]
; MacBar, the app's former name: its program folder and shortcuts. Its settings stay until Skyline Shell has copied them.
Type: filesandordirs; Name: "{localappdata}\Programs\MacBar"
Type: files; Name: "{autoprograms}\MacBar.lnk"
Type: files; Name: "{autoprograms}\MacBar - *.lnk"
Type: files; Name: "{autodesktop}\MacBar.lnk"

[UninstallDelete]
; Settings, log and caches: nothing is left behind.
Type: filesandordirs; Name: "{userappdata}\SkylineShell"
Type: filesandordirs; Name: "{localappdata}\SkylineShell"
; Left over from MacBar (the former name), already copied into the folders above.
Type: filesandordirs; Name: "{userappdata}\MacBar"
Type: filesandordirs; Name: "{localappdata}\MacBar"
Type: dirifempty; Name: "{app}"

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

{ Set by the app's updater; an ordinary silent install (an administrator's script) does not start the app. }
function RestartAfterUpdate: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:SKYLINERESTART|0}') = '1');
end;

{ Waits for every SkylineShell.exe started from AppDir (Skyline Shell and its watchdog) to exit, then stops any that remain. }
procedure WaitAndStopProcesses(AppDir, ExeName: string);
var
  Script: string;
  ResultCode: Integer;
begin
  Script := ExpandConstant('{tmp}\stop-skylineshell.ps1');
  SaveStringToFile(Script,
    '$dir = ''' + AddBackslash(AppDir) + ''''#13#10 +
    'function Mine { Get-CimInstance Win32_Process -Filter "Name=''' + ExeName + '''" | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($dir, [StringComparison]::OrdinalIgnoreCase) } }'#13#10 +
    '$deadline = (Get-Date).AddSeconds(8)'#13#10 +
    'while ((Mine) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }'#13#10 +
    'Mine | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }'#13#10, False);
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + Script + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  DeleteFile(Script);
end;

{ Order matters: --restore-all makes a running Skyline Shell restore the classic look and quit (taskbar, tray icons, cursors, autostart)
  and covers a Skyline Shell that was killed; then the taskbar again, a quit, the cursors, stop what is left, remove autostart. }
procedure StopSkylineShell(AppDir: string);
var
  Exe: string;
  ResultCode: Integer;
begin
  Exe := AddBackslash(AppDir) + '{#AppExe}';
  if FileExists(Exe) then
  begin
    Log('Restoring the classic Windows look: ' + Exe + ' --restore-all');
    Exec(Exe, '--restore-all', AppDir, SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Log('Restoring the Windows taskbar: ' + Exe + ' --restore-taskbar');
    Exec(Exe, '--restore-taskbar', AppDir, SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Log('Quitting Skyline Shell: ' + Exe + ' --quit');
    Exec(Exe, '--quit', AppDir, SW_HIDE, ewWaitUntilTerminated, ResultCode);
    { A clean quit writes the user's cursor scheme back; a leftover backup means it did not happen. }
    if FileExists(ExpandConstant('{userappdata}\SkylineShell\cursors-original.txt')) then
    begin
      Log('Restoring the cursor scheme: ' + Exe + ' --restore-cursors');
      Exec(Exe, '--restore-cursors', AppDir, SW_HIDE, ewWaitUntilTerminated, ResultCode);
    end;
  end;
  WaitAndStopProcesses(AppDir, '{#AppExe}');
  if RegDeleteValue(HKEY_CURRENT_USER, RunKey, 'SkylineShell') then Log('Autostart removed');
end;

{ MacBar, the app's former name: quit it cleanly (it hands back the taskbar, tray icons and cursors and keeps its settings
  for Skyline Shell to copy), stop what is left, and drop its autostart entry; its folder goes in [InstallDelete]. }
procedure StopLegacyMacBar;
var
  Dir: string;
  ResultCode: Integer;
begin
  Dir := ExpandConstant('{localappdata}\Programs\MacBar');
  if FileExists(Dir + '\MacBar.exe') then
  begin
    Log('Quitting MacBar (former name): ' + Dir + '\MacBar.exe --quit');
    Exec(Dir + '\MacBar.exe', '--quit', Dir, SW_HIDE, ewWaitUntilTerminated, ResultCode);
    WaitAndStopProcesses(Dir, 'MacBar.exe');
  end;
  if RegDeleteValue(HKEY_CURRENT_USER, RunKey, 'MacBar') then Log('MacBar autostart removed');
end;

{ Upgrade: close a running Skyline Shell (or MacBar) before files are replaced. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  StopLegacyMacBar;
  if FileExists(ExpandConstant('{app}\{#AppExe}')) then
    StopSkylineShell(ExpandConstant('{app}'));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    StopSkylineShell(ExpandConstant('{app}'));
end;

{ The restore-point note, on the welcome page and, prominently, on the last page. }
var
  FinishNote: TNewStaticText;

procedure InitializeWizard;
begin
  WizardForm.WelcomeLabel2.Caption := WizardForm.WelcomeLabel2.Caption + #13#10#13#10 + CustomMessage('RestoreNote');

  FinishNote := TNewStaticText.Create(WizardForm);
  FinishNote.Parent := WizardForm.FinishedPage;
  FinishNote.Left := WizardForm.FinishedLabel.Left;
  FinishNote.Width := WizardForm.FinishedLabel.Width;
  FinishNote.WordWrap := True;
  FinishNote.AutoSize := False;
  FinishNote.Height := ScaleY(96);
  FinishNote.Top := WizardForm.FinishedPage.Height - FinishNote.Height - ScaleY(8);
  FinishNote.Font.Style := [fsBold];
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpFinished then
    FinishNote.Caption := CustomMessage('RestoreNote') + #13#10 + CustomMessage('RestoreHow') + #13#10 +
      ExpandConstant('{app}\{#AppExe}');
end;
