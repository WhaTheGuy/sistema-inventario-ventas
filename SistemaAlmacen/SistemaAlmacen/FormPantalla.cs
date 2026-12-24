using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace SistemaAlmacen;

/// Pantalla de carga animada (al entrar) y de despedida (al salir).
internal sealed class FormPantalla : Form
{
    private readonly System.Windows.Forms.Timer reloj = new() { Interval = 30 };
    private readonly Image logo = Logo.Imagen();
    private readonly Func<Action<string>, Task>? trabajo;
    private readonly int minimoMs;
    private volatile string mensaje;
    private int paso;
    private bool saliendo;

    /// Muestra la pantalla; si hay trabajo, lo ejecuta mientras tanto. Se cierra sola con un fundido.
    public static void Mostrar(string mensaje, int minimoMs, Func<Action<string>, Task>? trabajo = null)
    {
        using var pantalla = new FormPantalla(mensaje, minimoMs, trabajo);
        Application.Run(pantalla);
    }

    private FormPantalla(string mensaje, int minimoMs, Func<Action<string>, Task>? trabajo)
    {
        this.mensaje = mensaje;
        this.minimoMs = minimoMs;
        this.trabajo = trabajo;
        DoubleBuffered = true;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(560, 380);
        BackColor = Tema.Fondo;
        ShowInTaskbar = false;
        TopMost = true;
        Opacity = 0;
        using (var contorno = Redondeado(new Rectangle(0, 0, Width, Height), 22)) Region = new Region(contorno);

        reloj.Tick += (_, _) =>
        {
            paso++;
            if (saliendo)
            {
                Opacity -= 0.1;
                if (Opacity <= 0.05) { reloj.Stop(); Close(); return; }
            }
            else if (Opacity < 1) Opacity = Math.Min(1, Opacity + 0.08);
            Invalidate();
        };
        Shown += async (_, _) => await Ejecutar();
        reloj.Start();
    }

    private async Task Ejecutar()
    {
        var cronometro = Stopwatch.StartNew();
        try { if (trabajo != null) await trabajo(texto => mensaje = texto); }
        catch { /* si algo falla, el programa lo muestra después */ }
        int falta = minimoMs - (int)cronometro.ElapsedMilliseconds;
        if (falta > 0) await Task.Delay(falta);
        saliendo = true;
    }

    private static GraphicsPath Redondeado(Rectangle r, int radio)
    {
        int d = radio * 2;
        var camino = new GraphicsPath();
        camino.AddArc(r.X, r.Y, d, d, 180, 90);
        camino.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        camino.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        camino.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        camino.CloseFigure();
        return camino;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        // Marco fino
        using (var marco = new Pen(Tema.Linea, 2))
        using (var camino = Redondeado(new Rectangle(1, 1, Width - 3, Height - 3), 21))
            g.DrawPath(marco, camino);

        // Logo, con una pequeña "respiración"
        float latido = 1f + 0.015f * (float)Math.Sin(paso / 14.0);
        int ancho = (int)(240 * latido);
        int alto = (int)(ancho * (double)logo.Height / logo.Width);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(logo, (Width - ancho) / 2, 40 + (int)((240 * latido - 240) * -0.2f), ancho, alto);

        var centro = new StringFormat { Alignment = StringAlignment.Center };
        using (var letra = Tema.Letra(11))
            g.DrawString("Almacén & Fiambrería", letra, new SolidBrush(Tema.Suave),
                new RectangleF(0, 40 + alto + 6, Width, 28), centro);

        // Círculo de puntos que gira
        const int puntos = 12;
        int cx = Width / 2, cy = 290;
        for (int i = 0; i < puntos; i++)
        {
            double angulo = (i / (double)puntos) * Math.PI * 2 - Math.PI / 2;
            int distancia = ((paso / 2) - i + puntos * 100) % puntos;   // 0 = punto más brillante
            int brillo = Math.Max(40, 255 - distancia * 20);
            float radio = 3.2f + (puntos - distancia) * 0.12f;
            using var pincel = new SolidBrush(Color.FromArgb(brillo, brillo, brillo));
            float x = cx + (float)Math.Cos(angulo) * 20, y = cy + (float)Math.Sin(angulo) * 20;
            g.FillEllipse(pincel, x - radio, y - radio, radio * 2, radio * 2);
        }

        using (var letra = Tema.Letra(10.5f))
            g.DrawString(mensaje, letra, new SolidBrush(Tema.Texto),
                new RectangleF(0, 328, Width, 28), centro);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { reloj.Dispose(); logo.Dispose(); }
        base.Dispose(disposing);
    }
}
