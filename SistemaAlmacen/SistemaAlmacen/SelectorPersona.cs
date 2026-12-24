using System.Drawing.Drawing2D;

namespace SistemaAlmacen;

/// Ventana para elegir quién está en la caja: un botón por persona, con su rol al lado.
internal class SelectorPersona : Form
{
    private readonly List<FilaPersona> filas = new();
    private int elegido;
    public int Resultado { get; private set; } = -1;

    private SelectorPersona(string titulo, IList<(string Nombre, string Nota)> opciones)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        BackColor = Color.FromArgb(42, 42, 42);
        ForeColor = Tema.Texto;
        Font = Tema.Letra(10);
        DoubleBuffered = true;

        int pad = LogicalToDeviceUnits(20), hueco = LogicalToDeviceUnits(8);
        int ancho = LogicalToDeviceUnits(380), contenido = ancho - pad * 2;
        int alto = LogicalToDeviceUnits(44);

        var rotulo = new Label
        {
            Text = titulo, Location = new Point(pad, pad), Size = new Size(contenido, LogicalToDeviceUnits(28)),
            Font = Tema.Letra(12, true), ForeColor = Tema.Texto, BackColor = BackColor,
            TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true
        };
        Controls.Add(rotulo);

        int y = rotulo.Bottom + LogicalToDeviceUnits(10);
        for (int i = 0; i < opciones.Count; i++)
        {
            int posicion = i;
            var fila = new FilaPersona(opciones[i].Nombre, opciones[i].Nota)
                { Location = new Point(pad, y), Size = new Size(contenido, alto) };
            fila.MouseEnter += (_, _) => Marcar(posicion);
            fila.Click += (_, _) => Elegir(posicion);
            filas.Add(fila);
            Controls.Add(fila);
            y += alto + hueco;
        }

        var cancelar = Tema.Boton("Cancelar");
        cancelar.Size = new Size(contenido, LogicalToDeviceUnits(40));
        cancelar.Location = new Point(pad, y + LogicalToDeviceUnits(2));
        cancelar.Margin = Padding.Empty;
        cancelar.Click += (_, _) => { Resultado = -1; DialogResult = DialogResult.Cancel; };
        Controls.Add(cancelar);

        ClientSize = new Size(ancho, cancelar.Bottom + pad);
        Marcar(0);
    }

    /// Devuelve la posición elegida, o -1 si se cancela. Oscurece la ventana de atrás mientras está abierta.
    public static int Mostrar(IWin32Window? dueño, string titulo, IList<(string Nombre, string Nota)> opciones)
    {
        using var f = new SelectorPersona(titulo, opciones);
        var principal = (dueño as Control)?.TopLevelControl as Form;
        Velo? velo = null;
        try
        {
            if (principal != null && principal.Visible)
            {
                velo = new Velo(principal.RectangleToScreen(principal.ClientRectangle));
                velo.Show(principal);
            }
            f.ShowDialog(velo ?? dueño);
        }
        finally
        {
            velo?.Close();
            velo?.Dispose();
            principal?.Activate();
        }
        return f.Resultado;
    }

    /// Capa negra semitransparente que tapa la ventana de atrás (como en la maqueta).
    private class Velo : Form
    {
        public Velo(Rectangle zona)
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            BackColor = Color.Black;
            Opacity = 0.6;
            Bounds = zona;
        }

        protected override bool ShowWithoutActivation => true;
    }

    private void Marcar(int i)
    {
        if (filas.Count == 0) return;
        elegido = Math.Clamp(i, 0, filas.Count - 1);
        for (int k = 0; k < filas.Count; k++) filas[k].Marcada = k == elegido;
    }

    private void Elegir(int i)
    {
        Resultado = i;
        DialogResult = DialogResult.OK;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (Width <= 0 || Height <= 0) return;
        using var ruta = Formas.Redondo(new Rectangle(0, 0, Width, Height), LogicalToDeviceUnits(12));
        Region = new Region(ruta);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var ruta = Formas.Redondo(new Rectangle(0, 0, Width - 1, Height - 1), LogicalToDeviceUnits(12));
        using var lapiz = new Pen(Color.FromArgb(102, 102, 102), 1.5f);
        e.Graphics.DrawPath(lapiz, ruta);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Down: Marcar((elegido + 1) % filas.Count); return true;
            case Keys.Up: Marcar((elegido + filas.Count - 1) % filas.Count); return true;
            case Keys.Enter: Elegir(elegido); return true;
            case Keys.Escape: Resultado = -1; DialogResult = DialogResult.Cancel; return true;
        }
        int numero = keyData >= Keys.D1 && keyData <= Keys.D9 ? keyData - Keys.D0
                   : keyData >= Keys.NumPad1 && keyData <= Keys.NumPad9 ? keyData - Keys.NumPad0 : 0;
        if (numero >= 1 && numero <= filas.Count) { Elegir(numero - 1); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// Un botón con el nombre y, al lado en gris y más chico, el rol.
    private class FilaPersona : Control
    {
        private readonly string nombre, nota;
        private bool marcada;
        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Marcada { get => marcada; set { marcada = value; Invalidate(); } }

        public FilaPersona(string nombre, string nota)
        {
            this.nombre = nombre;
            this.nota = nota;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Font = Tema.Letra(10.5f);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? Color.Black);
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var ruta = Formas.Redondo(r, LogicalToDeviceUnits(8)))
            {
                using (var pincel = new SolidBrush(marcada ? Color.FromArgb(60, 60, 60) : Color.FromArgb(51, 51, 51)))
                    g.FillPath(pincel, ruta);
                using var lapiz = new Pen(marcada ? Tema.Acento : Color.FromArgb(85, 85, 85), marcada ? 2 : 1);
                g.DrawPath(lapiz, ruta);
            }
            const TextFormatFlags banderas = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix
                | TextFormatFlags.VerticalCenter | TextFormatFlags.Left;
            int x = LogicalToDeviceUnits(14);
            TextRenderer.DrawText(g, nombre, Font, new Rectangle(x, 0, Width - x, Height), Tema.Texto, banderas);
            int ancho = TextRenderer.MeasureText(g, nombre, Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
            using var chica = Tema.Letra(9);
            TextRenderer.DrawText(g, nota, chica, new Rectangle(x + ancho + LogicalToDeviceUnits(6), 0, Width, Height),
                Tema.Suave, banderas);
        }
    }
}
