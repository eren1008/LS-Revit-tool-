#define MyAppName "MEP AUTO BIM for Autodesk Revit (2020-2027)"
#define MyAppVersion "1.4.0"
#define MyAppPublisher "Eng. Ahmed Reda"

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

[Files]
Source: "Stage\Revit2020\*"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2020"; Flags: ignoreversion recursesubdirs createallsubdirs; Permissions: users-modify; Check: IsRevitInstalled('2020')
Source: "Stage\Revit2021\*"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2021"; Flags: ignoreversion recursesubdirs createallsubdirs; Permissions: users-modify; Check: IsRevitInstalled('2021')
Source: "Stage\Revit2022\*"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2022"; Flags: ignoreversion recursesubdirs createallsubdirs; Permissions: users-modify; Check: IsRevitInstalled('2022')
Source: "Stage\Revit2023\*"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2023"; Flags: ignoreversion recursesubdirs createallsubdirs; Permissions: users-modify; Check: IsRevitInstalled('2023')
Source: "Stage\Revit2024\*"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2024"; Flags: ignoreversion recursesubdirs createallsubdirs; Permissions: users-modify; Check: IsRevitInstalled('2024')
Source: "Stage\Revit2025\*"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2025"; Flags: ignoreversion recursesubdirs createallsubdirs; Permissions: users-modify; Check: IsRevitInstalled('2025')
Source: "Stage\Revit2026\*"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2026"; Flags: ignoreversion recursesubdirs createallsubdirs; Permissions: users-modify; Check: IsRevitInstalled('2026')
Source: "Stage\Revit2027\*"; DestDir: "{commonappdata}\Autodesk\Revit\Addins\2027"; Flags: ignoreversion recursesubdirs createallsubdirs; Permissions: users-modify; Check: IsRevitInstalled('2027')

[Code]
function IsRevitInstalled(Year: string): Boolean;
begin
  Result :=
    DirExists(ExpandConstant('{commonpf}\Autodesk\Revit ' + Year)) or
    DirExists(ExpandConstant('{commonappdata}\Autodesk\Revit\Addins\' + Year));
end;
