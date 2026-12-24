using System.Data;
using System.Globalization;
using Npgsql;

namespace SistemaAlmacen;

/// Cuentas corrientes de los vendedores: se llevan productos del local y quedan anotados a su nombre.
/// - Crear, quitar una línea, saldar, eliminar y sacar el reporte: PIN del dueño.
/// - Cargar productos: PIN del vendedor titular (o del dueño). Ver la cuenta: cualquiera.
internal static class Cuentas
{
    public static void CrearTablas()
    {
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(@"
            CREATE TABLE IF NOT EXISTS cuenta_corriente (
                id SERIAL PRIMARY KEY,
                vendedor_id INTEGER NOT NULL UNIQUE REFERENCES vendedor(id),
                creada TIMESTAMPTZ NOT NULL DEFAULT now());
            CREATE TABLE IF NOT EXISTS cuenta_item (
                id SERIAL PRIMARY KEY,
                cuenta_id INTEGER NOT NULL REFERENCES cuenta_corriente(id) ON DELETE CASCADE,
                producto_id INTEGER,
                producto VARCHAR(150) NOT NULL,
                cantidad NUMERIC(12,3) NOT NULL CHECK (cantidad > 0),
                precio_unitario NUMERIC(12,2) NOT NULL,
                total NUMERIC(12,2) NOT NULL,
                fecha TIMESTAMPTZ NOT NULL DEFAULT now(),
                autorizo VARCHAR(60) NOT NULL DEFAULT '',
                estado VARCHAR(10) NOT NULL DEFAULT 'PENDIENTE' CHECK (estado IN ('PENDIENTE','SALDADO','QUITADO')));
            ALTER TABLE cuenta_item ADD COLUMN IF NOT EXISTS descuento NUMERIC(5,2) NOT NULL DEFAULT 0;", conexion);
        cmd.ExecuteNonQuery();
    }

    public static string Dinero(decimal m) => "$" + m.ToString("N2");

    /// Descuento (en %) que se aplica a lo que se lleva cada vendedor. Lo define el dueño; si nunca se cambió, 10.
    public static decimal Descuento(NpgsqlConnection conexion)
    {
        using var cmd = new NpgsqlCommand("SELECT valor FROM configuracion WHERE clave = 'descuento_cuentas'", conexion);
        return cmd.ExecuteScalar() is string v && decimal.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out var d)
            ? Math.Clamp(d, 0, 100) : 10m;
    }

    public static void GuardarDescuento(NpgsqlConnection conexion, decimal porcentaje)
    {
        string valor = porcentaje.ToString(CultureInfo.InvariantCulture);
        using var cmd = new NpgsqlCommand(
            "UPDATE configuracion SET valor = @v WHERE clave = 'descuento_cuentas'", conexion);
        cmd.Parameters.AddWithValue("v", valor);
        if (cmd.ExecuteNonQuery() > 0) return;
        using var nuevo = new NpgsqlCommand(
            "INSERT INTO configuracion (clave, valor) VALUES ('descuento_cuentas', @v)", conexion);
        nuevo.Parameters.AddWithValue("v", valor);
        nuevo.ExecuteNonQuery();
    }

    public static decimal Importe(decimal precio, decimal cantidad, decimal descuento) =>
        Math.Round(precio * cantidad * (100 - descuento) / 100m, 2, MidpointRounding.AwayFromZero);
}

internal class FormCuentas : Seccion
{
    private record Cuenta(int Id, int VendedorId, string Nombre, long Items, decimal Total);
    private record Item(int Id, int? ProductoId, string Producto, decimal Cantidad, decimal Total);

    private readonly DataGridView cuentas = NuevaGrilla();
    private readonly DataGridView detalle = NuevaGrilla();
    private readonly Label lblTotal = new();
    private bool cargando;

    private Cuenta? Elegida => cuentas.CurrentRow?.Tag as Cuenta;

    public override void Enfocar() => cuentas.Focus();

    public FormCuentas() : base("Cuentas corrientes")
    {
        cuentas.Columns.Add("vendedor", "VENDEDOR");
        cuentas.Columns.Add("productos", "PRODUCTOS PENDIENTES");
        cuentas.Columns.Add("total", "TOTAL PENDIENTE");
        cuentas.Columns["vendedor"]!.FillWeight = 200;
        cuentas.Columns["total"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;

        detalle.Columns.Add("fecha", "FECHA");
        detalle.Columns.Add("producto", "PRODUCTO");
        detalle.Columns.Add("cantidad", "CANTIDAD");
        detalle.Columns.Add("precio", "PRECIO");
        detalle.Columns.Add("descuento", "DESC.");
        detalle.Columns.Add("total", "TOTAL");
        detalle.Columns.Add("autorizo", "AUTORIZÓ");
        detalle.Columns["producto"]!.FillWeight = 220;
        foreach (var c in new[] { "cantidad", "precio", "descuento", "total" })
            detalle.Columns[c]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;

        var division = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        division.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        division.RowStyles.Add(new RowStyle(SizeType.Percent, 35));
        division.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        division.RowStyles.Add(new RowStyle(SizeType.Percent, 65));
        var arriba = Tarjeta(cuentas);
        var abajo = Tarjeta(detalle);
        arriba.Margin = abajo.Margin = Padding.Empty;
        division.Controls.Add(arriba, 0, 0);
        division.Controls.Add(new Label
        {
            Text = "PRODUCTOS DE LA CUENTA SELECCIONADA", AutoSize = true, ForeColor = Tema.Suave,
            Font = Tema.Letra(8.5f), Margin = new Padding(0, 12, 0, 6)
        }, 0, 1);
        division.Controls.Add(abajo, 0, 2);

        var nueva = Tema.Boton("+ Nueva cuenta", true);
        var cargar = Tema.Boton("Cargar productos");
        var quitar = Tema.Boton("Quitar línea");
        var saldar = Tema.Boton("Saldar cuenta");
        var pdf = Tema.Boton("Imprimir PDF");
        var slack = Tema.Boton("Enviar a Slack");
        var eliminar = Tema.Boton("Eliminar cuenta");
        var descuento = Tema.Boton("Cambiar descuento");
        Armar(division, acciones: new Control[] { cargar, quitar, saldar, pdf, slack, descuento, eliminar },
              principal: nueva, dato: lblTotal,
              nota: Sesion.EsDueño ? "Como dueño cargás sin PIN y tenés todas las acciones."
                  : "Ves las cuentas y cargás productos (te pide el PIN del titular de la cuenta).");

        // Los vendedores solo ven las cuentas y cargan productos; lo demás es de la cuenta del dueño.
        nueva.Visible = quitar.Visible = saldar.Visible =
            pdf.Visible = slack.Visible = eliminar.Visible = descuento.Visible = Sesion.EsDueño;
        nueva.Click += (_, _) => Ejecutar(Crear);
        cargar.Click += (_, _) => Ejecutar(Cargar);
        quitar.Click += (_, _) => Ejecutar(QuitarLinea);
        saldar.Click += (_, _) => Ejecutar(Saldar);
        pdf.Click += (_, _) => Ejecutar(() => Reporte(false));
        slack.Click += (_, _) => Ejecutar(() => Reporte(true));
        eliminar.Click += (_, _) => Ejecutar(EliminarCuenta);
        descuento.Click += (_, _) => Ejecutar(CambiarDescuento);
        cuentas.SelectionChanged += (_, _) => { if (!cargando) Ejecutar(MostrarDetalle); };
        Shown += (_, _) => Ejecutar(() => { Cuentas.CrearTablas(); Recargar(); });
    }

    private void Ejecutar(Action accion)
    {
        try { accion(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error"); }
    }

    private bool PinDueño()
    {
        using var conexion = BaseDatos.Abrir();
        return Dialogos.ValidarPin(this, conexion);
    }

    private bool HayCuenta()
    {
        if (Elegida != null) return true;
        MessageBox.Show(this, "Seleccioná una cuenta de la lista.");
        return false;
    }

    private void Recargar()
    {
        int? anterior = Elegida?.Id;
        cargando = true;
        cuentas.Rows.Clear();
        using (var conexion = BaseDatos.Abrir())
        using (var cmd = new NpgsqlCommand(@"
            SELECT c.id, c.vendedor_id, v.nombre,
                   count(i.id) FILTER (WHERE i.estado = 'PENDIENTE'),
                   coalesce(sum(i.total) FILTER (WHERE i.estado = 'PENDIENTE'), 0)
            FROM cuenta_corriente c JOIN vendedor v ON v.id = c.vendedor_id
            LEFT JOIN cuenta_item i ON i.cuenta_id = c.id
            GROUP BY c.id, c.vendedor_id, v.nombre ORDER BY v.nombre", conexion))
        using (var r = cmd.ExecuteReader())
            while (r.Read())
            {
                var c = new Cuenta(r.GetInt32(0), r.GetInt32(1), r.GetString(2), r.GetInt64(3), r.GetDecimal(4));
                int fila = cuentas.Rows.Add(c.Nombre, c.Items, Cuentas.Dinero(c.Total));
                cuentas.Rows[fila].Tag = c;
                if (c.Id == anterior) cuentas.CurrentCell = cuentas.Rows[fila].Cells[0];
            }
        cargando = false;
        MostrarDetalle();
    }

    private List<Item> LeerPendientes(int cuentaId, List<(DateTime Fecha, decimal Precio, string Autorizo, decimal Descuento)>? extra = null)
    {
        var lista = new List<Item>();
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(@"
            SELECT id, producto_id, producto, cantidad, total, fecha, precio_unitario, autorizo, descuento
            FROM cuenta_item WHERE cuenta_id = @c AND estado = 'PENDIENTE' ORDER BY fecha, id", conexion);
        cmd.Parameters.AddWithValue("c", cuentaId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            lista.Add(new Item(r.GetInt32(0), r.IsDBNull(1) ? null : r.GetInt32(1), r.GetString(2), r.GetDecimal(3), r.GetDecimal(4)));
            extra?.Add((r.GetDateTime(5).ToLocalTime(), r.GetDecimal(6), r.GetString(7), r.GetDecimal(8)));
        }
        return lista;
    }

    private void MostrarDetalle()
    {
        detalle.Rows.Clear();
        var cuenta = Elegida;
        if (cuenta == null) { lblTotal.Text = ""; return; }
        var extra = new List<(DateTime Fecha, decimal Precio, string Autorizo, decimal Descuento)>();
        var items = LeerPendientes(cuenta.Id, extra);
        for (int i = 0; i < items.Count; i++)
        {
            var x = items[i];
            int fila = detalle.Rows.Add(extra[i].Fecha.ToString("dd/MM/yyyy HH:mm"), x.Producto, x.Cantidad.ToString("0.###"),
                Cuentas.Dinero(extra[i].Precio), $"{extra[i].Descuento:0.##}%", Cuentas.Dinero(x.Total), extra[i].Autorizo);
            detalle.Rows[fila].Tag = x;
        }
        using var conDesc = BaseDatos.Abrir();
        lblTotal.Text = $"Debe {Cuentas.Dinero(items.Sum(x => x.Total))}  ·  desc. actual {Cuentas.Descuento(conDesc):0.##}%";
    }

    private void Crear()
    {
        if (!PinDueño()) return;
        var libres = new List<(int Id, string Nombre)>();
        using (var conexion = BaseDatos.Abrir())
        using (var cmd = new NpgsqlCommand(@"
            SELECT id, nombre FROM vendedor
            WHERE activo AND id NOT IN (SELECT vendedor_id FROM cuenta_corriente) ORDER BY nombre", conexion))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) libres.Add((r.GetInt32(0), r.GetString(1)));
        if (libres.Count == 0)
        {
            MessageBox.Show(this, "Todos los vendedores activos ya tienen cuenta corriente.");
            return;
        }
        int i = Dialogos.Elegir(this, "¿Para qué vendedor es la cuenta?", libres.Select(v => v.Nombre));
        if (i < 0) return;
        using (var conexion = BaseDatos.Abrir())
        using (var cmd = new NpgsqlCommand("INSERT INTO cuenta_corriente (vendedor_id) VALUES (@v)", conexion))
        {
            cmd.Parameters.AddWithValue("v", libres[i].Id);
            cmd.ExecuteNonQuery();
        }
        Slack.Registrar("sistema", $"*Cuenta corriente creada* · {libres[i].Nombre} · con PIN del dueño", "#ba68c8");
        Recargar();
    }

    private void Cargar()
    {
        if (!HayCuenta()) return;
        var c = Elegida!;
        using var f = new FormCargaCuenta(c.Id, c.VendedorId, c.Nombre, Sesion.EsDueño);
        f.ShowDialog(this);
        Recargar();
    }

    private void QuitarLinea()
    {
        if (!HayCuenta()) return;
        if (detalle.CurrentRow?.Tag is not Item x) { MessageBox.Show(this, "Seleccioná el producto que querés quitar."); return; }
        var c = Elegida!;
        if (MessageBox.Show(this, $"¿Quitar {x.Cantidad:0.###} × {x.Producto} de la cuenta de {c.Nombre}?\nEl stock se devuelve al sistema.",
                "Quitar línea", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        if (!PinDueño()) return;

        using var conexion = BaseDatos.Abrir();
        using var transaccion = conexion.BeginTransaction();
        using (var cmd = new NpgsqlCommand(
            "UPDATE cuenta_item SET estado = 'QUITADO' WHERE id = @i AND estado = 'PENDIENTE'", conexion, transaccion))
        {
            cmd.Parameters.AddWithValue("i", x.Id);
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("Esa línea ya no está pendiente. Se actualiza la lista.");
        }
        if (x.ProductoId is int pid)
        {
            using var devolver = new NpgsqlCommand("UPDATE producto SET stock = stock + @c WHERE id = @p", conexion, transaccion);
            devolver.Parameters.AddWithValue("c", x.Cantidad);
            devolver.Parameters.AddWithValue("p", pid);
            if (devolver.ExecuteNonQuery() == 1)
            {
                using var mov = new NpgsqlCommand(
                    "INSERT INTO movimiento_stock (producto_id, tipo, cantidad) VALUES (@p, 'AJUSTE', @c)", conexion, transaccion);
                mov.Parameters.AddWithValue("p", pid);
                mov.Parameters.AddWithValue("c", x.Cantidad);
                mov.ExecuteNonQuery();
            }
        }
        Slack.Aviso(conexion, transaccion, "productos",
            $"*Cuenta corriente · línea quitada* · {c.Nombre} · {x.Cantidad:0.###} × {x.Producto} · {Cuentas.Dinero(x.Total)} · con PIN del dueño",
            "#ffa726");
        transaccion.Commit();
        Slack.EnviarEnSegundoPlano();
        Recargar();
    }

    private void Saldar()
    {
        if (!HayCuenta()) return;
        var c = Elegida!;
        if (c.Items == 0) { MessageBox.Show(this, "Esa cuenta no tiene nada pendiente."); return; }
        if (MessageBox.Show(this,
                $"¿Saldar la cuenta de {c.Nombre}?\n{c.Items} productos · {Cuentas.Dinero(c.Total)}\n\nQuedan marcados como pagados y la cuenta vuelve a cero.",
                "Saldar cuenta", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        if (!PinDueño()) return;

        using var conexion = BaseDatos.Abrir();
        using var transaccion = conexion.BeginTransaction();
        using (var cmd = new NpgsqlCommand(
            "UPDATE cuenta_item SET estado = 'SALDADO' WHERE cuenta_id = @c AND estado = 'PENDIENTE'", conexion, transaccion))
        {
            cmd.Parameters.AddWithValue("c", c.Id);
            cmd.ExecuteNonQuery();
        }
        Slack.Aviso(conexion, transaccion, "caja",
            $"*Cuenta corriente saldada* · {c.Nombre} · {c.Items} productos · {Cuentas.Dinero(c.Total)} · con PIN del dueño", "#66bb6a");
        transaccion.Commit();
        Slack.EnviarEnSegundoPlano();
        Recargar();
    }

    private void CambiarDescuento()
    {
        using var conexion = BaseDatos.Abrir();
        decimal actual = Cuentas.Descuento(conexion);
        if (!Dialogos.ValidarPin(this, conexion)) return;
        var nuevo = Dialogos.PedirNumero(this, "Descuento de las cuentas corrientes",
            "Porcentaje de descuento que se aplica a lo que se lleva cada vendedor (0 a 100).\nSolo afecta lo que se cargue de ahora en adelante.", 2, 0, actual);
        if (nuevo == null) return;
        if (nuevo.Value > 100) { MessageBox.Show(this, "El descuento no puede ser más de 100%."); return; }
        if (nuevo.Value == actual) return;
        Cuentas.GuardarDescuento(conexion, nuevo.Value);
        Slack.Registrar("sistema", $"*Descuento de cuentas corrientes* · {actual:0.##}% → {nuevo.Value:0.##}% · {Sesion.Quien}", "#ba68c8");
        MostrarDetalle();
    }

    private void EliminarCuenta()
    {
        if (!HayCuenta()) return;
        var c = Elegida!;
        if (c.Items > 0)
        {
            MessageBox.Show(this, $"{c.Nombre} tiene {Cuentas.Dinero(c.Total)} pendiente. Primero saldá la cuenta o quitá las líneas.");
            return;
        }
        if (MessageBox.Show(this, $"¿Eliminar la cuenta corriente de {c.Nombre}?\nSe borra también su historial de cuentas saldadas.",
                "Eliminar", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        if (!PinDueño()) return;
        using (var conexion = BaseDatos.Abrir())
        using (var cmd = new NpgsqlCommand("DELETE FROM cuenta_corriente WHERE id = @c", conexion))
        {
            cmd.Parameters.AddWithValue("c", c.Id);
            cmd.ExecuteNonQuery();
        }
        Slack.Registrar("sistema", $"*Cuenta corriente eliminada* · {c.Nombre} · con PIN del dueño", "#ba68c8");
        Recargar();
    }

    /// PDF de la cuenta elegida: se abre para imprimir o se manda a Slack (canal de informes).
    private void Reporte(bool aSlack)
    {
        if (!HayCuenta()) return;
        var c = Elegida!;
        var extra = new List<(DateTime Fecha, decimal Precio, string Autorizo, decimal Descuento)>();
        var items = LeerPendientes(c.Id, extra);
        if (items.Count == 0) { MessageBox.Show(this, $"{c.Nombre} no tiene productos pendientes."); return; }
        if (!PinDueño()) return;

        var tabla = new DataTable($"Cuenta corriente - {c.Nombre}");
        tabla.Columns.Add("Fecha", typeof(DateTime));
        tabla.Columns.Add("Producto", typeof(string));
        tabla.Columns.Add("Cantidad", typeof(decimal));
        tabla.Columns.Add("Precio", typeof(decimal));
        tabla.Columns.Add("Desc.", typeof(string));
        tabla.Columns.Add("Total", typeof(decimal));
        tabla.Columns.Add("Autorizó", typeof(string));
        for (int i = 0; i < items.Count; i++)
            tabla.Rows.Add(extra[i].Fecha, items[i].Producto, items[i].Cantidad, extra[i].Precio, $"{extra[i].Descuento:0.##}%", items[i].Total, extra[i].Autorizo);

        decimal total = items.Sum(x => x.Total);
        string seguro = string.Concat(c.Nombre.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        string ruta = Informes.RutaNueva($"Cuenta corriente {seguro}");
        Informes.GuardarPdf(tabla, $"Vendedor: {c.Nombre} · TOTAL A PAGAR {Cuentas.Dinero(total)} · ", ruta);

        if (!aSlack) { Informes.Abrir(ruta); return; }
        using var conexion = BaseDatos.Abrir();
        Slack.Encolar(conexion, "ARCHIVO", new
        {
            canal = "informes", ruta,
            titulo = $"Cuenta corriente de {c.Nombre} · {items.Count} productos · {Cuentas.Dinero(total)}"
        });
        Slack.EnviarEnSegundoPlano();
        MessageBox.Show(this, "Listo, el PDF se está enviando al canal de informes de Slack.");
    }
}

/// Carga de productos a una cuenta: se escanea o se busca, se baja el stock y queda anotado a nombre del vendedor.
internal class FormCargaCuenta : Form
{
    private record Prod(int Id, string Nombre, bool Unidad, decimal Precio, decimal Stock);
    private class Linea { public Prod P = null!; public decimal Cantidad; }

    private readonly int cuentaId, vendedorId;
    private readonly string nombre;
    private readonly bool porDueño;
    private decimal descuento;
    private readonly TextBox txtBuscar = new() { PlaceholderText = "Escaneá el código o escribí el nombre y Enter", Font = Tema.Letra(12) };
    private readonly DataGridView grilla = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
    };
    private readonly Label lblTotal = new() { AutoSize = true, Font = Tema.Letra(12, true), Margin = new Padding(20, 8, 0, 0) };
    private readonly List<Linea> lineas = new();
    private bool cargando;

    public FormCargaCuenta(int cuentaId, int vendedorId, string nombre, bool porDueño)
    {
        (this.cuentaId, this.vendedorId, this.nombre, this.porDueño) = (cuentaId, vendedorId, nombre, porDueño);
        Text = $"Cuenta corriente de {nombre}";
        Size = new Size(820, 580);
        StartPosition = FormStartPosition.CenterParent;
        Tema.Ventana(this);
        Tema.Grilla(grilla);
        grilla.ReadOnly = false;

        grilla.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Producto", ReadOnly = true, FillWeight = 45 });
        grilla.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Cantidad", FillWeight = 18 });
        grilla.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Medida", ReadOnly = true, FillWeight = 9 });
        grilla.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Precio", ReadOnly = true, FillWeight = 14 });
        grilla.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Total con desc.", ReadOnly = true, FillWeight = 16 });

        using (var c = BaseDatos.Abrir()) descuento = Cuentas.Descuento(c);
        string pedido = porDueño ? "Al confirmar se descuenta del stock." : $"Al confirmar se pide el PIN de {nombre} y se descuenta del stock.";
        var ayuda = new Label
        {
            Text = $"Cada código escaneado suma 1 unidad; podés corregir la cantidad en la tabla. Se aplica un descuento del {descuento:0.##}%. {pedido}",
            AutoSize = true, MaximumSize = new Size(700, 0), ForeColor = Tema.Suave, Margin = new Padding(0, 6, 0, 0)
        };
        var arriba = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(10) };
        txtBuscar.Width = 640;
        arriba.Controls.Add(txtBuscar);
        arriba.Controls.Add(ayuda);

        var confirmar = Tema.Boton("Confirmar y pedir PIN", true);
        var quitar = Tema.Boton("Quitar la fila");
        var cancelar = Tema.Boton("Cancelar");
        cancelar.DialogResult = DialogResult.Cancel;
        var abajo = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(10) };
        abajo.Controls.AddRange(new Control[] { confirmar, quitar, cancelar, lblTotal });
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
            if (!decimal.TryParse(texto, out var n) || n <= 0 || (linea.P.Unidad && n % 1 != 0))
                MessageBox.Show(this, linea.P.Unidad ? "Escribí una cantidad entera mayor a cero." : "Escribí una cantidad mayor a cero.");
            else if (n > linea.P.Stock)
                MessageBox.Show(this, $"No alcanza el stock de {linea.P.Nombre} (hay {linea.P.Stock:0.###}).");
            else linea.Cantidad = n;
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
            SELECT id, nombre, tipo = 'UNIDAD', precio, stock, codigo_barras = @t
            FROM producto WHERE activo AND (codigo_barras = @t OR nombre ILIKE '%' || @t || '%')
            ORDER BY (codigo_barras = @t) DESC, nombre LIMIT 20", conexion))
        {
            cmd.Parameters.AddWithValue("t", texto);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (encontrados.Count == 0) exacto = !r.IsDBNull(5) && r.GetBoolean(5);
                encontrados.Add(new Prod(r.GetInt32(0), r.GetString(1), r.GetBoolean(2), r.GetDecimal(3), r.GetDecimal(4)));
            }
        }
        if (encontrados.Count == 0) MessageBox.Show(this, "No encontré ese producto.");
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
            var kilos = Dialogos.PedirNumero(this, "Cuenta corriente", $"{p.Nombre}: ¿cuántos kilos?", 3, 0.001m);
            if (kilos == null || kilos <= 0) return;
            cantidad = kilos.Value;
        }
        var existente = lineas.FirstOrDefault(l => l.P.Id == p.Id);
        if ((existente?.Cantidad ?? 0) + cantidad > p.Stock)
        {
            MessageBox.Show(this, $"No alcanza el stock de {p.Nombre} (hay {p.Stock:0.###}).");
            return;
        }
        if (existente != null) existente.Cantidad += cantidad;
        else lineas.Add(new Linea { P = p, Cantidad = cantidad });
        Mostrar();
    }

    private decimal Importe(Linea l) => Cuentas.Importe(l.P.Precio, l.Cantidad, descuento);

    private void Mostrar()
    {
        cargando = true;
        grilla.Rows.Clear();
        foreach (var l in lineas)
            grilla.Rows.Add(l.P.Nombre, l.P.Unidad ? l.Cantidad.ToString("0") : l.Cantidad.ToString("0.###"),
                l.P.Unidad ? "u" : "kg", Cuentas.Dinero(l.P.Precio), Cuentas.Dinero(Importe(l)));
        cargando = false;
        lblTotal.Text = "Total: " + Cuentas.Dinero(lineas.Sum(Importe));
        if (grilla.Rows.Count > 0) grilla.CurrentCell = grilla.Rows[grilla.Rows.Count - 1].Cells[1];
    }

    private void Confirmar()
    {
        if (lineas.Count == 0) { MessageBox.Show(this, "Todavía no cargaste ningún producto."); return; }
        using (var c = BaseDatos.Abrir()) descuento = Cuentas.Descuento(c);   // por si el dueño lo cambió mientras tanto
        Mostrar();
        string resumen = string.Join("\n", lineas.Select(l =>
            $"{l.P.Nombre}: {l.Cantidad:0.###} {(l.P.Unidad ? "u" : "kg")} · {Cuentas.Dinero(Importe(l))}"));
        decimal estimado = lineas.Sum(Importe);
        if (MessageBox.Show(this, $"Cuenta de {nombre}:\n\n{resumen}\n\nTotal con {descuento:0.##}% de descuento: {Cuentas.Dinero(estimado)}\n\n¿Confirmar?",
                "Cuenta corriente", MessageBoxButtons.YesNo) != DialogResult.Yes) return;

        using var conexion = BaseDatos.Abrir();
        bool valido = porDueño
            ? Dialogos.ValidarPin(this, conexion)
            : Dialogos.ValidarPinVendedor(this, conexion, vendedorId, nombre);
        if (!valido) return;
        string autorizo = porDueño ? (Sesion.EsDueño ? Sesion.Nombre : "Dueño") : nombre;

        using var transaccion = conexion.BeginTransaction();
        decimal total = 0;
        foreach (var l in lineas)
        {
            // Baja el stock solo si alcanza, y toma el precio de este momento.
            using var baja = new NpgsqlCommand(
                "UPDATE producto SET stock = stock - @c WHERE id = @p AND activo AND stock >= @c RETURNING precio",
                conexion, transaccion);
            baja.Parameters.AddWithValue("c", l.Cantidad);
            baja.Parameters.AddWithValue("p", l.P.Id);
            if (baja.ExecuteScalar() is not decimal precio)
                throw new InvalidOperationException($"No alcanza el stock de {l.P.Nombre}. No se cargó nada.");
            decimal importe = Cuentas.Importe(precio, l.Cantidad, descuento);
            total += importe;

            using var item = new NpgsqlCommand(@"
                INSERT INTO cuenta_item (cuenta_id, producto_id, producto, cantidad, precio_unitario, total, autorizo, descuento)
                VALUES (@cu, @p, @n, @c, @pr, @t, @a, @d);
                INSERT INTO movimiento_stock (producto_id, tipo, cantidad) VALUES (@p, 'AJUSTE', -@c)", conexion, transaccion);
            item.Parameters.AddWithValue("cu", cuentaId);
            item.Parameters.AddWithValue("p", l.P.Id);
            item.Parameters.AddWithValue("n", l.P.Nombre);
            item.Parameters.AddWithValue("c", l.Cantidad);
            item.Parameters.AddWithValue("pr", precio);
            item.Parameters.AddWithValue("t", importe);
            item.Parameters.AddWithValue("a", autorizo);
            item.Parameters.AddWithValue("d", descuento);
            item.ExecuteNonQuery();
        }
        Slack.Aviso(conexion, transaccion, "productos",
            $"*Cuenta corriente* · {nombre} se lleva {lineas.Count} {(lineas.Count == 1 ? "producto" : "productos")} · {Cuentas.Dinero(total)} (con {descuento:0.##}% de descuento) · autorizó {autorizo}",
            "#ffa726", resumen);
        transaccion.Commit();
        Slack.EnviarEnSegundoPlano();
        DialogResult = DialogResult.OK;
    }
}
