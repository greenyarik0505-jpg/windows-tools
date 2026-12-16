#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif

#ifndef Arch
  #define Arch "win-x64"
#endif

#ifndef PublishDir
  #define PublishDir "..\publish\win-x64"
#endif

#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

#if Arch == "win-arm64"
  #define InnoArch "arm64"
#else
  #define InnoArch "x64"
#endif

[Setup]
AppId={{D6E9C75E-6D4B-4F0F-9D08-6E5F7B7C2A10}
AppName=WindowsTools
AppVersion={#AppVersion}
AppVerName=WindowsTools {#AppVersion}
AppPublisher=WindowsTools
AppPublisherURL=https://github.com/greenyarik0505-jpg/windows-tools
AppSupportURL=https://github.com/greenyarik0505-jpg/windows-tools/issues
AppUpdatesURL=https://github.com/greenyarik0505-jpg/windows-tools/releases
LicenseFile=..\LICENSE
DefaultDirName={localappdata}\Programs\WindowsTools
DefaultGroupName=WindowsTools
DisableProgramGroupPage=yes
UsePreviousTasks=no
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=
ArchitecturesAllowed={#InnoArch}
ArchitecturesInstallIn64BitMode={#InnoArch}
OutputDir={#OutputDir}
OutputBaseFilename=WindowsTools-v{#AppVersion}-{#Arch}-setup
SetupIconFile=..\src\WindowsTools.App\Assets\WindowsTools.ico
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
UninstallDisplayIcon={app}\WindowsTools.App.exe
UninstallDisplayName=WindowsTools

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "uk"; MessagesFile: "compiler:Languages\Ukrainian.isl"

[CustomMessages]
en.CreateDesktopShortcut=Create a desktop shortcut
uk.CreateDesktopShortcut=Створити ярлик на робочому столі
en.DeleteUserDataPrompt=Do you want to delete your WindowsTools settings and logs as well?%n%nClick Yes to delete everything, or No to keep your settings.
uk.DeleteUserDataPrompt=Видалити також ваші налаштування та логи WindowsTools?%n%nНатисніть «Так», щоб стерти все, або «Ні», щоб зберегти налаштування.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopShortcut}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\WindowsTools"; Filename: "{app}\WindowsTools.App.exe"
Name: "{userdesktop}\WindowsTools"; Filename: "{app}\WindowsTools.App.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\WindowsTools.App.exe"; Description: "{cm:LaunchProgram,WindowsTools}"; Flags: nowait postinstall skipifsilent

[Code]
procedure StopRunningApp();
var
  ResultCode: Integer;
begin
  Exec('taskkill.exe', '/IM WindowsTools.App.exe /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(300);
end;

function InitializeSetup(): Boolean;
begin
  StopRunningApp();
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DeleteData: Boolean;
begin
  if CurUninstallStep = usUninstall then
  begin
    StopRunningApp();
  end
  else if CurUninstallStep = usPostUninstall then
  begin
    DeleteData := ExpandConstant('{param:DELETEUSERDATA|0}') = '1';
    if (not DeleteData) and (not UninstallSilent()) then
    begin
      DeleteData := MsgBox(ExpandConstant('{cm:DeleteUserDataPrompt}'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
    end;

    if DeleteData then
    begin
      DelTree(ExpandConstant('{userappdata}\WindowsTools'), True, True, True);
      DelTree(ExpandConstant('{localappdata}\WindowsTools'), True, True, True);
    end;
  end;
end;
