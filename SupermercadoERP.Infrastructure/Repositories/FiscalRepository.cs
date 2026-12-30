using Npgsql;
using NpgsqlTypes;
using SupermercadoERP.Application.Fiscal;

namespace SupermercadoERP.Infrastructure.Repositories;

public class FiscalRepository : IFiscalRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public FiscalRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task<ConfigFiscalRecordDto?> ObtenerConfigAsync()
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT razon_social, cuit, condicion_iva, punto_venta, ingresos_brutos,
                   inicio_actividades, domicilio_comercial, modo_afip, certificado_pfx_path,
                   (certificado_password IS NOT NULL AND certificado_password <> '')
            FROM public.configuracion_fiscal WHERE id = 1;
            """, conn);

        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;

        return new ConfigFiscalRecordDto(
            r.GetString(0),
            r.GetString(1),
            r.GetString(2),
            r.GetInt32(3),
            r.IsDBNull(4) ? null : r.GetString(4),
            r.IsDBNull(5) ? null : DateOnly.FromDateTime(r.GetDateTime(5)),
            r.IsDBNull(6) ? null : r.GetString(6),
            r.GetString(7),
            r.IsDBNull(8) ? null : r.GetString(8),
            r.GetBoolean(9)
        );
    }

    public async Task ActualizarConfigAsync(ActualizarConfigFiscalDto req)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            UPDATE public.configuracion_fiscal
            SET razon_social = @rs, cuit = @cuit, condicion_iva = @iva, punto_venta = @pv,
                ingresos_brutos = @iibb, inicio_actividades = @ini, domicilio_comercial = @dom,
                modo_afip = @modo, certificado_pfx_path = @pfx,
                certificado_password = CASE WHEN @pwd IS NOT NULL AND @pwd <> '' THEN @pwd ELSE certificado_password END,
                wsaa_token = NULL, wsaa_sign = NULL, wsaa_expira_en = NULL,
                actualizado_en = NOW()
            WHERE id = 1;
            """, conn);

        cmd.Parameters.AddWithValue("rs", req.RazonSocial.Trim());
        cmd.Parameters.AddWithValue("cuit", req.Cuit.Trim());
        cmd.Parameters.AddWithValue("iva", req.CondicionIva);
        cmd.Parameters.AddWithValue("pv", req.PuntoVenta);
        cmd.Parameters.Add("iibb", NpgsqlDbType.Varchar).Value = (object?)req.IngresosBrutos ?? DBNull.Value;
        cmd.Parameters.Add("ini", NpgsqlDbType.Date).Value = req.InicioActividades.HasValue
            ? req.InicioActividades.Value.ToDateTime(TimeOnly.MinValue)
            : DBNull.Value;
        cmd.Parameters.Add("dom", NpgsqlDbType.Varchar).Value = (object?)req.DomicilioComercial ?? DBNull.Value;
        cmd.Parameters.AddWithValue("modo", req.ModoAfip);
        cmd.Parameters.Add("pfx", NpgsqlDbType.Varchar).Value = (object?)req.CertificadoPfxPath ?? DBNull.Value;
        cmd.Parameters.Add("pwd", NpgsqlDbType.Text).Value = (object?)req.CertificadoPasswordProtegida ?? DBNull.Value;

        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<List<ComprobanteFiscalResumenDto>> ListarComprobantesAsync(int limite = 50)
    {
        var lista = new List<ComprobanteFiscalResumenDto>();
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT id, venta_id, tipo_comprobante_afip, letra, punto_venta, numero_comprobante,
                   cae, cae_vencimiento, fecha_emision, importe_total, modo, resultado, qr_url
            FROM public.comprobantes_fiscales
            ORDER BY id DESC LIMIT @lim;
            """, conn);
        cmd.Parameters.AddWithValue("lim", Math.Clamp(limite, 1, 200));

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            lista.Add(new ComprobanteFiscalResumenDto(
                r.GetInt64(0),
                r.IsDBNull(1) ? null : r.GetInt64(1),
                r.GetInt16(2),
                r.GetString(3),
                r.GetInt32(4),
                r.GetInt64(5),
                r.IsDBNull(6) ? "" : r.GetString(6),
                r.IsDBNull(7) ? null : DateOnly.FromDateTime(r.GetDateTime(7)),
                DateOnly.FromDateTime(r.GetDateTime(8)),
                r.GetDecimal(9),
                r.GetString(10),
                r.GetString(11),
                r.IsDBNull(12) ? "" : r.GetString(12)
            ));
        }

        return lista;
    }
}
