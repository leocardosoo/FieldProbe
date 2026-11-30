; Instalador do FieldProbe (Inno Setup 6 · https://jrsoftware.org/isinfo.php)
; Compile depois de rodar build\publish.ps1:
;     iscc build\installer.iss /DAppVersion=1.0.0

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

#define AppName "FieldProbe"
#define AppExe "FieldProbe.exe"
#define AppPublisher "Leonardo Cardoso"

[Setup]
AppId={{6E4C3B8A-2F1D-4E7B-9A61-3C2D5F8B1A90}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=..\artifacts\installer
OutputBaseFilename=FieldProbe-Setup-{#AppVersion}
SetupIconFile=..\src\FieldProbe.App\Assets\fieldprobe.ico
UninstallDisplayIcon={app}\{#AppExe}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
ChangesAssociations=yes
; LicenseFile=..\docs\EULA.txt   ; habilite quando tiver o contrato de licença (EULA)

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
brazilianportuguese.AssocFpx=Associar arquivos de projeto .fpx ao FieldProbe
brazilianportuguese.FilesGroup=Arquivos:
brazilianportuguese.ProjectFileType=Projeto FieldProbe
english.AssocFpx=Associate .fpx project files with FieldProbe
english.FilesGroup=Files:
english.ProjectFileType=FieldProbe project

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "fpxassoc"; Description: "{cm:AssocFpx}"; GroupDescription: "{cm:FilesGroup}"

[Files]
Source: "..\artifacts\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
Root: HKA; Subkey: "Software\Classes\.fpx"; ValueType: string; ValueName: ""; ValueData: "FieldProbe.Project"; Flags: uninsdeletevalue; Tasks: fpxassoc
Root: HKA; Subkey: "Software\Classes\FieldProbe.Project"; ValueType: string; ValueName: ""; ValueData: "{cm:ProjectFileType}"; Flags: uninsdeletekey; Tasks: fpxassoc
Root: HKA; Subkey: "Software\Classes\FieldProbe.Project\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExe},0"; Tasks: fpxassoc
Root: HKA; Subkey: "Software\Classes\FieldProbe.Project\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: fpxassoc

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
// O idioma escolhido no instalador vira o idioma inicial do app
// (%LocalAppData%\FieldProbe\language.json). Não sobrescreve uma escolha já feita no app.
procedure CurStepChanged(CurStep: TSetupStep);
var
  Dir, FileName, Language: String;
begin
  if CurStep <> ssPostInstall then Exit;
  Dir := ExpandConstant('{localappdata}\FieldProbe');
  FileName := Dir + '\language.json';
  if FileExists(FileName) then Exit;
  if ActiveLanguage = 'english' then Language := 'English' else Language := 'Portuguese';
  ForceDirectories(Dir);
  SaveStringToFile(FileName, '{"Language":"' + Language + '"}', False);
end;
