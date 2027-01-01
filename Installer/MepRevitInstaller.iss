#define MyAppName "MEP AUTO BIM for Autodesk Revit (2020-2027)"
#define MyAppVersion "3.6.1"
#define MyAppPublisher "Eng. Ahmed Reda"
#define MyManifestUrl ""

[Setup]
AppId={{D12E4F80-8B3C-4E19-A401-202700001001}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DefaultDirName={commonappdata}\Autodesk\Revit\Addins
PrivilegesRequired=admin
DisableDirPage=yes
DisableProgramGroupPage=yes
CloseApplications=yes
CloseApplicationsFilter=*.dll
OutputDir=.\Output
OutputBaseFilename=MepAutoBim_Revit_Setup_v{#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Dirs]
; Grant write permission ONCE during initial install so background silent auto-updates swap DLLs with ZERO UAC!
Name: "{commonappdata}\Autodesk\Revit\Addins\2020\MepAutoBim"; Permissions: users-modify; Check: IsRevitInstalled('2020')
Name: "{commonappdata}\Autodesk\Revit\Addins\2021\MepAutoBim"; Permissions: users-modify; Check: IsRevitInstalled('2021')
Name: "{commonappdata}\Autodesk\Revit\Addins\2022\MepAutoBim"; Permissions: users-modify; Check: IsRevitInstalled('2022')
Name: "{commonappdata}\Autodesk\Revit\Addins\2023\MepAutoBim"; Permissions: users-modify; Check: IsRevitInstalled('2023')
Name: "{commonappdata}\Autodesk\Revit\Addins\2024\MepAutoBim"; Permissions: users-modify; Check: IsRevitInstalled('2024')
Name: "{commonappdata}\Autodesk\Revit\Addins\2025\MepAutoBim"; Permissions: users-modify; Check: IsRevitInstalled('2025')
Name: "{commonappdata}\Autodesk\Revit\Addins\2026\MepAutoBim"; Permissions: users-modify; Check: IsRevitInstalled('2026')
Name: "{commonappdata}\Autodesk\Revit\Addins\2027\MepAutoBim"; Permissions: users-modify; Check: IsRevitInstalled('2027')
Name: "{commonappdata}\Autodesk\Revit\Addins\MepAutoBim_Updater"; Permissions: users-modify

[Files]
Source: "Stage\Revit2020\*"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2020"; Flags: ignoreversion recursesubdirs createallsubdirs; Permissions: users-modify; Check: IsRevitInstalled('2020')
Source: "Stage\Revit2021\*"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2021"; Flags: ignoreversion recursesubdirs createallsubdirs; Permissions: users-modify; Check: IsRevitInstalled('2021')
Source: "Stage\Revit2022\*"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2022"; Flags: ignoreversion recursesubdirs createallsubdirs; Permissions: users-modify; Check: IsRevitInstalled('2022')
Source: "Stage\Revit2023\*"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2023"; Flags: ignoreversion recursesubdirs createallsubdirs; Permissions: users-modify; Check: IsRevitInstalled('2023')
Source: "Stage\Revit2024\*"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2024"; Flags: ignoreversion recursesubdirs createallsubdirs; Permissions: users-modify; Check: IsRevitInstalled('2024')
Source: "Stage\Revit2025\*"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2025"; Flags: ignoreversion recursesubdirs createallsubdirs; Permissions: users-modify; Check: IsRevitInstalled('2025')
Source: "Stage\Revit2026\*"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2026"; Flags: ignoreversion recursesubdirs createallsubdirs; Permissions: users-modify; Check: IsRevitInstalled('2026')
Source: "Stage\Revit2027\*"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2027"; Flags: ignoreversion recursesubdirs createallsubdirs; Permissions: users-modify; Check: IsRevitInstalled('2027')
Source: "MepRevitAutoUpdateAgent.ps1"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\MepAutoBim_Updater"; Flags: ignoreversion; Permissions: users-modify

[Code]
function IsRevitInstalled(Year: string): Boolean;
begin
  Result :=
    DirExists(ExpandConstant('{commonpf}\Autodesk\Revit ' + Year)) or
    DirExists(ExpandConstant('{commonappdata}\Autodesk\Revit\Addins\' + Year));
end;

procedure SetupAlwaysOnRevitUpdaterTask(IsInstall: Boolean);
var
  UpdDir, CfgPath, AgentPs1, VbsPath, RegPs1, CfgJson, VbsBody, RegBody: string;
  EscManifest, EscAddins, Q: string;
  ResultCode: Integer;
begin
  UpdDir := ExpandConstant('{commonappdata}\Autodesk\Revit\Addins\MepAutoBim_Updater');
  if not IsInstall then
  begin
    Exec('schtasks.exe', '/Delete /TN "MepAutoBimRevit_AlwaysOnUpdater" /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Exit;
  end;

  ForceDirectories(UpdDir);
  Q := Chr(34);
  CfgPath  := UpdDir + '\updater_config.json';
  AgentPs1 := UpdDir + '\MepRevitAutoUpdateAgent.ps1';
  VbsPath  := UpdDir + '\RunAgentHidden.vbs';
  RegPs1   := UpdDir + '\RegisterAgentTask.ps1';

  EscManifest := ExpandConstant('{#MyManifestUrl}');
  StringChangeEx(EscManifest, '\', '\\', True);
  EscAddins := ExpandConstant('{commonappdata}\Autodesk\Revit\Addins');
  StringChangeEx(EscAddins, '\', '\\', True);

  CfgJson := '{' + #13#10 +
    '  ' + Q + 'manifestUrl' + Q + ': ' + Q + EscManifest + Q + ',' + #13#10 +
    '  ' + Q + 'installedVersion' + Q + ': ' + Q + '{#MyAppVersion}' + Q + ',' + #13#10 +
    '  ' + Q + 'addinsRoot' + Q + ': ' + Q + EscAddins + Q + #13#10 +
    '}' + #13#10;
  SaveStringToFile(CfgPath, CfgJson, False);

  VbsBody := 'Set sh = CreateObject(' + Q + 'WScript.Shell' + Q + ')' + #13#10 +
    'sh.Run ' + Q + 'powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File ' + Q + Q + AgentPs1 + Q + Q + Q + ', 0, False' + #13#10;
  SaveStringToFile(VbsPath, VbsBody, False);

  RegBody := '$ErrorActionPreference = ''SilentlyContinue''' + #13#10 +
    '$tn = ''MepAutoBimRevit_AlwaysOnUpdater''' + #13#10 +
    '$vbs = ''' + VbsPath + '''' + #13#10 +
    'try {' + #13#10 +
    '  $act = New-ScheduledTaskAction -Execute ''wscript.exe'' -Argument ' + Q + '//B //Nologo `' + Q + '$vbs`' + Q + Q + #13#10 +
    '  $t1 = New-ScheduledTaskTrigger -AtLogOn' + #13#10 +
    '  $t2 = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 5) -RepetitionDuration (New-TimeSpan -Days 3650)' + #13#10 +
    '  $set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 4)' + #13#10 +
    '  $pr = New-ScheduledTaskPrincipal -GroupId ''BUILTIN\Users'' -RunLevel Limited' + #13#10 +
    '  Register-ScheduledTask -TaskName $tn -Action $act -Trigger @($t1,$t2) -Settings $set -Principal $pr -Force | Out-Null' + #13#10 +
    '} catch {' + #13#10 +
    '  & schtasks.exe /Create /F /SC MINUTE /MO 5 /TN $tn /TR ' + Q + 'wscript.exe //B //Nologo `' + Q + '$vbs`' + Q + Q + ' | Out-Null' + #13#10 +
    '}' + #13#10;
  SaveStringToFile(RegPs1, RegBody, False);

  Exec('powershell.exe', '-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File ' + Q + RegPs1 + Q, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    SetupAlwaysOnRevitUpdaterTask(True);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    SetupAlwaysOnRevitUpdaterTask(False);
end;
