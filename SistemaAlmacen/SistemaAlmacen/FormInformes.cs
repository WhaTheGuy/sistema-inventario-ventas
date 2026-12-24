using System.Data;
using System.Diagnostics;
using ClosedXML.Excel;
using Npgsql;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace SistemaAlmacen;

internal static class Informes
{
    public const string Ventas = "Ventas por período";
    public const string MasVendidos = "Más vendidos";
    public const string Stock = "Productos y stock";
    public const string Reposicion = "Reposición";

    public static DataTable Consultar(string tipo, DateTime desde, DateTime hasta)
    {
        string sql = tipo switch
        {
            Ventas => @"
                SELECT v.id AS ""N.º"", v.fecha AS ""Fecha"", d.nombre AS ""Cobrado por"",
                       v.medio_pago AS ""Pago"", v.total AS ""Total"", v.estado AS ""Estado""
                FROM venta v JOIN vendedor d ON d.id = v.vendedor_id
                WHERE v.fecha >= @desde AND v.fecha < @hasta ORDER BY v.fecha",
            MasVendidos => @"
                SELECT p.nombre AS ""Producto"",
                       CASE WHEN p.tipo = 'UNIDAD' THEN 'u' ELSE 'kg' END AS ""Medida"",
                       sum(dv.cantidad) AS ""Cantidad"", sum(dv.subtotal) AS ""Importe""
                FROM detalle_venta dv
                JOIN venta v ON v.id = dv.venta_id AND v.estado = 'CONFIRMADA'
                JOIN producto p ON p.id = dv.producto_id
                WHERE v.fecha >= @desde AND v.fecha < @hasta
                GROUP BY p.id ORDER BY sum(dv.subtotal) DESC",
            Stock => @"
                SELECT nombre AS ""Producto"", CASE WHEN tipo = 'UNIDAD' THEN 'u' ELSE 'kg' END AS ""Medida"",
                       precio AS ""Precio"", stock AS ""Stock"", stock_minimo AS ""Mínimo""
                FROM producto WHERE activo ORDER BY nombre",
            _ => @"
                SELECT COALESCE(pr.nombre, 'Sin proveedor') AS ""Proveedor"", p.nombre AS ""Producto"",
                       CASE WHEN p.tipo = 'UNIDAD' THEN 'u' ELSE 'kg' END AS ""Medida"",
                       p.stock AS ""Stock"", p.stock_minimo AS ""Mínimo"", p.stock_objetivo - p.stock AS ""A reponer""
                FROM producto p LEFT JOIN proveedor pr ON pr.id = p.proveedor_id AND pr.activo
                WHERE p.activo AND p.stock <= p.stock_minimo AND p.stock_objetivo > p.stock
                ORDER BY (pr.nombre IS NULL), pr.nombre, p.nombre"
        };

        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(sql, conexion);
        if (tipo is Ventas or MasVendidos)
        {
            cmd.Parameters.AddWithValue("desde", DateTime.SpecifyKind(desde.Date, DateTimeKind.Local).ToUniversalTime());
            cmd.Parameters.AddWithValue("hasta", DateTime.SpecifyKind(hasta.Date.AddDays(1), DateTimeKind.Local).ToUniversalTime());
        }
        var tabla = new DataTable(tipo);
        using (var lector = cmd.ExecuteReader()) tabla.Load(lector);

        if (tipo == Ventas)
        {
            tabla.Columns["Fecha"]!.ReadOnly = false;
            foreach (DataRow f in tabla.Rows) f["Fecha"] = ((DateTime)f["Fecha"]).ToLocalTime();
        }
        return tabla;
    }

    public static string Resumen(DataTable tabla)
    {
        if (tabla.TableName == Ventas)
        {
            var validas = tabla.Rows.Cast<DataRow>().Where(f => (string)f["Estado"] == "CONFIRMADA").ToList();
            return $"{validas.Count} ventas válidas - Total ${validas.Sum(f => (decimal)f["Total"]):N2}";
        }
        if (tabla.TableName == MasVendidos) return "Importes sin descontar combos.";
        return $"{tabla.Rows.Count} productos";
    }

    private static string Texto(DataColumn columna, object valor) => valor switch
    {
        DBNull => "",
        DateTime fecha => fecha.ToString("dd/MM/yyyy HH:mm"),
        decimal n when columna.ColumnName is "Total" or "Importe" or "Precio" => n.ToString("N2"),
        decimal n => n.ToString("0.###"),
        _ => valor.ToString() ?? ""
    };

    public static void GuardarPdf(DataTable tabla, string periodo, string ruta)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var columnas = tabla.Columns.Cast<DataColumn>().ToList();

        Document.Create(documento => documento.Page(pagina =>
        {
            pagina.Size(PageSizes.A4);
            pagina.Margin(30);
            pagina.DefaultTextStyle(t => t.FontSize(10));
            pagina.Header().PaddingBottom(10).Column(c =>
            {
                c.Item().Text($"Almacén - {tabla.TableName}").FontSize(16).Bold();
                c.Item().Text($"{periodo}Generado el {DateTime.Now:dd/MM/yyyy HH:mm}");
                c.Item().Text(Resumen(tabla));
            });
            pagina.Content().Table(t =>
            {
                t.ColumnsDefinition(def =>
                {
                    foreach (var col in columnas)
                        def.RelativeColumn(col.ColumnName == "Producto" ? 3 : 1);
                });
                t.Header(h =>
                {
                    foreach (var col in columnas)
                        h.Cell().BorderBottom(1).Padding(3).Text(col.ColumnName).Bold();
                });
                foreach (DataRow fila in tabla.Rows)
                    foreach (var col in columnas)
                        t.Cell().BorderBottom(0.5f).Padding(3).Text(Texto(col, fila[col]));
            });
            pagina.Footer().AlignCenter().Text(t => t.CurrentPageNumber());
        })).GeneratePdf(ruta);
    }

    public static void GuardarExcel(DataTable tabla, string ruta)
    {
        using var libro = new XLWorkbook();
        var hoja = libro.Worksheets.Add(tabla, "Informe");
        hoja.Columns().AdjustToContents();
        libro.SaveAs(ruta);
    }

    public static string RutaNueva(string tipo)
    {
        string carpeta = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Almacen");
        Directory.CreateDirectory(carpeta);
        return Path.Combine(carpeta, $"{tipo} {DateTime.Now:yyyy-MM-dd HHmmss}.pdf");
    }

    public static void Abrir(string ruta) =>
        Process.Start(new ProcessStartInfo(ruta) { UseShellExecute = true });
}

internal class FormInformes : Seccion
{
    private readonly ComboBox cboTipo = new() { Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly DateTimePicker desde = new() { Format = DateTimePickerFormat.Short, Width = 130 };
    private readonly DateTimePicker hasta = new() { Format = DateTimePickerFormat.Short, Width = 130 };
    private readonly Label lblResumen = new();
    private readonly DataGridView grilla = NuevaGrilla();

    public override void Enfocar() => cboTipo.Focus();

    private static Label Rotulo(string texto) => new()
        { Text = texto, AutoSize = true, ForeColor = Tema.Suave, Margin = new Padding(0, 8, 6, 0) };

    public FormInformes(Action imprimirReposicion, Action? enviarReposicion = null) : base("Informes")
    {
        cboTipo.Items.AddRange(new object[]
            { Informes.Ventas, Informes.MasVendidos, Informes.Stock, Informes.Reposicion });
        grilla.MultiSelect = true;

        var pdf = Tema.Boton("Guardar PDF", true);
        var excel = Tema.Boton("Guardar Excel");
        var enviar = Tema.Boton("Enviar a Slack");
        var reposicion = Tema.Boton("Imprimir reposición");
        var reposicionSlack = Tema.Boton("Reposición a Slack");
        cboTipo.Margin = desde.Margin = hasta.Margin = new Padding(0, 5, 16, 0);
        Armar(Tarjeta(grilla),
            filtros: new Control[] { cboTipo, Rotulo("Desde"), desde, Rotulo("Hasta"), hasta },
            acciones: new Control[] { pdf, excel, enviar, reposicion, reposicionSlack }, dato: lblResumen);
        reposicion.Click += (_, _) => Ejecutar(imprimirReposicion);
        reposicionSlack.Visible = enviarReposicion != null;
        reposicionSlack.Click += (_, _) => { if (enviarReposicion != null) Ejecutar(enviarReposicion); };

        cboTipo.SelectedIndexChanged += (_, _) => Ejecutar(Ver);
        desde.ValueChanged += (_, _) => Ejecutar(Ver);
        hasta.ValueChanged += (_, _) => Ejecutar(Ver);
        pdf.Click += (_, _) => Ejecutar(() => Guardar("pdf"));
        excel.Click += (_, _) => Ejecutar(() => Guardar("xlsx"));
        enviar.Click += (_, _) => Ejecutar(Enviar);
        Shown += (_, _) => cboTipo.SelectedIndex = 0;
    }

    private void Ejecutar(Action accion)
    {
        try { accion(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    private bool UsaFechas => cboTipo.SelectedItem is Informes.Ventas or Informes.MasVendidos;

    private void Ver()
    {
        if (cboTipo.SelectedItem is not string tipo) return;
        desde.Enabled = hasta.Enabled = UsaFechas;
        var tabla = Informes.Consultar(tipo, desde.Value, hasta.Value);
        grilla.DataSource = tabla;
        lblResumen.Text = Informes.Resumen(tabla);
    }

    private void Enviar()
    {
        if (cboTipo.SelectedItem is not string tipo) return;
        if (UsaFechas && desde.Value.Date > hasta.Value.Date)
        { MessageBox.Show(this, "La fecha Desde no puede ser posterior a Hasta."); return; }
        var tabla = Informes.Consultar(tipo, desde.Value, hasta.Value);
        if (tabla.Rows.Count == 0) { MessageBox.Show(this, "No hay datos para el informe."); return; }
        if (MessageBox.Show(this, $"¿Enviar el informe {tipo} a #informes?", "Slack",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        string periodo = UsaFechas ? $"Del {desde.Value:dd/MM/yyyy} al {hasta.Value:dd/MM/yyyy}. " : "";
        string ruta = Informes.RutaNueva(tipo);
        Informes.GuardarPdf(tabla, periodo, ruta);
        using (var conexion = BaseDatos.Abrir())
            Slack.Encolar(conexion, "ARCHIVO", new { canal = "informes", ruta, titulo = tipo });
        Slack.EnviarEnSegundoPlano();
        MessageBox.Show(this, "El informe quedó en la cola de envío.");
    }

    private void Guardar(string extension)
    {
        if (cboTipo.SelectedItem is not string tipo) return;
        if (UsaFechas && desde.Value.Date > hasta.Value.Date)
        { MessageBox.Show(this, "La fecha Desde no puede ser posterior a Hasta."); return; }

        var tabla = Informes.Consultar(tipo, desde.Value, hasta.Value);
        if (tabla.Rows.Count == 0) { MessageBox.Show(this, "No hay datos para el informe."); return; }

        using var dialogo = new SaveFileDialog
        {
            Filter = extension == "pdf" ? "PDF|*.pdf" : "Excel|*.xlsx",
            FileName = $"{tipo} {DateTime.Now:yyyy-MM-dd HHmm}.{extension}"
        };
        if (dialogo.ShowDialog(this) != DialogResult.OK) return;

        if (extension == "pdf")
        {
            string periodo = UsaFechas ? $"Del {desde.Value:dd/MM/yyyy} al {hasta.Value:dd/MM/yyyy}. " : "";
            Informes.GuardarPdf(tabla, periodo, dialogo.FileName);
        }
        else Informes.GuardarExcel(tabla, dialogo.FileName);
        Informes.Abrir(dialogo.FileName);
    }
}
