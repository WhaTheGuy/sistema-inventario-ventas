using System.Data;
using Npgsql;

namespace SistemaAlmacen;

internal class FormHistorial : Seccion
{
    private readonly DateTimePicker desde = new() { Format = DateTimePickerFormat.Short, Width = 130 };
    private readonly DateTimePicker hasta = new() { Format = DateTimePickerFormat.Short, Width = 130 };
    private readonly ComboBox cboVendedor = new() { Width = 180, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label lblTotal = new() { Font = Tema.Letra(11, true) };
    private readonly DataGridView ventas = NuevaGrilla();
    private readonly DataGridView detalle = NuevaGrilla();

    private static Label Rotulo(string texto) => new()
        { Text = texto, AutoSize = true, ForeColor = Tema.Suave, Margin = new Padding(0, 8, 6, 0) };

    public override void Enfocar() => ventas.Focus();

    private Button? botonBuscar, botonImprimir, botonAnular;

    public FormHistorial() : base("Ventas realizadas")
    {
        var buscar = Tema.Boton("Buscar  (F5)", true);
        var imprimir = Tema.Boton("Imprimir ticket  (Ctrl+P)");
        var anular = Tema.Boton("Anular venta  (Supr)");
        var reimprimirCierre = Tema.Boton("Reimprimir cierre de caja");
        desde.Margin = hasta.Margin = cboVendedor.Margin = new Padding(0, 5, 16, 0);

        // Arriba las ventas; abajo el detalle de la seleccionada.
        var division = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        division.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        division.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
        division.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        division.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        var arriba = Tarjeta(ventas);
        var abajo = Tarjeta(detalle);
        arriba.Margin = abajo.Margin = Padding.Empty;
        division.Controls.Add(arriba, 0, 0);
        division.Controls.Add(new Label
        {
            Text = "DETALLE DE LA VENTA SELECCIONADA", AutoSize = true, ForeColor = Tema.Suave,
            Font = Tema.Letra(8.5f), Margin = new Padding(0, 12, 0, 6)
        }, 0, 1);
        division.Controls.Add(abajo, 0, 2);

        Armar(division,
            filtros: new Control[]
            {
                Rotulo("Desde"), desde, Rotulo("Hasta"), hasta, Rotulo("Cobrado por"), cboVendedor, buscar
            },
            acciones: new Control[] { imprimir, anular, reimprimirCierre }, dato: lblTotal,
            nota: "Los vendedores pueden anular ventas. \"Reimprimir cierre\" vuelve a sacar el resumen de un cierre anterior.");
        botonBuscar = buscar; botonImprimir = imprimir; botonAnular = anular;

        buscar.Click += (_, _) => Ejecutar(CargarVentas);
        reimprimirCierre.Click += (_, _) => Ejecutar(() => Caja.Reimprimir(this));
        ventas.SelectionChanged += (_, _) => Ejecutar(CargarDetalle);
        imprimir.Click += (_, _) => Ejecutar(() =>
        {
            var id = Seleccionada();
            if (id == null) { MessageBox.Show(this, "Seleccioná una venta."); return; }
            var fila = (DataRowView)ventas.CurrentRow!.DataBoundItem!;
            string pago = Convert.ToString(fila["Pago"]) ?? "";
            string estado = Convert.ToString(fila["Estado"]) ?? "";
            int i = Dialogos.Elegir(this, $"Venta N.º {id} - {pago}",
                new[] { "Ticket comanda (no válido como factura)", "Ticket fiscal (ARCA)" });
            if (i < 0) return;
            if (i == 1)
            {
                if (estado != "CONFIRMADA")
                { MessageBox.Show(this, "Una venta anulada no puede tener ticket fiscal."); return; }
                // Elegir fiscal (efectivo o digital) la pasa a este sistema.
                MarcarSistema(id.Value);
                if (!Facturacion.Activa)
                {
                    MessageBox.Show(this,
                        "El ticket fiscal no está activado todavía.\n" +
                        "Facturá esta venta con el Facturador de ARCA.");
                    return;
                }
                try
                {
                    Cursor = Cursors.WaitCursor;
                    Facturacion.Emitir(id.Value);      // si ya tiene factura, no la repite
                }
                finally { Cursor = Cursors.Default; }
                CargarVentas();
                Ticket.Imprimir(this, Ticket.Armar(id.Value, true, fiscal: true));
                return;
            }
            // Comanda: solo imprime. No cambia a quién le toca facturar la venta.
            Ticket.Imprimir(this, Ticket.Armar(id.Value, true));
        });
        anular.Click += (_, _) => Ejecutar(Anular);
        Shown += (_, _) => Ejecutar(() => { CargarVendedores(); CargarVentas(); });
    }

    private static void MarcarSistema(int ventaId)
    {
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand("UPDATE venta SET facturacion = 'SISTEMA' WHERE id = @id", conexion);
        cmd.Parameters.AddWithValue("id", ventaId);
        cmd.ExecuteNonQuery();
    }

    private void Ejecutar(Action accion)
    {
        try { accion(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    private int? Seleccionada() =>
        ventas.CurrentRow?.DataBoundItem is DataRowView fila ? (int)fila["N.º"] : null;

    private void CargarVendedores()
    {
        cboVendedor.Items.Clear();
        cboVendedor.Items.Add("(Todos)");
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand("SELECT nombre FROM vendedor ORDER BY nombre", conexion);
        using var r = cmd.ExecuteReader();
        while (r.Read()) cboVendedor.Items.Add(r.GetString(0));
        cboVendedor.SelectedIndex = 0;
    }

    private static DateTime Utc(DateTime dia) =>
        DateTime.SpecifyKind(dia, DateTimeKind.Local).ToUniversalTime();

    private static DataTable Consultar(NpgsqlCommand cmd)
    {
        var tabla = new DataTable();
        using var lector = cmd.ExecuteReader();
        tabla.Load(lector);
        return tabla;
    }

    private void CargarVentas()
    {
        if (desde.Value.Date > hasta.Value.Date)
        { MessageBox.Show(this, "La fecha Desde no puede ser posterior a Hasta."); return; }

        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(@"
            SELECT v.id AS ""N.º"", v.fecha AS ""Fecha"", d.nombre AS ""Cobrado por"",
                   v.medio_pago AS ""Pago"", v.total AS ""Total"", v.estado AS ""Estado"",
                   a.nombre AS ""Anulada por"", v.motivo_anulacion AS ""Motivo"",
                   v.numero_factura AS ""Factura"", v.numero_nota_credito AS ""Nota créd.""
            FROM venta v JOIN vendedor d ON d.id = v.vendedor_id
            LEFT JOIN vendedor a ON a.id = v.anulada_por
            WHERE v.fecha >= @desde AND v.fecha < @hasta AND (@vendedor = '' OR d.nombre = @vendedor)
            ORDER BY v.fecha DESC", conexion);
        cmd.Parameters.AddWithValue("desde", Utc(desde.Value.Date));
        cmd.Parameters.AddWithValue("hasta", Utc(hasta.Value.Date.AddDays(1)));
        cmd.Parameters.AddWithValue("vendedor",
            cboVendedor.SelectedIndex > 0 ? (string)cboVendedor.SelectedItem! : "");
        var tabla = Consultar(cmd);

        // La base guarda en UTC; se muestra la hora local.
        tabla.Columns["Fecha"]!.ReadOnly = false;
        foreach (DataRow fila in tabla.Rows) fila["Fecha"] = ((DateTime)fila["Fecha"]).ToLocalTime();

        detalle.DataSource = null;
        ventas.DataSource = tabla;
        ventas.Columns["Fecha"]!.DefaultCellStyle.Format = "dd/MM/yyyy HH:mm";
        ventas.Columns["Total"]!.DefaultCellStyle.Format = "N2";

        var validas = tabla.Rows.Cast<DataRow>().Where(f => (string)f["Estado"] == "CONFIRMADA").ToList();
        lblTotal.Text = $"{validas.Count} ventas - ${validas.Sum(f => (decimal)f["Total"]):N2}";
        CargarDetalle();
    }

    // Devuelve el stock y deja la venta en el historial, a nombre del vendedor de la sesión.
    private void Anular()
    {
        var id = Seleccionada();
        if (id == null) { MessageBox.Show(this, "Seleccioná una venta."); return; }
        if ((string)((DataRowView)ventas.CurrentRow!.DataBoundItem!)["Estado"] != "CONFIRMADA")
        { MessageBox.Show(this, "Esa venta no se puede anular."); return; }
        if (!Sesion.Requerir(this)) return;
        using var conexion = BaseDatos.Abrir();

        var motivo = Dialogos.PedirTexto(this, "Anular venta", "Motivo de la anulación");
        if (motivo == null) return;
        if (motivo == "") { MessageBox.Show(this, "El motivo es obligatorio."); return; }
        if (MessageBox.Show(this, $"¿Anular la venta N.º {id} a nombre de {Sesion.Nombre}? Se devolverá el stock.", "Confirmar",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

        using var transaccion = conexion.BeginTransaction();
        using (var cmd = new NpgsqlCommand(@"
            UPDATE venta SET estado = 'ANULADA', anulada_por = @quien, motivo_anulacion = @motivo,
                   fecha_anulacion = now()
            WHERE id = @id AND estado = 'CONFIRMADA'", conexion, transaccion))
        {
            cmd.Parameters.AddWithValue("quien", Sesion.VendedorId!.Value);
            cmd.Parameters.AddWithValue("motivo", motivo);
            cmd.Parameters.AddWithValue("id", id.Value);
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("La venta ya había cambiado.");
        }
        using (var cmd = new NpgsqlCommand(@"
            UPDATE producto p SET stock = p.stock + d.cantidad
            FROM (SELECT producto_id, sum(cantidad) AS cantidad FROM detalle_venta
                  WHERE venta_id = @id GROUP BY producto_id) d
            WHERE p.id = d.producto_id;
            INSERT INTO movimiento_stock (producto_id, venta_id, tipo, cantidad)
            SELECT producto_id, venta_id, 'ANULACION', cantidad FROM detalle_venta WHERE venta_id = @id",
            conexion, transaccion))
        {
            cmd.Parameters.AddWithValue("id", id.Value);
            cmd.ExecuteNonQuery();
        }
        decimal totalVenta = 0; string medioVenta = "", vendedorVenta = "";
        using (var q = new NpgsqlCommand(@"
            SELECT v.total, v.medio_pago, d.nombre
            FROM venta v JOIN vendedor d ON d.id = v.vendedor_id WHERE v.id = @id", conexion, transaccion))
        {
            q.Parameters.AddWithValue("id", id.Value);
            using var r = q.ExecuteReader();
            if (r.Read())
            {
                totalVenta = r.GetDecimal(0);
                medioVenta = r.GetString(1) == "EFECTIVO" ? "Efectivo" : "Digital";
                vendedorVenta = r.GetString(2);
            }
        }   // el lector se cierra antes de seguir usando la conexión
        Slack.Aviso(conexion, transaccion, "anulaciones",
            $"*Venta N.º {id} ANULADA* · ${totalVenta:N2} · {medioVenta} · vendió {vendedorVenta} · anuló {Sesion.Nombre}",
            "#ef5350", $"Motivo: {motivo}");
        transaccion.Commit();
        Slack.EnviarEnSegundoPlano();
        CargarVentas();

        // Si la venta ya tenía factura, ARCA exige una nota de crédito. Si falla, se reintenta sola.
        if (!Facturacion.Activa) return;
        try
        {
            Cursor = Cursors.WaitCursor;
            string? nota = Facturacion.EmitirNota(id.Value);
            CargarVentas();
            if (nota != null) MessageBox.Show(this, "Venta anulada.\n" + nota + (ArcaEntorno.Produccion ? "" : "\n(PRUEBA: sin validez fiscal)"));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                "La venta quedó anulada y el stock devuelto, pero la nota de crédito en ARCA quedó pendiente.\n" +
                "El programa la va a reintentar solo.\n\n" + ex.Message, "ARCA",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { Cursor = Cursors.Default; }
    }

    private void CargarDetalle()
    {
        var id = Seleccionada();
        if (id == null) { detalle.DataSource = null; return; }

        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(@"
            SELECT p.nombre AS ""Producto"",
                   CASE WHEN p.tipo = 'UNIDAD' THEN trunc(d.cantidad)::text || ' u'
                        ELSE trunc(d.cantidad * 1000)::text || ' g' END AS ""Cantidad"",
                   d.precio_unitario AS ""Precio (u o kg)"", d.subtotal AS ""Subtotal""
            FROM detalle_venta d JOIN producto p ON p.id = d.producto_id
            WHERE d.venta_id = @id
            UNION ALL
            SELECT 'COMBO: ' || nombre, 'x ' || veces::text, NULL, -descuento
            FROM venta_combo WHERE venta_id = @id", conexion);
        cmd.Parameters.AddWithValue("id", id.Value);
        detalle.DataSource = Consultar(cmd);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        Atajos.Probar(this, keyData, (Keys.F5, botonBuscar), (Keys.Control | Keys.P, botonImprimir),
                                     (Keys.Delete, ventas.Focused ? botonAnular : null)) ||
        base.ProcessCmdKey(ref msg, keyData);
}
