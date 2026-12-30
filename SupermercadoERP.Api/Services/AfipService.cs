using System.Globalization;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Npgsql;

namespace SupermercadoERP.Api.Services;

public record ConfiguracionFiscalDto(
    string RazonSocial,
    string Cuit,
    string CondicionIva,
    int PuntoVenta,
    string? IngresosBrutos,
    DateOnly? InicioActividades,
    string? DomicilioComercial,
    string ModoAfip,
    string? CertificadoPfxPath,
    bool TienePasswordCertificado
);

public record ResultadoComprobanteFiscal(
    long ComprobanteId,
    short TipoComprobanteAfip,
    string Letra,
    int PuntoVenta,
    long NumeroComprobante,
    string Cae,
    DateOnly CaeVencimiento,
    decimal ImporteNeto,
    decimal ImporteIva,
    decimal ImporteExento,
    decimal ImporteTributos,
    decimal ImporteTotal,
    string QrUrl,
    string Modo,
    string Resultado,
    string? Observaciones
);

internal sealed class AfipRechazoException : InvalidOperationException
{
    public AfipRechazoException(string message) : base(message) { }
}

public class AfipService
{
    private readonly IConfiguration _config;
    private readonly IHttpClientFactory _httpFactory;
    private readonly SecretProtector _secrets;

    private const string WsaaHomoUrl = "https://wsaahomo.afip.gov.ar/ws/services/LoginCms";
    private const string WsaaProdUrl = "https://wsaa.afip.gov.ar/ws/services/LoginCms";
    private const string WsfeHomoUrl = "https://wswhomo.afip.gov.ar/wsfev1/service.asmx";
    private const string WsfeProdUrl = "https://servicios1.afip.gov.ar/wsfev1/service.asmx";

    public AfipService(IConfiguration config, IHttpClientFactory httpFactory, SecretProtector secrets)
    {
        _config = config;
        _httpFactory = httpFactory;
        _secrets = secrets;
    }

    private string ConnStr => _config.GetConnectionString("DefaultConnection")
        ?? throw new InvalidOperationException("Falta DefaultConnection.");

    public static (short TipoAfip, string Letra) ResolverTipoComprobante(
        string condicionEmisor, string condicionReceptor, bool esNotaCredito)
    {
        if (condicionEmisor != "RESPONSABLE_INSCRIPTO")
            return esNotaCredito ? ((short)13, "C") : ((short)11, "C");

        if (condicionReceptor == "RESPONSABLE_INSCRIPTO")
            return esNotaCredito ? ((short)3, "A") : ((short)1, "A");

        return esNotaCredito ? ((short)8, "B") : ((short)6, "B");
    }

    public static int ResolverCondicionIvaReceptorId(string condicionReceptor) => condicionReceptor.ToUpperInvariant() switch
    {
        "RESPONSABLE_INSCRIPTO" => 1,
        "EXENTO" or "IVA_EXENTO" => 4,
        "CONSUMIDOR_FINAL" => 5,
        "MONOTRIBUTO" or "RESPONSABLE_MONOTRIBUTO" => 6,
        "NO_CATEGORIZADO" or "SUJETO_NO_CATEGORIZADO" => 7,
        "NO_ALCANZADO" or "IVA_NO_ALCANZADO" => 15,
        _ => 5
    };

    public static string? ValidarIdentificacionReceptor(
        decimal importeTotal, short docTipo, long docNro, decimal topeSinDni)
    {
        if (topeSinDni > 0m && importeTotal > topeSinDni && (docTipo == 99 || docNro <= 0))
            return $"Por normativa ARCA, las facturas superiores a ${topeSinDni:N2} requieren identificar al cliente con DNI o CUIT.";
        return null;
    }

    public static (decimal Neto, decimal Iva, decimal Exento, decimal Tributos, decimal Total) CalcularImportesProporcionalesNc(
        decimal origNeto, decimal origIva, decimal origExento, decimal origTrib, decimal origTotal, decimal montoParcial)
    {
        if (origTotal <= 0m || montoParcial <= 0m || montoParcial >= origTotal)
            return (origNeto, origIva, origExento, origTrib, origTotal);

        var ratio = montoParcial / origTotal;
        var total = Math.Round(montoParcial, 2, MidpointRounding.AwayFromZero);
        var neto = Math.Round(origNeto * ratio, 2, MidpointRounding.AwayFromZero);
        var iva = Math.Round(origIva * ratio, 2, MidpointRounding.AwayFromZero);
        var exento = Math.Round(origExento * ratio, 2, MidpointRounding.AwayFromZero);
        var trib = Math.Round(origTrib * ratio, 2, MidpointRounding.AwayFromZero);

        var diff = Math.Round(total - (neto + iva + exento + trib), 2, MidpointRounding.AwayFromZero);
        if (diff != 0m)
        {
            if (neto > 0m || exento == 0m) neto += diff;
            else exento += diff;
        }

        return (neto, iva, exento, trib, total);
    }

    public static string GenerarQrUrlAfip(
        long cuitEmisor, int puntoVenta, short tipoCmp, long nroCmp,
        decimal importeTotal, short tipoDocRec, long nroDocRec, string cae, DateOnly fecha)
    {
        var payload = new
        {
            ver = 1,
            fecha = fecha.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            cuit = cuitEmisor,
            ptoVta = puntoVenta,
            tipoCmp,
            nroCmp,
            importe = Math.Round(importeTotal, 2, MidpointRounding.AwayFromZero),
            moneda = "PES",
            ctz = 1,
            tipoDocRec,
            nroDocRec,
            tipoCodAut = "E",
            codAut = long.TryParse(cae, out var c) ? c : 0L
        };
        var json = JsonSerializer.Serialize(payload);
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        return $"https://www.afip.gob.ar/fe/qr/?p={b64}";
    }

    private static long CalcularLockKey(int puntoVenta, short tipoComprobante)
        => ((long)puntoVenta << 16) | (ushort)tipoComprobante;

    private async Task<(string Token, string Sign)> AsegurarWsaaAsync(
        NpgsqlConnection conn, string? wsaaToken, string? wsaaSign, DateTime? wsaaExp,
        string? pfxPath, string? pfxPass, bool esProd, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(wsaaToken) && !string.IsNullOrWhiteSpace(wsaaSign) &&
            wsaaExp.HasValue && wsaaExp.Value > DateTime.UtcNow.AddMinutes(5))
        {
            return (wsaaToken, wsaaSign);
        }

        if (string.IsNullOrWhiteSpace(pfxPath) || !File.Exists(pfxPath))
            throw new InvalidOperationException("No se encontró el certificado .pfx configurado para ARCA/AFIP.");

        var (tk, sg, exp) = await ObtenerTicketAccesoWsaaAsync(pfxPath, pfxPass ?? "", esProd, ct);
        await using var upd = new NpgsqlCommand(@"
            UPDATE public.configuracion_fiscal
            SET wsaa_token = @tk, wsaa_sign = @sg, wsaa_expira_en = @exp, actualizado_en = NOW()
            WHERE id = 1;", conn);
        upd.Parameters.AddWithValue("tk", tk);
        upd.Parameters.AddWithValue("sg", sg);
        upd.Parameters.AddWithValue("exp", exp);
        await upd.ExecuteNonQueryAsync(ct);

        return (tk, sg);
    }

    private static async Task<ResultadoComprobanteFiscal?> LeerComprobanteAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new ResultadoComprobanteFiscal(
            r.GetInt64(0), r.GetInt16(1), r.GetString(2), r.GetInt32(3), r.GetInt64(4),
            r.IsDBNull(5) ? "" : r.GetString(5),
            r.IsDBNull(6) ? DateOnly.FromDateTime(DateTime.Today) : DateOnly.FromDateTime(r.GetDateTime(6)),
            r.GetDecimal(7), r.GetDecimal(8), r.GetDecimal(9), r.GetDecimal(10), r.GetDecimal(11),
            r.IsDBNull(12) ? "" : r.GetString(12), r.GetString(13), r.GetString(14),
            r.IsDBNull(15) ? null : r.GetString(15));
    }

    public async Task<ResultadoComprobanteFiscal> EmitirFacturaVentaAsync(long ventaId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync(ct);

        // 1. Verificar si ya fue facturada (idempotencia rápida)
        await using (var chk = new NpgsqlCommand(@"
            SELECT id, tipo_comprobante_afip, letra, punto_venta, numero_comprobante, cae, cae_vencimiento,
                   importe_neto, importe_iva, importe_exento, importe_tributos, importe_total, qr_url, modo, resultado, observaciones
            FROM public.comprobantes_fiscales
            WHERE venta_id = @vid AND devolucion_id IS NULL AND comprobante_asociado_id IS NULL AND resultado = 'APROBADO'
            ORDER BY id DESC LIMIT 1;", conn))
        {
            chk.Parameters.AddWithValue("vid", ventaId);
            var yaEmitida = await LeerComprobanteAsync(chk, ct);
            if (yaEmitida is not null) return yaEmitida;
        }

        // 2. Leer configuración fiscal
        string cuitStr, condEmisor, modoAfip;
        int puntoVenta;
        string? pfxPath, pfxPass, wsaaToken, wsaaSign;
        DateTime? wsaaExp;

        await using (var cmd = new NpgsqlCommand(@"
            SELECT cuit, condicion_iva, punto_venta, modo_afip, certificado_pfx_path, certificado_password,
                   wsaa_token, wsaa_sign, wsaa_expira_en
            FROM public.configuracion_fiscal WHERE id = 1;", conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("No existe configuración fiscal.");
            cuitStr = new string(r.GetString(0).Where(char.IsDigit).ToArray());
            condEmisor = r.GetString(1);
            puntoVenta = r.GetInt32(2);
            modoAfip = r.GetString(3);
            pfxPath = r.IsDBNull(4) ? null : r.GetString(4);
            pfxPass = r.IsDBNull(5) ? null : _secrets.Unprotect(r.GetString(5));
            wsaaToken = r.IsDBNull(6) ? null : r.GetString(6);
            wsaaSign = r.IsDBNull(7) ? null : r.GetString(7);
            wsaaExp = r.IsDBNull(8) ? null : r.GetDateTime(8);
        }

        if (!long.TryParse(cuitStr, out var cuitEmisor))
            throw new InvalidOperationException("CUIT del emisor inválido en configuración fiscal.");

        // 3. Leer venta y cliente receptor
        decimal totalVenta;
        string condReceptor = "CONSUMIDOR_FINAL";
        short docTipo = 99;
        long docNro = 0;

        await using (var cmd = new NpgsqlCommand(@"
            SELECT v.total, COALESCE(c.condicion_iva, 'CONSUMIDOR_FINAL'),
                   COALESCE(c.tipo_documento_afip, 99), COALESCE(c.dni_cuit, '')
            FROM public.ventas v
            LEFT JOIN public.clientes c ON c.id = v.cliente_id
            WHERE v.id = @vid;", conn))
        {
            cmd.Parameters.AddWithValue("vid", ventaId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new KeyNotFoundException($"Venta #{ventaId} no encontrada.");
            totalVenta = r.GetDecimal(0);
            condReceptor = r.GetString(1);
            docTipo = r.GetInt16(2);
            var docDigits = new string(r.GetString(3).Where(char.IsDigit).ToArray());
            if (long.TryParse(docDigits, out var parsedDoc) && parsedDoc > 0)
            {
                docNro = parsedDoc;
                if (docTipo == 99) docTipo = docDigits.Length == 11 ? (short)80 : (short)96;
            }
            else
            {
                docTipo = 99;
                docNro = 0;
            }
        }

        // 3.1 Validar tope ARCA de Consumidor Final sin DNI/CUIT
        decimal topeSinDni = 344488m;
        await using (var cmdTope = new NpgsqlCommand("SELECT tope_consumidor_final_sin_dni FROM public.configuracion_operativa WHERE id = 1;", conn))
        {
            var tObj = await cmdTope.ExecuteScalarAsync(ct);
            if (tObj is not null && tObj != DBNull.Value)
                topeSinDni = Convert.ToDecimal(tObj);
        }

        var errorId = ValidarIdentificacionReceptor(totalVenta, docTipo, docNro, topeSinDni);
        if (errorId is not null)
            throw new InvalidOperationException(errorId);

        // 4. Desglose de IVA por alícuota desde venta_detalles + productos
        decimal impNeto = 0m, impIva = 0m, impExento = 0m, impTributos = 0m;
        var alicuotas = new Dictionary<int, (decimal BaseImp, decimal Importe)>();

        await using (var cmd = new NpgsqlCommand(@"
            SELECT vd.subtotal, COALESCE(vd.iva_porcentaje, p.iva_porcentaje, 21.00), COALESCE(p.impuesto_interno_porcentaje, 0.00)
            FROM public.venta_detalles vd
            JOIN public.productos p ON p.id = vd.producto_id
            WHERE vd.venta_id = @vid;", conn))
        {
            cmd.Parameters.AddWithValue("vid", ventaId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var sub = r.GetDecimal(0);
                var ivaPct = r.GetDecimal(1);
                var impIntPct = r.GetDecimal(2);

                if (condEmisor != "RESPONSABLE_INSCRIPTO")
                {
                    impNeto += sub;
                    continue;
                }

                if (ivaPct <= 0m)
                {
                    impExento += sub;
                    continue;
                }

                var factor = 1m + (ivaPct / 100m) + (impIntPct / 100m);
                var baseItem = Math.Round(sub / factor, 2, MidpointRounding.AwayFromZero);
                var ivaItem = Math.Round(baseItem * (ivaPct / 100m), 2, MidpointRounding.AwayFromZero);
                var tribItem = Math.Round(sub - baseItem - ivaItem, 2, MidpointRounding.AwayFromZero);

                impNeto += baseItem;
                impIva += ivaItem;
                impTributos += tribItem;

                int idAfip = ivaPct switch
                {
                    21m => 5,
                    10.5m => 4,
                    27m => 6,
                    5m => 8,
                    2.5m => 9,
                    _ => 5
                };
                if (!alicuotas.TryGetValue(idAfip, out var cur)) cur = (0m, 0m);
                alicuotas[idAfip] = (cur.BaseImp + baseItem, cur.Importe + ivaItem);
            }
        }

        var suma = impNeto + impIva + impExento + impTributos;
        var diff = Math.Round(totalVenta - suma, 2, MidpointRounding.AwayFromZero);
        if (diff != 0m)
        {
            if (condEmisor != "RESPONSABLE_INSCRIPTO" || impNeto > 0) impNeto += diff;
            else impExento += diff;
        }

        var (tipoCmp, letra) = ResolverTipoComprobante(condEmisor, condReceptor, esNotaCredito: false);
        var fechaHoy = DateOnly.FromDateTime(DateTime.Today);

        return await EjecutarEmisionBlindadaAsync(
            conn, ventaId, devolucionId: null, compAsociadoId: null, cbteAsoc: null,
            cuitEmisor, puntoVenta, tipoCmp, letra, modoAfip,
            pfxPath, pfxPass, wsaaToken, wsaaSign, wsaaExp,
            docTipo, docNro, condReceptor, fechaHoy,
            totalVenta, impNeto, impIva, impExento, impTributos, alicuotas,
            estadoVentaFinal: "FACTURADA", ct);
    }

    public async Task<ResultadoComprobanteFiscal?> EmitirNotaCreditoSiCorrespondeAsync(
        long ventaId, long? devolucionId = null, CancellationToken ct = default, decimal? montoParcial = null)
    {
        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync(ct);

        await using var chk = new NpgsqlCommand(@"
            SELECT 1 FROM public.comprobantes_fiscales
            WHERE venta_id = @vid AND devolucion_id IS NULL AND comprobante_asociado_id IS NULL AND resultado = 'APROBADO'
            LIMIT 1;", conn);
        chk.Parameters.AddWithValue("vid", ventaId);
        var tieneFactura = await chk.ExecuteScalarAsync(ct);
        if (tieneFactura is null) return null;

        return await EmitirNotaCreditoVentaAsync(ventaId, devolucionId, ct, montoParcial);
    }

    public async Task<ResultadoComprobanteFiscal> EmitirNotaCreditoVentaAsync(
        long ventaId, long? devolucionId = null, CancellationToken ct = default, decimal? montoParcial = null)
    {
        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync(ct);

        // 1. Verificar si ya existe una NC aprobada para esta venta (o para esta devolución puntual)
        var sqlChkNc = devolucionId.HasValue
            ? @"SELECT id, tipo_comprobante_afip, letra, punto_venta, numero_comprobante, cae, cae_vencimiento,
                       importe_neto, importe_iva, importe_exento, importe_tributos, importe_total, qr_url, modo, resultado, observaciones
                FROM public.comprobantes_fiscales
                WHERE venta_id = @vid AND devolucion_id = @did AND comprobante_asociado_id IS NOT NULL AND resultado = 'APROBADO'
                ORDER BY id DESC LIMIT 1;"
            : @"SELECT id, tipo_comprobante_afip, letra, punto_venta, numero_comprobante, cae, cae_vencimiento,
                       importe_neto, importe_iva, importe_exento, importe_tributos, importe_total, qr_url, modo, resultado, observaciones
                FROM public.comprobantes_fiscales
                WHERE venta_id = @vid AND devolucion_id IS NULL AND comprobante_asociado_id IS NOT NULL AND resultado = 'APROBADO'
                ORDER BY id DESC LIMIT 1;";

        await using (var chk = new NpgsqlCommand(sqlChkNc, conn))
        {
            chk.Parameters.AddWithValue("vid", ventaId);
            if (devolucionId.HasValue) chk.Parameters.AddWithValue("did", devolucionId.Value);
            var yaEmitida = await LeerComprobanteAsync(chk, ct);
            if (yaEmitida is not null) return yaEmitida;
        }

        // 2. Buscar factura original aprobada
        long origId, origNro, docNro;
        short origTipo, docTipo;
        int origPv;
        string condReceptor, origModo;
        decimal impNeto, impIva, impExento, impTrib, impTotal;

        await using (var cmdOrig = new NpgsqlCommand(@"
            SELECT id, tipo_comprobante_afip, punto_venta, numero_comprobante,
                   doc_tipo_receptor, doc_nro_receptor, condicion_iva_receptor,
                   importe_neto, importe_iva, importe_exento, importe_tributos, importe_total, modo
            FROM public.comprobantes_fiscales
            WHERE venta_id = @vid AND devolucion_id IS NULL AND comprobante_asociado_id IS NULL AND resultado = 'APROBADO'
            ORDER BY id DESC LIMIT 1;", conn))
        {
            cmdOrig.Parameters.AddWithValue("vid", ventaId);
            await using var r = await cmdOrig.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                throw new InvalidOperationException($"La venta #{ventaId} no tiene una factura fiscal aprobada para emitir Nota de Crédito.");

            origId = r.GetInt64(0);
            origTipo = r.GetInt16(1);
            origPv = r.GetInt32(2);
            origNro = r.GetInt64(3);
            docTipo = r.GetInt16(4);
            docNro = r.GetInt64(5);
            condReceptor = r.GetString(6);
            impNeto = r.GetDecimal(7);
            impIva = r.GetDecimal(8);
            impExento = r.GetDecimal(9);
            impTrib = r.GetDecimal(10);
            impTotal = r.GetDecimal(11);
            origModo = r.GetString(12);
        }

        // 3. Configuración fiscal
        string cuitStr, condEmisor, modoAfip;
        string? pfxPath, pfxPass, wsaaToken, wsaaSign;
        DateTime? wsaaExp;

        await using (var cmd = new NpgsqlCommand(@"
            SELECT cuit, condicion_iva, modo_afip, certificado_pfx_path, certificado_password,
                   wsaa_token, wsaa_sign, wsaa_expira_en
            FROM public.configuracion_fiscal WHERE id = 1;", conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("No existe configuración fiscal.");
            cuitStr = new string(r.GetString(0).Where(char.IsDigit).ToArray());
            condEmisor = r.GetString(1);
            modoAfip = r.GetString(2);
            pfxPath = r.IsDBNull(3) ? null : r.GetString(3);
            pfxPass = r.IsDBNull(4) ? null : _secrets.Unprotect(r.GetString(4));
            wsaaToken = r.IsDBNull(5) ? null : r.GetString(5);
            wsaaSign = r.IsDBNull(6) ? null : r.GetString(6);
            wsaaExp = r.IsDBNull(7) ? null : r.GetDateTime(7);
        }

        if (!long.TryParse(cuitStr, out var cuitEmisor))
            throw new InvalidOperationException("CUIT del emisor inválido en configuración fiscal.");

        // Si es devolución parcial, prorratear neto/IVA/exento/tributos exactamente sobre montoParcial
        var esParcial = montoParcial.HasValue && montoParcial.Value > 0m && montoParcial.Value < impTotal;
        if (esParcial)
        {
            (impNeto, impIva, impExento, impTrib, impTotal) = CalcularImportesProporcionalesNc(
                impNeto, impIva, impExento, impTrib, impTotal, montoParcial!.Value);
        }

        // Respetar el mismo modo que la factura original si era SIMULADO
        var modoEfectivo = origModo == "SIMULADO" ? "SIMULADO" : modoAfip;
        var (tipoNc, letraNc) = ResolverTipoComprobante(condEmisor, condReceptor, esNotaCredito: true);
        var fechaHoy = DateOnly.FromDateTime(DateTime.Today);

        var alicuotas = new Dictionary<int, (decimal BaseImp, decimal Importe)>();
        if (impNeto > 0m && impIva > 0m && tipoNc != 13)
            alicuotas[5] = (impNeto, impIva);

        return await EjecutarEmisionBlindadaAsync(
            conn, ventaId, devolucionId, origId, (origTipo, origPv, origNro),
            cuitEmisor, origPv, tipoNc, letraNc, modoEfectivo,
            pfxPath, pfxPass, wsaaToken, wsaaSign, wsaaExp,
            docTipo, docNro, condReceptor, fechaHoy,
            impTotal, impNeto, impIva, impExento, impTrib, alicuotas,
            estadoVentaFinal: esParcial ? "FACTURADA" : "ANULADA_NC", ct);
    }

    private async Task<ResultadoComprobanteFiscal> EjecutarEmisionBlindadaAsync(
        NpgsqlConnection conn,
        long ventaId,
        long? devolucionId,
        long? compAsociadoId,
        (short Tipo, int PtoVta, long Nro)? cbteAsoc,
        long cuitEmisor,
        int puntoVenta,
        short tipoCmp,
        string letra,
        string modoAfip,
        string? pfxPath,
        string? pfxPass,
        string? wsaaToken,
        string? wsaaSign,
        DateTime? wsaaExp,
        short docTipo,
        long docNro,
        string condReceptor,
        DateOnly fechaHoy,
        decimal totalVenta,
        decimal impNeto,
        decimal impIva,
        decimal impExento,
        decimal impTributos,
        Dictionary<int, (decimal BaseImp, decimal Importe)> alicuotas,
        string estadoVentaFinal,
        CancellationToken ct)
    {
        var lockKey = CalcularLockKey(puntoVenta, tipoCmp);
        await using (var lk = new NpgsqlCommand("SELECT pg_advisory_lock(@k);", conn))
        {
            lk.Parameters.AddWithValue("k", lockKey);
            await lk.ExecuteNonQueryAsync(ct);
        }

        try
        {
            var esNc = compAsociadoId.HasValue;
            var filtroTipo = esNc
                ? "venta_id = @vid AND comprobante_asociado_id IS NOT NULL"
                : "venta_id = @vid AND devolucion_id IS NULL AND comprobante_asociado_id IS NULL";

            // Re-verificar dentro del lock si otro hilo/caja ya lo aprobó
            await using (var chk = new NpgsqlCommand($@"
                SELECT id, tipo_comprobante_afip, letra, punto_venta, numero_comprobante, cae, cae_vencimiento,
                       importe_neto, importe_iva, importe_exento, importe_tributos, importe_total, qr_url, modo, resultado, observaciones
                FROM public.comprobantes_fiscales
                WHERE {filtroTipo} AND resultado = 'APROBADO'
                ORDER BY id DESC LIMIT 1;", conn))
            {
                chk.Parameters.AddWithValue("vid", ventaId);
                var yaAprobado = await LeerComprobanteAsync(chk, ct);
                if (yaAprobado is not null) return yaAprobado;
            }

            // Verificar si quedó un intento PENDIENTE por corte de red previo
            long? pendienteId = null;
            long? pendienteNro = null;
            await using (var chkPend = new NpgsqlCommand($@"
                SELECT id, numero_comprobante
                FROM public.comprobantes_fiscales
                WHERE {filtroTipo} AND resultado = 'PENDIENTE'
                ORDER BY id DESC LIMIT 1;", conn))
            {
                chkPend.Parameters.AddWithValue("vid", ventaId);
                await using var r = await chkPend.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                {
                    pendienteId = r.GetInt64(0);
                    pendienteNro = r.GetInt64(1);
                }
            }

            if (modoAfip == "SIMULADO")
            {
                if (pendienteId.HasValue)
                {
                    await using var delP = new NpgsqlCommand(
                        "UPDATE public.comprobantes_fiscales SET resultado = 'RECHAZADO', observaciones = 'Intento simulado previo cancelado.' WHERE id = @id;", conn);
                    delP.Parameters.AddWithValue("id", pendienteId.Value);
                    await delP.ExecuteNonQueryAsync(ct);
                }

                await using var cmdNro = new NpgsqlCommand(@"
                    SELECT COALESCE(MAX(numero_comprobante), 0) + 1
                    FROM public.comprobantes_fiscales
                    WHERE modo = 'SIMULADO' AND punto_venta = @pv AND tipo_comprobante_afip = @tc;", conn);
                cmdNro.Parameters.AddWithValue("pv", puntoVenta);
                cmdNro.Parameters.AddWithValue("tc", tipoCmp);
                var nroSim = Convert.ToInt64(await cmdNro.ExecuteScalarAsync(ct));
                var caeSim = $"74{DateTime.UtcNow:yyMMddHHmmss}";
                var vtoSim = fechaHoy.AddDays(10);
                var obsSim = "Comprobante emitido en modo SIMULADO (sin validez fiscal ante ARCA).";
                var qrSim = GenerarQrUrlAfip(cuitEmisor, puntoVenta, tipoCmp, nroSim, totalVenta, docTipo, docNro, caeSim, fechaHoy);

                var compIdSim = await InsertarComprobanteAsync(
                    conn, ventaId, devolucionId, compAsociadoId, tipoCmp, letra, puntoVenta, nroSim,
                    caeSim, vtoSim, fechaHoy, docTipo, docNro, condReceptor,
                    impNeto, impIva, impExento, impTributos, totalVenta, qrSim, modoAfip, "APROBADO", obsSim, ct);

                await ActualizarEstadoFiscalVentaAsync(conn, ventaId, estadoVentaFinal, ct);

                return new ResultadoComprobanteFiscal(
                    compIdSim, tipoCmp, letra, puntoVenta, nroSim, caeSim, vtoSim,
                    impNeto, impIva, impExento, impTributos, totalVenta, qrSim, modoAfip, "APROBADO", obsSim);
            }

            var esProd = modoAfip == "PRODUCCION";
            var (tk, sg) = await AsegurarWsaaAsync(conn, wsaaToken, wsaaSign, wsaaExp, pfxPath, pfxPass, esProd, ct);

            // Si había un PENDIENTE previo, consultar primero a ARCA (FECompConsultar) antes de emitir uno nuevo
            if (pendienteId.HasValue && pendienteNro.HasValue)
            {
                var recuperado = await ConsultarComprobanteWsfeAsync(tk, sg, cuitEmisor, puntoVenta, tipoCmp, pendienteNro.Value, esProd, ct);
                if (recuperado is not null)
                {
                    var qrRec = GenerarQrUrlAfip(cuitEmisor, puntoVenta, tipoCmp, pendienteNro.Value, totalVenta, docTipo, docNro, recuperado.Value.Cae, fechaHoy);
                    await FinalizarPendienteAprobadoAsync(conn, pendienteId.Value, recuperado.Value.Cae, recuperado.Value.Vto, qrRec, "CAE recuperado automáticamente vía FECompConsultar.", ct);
                    await ActualizarEstadoFiscalVentaAsync(conn, ventaId, estadoVentaFinal, ct);

                    return new ResultadoComprobanteFiscal(
                        pendienteId.Value, tipoCmp, letra, puntoVenta, pendienteNro.Value,
                        recuperado.Value.Cae, recuperado.Value.Vto,
                        impNeto, impIva, impExento, impTributos, totalVenta, qrRec, modoAfip, "APROBADO",
                        "CAE recuperado automáticamente vía FECompConsultar.");
                }

                // ARCA confirmó que ese número nunca se autorizó: liberar el pendiente
                await MarcarPendienteRechazadoAsync(conn, pendienteId.Value, "No existía en ARCA tras corte previo (verificado con FECompConsultar).", ct);
            }

            // Consultar último autorizado en ARCA y registrar intento PENDIENTE antes de emitir
            var ultimo = await ConsultarUltimoAutorizadoAsync(tk, sg, cuitEmisor, puntoVenta, tipoCmp, esProd, ct);
            var nroComprobante = ultimo + 1;

            var compId = await InsertarComprobanteAsync(
                conn, ventaId, devolucionId, compAsociadoId, tipoCmp, letra, puntoVenta, nroComprobante,
                cae: null, caeVto: null, fechaHoy, docTipo, docNro, condReceptor,
                impNeto, impIva, impExento, impTributos, totalVenta, qrUrl: null, modoAfip, "PENDIENTE",
                "Enviando solicitud de CAE a ARCA...", ct);

            try
            {
                if ((tipoCmp == 1 || tipoCmp == 3) && docTipo != 80)
                    throw new AfipRechazoException("Para comprobantes clase A el receptor debe tener CUIT (DocTipo = 80).");
                if (docNro > 0 && docNro == cuitEmisor)
                    throw new AfipRechazoException("El documento del receptor no puede ser igual al CUIT del emisor.");

                var condIvaRecId = ResolverCondicionIvaReceptorId(condReceptor);
                var (cae, caeVto, obs) = await SolicitarCaeWsfeAsync(
                    tk, sg, cuitEmisor, puntoVenta, tipoCmp, nroComprobante,
                    docTipo, docNro, condIvaRecId, fechaHoy, totalVenta, impNeto, impIva, impExento, impTributos,
                    alicuotas, cbteAsoc, esProd, ct);

                var qrUrl = GenerarQrUrlAfip(cuitEmisor, puntoVenta, tipoCmp, nroComprobante, totalVenta, docTipo, docNro, cae, fechaHoy);
                await FinalizarPendienteAprobadoAsync(conn, compId, cae, caeVto, qrUrl, obs, ct);
                await ActualizarEstadoFiscalVentaAsync(conn, ventaId, estadoVentaFinal, ct);

                return new ResultadoComprobanteFiscal(
                    compId, tipoCmp, letra, puntoVenta, nroComprobante, cae, caeVto,
                    impNeto, impIva, impExento, impTributos, totalVenta, qrUrl, modoAfip, "APROBADO", obs);
            }
            catch (AfipRechazoException ex)
            {
                await MarcarPendienteRechazadoAsync(conn, compId, ex.Message, ct);
                throw;
            }
            catch (Exception ex)
            {
                // Posible timeout o corte de red en el medio: intentar rescatar el CAE con FECompConsultar
                try
                {
                    var recuperado = await ConsultarComprobanteWsfeAsync(tk, sg, cuitEmisor, puntoVenta, tipoCmp, nroComprobante, esProd, ct);
                    if (recuperado is not null)
                    {
                        var qrRec = GenerarQrUrlAfip(cuitEmisor, puntoVenta, tipoCmp, nroComprobante, totalVenta, docTipo, docNro, recuperado.Value.Cae, fechaHoy);
                        await FinalizarPendienteAprobadoAsync(conn, compId, recuperado.Value.Cae, recuperado.Value.Vto, qrRec, "CAE recuperado tras error de red vía FECompConsultar.", ct);
                        await ActualizarEstadoFiscalVentaAsync(conn, ventaId, estadoVentaFinal, ct);

                        return new ResultadoComprobanteFiscal(
                            compId, tipoCmp, letra, puntoVenta, nroComprobante,
                            recuperado.Value.Cae, recuperado.Value.Vto,
                            impNeto, impIva, impExento, impTributos, totalVenta, qrRec, modoAfip, "APROBADO",
                            "CAE recuperado tras error de red vía FECompConsultar.");
                    }
                }
                catch
                {
                    // Si tampoco hay red para consultar, queda en PENDIENTE para recuperación automática en el próximo reintento.
                }

                throw new InvalidOperationException(
                    $"Error de comunicación con ARCA ({ex.Message}). El comprobante #{nroComprobante} quedó en estado PENDIENTE para evitar duplicados; reintentá cuando vuelva la conexión.", ex);
            }
        }
        finally
        {
            await using var unlk = new NpgsqlCommand("SELECT pg_advisory_unlock(@k);", conn);
            unlk.Parameters.AddWithValue("k", lockKey);
            await unlk.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    private static async Task<long> InsertarComprobanteAsync(
        NpgsqlConnection conn, long ventaId, long? devolucionId, long? compAsociadoId,
        short tipoCmp, string letra, int puntoVenta, long nroComprobante,
        string? cae, DateOnly? caeVto, DateOnly fechaHoy,
        short docTipo, long docNro, string condReceptor,
        decimal impNeto, decimal impIva, decimal impExento, decimal impTributos, decimal totalVenta,
        string? qrUrl, string modoAfip, string resultado, string? obs, CancellationToken ct)
    {
        await using var ins = new NpgsqlCommand(@"
            INSERT INTO public.comprobantes_fiscales (
                venta_id, devolucion_id, comprobante_asociado_id, tipo_comprobante_afip, letra, punto_venta, numero_comprobante,
                cae, cae_vencimiento, fecha_emision, doc_tipo_receptor, doc_nro_receptor,
                condicion_iva_receptor, importe_neto, importe_iva, importe_exento,
                importe_tributos, importe_total, qr_url, modo, resultado, observaciones
            ) VALUES (
                @vid, @did, @cid, @tc, @letra, @pv, @nro,
                @cae, @vto, @fecha, @dtipo, @dnro,
                @condRec, @neto, @iva, @exento,
                @trib, @total, @qr, @modo, @res, @obs
            ) RETURNING id;", conn);

        ins.Parameters.AddWithValue("vid", ventaId);
        ins.Parameters.AddWithValue("did", (object?)devolucionId ?? DBNull.Value);
        ins.Parameters.AddWithValue("cid", (object?)compAsociadoId ?? DBNull.Value);
        ins.Parameters.AddWithValue("tc", tipoCmp);
        ins.Parameters.AddWithValue("letra", letra);
        ins.Parameters.AddWithValue("pv", puntoVenta);
        ins.Parameters.AddWithValue("nro", nroComprobante);
        ins.Parameters.AddWithValue("cae", (object?)cae ?? DBNull.Value);
        ins.Parameters.AddWithValue("vto", caeVto.HasValue ? caeVto.Value.ToDateTime(TimeOnly.MinValue) : DBNull.Value);
        ins.Parameters.AddWithValue("fecha", fechaHoy.ToDateTime(TimeOnly.MinValue));
        ins.Parameters.AddWithValue("dtipo", docTipo);
        ins.Parameters.AddWithValue("dnro", docNro);
        ins.Parameters.AddWithValue("condRec", condReceptor);
        ins.Parameters.AddWithValue("neto", impNeto);
        ins.Parameters.AddWithValue("iva", impIva);
        ins.Parameters.AddWithValue("exento", impExento);
        ins.Parameters.AddWithValue("trib", impTributos);
        ins.Parameters.AddWithValue("total", totalVenta);
        ins.Parameters.AddWithValue("qr", (object?)qrUrl ?? DBNull.Value);
        ins.Parameters.AddWithValue("modo", modoAfip);
        ins.Parameters.AddWithValue("res", resultado);
        ins.Parameters.AddWithValue("obs", (object?)obs ?? DBNull.Value);

        return Convert.ToInt64(await ins.ExecuteScalarAsync(ct));
    }

    private static async Task FinalizarPendienteAprobadoAsync(
        NpgsqlConnection conn, long compId, string cae, DateOnly caeVto, string qrUrl, string? obs, CancellationToken ct)
    {
        await using var upd = new NpgsqlCommand(@"
            UPDATE public.comprobantes_fiscales
            SET cae = @cae, cae_vencimiento = @vto, qr_url = @qr, resultado = 'APROBADO', observaciones = @obs
            WHERE id = @id;", conn);
        upd.Parameters.AddWithValue("id", compId);
        upd.Parameters.AddWithValue("cae", cae);
        upd.Parameters.AddWithValue("vto", caeVto.ToDateTime(TimeOnly.MinValue));
        upd.Parameters.AddWithValue("qr", qrUrl);
        upd.Parameters.AddWithValue("obs", (object?)obs ?? DBNull.Value);
        await upd.ExecuteNonQueryAsync(ct);
    }

    private static async Task MarcarPendienteRechazadoAsync(
        NpgsqlConnection conn, long compId, string motivo, CancellationToken ct)
    {
        await using var upd = new NpgsqlCommand(@"
            UPDATE public.comprobantes_fiscales
            SET resultado = 'RECHAZADO', observaciones = @obs
            WHERE id = @id;", conn);
        upd.Parameters.AddWithValue("id", compId);
        upd.Parameters.AddWithValue("obs", motivo);
        await upd.ExecuteNonQueryAsync(ct);
    }

    private static async Task ActualizarEstadoFiscalVentaAsync(
        NpgsqlConnection conn, long ventaId, string estado, CancellationToken ct)
    {
        await using var updVenta = new NpgsqlCommand(
            "UPDATE public.ventas SET estado_fiscal = @est WHERE id = @vid;", conn);
        updVenta.Parameters.AddWithValue("est", estado);
        updVenta.Parameters.AddWithValue("vid", ventaId);
        await updVenta.ExecuteNonQueryAsync(ct);
    }

    private async Task<(string Token, string Sign, DateTime Expiration)> ObtenerTicketAccesoWsaaAsync(
        string pfxPath, string pfxPassword, bool produccion, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var tra = $@"<?xml version=""1.0"" encoding=""UTF-8""?>
<loginTicketRequest version=""1.0"">
  <header>
    <uniqueId>{now.ToUnixTimeSeconds()}</uniqueId>
    <generationTime>{now.AddMinutes(-5):yyyy-MM-ddTHH:mm:ssZ}</generationTime>
    <expirationTime>{now.AddHours(10):yyyy-MM-ddTHH:mm:ssZ}</expirationTime>
  </header>
  <service>wsfe</service>
</loginTicketRequest>";

        var cert = X509CertificateLoader.LoadPkcs12FromFile(pfxPath, pfxPassword);
        var contentInfo = new ContentInfo(Encoding.UTF8.GetBytes(tra));
        var signedCms = new SignedCms(contentInfo, detached: false);
        signedCms.ComputeSignature(new CmsSigner(cert));
        var cmsBase64 = Convert.ToBase64String(signedCms.Encode());

        var soap = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<soapenv:Envelope xmlns:soapenv=""http://schemas.xmlsoap.org/soap/envelope/"" xmlns:wsaa=""http://wsaa.view.sua.dvadac.desein.afip.gov"">
  <soapenv:Header/>
  <soapenv:Body>
    <wsaa:loginCms><wsaa:in0>{cmsBase64}</wsaa:in0></wsaa:loginCms>
  </soapenv:Body>
</soapenv:Envelope>";

        var client = _httpFactory.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Post, produccion ? WsaaProdUrl : WsaaHomoUrl)
        {
            Content = new StringContent(soap, Encoding.UTF8, "text/xml")
        };
        req.Headers.Add("SOAPAction", "");
        using var resp = await client.SendAsync(req, ct);
        var xml = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Error WSAA ({(int)resp.StatusCode}): {xml}");

        var doc = XDocument.Parse(xml);
        var innerXml = doc.Descendants().First(e => e.Name.LocalName == "loginCmsReturn").Value;
        var ta = XDocument.Parse(innerXml);
        var token = ta.Descendants("token").First().Value;
        var sign = ta.Descendants("sign").First().Value;
        var exp = DateTime.Parse(ta.Descendants("expirationTime").First().Value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
        return (token, sign, exp);
    }

    private async Task<long> ConsultarUltimoAutorizadoAsync(
        string token, string sign, long cuit, int ptoVta, short cbteTipo, bool produccion, CancellationToken ct)
    {
        var soap = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<soap:Envelope xmlns:soap=""http://schemas.xmlsoap.org/soap/envelope/"">
  <soap:Body>
    <FECompUltimoAutorizado xmlns=""http://ar.gov.afip.dif.FEV1/"">
      <Auth><Token>{token}</Token><Sign>{sign}</Sign><Cuit>{cuit}</Cuit></Auth>
      <PtoVta>{ptoVta}</PtoVta>
      <CbteTipo>{cbteTipo}</CbteTipo>
    </FECompUltimoAutorizado>
  </soap:Body>
</soap:Envelope>";

        var client = _httpFactory.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Post, produccion ? WsfeProdUrl : WsfeHomoUrl)
        {
            Content = new StringContent(soap, Encoding.UTF8, "text/xml")
        };
        req.Headers.Add("SOAPAction", "http://ar.gov.afip.dif.FEV1/FECompUltimoAutorizado");
        using var resp = await client.SendAsync(req, ct);
        var xml = await resp.Content.ReadAsStringAsync(ct);
        var doc = XDocument.Parse(xml);
        var nro = doc.Descendants().First(e => e.Name.LocalName == "CbteNro").Value;
        return long.Parse(nro, CultureInfo.InvariantCulture);
    }

    private async Task<(string Cae, DateOnly Vto)?> ConsultarComprobanteWsfeAsync(
        string token, string sign, long cuit, int ptoVta, short cbteTipo, long cbteNro, bool produccion, CancellationToken ct)
    {
        var soap = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<soap:Envelope xmlns:soap=""http://schemas.xmlsoap.org/soap/envelope/"">
  <soap:Body>
    <FECompConsultar xmlns=""http://ar.gov.afip.dif.FEV1/"">
      <Auth><Token>{token}</Token><Sign>{sign}</Sign><Cuit>{cuit}</Cuit></Auth>
      <FeCompConsReq>
        <CbteTipo>{cbteTipo}</CbteTipo>
        <CbteNro>{cbteNro}</CbteNro>
        <PtoVta>{ptoVta}</PtoVta>
      </FeCompConsReq>
    </FECompConsultar>
  </soap:Body>
</soap:Envelope>";

        var client = _httpFactory.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Post, produccion ? WsfeProdUrl : WsfeHomoUrl)
        {
            Content = new StringContent(soap, Encoding.UTF8, "text/xml")
        };
        req.Headers.Add("SOAPAction", "http://ar.gov.afip.dif.FEV1/FECompConsultar");
        using var resp = await client.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();

        var xml = await resp.Content.ReadAsStringAsync(ct);
        var doc = XDocument.Parse(xml);
        var cae = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "CodAutorizacion")?.Value;
        var vtoStr = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "FchVto")?.Value;

        if (string.IsNullOrWhiteSpace(cae) || string.IsNullOrWhiteSpace(vtoStr))
            return null;

        var vto = DateOnly.ParseExact(vtoStr, "yyyyMMdd", CultureInfo.InvariantCulture);
        return (cae, vto);
    }

    private async Task<(string Cae, DateOnly Vto, string? Obs)> SolicitarCaeWsfeAsync(
        string token, string sign, long cuit, int ptoVta, short cbteTipo, long cbteNro,
        short docTipo, long docNro, int condicionIvaReceptorId, DateOnly fecha, decimal impTotal, decimal impNeto,
        decimal impIva, decimal impExento, decimal impTrib,
        Dictionary<int, (decimal BaseImp, decimal Importe)> alicuotas,
        (short Tipo, int PtoVta, long Nro)? cbteAsoc,
        bool produccion, CancellationToken ct)
    {
        var inv = CultureInfo.InvariantCulture;
        var ivaXml = new StringBuilder();
        if (alicuotas.Count > 0 && cbteTipo != 11 && cbteTipo != 13)
        {
            ivaXml.Append("<Iva>");
            foreach (var kv in alicuotas)
            {
                ivaXml.Append($@"<AlicIva><Id>{kv.Key}</Id><BaseImp>{kv.Value.BaseImp.ToString("0.00", inv)}</BaseImp><Importe>{kv.Value.Importe.ToString("0.00", inv)}</Importe></AlicIva>");
            }
            ivaXml.Append("</Iva>");
        }

        var asocXml = cbteAsoc.HasValue
            ? $@"<CbtesAsoc><CbteAsoc><Tipo>{cbteAsoc.Value.Tipo}</Tipo><PtoVta>{cbteAsoc.Value.PtoVta}</PtoVta><Nro>{cbteAsoc.Value.Nro}</Nro></CbteAsoc></CbtesAsoc>"
            : "";

        var tributosXml = new StringBuilder();
        if (impTrib > 0m)
        {
            var baseTrib = impNeto > 0m ? impNeto : Math.Max(0m, impTotal - impTrib);
            var alicTrib = baseTrib > 0m ? Math.Round((impTrib / baseTrib) * 100m, 2, MidpointRounding.AwayFromZero) : 0m;
            tributosXml.Append($@"<Tributos><Tributo><Id>4</Id><Desc>Impuestos Internos</Desc><BaseImp>{baseTrib.ToString("0.00", inv)}</BaseImp><Alic>{alicTrib.ToString("0.00", inv)}</Alic><Importe>{impTrib.ToString("0.00", inv)}</Importe></Tributo></Tributos>");
        }

        var soap = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<soap:Envelope xmlns:soap=""http://schemas.xmlsoap.org/soap/envelope/"">
  <soap:Body>
    <FECAESolicitar xmlns=""http://ar.gov.afip.dif.FEV1/"">
      <Auth><Token>{token}</Token><Sign>{sign}</Sign><Cuit>{cuit}</Cuit></Auth>
      <FeCAEReq>
        <FeCabReq><CantReg>1</CantReg><PtoVta>{ptoVta}</PtoVta><CbteTipo>{cbteTipo}</CbteTipo></FeCabReq>
        <FeDetReq>
          <FECAEDetRequest>
            <Concepto>1</Concepto>
            <DocTipo>{docTipo}</DocTipo>
            <DocNro>{docNro}</DocNro>
            <CbteDesde>{cbteNro}</CbteDesde>
            <CbteHasta>{cbteNro}</CbteHasta>
            <CbteFch>{fecha:yyyyMMdd}</CbteFch>
            <ImpTotal>{impTotal.ToString("0.00", inv)}</ImpTotal>
            <ImpTotConc>0.00</ImpTotConc>
            <ImpNeto>{impNeto.ToString("0.00", inv)}</ImpNeto>
            <ImpOpEx>{impExento.ToString("0.00", inv)}</ImpOpEx>
            <ImpTrib>{impTrib.ToString("0.00", inv)}</ImpTrib>
            <ImpIVA>{impIva.ToString("0.00", inv)}</ImpIVA>
            <MonId>PES</MonId>
            <MonCotiz>1</MonCotiz>
            <CondicionIVAReceptorId>{condicionIvaReceptorId}</CondicionIVAReceptorId>
            {asocXml}
            {tributosXml}
            {ivaXml}
          </FECAEDetRequest>
        </FeDetReq>
      </FeCAEReq>
    </FECAESolicitar>
  </soap:Body>
</soap:Envelope>";

        var client = _httpFactory.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Post, produccion ? WsfeProdUrl : WsfeHomoUrl)
        {
            Content = new StringContent(soap, Encoding.UTF8, "text/xml")
        };
        req.Headers.Add("SOAPAction", "http://ar.gov.afip.dif.FEV1/FECAESolicitar");
        using var resp = await client.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var xml = await resp.Content.ReadAsStringAsync(ct);
        var doc = XDocument.Parse(xml);

        var resultado = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Resultado")?.Value;
        var cae = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "CAE")?.Value ?? "";
        var vtoStr = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "CAEFchVto")?.Value ?? "";
        var msgs = string.Join(" | ", doc.Descendants().Where(e => e.Name.LocalName == "Msg").Select(e => e.Value));

        if (resultado != "A" || string.IsNullOrWhiteSpace(cae))
            throw new AfipRechazoException($"ARCA/AFIP rechazó el comprobante: {msgs}");

        var vto = DateOnly.ParseExact(vtoStr, "yyyyMMdd", inv);
        return (cae, vto, string.IsNullOrWhiteSpace(msgs) ? null : msgs);
    }
}
