namespace SupermercadoERP.Application.Auth;

public record LoginRequestDto(string Username, string Password);

public record LoginResponseDto(
    string Token,
    long UsuarioId,
    string Username,
    string Rol,
    DateTimeOffset ExpiraEn,
    bool DebeCambiarPassword = false
);

public record CambiarMiPasswordDto(
    string PasswordActual,
    string NuevaPassword
);

public record UsuarioAuthDto(
    long Id,
    string Username,
    string PasswordHash,
    string Rol,
    bool Activo,
    int IntentosFallidos = 0,
    DateTimeOffset? BloqueadoHasta = null,
    bool DebeCambiarPassword = false
);

public record UsuarioResumenDto(
    long Id,
    string Username,
    string Rol,
    bool Activo,
    bool TienePinSupervisor = false
);

public record CrearUsuarioDto(
    string Username,
    string Password,
    string Rol
);

public record ActualizarUsuarioDto(
    string Rol,
    bool Activo
);
