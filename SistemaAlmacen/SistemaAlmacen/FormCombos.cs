using Npgsql;

namespace SistemaAlmacen;

/// Columna extra de la tabla de combos: porcentaje de descuento (si es null, el combo tiene precio fijo).
internal static class Combos
{
    public static void CrearColumnas()
    {
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand("ALTER TABLE combo ADD COLUMN IF NOT EXISTS porcentaje NUMERIC(5,2)", conexion);
        cmd.ExecuteNonQuery();
    }
}

internal class FormCombos : Seccion
{
    private record Combo(int Id, string Nombre, decimal Precio, bool Activo, string Contenido, decimal? Porcentaje);

    private readonly DataGridView lista = NuevaGrilla();
    private (Keys, Button?)[] atajos = Array.Empty<(Keys, Button?)>();
    private Button? botonEliminar;

    private Combo? Elegido => lista.CurrentRow?.Tag as Combo;

    public override void Enfocar() => lista.Focus();

    public FormCombos() : base("Combos/Descuentos")
    {
        lista.Columns.Add("combo", "COMBO");
        lista.Columns.Add("contenido", "CONTENIDO");
        lista.Columns.Add("precio", "PRECIO");
        lista.Columns.Add("estado", "ESTADO");
        lista.Columns["combo"]!.FillWeight = 110;
        lista.Columns["contenido"]!.FillWeight = 220;
        lista.Columns["precio"]!.FillWeight = 80;
        lista.Columns["estado"]!.FillWeight = 45;
        lista.Columns["precio"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;

        var nuevo = Tema.Boton("+ Nuevo combo  (Insert)", true);
        var modificar = Tema.Boton("Modificar  (F2)");
        var eliminar = Tema.Boton("Eliminar  (Supr)");
        var estado = Tema.Boton("Activar / desactivar  (F3)");
        Armar(Tarjeta(lista), acciones: new Control[] { modificar, estado, eliminar }, principal: nuevo,
              nota: Sesion.EsDueño ? "Como dueño creás y modificás los combos."
                  : "Solo lectura: ves los combos y descuentos vigentes.");
        // Los vendedores solo miran los combos; crear, modificar y borrar es del dueño.
        nuevo.Visible = modificar.Visible = estado.Visible = eliminar.Visible = Sesion.EsDueño;
        botonEliminar = eliminar;
        atajos = new (Keys, Button?)[] { (Keys.Insert, nuevo), (Keys.F2, modificar), (Keys.F3, estado) };

        nuevo.Click += (_, _) =>
        {
            using var f = new FormNuevoCombo();
            if (f.ShowDialog(this) == DialogResult.OK) Cargar();
        };
        modificar.Click += (_, _) =>
        {
            if (Elegido is not { } c) { MessageBox.Show(this, "Seleccioná un combo."); return; }
            using var f = new FormNuevoCombo(c.Id);
            if (f.ShowDialog(this) == DialogResult.OK) Cargar();
        };
        eliminar.Click += (_, _) => Ejecutar(() =>
        {
            if (Elegido is not { } c) { MessageBox.Show(this, "Seleccioná un combo."); return; }
            if (MessageBox.Show(this, $"¿Eliminar el combo {c.Nombre}?", "Confirmar",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            Eliminar(c.Id);
            Slack.Registrar("sistema", $"*Combo eliminado* · {c.Nombre}", "#ba68c8");
            Cargar();
        });
        estado.Click += (_, _) => Ejecutar(() =>
        {
            if (Elegido is not { } c) return;
            using var conexion = BaseDatos.Abrir();
            using var cmd = new NpgsqlCommand("UPDATE combo SET activo = NOT activo WHERE id = @id", conexion);
            cmd.Parameters.AddWithValue("id", c.Id);
            cmd.ExecuteNonQuery();
            Slack.Registrar("sistema", $"*Combo {(c.Activo ? "desactivado" : "activado")}* · {c.Nombre}", "#ba68c8");
            Cargar();
        });
        Shown += (_, _) => Cargar();
    }

    private void Ejecutar(Action accion)
    {
        try { accion(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error"); }
    }

    // Si el combo ya se vendió, se conserva oculto para no romper el historial.
    private static void Eliminar(int id)
    {
        using var conexion = BaseDatos.Abrir();
        using var transaccion = conexion.BeginTransaction();
        using var cmd = new NpgsqlCommand(@"
            DELETE FROM combo_item WHERE combo_id = @id;
            DELETE FROM combo WHERE id = @id
                AND NOT EXISTS (SELECT 1 FROM venta_combo WHERE combo_id = @id);
            UPDATE combo SET activo = FALSE, nombre = left(nombre, 70) || ' (eliminado ' || id || ')'
                WHERE id = @id", conexion, transaccion);
        cmd.Parameters.AddWithValue("id", id);
        cmd.ExecuteNonQuery();
        transaccion.Commit();
    }

    private void Cargar() => Ejecutar(() =>
    {
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(@"
            SELECT c.id, c.nombre,
                   CASE WHEN c.porcentaje IS NULL THEN c.precio
                        ELSE round(sum(round(p.precio * i.cantidad, 2)) * (1 - c.porcentaje / 100), 2) END,
                   c.activo,
                   string_agg(CASE WHEN p.tipo = 'UNIDAD' THEN trunc(i.cantidad)::text || ' u '
                                   ELSE trunc(i.cantidad * 1000)::text || ' g ' END || p.nombre, ' + '),
                   c.porcentaje
            FROM combo c JOIN combo_item i ON i.combo_id = c.id JOIN producto p ON p.id = i.producto_id
            GROUP BY c.id ORDER BY c.nombre", conexion);
        using var r = cmd.ExecuteReader();
        int? antes = Elegido?.Id;
        lista.Rows.Clear();
        while (r.Read())
        {
            var c = new Combo(r.GetInt32(0), r.GetString(1), r.GetDecimal(2), r.GetBoolean(3), r.GetString(4),
                              r.IsDBNull(5) ? null : r.GetDecimal(5));
            string precio = c.Porcentaje is decimal pc ? $"{pc:0.##} % off · ${c.Precio:N2}" : $"${c.Precio:N2}";
            int n = lista.Rows.Add(c.Nombre, c.Contenido, precio, c.Activo ? "Activo" : "Inactivo");
            lista.Rows[n].Tag = c;
            if (!c.Activo) lista.Rows[n].DefaultCellStyle.ForeColor = Tema.Suave;
            if (c.Id == antes) lista.CurrentCell = lista.Rows[n].Cells[0];
        }
    });

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        Atajos.Probar(this, keyData, atajos) ||
        Atajos.Probar(this, keyData, (Keys.Delete, lista.Focused ? botonEliminar : null)) ||
        base.ProcessCmdKey(ref msg, keyData);
}

internal class FormNuevoCombo : Form
{
    private record Producto(int Id, string Nombre, bool Unidad, decimal Precio);

    private readonly Dictionary<int, (Producto Producto, decimal Cantidad)> items = new();
    private readonly TextBox txtNombre = new() { Width = 300, MaxLength = 100 };
    private readonly TextBox txtProducto = new() { Width = 300, PlaceholderText = "Código o nombre y Enter" };
    private readonly ListBox lista = new() { Width = 450, Height = 160 };
    private readonly Label lblNormal = new() { AutoSize = true };
    private readonly NumericUpDown numPrecio = new() { Width = 150, DecimalPlaces = 2, Maximum = 100_000_000 };
    private readonly RadioButton rbFijo = new() { Text = "Precio fijo", AutoSize = true, Checked = true, Margin = new Padding(0, 0, 16, 0) };
    private readonly RadioButton rbPorcentaje = new() { Text = "Porcentaje de descuento", AutoSize = true };
    private readonly NumericUpDown numPorcentaje = new() { Width = 150, DecimalPlaces = 2, Minimum = 0, Maximum = 99.99m };
    private readonly Label lblPrecio = new() { Text = "Precio del combo", AutoSize = true };
    private readonly Label lblPorcentaje = new() { Text = "Porcentaje de descuento (%)", AutoSize = true };
    private readonly Label lblConDescuento = new() { AutoSize = true };
    private decimal? porcentajeAnterior;

    private readonly int? idEditar;   // null = combo nuevo
    private Button? botonQuitar, botonGuardar;
    private decimal precioAnterior;

    public FormNuevoCombo(int? id = null)
    {
        idEditar = id;
        Text = id == null ? "Nuevo combo" : "Modificar combo";
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        StartPosition = FormStartPosition.CenterParent;

        Tema.Ventana(this);
        var guardar = Tema.Boton("Guardar combo  (Ctrl+S)", true);
        var vaciar = Tema.Boton("Vaciar lista");
        var quitar = Tema.Boton("Quitar producto seleccionado  (Supr)");
        var tipoDescuento = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        tipoDescuento.Controls.Add(rbFijo);
        tipoDescuento.Controls.Add(rbPorcentaje);
        var panel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, Padding = new Padding(20) };
        panel.Controls.AddRange(new Control[]
        {
            new Label { Text = "Nombre del combo", AutoSize = true }, txtNombre,
            new Label { Text = "Agregar producto", AutoSize = true }, txtProducto,
            lista, quitar, vaciar, lblNormal,
            new Label { Text = "Cómo se descuenta", AutoSize = true }, tipoDescuento,
            lblPrecio, numPrecio,
            lblPorcentaje, numPorcentaje, lblConDescuento,
            guardar
        });
        Tema.Campos(panel);
        Controls.Add(panel);
        botonQuitar = quitar;
        botonGuardar = guardar;

        txtProducto.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Ejecutar(Agregar);
        };
        rbFijo.CheckedChanged += (_, _) => Modo();
        rbPorcentaje.CheckedChanged += (_, _) => Modo();
        numPorcentaje.ValueChanged += (_, _) => ActualizarConDescuento();
        vaciar.Click += (_, _) => { items.Clear(); Refrescar(); };
        guardar.Click += (_, _) => Ejecutar(Guardar);
        quitar.Click += (_, _) =>
        {
            if (lista.SelectedIndex < 0) return;
            items.Remove(items.Keys.ElementAt(lista.SelectedIndex));
            Refrescar();
        };
        if (idEditar != null) Load += (_, _) => Ejecutar(CargarDatos);
        Refrescar();
        Modo();
    }

    private decimal PrecioNormal() => items.Values.Sum(x => Math.Round(x.Producto.Precio * x.Cantidad, 2));

    // Con porcentaje el precio del combo se recalcula solo cuando cambia el precio de un producto.
    private void Modo()
    {
        bool porcentaje = rbPorcentaje.Checked;
        lblPrecio.Visible = numPrecio.Visible = !porcentaje;
        lblPorcentaje.Visible = numPorcentaje.Visible = lblConDescuento.Visible = porcentaje;
        ActualizarConDescuento();
    }

    private void ActualizarConDescuento() =>
        lblConDescuento.Text = $"Hoy queda en: ${Math.Round(PrecioNormal() * (1 - numPorcentaje.Value / 100m), 2, MidpointRounding.AwayFromZero):N2}" +
                               "  (se actualiza si cambian los precios)";

    private void Ejecutar(Action accion)
    {
        try { accion(); }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            MessageBox.Show(this, "Ya existe un combo con ese nombre.");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error"); }
    }

    private void CargarDatos()
    {
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(@"
            SELECT c.nombre, c.precio, p.id, p.nombre, p.tipo = 'UNIDAD', p.precio, i.cantidad, c.porcentaje
            FROM combo c JOIN combo_item i ON i.combo_id = c.id JOIN producto p ON p.id = i.producto_id
            WHERE c.id = @id", conexion);
        cmd.Parameters.AddWithValue("id", idEditar!.Value);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            txtNombre.Text = r.GetString(0);
            precioAnterior = r.GetDecimal(1);
            var producto = new Producto(r.GetInt32(2), r.GetString(3), r.GetBoolean(4), r.GetDecimal(5));
            items[producto.Id] = (producto, r.GetDecimal(6));
            porcentajeAnterior = r.IsDBNull(7) ? null : r.GetDecimal(7);
        }
        if (porcentajeAnterior is decimal pc) { numPorcentaje.Value = pc; rbPorcentaje.Checked = true; }
        else numPrecio.Value = precioAnterior;
        Refrescar();
        Modo();
    }

    private void Agregar()
    {
        string texto = txtProducto.Text.Trim();
        if (texto == "") return;
        txtProducto.SelectAll();

        var encontrados = new List<Producto>();
        using (var conexion = BaseDatos.Abrir())
        {
            using var cmd = new NpgsqlCommand(@"
                SELECT id, nombre, tipo = 'UNIDAD', precio FROM producto
                WHERE activo AND (codigo_barras = @t OR strpos(lower(nombre), lower(@t)) > 0)
                ORDER BY nombre", conexion);
            cmd.Parameters.AddWithValue("t", texto);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                encontrados.Add(new Producto(r.GetInt32(0), r.GetString(1), r.GetBoolean(2), r.GetDecimal(3)));
        }
        if (encontrados.Count == 0) { MessageBox.Show(this, "No se encontró el producto."); return; }

        int i = encontrados.Count == 1 ? 0 : Dialogos.Elegir(this, "Productos", encontrados.Select(p => p.Nombre));
        if (i < 0) return;
        var producto = encontrados[i];
        var dato = Dialogos.PedirNumero(this, producto.Nombre,
            producto.Unidad ? "Unidades que lleva el combo" : "GRAMOS que lleva el combo",
            0, 0, producto.Unidad ? 1 : 0, esCantidad: true);
        if (dato is not > 0) return;

        items[producto.Id] = (producto, producto.Unidad ? dato.Value : dato.Value / 1000m);
        txtProducto.Clear();
        Refrescar();
    }

    private void Refrescar()
    {
        lista.Items.Clear();
        foreach (var x in items.Values)
            lista.Items.Add(x.Producto.Unidad
                ? $"{x.Cantidad:0} u {x.Producto.Nombre}"
                : $"{x.Cantidad * 1000:0} g {x.Producto.Nombre}");
        lblNormal.Text = $"Precio normal: ${PrecioNormal():N2}";
        ActualizarConDescuento();
    }

    private void Guardar()
    {
        string nombre = txtNombre.Text.Trim();
        decimal normal = items.Values.Sum(x => Math.Round(x.Producto.Precio * x.Cantidad, 2));
        if (nombre == "" || items.Count == 0) { MessageBox.Show(this, "Completá el nombre y agregá productos."); return; }
        decimal? porcentaje = rbPorcentaje.Checked ? numPorcentaje.Value : null;
        decimal precio = numPrecio.Value;
        if (porcentaje is decimal pct)
        {
            if (pct <= 0 || pct >= 100) { MessageBox.Show(this, "El porcentaje debe ser mayor a 0 y menor a 100."); return; }
            // Se guarda el precio de hoy; al vender se recalcula con los precios del momento.
            precio = Math.Round(normal * (1 - pct / 100m), 2, MidpointRounding.AwayFromZero);
            if (precio <= 0) { MessageBox.Show(this, "Con ese porcentaje el combo quedaría gratis."); return; }
        }
        else if (numPrecio.Value <= 0 || numPrecio.Value >= normal)
        { MessageBox.Show(this, "El precio del combo debe ser mayor a cero y menor al precio normal."); return; }

        using var conexion = BaseDatos.Abrir();
        // El PIN se pide solo si se fija o cambia el precio o el porcentaje.
        bool cambioPrecio = porcentaje is decimal p2 ? p2 != porcentajeAnterior
            : porcentajeAnterior != null || numPrecio.Value != precioAnterior;
        if (cambioPrecio && !Dialogos.ValidarPin(this, conexion)) return;
        using var transaccion = conexion.BeginTransaction();
        using var cmd = new NpgsqlCommand(idEditar == null
            ? "INSERT INTO combo (nombre, precio, porcentaje) VALUES (@n, @p, @pc) RETURNING id"
            : @"DELETE FROM combo_item WHERE combo_id = @id;
                UPDATE combo SET nombre = @n, precio = @p, porcentaje = @pc WHERE id = @id RETURNING id",
            conexion, transaccion);
        cmd.Parameters.AddWithValue("n", nombre);
        cmd.Parameters.AddWithValue("p", precio);
        cmd.Parameters.Add("pc", NpgsqlTypes.NpgsqlDbType.Numeric).Value = (object?)porcentaje ?? DBNull.Value;
        if (idEditar != null) cmd.Parameters.AddWithValue("id", idEditar.Value);
        int comboId = (int)cmd.ExecuteScalar()!;

        foreach (var x in items.Values)
        {
            using var item = new NpgsqlCommand(
                "INSERT INTO combo_item (combo_id, producto_id, cantidad) VALUES (@c, @p, @q)", conexion, transaccion);
            item.Parameters.AddWithValue("c", comboId);
            item.Parameters.AddWithValue("p", x.Producto.Id);
            item.Parameters.AddWithValue("q", x.Cantidad);
            item.ExecuteNonQuery();
        }
        transaccion.Commit();
        string cuanto = porcentaje is decimal d ? $"{d:0.##} % de descuento (hoy ${precio:N2})" : $"${precio:N2}";
        Slack.Registrar("sistema", idEditar == null
            ? $"*Combo creado* · {nombre} · {cuanto}"
            : $"*Combo modificado* · {nombre} · {cuanto}", "#ba68c8");
        DialogResult = DialogResult.OK;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        Atajos.Probar(this, keyData, (Keys.Control | Keys.S, botonGuardar),
                                     (Keys.Delete, lista.Focused ? botonQuitar : null)) ||
        base.ProcessCmdKey(ref msg, keyData);
}
