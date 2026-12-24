using System.Security.Cryptography;
using System.Formats.Asn1;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SistemaAlmacen;

/// Etapa 3 de la factura electrónica: identificarse ante ARCA y consultar el último comprobante.
/// Conexión con ARCA en el entorno elegido (prueba o producción).
internal static class ArcaConexion
{
    private static string UrlWsaa => ArcaEntorno.UrlWsaa;
    private static string UrlWsfe => ArcaEntorno.UrlWsfe;
    private const string EspacioWsfe = "http://ar.gov.ar/afip/dif/FEV1/";
    private const string Servicio = "wsfe";
    public const int FacturaC = 11, NotaCreditoC = 13;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(40) };

    public static string RutaCertificado => ArcaEntorno.RutaCertificado;

    private static string RutaAcceso(string carpetaPrograma) => Path.Combine(carpetaPrograma, "arca", ArcaEntorno.ArchivoAcceso);

    public record Acceso(string Token, string Sign, DateTimeOffset Vence);

    // ---------- Firma ----------

    public static string ArmarPedidoAcceso(DateTimeOffset ahora)
    {
        string Hora(DateTimeOffset t) => t.ToString("yyyy-MM-dd'T'HH:mm:sszzz");
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
               "<loginTicketRequest version=\"1.0\"><header>" +
               $"<uniqueId>{ahora.ToUnixTimeSeconds()}</uniqueId>" +
               $"<generationTime>{Hora(ahora.AddMinutes(-10))}</generationTime>" +
               $"<expirationTime>{Hora(ahora.AddMinutes(10))}</expirationTime>" +
               $"</header><service>{Servicio}</service></loginTicketRequest>";
    }

    /// Firma el pedido con el certificado y la clave privada (formato CMS) y lo devuelve en base64.
    /// Se arma a mano con las herramientas de .NET para no depender de paquetes extra.
    public static string Firmar(string pedido, string certificadoPem, string clavePem)
    {
        var cert = X509Certificate2.CreateFromPem(certificadoPem);
        using var rsa = RSA.Create();
        rsa.ImportFromPem(clavePem);
        if (!cert.GetRSAPublicKey()!.ExportParameters(false).Modulus!
                .SequenceEqual(rsa.ExportParameters(false).Modulus!))
            throw new CryptographicException("El certificado no corresponde a la clave privada.");

        byte[] contenido = Encoding.UTF8.GetBytes(pedido);
        const string Sha256 = "2.16.840.1.101.3.4.2.1", Datos = "1.2.840.113549.1.7.1";

        void Algoritmo(AsnWriter w, string oid)
        {
            using (w.PushSequence()) { w.WriteObjectIdentifier(oid); w.WriteNull(); }
        }
        byte[] Atributo(string oid, Action<AsnWriter> valor)
        {
            var w = new AsnWriter(AsnEncodingRules.DER);
            using (w.PushSequence())
            {
                w.WriteObjectIdentifier(oid);
                using (w.PushSetOf()) valor(w);
            }
            return w.Encode();
        }
        var atributos = new[]
        {
            Atributo("1.2.840.113549.1.9.3", w => w.WriteObjectIdentifier(Datos)),
            Atributo("1.2.840.113549.1.9.4", w => w.WriteOctetString(SHA256.HashData(contenido)))
        };
        void Escribir(AsnWriter w, Asn1Tag? etiqueta)
        {
            using (etiqueta is { } t ? w.PushSetOf(t) : w.PushSetOf())
                foreach (var a in atributos) w.WriteEncodedValue(a);
        }

        // Lo que se firma son los atributos, con la etiqueta universal de conjunto.
        var paraFirmar = new AsnWriter(AsnEncodingRules.DER);
        Escribir(paraFirmar, null);
        byte[] firma = rsa.SignData(paraFirmar.Encode(), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        var cms = new AsnWriter(AsnEncodingRules.DER);
        using (cms.PushSequence())
        {
            cms.WriteObjectIdentifier("1.2.840.113549.1.7.2");   // signedData
            using (cms.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
            using (cms.PushSequence())
            {
                cms.WriteInteger(1);
                using (cms.PushSetOf()) Algoritmo(cms, Sha256);
                using (cms.PushSequence())
                {
                    cms.WriteObjectIdentifier(Datos);
                    using (cms.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
                        cms.WriteOctetString(contenido);
                }
                using (cms.PushSetOf(new Asn1Tag(TagClass.ContextSpecific, 0)))
                    cms.WriteEncodedValue(cert.RawData);
                using (cms.PushSetOf())
                using (cms.PushSequence())          // SignerInfo
                {
                    cms.WriteInteger(1);
                    using (cms.PushSequence())      // emisor + número de serie
                    {
                        cms.WriteEncodedValue(cert.IssuerName.RawData);
                        cms.WriteInteger(System.Numerics.BigInteger.Parse(
                            "0" + cert.SerialNumber, System.Globalization.NumberStyles.HexNumber));
                    }
                    Algoritmo(cms, Sha256);
                    Escribir(cms, new Asn1Tag(TagClass.ContextSpecific, 0));
                    Algoritmo(cms, "1.2.840.113549.1.1.1");
                    cms.WriteOctetString(firma);
                }
            }
        }
        return Convert.ToBase64String(cms.Encode());
    }

    // ---------- Acceso (WSAA) ----------

    public static async Task<Acceso> ObtenerAccesoAsync(string carpetaPrograma)
    {
        string guardado = RutaAcceso(carpetaPrograma);
        if (File.Exists(guardado))
        {
            try
            {
                var viejo = LeerAcceso(File.ReadAllText(guardado));
                if (viejo.Vence > DateTimeOffset.Now.AddMinutes(5)) return viejo;
            }
            catch { /* archivo dañado: se pide uno nuevo */ }
        }

        string rutaClave = Arca.RutaClave(carpetaPrograma);
        if (!File.Exists(rutaClave))
            throw new InvalidOperationException("Falta la clave privada. Primero generá el pedido de certificado.");
        if (!File.Exists(RutaCertificado))
            throw new InvalidOperationException("No encuentro el certificado. Guardalo como:\n" + RutaCertificado);

        string cms;
        try
        {
            cms = Firmar(ArmarPedidoAcceso(DateTimeOffset.Now),
                File.ReadAllText(RutaCertificado), File.ReadAllText(rutaClave));
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or AsnContentException)
        {
            throw new InvalidOperationException(
                "El certificado no coincide con la clave privada de este programa, o el archivo .crt está mal copiado.\n" +
                "Revisá que empiece con BEGIN CERTIFICATE y que sea el obtenido con el último pedido.\n\nDetalle: " + ex.Message);
        }

        string sobre =
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
            "<soapenv:Envelope xmlns:soapenv=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
            "xmlns:wsaa=\"http://wsaa.view.sua.dvadac.desein.afip.gov\"><soapenv:Header/><soapenv:Body>" +
            $"<wsaa:loginCms><wsaa:in0>{cms}</wsaa:in0></wsaa:loginCms></soapenv:Body></soapenv:Envelope>";
        var respuesta = await EnviarAsync(UrlWsaa, sobre, "");

        var texto = respuesta.Descendants().FirstOrDefault(e => e.Name.LocalName == "loginCmsReturn")?.Value
            ?? throw new InvalidOperationException("ARCA respondió algo inesperado al pedir el acceso.");
        var acceso = LeerAcceso(texto);
        Directory.CreateDirectory(Path.GetDirectoryName(guardado)!);
        File.WriteAllText(guardado, texto);
        return acceso;
    }

    public static Acceso LeerAcceso(string xml)
    {
        var doc = XDocument.Parse(xml);
        string Valor(string nombre) => doc.Descendants().FirstOrDefault(e => e.Name.LocalName == nombre)?.Value
            ?? throw new FormatException("Falta " + nombre);
        return new Acceso(Valor("token"), Valor("sign"), DateTimeOffset.Parse(Valor("expirationTime")));
    }

    // ---------- Consulta (WSFE) ----------

    public static async Task<string> ProbarAsync(string carpetaPrograma, string cuit, int puntoVenta)
    {
        cuit = Arca.ValidarCuit(cuit);
        if (puntoVenta < 1 || puntoVenta > 99999) throw new InvalidOperationException("El punto de venta no es válido.");

        var acceso = await ObtenerAccesoAsync(carpetaPrograma);
        string espacio = await EspacioAsync();

        // 1) ¿El servicio de facturación responde?
        var dummy = await LlamarWsfeAsync(espacio, "FEDummy", "");
        string Estado(string n) => dummy.Descendants().FirstOrDefault(e => e.Name.LocalName == n)?.Value ?? "?";
        string servicio = $"Servidores de ARCA: aplicación {Estado("AppServer")}, base {Estado("DbServer")}, autenticación {Estado("AuthServer")}.";

        // 2) Último número de Factura C de ese punto de venta
        string cuerpo =
            $"<Auth><Token>{acceso.Token}</Token><Sign>{acceso.Sign}</Sign><Cuit>{cuit}</Cuit></Auth>" +
            $"<PtoVta>{puntoVenta}</PtoVta><CbteTipo>{FacturaC}</CbteTipo>";
        var r = await LlamarWsfeAsync(espacio, "FECompUltimoAutorizado", cuerpo);
        var errores = r.Descendants().Where(e => e.Name.LocalName == "Err")
            .Select(e => $"{e.Elements().FirstOrDefault(x => x.Name.LocalName == "Code")?.Value}: " +
                         $"{e.Elements().FirstOrDefault(x => x.Name.LocalName == "Msg")?.Value}").ToList();
        if (errores.Count > 0)
            throw new InvalidOperationException("ARCA rechazó la consulta:\n" + string.Join("\n", errores));
        string numero = r.Descendants().FirstOrDefault(e => e.Name.LocalName == "CbteNro")?.Value
            ?? throw new InvalidOperationException("ARCA no devolvió el número de comprobante.");

        return $"Conexión correcta con ARCA (entorno de {ArcaEntorno.Nombre}).\n" + servicio +
               $"\nPunto de venta {puntoVenta}: último número de Factura C = {numero}.\n\n" +
               "No se emitió ninguna factura.";
    }

    // ---------- Facturar (etapa 4) ----------

    public record Autorizacion(bool Aprobada, string? Cae, DateTime? Vence, string Detalle);

    private static string Auth(Acceso a, string cuit) =>
        $"<Auth><Token>{a.Token}</Token><Sign>{a.Sign}</Sign><Cuit>{cuit}</Cuit></Auth>";

    private static List<string> Errores(XDocument r) => r.Descendants().Where(e => e.Name.LocalName == "Err")
        .Select(e => $"{e.Elements().FirstOrDefault(x => x.Name.LocalName == "Code")?.Value}: " +
                     $"{e.Elements().FirstOrDefault(x => x.Name.LocalName == "Msg")?.Value}").ToList();

    private static string Importe(decimal valor) => valor.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    /// Dirección que va dentro del código QR de la factura.
    public static string ArmarUrlQr(DateTime fecha, string cuit, int puntoVenta, long numero, decimal total, string cae, int tipo = FacturaC)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string json = "{\"ver\":1,\"fecha\":\"" + fecha.ToString("yyyy-MM-dd", inv) + "\",\"cuit\":" + cuit +
            ",\"ptoVta\":" + puntoVenta + ",\"tipoCmp\":" + tipo + ",\"nroCmp\":" + numero +
            ",\"importe\":" + total.ToString("0.##", inv) + ",\"moneda\":\"PES\",\"ctz\":1," +
            "\"tipoDocRec\":99,\"nroDocRec\":0,\"tipoCodAut\":\"E\",\"codAut\":" + cae + "}";
        return "https://www.afip.gob.ar/fe/qr/?p=" + Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
    }

    public static async Task<long> UltimoAsync(Acceso acceso, string cuit, int puntoVenta, int tipo = FacturaC)
    {
        string espacio = await EspacioAsync();
        var r = await LlamarWsfeAsync(espacio, "FECompUltimoAutorizado",
            Auth(acceso, cuit) + $"<PtoVta>{puntoVenta}</PtoVta><CbteTipo>{tipo}</CbteTipo>");
        var errores = Errores(r);
        if (errores.Count > 0) throw new InvalidOperationException("ARCA rechazó la consulta:\n" + string.Join("\n", errores));
        return long.Parse(r.Descendants().First(e => e.Name.LocalName == "CbteNro").Value);
    }

    /// Cuerpo del pedido de Factura C a consumidor final (sin IVA discriminado: monotributo).
    public static string ArmarSolicitud(string cuit, Acceso acceso, int puntoVenta, long numero, DateTime fecha, decimal total,
        int tipo = FacturaC, long? facturaOriginal = null) =>
        Auth(acceso, cuit) +
        "<FeCAEReq><FeCabReq><CantReg>1</CantReg>" +
        $"<PtoVta>{puntoVenta}</PtoVta><CbteTipo>{tipo}</CbteTipo></FeCabReq><FeDetReq><FECAEDetRequest>" +
        "<Concepto>1</Concepto><DocTipo>99</DocTipo><DocNro>0</DocNro>" +
        $"<CbteDesde>{numero}</CbteDesde><CbteHasta>{numero}</CbteHasta><CbteFch>{fecha:yyyyMMdd}</CbteFch>" +
        $"<ImpTotal>{Importe(total)}</ImpTotal><ImpTotConc>0.00</ImpTotConc><ImpNeto>{Importe(total)}</ImpNeto>" +
        "<ImpOpEx>0.00</ImpOpEx><ImpTrib>0.00</ImpTrib><ImpIVA>0.00</ImpIVA>" +
        "<MonId>PES</MonId><MonCotiz>1</MonCotiz><CondicionIVAReceptorId>5</CondicionIVAReceptorId>" +
        // La nota de crédito indica a qué factura anula.
        (facturaOriginal is { } o
            ? $"<CbtesAsoc><CbteAsoc><Tipo>{FacturaC}</Tipo><PtoVta>{puntoVenta}</PtoVta><Nro>{o}</Nro><Cuit>{cuit}</Cuit></CbteAsoc></CbtesAsoc>"
            : "") +
        "</FECAEDetRequest></FeDetReq></FeCAEReq>";

    public static Autorizacion LeerSolicitud(XDocument r)
    {
        string? Texto(XElement? donde, string nombre) =>
            donde?.Descendants().FirstOrDefault(e => e.Name.LocalName == nombre)?.Value;
        var detalle = r.Descendants().FirstOrDefault(e => e.Name.LocalName == "FECAEDetResponse");
        var mensajes = Errores(r);
        mensajes.AddRange(r.Descendants().Where(e => e.Name.LocalName == "Obs").Select(e =>
            $"{e.Elements().FirstOrDefault(x => x.Name.LocalName == "Code")?.Value}: " +
            $"{e.Elements().FirstOrDefault(x => x.Name.LocalName == "Msg")?.Value}"));
        string? cae = Texto(detalle, "CAE");
        bool aprobada = Texto(detalle, "Resultado") == "A" && !string.IsNullOrWhiteSpace(cae);
        DateTime? vence = DateTime.TryParseExact(Texto(detalle, "CAEFchVto"), "yyyyMMdd",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var v) ? v : null;
        return new Autorizacion(aprobada, aprobada ? cae : null, aprobada ? vence : null, string.Join("\n", mensajes));
    }

    public static async Task<Autorizacion> SolicitarAsync(
        Acceso acceso, string cuit, int puntoVenta, long numero, DateTime fecha, decimal total,
        int tipo = FacturaC, long? facturaOriginal = null)
    {
        string espacio = await EspacioAsync();
        var r = await LlamarWsfeAsync(espacio, "FECAESolicitar",
            ArmarSolicitud(cuit, acceso, puntoVenta, numero, fecha, total, tipo, facturaOriginal));
        return LeerSolicitud(r);
    }

    /// Busca un comprobante ya emitido (para recuperarse de un corte de internet). Null si no existe.
    public static async Task<(string Cae, DateTime Vence, decimal Total)?> ConsultarAsync(
        Acceso acceso, string cuit, int puntoVenta, long numero, int tipo = FacturaC)
    {
        string espacio = await EspacioAsync();
        var r = await LlamarWsfeAsync(espacio, "FECompConsultar", Auth(acceso, cuit) +
            $"<FeCompConsReq><CbteTipo>{tipo}</CbteTipo><CbteNro>{numero}</CbteNro><PtoVta>{puntoVenta}</PtoVta></FeCompConsReq>");
        string? Texto(string n) => r.Descendants().FirstOrDefault(e => e.Name.LocalName == n)?.Value;
        string? cae = Texto("CodAutorizacion");
        if (string.IsNullOrWhiteSpace(cae)) return null;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return (cae, DateTime.ParseExact(Texto("FchVto")!, "yyyyMMdd", inv),
                decimal.Parse(Texto("ImpTotal")!, inv));
    }

    private static async Task<string> EspacioAsync()
    {
        try
        {
            string wsdl = await Http.GetStringAsync(UrlWsfe + "?WSDL");
            var m = Regex.Match(wsdl, "targetNamespace=\"([^\"]+)\"");
            if (m.Success) return m.Groups[1].Value;
        }
        catch { /* se usa el valor conocido */ }
        return EspacioWsfe;
    }

    private static Task<XDocument> LlamarWsfeAsync(string espacio, string operacion, string cuerpo)
    {
        string sobre =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<soap:Envelope xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\"><soap:Body>" +
            $"<{operacion} xmlns=\"{espacio}\">{cuerpo}</{operacion}></soap:Body></soap:Envelope>";
        return EnviarAsync(UrlWsfe, sobre, espacio + operacion);
    }

    // ---------- Envío ----------

    private static async Task<XDocument> EnviarAsync(string url, string sobre, string accion)
    {
        using var pedido = new HttpRequestMessage(HttpMethod.Post, url)
        { Content = new StringContent(sobre, Encoding.UTF8, "text/xml") };
        pedido.Headers.Add("SOAPAction", "\"" + accion + "\"");
        string texto;
        try
        {
            using var respuesta = await Http.SendAsync(pedido);
            texto = await respuesta.Content.ReadAsStringAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException(
                "No se pudo comunicar con ARCA. Revisá la conexión a internet de esta PC.\n\nDetalle: " + ex.Message);
        }

        XDocument doc;
        try { doc = XDocument.Parse(texto); }
        catch { throw new InvalidOperationException("ARCA respondió algo que no se entiende:\n" + Recortar(texto)); }

        var falla = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "faultstring")?.Value;
        if (falla != null) throw new InvalidOperationException(Explicar(falla));
        return doc;
    }

    private static string Recortar(string texto) => texto.Length <= 300 ? texto : texto[..300] + "...";

    /// Traduce los errores más comunes de ARCA a algo que se pueda resolver.
    public static string Explicar(string falla)
    {
        string causa =
            falla.Contains("alreadyAuthenticated") ? "ARCA ya entregó un acceso vigente a este certificado y esta PC no lo tiene guardado. Esperá unos minutos y reintentá; si persiste, avisame." :
            falla.Contains("notAuthorized") || falla.Contains("no autorizado") ? "El certificado no tiene autorizado el servicio wsfe. Revisá en WSASS → Autorizaciones." :
            falla.Contains("cms.sign.invalid") || falla.Contains("cms.cert.untrusted") ? "El certificado no coincide con la clave privada de este programa. No generes otro pedido: volvé a pegar el pedido actual en WSASS." :
            falla.Contains("cms.cert.expired") ? "El certificado venció." :
            falla.Contains("generationTime") || falla.Contains("expirationTime") || falla.Contains("xml.generationTime") ? "La fecha u hora de esta PC está desfasada. Corregila en Windows (hora automática)." :
            "";
        return (causa == "" ? "ARCA devolvió un error." : causa) + "\n\nMensaje de ARCA: " + falla;
    }
}
