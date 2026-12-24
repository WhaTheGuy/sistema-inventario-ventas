using Npgsql;

namespace SistemaAlmacen;

/// Proveedores: creación de tablas, teléfono de WhatsApp y armado del pedido.
internal static class Proveedores
{
    public static void CrearTablas()
    {
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(@"
            CREATE TABLE IF NOT EXISTS proveedor (
                id SERIAL PRIMARY KEY,
                nombre VARCHAR(80) NOT NULL UNIQUE,
                telefono VARCHAR(20) NOT NULL DEFAULT '',
                activo BOOLEAN NOT NULL DEFAULT TRUE);
            ALTER TABLE producto ADD COLUMN IF NOT EXISTS proveedor_id INTEGER REFERENCES proveedor(id) ON DELETE SET NULL;",
            conexion);
        cmd.ExecuteNonQuery();
    }

    /// Deja el número como lo pide WhatsApp para Argentina: 549 + código de área + número (13 dígitos).
    /// Devuelve null si no se entiende.
    public static string? NormalizarTelefono(string texto)
    {
        string d = new(texto.Where(char.IsDigit).ToArray());
        if (d.StartsWith("00")) d = d[2..];
        if (d.StartsWith("54"))
        {
            string resto = d[2..];
            d = resto.StartsWith("9") ? d : "549" + resto;
        }
        else
        {
            if (d.StartsWith("0")) d = d[1..];
            d = "549" + d;
        }
        return d.Length == 13 ? d : null;
    }

    public static string LinkWhatsApp(string telefono, string mensaje) =>
        $"https://wa.me/{telefono}?text={Uri.EscapeDataString(mensaje)}";

    /// Mensaje de pedido; si la lista es larga se corta para que el link no sea enorme.
    public static string ArmarPedido(string proveedor, IEnumerable<(string Producto, decimal Cantidad, string Unidad)> items)
    {
        string inicio = $"Hola {proveedor}, te paso el pedido de La Mendocina:\n";
        const string final = "Gracias.";
        var texto = new System.Text.StringBuilder(inicio);
        foreach (var (producto, cantidad, unidad) in items)
        {
            string linea = $"• {producto}: {cantidad:0.###} {unidad}\n";
            if (Uri.EscapeDataString(texto + linea + "(sigue en el PDF)\n" + final).Length > 1500)
            {
                texto.Append("(sigue en el PDF)\n");
                break;
            }
            texto.Append(linea);
        }
        return texto + final;
    }
}

internal class FormProveedores : Seccion
{
    private record Proveedor(int Id, string Nombre, string Telefono, bool Activo, long Productos);

    private readonly DataGridView lista = NuevaGrilla();
    private (Keys, Button?)[] atajos = Array.Empty<(Keys, Button?)>();
    private Button? botonEliminar;

    private Proveedor? Elegido => lista.CurrentRow?.Tag as Proveedor;

    public override void Enfocar() => lista.Focus();

    public FormProveedores() : base("Proveedores")
    {
        lista.Columns.Add("nombre", "NOMBRE");
        lista.Columns.Add("whatsapp", "WHATSAPP");
        lista.Columns.Add("productos", "PRODUCTOS");
        lista.Columns.Add("estado", "ESTADO");
        lista.Columns["nombre"]!.FillWeight = 220;

        var agregar = Tema.Boton("+ Agregar  (Insert)", true);
        var modificar = Tema.Boton("Editar  (F2)");
        var estado = Tema.Boton("Activar / desactivar  (F3)");
        var eliminar = Tema.Boton("Eliminar  (Supr)");
        var asignar = Tema.Boton("Asignar productos…  (F4)");
        Armar(Tarjeta(lista), acciones: new Control[] { modificar, estado, asignar, eliminar }, principal: agregar,
              nota: Sesion.EsDueño ? "Como dueño podés agregar, editar y asignar productos (pide PIN)."
                  : "Solo lectura: podés ver los proveedores y sus teléfonos, pero no modificarlos.");
        botonEliminar = eliminar;
        atajos = new (Keys, Button?)[] { (Keys.Insert, agregar), (Keys.F2, modificar), (Keys.F3, estado), (Keys.F4, asignar) };
        // Los vendedores solo miran la lista; modificar es del dueño.
        if (!Sesion.EsDueño)
            foreach (var b in new Button[] { agregar, modificar, estado, asignar, eliminar }) b.Visible = false;

        agregar.Click += (_, _) => Editar(null);
        modificar.Click += (_, _) => { if (Elegido is { } p) Editar(p); else Elegir(); };
        lista.CellDoubleClick += (_, e) => { if (Sesion.EsDueño && e.RowIndex >= 0 && Elegido is { } p) Editar(p); };
        estado.Click += (_, _) =>
        {
            if (Elegido is not { } p) { Elegir(); return; }
            if (Autorizado()) Guardar($"*Proveedor {(p.Activo ? "desactivado" : "activado")}* · {p.Nombre}", "UPDATE proveedor SET activo = NOT activo WHERE id = @id", ("id", p.Id));
        };
        eliminar.Click += (_, _) =>
        {
            if (Elegido is not { } p) { Elegir(); return; }
            if (MessageBox.Show(this,
                    $"¿Eliminar a {p.Nombre}?\nSus {p.Productos} productos quedan sin proveedor.", "Confirmar",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            if (Autorizado()) Guardar($"*Proveedor eliminado* · {p.Nombre} ({p.Productos} productos quedan sin proveedor)", "DELETE FROM proveedor WHERE id = @id", ("id", p.Id));
        };
        asignar.Click += (_, _) =>
        {
            if (!Autorizado()) return;
            using var f = new FormAsignarProveedor();
            f.ShowDialog(this);
            Cargar();
        };
        Shown += (_, _) => Cargar();
    }

    private void Elegir() => MessageBox.Show(this, "Seleccioná un proveedor de la lista.");

    private void Editar(Proveedor? actual)
    {
        if (!Autorizado()) return;
        var nombre = Dialogos.PedirTexto(this, actual == null ? "Agregar proveedor" : "Editar proveedor", "Nombre", actual?.Nombre ?? "");
        if (string.IsNullOrEmpty(nombre)) return;
        var telefono = Dialogos.PedirTexto(this, "WhatsApp del proveedor",
            "Código de área sin 0 y número sin 15. Ejemplo: 2614123456. Podés dejarlo vacío.", actual?.Telefono ?? "");
        if (telefono == null) return;
        string guardado = "";
        if (telefono != "")
        {
            guardado = Proveedores.NormalizarTelefono(telefono) ?? "";
            if (guardado == "")
            {
                MessageBox.Show(this, "No entiendo ese número. Escribilo con el código de área, sin 0 y sin 15 (ejemplo: 2614123456).");
                return;
            }
        }
        if (actual == null)
            Guardar($"*Proveedor agregado* · {nombre}", "INSERT INTO proveedor (nombre, telefono) VALUES (@n, @t)", ("n", nombre), ("t", guardado));
        else
            Guardar($"*Proveedor modificado* · {actual.Nombre}{(actual.Nombre == nombre ? "" : " → " + nombre)}", "UPDATE proveedor SET nombre = @n, telefono = @t WHERE id = @id", ("n", nombre), ("t", guardado), ("id", actual.Id));
    }

    private bool Autorizado()
    {
        try
        {
            using var conexion = BaseDatos.Abrir();
            return Dialogos.ValidarPin(this, conexion);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error"); return false; }
    }

    private void Guardar(string aviso, string sql, params (string Nombre, object Valor)[] parametros)
    {
        try
        {
            using var conexion = BaseDatos.Abrir();
            using var cmd = new NpgsqlCommand(sql, conexion);
            foreach (var p in parametros) cmd.Parameters.AddWithValue(p.Nombre, p.Valor);
            cmd.ExecuteNonQuery();
            Slack.Registrar("sistema", aviso + " · con PIN del dueño", "#ba68c8");
            Cargar();
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            MessageBox.Show(this, "Ya existe un proveedor con ese nombre.");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error"); }
    }

    private void Cargar()
    {
        try
        {
            using var conexion = BaseDatos.Abrir();
            using var cmd = new NpgsqlCommand(@"
                SELECT p.id, p.nombre, p.telefono, p.activo,
                       (SELECT count(*) FROM producto x WHERE x.proveedor_id = p.id AND x.activo)
                FROM proveedor p ORDER BY p.nombre", conexion);
            using var r = cmd.ExecuteReader();
            int? antes = Elegido?.Id;
            lista.Rows.Clear();
            while (r.Read())
            {
                var p = new Proveedor(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetInt64(4));
                int n = lista.Rows.Add(p.Nombre, p.Telefono == "" ? "sin WhatsApp" : "+" + p.Telefono, p.Productos,
                                       p.Activo ? "Activo" : "Inactivo");
                lista.Rows[n].Tag = p;
                if (!p.Activo) lista.Rows[n].DefaultCellStyle.ForeColor = Tema.Suave;
                if (p.Id == antes) lista.CurrentCell = lista.Rows[n].Cells[0];
            }
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error"); }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        Atajos.Probar(this, keyData, atajos) ||
        Atajos.Probar(this, keyData, (Keys.Delete, lista.Focused ? botonEliminar : null)) ||
        base.ProcessCmdKey(ref msg, keyData);
}

/// Asigna proveedor a varios productos a la vez (para los que ya estaban cargados).
internal class FormAsignarProveedor : Form
{
    private record Item(int? Id, string Nombre) { public override string ToString() => Nombre; }

    private readonly ComboBox cboProveedor = new() { Width = 260, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox txtBuscar = new() { Width = 220, PlaceholderText = "Buscar producto" };
    private readonly CheckBox chkSin = new() { Text = "Solo sin proveedor", AutoSize = true, Checked = true };
    private readonly DataGridView grilla = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
    };
    private readonly List<(int Id, string Nombre, string Proveedor)> productos = new();
    private readonly HashSet<int> tildados = new();
    private bool cargando;

    public FormAsignarProveedor()
    {
        Text = "Asignar proveedor a productos";
        Size = new Size(900, 640);
        StartPosition = FormStartPosition.CenterParent;

        grilla.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "", FillWeight = 8 });
        grilla.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Producto", ReadOnly = true, FillWeight = 60 });
        grilla.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Proveedor actual", ReadOnly = true, FillWeight = 32 });

        var arriba = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
        arriba.Controls.AddRange(new Control[] { txtBuscar, chkSin });
        var asignar = Tema.Boton("Asignar a los tildados", true);
        var quitar = Tema.Boton("Quitar proveedor a los tildados");
        var todos = Tema.Boton("Tildar los que se ven");
        var abajo = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6) };
        abajo.Controls.AddRange(new Control[] { new Label { Text = "Proveedor:", AutoSize = true, Margin = new Padding(0, 8, 4, 0) },
                                                cboProveedor, asignar, quitar, todos });
        Tema.Ventana(this);
        Tema.Grilla(grilla);
        arriba.Padding = new Padding(16, 12, 16, 4);
        abajo.Padding = new Padding(16, 6, 16, 10);
        var tarjeta = Seccion.Tarjeta(grilla);
        tarjeta.Margin = Padding.Empty;
        var centro = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 4, 16, 4) };
        centro.Controls.Add(tarjeta);
        Controls.Add(centro);
        Controls.Add(arriba);
        Controls.Add(abajo);
        Tema.Campos(arriba);
        Tema.Campos(abajo);

        grilla.CurrentCellDirtyStateChanged += (_, _) => { if (grilla.IsCurrentCellDirty) grilla.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        grilla.CellValueChanged += (_, e) =>
        {
            if (cargando || e.ColumnIndex != 0 || e.RowIndex < 0) return;
            int id = (int)grilla.Rows[e.RowIndex].Tag!;
            if (grilla.Rows[e.RowIndex].Cells[0].Value is true) tildados.Add(id); else tildados.Remove(id);
        };
        txtBuscar.TextChanged += (_, _) => Mostrar();
        chkSin.CheckedChanged += (_, _) => Mostrar();
        todos.Click += (_, _) =>
        {
            foreach (DataGridViewRow f in grilla.Rows) f.Cells[0].Value = true;
        };
        asignar.Click += (_, _) =>
        {
            if (cboProveedor.SelectedItem is not Item { Id: not null } p) { MessageBox.Show(this, "Elegí un proveedor."); return; }
            Aplicar(p.Id);
        };
        quitar.Click += (_, _) => Aplicar(null);
        Shown += (_, _) => Cargar();
    }

    private void Aplicar(int? proveedor)
    {
        if (tildados.Count == 0) { MessageBox.Show(this, "Tildá al menos un producto."); return; }
        try
        {
            using var conexion = BaseDatos.Abrir();
            using var cmd = new NpgsqlCommand("UPDATE producto SET proveedor_id = @p WHERE id = ANY(@ids)", conexion);
            cmd.Parameters.AddWithValue("p", (object?)proveedor ?? DBNull.Value);
            cmd.Parameters.AddWithValue("ids", tildados.ToArray());
            int n = cmd.ExecuteNonQuery();
            string provNombre = proveedor.HasValue && cboProveedor.SelectedItem is Item it ? it.Nombre : "(ninguno)";
            Slack.Registrar("productos", $"*Proveedor asignado* · {provNombre} · {n} productos · con PIN del dueño", "#ba68c8");
            tildados.Clear();
            Cargar();
            MessageBox.Show(this, $"{n} productos actualizados.");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error"); }
    }

    private void Cargar()
    {
        try
        {
            using var conexion = BaseDatos.Abrir();
            cboProveedor.Items.Clear();
            using (var cmd = new NpgsqlCommand("SELECT id, nombre FROM proveedor WHERE activo ORDER BY nombre", conexion))
            using (var r = cmd.ExecuteReader())
                while (r.Read()) cboProveedor.Items.Add(new Item(r.GetInt32(0), r.GetString(1)));
            if (cboProveedor.Items.Count > 0) cboProveedor.SelectedIndex = 0;

            productos.Clear();
            using (var cmd = new NpgsqlCommand(@"
                SELECT p.id, p.nombre, COALESCE(pr.nombre, '')
                FROM producto p LEFT JOIN proveedor pr ON pr.id = p.proveedor_id
                WHERE p.activo ORDER BY p.nombre", conexion))
            using (var r = cmd.ExecuteReader())
                while (r.Read()) productos.Add((r.GetInt32(0), r.GetString(1), r.GetString(2)));
            Mostrar();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error"); }
    }

    private void Mostrar()
    {
        cargando = true;
        grilla.Rows.Clear();
        string buscar = txtBuscar.Text.Trim();
        foreach (var p in productos)
        {
            if (chkSin.Checked && p.Proveedor != "") continue;
            if (buscar != "" && !p.Nombre.Contains(buscar, StringComparison.CurrentCultureIgnoreCase)) continue;
            int i = grilla.Rows.Add(tildados.Contains(p.Id), p.Nombre, p.Proveedor == "" ? "—" : p.Proveedor);
            grilla.Rows[i].Tag = p.Id;
        }
        cargando = false;
    }
}
