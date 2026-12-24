using Npgsql;

namespace SistemaAlmacen;

internal static class Caja
{
    private static int Numero => Ajustes.NumeroCaja;

    private static (int Id, DateTime Apertura, decimal Inicial)? Abierta(NpgsqlConnection conexion)
    {
        using var cmd = new NpgsqlCommand(
            "SELECT id, apertura, efectivo_inicial FROM sesion_caja WHERE numero_caja = @n AND cierre IS NULL",
            conexion);
        cmd.Parameters.AddWithValue("n", Numero);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return (r.GetInt32(0), r.GetDateTime(1), r.GetDecimal(2));
    }

    /// Hora de apertura de la caja, o null si está cerrada.
    public static DateTime? AbiertaDesde()
    {
        using var conexion = BaseDatos.Abrir();
        return Abierta(conexion)?.Apertura.ToLocalTime();
    }

    /// Renglón de la pantalla de inicio: desde cuándo está abierta, o cuándo fue la última apertura y quién cerró.
    public static string TextoEstadoInicio()
    {
        using var conexion = BaseDatos.Abrir();
        string Dia(DateTime f) => f.Date == DateTime.Today ? $"hoy {f:HH:mm}"
            : f.Date == DateTime.Today.AddDays(-1) ? $"ayer {f:HH:mm}" : $"{f:dd/MM HH:mm}";
        var abierta = Abierta(conexion);
        if (abierta != null)
        {
            var desde = abierta.Value.Apertura.ToLocalTime();
            return $"Abierta desde {(desde.Date == DateTime.Today ? $"las {desde:HH:mm}" : $"el {desde:dd/MM HH:mm}")} · hay que identificarse";
        }
        using var cmd = new NpgsqlCommand(@"
            SELECT s.apertura, coalesce(v.nombre, '')
            FROM sesion_caja s LEFT JOIN vendedor v ON v.id = s.cerrada_por
            WHERE s.numero_caja = @n AND s.cierre IS NOT NULL ORDER BY s.cierre DESC LIMIT 1", conexion);
        cmd.Parameters.AddWithValue("n", Numero);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return "Todavía no se abrió la caja";
        string cerro = r.GetString(1);
        return $"Última apertura: {Dia(r.GetDateTime(0).ToLocalTime())}{(cerro == "" ? "" : " · cerró " + cerro)}";
    }

    public static bool EstaAbierta()
    {
        using var conexion = BaseDatos.Abrir();
        return Abierta(conexion) != null;
    }

    public static void Abrir(IWin32Window dueño, bool desdeInicio = false)
    {
        // Cada apertura inicia una sesión nueva.
        if (!Sesion.Iniciar(dueño, "¿Quién abre la caja?", avisar: false, pantallaInicio: desdeInicio)) return;
        var inicial = Dialogos.PedirNumero(dueño, "Abrir caja", "Efectivo inicial en la caja", 2);
        if (inicial == null) { Sesion.Cerrar(); return; }
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(
            "INSERT INTO sesion_caja (numero_caja, efectivo_inicial) VALUES (@n, @e)", conexion);
        cmd.Parameters.AddWithValue("n", Numero);
        cmd.Parameters.AddWithValue("e", inicial.Value);
        cmd.ExecuteNonQuery();
        Slack.Registrar("caja", $"*Caja abierta* · caja cambio ${inicial.Value:N2} · {Sesion.Nombre} · {DateTime.Now:HH:mm}", "#66bb6a");
        MessageBox.Show(dueño, $"Caja abierta por {Sesion.Nombre}. Ya podés vender.");
    }

    public static void AvisarSiAbierta(IWin32Window dueño)
    {
        using var conexion = BaseDatos.Abrir();
        var sesion = Abierta(conexion);
        if (sesion != null)
            MessageBox.Show(dueño,
                $"Hay una caja abierta desde el {sesion.Value.Apertura.ToLocalTime():dd/MM HH:mm}.", "Caja abierta");
    }

    private static string AcumuladoDelMes(NpgsqlConnection conexion)
    {
        var inicio = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1, 0, 0, 0, DateTimeKind.Local);
        using var cmd = new NpgsqlCommand(
            "SELECT count(*), coalesce(sum(total), 0) FROM venta WHERE estado = 'CONFIRMADA' AND fecha >= @i",
            conexion);
        cmd.Parameters.AddWithValue("i", inicio.ToUniversalTime());
        using var r = cmd.ExecuteReader();
        r.Read();
        return $"ACUMULADO DEL MES: {r.GetInt64(0)} ventas - ${r.GetDecimal(1):N2}";
    }

    /// Arma el aviso de reposición por proveedor (con link de WhatsApp) y el PDF general.
    public static void EncolarReposicion(NpgsqlConnection conexion)
    {
        var faltan = new List<(int? ProvId, string Prov, string Tel, string Producto, decimal Cantidad, string Unidad)>();
        using (var cmd = new NpgsqlCommand(@"
            SELECT pr.id, COALESCE(pr.nombre, ''), COALESCE(pr.telefono, ''), p.nombre,
                   p.stock_objetivo - p.stock, CASE WHEN p.tipo = 'UNIDAD' THEN 'u' ELSE 'kg' END
            FROM producto p LEFT JOIN proveedor pr ON pr.id = p.proveedor_id AND pr.activo
            WHERE p.activo AND p.stock <= p.stock_minimo AND p.stock_objetivo > p.stock
            ORDER BY pr.nombre NULLS LAST, p.nombre", conexion))
        using (var r = cmd.ExecuteReader())
            while (r.Read())
                faltan.Add((r.IsDBNull(0) ? null : r.GetInt32(0), r.GetString(1), r.GetString(2),
                            r.GetString(3), r.GetDecimal(4), r.GetString(5)));

        if (faltan.Count == 0)
        {
            Slack.Encolar(conexion, "MENSAJE",
                new { canal = "reposicion", texto = "✅ No hay productos para reponer." });
            return;
        }

        var todos = new List<string>();
        using (var cmd = new NpgsqlCommand("SELECT nombre FROM proveedor WHERE activo ORDER BY nombre", conexion))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) todos.Add(r.GetString(0));

        string Plural(int n) => n == 1 ? "1 producto" : $"{n} productos";
        var lineas = new List<object> { new { t = $"*Reposición · cierre del {DateTime.Now:d/M}*", u = "" } };
        foreach (var grupo in faltan.Where(f => f.ProvId != null).GroupBy(f => f.ProvId))
        {
            var primero = grupo.First();
            string url = "", extra = "";
            if (primero.Tel == "") extra = "  ·  (sin WhatsApp cargado)";
            else
            {
                string mensaje = Proveedores.ArmarPedido(primero.Prov, grupo.Select(g => (g.Producto, g.Cantidad, g.Unidad)));
                url = Proveedores.LinkWhatsApp(primero.Tel, mensaje);
            }
            lineas.Add(new { t = $"🟠 *{primero.Prov}* · {Plural(grupo.Count())}{extra}", u = url });
        }
        var sin = faltan.Where(f => f.ProvId == null).ToList();
        if (sin.Count > 0)
        {
            string nombres = string.Join(", ", sin.Take(6).Select(f => f.Producto)) + (sin.Count > 6 ? "…" : "");
            lineas.Add(new { t = $"⚠️ *Sin proveedor asignado* · {Plural(sin.Count)}: {nombres}", u = "" });
        }
        var conFaltantes = faltan.Where(f => f.ProvId != null).Select(f => f.Prov).Distinct().ToHashSet();
        var sinFaltantes = todos.Where(n => !conFaltantes.Contains(n)).ToList();
        if (sinFaltantes.Count > 0)
            lineas.Add(new { t = "✅ Sin faltantes: " + string.Join(", ", sinFaltantes), u = "" });

        Slack.Encolar(conexion, "REPOSICION", new { canal = "reposicion", lineas });

        var tabla = Informes.Consultar(Informes.Reposicion, DateTime.Today, DateTime.Today);
        string ruta = Informes.RutaNueva(Informes.Reposicion);
        Informes.GuardarPdf(tabla, "", ruta);
        Slack.Encolar(conexion, "ARCHIVO", new { canal = "reposicion", ruta, titulo = "Lista de reposición (todos los proveedores)" });
    }

    /// Id de la sesión de caja abierta, o null si está cerrada.
    public static int? SesionAbiertaId()
    {
        using var conexion = BaseDatos.Abrir();
        return Abierta(conexion)?.Id;
    }

    private record DatosCierre(int Cantidad, int Anuladas, decimal Inicial, decimal IngEfectivo, decimal IngTransferencia,
        decimal VEfectivo, decimal VTransferencia, decimal VQr, decimal VDebito, decimal VCredito, decimal VDigitalSinDetalle,
        decimal Gastos, decimal Devoluciones, List<(string Concepto, decimal Monto)> ListaGastos)
    {
        public decimal TotalVentas => VEfectivo + VTransferencia + VQr + VDebito + VCredito + VDigitalSinDetalle;
        public decimal Neto => Inicial + IngEfectivo + IngTransferencia + TotalVentas - Gastos;
        public decimal EfectivoEsperado => Inicial + IngEfectivo + VEfectivo - Gastos - Devoluciones;
    }

    private static DatosCierre Reunir(NpgsqlConnection conexion, int id, DateTime apertura, decimal inicial, DateTime? cierre = null)
    {
        int cantidad, anuladas;
        decimal ef, tr, qr, deb, cre, sinDetalle, devoluciones;
        using (var cmd = new NpgsqlCommand(@"
            SELECT
              count(*) FILTER (WHERE sesion_caja_id = @s AND estado = 'CONFIRMADA')::int,
              count(*) FILTER (WHERE estado = 'ANULADA' AND fecha_anulacion >= @a AND fecha_anulacion < @c)::int,
              coalesce(sum(total) FILTER (WHERE sesion_caja_id = @s AND estado = 'CONFIRMADA' AND medio_pago = 'EFECTIVO'), 0),
              coalesce(sum(total) FILTER (WHERE sesion_caja_id = @s AND estado = 'CONFIRMADA' AND medio_pago = 'DIGITAL' AND medio_digital = 'TRANSFERENCIA'), 0),
              coalesce(sum(total) FILTER (WHERE sesion_caja_id = @s AND estado = 'CONFIRMADA' AND medio_pago = 'DIGITAL' AND medio_digital = 'QR'), 0),
              coalesce(sum(total) FILTER (WHERE sesion_caja_id = @s AND estado = 'CONFIRMADA' AND medio_pago = 'DIGITAL' AND medio_digital = 'DEBITO'), 0),
              coalesce(sum(total) FILTER (WHERE sesion_caja_id = @s AND estado = 'CONFIRMADA' AND medio_pago = 'DIGITAL' AND medio_digital = 'CREDITO'), 0),
              coalesce(sum(total) FILTER (WHERE sesion_caja_id = @s AND estado = 'CONFIRMADA' AND medio_pago = 'DIGITAL' AND medio_digital IS NULL), 0),
              coalesce(sum(total) FILTER (WHERE sesion_caja_id <> @s AND estado = 'ANULADA'
                       AND medio_pago = 'EFECTIVO' AND fecha_anulacion >= @a AND fecha_anulacion < @c), 0)
            FROM venta", conexion))
        {
            cmd.Parameters.AddWithValue("s", id);
            cmd.Parameters.AddWithValue("a", apertura);
            cmd.Parameters.AddWithValue("c", cierre ?? DateTime.UtcNow.AddDays(1));
            using var r = cmd.ExecuteReader();
            r.Read();
            (cantidad, anuladas) = (r.GetInt32(0), r.GetInt32(1));
            (ef, tr, qr, deb, cre, sinDetalle, devoluciones) =
                (r.GetDecimal(2), r.GetDecimal(3), r.GetDecimal(4), r.GetDecimal(5), r.GetDecimal(6), r.GetDecimal(7), r.GetDecimal(8));
        }
        decimal ingEf = 0, ingTr = 0, gastos = 0;
        var lista = new List<(string, decimal)>();
        using (var cmd = new NpgsqlCommand(
            "SELECT tipo, monto, concepto FROM movimiento_caja WHERE sesion_caja_id = @s AND NOT anulado ORDER BY id", conexion))
        {
            cmd.Parameters.AddWithValue("s", id);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                string tipo = r.GetString(0); decimal monto = r.GetDecimal(1);
                if (tipo == "INGRESO_EFECTIVO") ingEf += monto;
                else if (tipo == "INGRESO_TRANSFERENCIA") ingTr += monto;
                else { gastos += monto; lista.Add((r.GetString(2), monto)); }
            }
        }
        return new DatosCierre(cantidad, anuladas, inicial, ingEf, ingTr, ef, tr, qr, deb, cre, sinDetalle, gastos, devoluciones, lista);
    }

    private static List<(string Texto, decimal? Monto)> Filas(DatosCierre d)
    {
        var f = new List<(string, decimal?)>
        {
            ("Caja cambio (inicial)", d.Inicial), ("Ingreso efectivo", d.IngEfectivo),
            ("Ingreso transferencia", d.IngTransferencia), ("-", null),
            ("Ventas efectivo", d.VEfectivo), ("Ventas transferencia", d.VTransferencia), ("Ventas QR", d.VQr),
            ("Ventas débito", d.VDebito), ("Ventas crédito", d.VCredito)
        };
        if (d.VDigitalSinDetalle > 0) f.Add(("Ventas digital (sin detalle)", d.VDigitalSinDetalle));
        f.Add(("TOTAL VENTAS", d.TotalVentas));
        f.Add(("-", null));
        if (d.ListaGastos.Count > 0)
        {
            f.Add(("GASTOS", null));
            foreach (var (concepto, monto) in d.ListaGastos) f.Add(("  " + concepto, -monto));
            f.Add(("Total gastos", -d.Gastos));
        }
        else f.Add(("Gastos", 0m));
        f.Add(("-", null));
        f.Add(("TOTAL NETO", d.Neto));
        f.Add(("GANANCIA (neto - caja cambio)", d.Neto - d.Inicial));
        f.Add(("-", null));
        if (d.Devoluciones > 0) f.Add(("Devoluciones de ventas anteriores", -d.Devoluciones));
        f.Add(("Efectivo esperado en caja", d.Inicial));
        return f;
    }

    private static string Dinero(decimal m) => (m < 0 ? "-$" : "$") + Math.Abs(m).ToString("N2");

    /// Resumen en texto común (pantalla y Slack).
    private static string TextoFilas(DatosCierre d) =>
        string.Join("\n", Filas(d).Select(x => x.Monto == null ? (x.Texto == "-" ? "" : x.Texto) : $"{x.Texto}: {Dinero(x.Monto.Value)}"));

    private const int AnchoTicket = 38;

    private static string Fila(string izq, decimal monto)
    {
        string valor = Dinero(monto);
        if (izq.Length > AnchoTicket - valor.Length - 1) izq = izq[..(AnchoTicket - valor.Length - 1)];
        return izq.PadRight(AnchoTicket - valor.Length) + valor;
    }

    /// Ticket de resumen para la térmica.
    /// Turno según la hora de apertura: 00 a 12 mañana, 12 a 20 tarde, 20 a 24 noche.
    public static string Turno(DateTime apertura)
    {
        int hora = apertura.ToLocalTime().Hour;
        return hora < 12 ? "Mañana" : hora < 20 ? "Tarde" : "Noche";
    }

    /// Dos renglones: fecha y turno, y a qué hora se abrió y se cerró.
    private static string[] LineasHorario(DateTime apertura, DateTime cierre)
    {
        var a = apertura.ToLocalTime();
        var c = cierre.ToLocalTime();
        string cerro = c.Date == a.Date ? $"{c:HH:mm}" : $"{c:dd/MM HH:mm}";   // si cruzó la medianoche, agrega la fecha
        return new[] { $"Fecha: {a:dd/MM/yyyy}   Turno: {Turno(apertura)}", $"Abrió: {a:HH:mm}   Cerró: {cerro}" };
    }

    private static List<string> LineasTicket(DatosCierre d, DateTime apertura, string cierra, decimal contado, string estado,
        DateTime? cerrada = null, bool reimpresion = false)
    {
        string raya = new('-', AnchoTicket);
        List<string> l =
        [
            LogoTicket.Marca, "CIERRE DE CAJA", "",
            $"Cierre N. {Numero}",
            .. LineasHorario(apertura, cerrada ?? DateTime.Now),
            $"Cierra: {cierra}",
            $"Ventas: {d.Cantidad}   Anuladas: {d.Anuladas}",
            raya
        ];
        foreach (var (texto, monto) in Filas(d))
            l.Add(monto == null ? (texto == "-" ? raya : texto) : Fila(texto, monto.Value));
        l.Add(raya);
        l.Add(Fila("Efectivo contado", contado));
        l.Add(estado);
        if (reimpresion) l.Insert(2, "(REIMPRESION)");
        return l;
    }

    /// Vuelve a imprimir el resumen de un cierre anterior (por si en su momento se eligió no imprimirlo).
    public static void Reimprimir(IWin32Window dueño)
    {
        using var conexion = BaseDatos.Abrir();
        var cierres = new List<(int Id, DateTime Apertura, DateTime Cierre, decimal Inicial, decimal Contado, string Cerro)>();
        using (var cmd = new NpgsqlCommand(@"
            SELECT s.id, s.apertura, s.cierre, s.efectivo_inicial, coalesce(s.efectivo_contado, 0), coalesce(v.nombre, '-')
            FROM sesion_caja s LEFT JOIN vendedor v ON v.id = s.cerrada_por
            WHERE s.numero_caja = @n AND s.cierre IS NOT NULL
            ORDER BY s.cierre DESC LIMIT 20", conexion))
        {
            cmd.Parameters.AddWithValue("n", Numero);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                cierres.Add((r.GetInt32(0), r.GetDateTime(1), r.GetDateTime(2), r.GetDecimal(3), r.GetDecimal(4), r.GetString(5)));
        }
        if (cierres.Count == 0) { MessageBox.Show(dueño, "Todavía no hay cierres de caja."); return; }

        int i = Dialogos.Elegir(dueño, "¿Qué cierre querés reimprimir?",
            cierres.Select(c => $"{c.Cierre.ToLocalTime():dd/MM/yyyy HH:mm} · cerró {c.Cerro}"));
        if (i < 0) return;
        var x = cierres[i];

        var d = Reunir(conexion, x.Id, x.Apertura, x.Inicial, x.Cierre);
        decimal diferencia = x.Contado - d.EfectivoEsperado;
        string estado = diferencia == 0 ? "La caja coincide."
            : diferencia > 0 ? $"SOBRAN ${diferencia:N2}" : $"FALTAN ${-diferencia:N2}";
        var ticket = LineasTicket(d, x.Apertura, x.Cerro, x.Contado, estado, x.Cierre, reimpresion: true);
        try { Ticket.ImprimirDirecto(dueño, ticket); }
        catch (Exception ex) { MessageBox.Show(dueño, "No se pudo imprimir el resumen:\n" + ex.Message, "Impresión"); }
    }

    public static void Cerrar(IWin32Window dueño)
    {
        if (!Sesion.Requerir(dueño)) return;
        using var conexion = BaseDatos.Abrir();
        var sesion = Abierta(conexion);
        if (sesion == null) { MessageBox.Show(dueño, "No hay ninguna caja abierta."); return; }
        var (id, apertura, inicial) = sesion.Value;

        var d = Reunir(conexion, id, apertura, inicial);
        decimal esperado = d.EfectivoEsperado;
        string resumen =
            string.Join("\n", LineasHorario(apertura, DateTime.Now)) + "\n" +
            $"Cierra: {Sesion.Nombre}\n" +
            $"Ventas: {d.Cantidad}   Anuladas: {d.Anuladas}\n\n" + TextoFilas(d);

        if (MessageBox.Show(dueño, resumen + "\n\n¿Querés cerrar la caja?", "Cierre de caja",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        var contado = Dialogos.PedirNumero(dueño, "Cierre de caja", "Contá el efectivo e ingresá el total", 2);
        if (contado == null) return;

        decimal diferencia = contado.Value - esperado;
        string estado = diferencia == 0 ? "La caja coincide."
            : diferencia > 0 ? $"SOBRAN ${diferencia:N2}" : $"FALTAN ${-diferencia:N2}";
        if (MessageBox.Show(dueño, $"Contado: ${contado.Value:N2}\n{estado}\n\n¿Confirmar el cierre?",
                "Cierre de caja", MessageBoxButtons.YesNo) != DialogResult.Yes) return;

        string texto =
            $"CIERRE DE CAJA {Numero} - {DateTime.Now:dd/MM/yyyy HH:mm}\n{resumen}\n\n" +
            $"Contado: ${contado.Value:N2} - {estado}\n\n{AcumuladoDelMes(conexion)}";
        var ticket = LineasTicket(d, apertura, Sesion.Nombre, contado.Value, estado);

        using (var transaccion = conexion.BeginTransaction())
        {
            using var cerrar = new NpgsqlCommand(
                "UPDATE sesion_caja SET cierre = now(), efectivo_contado = @c, cerrada_por = @v WHERE id = @id AND cierre IS NULL",
                conexion, transaccion);
            cerrar.Parameters.AddWithValue("c", contado.Value);
            cerrar.Parameters.AddWithValue("id", id);
            cerrar.Parameters.AddWithValue("v", Sesion.VendedorId!.Value);
            if (cerrar.ExecuteNonQuery() != 1) return;
            Slack.Encolar(conexion, "MENSAJE", new { canal = "resumen", texto }, transaccion);
            Sheets.Encolar(conexion, transaccion, id, apertura);
            transaccion.Commit();
        }

        // El resumen se imprime en la térmica si se elige que sí.
        if (MessageBox.Show(dueño, "La caja quedó cerrada.\n\n¿Querés imprimir el resumen del cierre?\n(Si ahora no, después lo podés reimprimir desde Ventas realizadas.)", "Cierre de caja",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
        {
            try { Ticket.ImprimirDirecto(dueño, ticket); }
            catch (Exception ex) { MessageBox.Show(dueño, "No se pudo imprimir el resumen:\n" + ex.Message, "Impresión"); }
        }

        try { EncolarReposicion(conexion); }
        catch (Exception ex) { MessageBox.Show(dueño, "No se pudo preparar la reposición: " + ex.Message); }
        Slack.EnviarEnSegundoPlano();
        Respaldo.HacerSilenciosa(dueño);
        Sesion.Cerrar();
        MessageBox.Show(dueño, "Caja cerrada. Para volver a vender, tocá Abrir caja.");
    }
}
