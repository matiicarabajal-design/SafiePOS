#define MyAppName "SafiePOS"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "SafiePOS"
#define MyAppExeName "SupermercadoERP.Desktop.exe"

[Setup]
AppId={{8F4C2A1E-9B3D-4E7A-A123-5D8E9F0A1B2C}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=output
OutputBaseFilename=SafiePOS-Setup-{#MyAppVersion}
SetupIconFile=assets\safiepos-logo.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
WizardStyle=modern
WizardImageFile=assets\wizard-left.bmp
WizardSmallImageFile=assets\wizard-small.bmp
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "desktopicon"; Description: "Crear acceso directo en el &Escritorio"; GroupDescription: "Accesos directos:"; Flags: checkedonce
Name: "demodata"; Description: "Cargar datos de demostración (productos, stock y proveedores)"; GroupDescription: "Datos iniciales:"; Flags: unchecked

[Files]
Source: "..\publish\win-x64\desktop\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\publish\win-x64\desktop\*"; Excludes: "CrearAccesoDirecto.bat,*.pdb"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\publish\win-x64\api\*"; Excludes: "*.pdb,appsettings.Development.json"; DestDir: "{app}\api"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "pgsql\*"; DestDir: "{app}\pgsql"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "schema.sql"; DestDir: "{app}"; Flags: ignoreversion
Source: "seed_demo.sql"; DestDir: "{app}"; Flags: ignoreversion; Tasks: demodata

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"
Name: "{group}\Desinstalar {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Iniciar {#MyAppName} ahora"; Flags: nowait postinstall skipifsilent

[Code]
var
  TerminalPage: TInputQueryWizardPage;

procedure InitializeWizard;
begin
  TerminalPage := CreateInputQueryPage(
    wpSelectTasks,
    'Configuración de Terminal',
    'Identificación de esta PC de mostrador',
    'Completá los datos de esta caja. Se guardarán automáticamente para iniciar SafiePOS.'
  );

  TerminalPage.Add('Sucursal ID:', False);
  TerminalPage.Add('Número de Caja (1, 2, 3...):', False);
  TerminalPage.Add('Nombre visible (ej. Caja 1):', False);

  TerminalPage.Values[0] := '1';
  TerminalPage.Values[1] := '1';
  TerminalPage.Values[2] := 'Caja 1';
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  SucursalId, NumeroCaja: Integer;
begin
  Result := True;

  if CurPageID = TerminalPage.ID then
  begin
    SucursalId := StrToIntDef(Trim(TerminalPage.Values[0]), 0);
    NumeroCaja := StrToIntDef(Trim(TerminalPage.Values[1]), 0);

    if SucursalId <= 0 then
    begin
      MsgBox('Ingresá un Sucursal ID válido (número entero mayor a 0).', mbError, MB_OK);
      Result := False;
      Exit;
    end;

    if NumeroCaja <= 0 then
    begin
      MsgBox('Ingresá un Número de Caja válido (número entero mayor a 0).', mbError, MB_OK);
      Result := False;
      Exit;
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ConfigDir, ConfigFile, JsonContent: String;
  SucursalId, NumeroCaja: Integer;
  Nombre: String;
begin
  if CurStep = ssPostInstall then
  begin
    SucursalId := StrToIntDef(Trim(TerminalPage.Values[0]), 1);
    NumeroCaja := StrToIntDef(Trim(TerminalPage.Values[1]), 1);
    Nombre := Trim(TerminalPage.Values[2]);
    if Nombre = '' then
      Nombre := 'Caja ' + IntToStr(NumeroCaja);

    StringChangeEx(Nombre, '"', '\"', True);

    ConfigDir := ExpandConstant('{userappdata}\SupermercadoERP');
    ForceDirectories(ConfigDir);
    ConfigFile := ConfigDir + '\terminal.json';

    JsonContent :=
      '{' + #13#10 +
      '  "SucursalId": ' + IntToStr(SucursalId) + ',' + #13#10 +
      '  "NumeroCaja": ' + IntToStr(NumeroCaja) + ',' + #13#10 +
      '  "Nombre": "' + Nombre + '",' + #13#10 +
      '  "ApiUrl": "ipc://local"' + #13#10 +
      '}' + #13#10;

    SaveStringToFile(ConfigFile, JsonContent, False);
  end;
end;
