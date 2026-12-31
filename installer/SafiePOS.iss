#define MyAppName "SafiePOS"
#define MyAppVersion "1.2.0"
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
PrivilegesRequired=admin
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "desktopicon"; Description: "Crear acceso directo en el &Escritorio"; GroupDescription: "Accesos directos:"; Flags: checkedonce; Check: DebeInstalarDesktop
Name: "serverdesktop"; Description: "Instalar también el programa SafiePOS en esta PC Servidor (para administración o caja local)"; GroupDescription: "Opciones de Servidor:"; Flags: checkedonce; Check: EsInstalacionServidor
Name: "demodata"; Description: "Cargar datos de demostración (productos, stock y proveedores)"; GroupDescription: "Datos iniciales (solo Servidor):"; Flags: unchecked; Check: EsInstalacionServidor

[Files]
; --- Programa Desktop (siempre en modo Caja; opcional en modo Servidor) ---
Source: "..\publish\win-x64\desktop\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion; Check: DebeInstalarDesktop
Source: "..\publish\win-x64\desktop\*"; Excludes: "CrearAccesoDirecto.bat,*.pdb"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: DebeInstalarDesktop

; --- Componentes exclusivos de Servidor (API + PostgreSQL + Scripts de Servicios Windows) ---
Source: "..\publish\win-x64\api\*"; Excludes: "*.pdb,appsettings.Development.json,appsettings.Development.example.json"; DestDir: "{app}\api"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: EsInstalacionServidor
Source: "pgsql\*"; DestDir: "{app}\pgsql"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: EsInstalacionServidor
Source: "schema.sql"; DestDir: "{app}"; Flags: ignoreversion; Check: EsInstalacionServidor
Source: "seed_demo.sql"; DestDir: "{app}"; Flags: ignoreversion; Tasks: demodata; Check: EsInstalacionServidor
Source: "scripts\setup-server.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion; Check: EsInstalacionServidor
Source: "scripts\uninstall-server.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion; Check: EsInstalacionServidor
Source: "scripts\backup-server.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion; Check: EsInstalacionServidor
Source: "scripts\restore-server.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion; Check: EsInstalacionServidor

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"; Check: DebeInstalarDesktop
Name: "{group}\Datos de conexión para Cajas"; Filename: "{commonappdata}\SupermercadoERP\datos-conexion-cajas.txt"; Check: EsInstalacionServidor
Name: "{group}\Desinstalar {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"; Tasks: desktopicon; Check: DebeInstalarDesktop

[Run]
; Configurar servicios Windows (SafiePOS-PostgreSQL + SafiePOS-Api HTTPS) y Firewall en modo Servidor
Filename: "powershell.exe"; Parameters: "{code:GetServerSetupParams}"; StatusMsg: "Configurando servicios Windows de PostgreSQL (solo local) y API HTTPS..."; Flags: runhidden waituntilterminated; Check: EsInstalacionServidor
; Mostrar archivo con URL HTTPS y huella SHA-256 para configurar las Cajas
Filename: "notepad.exe"; Parameters: """{commonappdata}\SupermercadoERP\datos-conexion-cajas.txt"""; Description: "Ver datos de conexión HTTPS para instalar las PCs Caja"; Flags: nowait postinstall skipifsilent; Check: EsInstalacionServidor
; Iniciar app Desktop
Filename: "{app}\{#MyAppExeName}"; Description: "Iniciar {#MyAppName} ahora"; Flags: nowait postinstall skipifsilent; Check: DebeInstalarDesktop

[UninstallRun]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\scripts\uninstall-server.ps1"""; RunOnceId: "UninstallSafiePOSServices"; Flags: runhidden waituntilterminated; Check: FileExists(ExpandConstant('{app}\scripts\uninstall-server.ps1'))

[Code]
var
  RolPage: TInputOptionWizardPage;
  ServerNetPage: TInputQueryWizardPage;
  FiadoPolicyPage: TInputOptionWizardPage;
  CajaConnPage: TInputQueryWizardPage;
  TerminalPage: TInputQueryWizardPage;

function EsInstalacionServidor: Boolean;
begin
  Result := (RolPage <> nil) and (RolPage.SelectedValueIndex = 0);
end;

function EsInstalacionCaja: Boolean;
begin
  Result := (RolPage <> nil) and (RolPage.SelectedValueIndex = 1);
end;

function DebeInstalarDesktop: Boolean;
begin
  if EsInstalacionCaja then
    Result := True
  else
    Result := WizardIsTaskSelected('serverdesktop');
end;

function LeerJsonStringSimple(const Json, Key, Fallback: String): String;
var
  Token, Rest: String;
  P, Q: Integer;
begin
  Result := Fallback;
  Token := '"' + Key + '"';
  P := Pos(Token, Json);
  if P = 0 then Exit;
  Rest := Copy(Json, P + Length(Token), MaxInt);
  P := Pos(':', Rest);
  if P = 0 then Exit;
  Rest := Trim(Copy(Rest, P + 1, MaxInt));
  if (Length(Rest) > 0) and (Rest[1] = '"') then
  begin
    Rest := Copy(Rest, 2, MaxInt);
    Q := Pos('"', Rest);
    if Q > 0 then
      Result := Copy(Rest, 1, Q - 1);
  end
  else
  begin
    Q := 1;
    while (Q <= Length(Rest)) and (Rest[Q] <> ',') and (Rest[Q] <> '}') and (Rest[Q] <> #13) and (Rest[Q] <> #10) do
      Q := Q + 1;
    Result := Trim(Copy(Rest, 1, Q - 1));
  end;
end;

procedure CargarDefaultsDesdeInstalacionPrevia;
var
  TerminalPath, ServerJsonPath: String;
  ContenidoAnsi: AnsiString;
  Contenido: String;
begin
  // Si ya existe server.json en ProgramData, preseleccionamos Servidor para upgrades in-place
  ServerJsonPath := ExpandConstant('{commonappdata}\SupermercadoERP\server.json');
  if FileExists(ServerJsonPath) then
    RolPage.SelectedValueIndex := 0;

  // Si ya existe terminal.json, precargamos URL, huella, sucursal y caja para no pedirlos de nuevo
  TerminalPath := ExpandConstant('{userappdata}\SupermercadoERP\terminal.json');
  if FileExists(TerminalPath) and LoadStringFromFile(TerminalPath, ContenidoAnsi) then
  begin
    Contenido := String(ContenidoAnsi);
    TerminalPage.Values[0] := LeerJsonStringSimple(Contenido, 'SucursalId', '1');
    TerminalPage.Values[1] := LeerJsonStringSimple(Contenido, 'NumeroCaja', '1');
    TerminalPage.Values[2] := LeerJsonStringSimple(Contenido, 'Nombre', 'Caja 1');
    CajaConnPage.Values[0] := LeerJsonStringSimple(Contenido, 'ApiUrl', 'https://192.168.1.10:5443');
    CajaConnPage.Values[1] := LeerJsonStringSimple(Contenido, 'ServerCertThumbprint', '');
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  BackupScript, PsCmd: String;
begin
  Result := '';

  // Actualización in-place segura en PC Servidor:
  // 1) Respalda la BD antes de tocar binarios (best-effort si backup-server.ps1 existe y PG está activo).
  // 2) Detiene los servicios Windows SafiePOS-Api y SafiePOS-PostgreSQL ANTES de copiar los .exe nuevos.
  // setup-server.ps1 volverá a iniciarlos al finalizar y aplicará automáticamente las migraciones SQL nuevas.
  if EsInstalacionServidor then
  begin
    BackupScript := ExpandConstant('{app}\scripts\backup-server.ps1');
    if FileExists(BackupScript) then
    begin
      Exec('powershell.exe',
           '-NoProfile -ExecutionPolicy Bypass -File "' + BackupScript + '"',
           '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    end;

    PsCmd :=
      '-NoProfile -ExecutionPolicy Bypass -Command "' +
      'foreach ($s in @(''SafiePOS-Api'',''SafiePOS-PostgreSQL'')) { ' +
      '  $svc = Get-Service -Name $s -ErrorAction SilentlyContinue; ' +
      '  if ($svc -and $svc.Status -ne ''Stopped'') { ' +
      '    Stop-Service -Name $s -Force -ErrorAction SilentlyContinue; ' +
      '    $svc.WaitForStatus(''Stopped'', [TimeSpan]::FromSeconds(25)); ' +
      '  } ' +
      '}"';

    Exec('powershell.exe', PsCmd, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;

procedure InitializeWizard;
begin
  // 1. Preguntar rol de esta PC: Servidor o Caja
  RolPage := CreateInputOptionPage(
    wpWelcome,
    'Tipo de instalación de SafiePOS',
    'Elegí el rol de esta PC dentro del supermercado',
    'Usá "Servidor" en UNA sola PC central (aloja PostgreSQL y la API como servicios de Windows). ' +
    'Usá "Caja" en cada PC de mostrador para conectarse al Servidor por red local HTTPS.',
    True, False
  );
  RolPage.Add('Servidor — PC principal (PostgreSQL local + API HTTPS como servicios de Windows)');
  RolPage.Add('Caja — Terminal de mostrador (solo el programa, conectado al Servidor por HTTPS)');
  RolPage.SelectedValueIndex := 1;

  // 2. Puerto HTTPS (solo si es Servidor)
  ServerNetPage := CreateInputQueryPage(
    wpSelectTasks,
    'Configuración del Servidor',
    'Puertos locales de servicios de Windows',
    'La API se expondrá por HTTPS en la red local. PostgreSQL quedará accesible únicamente en 127.0.0.1 (no expuesto a la red).'
  );
  ServerNetPage.Add('Puerto HTTPS de la API (red local):', False);
  ServerNetPage.Add('Puerto interno de PostgreSQL (solo localhost):', False);
  ServerNetPage.Values[0] := '5443';
  ServerNetPage.Values[1] := '5433';

  // 2.1 Política de anulación de ventas fiadas pagadas en parte (solo Servidor)
  FiadoPolicyPage := CreateInputOptionPage(
    ServerNetPage.ID,
    'Anulación de ventas fiadas pagadas en parte',
    'Elegí cómo resolver lo ya abonado cuando se anula una venta en Cuenta Corriente',
    'Podés cambiar esta regla más adelante desde Configuración → Operación de Piso (solo ADMIN).',
    True, False
  );
  FiadoPolicyPage.Add('Elegir al anular (Recomendado) — El supervisor decide entre saldo a favor o efectivo');
  FiadoPolicyPage.Add('Saldo a favor en Cuenta Corriente — Lo pagado queda como crédito del cliente');
  FiadoPolicyPage.Add('Devolver en efectivo — Cancela la deuda restante y registra egreso en la caja abierta');
  FiadoPolicyPage.Add('Solo desde Devoluciones — Bloquea anulación directa y redirige a Devoluciones');
  FiadoPolicyPage.SelectedValueIndex := 0;

  // 3. Dirección del Servidor (solo si es Caja)
  CajaConnPage := CreateInputQueryPage(
    wpSelectTasks,
    'Conexión al Servidor',
    'Dirección HTTPS del Servidor SafiePOS en la red local',
    'Ingresá la URL HTTPS y la huella TLS SHA-256 que generó el instalador del Servidor ' +
    '(archivo C:\ProgramData\SupermercadoERP\datos-conexion-cajas.txt).'
  );
  CajaConnPage.Add('URL del Servidor (ej. https://192.168.1.10:5443):', False);
  CajaConnPage.Add('Huella TLS SHA-256 del Servidor (opcional si instalaste server.cer):', False);
  CajaConnPage.Values[0] := 'https://192.168.1.10:5443';
  CajaConnPage.Values[1] := '';

  // 4. Identificación de terminal (siempre en Caja; en Servidor solo si instala Desktop)
  TerminalPage := CreateInputQueryPage(
    CajaConnPage.ID,
    'Configuración de Terminal',
    'Identificación de esta PC de mostrador',
    'Cada PC debe tener un Número de Caja único dentro de la sucursal.'
  );
  TerminalPage.Add('Sucursal ID:', False);
  TerminalPage.Add('Número de Caja (1, 2, 3... único por PC):', False);
  TerminalPage.Add('Nombre visible (ej. Caja 2):', False);
  TerminalPage.Values[0] := '1';
  TerminalPage.Values[1] := '1';
  TerminalPage.Values[2] := 'Caja 1';

  CargarDefaultsDesdeInstalacionPrevia;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if PageID = ServerNetPage.ID then
    Result := not EsInstalacionServidor
  else if PageID = FiadoPolicyPage.ID then
    Result := not EsInstalacionServidor
  else if PageID = CajaConnPage.ID then
    Result := not EsInstalacionCaja
  else if PageID = TerminalPage.ID then
    Result := not DebeInstalarDesktop;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  SucursalId, NumeroCaja, HttpsPort, PgPort: Integer;
  Url: String;
begin
  Result := True;

  if CurPageID = ServerNetPage.ID then
  begin
    HttpsPort := StrToIntDef(Trim(ServerNetPage.Values[0]), 0);
    PgPort := StrToIntDef(Trim(ServerNetPage.Values[1]), 0);
    if (HttpsPort <= 0) or (HttpsPort > 65535) then
    begin
      MsgBox('Ingresá un puerto HTTPS válido (1..65535).', mbError, MB_OK);
      Result := False;
      Exit;
    end;
    if (PgPort <= 0) or (PgPort > 65535) or (PgPort = HttpsPort) then
    begin
      MsgBox('Ingresá un puerto de PostgreSQL válido (1..65535) distinto al puerto HTTPS.', mbError, MB_OK);
      Result := False;
      Exit;
    end;
  end
  else if CurPageID = CajaConnPage.ID then
  begin
    Url := Lowercase(Trim(CajaConnPage.Values[0]));
    if (Pos('https://', Url) <> 1) then
    begin
      MsgBox('La dirección del Servidor debe comenzar con https:// (ej. https://192.168.1.10:5443).', mbError, MB_OK);
      Result := False;
      Exit;
    end;
  end
  else if CurPageID = TerminalPage.ID then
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

function ObtenerPoliticaFiadoSeleccionada: String;
begin
  case FiadoPolicyPage.SelectedValueIndex of
    1: Result := 'SALDO_A_FAVOR';
    2: Result := 'DEVOLVER_EFECTIVO';
    3: Result := 'SOLO_DEVOLUCIONES';
  else
    Result := 'ELEGIBLE';
  end;
end;

function GetServerSetupParams(Param: String): String;
var
  HttpsPort, PgPort, SucursalId, NumeroCaja: Integer;
  Nombre, Extra: String;
begin
  HttpsPort := StrToIntDef(Trim(ServerNetPage.Values[0]), 5443);
  PgPort := StrToIntDef(Trim(ServerNetPage.Values[1]), 5433);
  Extra := '';

  if WizardIsTaskSelected('demodata') then
    Extra := Extra + ' -LoadDemoData';

  if DebeInstalarDesktop then
  begin
    SucursalId := StrToIntDef(Trim(TerminalPage.Values[0]), 1);
    NumeroCaja := StrToIntDef(Trim(TerminalPage.Values[1]), 1);
    Nombre := Trim(TerminalPage.Values[2]);
    if Nombre = '' then
      Nombre := 'Caja ' + IntToStr(NumeroCaja);
    StringChangeEx(Nombre, '"', '', True);
    Extra := Extra +
      ' -ConfigureLocalTerminal' +
      ' -LocalSucursalId ' + IntToStr(SucursalId) +
      ' -LocalNumeroCaja ' + IntToStr(NumeroCaja) +
      ' -LocalTerminalNombre "' + Nombre + '"';
  end;

  Result :=
    '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\scripts\setup-server.ps1') + '"' +
    ' -InstallDir "' + ExpandConstant('{app}') + '"' +
    ' -HttpsPort ' + IntToStr(HttpsPort) +
    ' -PgPort ' + IntToStr(PgPort) +
    ' -PoliticaAnulacionFiadoPagado "' + ObtenerPoliticaFiadoSeleccionada + '"' +
    Extra;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ConfigDir, ConfigFile, JsonContent, MergePs: String;
  SucursalId, NumeroCaja, ResultCode: Integer;
  Nombre, ApiUrl, Thumb: String;
begin
  // En modo Caja escribimos/actualizamos terminal.json apuntando por HTTPS al Servidor (nunca ipc://local).
  // Si ya existía terminal.json (actualización in-place), preservamos impresora, balanza y MP QR locales.
  // En modo Servidor con Desktop, setup-server.ps1 escribe terminal.json con https://127.0.0.1:<puerto> y la huella generada.
  if (CurStep = ssPostInstall) and EsInstalacionCaja then
  begin
    SucursalId := StrToIntDef(Trim(TerminalPage.Values[0]), 1);
    NumeroCaja := StrToIntDef(Trim(TerminalPage.Values[1]), 1);
    Nombre := Trim(TerminalPage.Values[2]);
    if Nombre = '' then
      Nombre := 'Caja ' + IntToStr(NumeroCaja);

    ApiUrl := Trim(CajaConnPage.Values[0]);
    Thumb := Trim(CajaConnPage.Values[1]);

    ConfigDir := ExpandConstant('{userappdata}\SupermercadoERP');
    ForceDirectories(ConfigDir);
    ConfigFile := ConfigDir + '\terminal.json';

    if FileExists(ConfigFile) then
    begin
      StringChangeEx(Nombre, '''', '''''', True);
      StringChangeEx(ApiUrl, '''', '''''', True);
      StringChangeEx(Thumb, '''', '''''', True);
      MergePs :=
        '-NoProfile -ExecutionPolicy Bypass -Command "' +
        '$p = ''' + ConfigFile + '''; ' +
        '$o = Get-Content -Raw -Path $p | ConvertFrom-Json; ' +
        '$o | Add-Member -NotePropertyName SucursalId -NotePropertyValue ' + IntToStr(SucursalId) + ' -Force; ' +
        '$o | Add-Member -NotePropertyName NumeroCaja -NotePropertyValue ' + IntToStr(NumeroCaja) + ' -Force; ' +
        '$o | Add-Member -NotePropertyName Nombre -NotePropertyValue ''' + Nombre + ''' -Force; ' +
        '$o | Add-Member -NotePropertyName ApiUrl -NotePropertyValue ''' + ApiUrl + ''' -Force; ' +
        '$o | Add-Member -NotePropertyName ServerCertThumbprint -NotePropertyValue ''' + Thumb + ''' -Force; ' +
        '$enc = New-Object System.Text.UTF8Encoding($false); ' +
        '[System.IO.File]::WriteAllText($p, ($o | ConvertTo-Json -Depth 5), $enc)"';
      if Exec('powershell.exe', MergePs, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0) then
        Exit;
    end;

    StringChangeEx(Nombre, '"', '\"', True);
    StringChangeEx(ApiUrl, '"', '\"', True);
    StringChangeEx(Thumb, '"', '\"', True);

    JsonContent :=
      '{' + #13#10 +
      '  "SucursalId": ' + IntToStr(SucursalId) + ',' + #13#10 +
      '  "NumeroCaja": ' + IntToStr(NumeroCaja) + ',' + #13#10 +
      '  "Nombre": "' + Nombre + '",' + #13#10 +
      '  "ApiUrl": "' + ApiUrl + '",' + #13#10 +
      '  "ServerCertThumbprint": "' + Thumb + '"' + #13#10 +
      '}' + #13#10;

    SaveStringToFile(ConfigFile, JsonContent, False);
  end;
end;
