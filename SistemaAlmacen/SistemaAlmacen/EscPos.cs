using System.Drawing.Printing;
using System.Runtime.InteropServices;
using System.Text;

namespace SistemaAlmacen;

/// Impresión directa (ESC/POS) a una térmica de 80 mm, sin diálogo de Windows.
/// Usa la impresora de Windows solo como "tubo" (modo RAW): sirve la cola "Generic / Text Only".
internal static class EscPos
{
    private const int Columnas = 48;       // papel de 80 mm, fuente normal
    private const int AnchoPuntos = 576;   // 72 mm a 203 dpi
    private const string MarcaQr = "[QR]";

    /// Nombre de la impresora: impresora.txt (nombre=...) o "POS-80" si existe en Windows.
    public static string? Nombre()
    {
        string configurado = Ajustes.Valor("impresora.txt", "nombre");
        if (configurado != "") return configurado;
        foreach (string p in PrinterSettings.InstalledPrinters)
            if (p.Contains("POS", StringComparison.OrdinalIgnoreCase)) return p;   // POS-80, POS-80 (copia 1)...
        return null;
    }

    public static void Imprimir(string impresora, IReadOnlyList<string> lineas)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var codigos = Encoding.GetEncoding(858);   // español con acentos
        var b = new List<byte>();
        void Poner(params byte[] x) => b.AddRange(x);
        void Texto(string t) => b.AddRange(codigos.GetBytes(t));

        Poner(0x1B, 0x40);            // ESC @  iniciar
        Poner(0x1B, 0x74, 19);        // ESC t 19  página de códigos 858

        bool cabecera = true;
        int numero = 0;
        foreach (string linea in lineas)
        {
            numero++;
            if (linea.StartsWith(MarcaQr))
            {
                AgregarQr(b, linea[MarcaQr.Length..]);
                continue;
            }
            if (linea == LogoTicket.Marca)
            {
                AgregarLogo(b);
                continue;
            }
            bool titulo = numero == 1;
            bool total = linea.StartsWith("TOTAL");
            if (linea.StartsWith("Venta N.") || linea.StartsWith("Cierre N.")) cabecera = false;
            Poner(0x1B, 0x61, (byte)(cabecera ? 1 : 0));      // centrado en la cabecera
            if (titulo) Poner(0x1D, 0x21, 0x11);              // doble ancho y alto
            if (titulo || total) Poner(0x1B, 0x45, 1);        // negrita
            foreach (string parte in Partir(linea)) { Texto(parte); Poner(0x0A); }
            if (titulo || total) Poner(0x1B, 0x45, 0);
            if (titulo) Poner(0x1D, 0x21, 0x00);
        }
        Poner(0x1B, 0x61, 0);
        Poner(0x1B, 0x64, 4);         // avanzar 4 líneas
        Poner(0x1D, 0x56, 0x42, 0x00); // corte parcial
        Spooler.EnviarRaw(impresora, b.ToArray());
    }

    private static IEnumerable<string> Partir(string linea)
    {
        if (linea.Length <= Columnas) { yield return linea; yield break; }
        for (int i = 0; i < linea.Length; i += Columnas)
            yield return linea.Substring(i, Math.Min(Columnas, linea.Length - i));
    }

    // El logo se manda como imagen (GS v 0), en negro y sin fondo, centrado.
    private static void AgregarLogo(List<byte> b)
    {
        using var logo = LogoTicket.Negro(Math.Min(440, AnchoPuntos));   // tamaño original: nítido en 203 dpi
        int alto = logo.Height;
        int bytesFila = AnchoPuntos / 8;
        int izq = (AnchoPuntos - logo.Width) / 2;
        var datos = new byte[bytesFila * alto];
        for (int y = 0; y < alto; y++)
            for (int x = 0; x < logo.Width; x++)
            {
                if (logo.GetPixel(x, y).A < 90) continue;   // fondo: no se imprime
                int px = izq + x;
                datos[y * bytesFila + px / 8] |= (byte)(0x80 >> (px % 8));
            }
        b.AddRange(new byte[] { 0x1B, 0x61, 0x01 });
        b.AddRange(new byte[] { 0x1D, 0x76, 0x30, 0x00,
            (byte)(bytesFila & 255), (byte)(bytesFila >> 8), (byte)(alto & 255), (byte)(alto >> 8) });
        b.AddRange(datos);
        b.AddRange(new byte[] { 0x0A, 0x1B, 0x61, 0x00 });
    }

    // El QR se manda como imagen (GS v 0): funciona en cualquier térmica ESC/POS.
    private static void AgregarQr(List<byte> b, string url)
    {
        var m = QrCode.Crear(url);
        int n = m.GetLength(0);
        int modulo = Math.Max(2, Math.Min(5, 360 / (n + 8)));   // puntos por módulo
        int lado = (n + 8) * modulo;                              // con 4 módulos de margen
        int alto = lado;
        int bytesFila = AnchoPuntos / 8;
        int izq = (AnchoPuntos - lado) / 2;
        var datos = new byte[bytesFila * alto];
        for (int y = 0; y < alto; y++)
            for (int x = 0; x < lado; x++)
            {
                int fila = y / modulo - 4, col = x / modulo - 4;
                if (fila < 0 || col < 0 || fila >= n || col >= n || !m[fila, col]) continue;
                int px = izq + x;
                datos[y * bytesFila + px / 8] |= (byte)(0x80 >> (px % 8));
            }
        b.AddRange(new byte[] { 0x1B, 0x61, 0x01 });
        b.AddRange(new byte[] { 0x1D, 0x76, 0x30, 0x00,
            (byte)(bytesFila & 255), (byte)(bytesFila >> 8), (byte)(alto & 255), (byte)(alto >> 8) });
        b.AddRange(datos);
        b.AddRange(new byte[] { 0x0A, 0x1B, 0x61, 0x00 });
    }

    private static class Spooler
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DocInfo
        {
            [MarshalAs(UnmanagedType.LPWStr)] public string Nombre;
            [MarshalAs(UnmanagedType.LPWStr)] public string? Salida;
            [MarshalAs(UnmanagedType.LPWStr)] public string Tipo;
        }

        [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool OpenPrinter(string nombre, out IntPtr manejador, IntPtr predeterminados);
        [DllImport("winspool.drv", SetLastError = true)] private static extern bool ClosePrinter(IntPtr h);
        [DllImport("winspool.drv", EntryPoint = "StartDocPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int StartDocPrinter(IntPtr h, int nivel, ref DocInfo doc);
        [DllImport("winspool.drv", SetLastError = true)] private static extern bool EndDocPrinter(IntPtr h);
        [DllImport("winspool.drv", SetLastError = true)] private static extern bool StartPagePrinter(IntPtr h);
        [DllImport("winspool.drv", SetLastError = true)] private static extern bool EndPagePrinter(IntPtr h);
        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool WritePrinter(IntPtr h, byte[] datos, int largo, out int escritos);

        public static void EnviarRaw(string impresora, byte[] datos)
        {
            if (!OpenPrinter(impresora, out var h, IntPtr.Zero))
                throw new InvalidOperationException($"No se encontró la impresora \"{impresora}\" en Windows.");
            try
            {
                var doc = new DocInfo { Nombre = "Ticket", Salida = null, Tipo = "RAW" };
                if (StartDocPrinter(h, 1, ref doc) == 0) throw Error("iniciar el documento");
                try
                {
                    if (!StartPagePrinter(h)) throw Error("iniciar la página");
                    if (!WritePrinter(h, datos, datos.Length, out int escritos) || escritos != datos.Length)
                        throw Error("enviar los datos");
                    EndPagePrinter(h);
                }
                finally { EndDocPrinter(h); }
            }
            finally { ClosePrinter(h); }
        }

        private static InvalidOperationException Error(string paso) =>
            new($"No se pudo {paso} en la impresora (código {Marshal.GetLastWin32Error()}).");
    }
}
