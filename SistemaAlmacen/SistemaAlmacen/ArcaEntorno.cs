namespace SistemaAlmacen;

/// Prueba o producción: direcciones, archivos y punto de venta de cada entorno.
/// En producción las facturas son REALES.
internal static class ArcaEntorno
{
    public static bool Produccion => Ajustes.Valor("arca.txt", "entorno") == "PRODUCCION";
    public static string Nombre => Produccion ? "PRODUCCION" : "PRUEBA";

    public static string UrlWsaa => Produccion
        ? "https://wsaa.afip.gov.ar/ws/services/LoginCms"
        : "https://wsaahomo.afip.gov.ar/ws/services/LoginCms";

    public static string UrlWsfe => Produccion
        ? "https://servicios1.afip.gov.ar/wsfev1/service.asmx"
        : "https://wswhomo.afip.gov.ar/wsfev1/service.asmx";

    public static string Alias => Produccion ? "almacenproduccion" : "almacenprueba";
    private static string Sufijo => Produccion ? "produccion" : "prueba";

    public static string ArchivoClave => Sufijo + ".key";
    public static string ArchivoAcceso => Produccion ? "acceso_wsfe_produccion.xml" : "acceso_wsfe.xml";

    private static string CarpetaDocumentos => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Almacen", "ARCA");
    public static string RutaCertificado => Path.Combine(CarpetaDocumentos, $"certificado_{Sufijo}.crt");
    public static string RutaPedido => Path.Combine(CarpetaDocumentos, $"pedido_{Sufijo}.csr");

    /// Punto de venta del entorno actual. En producción debe cargarse a propósito.
    public static int PuntoVenta
    {
        get
        {
            string texto = Ajustes.Valor("arca.txt", Produccion ? "ptovta_prod" : "ptovta");
            if (int.TryParse(texto, out var n) && n > 0) return n;
            if (Produccion) throw new InvalidOperationException("Cargá el punto de venta de producción en Configuración.");
            return 1;
        }
    }
}
