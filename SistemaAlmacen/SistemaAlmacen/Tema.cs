namespace SistemaAlmacen;

/// Colores y estilos del diseño oscuro.
internal static class Tema
{
    public static readonly Color Fondo = Color.FromArgb(18, 18, 18);
    public static readonly Color Lateral = Color.FromArgb(26, 26, 26);
    public static readonly Color Panel = Color.FromArgb(26, 26, 26);
    public static readonly Color Linea = Color.FromArgb(58, 58, 58);
    public static readonly Color Texto = Color.FromArgb(242, 242, 242);
    public static readonly Color Suave = Color.FromArgb(160, 160, 160);
    public static readonly Color Bajo = Color.FromArgb(255, 183, 77);
    public static readonly Color Verde = Color.FromArgb(102, 187, 106);
    public static readonly Color Rojo = Color.FromArgb(239, 83, 80);
    public static readonly Color Acento = Color.FromArgb(242, 163, 58);
    public static readonly Color Oscuro = Color.FromArgb(26, 26, 26);
    public static readonly Color Secundario = Color.FromArgb(38, 38, 38);

    public static Font Letra(float tamaño = 10.5f, bool negrita = false) =>
        new("Segoe UI", tamaño, negrita ? FontStyle.Bold : FontStyle.Regular);

    /// Botón redondeado. Un texto como "Editar  (F2)" muestra la tecla en chico al lado.
    public static BotonRedondo Boton(string texto, bool principal = false)
    {
        string atajo = "";
        var partes = System.Text.RegularExpressions.Regex.Match(texto, @"^(.*?)\s{2,}\((.+)\)$");
        if (partes.Success) (texto, atajo) = (partes.Groups[1].Value, partes.Groups[2].Value);
        var boton = new BotonRedondo
        {
            Text = texto, Atajo = atajo, Radio = 8, Cursor = Cursors.Hand, UseVisualStyleBackColor = false,
            BackColor = principal ? Acento : Secundario,
            ForeColor = principal ? Oscuro : Texto,
            Borde = principal ? Color.Empty : Color.FromArgb(85, 85, 85),
            Font = Letra(10, principal), Margin = new Padding(0, 0, 8, 6)
        };
        int ancho = TextRenderer.MeasureText(texto, boton.Font).Width + boton.LogicalToDeviceUnits(36)
                  + (atajo == "" ? 0 : TextRenderer.MeasureText(atajo, boton.Font).Width);
        boton.Size = new Size(Math.Max(boton.LogicalToDeviceUnits(110), ancho), boton.LogicalToDeviceUnits(38));
        return boton;
    }

    /// Colores y letra comunes de las ventanas.
    public static void Ventana(Form f)
    {
        f.BackColor = Fondo;
        f.ForeColor = Texto;
        f.Font = Letra(10);
    }

    /// Aplica el estilo oscuro a los campos que haya dentro de un contenedor.
    public static void Campos(Control raiz)
    {
        foreach (Control c in raiz.Controls)
        {
            switch (c)
            {
                case TextBox t: t.BorderStyle = BorderStyle.FixedSingle; Pintar(t); break;
                case NumericUpDown n: n.BorderStyle = BorderStyle.FixedSingle; Pintar(n); break;
                case ListBox l: l.BorderStyle = BorderStyle.FixedSingle; Pintar(l); break;
                case ComboBox cb: cb.FlatStyle = FlatStyle.Flat; Pintar(cb); break;
                case CheckBox ch: ch.ForeColor = Texto; break;
                default: if (c.HasChildren) Campos(c); break;
            }
        }
        static void Pintar(Control c) { c.BackColor = Panel; c.ForeColor = Texto; }
    }

    public static Label Etiqueta(string texto, float tamaño = 10.5f, bool negrita = false) =>
        new() { Text = texto, AutoSize = true, ForeColor = Texto, Font = Letra(tamaño, negrita) };

    public static void Grilla(DataGridView g)
    {
        g.BackgroundColor = Panel;
        g.ShowCellToolTips = false;   // sin el cartel blanco de Windows al pasar o moverse por las celdas
        g.BorderStyle = BorderStyle.None;
        g.GridColor = Linea;
        g.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        g.EnableHeadersVisualStyles = false;
        g.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        g.ColumnHeadersHeight = g.LogicalToDeviceUnits(40);
        g.RowHeadersVisible = false;
        g.AllowUserToResizeRows = false;
        g.RowTemplate.Height = g.LogicalToDeviceUnits(40);
        g.DefaultCellStyle.BackColor = Panel;
        g.DefaultCellStyle.ForeColor = Texto;
        g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(58, 58, 58);
        g.DefaultCellStyle.SelectionForeColor = Color.White;
        g.DefaultCellStyle.Font = Letra(10.5f);
        // Encabezados en mayúsculas y alineados igual que su columna.
        g.DataBindingComplete += (_, _) =>
        {
            foreach (DataGridViewColumn c in g.Columns) c.HeaderText = c.HeaderText.ToUpper();
        };
        g.ColumnDefaultCellStyleChanged += (_, e) =>
            e.Column.HeaderCell.Style.Alignment = e.Column.DefaultCellStyle.Alignment;
        // Antes de dibujar cada encabezado se iguala su alineación a la de las celdas de su columna
        // (con columnas armadas desde una tabla el cambio de estilo no avisa, y el título quedaba a la izquierda).
        g.CellPainting += (_, e) =>
        {
            if (e.RowIndex != -1 || e.ColumnIndex < 0 || e.ColumnIndex >= g.Columns.Count) return;
            var columna = g.Columns[e.ColumnIndex];
            var alineacion = columna.DefaultCellStyle.Alignment;
            if (columna.HeaderCell.Style.Alignment != alineacion) columna.HeaderCell.Style.Alignment = alineacion;
        };
        g.ColumnHeadersDefaultCellStyle.BackColor = Panel;
        g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Panel;
        g.ColumnHeadersDefaultCellStyle.ForeColor = Suave;
        g.ColumnHeadersDefaultCellStyle.Font = Letra(8.5f);
    }
}
