using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace SistemaAlmacen;

/// Formas redondeadas dibujadas a mano (el aspecto "tarjeta" del diseño nuevo).
internal static class Formas
{
    public static GraphicsPath Redondo(Rectangle r, int radio, bool izq = true, bool der = true)
    {
        int d = Math.Max(2, radio * 2);
        var p = new GraphicsPath();
        if (izq) p.AddArc(r.Left, r.Top, d, d, 180, 90); else p.AddLine(r.Left, r.Top, r.Left, r.Top);
        if (der) p.AddArc(r.Right - d, r.Top, d, d, 270, 90); else p.AddLine(r.Right, r.Top, r.Right, r.Top);
        if (der) p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); else p.AddLine(r.Right, r.Bottom, r.Right, r.Bottom);
        if (izq) p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90); else p.AddLine(r.Left, r.Bottom, r.Left, r.Bottom);
        p.CloseFigure();
        return p;
    }

    /// Dibuja el texto centrado y, al lado, la tecla de atajo en letra más chica.
    public static void TextoConAtajo(Graphics g, string texto, string atajo, Font fuente, Color color, Rectangle r)
    {
        var banderas = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        using var chica = new Font(fuente.FontFamily, Math.Max(8.5f, fuente.Size * 0.72f), FontStyle.Regular);
        var a = TextRenderer.MeasureText(g, texto, fuente, Size.Empty, banderas);
        var b = TextRenderer.MeasureText(g, atajo, chica, Size.Empty, banderas);
        const int hueco = 8;
        int x = r.X + Math.Max(0, (r.Width - a.Width - hueco - b.Width) / 2);
        int y = r.Y + (r.Height - a.Height) / 2;
        TextRenderer.DrawText(g, texto, fuente, new Point(x, y), color, banderas);
        TextRenderer.DrawText(g, atajo, chica, new Point(x + a.Width + hueco, y + a.Height - b.Height - 1),
            Color.FromArgb(170, color), banderas | TextFormatFlags.PreserveGraphicsClipping);
    }

    public static Color Variar(Color c)
    {
        // Más claro si el color es oscuro; más oscuro si es muy claro (para el "pasar el mouse").
        bool claro = (c.R + c.G + c.B) / 3 > 190;
        int paso = claro ? -22 : 18;
        return Color.FromArgb(c.A, Math.Clamp(c.R + paso, 0, 255), Math.Clamp(c.G + paso, 0, 255), Math.Clamp(c.B + paso, 0, 255));
    }
}

/// Botón con esquinas redondeadas, sin borde, que se aclara al pasar el mouse.
internal class BotonRedondo : Button
{
    private bool encima;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Radio { get; set; } = 12;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ConPunto { get; set; }     // puntito a la izquierda (menú lateral)
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Activo { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Atajo { get; set; } = "";    // tecla en chico al lado del texto (ej. F12)
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Borde { get; set; } = Color.Empty;   // solo contorno, si se indica

    public BotonRedondo()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
    }

    protected override void OnMouseEnter(EventArgs e) { encima = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { encima = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnBackColorChanged(EventArgs e) { base.OnBackColorChanged(e); Invalidate(); }
    protected override void OnForeColorChanged(EventArgs e) { base.OnForeColorChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Color.Black);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        Color fondo = Enabled ? BackColor : Color.FromArgb(40, 40, 40);
        if (encima && Enabled) fondo = Formas.Variar(fondo);
        using (var ruta = Formas.Redondo(r, Radio))
        {
            using (var pincel = new SolidBrush(fondo)) g.FillPath(pincel, ruta);
            if (!Borde.IsEmpty) using (var lapiz = new Pen(Borde)) g.DrawPath(lapiz, ruta);
        }

        if (Focused && ShowFocusCues)
        {
            using var marco = Formas.Redondo(r, Radio);
            using var verde = new Pen(Tema.Acento, 2);
            g.DrawPath(verde, marco);
        }

        int izquierda = Padding.Left;
        if (ConPunto)
        {
            using var punto = new SolidBrush(Activo ? Tema.Verde : Color.FromArgb(74, 74, 74));
            g.FillEllipse(punto, 16, Height / 2 - 3, 7, 7);
            izquierda += 22;
        }
        var texto = new Rectangle(izquierda, 0, Width - izquierda - Padding.Right, Height);
        var color = Enabled ? ForeColor : Tema.Suave;
        if (Atajo != "")
        {
            Formas.TextoConAtajo(g, Text, Atajo, Font, color, texto);
            return;
        }
        var banderas = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        bool izq = TextAlign is ContentAlignment.MiddleLeft or ContentAlignment.TopLeft or ContentAlignment.BottomLeft;
        banderas |= izq ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter;
        TextRenderer.DrawText(g, Text, Font, texto, color, banderas);
    }
}

/// Opción tipo botón (Efectivo / Digital) con esquinas redondeadas.
internal class RadioPastilla : RadioButton
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Radio { get; set; } = 14;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Atajo { get; set; } = "";

    public RadioPastilla()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Appearance = Appearance.Button;
        FlatStyle = FlatStyle.Flat;
    }

    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Color.Black);
        var r = new Rectangle(1, 1, Width - 3, Height - 3);
        Color fondo = Checked ? Color.White : BackColor;
        using (var ruta = Formas.Redondo(r, Radio))
        {
            using (var pincel = new SolidBrush(fondo)) g.FillPath(pincel, ruta);
            if (!Checked) using (var lapiz = new Pen(Tema.Linea, 2)) g.DrawPath(lapiz, ruta);
        }
        var color = Checked ? Color.Black : Tema.Texto;
        if (Atajo != "") Formas.TextoConAtajo(g, Text, Atajo, Font, color, ClientRectangle);
        else TextRenderer.DrawText(g, Text, Font, ClientRectangle, color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

/// Campo de texto con borde redondeado y la tecla de atajo a la derecha.
internal class CampoRedondo : Panel
{
    private readonly TextBox caja;
    private readonly string atajo;
    private bool foco;

    public CampoRedondo(TextBox caja, string atajo)
    {
        this.caja = caja;
        this.atajo = atajo;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
               | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = 64;
        BackColor = Tema.Fondo;
        caja.Dock = DockStyle.None;
        caja.BorderStyle = BorderStyle.None;
        caja.BackColor = Tema.Panel;
        caja.ForeColor = Tema.Texto;
        Controls.Add(caja);
        caja.Enter += (_, _) => { foco = true; Invalidate(); };
        caja.Leave += (_, _) => { foco = false; Invalidate(); };
        Click += (_, _) => caja.Focus();
        Resize += (_, _) => Acomodar();
        Acomodar();
    }

    private void Acomodar()
    {
        int alto = caja.PreferredHeight;
        caja.SetBounds(20, Math.Max(0, (Height - alto) / 2), Math.Max(10, Width - 20 - 104), alto);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Tema.Fondo);
        var r = new Rectangle(1, 1, Width - 3, Height - 3);
        using var ruta = Formas.Redondo(r, 14);
        using (var relleno = new SolidBrush(Tema.Panel)) g.FillPath(relleno, ruta);
        using (var lapiz = new Pen(foco ? Tema.Verde : Tema.Linea, 2)) g.DrawPath(lapiz, ruta);
        using var negrita = Tema.Letra(11, true);
        TextRenderer.DrawText(g, atajo, negrita, new Rectangle(Width - 104, 0, 92, Height),
            foco ? Tema.Verde : Tema.Suave,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

/// Fondo redondeado para agrupar contenido (la lista de la venta).
internal class TarjetaRedonda : Panel
{
    public TarjetaRedonda()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
               | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Tema.Panel;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Tema.Fondo);
        using var ruta = Formas.Redondo(new Rectangle(0, 0, Width - 1, Height - 1), 14);
        using var relleno = new SolidBrush(BackColor);
        g.FillPath(relleno, ruta);
    }
}

/// Tarjeta del menú lateral: estado de la caja, vendedor y ARCA (solo informa).
internal class TarjetaCaja : Control
{
    private string estado = "", detalle = "", arca = "";
    private Color colorEstado = Tema.Suave, colorArca = Tema.Suave;

    public TarjetaCaja()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
               | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    public void Mostrar(string estado, Color colorEstado, string detalle, string arca, Color colorArca)
    {
        (this.estado, this.colorEstado, this.detalle) = (estado, colorEstado, detalle);
        (this.arca, this.colorArca) = (arca, colorArca);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Color.Black);
        using (var ruta = Formas.Redondo(new Rectangle(0, 0, Width - 1, Height - 1), 10))
        using (var relleno = new SolidBrush(Color.FromArgb(22, 22, 22)))
            g.FillPath(relleno, ruta);

        using var fuerte = Tema.Letra(10, true);
        using var normal = Tema.Letra(9.5f);
        int margen = LogicalToDeviceUnits(12), y = LogicalToDeviceUnits(10);
        void Linea(string texto, Font fuente, Color color)
        {
            int alto = fuente.Height + LogicalToDeviceUnits(3);
            TextRenderer.DrawText(g, texto, fuente, new Rectangle(margen, y, Width - margen * 2, alto), color,
                TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            y += alto;
        }
        Linea("●  " + estado, fuerte, colorEstado);
        Linea(detalle, normal, Tema.Suave);
        Linea(arca, fuerte, colorArca);
    }
}


/// Etiqueta con forma de pastilla (estado de la caja en la barra inferior).
internal class Pastilla : Control
{
    private string texto = "";
    private Color fondo = Tema.Secundario, letra = Tema.Texto;

    public Pastilla()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
               | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = Tema.Letra(10, true);
    }

    public void Mostrar(string texto, Color letra, Color fondo)
    {
        (this.texto, this.letra, this.fondo) = (texto, letra, fondo);
        Width = TextRenderer.MeasureText(texto, Font).Width + LogicalToDeviceUnits(30);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Color.Black);
        using (var ruta = Formas.Redondo(new Rectangle(0, 0, Width - 1, Height - 1), Height / 2))
        using (var relleno = new SolidBrush(fondo))
            g.FillPath(relleno, ruta);
        TextRenderer.DrawText(g, texto, Font, new Rectangle(0, 0, Width, Height), letra,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

/// Círculo con la inicial del vendedor (barra inferior).
internal class Avatar : Control
{
    private string letra = "?";
    private Color color = Tema.Suave;

    public Avatar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
               | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    public void Mostrar(string nombre, Color color)
    {
        letra = string.IsNullOrWhiteSpace(nombre) ? "?" : nombre.Trim()[..1].ToUpperInvariant();
        this.color = color;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Color.Black);
        using (var relleno = new SolidBrush(color))
            g.FillEllipse(relleno, 0, 0, Width - 1, Height - 1);
        using var fuente = Tema.Letra(13, true);
        TextRenderer.DrawText(g, letra, fuente, new Rectangle(0, 0, Width, Height), Color.FromArgb(26, 26, 26),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}
