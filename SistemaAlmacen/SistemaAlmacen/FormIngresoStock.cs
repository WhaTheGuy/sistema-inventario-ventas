using Npgsql;

namespace SistemaAlmacen;

/// Suma stock de varios productos: se escanea el código (cada lectura suma 1) o se busca por nombre.
/// Solo aumenta; para corregir hacia abajo está "Ajustar stock" (PIN del dueño).
internal class FormIngresoStock : Form
{
    private record Prod(int Id, string Nombre, bool Unidad);
    private class Linea { public Prod P = null!; public decimal Cantidad; }

    private readonly TextBox txtBuscar = new() { PlaceholderText = "Escaneá el código o escribí el nombre y Enter", Font = Tema.Letra(12) };
    private readonly DataGridView grilla = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
    };
    private readonly List<Linea> lineas = new();
    private bool cargando;

    public FormIngresoStock()
    {
        Text = "Ingresar stock";
        Size = new Size(760, 560);
        StartPosition = FormStartPosition.CenterParent;
        Tema.Ventana(this);
        Tema.Grilla(grilla);
        grilla.ReadOnly = false;

        grilla.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Producto", ReadOnly = true, FillWeight = 65 });
        grilla.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Cantidad que ingresa", FillWeight = 25 });
        grilla.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Medida", ReadOnly = true, FillWeight = 10 });

        var ayuda = new Label
        {
            Text = "Cada código escaneado suma 1 unidad. Podés corregir la cantidad en la tabla (clic en el número).",
            AutoSize = true, ForeColor = Tema.Suave, Margin = new Padding(0, 6, 0, 0)
        };
        var arriba = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(10) };
        txtBuscar.Width = 600;
        arriba.Controls.Add(txtBuscar);
        arriba.Controls.Add(ayuda);

        var confirmar = Tema.Boton("Confirmar ingreso", true);
        var quitar = Tema.Boton("Quitar la fila");
        var cancelar = Tema.Boton("Cancelar");
        cancelar.DialogResult = DialogResult.Cancel;
        var abajo = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(10) };
        abajo.Controls.AddRange(new Control[] { confirmar, quitar, cancelar });
        CancelButton = cancelar;
        Controls.Add(grilla);
        Controls.Add(abajo);
        Controls.Add(arriba);

        txtBuscar.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Ejecutar(() => Buscar(txtBuscar.Text.Trim()));
        };
        grilla.CellEndEdit += (_, e) =>
        {
            if (cargando || e.ColumnIndex != 1 || e.RowIndex < 0) return;
            var linea = lineas[e.RowIndex];
            string texto = Convert.ToString(grilla.Rows[e.RowIndex].Cells[1].Value) ?? "";
            if (decimal.TryParse(texto, out var n) && n > 0 && (!linea.P.Unidad || n % 1 == 0)) linea.Cantidad = n;
            else MessageBox.Show(this, linea.P.Unidad ? "Escribí una cantidad entera mayor a cero." : "Escribí una cantidad mayor a cero.");
            Mostrar();
            BeginInvoke(() => txtBuscar.Focus());   // para seguir escaneando sin tocar nada
        };
        quitar.Click += (_, _) =>
        {
            if (grilla.CurrentRow == null) return;
            lineas.RemoveAt(grilla.CurrentRow.Index);
            Mostrar();
            txtBuscar.Focus();
        };
        confirmar.Click += (_, _) => Ejecutar(Confirmar);
        Shown += (_, _) => txtBuscar.Focus();
    }

    private void Ejecutar(Action accion)
    {
        try { accion(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error"); }
    }

    private void Buscar(string texto)
    {
        if (texto == "") return;
        var encontrados = new List<Prod>();
        bool exacto = false;
        using (var conexion = BaseDatos.Abrir())
        using (var cmd = new NpgsqlCommand(@"
            SELECT id, nombre, tipo = 'UNIDAD', codigo_barras = @t
            FROM producto WHERE activo AND (codigo_barras = @t OR nombre ILIKE '%' || @t || '%')
            ORDER BY (codigo_barras = @t) DESC, nombre LIMIT 20", conexion))
        {
            cmd.Parameters.AddWithValue("t", texto);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (encontrados.Count == 0) exacto = !r.IsDBNull(3) && r.GetBoolean(3);
                encontrados.Add(new Prod(r.GetInt32(0), r.GetString(1), r.GetBoolean(2)));
            }
        }
        if (encontrados.Count == 0) { MessageBox.Show(this, "No encontré ese producto."); }
        else if (exacto || encontrados.Count == 1) Agregar(encontrados[0]);
        else
        {
            int i = Dialogos.Elegir(this, "¿Cuál producto?", encontrados.Select(p => p.Nombre));
            if (i >= 0) Agregar(encontrados[i]);
        }
        txtBuscar.Clear();
        txtBuscar.Focus();
    }

    private void Agregar(Prod p)
    {
        decimal cantidad = 1;
        if (!p.Unidad)
        {
            var kilos = Dialogos.PedirNumero(this, "Ingresar stock", $"{p.Nombre}: ¿cuántos kilos ingresan?", 3, 0.001m);
            if (kilos == null || kilos <= 0) return;
            cantidad = kilos.Value;
        }
        var existente = lineas.FirstOrDefault(l => l.P.Id == p.Id);
        if (existente != null) existente.Cantidad += cantidad;
        else lineas.Add(new Linea { P = p, Cantidad = cantidad });
        Mostrar();
    }

    private void Mostrar()
    {
        cargando = true;
        grilla.Rows.Clear();
        foreach (var l in lineas)
            grilla.Rows.Add(l.P.Nombre, l.P.Unidad ? l.Cantidad.ToString("0") : l.Cantidad.ToString("0.###"), l.P.Unidad ? "u" : "kg");
        cargando = false;
        if (grilla.Rows.Count > 0) grilla.CurrentCell = grilla.Rows[grilla.Rows.Count - 1].Cells[1];
    }

    private void Confirmar()
    {
        if (lineas.Count == 0) { MessageBox.Show(this, "Todavía no cargaste ningún producto."); return; }
        string resumen = string.Join("\n", lineas.Select(l => $"{l.P.Nombre}: +{l.Cantidad:0.###} {(l.P.Unidad ? "u" : "kg")}"));
        if (MessageBox.Show(this, resumen + "\n\n¿Confirmar el ingreso de stock?", "Ingresar stock", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        if (!Sesion.Requerir(this)) return;

        using var conexion = BaseDatos.Abrir();
        using var transaccion = conexion.BeginTransaction();
        foreach (var l in lineas)
        {
            using var cmd = new NpgsqlCommand(@"
                UPDATE producto SET stock = stock + @c WHERE id = @p;
                INSERT INTO movimiento_stock (producto_id, tipo, cantidad, vendedor_id) VALUES (@p, 'INGRESO', @c, @v)", conexion, transaccion);
            cmd.Parameters.AddWithValue("p", l.P.Id);
            cmd.Parameters.AddWithValue("c", l.Cantidad);
            cmd.Parameters.AddWithValue("v", Sesion.VendedorId!.Value);
            cmd.ExecuteNonQuery();
        }
        string linea = lineas.Count == 1
            ? $"*Ingreso de stock* · {lineas[0].P.Nombre} · +{lineas[0].Cantidad:0.###} {(lineas[0].P.Unidad ? "u" : "kg")} · {Sesion.Nombre}"
            : $"*Ingreso de stock* · {lineas.Count} productos · {Sesion.Nombre}";
        Slack.Aviso(conexion, transaccion, "productos", linea, "#26a69a", resumen);
        transaccion.Commit();
        Slack.EnviarEnSegundoPlano();
        DialogResult = DialogResult.OK;
    }
}
