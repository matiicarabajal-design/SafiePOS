using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace SupermercadoERP.Api.Services;

public class SupervisorTokenService
{
    private record TokenInfo(long CajeroId, long SupervisorId, string SupervisorUser, DateTime ExpiraUtc);
    private readonly ConcurrentDictionary<string, TokenInfo> _tokens = new();

    public string Emitir(long cajeroId, long supervisorId, string supervisorUser)
    {
        LimpiarExpirados();
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        _tokens[token] = new TokenInfo(cajeroId, supervisorId, supervisorUser, DateTime.UtcNow.AddMinutes(2));
        return token;
    }

    public bool ValidarYConsumir(string? token, long cajeroId, out string? supervisorUser)
    {
        supervisorUser = null;
        if (string.IsNullOrWhiteSpace(token)) return false;
        if (!_tokens.TryRemove(token.Trim(), out var info)) return false;
        if (info.ExpiraUtc < DateTime.UtcNow) return false;
        if (info.CajeroId != cajeroId) return false;
        supervisorUser = info.SupervisorUser;
        return true;
    }

    private void LimpiarExpirados()
    {
        var ahora = DateTime.UtcNow;
        foreach (var kv in _tokens)
        {
            if (kv.Value.ExpiraUtc < ahora)
                _tokens.TryRemove(kv.Key, out _);
        }
    }
}
