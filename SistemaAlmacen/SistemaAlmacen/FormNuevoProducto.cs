using Npgsql;

namespace SistemaAlmacen;

internal class FormNuevoProducto : Form
{
    private readonly TextBox txtCodigo = new() { Width = 250 };
    private readonly TextBox txtNombre = new() { Width = 250, MaxLength = 150 };
    private readonly ComboBox cboTipo = new() { Width = 250, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown numPrecio = Numero(2);
    private readonly NumericUpDown numStock = Numero(3);
    private readonly NumericUpDown numMinimo = Numero(3);
    private readonly NumericUpDown numObjetivo = Numero(3);
    private readonly ComboBox cboProveedor = new() { Width = 250, DropDownStyle = ComboBoxStyle.DropDownList };

    private record ProveedorItem(int? Id, string Nombre) { public override string ToString() => Nombre; }
    private bool hayProveedores;

    private static NumericUpDown Numero(int decimales) =>
        new() { Width = 250, DecimalPlaces = decimales, Maximum = 100_000_000 };

    private readonly int? idEditar;   // null = producto nuevo
    private readonly List<Control> orden = new();   // campos, en el orden en que Enter va bajando
    private Button btnGuardar = null!;

    public FormNuevoProducto(int? id = null)
    {
        idEditar = id;
        Text = id == null ? "Registrar nuevo producto" : "Editar producto";
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        StartPosition = FormStartPosition.CenterParent;

        cboTipo.Items.AddRange(new object[] { "UNIDAD", "FRACCIONABLE" });
        cboTipo.SelectedIndex = 0;

        Tema.Ventana(this);
        var panel = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Padding = new Padding(20) };
        void Fila(string titulo, Control control)
        {
            panel.Controls.Add(new Label { Text = titulo, AutoSize = true, Anchor = AnchorStyles.Left });
            panel.Controls.Add(control);
        }
        Fila("Código de barras", txtCodigo);
        Fila("Nombre", txtNombre);
        Fila("Proveedor", cboProveedor);
        Fila("Tipo", cboTipo);
        if (idEditar == null)
        {
            Fila("Precio (por unidad o kilo)", numPrecio);
            Fila("Stock inicial (u o kg)", numStock);
        }
        Fila("Stock mínimo", numMinimo);
        Fila("Stock objetivo", numObjetivo);

        CargarProveedores();

        orden.AddRange(idEditar == null
            ? new Control[] { txtCodigo, txtNombre, cboProveedor, cboTipo, numPrecio, numStock, numMinimo, numObjetivo }
            : new Control[] { txtCodigo, txtNombre, cboProveedor, cboTipo, numMinimo, numObjetivo });
        foreach (var c in orden.OfType<NumericUpDown>())
            c.Enter += (_, _) => c.Select(0, c.Text.Length);   // al llegar, el número queda seleccionado

        btnGuardar = Tema.Boton("Guardar", true);
        var btnCancelar = Tema.Boton("Cancelar");
        btnCancelar.DialogResult = DialogResult.Cancel;
        btnGuardar.Click += (_, _) => Guardar();
        var botones = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(3, 12, 0, 0) };
        botones.Controls.AddRange(new Control[] { btnGuardar, btnCancelar });
        Fila("", botones);
        Tema.Campos(panel);
        Controls.Add(panel);
        CancelButton = btnCancelar;
        if (idEditar != null) Load += (_, _) => CargarDatos();

        Shown += (_, _) => txtCodigo.Focus();
    }

    private void CargarProveedores()
    {
        cboProveedor.Items.Add(new ProveedorItem(null, idEditar == null ? "Elegí un proveedor…" : "(sin proveedor)"));
        try
        {
            using var conexion = BaseDatos.Abrir();
            using var cmd = new NpgsqlCommand("SELECT id, nombre FROM proveedor WHERE activo ORDER BY nombre", conexion);
            using var r = cmd.ExecuteReader();
            while (r.Read()) { cboProveedor.Items.Add(new ProveedorItem(r.GetInt32(0), r.GetString(1))); hayProveedores = true; }
        }
        catch { }
        cboProveedor.SelectedIndex = 0;
    }

    // Enter baja al campo siguiente (el lector también envía Enter); en el último, guarda.
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Enter)
        {
            Control? actual = this;
            while (actual is ContainerControl cc && cc.ActiveControl != null) actual = cc.ActiveControl;
            while (actual != null && !orden.Contains(actual)) actual = actual.Parent;
            if (actual != null)
            {
                if (actual is ComboBox { DroppedDown: true } lista) { lista.DroppedDown = false; return true; }
                int i = orden.IndexOf(actual);
                if (i < orden.Count - 1) { orden[i + 1].Focus(); return true; }
                btnGuardar.Focus();   // confirma el número escrito antes de guardar
                Guardar();
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void CargarDatos()
    {
        try
        {
            using var conexion = BaseDatos.Abrir();
            using var cmd = new NpgsqlCommand(@"
                SELECT codigo_barras, nombre, tipo, stock_minimo, stock_objetivo, proveedor_id
                FROM producto WHERE id = @id", conexion);
            cmd.Parameters.AddWithValue("id", idEditar!.Value);
            using var lector = cmd.ExecuteReader();
            if (!lector.Read()) { DialogResult = DialogResult.Cancel; return; }
            txtCodigo.Text = lector.IsDBNull(0) ? "" : lector.GetString(0);
            txtNombre.Text = lector.GetString(1);
            cboTipo.SelectedItem = lector.GetString(2);
            numMinimo.Value = lector.GetDecimal(3);
            numObjetivo.Value = lector.GetDecimal(4);
            if (!lector.IsDBNull(5))
                foreach (ProveedorItem item in cboProveedor.Items)
                    if (item.Id == lector.GetInt32(5)) cboProveedor.SelectedItem = item;
        }
        catch (Exception ex) { Avisar(ex.Message); DialogResult = DialogResult.Cancel; }
    }

    private void Guardar()
    {
        string codigo = txtCodigo.Text.Trim();
        string nombre = txtNombre.Text.Trim();
        string tipo = (string)cboTipo.SelectedItem!;

        if (nombre == "" || (idEditar == null && numPrecio.Value <= 0)) { Avisar("Completá el nombre y un precio mayor a cero."); return; }
        if (numObjetivo.Value < numMinimo.Value) { Avisar("El stock objetivo no puede ser menor al mínimo."); return; }
        if (tipo == "UNIDAD" && new[] { numStock.Value, numMinimo.Value, numObjetivo.Value }.Any(v => v % 1 != 0))
        { Avisar("Los productos por unidad llevan stock entero."); return; }

        var proveedor = (cboProveedor.SelectedItem as ProveedorItem)?.Id;
        if (idEditar == null && hayProveedores && proveedor == null)
        { Avisar("Elegí el proveedor del producto."); cboProveedor.Focus(); return; }

        // Para un producto nuevo hay que saber quién lo registra (no hace falta tener la caja abierta).
        if (idEditar == null && !Sesion.Requerir(this)) return;

        try
        {
            using var conexion = BaseDatos.Abrir();
            if (idEditar != null) { Actualizar(conexion, codigo, nombre, tipo, proveedor); return; }
            using var transaccion = conexion.BeginTransaction();

            using var cmd = new NpgsqlCommand(@"
                INSERT INTO producto (codigo_barras, nombre, tipo, precio, stock, stock_minimo, stock_objetivo, proveedor_id)
                VALUES (@codigo, @nombre, @tipo, @precio, @stock, @minimo, @objetivo, @proveedor)
                RETURNING id", conexion, transaccion);
            cmd.Parameters.AddWithValue("codigo", codigo == "" ? (object)DBNull.Value : codigo);
            cmd.Parameters.AddWithValue("nombre", nombre);
            cmd.Parameters.AddWithValue("tipo", tipo);
            cmd.Parameters.AddWithValue("precio", numPrecio.Value);
            cmd.Parameters.AddWithValue("stock", numStock.Value);
            cmd.Parameters.AddWithValue("minimo", numMinimo.Value);
            cmd.Parameters.AddWithValue("objetivo", numObjetivo.Value);
            cmd.Parameters.AddWithValue("proveedor", (object?)proveedor ?? DBNull.Value);
            int id = (int)cmd.ExecuteScalar()!;

            if (numStock.Value > 0)
            {
                using var mov = new NpgsqlCommand(
                    "INSERT INTO movimiento_stock (producto_id, tipo, cantidad) VALUES (@id, 'INGRESO', @cantidad)",
                    conexion, transaccion);
                mov.Parameters.AddWithValue("id", id);
                mov.Parameters.AddWithValue("cantidad", numStock.Value);
                mov.ExecuteNonQuery();
            }

            string unidad = tipo == "UNIDAD" ? "u" : "kg";
            Slack.Aviso(conexion, transaccion, "productos",
                $"*Producto nuevo* · {nombre} · ${numPrecio.Value:N2} · stock {numStock.Value:0.###} {unidad} · registró {Sesion.Nombre}{(cboProveedor.SelectedItem is ProveedorItem { Id: not null } pi ? " · proveedor " + pi.Nombre : "")}",
                "#42a5f5", $"Código: {(codigo == "" ? "(sin código)" : codigo)}");

            transaccion.Commit();
            Slack.EnviarEnSegundoPlano();
            DialogResult = DialogResult.OK;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            Avisar("Ya existe un producto con ese código (puede estar dado de baja).");
        }
        catch (Exception ex) { Avisar(ex.Message); }
    }

    private void Actualizar(NpgsqlConnection conexion, string codigo, string nombre, string tipo, int? proveedor)
    {
        // Valores de antes, para avisar qué cambió.
        string nombreAntes = "", codigoAntes = "", tipoAntes = "", proveedorAntes = "";
        decimal minimoAntes = 0, objetivoAntes = 0;
        using (var leer = new NpgsqlCommand(@"
            SELECT p.nombre, COALESCE(p.codigo_barras, ''), p.tipo, p.stock_minimo, p.stock_objetivo, COALESCE(pr.nombre, '')
            FROM producto p LEFT JOIN proveedor pr ON pr.id = p.proveedor_id WHERE p.id = @id", conexion))
        {
            leer.Parameters.AddWithValue("id", idEditar!.Value);
            using var r = leer.ExecuteReader();
            if (r.Read())
                (nombreAntes, codigoAntes, tipoAntes, minimoAntes, objetivoAntes, proveedorAntes) =
                    (r.GetString(0), r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetDecimal(4), r.GetString(5));
        }
        // No se puede pasar a UNIDAD un producto con stock con decimales.
        using var cmd = new NpgsqlCommand(@"
            UPDATE producto SET codigo_barras = @codigo, nombre = @nombre, tipo = @tipo,
                   stock_minimo = @minimo, stock_objetivo = @objetivo, proveedor_id = @proveedor
            WHERE id = @id AND (@tipo <> 'UNIDAD' OR stock = trunc(stock))", conexion);
        cmd.Parameters.AddWithValue("codigo", codigo == "" ? (object)DBNull.Value : codigo);
        cmd.Parameters.AddWithValue("nombre", nombre);
        cmd.Parameters.AddWithValue("tipo", tipo);
        cmd.Parameters.AddWithValue("minimo", numMinimo.Value);
        cmd.Parameters.AddWithValue("objetivo", numObjetivo.Value);
        cmd.Parameters.AddWithValue("proveedor", (object?)proveedor ?? DBNull.Value);
        cmd.Parameters.AddWithValue("id", idEditar!.Value);
        if (cmd.ExecuteNonQuery() == 0) { Avisar("No se puede pasar a UNIDAD: el stock tiene decimales."); return; }

        var cambios = new List<string>();
        if (nombre != nombreAntes) cambios.Add($"Nombre: {nombreAntes} → {nombre}");
        if (codigo != codigoAntes) cambios.Add($"Código: {(codigoAntes == "" ? "(sin código)" : codigoAntes)} → {(codigo == "" ? "(sin código)" : codigo)}");
        if (tipo != tipoAntes) cambios.Add($"Tipo: {tipoAntes} → {tipo}");
        if (numMinimo.Value != minimoAntes) cambios.Add($"Stock mínimo: {minimoAntes:0.###} → {numMinimo.Value:0.###}");
        if (numObjetivo.Value != objetivoAntes) cambios.Add($"Stock objetivo: {objetivoAntes:0.###} → {numObjetivo.Value:0.###}");
        string proveedorAhora = cboProveedor.SelectedItem is ProveedorItem { Id: not null } pi ? pi.Nombre : "";
        if (proveedorAhora != proveedorAntes)
            cambios.Add($"Proveedor: {(proveedorAntes == "" ? "(ninguno)" : proveedorAntes)} → {(proveedorAhora == "" ? "(ninguno)" : proveedorAhora)}");
        if (cambios.Count > 0)
            Slack.Registrar("productos", $"*Producto editado* · {nombreAntes} · con PIN del dueño", "#ffd54f", string.Join("\n", cambios));
        DialogResult = DialogResult.OK;
    }

    private void Avisar(string mensaje) => MessageBox.Show(this, mensaje, "Aviso");
}
