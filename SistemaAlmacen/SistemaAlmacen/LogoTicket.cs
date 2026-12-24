using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace SistemaAlmacen;

/// El logo para el papel: todo en negro y sin fondo (tinta sobre papel blanco).
internal static class LogoTicket
{
    /// Una línea del ticket con esta marca se imprime como el logo.
    public const string Marca = "[LOGO]";

    /// Logo en negro con el fondo transparente, al ancho pedido (en puntos).
    public static Bitmap Negro(int ancho)
    {
        using var origen = Logo.Imagen();
        int alto = Math.Max(1, (int)Math.Round(ancho * (double)origen.Height / origen.Width));
        using var escalado = new Bitmap(ancho, alto, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(escalado))
        {
            g.Clear(Color.Transparent);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(origen, 0, 0, ancho, alto);
        }
        var negro = new Bitmap(ancho, alto, PixelFormat.Format32bppArgb);
        for (int y = 0; y < alto; y++)
            for (int x = 0; x < ancho; x++)
                negro.SetPixel(x, y, Color.FromArgb(escalado.GetPixel(x, y).A, 0, 0, 0));
        return negro;
    }
}
