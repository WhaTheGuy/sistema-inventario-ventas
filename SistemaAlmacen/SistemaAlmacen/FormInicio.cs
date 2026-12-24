using System.Drawing.Drawing2D;
using System.Globalization;

namespace SistemaAlmacen;

/// Dibujo común de las pantallas de inicio (todo en pantalla completa, fondo oscuro).
internal static class PintarInicio
{
    private static readonly CultureInfo Es = new("es-AR");
    private const TextFormatFlags Base = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
    public const TextFormatFlags Centro = Base | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
    public const TextFormatFlags Izquierda = Base | TextFormatFlags.Left | TextFormatFlags.VerticalCenter;
    public const TextFormatFlags Derecha = Base | TextFormatFlags.Right | TextFormatFlags.VerticalCenter;

    public static Font Letra(float px, bool negrita = false) =>
        new("Segoe UI", Math.Max(6, px), negrita ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);

    public static GraphicsPath Redondo(RectangleF r, float radio)
    {
        float d = Math.Max(2, radio * 2);
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void Logo(Graphics g, Image logo, float centroX, float arriba, float alto)
    {
        float ancho = alto * logo.Width / logo.Height;
        g.DrawImage(logo, centroX - ancho / 2, arriba, ancho, alto);
    }

    public static string Fecha()
    {
        string texto = DateTime.Now.ToString("dddd d 'de' MMMM · HH:mm", Es);
        return char.ToUpper(texto[0], Es) + texto[1..];
    }

    /// Pie de pantalla: "Caja 1 · cerrada" a la izquierda y la fecha y hora a la derecha.
    public static void Pie(Graphics g, Size tamaño, string estado, Color colorEstado)
    {
        float H = tamaño.Height;
        using var fuente = Letra(H * 0.0195f);
        int margen = (int)(tamaño.Width * 0.025f);
        var franja = new Rectangle(margen, (int)(H * 0.925f), tamaño.Width - margen * 2, (int)(H * 0.06f));

        string izquierda = estado == "" ? $"Caja {Ajustes.NumeroCaja}" : $"Caja {Ajustes.NumeroCaja} ·";
        TextRenderer.DrawText(g, izquierda, fuente, franja, Tema.Suave, Izquierda);
        if (estado != "")
        {
            int ancho = TextRenderer.MeasureText(g, izquierda, fuente, Size.Empty, Base).Width + (int)(fuente.Size * 0.4f);
            TextRenderer.DrawText(g, estado, fuente,
                new Rectangle(franja.X + ancho, franja.Y, franja.Width - ancho, franja.Height), colorEstado, Izquierda);
        }
        TextRenderer.DrawText(g, Fecha(), fuente, franja, Tema.Suave, Derecha);
    }
}

/// Primera pantalla: saludo y botón para abrir la caja.
internal class FormInicio : Form
{
    private readonly Image logo = Logo.Imagen();
    private readonly System.Windows.Forms.Timer reloj = new() { Interval = 15_000 };
    private Rectangle zonaAbrir, zonaEntrar;
    private bool sobreAbrir, sobreEntrar;

    public FormInicio()
    {
        Text = "La Mendocina - Almacén & Fiambrería";
        Size = new Size(1200, 700);
        MinimumSize = new Size(1000, 640);
        StartPosition = FormStartPosition.CenterScreen;
        WindowState = FormWindowState.Maximized;
        BackColor = Tema.Fondo;
        DoubleBuffered = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        reloj.Tick += (_, _) => Invalidate();
        reloj.Start();
        FormClosed += (_, _) => { reloj.Dispose(); logo.Dispose(); };
    }

    private static string Saludo()
    {
        int hora = DateTime.Now.Hour;
        return hora >= 6 && hora < 12 ? "¡Buen día!" : hora >= 12 && hora < 20 ? "¡Buenas tardes!" : "¡Buenas noches!";
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        float W = ClientSize.Width, H = ClientSize.Height;
        bool abierta = EstadoCaja();

        // Tarjeta centrada como en la maqueta: logo, estado de la caja y los botones.
        float ancho = Math.Min(W - 40, Math.Max(440, H * 0.67f));
        float s = ancho / 520f, pad = 32 * s, hueco = 18 * s, separacion = 10 * s;
        float logoAncho = Math.Min(260 * s, ancho - pad * 2);
        float logoAlto = logoAncho * logo.Height / logo.Width;
        float altoEstado = 62 * s, altoBoton = 52 * s;
        int botones = abierta ? 1 : 2;
        float alto = pad + logoAlto + hueco + altoEstado + hueco + botones * altoBoton + (botones - 1) * separacion + pad;
        var tarjeta = new RectangleF((W - ancho) / 2, Math.Max(20, (H - alto) / 2), ancho, alto);

        using (var ruta = PintarInicio.Redondo(tarjeta, 16 * s))
        using (var pincel = new SolidBrush(Tema.Panel))
            g.FillPath(pincel, ruta);

        float y = tarjeta.Y + pad;
        PintarInicio.Logo(g, logo, W / 2, y, logoAlto);
        y += logoAlto + hueco;

        var caja = new RectangleF(tarjeta.X + pad, y, ancho - pad * 2, altoEstado);
        using (var ruta = PintarInicio.Redondo(caja, 10 * s))
        using (var pincel = new SolidBrush(Color.FromArgb(36, 36, 36)))
            g.FillPath(pincel, ruta);
        using (var titulo = PintarInicio.Letra(14 * s, true))
            TextRenderer.DrawText(g, abierta ? "Caja abierta" : "Caja cerrada", titulo,
                Rectangle.Round(new RectangleF(caja.X, caja.Y + 8 * s, caja.Width, 24 * s)),
                abierta ? Tema.Verde : Tema.Rojo, PintarInicio.Centro);
        using (var detalle = PintarInicio.Letra(12 * s))
            TextRenderer.DrawText(g, detalleEstado, detalle,
                Rectangle.Round(new RectangleF(caja.X, caja.Y + 32 * s, caja.Width, 22 * s)),
                Tema.Suave, PintarInicio.Centro);
        y += altoEstado + hueco;

        zonaEntrar = Rectangle.Empty;
        zonaAbrir = Rectangle.Round(new RectangleF(tarjeta.X + pad, y, ancho - pad * 2, altoBoton));
        Boton(g, zonaAbrir, abierta ? "Entrar al programa" : "Abrir caja", "Enter", s, true, sobreAbrir);
        if (!abierta)
        {
            y += altoBoton + separacion;
            zonaEntrar = Rectangle.Round(new RectangleF(tarjeta.X + pad, y, ancho - pad * 2, altoBoton));
            Boton(g, zonaEntrar, "Entrar sin abrir la caja", "Esc", s, false, sobreEntrar);
        }
    }

    private static void Boton(Graphics g, Rectangle r, string texto, string atajo, float s, bool principal, bool encima)
    {
        Color relleno = principal ? (encima ? Color.FromArgb(247, 184, 98) : Tema.Acento)
                                  : (encima ? Color.FromArgb(48, 48, 48) : Color.FromArgb(38, 38, 38));
        Color letra = principal ? Tema.Oscuro : Tema.Texto;
        using (var ruta = PintarInicio.Redondo(r, 10 * s))
        {
            using (var pincel = new SolidBrush(relleno)) g.FillPath(pincel, ruta);
            if (!principal) using (var lapiz = new Pen(Color.FromArgb(85, 85, 85), Math.Max(1, s))) g.DrawPath(lapiz, ruta);
        }
        using var grande = PintarInicio.Letra(16 * s, principal);
        using var chica = PintarInicio.Letra(11 * s);
        var a = TextRenderer.MeasureText(g, texto, grande, Size.Empty, TextFormatFlags.NoPadding);
        var b = TextRenderer.MeasureText(g, atajo, chica, Size.Empty, TextFormatFlags.NoPadding);
        int separacion = (int)(8 * s);
        int x = r.X + (r.Width - (a.Width + separacion + b.Width)) / 2;
        int cy = r.Y + r.Height / 2;
        TextRenderer.DrawText(g, texto, grande, new Point(x, cy - a.Height / 2), letra, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, atajo, chica, new Point(x + a.Width + separacion, cy - b.Height / 2 + (int)(2 * s)),
            Color.FromArgb(150, letra), TextFormatFlags.NoPadding);
    }

    // Se consulta pocas veces (la pantalla se redibuja con el reloj, no con cada movimiento del mouse).
    private DateTime ultimaConsulta = DateTime.MinValue;
    private bool ultimoEstado;
    private string detalleEstado = "";
    private bool EstadoCaja()
    {
        if (DateTime.Now - ultimaConsulta < TimeSpan.FromSeconds(10)) return ultimoEstado;
        try
        {
            ultimoEstado = Caja.EstaAbierta();
            detalleEstado = Caja.TextoEstadoInicio();
        }
        catch { }
        ultimaConsulta = DateTime.Now;
        return ultimoEstado;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        bool a = zonaAbrir.Contains(e.Location), b = zonaEntrar.Contains(e.Location);
        if (a != sobreAbrir || b != sobreEntrar)
        {
            sobreAbrir = a;
            sobreEntrar = b;
            Cursor = a || b ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            if (zonaAbrir.Contains(e.Location)) Abrir();
            else if (zonaEntrar.Contains(e.Location)) DialogResult = DialogResult.Ignore;
        }
        base.OnMouseClick(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Enter) { Abrir(); return true; }
        if (keyData == Keys.Escape) { if (!EstadoCaja()) DialogResult = DialogResult.Ignore; return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void Abrir()
    {
        try
        {
            // Con la caja ya abierta solo hay que identificarse.
            if (EstadoCaja())
            {
                if (Sesion.Iniciar(this, "¿Quién sos?", pantallaInicio: true)) DialogResult = DialogResult.OK;
                return;
            }
            Caja.Abrir(this, desdeInicio: true);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        bool abierta = false;
        try { abierta = Caja.EstaAbierta(); } catch { }
        ultimaConsulta = DateTime.MinValue;
        if (abierta) DialogResult = DialogResult.OK;
        else Invalidate();
    }
}

/// Elegir quién está en la caja: tarjeta con un botón por vendedor, sobre toda la ventana.
internal class SelectorVendedor : Form
{
    private readonly string titulo;
    private readonly List<string> opciones;
    private readonly Image logo = Logo.Imagen();
    private int elegido;
    private RectangleF[] zonas = Array.Empty<RectangleF>();
    public int Resultado { get; private set; } = -1;

    private SelectorVendedor(string titulo, List<string> opciones)
    {
        this.titulo = titulo;
        this.opciones = opciones;
        Text = titulo;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = Tema.Fondo;
        DoubleBuffered = true;
        FormClosed += (_, _) => logo.Dispose();
    }

    /// Devuelve la posición elegida, o -1 si se cancela.
    public static int Mostrar(IWin32Window? dueño, string titulo, IEnumerable<string> opciones)
    {
        using var f = new SelectorVendedor(titulo, opciones.ToList());
        var principal = (dueño as Control)?.TopLevelControl;
        f.Bounds = principal is Form ventana ? ventana.RectangleToScreen(ventana.ClientRectangle)
            : principal != null ? principal.Bounds : Screen.PrimaryScreen!.Bounds;
        f.ShowDialog(dueño);
        return f.Resultado;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        float W = ClientSize.Width, H = ClientSize.Height;
        int n = Math.Max(1, opciones.Count);

        PintarInicio.Logo(g, logo, W / 2, H * 0.11f, H * 0.14f);

        float gap = H * 0.012f, pad = H * 0.04f, altoTitulo = H * 0.07f, altoAyuda = H * 0.06f;
        float alto = Math.Min(H * 0.075f, (H * 0.5f - n * gap) / n);
        float anchoTarjeta = Math.Min(W - 40, Math.Max(560, W * 0.33f));
        float altoTarjeta = pad + altoTitulo + n * (alto + gap) + altoAyuda + pad * 0.4f;
        float arriba = Math.Min(H * 0.30f, H * 0.92f - altoTarjeta);
        var tarjeta = new RectangleF((W - anchoTarjeta) / 2, Math.Max(H * 0.27f, arriba), anchoTarjeta, altoTarjeta);

        using (var ruta = PintarInicio.Redondo(tarjeta, H * 0.03f))
        using (var pincel = new SolidBrush(Tema.Panel))
            g.FillPath(pincel, ruta);

        using (var fuente = PintarInicio.Letra(H * 0.032f, true))
            TextRenderer.DrawText(g, titulo, fuente,
                Rectangle.Round(new RectangleF(tarjeta.X + pad, tarjeta.Y + pad * 0.6f, tarjeta.Width - pad * 2, altoTitulo)),
                Tema.Texto, PintarInicio.Izquierda);

        zonas = new RectangleF[opciones.Count];
        using var numero = PintarInicio.Letra(H * 0.02f, true);
        using var nombre = PintarInicio.Letra(H * 0.03f, true);
        for (int i = 0; i < opciones.Count; i++)
        {
            var r = new RectangleF(tarjeta.X + pad, tarjeta.Y + pad + altoTitulo + i * (alto + gap), tarjeta.Width - pad * 2, alto);
            zonas[i] = r;
            using var ruta = PintarInicio.Redondo(r, alto * 0.3f);
            using (var relleno = new SolidBrush(Tema.Fondo)) g.FillPath(relleno, ruta);
            using (var borde = new Pen(i == elegido ? Color.FromArgb(160, 160, 160) : Tema.Linea, 3)) g.DrawPath(borde, ruta);
            float x = r.X + alto * 0.35f;
            TextRenderer.DrawText(g, (i + 1).ToString(), numero,
                Rectangle.Round(new RectangleF(x, r.Y, H * 0.04f, r.Height)), Tema.Suave, PintarInicio.Izquierda);
            TextRenderer.DrawText(g, opciones[i], nombre,
                Rectangle.Round(new RectangleF(x + H * 0.045f, r.Y, r.Width - alto, r.Height)), Tema.Texto, PintarInicio.Izquierda);
        }

        using (var fuente = PintarInicio.Letra(H * 0.02f))
            TextRenderer.DrawText(g, "Clic, o flechas y Enter", fuente,
                Rectangle.Round(new RectangleF(tarjeta.X, tarjeta.Bottom - altoAyuda - pad * 0.3f, tarjeta.Width, altoAyuda)),
                Tema.Suave, PintarInicio.Centro);

        PintarInicio.Pie(g, ClientSize, "", Tema.Suave);
    }

    private int Zona(Point p)
    {
        for (int i = 0; i < zonas.Length; i++)
            if (zonas[i].Contains(p)) return i;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int i = Zona(e.Location);
        Cursor = i >= 0 ? Cursors.Hand : Cursors.Default;
        if (i >= 0 && i != elegido) { elegido = i; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        int i = Zona(e.Location);
        if (e.Button == MouseButtons.Left && i >= 0) Elegir(i);
        base.OnMouseClick(e);
    }

    private void Elegir(int i)
    {
        Resultado = i;
        DialogResult = DialogResult.OK;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        int n = opciones.Count;
        switch (keyData)
        {
            case Keys.Down: elegido = (elegido + 1) % n; Invalidate(); return true;
            case Keys.Up: elegido = (elegido + n - 1) % n; Invalidate(); return true;
            case Keys.Enter: Elegir(elegido); return true;
            case Keys.Escape: Resultado = -1; DialogResult = DialogResult.Cancel; return true;
        }
        int numero = keyData >= Keys.D1 && keyData <= Keys.D9 ? keyData - Keys.D0
                   : keyData >= Keys.NumPad1 && keyData <= Keys.NumPad9 ? keyData - Keys.NumPad0 : 0;
        if (numero >= 1 && numero <= n) { Elegir(numero - 1); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
