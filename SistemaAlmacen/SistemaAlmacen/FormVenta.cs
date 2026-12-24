using System.Drawing.Drawing2D;
using Npgsql;

namespace SistemaAlmacen;

internal class FormVenta : Form
{
    private static int NumeroCaja => Ajustes.NumeroCaja;

    private record Producto(int Id, string Nombre, bool Unidad, decimal Precio);
    private class Item
    {
        public required Producto Producto;
        public decimal Cantidad;        // unidades o kilos
        public decimal Subtotal => Math.Round(Producto.Precio * Cantidad, 2, MidpointRounding.AwayFromZero);
    }
    private record Combo(int Id, string Nombre, decimal Precio, Dictionary<int, decimal> Contenido, decimal? Porcentaje = null);
    private record Aplicado(Combo Combo, int Veces, decimal Descuento);

    private readonly List<Item> items = new();
    private List<Combo> combos = new();
    private List<Aplicado> aplicados = new();
    private int sesionId;
    private int ultimoProductoId;   // el último producto cargado se resalta un momento
    private readonly Label lblAviso = new()
    {
        Dock = DockStyle.Top, Height = 0, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(10, 0, 0, 0),
        BackColor = Tema.Rojo, ForeColor = Color.White, Font = Tema.Letra(12, true)
    };
    private readonly System.Windows.Forms.Timer relojAviso = new() { Interval = 3500 };
    private readonly System.Windows.Forms.Timer relojDestello = new() { Interval = 1400 };

    private readonly TextBox txtBuscar = new()
        { PlaceholderText = "Escaneá el código o escribí el nombre…", Font = Tema.Letra(11.5f) };
    private readonly TextBox txtCombo = new()
        { PlaceholderText = "Buscar combo…", Font = Tema.Letra(11.5f) };
    private CampoRedondo campoCombo = null!;
    private readonly ListBox lstCombos = new()   // se despliega debajo del buscador de combos
        { Visible = false, IntegralHeight = false, Font = Tema.Letra(11),
          BackColor = Tema.Panel, ForeColor = Tema.Texto, BorderStyle = BorderStyle.FixedSingle };
    private List<Combo> mostrados = new();
    private readonly DataGridView grilla = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
    };
    private readonly RadioPastilla optEfectivo = Opcion("Efectivo", "F1");
    private readonly RadioPastilla optDigital = Opcion("Digital", "F2");
    private readonly Label lblTicket = new()
        { Dock = DockStyle.Right, AutoSize = false, TextAlign = ContentAlignment.MiddleRight,
          ForeColor = Tema.Suave, Font = Tema.Letra(9.5f) };
    private readonly Label lblCantidad = Dato(ContentAlignment.MiddleLeft, Tema.Suave);
    private readonly Label lblSubtotal = Dato(ContentAlignment.MiddleRight, Tema.Suave);
    private readonly Label lblTituloDescuento = Dato(ContentAlignment.MiddleLeft, Tema.Bajo);
    private readonly Label lblDescuento = Dato(ContentAlignment.MiddleRight, Tema.Bajo);
    private readonly Label lblTotal = new()
        { Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.White,
          Font = Tema.Letra(34, true) };

    /// Se avisa a la ventana principal cuando el vendedor se identifica desde la venta.
    public event Action? SesionCambiada;

    private static readonly Color VerdeFila = Color.FromArgb(40, 84, 52);
    // La ventana principal, para centrar los avisos aunque la venta esté incrustada.
    private Form Ventana => TopLevelControl as Form ?? this;

    private static RadioPastilla Opcion(string texto, string atajo) => new()
    {
        Text = texto, Atajo = atajo, Radio = 10, AutoSize = false, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 8, 0),
        Font = Tema.Letra(11, true), BackColor = Tema.Panel, ForeColor = Tema.Texto, Cursor = Cursors.Hand
    };

    private static Label Dato(ContentAlignment alineado, Color color) => new()
        { Dock = DockStyle.Fill, TextAlign = alineado, ForeColor = color, Font = Tema.Letra(9.5f), Margin = Padding.Empty };

    private Label Rotulo(string texto) => new()
        { Text = texto, Dock = DockStyle.Top, Height = LogicalToDeviceUnits(28), TextAlign = ContentAlignment.MiddleLeft,
          ForeColor = Tema.Suave, Font = Tema.Letra(9) };

    private Panel Separador(int alto) => new() { Dock = DockStyle.Top, Height = LogicalToDeviceUnits(alto) };

    private BotonRedondo BotonSecundario(string texto, string atajo) => new()
    {
        Text = texto, Atajo = atajo, Radio = 8, Borde = Tema.Linea, BackColor = Tema.Fondo, ForeColor = Tema.Texto,
        Font = Tema.Letra(10), Cursor = Cursors.Hand, UseVisualStyleBackColor = false,
        Size = new Size(LogicalToDeviceUnits(200), LogicalToDeviceUnits(38)), Margin = new Padding(0, 0, 10, 0)
    };

    private void ArmarGrilla()
    {
        Tema.Grilla(grilla);
        grilla.RowTemplate.Height = LogicalToDeviceUnits(44);
        grilla.ColumnHeadersHeight = LogicalToDeviceUnits(38);
        grilla.DefaultCellStyle.SelectionBackColor = Color.FromArgb(46, 46, 46);
        grilla.DefaultCellStyle.Font = Tema.Letra(10.5f);
        grilla.ColumnHeadersDefaultCellStyle.Font = Tema.Letra(8.5f);

        grilla.Columns.Add("producto", "PRODUCTO");
        grilla.Columns.Add("cantidad", "CANTIDAD");
        grilla.Columns.Add("unidad", "");
        grilla.Columns.Add("precio", "PRECIO");
        grilla.Columns.Add("subtotal", "IMPORTE");
        grilla.Columns["producto"]!.FillWeight = 200;
        grilla.Columns["unidad"]!.FillWeight = 30;
        foreach (DataGridViewColumn c in grilla.Columns)
            c.SortMode = DataGridViewColumnSortMode.NotSortable;   // las filas siguen el orden de la venta
        foreach (var nombre in new[] { "precio", "subtotal" })
        {
            grilla.Columns[nombre]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            grilla.Columns[nombre]!.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        }
        grilla.Columns["subtotal"]!.DefaultCellStyle.Font = Tema.Letra(11, true);
        grilla.Columns["cantidad"]!.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
        grilla.Columns["cantidad"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        grilla.Columns["cantidad"]!.DefaultCellStyle.Font = Tema.Letra(11.5f, true);
        grilla.Columns["unidad"]!.DefaultCellStyle.ForeColor = Tema.Suave;
        grilla.CellPainting += PintarCantidad;
    }

    // La cantidad se ve como un campo redondeado dentro de la fila.
    private void PintarCantidad(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= items.Count || e.ColumnIndex != grilla.Columns["cantidad"]!.Index) return;
        var g = e.Graphics!;
        e.Paint(e.CellBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.SelectionBackground
                            | DataGridViewPaintParts.Border);
        int ancho = Math.Min(LogicalToDeviceUnits(64), e.CellBounds.Width - 8);
        int alto = Math.Min(LogicalToDeviceUnits(28), e.CellBounds.Height - 6);
        var caja = new Rectangle(e.CellBounds.X + (e.CellBounds.Width - ancho) / 2,
                                 e.CellBounds.Y + (e.CellBounds.Height - alto) / 2, ancho, alto);
        var anterior = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var ruta = Formas.Redondo(caja, 6))
        using (var relleno = new SolidBrush(Color.FromArgb(64, 64, 64)))
            g.FillPath(relleno, ruta);
        g.SmoothingMode = anterior;
        TextRenderer.DrawText(g, Convert.ToString(e.FormattedValue), e.CellStyle!.Font, caja, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        e.Handled = true;
    }

    public FormVenta()
    {
        Text = $"Venta - Caja {NumeroCaja}";
        BackColor = Tema.Fondo;
        ForeColor = Tema.Texto;

        ArmarGrilla();

        // Solo la cantidad se puede editar: se hace clic, se escribe el número y Enter.
        grilla.ReadOnly = false;
        foreach (DataGridViewColumn c in grilla.Columns) c.ReadOnly = c.Name != "cantidad";
        grilla.EditMode = DataGridViewEditMode.EditOnEnter;
        grilla.CellBeginEdit += (_, e) =>
        {
            if (e.RowIndex >= items.Count) e.Cancel = true;   // filas de combos: no editables
        };
        grilla.EditingControlShowing += (_, e) =>
        {
            if (e.Control is not TextBox caja) return;
            e.CellStyle.BackColor = Color.FromArgb(64, 64, 64);
            caja.BeginInvoke(new Action(() => caja.SelectAll()));
            caja.KeyDown -= CajaCantidadKeyDown;
            caja.KeyDown += CajaCantidadKeyDown;
        };
        grilla.CellEndEdit += (_, e) =>
        {
            if (enterCantidad) return;   // ya lo resolvió la tecla Enter
            int fila = e.RowIndex;
            string escrito = Convert.ToString(grilla.Rows[fila].Cells[e.ColumnIndex].Value)?.Trim() ?? "";
            // Se actualiza fuera del evento para no tocar la grilla mientras termina de editar.
            BeginInvoke(new Action(() => Ejecutar(() => AplicarCantidad(fila, escrito))));
        };

        var quitar = BotonSecundario("Quitar producto", "Supr");
        var cancelar = BotonSecundario("Cancelar venta", "Esc");
        var confirmar = new BotonRedondo
        {
            Text = "COBRAR", Atajo = "F12", Radio = 12, Dock = DockStyle.Bottom, Height = LogicalToDeviceUnits(68),
            Font = Tema.Letra(17, true), BackColor = Tema.Verde, ForeColor = Color.Black, Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false
        };

        // Izquierda: título, buscadores y productos de la venta.
        var encabezado = new Panel { Dock = DockStyle.Top, Height = LogicalToDeviceUnits(48) };
        lblTicket.Width = LogicalToDeviceUnits(180);
        encabezado.Controls.Add(new Label
        {
            Text = "Nueva venta", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            Font = Tema.Letra(18, true)
        });
        encabezado.Controls.Add(lblTicket);

        var buscadores = new TableLayoutPanel
            { Dock = DockStyle.Top, Height = LogicalToDeviceUnits(66), ColumnCount = 2, RowCount = 1 };
        buscadores.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        buscadores.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        buscadores.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var campoProducto = new CampoRedondo(txtBuscar, "F3") { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 5, 4) };
        campoCombo = new CampoRedondo(txtCombo, "F4") { Dock = DockStyle.Fill, Margin = new Padding(5, 4, 0, 4) };
        buscadores.Controls.Add(campoProducto, 0, 0);
        buscadores.Controls.Add(campoCombo, 1, 0);

        var tarjeta = new TarjetaRedonda { Dock = DockStyle.Fill, Padding = new Padding(10, 6, 10, 10) };
        tarjeta.Controls.Add(grilla);

        var acciones = new FlowLayoutPanel
            { Dock = DockStyle.Bottom, Height = LogicalToDeviceUnits(52), Padding = new Padding(0, 12, 0, 0), WrapContents = false };
        acciones.Controls.AddRange(new Control[] { quitar, cancelar });

        var izquierda = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24, 16, 20, 16) };
        izquierda.Controls.Add(tarjeta);       // el último agregado queda más cerca del borde
        izquierda.Controls.Add(Separador(10));
        izquierda.Controls.Add(lblAviso);
        izquierda.Controls.Add(buscadores);
        izquierda.Controls.Add(encabezado);
        izquierda.Controls.Add(acciones);
        izquierda.Controls.Add(lstCombos);
        lstCombos.BringToFront();

        // Derecha: forma de pago, total y cobro.
        var pagos = new TableLayoutPanel
            { Dock = DockStyle.Top, Height = LogicalToDeviceUnits(46), ColumnCount = 2, RowCount = 1 };
        pagos.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        pagos.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        pagos.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        optDigital.Margin = Padding.Empty;
        pagos.Controls.Add(optEfectivo, 0, 0);
        pagos.Controls.Add(optDigital, 1, 0);

        var resumen = new TableLayoutPanel
            { Dock = DockStyle.Top, Height = LogicalToDeviceUnits(52), ColumnCount = 2, RowCount = 2 };
        resumen.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        resumen.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        resumen.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        resumen.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        lblTituloDescuento.Text = "Descuento combo";
        resumen.Controls.Add(lblCantidad, 0, 0);
        resumen.Controls.Add(lblSubtotal, 1, 0);
        resumen.Controls.Add(lblTituloDescuento, 0, 1);
        resumen.Controls.Add(lblDescuento, 1, 1);

        var linea = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Tema.Linea };
        lblTotal.Height = LogicalToDeviceUnits(72);

        var derecha = new Panel
            { Dock = DockStyle.Right, Width = LogicalToDeviceUnits(300), BackColor = Tema.Panel, Padding = new Padding(18) };
        // Con Dock = Top, el último agregado queda arriba de todo.
        derecha.Controls.Add(lblTotal);
        derecha.Controls.Add(Rotulo("TOTAL"));
        derecha.Controls.Add(linea);
        derecha.Controls.Add(Separador(10));
        derecha.Controls.Add(resumen);
        derecha.Controls.Add(Separador(14));
        derecha.Controls.Add(pagos);
        derecha.Controls.Add(Rotulo("FORMA DE PAGO"));
        derecha.Controls.Add(confirmar);

        Controls.Add(izquierda);
        Controls.Add(derecha);

        txtBuscar.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Ejecutar(Agregar);
        };
        relojAviso.Tick += (_, _) => { relojAviso.Stop(); lblAviso.Height = 0; };
        relojDestello.Tick += (_, _) =>
        {
            relojDestello.Stop();
            ultimoProductoId = 0;
            for (int i = 0; i < items.Count && i < grilla.Rows.Count; i++)
                grilla.Rows[i].DefaultCellStyle.BackColor = grilla.Rows[i].DefaultCellStyle.SelectionBackColor = Color.Empty;
        };
        quitar.Click += (_, _) => QuitarSeleccionado();
        cancelar.Click += (_, _) => CancelarVenta();
        confirmar.Click += (_, _) => Ejecutar(Confirmar);
        txtCombo.Enter += (_, _) => MostrarCombos();
        txtCombo.Click += (_, _) => MostrarCombos();
        txtCombo.Leave += (_, _) => OcultarCombosSiNoHayFoco();
        lstCombos.Leave += (_, _) => OcultarCombosSiNoHayFoco();
        txtCombo.TextChanged += (_, _) => { FiltrarCombos(); if (txtCombo.Focused) MostrarCombos(); };
        txtCombo.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Ejecutar(AgregarCombo);
        };
        lstCombos.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Ejecutar(AgregarCombo);
        };
        lstCombos.MouseClick += (_, e) =>
        {
            if (lstCombos.IndexFromPoint(e.Location) >= 0) Ejecutar(AgregarCombo);
        };
        izquierda.Resize += (_, _) => { if (lstCombos.Visible) MostrarCombos(); };
        Refrescar();
    }

    // La lista de combos aparece debajo de su buscador.
    private void MostrarCombos()
    {
        if (mostrados.Count == 0 || lstCombos.Parent is not Control panel) { lstCombos.Visible = false; return; }
        var lugar = panel.PointToClient(campoCombo.PointToScreen(new Point(0, campoCombo.Height + 2)));
        int alto = Math.Min(8, mostrados.Count) * lstCombos.ItemHeight + 6;
        lstCombos.SetBounds(lugar.X, lugar.Y, campoCombo.Width, alto);
        lstCombos.Visible = true;
        lstCombos.BringToFront();
    }

    private void OcultarCombosSiNoHayFoco()
    {
        if (!IsHandleCreated || Disposing) return;
        BeginInvoke(new Action(() =>
        {
            if (!txtCombo.Focused && !lstCombos.Focused) lstCombos.Visible = false;
        }));
    }

    private void MoverCombo(int paso)
    {
        if (mostrados.Count == 0) return;
        lstCombos.SelectedIndex = Math.Clamp(lstCombos.SelectedIndex + paso, 0, mostrados.Count - 1);
    }

    // Número que va a tener la próxima venta (orientativo: se confirma al cobrar).
    private void ActualizarTicket()
    {
        try
        {
            using var conexion = BaseDatos.Abrir();
            using var cmd = new NpgsqlCommand("SELECT coalesce(max(id), 0) + 1 FROM venta", conexion);
            lblTicket.Text = $"Ticket Nº {Convert.ToInt64(cmd.ExecuteScalar()):0000}";
        }
        catch { lblTicket.Text = ""; }   // es solo informativo: no debe frenar la venta
    }

    private void QuitarSeleccionado()
    {
        // Las filas de combos van al final y no se quitan a mano.
        if (grilla.CurrentRow != null && grilla.CurrentRow.Index < items.Count)
            items.RemoveAt(grilla.CurrentRow.Index);
        Refrescar();
        txtBuscar.Focus();
    }

    private void CancelarVenta()
    {
        if (items.Count > 0 && Preguntar("¿Cancelar toda la venta?")) Limpiar();
    }

    private void MoverSeleccion(int paso)
    {
        if (items.Count == 0) return;
        int actual = grilla.CurrentRow?.Index ?? -1;
        int nueva = Math.Clamp(actual + paso, 0, items.Count - 1);
        grilla.CurrentCell = grilla.Rows[nueva].Cells["producto"];
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F12) { Ejecutar(Confirmar); return true; }
        if (!grilla.IsCurrentCellInEditMode)
        {
            switch (keyData)
            {
                case Keys.F1: optEfectivo.Checked = true; return true;
                case Keys.F2: optDigital.Checked = true; return true;
                case Keys.F3: txtBuscar.Focus(); txtBuscar.SelectAll(); return true;
                case Keys.F4: txtCombo.Focus(); MostrarCombos(); return true;
                case Keys.Escape when lstCombos.Visible: lstCombos.Visible = false; txtBuscar.Focus(); return true;
                case Keys.Up when txtCombo.Focused: MoverCombo(-1); return true;
                case Keys.Down when txtCombo.Focused: MoverCombo(1); return true;
                case Keys.Escape when items.Count > 0: Ejecutar(CancelarVenta); return true;
                case Keys.Delete when grilla.Focused || (txtBuscar.Focused && txtBuscar.Text == ""):
                    QuitarSeleccionado(); return true;
                case Keys.Up when txtBuscar.Focused: MoverSeleccion(-1); return true;
                case Keys.Down when txtBuscar.Focused: MoverSeleccion(1); return true;
            }
        }
        // Enter dentro del campo de cantidad: lo resolvemos acá, antes de que la grilla lo use para moverse.
        if (keyData == Keys.Enter && grilla.IsCurrentCellInEditMode && grilla.EditingControl is TextBox caja)
        {
            int fila = grilla.CurrentCell?.RowIndex ?? -1;
            string escrito = caja.Text.Trim();
            enterCantidad = true;
            BeginInvoke(new Action(() =>
            {
                try
                {
                    grilla.CancelEdit();
                    grilla.EndEdit();
                    Ejecutar(() => AplicarCantidad(fila, escrito));
                }
                finally { enterCantidad = false; }
            }));
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    public bool PuedeSalir() => items.Count == 0 || Preguntar("Hay una venta sin confirmar. ¿Descartarla?");

    public void EnfocarBusqueda() => txtBuscar.Focus();

    // Después de usar otra sección o de cambiar de vendedor.
    public void Actualizar() => Ejecutar(() =>
    {
        ActualizarTicket();
        CargarCombos();
        Refrescar();
    });

    private bool Preguntar(string texto) =>
        MessageBox.Show(Ventana, texto, "Confirmar", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

    private void Ejecutar(Action accion)
    {
        try { accion(); }
        catch (Exception ex) { MessageBox.Show(Ventana, ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    // Solo se puede vender con la caja abierta.
    public bool Iniciar()
    {
        using var conexion = BaseDatos.Abrir();
        using var buscar = new NpgsqlCommand(
            "SELECT id FROM sesion_caja WHERE numero_caja = @n AND cierre IS NULL", conexion);
        buscar.Parameters.AddWithValue("n", NumeroCaja);
        if (buscar.ExecuteScalar() is not int abierta)
        {
            MessageBox.Show(Ventana, "La caja está cerrada. Primero tocá Abrir caja.");
            return false;
        }
        sesionId = abierta;
        if (!Sesion.Requerir(Ventana)) return false;
        ActualizarTicket();
        CargarCombos();
        return true;
    }

    private void CargarCombos()
    {
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(@"
            SELECT c.id, c.nombre,
                   CASE WHEN c.porcentaje IS NULL THEN c.precio
                        ELSE round((SELECT sum(round(p2.precio * i2.cantidad, 2))
                                    FROM combo_item i2 JOIN producto p2 ON p2.id = i2.producto_id
                                    WHERE i2.combo_id = c.id) * (1 - c.porcentaje / 100), 2) END,
                   i.producto_id, i.cantidad, c.porcentaje
            FROM combo c JOIN combo_item i ON i.combo_id = c.id
            WHERE c.activo ORDER BY c.id", conexion);
        using var r = cmd.ExecuteReader();
        var porId = new Dictionary<int, Combo>();
        while (r.Read())
        {
            int id = r.GetInt32(0);
            if (!porId.TryGetValue(id, out var combo))
                porId[id] = combo = new Combo(id, r.GetString(1), r.GetDecimal(2), new Dictionary<int, decimal>(),
                                              r.IsDBNull(5) ? null : r.GetDecimal(5));
            combo.Contenido[r.GetInt32(3)] = r.GetDecimal(4);
        }
        combos = porId.Values.ToList();
        FiltrarCombos();
    }

    private void FiltrarCombos()
    {
        int? elegido = lstCombos.SelectedIndex >= 0 ? mostrados[lstCombos.SelectedIndex].Id : null;
        string texto = txtCombo.Text.Trim();
        mostrados = combos.Where(c => c.Nombre.Contains(texto, StringComparison.CurrentCultureIgnoreCase))
                          .OrderBy(c => c.Nombre).ToList();
        lstCombos.Items.Clear();
        foreach (var c in mostrados) lstCombos.Items.Add($"{c.Nombre} - ${c.Precio:N2}" + (c.Porcentaje is decimal pc ? $"  ({pc:0.##} % off)" : ""));
        if (mostrados.Count > 0)
            lstCombos.SelectedIndex = Math.Max(0, mostrados.FindIndex(c => c.Id == elegido));
    }

    // Aplica primero el combo que más ahorra; cada unidad se usa una sola vez.
    private List<Aplicado> CalcularCombos()
    {
        var disponible = items.ToDictionary(x => x.Producto.Id, x => x.Cantidad);
        var precios = items.ToDictionary(x => x.Producto.Id, x => x.Producto.Precio);

        decimal Ahorro(Combo c) => c.Contenido.Sum(i =>
            Math.Round(precios[i.Key] * i.Value, 2, MidpointRounding.AwayFromZero)) - c.Precio;

        var resultado = new List<Aplicado>();
        var posibles = combos.Where(c => c.Contenido.Keys.All(precios.ContainsKey))
                             .OrderByDescending(Ahorro);
        foreach (var c in posibles)
        {
            int veces = (int)c.Contenido.Min(i => Math.Floor(disponible[i.Key] / i.Value));
            decimal ahorro = Ahorro(c);
            if (veces < 1 || ahorro <= 0) continue;
            foreach (var i in c.Contenido) disponible[i.Key] -= i.Value * veces;
            resultado.Add(new Aplicado(c, veces, ahorro * veces));
        }
        return resultado;
    }

    private decimal Total() => items.Sum(x => x.Subtotal) - aplicados.Sum(a => a.Descuento);

    private List<Producto> Buscar(string texto)
    {
        using var conexion = BaseDatos.Abrir();
        // Primero por código exacto; si no hay, por nombre.
        using var cmd = new NpgsqlCommand(@"
            SELECT id, nombre, tipo = 'UNIDAD', precio FROM producto
            WHERE activo AND (codigo_barras = @t
                  OR (NOT EXISTS (SELECT 1 FROM producto WHERE activo AND codigo_barras = @t)
                      AND strpos(lower(nombre), lower(@t)) > 0))
            ORDER BY nombre", conexion);
        cmd.Parameters.AddWithValue("t", texto);
        using var r = cmd.ExecuteReader();
        var lista = new List<Producto>();
        while (r.Read())
            lista.Add(new Producto(r.GetInt32(0), r.GetString(1), r.GetBoolean(2), r.GetDecimal(3)));
        return lista;
    }

    private void Agregar()
    {
        string texto = txtBuscar.Text.Trim();
        if (texto == "") return;
        txtBuscar.SelectAll();   // el próximo escaneo reemplaza el texto
        var encontrados = Buscar(texto);
        if (encontrados.Count == 0)
        {
            Avisar("No existe un producto activo con ese código o nombre.");
            txtBuscar.SelectAll();
            return;
        }
        int i = encontrados.Count == 1 ? 0 : Dialogos.Elegir(Ventana, "Productos",
            encontrados.Select(p => $"{p.Nombre} - ${p.Precio:N2}"));
        if (i < 0) return;
        var producto = encontrados[i];

        // Por unidad: suma 1 directo (para ir escaneando). Por peso: pregunta los gramos.
        decimal cantidad = 1;
        if (!producto.Unidad)
        {
            var dato = Dialogos.PedirNumero(Ventana, producto.Nombre,
                "Peso en GRAMOS (200 = 200 g)", 0, 0, 0, esCantidad: true);
            if (dato is not > 0) return;
            cantidad = dato.Value / 1000m;
        }

        if (!HayStock(new[] { (producto, cantidad) })) return;
        Sumar(producto, cantidad);
        CargarCombos();
        Terminar();
    }

    private bool enterCantidad;

    // Enter en el campo de cantidad: toma lo escrito, lo aplica y vuelve al buscador.
    private void CajaCantidadKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter || sender is not TextBox caja) return;
        e.Handled = e.SuppressKeyPress = true;
        int fila = grilla.CurrentCell?.RowIndex ?? -1;
        string escrito = caja.Text.Trim();
        enterCantidad = true;
        BeginInvoke(new Action(() =>
        {
            try
            {
                grilla.CancelEdit();
                grilla.EndEdit();
                Ejecutar(() => AplicarCantidad(fila, escrito));
            }
            finally { enterCantidad = false; }
        }));
    }

    // Aplica la cantidad escrita en la grilla (unidades o gramos), cuidando que haya stock.
    private void AplicarCantidad(int fila, string escrito)
    {
        if (fila < 0 || fila >= items.Count) { Refrescar(); return; }
        var item = items[fila];
        if (!decimal.TryParse(escrito.Replace(',', '.'), System.Globalization.NumberStyles.Number,
                System.Globalization.CultureInfo.InvariantCulture, out decimal numero) || numero <= 0)
        {
            Refrescar();
            MessageBox.Show(Ventana, "Escribí una cantidad mayor a cero.");
            txtBuscar.Focus();
            return;
        }
        decimal nueva = item.Producto.Unidad ? Math.Round(numero) : numero / 1000m;
        if (nueva <= 0) { Refrescar(); txtBuscar.Focus(); return; }
        decimal diferencia = nueva - item.Cantidad;
        if (diferencia > 0 && !HayStock(new[] { (item.Producto, diferencia) })) { Refrescar(); txtBuscar.Focus(); return; }
        item.Cantidad = nueva;
        Terminar();
    }

    // El stock nunca puede quedar negativo: se tiene en cuenta lo que ya está en la venta.
    private bool HayStock(IEnumerable<(Producto Producto, decimal Cantidad)> pedido)
    {
        var faltantes = new List<string>();
        using var conexion = BaseDatos.Abrir();
        foreach (var g in pedido.GroupBy(x => x.Producto.Id))
        {
            var producto = g.First().Producto;
            decimal quiere = g.Sum(x => x.Cantidad) + (items.Find(x => x.Producto.Id == producto.Id)?.Cantidad ?? 0);
            using var cmd = new NpgsqlCommand("SELECT stock FROM producto WHERE id = @id", conexion);
            cmd.Parameters.AddWithValue("id", producto.Id);
            decimal hay = (decimal)cmd.ExecuteScalar()!;
            if (hay < quiere)
                faltantes.Add(producto.Unidad
                    ? $"{producto.Nombre}: hay {hay:0} u y se piden {quiere:0}"
                    : $"{producto.Nombre}: hay {hay:0.000} kg y se piden {quiere:0.000}");
        }
        if (faltantes.Count == 0) return true;
        Avisar("Sin stock, no se agregó:  " + string.Join("   |   ", faltantes));
        return false;
    }

    // Franja roja arriba de la lista: avisa sin frenar el escaneo y se va sola.
    private void Avisar(string mensaje)
    {
        System.Media.SystemSounds.Exclamation.Play();
        lblAviso.Text = mensaje;
        lblAviso.Height = 40;
        relojAviso.Stop();
        relojAviso.Start();
    }

    private void Sumar(Producto producto, decimal cantidad)
    {
        var existente = items.Find(x => x.Producto.Id == producto.Id);
        if (existente != null) existente.Cantidad += cantidad;
        else items.Add(new Item { Producto = producto, Cantidad = cantidad });
        ultimoProductoId = producto.Id;
    }

    private void Terminar()
    {
        Refrescar();
        txtBuscar.Clear();
        txtBuscar.Focus();
    }

    // Carga los productos del combo; el descuento lo aplica CalcularCombos.
    private void AgregarCombo()
    {
        if (lstCombos.SelectedIndex < 0) { MessageBox.Show(Ventana, "No hay un combo con ese nombre."); return; }
        var combo = mostrados[lstCombos.SelectedIndex];
        lstCombos.Visible = false;
        var pedido = Dialogos.PedirNumero(Ventana, combo.Nombre,
            (combo.Porcentaje is decimal pc ? $"{pc:0.##} % de descuento, hoy ${combo.Precio:N2} cada uno. ¿Cuántos combos?"
                                            : $"${combo.Precio:N2} cada uno. ¿Cuántos combos?"), 0, 1, 1, esCantidad: true);
        if (pedido == null) return;
        decimal veces = Math.Floor(pedido.Value);

        var contenido = new List<(Producto Producto, decimal Cantidad)>();
        using (var conexion = BaseDatos.Abrir())
        {
            using var cmd = new NpgsqlCommand(@"
                SELECT p.id, p.nombre, p.tipo = 'UNIDAD', p.precio, i.cantidad, p.activo
                FROM combo_item i JOIN producto p ON p.id = i.producto_id
                WHERE i.combo_id = @c ORDER BY p.nombre", conexion);
            cmd.Parameters.AddWithValue("c", combo.Id);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (!r.GetBoolean(5))
                {
                    MessageBox.Show(Ventana, $"El combo tiene un producto desactivado: {r.GetString(1)}.");
                    return;
                }
                var producto = new Producto(r.GetInt32(0), r.GetString(1), r.GetBoolean(2), r.GetDecimal(3));
                contenido.Add((producto, r.GetDecimal(4) * veces));
            }
        }
        if (!HayStock(contenido)) return;
        foreach (var x in contenido) Sumar(x.Producto, x.Cantidad);
        CargarCombos();
        txtCombo.Clear();
        Terminar();
    }

    private void Refrescar()
    {
        grilla.Rows.Clear();
        int destacada = -1;
        foreach (var x in items)
        {
            int n = grilla.Rows.Add(x.Producto.Nombre,
                x.Producto.Unidad ? $"{x.Cantidad:0}" : $"{x.Cantidad * 1000:0}",
                x.Producto.Unidad ? "u" : "g",
                x.Producto.Unidad ? $"${x.Producto.Precio:N2}" : $"${x.Producto.Precio:N2} /kg",
                $"${x.Subtotal:N2}");
            if (x.Producto.Id == ultimoProductoId) destacada = n;
        }
        aplicados = CalcularCombos();
        foreach (var a in aplicados)
        {
            int n = grilla.Rows.Add($"COMBO: {a.Combo.Nombre}", $"x {a.Veces}", "", "", $"-${a.Descuento:N2}");
            grilla.Rows[n].DefaultCellStyle.ForeColor = grilla.Rows[n].DefaultCellStyle.SelectionForeColor = Tema.Bajo;
        }
        if (destacada >= 0)
        {
            // Verde oscuro y seleccionado: lo último que entró.
            grilla.CurrentCell = grilla.Rows[destacada].Cells["producto"];
            grilla.Rows[destacada].DefaultCellStyle.BackColor =
                grilla.Rows[destacada].DefaultCellStyle.SelectionBackColor = VerdeFila;
            relojDestello.Stop();
            relojDestello.Start();
        }

        decimal total = Total(), descuento = aplicados.Sum(a => a.Descuento);
        lblCantidad.Text = items.Count == 1 ? "1 producto" : $"{items.Count} productos";
        lblSubtotal.Text = $"Subtotal ${items.Sum(x => x.Subtotal):N2}";
        lblTituloDescuento.Visible = lblDescuento.Visible = descuento > 0;
        lblDescuento.Text = $"-${descuento:N2}";
        lblTotal.Text = total == Math.Truncate(total) ? $"${total:N0}" : $"${total:N2}";
        lblTotal.Font = Tema.Letra(total >= 1_000_000 ? 24 : total >= 100_000 ? 29 : 34, true);
    }

    private void Limpiar()
    {
        items.Clear();
        optEfectivo.Checked = optDigital.Checked = false;
        txtBuscar.Clear();
        txtCombo.Clear();
        Refrescar();
        txtBuscar.Focus();
    }

    private void Confirmar()
    {
        if (items.Count == 0) { MessageBox.Show(Ventana, "No hay productos en la venta."); return; }
        string? pago = optEfectivo.Checked ? "EFECTIVO" : optDigital.Checked ? "DIGITAL" : null;
        if (pago == null) { MessageBox.Show(Ventana, "Elegí el medio de pago."); return; }
        bool sinSesion = Sesion.VendedorId == null;
        if (!Sesion.Requerir(Ventana)) return;
        if (sinSesion) SesionCambiada?.Invoke();

        using var conexion = BaseDatos.Abrir();

        // Stock insuficiente: se avisa, pero se puede continuar.
        var faltantes = new List<string>();
        foreach (var x in items)
        {
            using var cmd = new NpgsqlCommand("SELECT stock FROM producto WHERE id = @id", conexion);
            cmd.Parameters.AddWithValue("id", x.Producto.Id);
            decimal hay = (decimal)cmd.ExecuteScalar()!;
            if (hay < x.Cantidad)
                faltantes.Add(x.Producto.Unidad
                    ? $"{x.Producto.Nombre}: hay {hay:0} u y se venden {x.Cantidad:0}"
                    : $"{x.Producto.Nombre}: hay {hay:0.000} kg y se venden {x.Cantidad:0.000}");
        }
        if (faltantes.Count > 0)
        {
            MessageBox.Show(Ventana, "Stock insuficiente, no se puede confirmar:\n" + string.Join("\n", faltantes),
                "Sin stock", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // Pago digital: cómo se pagó.
        string? medioDigital = null;
        if (pago == "DIGITAL")
        {
            int m = Dialogos.Elegir(Ventana, "¿Cómo pagó?", new[] { "Transferencia", "QR", "Débito", "Crédito" });
            if (m < 0) return;
            medioDigital = new[] { "TRANSFERENCIA", "QR", "DEBITO", "CREDITO" }[m];
        }
        string etiquetaPago = medioDigital == null ? pago
            : "Digital (" + new Dictionary<string, string> { ["TRANSFERENCIA"] = "transferencia", ["QR"] = "QR", ["DEBITO"] = "débito", ["CREDITO"] = "crédito" }[medioDigital] + ")";

        decimal total = Total();
        if (!Preguntar($"Total ${total:N2} en {etiquetaPago}. ¿Confirmar la venta?")) return;

        using var transaccion = conexion.BeginTransaction();
        using var venta = new NpgsqlCommand(@"
            INSERT INTO venta (sesion_caja_id, vendedor_id, medio_pago, medio_digital, total, estado, facturacion)
            VALUES (@s, @v, @m, @md, @t, 'CONFIRMADA', @f) RETURNING id", conexion, transaccion);
        venta.Parameters.AddWithValue("md", (object?)medioDigital ?? DBNull.Value);
        venta.Parameters.AddWithValue("s", sesionId);
        venta.Parameters.AddWithValue("v", Sesion.VendedorId!.Value);
        venta.Parameters.AddWithValue("m", pago);
        venta.Parameters.AddWithValue("t", total);
        // Efectivo y digital quedan fuera de este sistema salvo que se elija el ticket fiscal.
        venta.Parameters.AddWithValue("f", "EXTERNA");
        int ventaId = (int)venta.ExecuteScalar()!;

        // Orden fijo por producto para que dos cajas no se traben entre sí.
        foreach (var x in items.OrderBy(x => x.Producto.Id))
        {
            using var cmd = new NpgsqlCommand(@"
                INSERT INTO detalle_venta (venta_id, producto_id, cantidad, precio_unitario, subtotal)
                VALUES (@v, @p, @c, @u, @s);
                UPDATE producto SET stock = stock - @c WHERE id = @p AND stock >= @c;
                INSERT INTO movimiento_stock (producto_id, venta_id, tipo, cantidad)
                VALUES (@p, @v, 'VENTA', -@c)", conexion, transaccion);
            cmd.Parameters.AddWithValue("v", ventaId);
            cmd.Parameters.AddWithValue("p", x.Producto.Id);
            cmd.Parameters.AddWithValue("c", x.Cantidad);
            cmd.Parameters.AddWithValue("u", x.Producto.Precio);
            cmd.Parameters.AddWithValue("s", x.Subtotal);
            // 3 filas = detalle + stock descontado + movimiento. Si faltó stock, el UPDATE no actúa.
            if (cmd.ExecuteNonQuery() != 3)
                throw new InvalidOperationException($"Sin stock de {x.Producto.Nombre}. No se registró la venta.");
        }
        foreach (var a in aplicados)
        {
            using var cmd = new NpgsqlCommand(@"
                INSERT INTO venta_combo (venta_id, combo_id, nombre, veces, descuento)
                VALUES (@v, @c, @n, @q, @d)", conexion, transaccion);
            cmd.Parameters.AddWithValue("v", ventaId);
            cmd.Parameters.AddWithValue("c", a.Combo.Id);
            cmd.Parameters.AddWithValue("n", a.Combo.Nombre);
            cmd.Parameters.AddWithValue("q", a.Veces);
            cmd.Parameters.AddWithValue("d", a.Descuento);
            cmd.ExecuteNonQuery();
        }
        // El aviso se guarda junto con la venta, así no se pierde sin internet.
        using (var aviso = new NpgsqlCommand(
            "INSERT INTO envio_pendiente (tipo, datos) VALUES ('VENTA', jsonb_build_object('venta_id', @v))",
            conexion, transaccion))
        {
            aviso.Parameters.AddWithValue("v", ventaId);
            aviso.ExecuteNonQuery();
        }
        transaccion.Commit();
        Slack.EnviarEnSegundoPlano();

        Limpiar();
        ActualizarTicket();
        OfrecerTicket(ventaId, pago);
    }

    // La venta ya está guardada: un error de impresora no la afecta.
    // Efectivo o digital: la venta se registra en ARCA solo si se elige el ticket fiscal.
    private void OfrecerTicket(int ventaId, string pago)
    {
        var opciones = new[] { "Ticket comanda (no válido como factura)", "Ticket fiscal (ARCA)" };
        int i = Dialogos.Elegir(Ventana, $"Venta N.º {ventaId} registrada - {pago}", opciones);
        if (i == 1) Ejecutar(() => MarcarSistema(ventaId));

        // Con ticket comanda no se registra nada en ARCA; con ticket fiscal sí (efectivo o digital).
        bool registrada = false;
        if (Facturacion.Activa && i == 1)
        {
            try
            {
                Cursor.Current = Cursors.WaitCursor;
                Facturacion.Emitir(ventaId);
                registrada = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(Ventana,
                    "La venta quedó guardada, pero NO se pudo registrar en ARCA.\n" +
                    "El programa la va a reintentar solo. También podés hacerlo desde\nVentas realizadas → Imprimir ticket → Ticket fiscal.\n\n" + ex.Message,
                    "ARCA", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { Cursor.Current = Cursors.Default; }
        }
        else if (i == 1)
            MessageBox.Show(Ventana,
                "El ticket fiscal no está activado todavía.\n" +
                "Facturá esta venta con el Facturador de ARCA.");

        if (i == 0) ImprimirConReintento(() => Ticket.Armar(ventaId));
        else if (i == 1 && registrada) ImprimirConReintento(() => Ticket.Armar(ventaId, fiscal: true));
        txtBuscar.Focus();
    }

    private void ImprimirConReintento(Func<List<string>> armar)
    {
        bool reintentar = true;
        while (reintentar)
        {
            try { Ticket.Imprimir(Ventana, armar()); reintentar = false; }
            catch (Exception ex)
            {
                reintentar = Preguntar($"No se pudo imprimir: {ex.Message}\n\n¿Reintentar?");
            }
        }
    }

    private static void MarcarSistema(int ventaId)
    {
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(
            "UPDATE venta SET facturacion = 'SISTEMA' WHERE id = @id", conexion);
        cmd.Parameters.AddWithValue("id", ventaId);
        cmd.ExecuteNonQuery();
    }
}
