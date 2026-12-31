using System.Net;
using System.Security.Authentication;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using System.IO;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using SupermercadoERP.Api.Hosting;
using SupermercadoERP.Api.Middleware;
using SupermercadoERP.Application.Auditoria;
using SupermercadoERP.Application.Auth;
using SupermercadoERP.Application.Bultos;
using SupermercadoERP.Application.Cajas;
using SupermercadoERP.Application.Categorias;
using SupermercadoERP.Application.Clientes;
using SupermercadoERP.Application.Compras;
using SupermercadoERP.Application.Configuracion;
using SupermercadoERP.Application.Dashboard;
using SupermercadoERP.Application.Fiscal;
using SupermercadoERP.Application.Gastos;
using SupermercadoERP.Application.Inventario;
using SupermercadoERP.Application.Lotes;
using SupermercadoERP.Application.Mantenimiento;
using SupermercadoERP.Application.Productos;
using SupermercadoERP.Application.Promociones;
using SupermercadoERP.Application.Proveedores;
using SupermercadoERP.Application.Recepcion;
using SupermercadoERP.Application.Reportes;
using SupermercadoERP.Application.Seguridad;
using SupermercadoERP.Application.Stock;
using SupermercadoERP.Application.Tarjetas;
using SupermercadoERP.Application.Ventas;
using SupermercadoERP.Infrastructure.Repositories;

var esWindowsService = OperatingSystem.IsWindows() && WindowsServiceLifetime.DebeUsarServicioWindows(args);
ServerPaths.Initialize(esWindowsService);

var builderOptions = new WebApplicationOptions
{
    Args = args,
    ContentRootPath = esWindowsService ? AppContext.BaseDirectory : null
};
var builder = WebApplication.CreateBuilder(builderOptions);

if (esWindowsService && OperatingSystem.IsWindows())
{
    builder.Services.AddSingleton<IHostLifetime, WindowsServiceLifetime>();
}

// 1. Configuración persistente del servidor (%ProgramData%\SupermercadoERP\server.json en servicio Windows,
//    o ~/.config/SupermercadoERP/server.json / %APPDATA%\SupermercadoERP\server.json en modo usuario)
var userConfigDir = ServerPaths.ConfigDir;
var userServerConfig = ServerPaths.ServerConfigFile;
builder.Configuration.AddJsonFile(userServerConfig, optional: true, reloadOnChange: false);

// 2. Transporte IPC (Unix Domain Socket / Named Pipe) o Servidor LAN HTTPS
var ipcMode = Environment.GetEnvironmentVariable("SUPERMERCADO_IPC");
var useIpc = string.Equals(ipcMode, "local", StringComparison.OrdinalIgnoreCase);
string? unixSocketPath = null;

var httpsPortRaw = Environment.GetEnvironmentVariable("SUPERMERCADO_HTTPS_PORT")
                   ?? builder.Configuration["Server:HttpsPort"];
var certPath = Environment.GetEnvironmentVariable("SUPERMERCADO_CERT_PATH")
               ?? builder.Configuration["Server:CertPath"];
var certPassword = Environment.GetEnvironmentVariable("SUPERMERCADO_CERT_PASSWORD")
                   ?? builder.Configuration["Server:CertPassword"];

if (useIpc)
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        if (OperatingSystem.IsWindows())
        {
            var pipeName = Environment.GetEnvironmentVariable("SUPERMERCADO_IPC_PATH")
                           ?? "supermercado-erp-local";
            options.ListenNamedPipe(pipeName);
        }
        else
        {
            var runtimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            var defaultSock = !string.IsNullOrWhiteSpace(runtimeDir) && Directory.Exists(runtimeDir)
                ? Path.Combine(runtimeDir, "supermercado-erp.sock")
                : Path.Combine(Path.GetTempPath(), $"supermercado-erp-{Environment.UserName}.sock");

            unixSocketPath = Environment.GetEnvironmentVariable("SUPERMERCADO_IPC_PATH") ?? defaultSock;

            if (File.Exists(unixSocketPath))
                File.Delete(unixSocketPath);

            options.ListenUnixSocket(unixSocketPath);
        }
    });
}
else if (int.TryParse(httpsPortRaw, out var httpsPort) && httpsPort is > 0 and <= 65535)
{
    if (string.IsNullOrWhiteSpace(certPath) || !File.Exists(certPath))
        throw new InvalidOperationException(
            $"Modo servidor HTTPS activo (puerto {httpsPort}), pero no se encontró el certificado en '{certPath}'.");

    builder.WebHost.ConfigureKestrel(options =>
    {
        options.ListenAnyIP(httpsPort, listenOpts =>
        {
            listenOpts.UseHttps(certPath, certPassword, httpsOpts =>
            {
                httpsOpts.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
            });
        });
    });
}

builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddHttpClient();

var dpKeysDir = ServerPaths.DataProtectionKeysDir;
Directory.CreateDirectory(dpKeysDir);
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(dpKeysDir))
    .SetApplicationName("SupermercadoERP");

builder.Services.AddSingleton<SupermercadoERP.Api.Services.SecretProtector>();
builder.Services.AddSingleton<SupermercadoERP.Api.Services.IAfipSoapTransport, SupermercadoERP.Api.Services.HttpAfipSoapTransport>();
builder.Services.AddScoped<SupermercadoERP.Api.Services.AfipService>();
builder.Services.AddScoped<SupermercadoERP.Api.Services.MercadoPagoService>();
builder.Services.AddScoped<SupermercadoERP.Api.Services.AuditoriaService>();
builder.Services.AddSingleton<SupermercadoERP.Api.Services.BackupService>();
builder.Services.AddSingleton<SupermercadoERP.Api.Services.SupervisorTokenService>();
builder.Services.AddHostedService<SupermercadoERP.Api.Services.BackupSchedulerService>();
builder.Services.AddScoped<SupermercadoERP.Api.Services.FiscalContingenciaService>();
builder.Services.AddHostedService<SupermercadoERP.Api.Services.FiscalContingenciaWorker>();
builder.Services.AddOpenApi();

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
                       ?? throw new InvalidOperationException($"No se encontró DefaultConnection. Revisá {userServerConfig} o appsettings.json.");

builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));

builder.Services.AddScoped<IProductoRepository>(_ => new ProductoRepository(connectionString));
builder.Services.AddScoped<ICategoriaRepository>(_ => new CategoriaRepository(connectionString));
builder.Services.AddScoped<IStockRepository>(_ => new StockRepository(connectionString));
builder.Services.AddScoped<IVentaRepository>(_ => new VentaRepository(connectionString));
builder.Services.AddScoped<IReporteRepository>(_ => new ReporteRepository(connectionString));
builder.Services.AddScoped<IProveedorRepository>(_ => new ProveedorRepository(connectionString));
builder.Services.AddScoped<ICompraRepository>(_ => new CompraRepository(connectionString));
builder.Services.AddScoped<ICajaRepository>(_ => new CajaRepository(connectionString));
builder.Services.AddScoped<IClienteRepository>(_ => new ClienteRepository(connectionString));
builder.Services.AddScoped<IAuthRepository>(_ => new AuthRepository(connectionString));
builder.Services.AddScoped<IBultoRepository, BultoRepository>();
builder.Services.AddScoped<ITarjetaRepository, TarjetaRepository>();
builder.Services.AddScoped<IPromocionRepository, PromocionRepository>();
builder.Services.AddScoped<ILoteRepository, LoteRepository>();
builder.Services.AddScoped<IRecepcionRepository, RecepcionRepository>();
builder.Services.AddScoped<IAuditoriaRepository, AuditoriaRepository>();
builder.Services.AddScoped<IDashboardRepository, DashboardRepository>();
builder.Services.AddScoped<ISeguridadRepository, SeguridadRepository>();
builder.Services.AddScoped<IFiscalRepository, FiscalRepository>();
builder.Services.AddScoped<ISistemaRepository, SistemaRepository>();
builder.Services.AddScoped<IConfiguracionOperativaRepository, ConfiguracionOperativaRepository>();
builder.Services.AddScoped<IInventarioRepository, InventarioRepository>();
builder.Services.AddScoped<IProveedorCuentaRepository, ProveedorCuentaRepository>();
builder.Services.AddScoped<ICodigoAlternativoRepository, CodigoAlternativoRepository>();
builder.Services.AddScoped<IGastoRepository, GastoRepository>();

var jwtKey = builder.Configuration["Jwt:Key"];
JwtConfigValidator.ValidarClave(jwtKey);
var jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? "SupermercadoERP";
var jwtAudience = builder.Configuration["Jwt:Audience"] ?? "SupermercadoERP.Clientes";

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtIssuer,
            ValidAudience = jwtAudience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey!))
        };
    });

var authRateLimit = int.TryParse(builder.Configuration["Security:AuthRateLimitPerMinute"], out var rl) && rl > 0 ? rl : 25;
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth-strict", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: ctx.Connection.RemoteIpAddress?.ToString() ?? "local",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = authRateLimit,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

builder.Services.AddAuthorization();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

if (!useIpc)
{
    app.UseHttpsRedirection();
}

app.Use(async (ctx, next) =>
{
    var reqId = ctx.Request.Headers["X-Request-Id"].FirstOrDefault() ?? Guid.NewGuid().ToString("N")[..12];
    ctx.Response.Headers["X-Request-Id"] = reqId;
    await next();
});

app.UseExceptionHandler();

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

await SupermercadoERP.Api.Migrations.DatabaseMigrator.RunAsync(connectionString);

// Aplicar política inicial elegida en el instalador (archivo one-shot generado por setup-server.ps1)
var pendingPolicyPath = Path.Combine(ServerPaths.ConfigDir, "pending-install-policy.txt");
if (File.Exists(pendingPolicyPath))
{
    try
    {
        var rawPolicy = (await File.ReadAllTextAsync(pendingPolicyPath)).Trim();
        var normalizada = PoliticasAnulacionFiado.Normalizar(rawPolicy);
        if (normalizada is not null)
        {
            await using var connPol = new NpgsqlConnection(connectionString);
            await connPol.OpenAsync();
            await using var cmdPol = new NpgsqlCommand("""
                INSERT INTO public.configuracion_operativa (id, politica_anulacion_fiado_pagado, actualizado_en)
                VALUES (1, @pol, NOW())
                ON CONFLICT (id) DO UPDATE SET
                    politica_anulacion_fiado_pagado = EXCLUDED.politica_anulacion_fiado_pagado,
                    actualizado_en = NOW();
                """, connPol);
            cmdPol.Parameters.AddWithValue("pol", normalizada);
            await cmdPol.ExecuteNonQueryAsync();
            Console.WriteLine($"[Instalador] Política de anulación de fiado aplicada: {normalizada}");
        }
        File.Delete(pendingPolicyPath);
    }
    catch (Exception exPol)
    {
        Console.WriteLine($"[Instalador] Aviso: no se pudo aplicar política inicial: {exPol.Message}");
    }
}

// Permisos 0600 en el socket Unix apenas arranque Kestrel y limpieza al cerrar
if (unixSocketPath is not null && !OperatingSystem.IsWindows())
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        try
        {
            if (!OperatingSystem.IsWindows() && File.Exists(unixSocketPath))
                File.SetUnixFileMode(unixSocketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch { }
    });

    app.Lifetime.ApplicationStopped.Register(() =>
    {
        try
        {
            if (File.Exists(unixSocketPath))
                File.Delete(unixSocketPath);
        }
        catch { }
    });
}

app.Run();
