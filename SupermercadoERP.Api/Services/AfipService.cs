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

public sealed class AfipRechazoException : InvalidOperationException
{
    public AfipRechazoException(string message) : base(message) { }
}

public record CertificadoPfxInfo(
    bool Existe,
    bool Valido,
    string? Sujeto,
    DateTimeOffset? ValidoDesde,
    DateTimeOffset? ValidoHasta,
    int? DiasParaVencer,
    string Detalle
);

public record DiagnosticoArcaResultado(
    bool Ok,
    string Modo,
    int PuntoVenta,
    string Cuit,
    CertificadoPfxInfo Certificado,
    bool WsaaOk,
    bool WsfeOk,
    long? UltimoComprobanteAutorizado,
    short TipoComprobanteConsultado,
    string Mensaje
);

public class AfipService
{
    private readonly IConfiguration _config;
    private readonly IAfipSoapTransport _soapTransport;
    private readonly SecretProtector _secrets;

    private const string WsaaHomoUrl = "https://wsaahomo.afip.gov.ar/ws/services/LoginCms";
    private const string WsaaProdUrl = "https://wsaa.afip.gov.ar/ws/services/LoginCms";
    private const string WsfeHomoUrl = "https://wswhomo.afip.gov.ar/wsfev1/service.asmx";
    private const string WsfeProdUrl = "https://servicios1.afip.gov.ar/wsfev1/service.asmx";

    public AfipService(
        IConfiguration config,
        IHttpClientFactory httpFactory,
        SecretProtector secrets,
        IAfipSoapTransport? soapTransport = null)
    {
        _config = config;
        _secrets = secrets;
        _soapTransport = soapTransport ?? new HttpAfipSoapTransport(httpFactory, config);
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

    public static int MapearAlicuotaIvaAfipId(decimal ivaPct) => ivaPct switch
    {
        21m => 5,
        10.5m => 4,
        27m => 6,
        5m => 8,
        2.5m => 9,
        _ => 5
    };

    public static (decimal Neto, decimal Iva, decimal Exento, decimal Tributos, Dictionary<int, (decimal BaseImp, decimal Importe)> Alicuotas)
        CalcularDesgloseIva(
            string condEmisor,
            IReadOnlyList<(decimal MontoFinal, decimal IvaPct, decimal ImpInternoPct)> lineas,
            decimal totalEsperado)
    {
        var totalRed = Math.Round(totalEsperado, 2, MidpointRounding.AwayFromZero);
        var alicuotas = new Dictionary<int, (decimal BaseImp, decimal Importe)>();

        if (condEmisor != "RESPONSABLE_INSCRIPTO")
            return (totalRed, 0m, 0m, 0m, alicuotas);

        decimal impNeto = 0m, impIva = 0m, impExento = 0m, impTributos = 0m;

        foreach (var (montoBruto, ivaPct, impIntPct) in lineas)
        {
            var sub = Math.Round(montoBruto, 2, MidpointRounding.AwayFromZero);
            if (sub <= 0m) continue;

            if (ivaPct <= 0m)
            {
                if (impIntPct <= 0m)
                {
                    impExento += sub;
                }
                else
                {
                    var baseEx = Math.Round(sub / (1m + (impIntPct / 100m)), 2, MidpointRounding.AwayFromZero);
                    impExento += baseEx;
                    impTributos += Math.Round(sub - baseEx, 2, MidpointRounding.AwayFromZero);
                }
                continue;
            }

            var factor = 1m + (ivaPct / 100m) + (impIntPct / 100m);
            var baseItem = Math.Round(sub / factor, 2, MidpointRounding.AwayFromZero);
            var ivaItem = Math.Round(baseItem * (ivaPct / 100m), 2, MidpointRounding.AwayFromZero);
            var tribItem = impIntPct > 0m
                ? Math.Round(sub - baseItem - ivaItem, 2, MidpointRounding.AwayFromZero)
                : 0m;

            if (impIntPct <= 0m)
            {
                var lineDiff = Math.Round(sub - (baseItem + ivaItem), 2, MidpointRounding.AwayFromZero);
                if (lineDiff != 0m)
                    baseItem += lineDiff;
            }

            impNeto += baseItem;
            impIva += ivaItem;
            impTributos += tribItem;

            var idAfip = MapearAlicuotaIvaAfipId(ivaPct);
            if (!alicuotas.TryGetValue(idAfip, out var cur)) cur = (0m, 0m);
            alicuotas[idAfip] = (cur.BaseImp + baseItem, cur.Importe + ivaItem);
        }

        var suma = impNeto + impIva + impExento + impTributos;
        var diff = Math.Round(totalRed - suma, 2, MidpointRounding.AwayFromZero);
        if (diff != 0m)
        {
            if (alicuotas.Count > 0)
            {
                var maxKey = alicuotas.OrderByDescending(kv => kv.Value.BaseImp).First().Key;
                var cur = alicuotas[maxKey];
                alicuotas[maxKey] = (cur.BaseImp + diff, cur.Importe);
                impNeto += diff;
            }
            else if (impExento > 0m)
            {
                impExento += diff;
            }
            else
            {
                impNeto += diff;
            }
        }

        return (impNeto, impIva, impExento, impTributos, alicuotas);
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

    public static CertificadoPfxInfo InspeccionarCertificadoPfx(string? pfxPath, string? pfxPassword)
    {
        if (string.IsNullOrWhiteSpace(pfxPath))
            return new CertificadoPfxInfo(false, false, null, null, null, null, "No hay ruta de certificado .pfx configurada.");

        if (!File.Exists(pfxPath))
            return new CertificadoPfxInfo(false, false, null, null, null, null, $"No se encontró el archivo .pfx en '{pfxPath}'.");

        try
        {
            using var cert = X509CertificateLoader.LoadPkcs12FromFile(pfxPath, pfxPassword ?? string.Empty);
            var ahora = DateTimeOffset.UtcNow;
            var desde = new DateTimeOffset(cert.NotBefore.ToUniversalTime(), TimeSpan.Zero);
            var hasta = new DateTimeOffset(cert.NotAfter.ToUniversalTime(), TimeSpan.Zero);
            var dias = (int)Math.Floor((hasta - ahora).TotalDays);

            if (!cert.HasPrivateKey)
                return new CertificadoPfxInfo(true, false, cert.Subject, desde, hasta, dias, "El archivo .pfx no contiene clave privada (necesaria para firmar WSAA).");

            if (ahora < desde)
                return new CertificadoPfxInfo(true, false, cert.Subject, desde, hasta, dias, $"El certificado aún no está vigente (inicia el {desde.ToLocalTime():dd/MM/yyyy}).");

            if (ahora > hasta)
                return new CertificadoPfxInfo(true, false, cert.Subject, desde, hasta, dias, $"Certificado VENCIDO el {hasta.ToLocalTime():dd/MM/yyyy}. Generá y cargá uno nuevo en ARCA.");

            var aviso = dias <= 30
                ? $"Certificado válido pero vence pronto ({hasta.ToLocalTime():dd/MM/yyyy}, quedan {dias} días)."
                : $"Certificado válido hasta {hasta.ToLocalTime():dd/MM/yyyy} ({dias} días restantes).";

            return new CertificadoPfxInfo(true, true, cert.Subject, desde, hasta, dias, aviso);
        }
        catch (Exception ex)
        {
            return new CertificadoPfxInfo(true, false, null, null, null, null, $"No se pudo abrir el .pfx (revisá la contraseña o formato): {ex.Message}");
        }
    }

    public async Task<DiagnosticoArcaResultado> ProbarConfiguracionArcaAsync(CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync(ct);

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
            if (!await r.ReadAsync(ct))
                throw new InvalidOperationException("No existe configuración fiscal.");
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

        short tipoPrueba = condEmisor == "RESPONSABLE_INSCRIPTO" ? (short)6 : (short)11;
        var certInfo = InspeccionarCertificadoPfx(pfxPath, pfxPass);

        if (!long.TryParse(cuitStr, out var cuitEmisor) || cuitStr.Length != 11)
        {
            return new DiagnosticoArcaResultado(
                false, modoAfip, puntoVenta, cuitStr, certInfo, false, false, null, tipoPrueba,
                "El CUIT del emisor debe tener 11 dígitos numéricos.");
        }

        if (string.Equals(modoAfip, "SIMULADO", StringComparison.OrdinalIgnoreCase))
        {
            var msgSim = certInfo.Existe
                ? $"Modo SIMULADO activo (no se conecta a ARCA). Estado del .pfx cargado: {certInfo.Detalle}"
                : "Modo SIMULADO activo (sin validez fiscal). Para probar contra ARCA real, cargá tu .pfx y cambiá a HOMOLOGACION o PRODUCCION.";
            return new DiagnosticoArcaResultado(
                true, modoAfip, puntoVenta, cuitStr, certInfo, false, false, null, tipoPrueba, msgSim);
        }

        if (!certInfo.Valido)
        {
            return new DiagnosticoArcaResultado(
                false, modoAfip, puntoVenta, cuitStr, certInfo, false, false, null, tipoPrueba,
                $"Error en certificado .pfx: {certInfo.Detalle}");
        }

        var esProd = string.Equals(modoAfip, "PRODUCCION", StringComparison.OrdinalIgnoreCase);
        string tk, sg;
        try
        {
            (tk, sg) = await AsegurarWsaaAsync(conn, wsaaToken, wsaaSign, wsaaExp, pfxPath, pfxPass, esProd, ct);
        }
        catch (Exception ex)
        {
            return new DiagnosticoArcaResultado(
                false, modoAfip, puntoVenta, cuitStr, certInfo, false, false, null, tipoPrueba,
                $"Certificado OK, pero falló la autenticación WSAA ({modoAfip}): {ex.Message}");
        }

        try
        {
            var ultimo = await ConsultarUltimoAutorizadoAsync(tk, sg, cuitEmisor, puntoVenta, tipoPrueba, esProd, ct);
            var letraTxt = tipoPrueba == 6 ? "Factura B" : "Factura C";
            return new DiagnosticoArcaResultado(
                true, modoAfip, puntoVenta, cuitStr, certInfo, true, true, ultimo, tipoPrueba,
                $"Conexión ARCA ({modoAfip}) OK · {certInfo.Detalle} · PV {puntoVenta:D4} ({letraTxt}): último autorizado #{ultimo}.");
        }
        catch (Exception ex)
        {
            return new DiagnosticoArcaResultado(
                false, modoAfip, puntoVenta, cuitStr, certInfo, true, false, null, tipoPrueba,
                $"Autenticación WSAA OK, pero falló la consulta WSFE al Punto de Venta {puntoVenta:D4}: {ex.Message}");
        }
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

        // 3. Leer venta y cliente receptor (verificar estado COMPLETADA)
        decimal subtotalVenta, totalVenta;
        string estadoVenta;
        string condReceptor = "CONSUMIDOR_FINAL";
        short docTipo = 99;
        long docNro = 0;

        await using (var cmd = new NpgsqlCommand(@"
            SELECT v.subtotal, v.total, v.estado, COALESCE(c.condicion_iva, 'CONSUMIDOR_FINAL'),
                   COALESCE(c.tipo_documento_afip, 99), COALESCE(c.dni_cuit, '')
            FROM public.ventas v
            LEFT JOIN public.clientes c ON c.id = v.cliente_id
            WHERE v.id = @vid;", conn))
        {
            cmd.Parameters.AddWithValue("vid", ventaId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new KeyNotFoundException($"Venta #{ventaId} no encontrada.");
            subtotalVenta = r.GetDecimal(0);
            totalVenta = r.GetDecimal(1);
            estadoVenta = r.GetString(2);
            condReceptor = r.GetString(3);
            docTipo = r.GetInt16(4);
            var docDigits = new string(r.GetString(5).Where(char.IsDigit).ToArray());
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

        if (!string.Equals(estadoVenta, "COMPLETADA", StringComparison.OrdinalIgnoreCase))
            throw new AfipRechazoException($"No se puede emitir factura fiscal porque la venta #{ventaId} está en estado {estadoVenta}.");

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

        // 4. Desglose de IVA por alícuota desde venta_detalles + productos (aplicando descuento general proporcional)
        var factorDescuento = subtotalVenta > 0m ? (totalVenta / subtotalVenta) : 1m;
        var lineasVenta = new List<(decimal MontoFinal, decimal IvaPct, decimal ImpInternoPct)>();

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
                var subEfectivo = Math.Round(r.GetDecimal(0) * factorDescuento, 2, MidpointRounding.AwayFromZero);
                lineasVenta.Add((subEfectivo, r.GetDecimal(1), r.GetDecimal(2)));
            }
        }

        var (impNeto, impIva, impExento, impTributos, alicuotas) = CalcularDesgloseIva(condEmisor, lineasVenta, totalVenta);

        var (tipoCmp, letra) = ResolverTipoComprobante(condEmisor, condReceptor, esNotaCredito: false);
        var fechaHoy = DateOnly.FromDateTime(DateTime.Today);

        return await EjecutarEmisionBlindadaAsync(
            conn, ventaId, devolucionId: null, compAsociadoId: null, cbteAsoc: null,
            cuitEmisor, puntoVenta, tipoCmp, letra, modoAfip,
            pfxPath, pfxPass, wsaaToken, wsaaSign, wsaaExp,
            docTipo, docNro, condReceptor, fechaHoy,
            totalVenta, impNeto, impIva, impExento, impTributos, alicuotas,
            estadoVentaFinal: "FACTURADA", origTotalParaNc: null, ct);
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

        var origTotalFactura = impTotal;
        var lineasNc = new List<(decimal MontoFinal, decimal IvaPct, decimal ImpInternoPct)>();

        if (devolucionId.HasValue)
        {
            decimal totalDevDb;
            await using (var cmdDev = new NpgsqlCommand(@"
                SELECT total_reintegrado
                FROM public.devoluciones
                WHERE id = @did AND venta_id = @vid;", conn))
            {
                cmdDev.Parameters.AddWithValue("did", devolucionId.Value);
                cmdDev.Parameters.AddWithValue("vid", ventaId);
                var objDev = await cmdDev.ExecuteScalarAsync(ct);
                if (objDev is null || objDev == DBNull.Value)
                    throw new KeyNotFoundException($"No se encontró la devolución #{devolucionId.Value} para la venta #{ventaId}.");
                totalDevDb = Convert.ToDecimal(objDev);
            }

            impTotal = (montoParcial.HasValue && montoParcial.Value > 0m) ? montoParcial.Value : totalDevDb;

            await using (var cmdDet = new NpgsqlCommand(@"
                SELECT dd.monto_reintegrado,
                       COALESCE(vd_iva.iva_porcentaje, p.iva_porcentaje, 21.00),
                       COALESCE(p.impuesto_interno_porcentaje, 0.00)
                FROM public.devolucion_detalles dd
                INNER JOIN public.productos p ON p.id = dd.producto_id
                LEFT JOIN (
                    SELECT producto_id, MAX(iva_porcentaje) AS iva_porcentaje
                    FROM public.venta_detalles
                    WHERE venta_id = @vid
                    GROUP BY producto_id
                ) vd_iva ON vd_iva.producto_id = dd.producto_id
                WHERE dd.devolucion_id = @did;", conn))
            {
                cmdDet.Parameters.AddWithValue("vid", ventaId);
                cmdDet.Parameters.AddWithValue("did", devolucionId.Value);
                await using var rDet = await cmdDet.ExecuteReaderAsync(ct);
                while (await rDet.ReadAsync(ct))
                    lineasNc.Add((rDet.GetDecimal(0), rDet.GetDecimal(1), rDet.GetDecimal(2)));
            }
        }
        else
        {
            decimal subVenta = origTotalFactura;
            decimal totVenta = origTotalFactura;
            await using (var cmdV = new NpgsqlCommand("SELECT subtotal, total FROM public.ventas WHERE id = @vid;", conn))
            {
                cmdV.Parameters.AddWithValue("vid", ventaId);
                await using var rV = await cmdV.ExecuteReaderAsync(ct);
                if (await rV.ReadAsync(ct))
                {
                    subVenta = rV.GetDecimal(0);
                    totVenta = rV.GetDecimal(1);
                }
            }

            var factorDesc = subVenta > 0m ? (totVenta / subVenta) : 1m;
            if (montoParcial.HasValue && montoParcial.Value > 0m && montoParcial.Value < origTotalFactura)
            {
                factorDesc *= montoParcial.Value / origTotalFactura;
                impTotal = montoParcial.Value;
            }

            await using (var cmdDet = new NpgsqlCommand(@"
                SELECT vd.subtotal,
                       COALESCE(vd.iva_porcentaje, p.iva_porcentaje, 21.00),
                       COALESCE(p.impuesto_interno_porcentaje, 0.00)
                FROM public.venta_detalles vd
                INNER JOIN public.productos p ON p.id = vd.producto_id
                WHERE vd.venta_id = @vid;", conn))
            {
                cmdDet.Parameters.AddWithValue("vid", ventaId);
                await using var rDet = await cmdDet.ExecuteReaderAsync(ct);
                while (await rDet.ReadAsync(ct))
                {
                    var subEfec = Math.Round(rDet.GetDecimal(0) * factorDesc, 2, MidpointRounding.AwayFromZero);
                    lineasNc.Add((subEfec, rDet.GetDecimal(1), rDet.GetDecimal(2)));
                }
            }
        }

        // Respetar el mismo modo que la factura original si era SIMULADO
        var modoEfectivo = origModo == "SIMULADO" ? "SIMULADO" : modoAfip;
        var (tipoNc, letraNc) = ResolverTipoComprobante(condEmisor, condReceptor, esNotaCredito: true);
        var fechaHoy = DateOnly.FromDateTime(DateTime.Today);

        Dictionary<int, (decimal BaseImp, decimal Importe)> alicuotas;
        if (lineasNc.Count > 0)
        {
            (impNeto, impIva, impExento, impTrib, alicuotas) = CalcularDesgloseIva(condEmisor, lineasNc, impTotal);
        }
        else
        {
            if (montoParcial.HasValue && montoParcial.Value > 0m && montoParcial.Value < origTotalFactura)
            {
                (impNeto, impIva, impExento, impTrib, impTotal) = CalcularImportesProporcionalesNc(
                    impNeto, impIva, impExento, impTrib, origTotalFactura, montoParcial.Value);
            }
            alicuotas = new Dictionary<int, (decimal BaseImp, decimal Importe)>();
            if (impNeto > 0m && impIva > 0m && tipoNc != 13)
                alicuotas[5] = (impNeto, impIva);
        }

        if (tipoNc == 13)
            alicuotas.Clear();

        var esParcial = impTotal < origTotalFactura - 0.01m;

        return await EjecutarEmisionBlindadaAsync(
            conn, ventaId, devolucionId, origId, (origTipo, origPv, origNro),
            cuitEmisor, origPv, tipoNc, letraNc, modoEfectivo,
            pfxPath, pfxPass, wsaaToken, wsaaSign, wsaaExp,
            docTipo, docNro, condReceptor, fechaHoy,
            impTotal, impNeto, impIva, impExento, impTrib, alicuotas,
            estadoVentaFinal: esParcial ? "FACTURADA" : "ANULADA_NC",
            origTotalParaNc: origTotalFactura, ct);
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
        decimal? origTotalParaNc,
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
            var filtroTipo = !esNc
                ? "venta_id = @vid AND devolucion_id IS NULL AND comprobante_asociado_id IS NULL"
                : devolucionId.HasValue
                    ? "venta_id = @vid AND devolucion_id = @did AND comprobante_asociado_id IS NOT NULL"
                    : "venta_id = @vid AND devolucion_id IS NULL AND comprobante_asociado_id IS NOT NULL";

            // Re-verificar dentro del lock si otro hilo/caja ya lo aprobó
            await using (var chk = new NpgsqlCommand($@"
                SELECT id, tipo_comprobante_afip, letra, punto_venta, numero_comprobante, cae, cae_vencimiento,
                       importe_neto, importe_iva, importe_exento, importe_tributos, importe_total, qr_url, modo, resultado, observaciones
                FROM public.comprobantes_fiscales
                WHERE {filtroTipo} AND resultado = 'APROBADO'
                ORDER BY id DESC LIMIT 1;", conn))
            {
                chk.Parameters.AddWithValue("vid", ventaId);
                if (esNc && devolucionId.HasValue) chk.Parameters.AddWithValue("did", devolucionId.Value);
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
                if (esNc && devolucionId.HasValue) chkPend.Parameters.AddWithValue("did", devolucionId.Value);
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
                var caeSim = $"SIMULADO-{DateTime.UtcNow:yyyyMMddHHmmss}";
                var vtoSim = fechaHoy.AddDays(10);
                var obsSim = "DOCUMENTO NO VÁLIDO COMO FACTURA — Emitido en modo SIMULADO (sin validez fiscal ante ARCA).";
                var qrSim = string.Empty;

                var compIdSim = await InsertarComprobanteAsync(
                    conn, ventaId, devolucionId, compAsociadoId, tipoCmp, letra, puntoVenta, nroSim,
                    caeSim, vtoSim, fechaHoy, docTipo, docNro, condReceptor,
                    impNeto, impIva, impExento, impTributos, totalVenta, qrSim, modoAfip, "APROBADO", obsSim, ct);

                var estadoFinalSim = await ResolverEstadoFiscalFinalAsync(conn, ventaId, esNc, origTotalParaNc, estadoVentaFinal, ct);
                await ActualizarEstadoFiscalVentaAsync(conn, ventaId, estadoFinalSim, ct);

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
                    var estadoFinalRec1 = await ResolverEstadoFiscalFinalAsync(conn, ventaId, esNc, origTotalParaNc, estadoVentaFinal, ct);
                    await ActualizarEstadoFiscalVentaAsync(conn, ventaId, estadoFinalRec1, ct);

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
                var estadoFinalOk = await ResolverEstadoFiscalFinalAsync(conn, ventaId, esNc, origTotalParaNc, estadoVentaFinal, ct);
                await ActualizarEstadoFiscalVentaAsync(conn, ventaId, estadoFinalOk, ct);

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
                        var estadoFinalRec2 = await ResolverEstadoFiscalFinalAsync(conn, ventaId, esNc, origTotalParaNc, estadoVentaFinal, ct);
                        await ActualizarEstadoFiscalVentaAsync(conn, ventaId, estadoFinalRec2, ct);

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

    private static async Task<string> ResolverEstadoFiscalFinalAsync(
        NpgsqlConnection conn, long ventaId, bool esNc, decimal? origTotalParaNc, string estadoPorDefecto, CancellationToken ct)
    {
        if (!esNc || !origTotalParaNc.HasValue || origTotalParaNc.Value <= 0m)
            return estadoPorDefecto;

        await using var cmd = new NpgsqlCommand(@"
            SELECT COALESCE(SUM(importe_total), 0)
            FROM public.comprobantes_fiscales
            WHERE venta_id = @vid
              AND comprobante_asociado_id IS NOT NULL
              AND resultado = 'APROBADO';", conn);
        cmd.Parameters.AddWithValue("vid", ventaId);
        var sumNc = Convert.ToDecimal(await cmd.ExecuteScalarAsync(ct));
        return sumNc >= origTotalParaNc.Value - 0.01m ? "ANULADA_NC" : "FACTURADA";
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

        var xml = await _soapTransport.EnviarSoapAsync(produccion ? WsaaProdUrl : WsaaHomoUrl, "", soap, ct);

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

        var xml = await _soapTransport.EnviarSoapAsync(
            produccion ? WsfeProdUrl : WsfeHomoUrl,
            "http://ar.gov.afip.dif.FEV1/FECompUltimoAutorizado",
            soap,
            ct);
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

        var xml = await _soapTransport.EnviarSoapAsync(
            produccion ? WsfeProdUrl : WsfeHomoUrl,
            "http://ar.gov.afip.dif.FEV1/FECompConsultar",
            soap,
            ct);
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

        var xml = await _soapTransport.EnviarSoapAsync(
            produccion ? WsfeProdUrl : WsfeHomoUrl,
            "http://ar.gov.afip.dif.FEV1/FECAESolicitar",
            soap,
            ct);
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
