using System.Drawing.Printing;
using Npgsql;

namespace SistemaAlmacen;

internal static class Ticket
{
    // Ancho pensado para papel de 80 mm (medidas en centésimas de pulgada).
    private const int Ancho = 270;

    // Una línea que empieza con esta marca se dibuja como código QR.
    private const string MarcaQr = "[QR]";

    // Alto de una línea (texto o QR) y dibujo, compartidos por la vista previa y la impresión.
    private static float AltoLinea(Graphics g, string linea, Font letra, float ancho, float ladoQr) =>
        linea == LogoTicket.Marca ? AnchoLogo(ancho) * 219f / 440f + 10
        : linea.StartsWith(MarcaQr) ? ladoQr + 8 : Math.Max(letra.GetHeight(g), g.MeasureString(linea, letra, (int)ancho).Height);

    // El logo ocupa un poco más de la mitad del ancho del papel.
    private static float AnchoLogo(float ancho) => ancho * 0.6f;

    private static void DibujarLinea(Graphics g, string linea, Font letra, float x, float y, float ancho, float alto, float ladoQr)
    {
        if (linea == LogoTicket.Marca)
        {
            float anchoLogo = AnchoLogo(ancho);
            using var logo = LogoTicket.Negro(440);
            var anterior = g.InterpolationMode;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(logo, x + (ancho - anchoLogo) / 2, y, anchoLogo, anchoLogo * logo.Height / logo.Width);
            g.InterpolationMode = anterior;
            return;
        }
        if (!linea.StartsWith(MarcaQr))
        {
            g.DrawString(linea, letra, Brushes.Black, new RectangleF(x, y, ancho, alto));
            return;
        }
        var matriz = QrCode.Crear(linea[MarcaQr.Length..]);
        int n = matriz.GetLength(0);
        float modulo = ladoQr / (n + 8);          // 4 módulos blancos a cada lado
        float izquierda = x + (ancho - ladoQr) / 2;
        g.FillRectangle(Brushes.White, izquierda, y, ladoQr, ladoQr);
        for (int fila = 0; fila < n; fila++)
            for (int col = 0; col < n; col++)
                if (matriz[fila, col])
                    g.FillRectangle(Brushes.Black, izquierda + (col + 4) * modulo, y + (fila + 4) * modulo,
                        modulo + 0.6f, modulo + 0.6f);
    }

    // Imagen completa del ticket para la vista previa.
    private static Bitmap Renderizar(IReadOnlyList<string> lineas, Font letra, int ancho, int ladoQr)
    {
        using var medida = new Bitmap(1, 1);
        using var gm = Graphics.FromImage(medida);
        float alto = 10;
        foreach (var l in lineas) alto += AltoLinea(gm, l, letra, ancho - 20, ladoQr);
        var imagen = new Bitmap(ancho, (int)alto + 10);
        using var g = Graphics.FromImage(imagen);
        g.Clear(Color.White);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        float y = 10;
        foreach (var l in lineas)
        {
            float h = AltoLinea(g, l, letra, ancho - 20, ladoQr);
            DibujarLinea(g, l, letra, 10, y, ancho - 20, h, ladoQr);
            y += h;
        }
        return imagen;
    }

    public static List<string> Armar(int ventaId, bool reimpresion = false, bool fiscal = false)
    {
        using var conexion = BaseDatos.Abrir();
        var lineas = new List<string>();
        string? cae = null, entorno = null; DateTime? vence = null; int punto = 0; long numeroFactura = 0;
        if (fiscal)
        {
            using var cmd = new NpgsqlCommand(
                "SELECT punto_venta, numero_factura, cae, cae_vencimiento, arca_entorno FROM venta WHERE id = @id", conexion);
            cmd.Parameters.AddWithValue("id", ventaId);
            using var r = cmd.ExecuteReader();
            if (!r.Read() || r.IsDBNull(2)) throw new InvalidOperationException("La venta todavía no tiene factura.");
            punto = r.GetInt32(0); numeroFactura = r.GetInt64(1); cae = r.GetString(2);
            vence = r.GetDateTime(3); entorno = r.IsDBNull(4) ? null : r.GetString(4);
            string nombre = Ajustes.Valor("arca.txt", "nombre");
            lineas.AddRange(new[] { LogoTicket.Marca, nombre, "CUIT: " + Ajustes.Valor("arca.txt", "cuit") });
            foreach (var (rotulo, clave) in new[] { ("Ing. Brutos: ", "iibb"), ("Domicilio: ", "domicilio"),
                                                    ("Inicio de actividades: ", "inicio") })
                if (Ajustes.Valor("arca.txt", clave) is { Length: > 0 } dato) lineas.Add(rotulo + dato);
            lineas.AddRange(new[] { "Responsable Monotributo", "FACTURA C (Cod. 011)",
                $"Pto. Vta: {punto:0000}  Comp. Nro: {numeroFactura:00000000}" });
            if (entorno == "PRUEBA") lineas.AddRange(new[] { "*** PRUEBA - SIN VALIDEZ FISCAL ***" });
        }
        else lineas.AddRange(new[] { LogoTicket.Marca, "COMANDA", "NO VALIDO COMO FACTURA" });
        if (reimpresion) lineas.Add("*** REIMPRESION ***");
        lineas.Add("");

        decimal total;
        string pago;
        using (var cmd = new NpgsqlCommand(@"
            SELECT v.fecha, d.nombre, v.medio_pago, v.total, v.estado, v.medio_digital
            FROM venta v JOIN vendedor d ON d.id = v.vendedor_id
            WHERE v.id = @id", conexion))
        {
            cmd.Parameters.AddWithValue("id", ventaId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) throw new InvalidOperationException("No se encontró la venta.");
            lineas.Add($"Venta N. {ventaId}");
            lineas.Add(r.GetDateTime(0).ToLocalTime().ToString("dd/MM/yyyy HH:mm"));
            lineas.Add($"Cobrado por: {r.GetString(1)}");
            pago = r.GetString(2);
            if (!r.IsDBNull(5))
                pago += " (" + r.GetString(5).Replace("TRANSFERENCIA", "transferencia").Replace("DEBITO", "débito")
                               .Replace("CREDITO", "crédito") + ")";
            total = r.GetDecimal(3);
            if (r.GetString(4) == "ANULADA") lineas.Add("*** VENTA ANULADA ***");
        }

        lineas.Add("--------------------------------");
        using (var cmd = new NpgsqlCommand(@"
            SELECT p.nombre, p.tipo = 'UNIDAD', d.cantidad, d.precio_unitario, d.subtotal
            FROM detalle_venta d JOIN producto p ON p.id = d.producto_id
            WHERE d.venta_id = @id ORDER BY d.id", conexion))
        {
            cmd.Parameters.AddWithValue("id", ventaId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                lineas.Add(r.GetString(0));
                lineas.Add(r.GetBoolean(1)
                    ? $"  {r.GetDecimal(2):0} u x ${r.GetDecimal(3):N2} = ${r.GetDecimal(4):N2}"
                    : $"  {r.GetDecimal(2) * 1000:0} g x ${r.GetDecimal(3):N2}/kg = ${r.GetDecimal(4):N2}");
            }
        }
        using (var cmd = new NpgsqlCommand(
            "SELECT nombre, veces, descuento FROM venta_combo WHERE venta_id = @id ORDER BY id", conexion))
        {
            cmd.Parameters.AddWithValue("id", ventaId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                lineas.Add($"COMBO {r.GetString(0)} x{r.GetInt32(1)}: -${r.GetDecimal(2):N2}");
        }
        lineas.Add("--------------------------------");
        lineas.Add($"TOTAL: ${total:N2}");
        lineas.Add($"Pago: {pago}");
        if (fiscal)
        {
            lineas.Add("A CONSUMIDOR FINAL");
            lineas.Add($"CAE: {cae}");
            lineas.Add($"Vto. CAE: {vence:dd/MM/yyyy}");
            lineas.Add(MarcaQr + ArcaConexion.ArmarUrlQr(DateTime.Today, Ajustes.Valor("arca.txt", "cuit"),
                punto, numeroFactura, total, cae!));
        }
        return lineas;
    }

    /// Imprime sin vista previa (con la térmica instalada no pregunta nada).
    public static void ImprimirDirecto(IWin32Window dueño, IReadOnlyList<string> lineas) => Enviar(dueño, lineas);

    /// Muestra la vista previa; desde ahí se puede imprimir.
    public static void Imprimir(IWin32Window dueño, IReadOnlyList<string> lineas)
    {
        using var ventana = new Form
        {
            Text = "Vista previa del ticket", ClientSize = new Size(420, 600),
            StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false,
            BackColor = Tema.Fondo, Padding = new Padding(16)
        };
        using var letraVista = new Font("Consolas", 10);
        var imagen = Renderizar(lineas, letraVista, 380, 220);
        var papel = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.White, TabStop = false };
        papel.Controls.Add(new PictureBox { Image = imagen, SizeMode = PictureBoxSizeMode.AutoSize });
        ventana.FormClosed += (_, _) => imagen.Dispose();
        var imprimir = Tema.Boton("Imprimir", true);
        var cerrar = Tema.Boton("Cerrar");
        var botones = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 10, 0, 0) };
        botones.Controls.AddRange(new Control[] { imprimir, cerrar });
        ventana.Controls.Add(papel);
        ventana.Controls.Add(botones);
        ventana.CancelButton = cerrar;
        cerrar.DialogResult = DialogResult.Cancel;
        imprimir.Click += (_, _) =>
        {
            try { if (Enviar(ventana, lineas)) ventana.Close(); }
            catch (Exception ex)
            {
                MessageBox.Show(ventana, "No se pudo imprimir:\n" + ex.Message, "Impresión",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        ventana.Shown += (_, _) => imprimir.Focus();
        ventana.ShowDialog(dueño);
    }

    // Devuelve false si se cancela el diálogo de impresión.
    private static bool Enviar(IWin32Window dueño, IReadOnlyList<string> lineas)
    {
        // Si existe la impresora "POS-80" (o la de impresora.txt) se imprime directo, sin diálogo.
        if (EscPos.Nombre() is { } termica)
        {
            EscPos.Imprimir(termica, lineas);
            return true;
        }

        using var documento = new PrintDocument { DocumentName = "Ticket" };
        documento.DefaultPageSettings.Margins = new Margins(5, 5, 5, 5);
        using var dialogo = new PrintDialog { Document = documento, UseEXDialog = true };
        if (dialogo.ShowDialog(dueño) != DialogResult.OK) return false;

        using var letra = new Font("Consolas", 8);
        int siguiente = 0;
        documento.BeginPrint += (_, _) => siguiente = 0;
        documento.PrintPage += (_, e) =>
        {
            var g = e.Graphics!;
            float y = e.MarginBounds.Top;
            while (siguiente < lineas.Count)
            {
                float alto = AltoLinea(g, lineas[siguiente], letra, Ancho, 150);
                if (y + alto > e.MarginBounds.Bottom && y > e.MarginBounds.Top) break;
                DibujarLinea(g, lineas[siguiente], letra, e.MarginBounds.Left, y, Ancho, alto, 150);
                y += alto;
                siguiente++;
            }
            e.HasMorePages = siguiente < lineas.Count;
        };
        documento.Print();
        return true;
    }
}
