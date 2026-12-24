using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace SistemaAlmacen;

/// Consultas del dueño desde Slack: escribiendo en un canal fijo (sin barra) o con el comando /almacen.
/// Solo lee: no vende ni modifica nada.
/// Usa Socket Mode: el programa abre la conexión hacia Slack, no hace falta abrir puertos ni exponer la base.
internal static partial class SlackBot
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly CultureInfo Cultura = new("es-AR");
    private static CancellationTokenSource? parar;

    /// Para mostrar en pantalla cómo está la conexión.
    public static string Estado { get; private set; } = "Desactivado (falta el token de la app o el ID del dueño)";

    public static void Iniciar()
    {
        if (parar != null) return;
        if (Ajustes.Valor("slack.txt", "app_token") == "" || Ajustes.Valor("slack.txt", "dueno_id") == "")
        {
            Estado = "Desactivado (falta el token de la app o el ID del dueño)";
            return;
        }
        parar = new CancellationTokenSource();
        var token = parar.Token;
        Estado = "Conectando…";
        _ = Task.Run(() => BucleAsync(token));
    }

    public static void Detener()
    {
        parar?.Cancel();
        parar = null;
        Estado = "Detenido";
    }

    /// Vuelve a leer la configuración (después de guardarla).
    public static void Reiniciar()
    {
        Detener();
        Iniciar();
    }

    private static async Task BucleAsync(CancellationToken ct)
    {
        int espera = 2;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await ConectarAsync(ct);
                espera = 2;   // Slack renueva la conexión cada tanto: se vuelve a conectar enseguida
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                Estado = "Sin conexión: " + ex.Message;
                espera = Math.Min(espera * 2, 60);
            }
            try { await Task.Delay(TimeSpan.FromSeconds(espera), ct); } catch (OperationCanceledException) { return; }
        }
    }

    private static async Task ConectarAsync(CancellationToken ct)
    {
        using var pedido = new HttpRequestMessage(HttpMethod.Post, "https://slack.com/api/apps.connections.open");
        pedido.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Ajustes.Valor("slack.txt", "app_token"));
        using var respuesta = await Http.SendAsync(pedido, ct);
        using var json = JsonDocument.Parse(await respuesta.Content.ReadAsStringAsync(ct));
        if (!json.RootElement.GetProperty("ok").GetBoolean())
            throw new InvalidOperationException(json.RootElement.TryGetProperty("error", out var e) ? e.GetString()! : "Slack rechazó el token");
        string url = json.RootElement.GetProperty("url").GetString()!;

        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri(url), ct);
        Estado = Ajustes.Valor("slack.txt", "canal_consultas") == ""
            ? "Conectado · solo con /almacen (falta el ID del canal de consultas)"
            : "Conectado · escuchando el canal de consultas";

        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            string? texto = await LeerAsync(ws, ct);
            if (texto == null) break;
            using var mensaje = JsonDocument.Parse(texto);
            var raiz = mensaje.RootElement;
            string tipo = raiz.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
            if (tipo == "disconnect") break;
            if (!raiz.TryGetProperty("envelope_id", out var idSobre)) continue;   // "hello" y similares

            object? respuestaComando = null;
            if (tipo == "slash_commands")
            {
                var datos = raiz.GetProperty("payload");
                string usuario = datos.TryGetProperty("user_id", out var u) ? u.GetString() ?? "" : "";
                string comando = datos.TryGetProperty("command", out var c) ? c.GetString() ?? "" : "";
                string args = datos.TryGetProperty("text", out var x) ? x.GetString() ?? "" : "";
                respuestaComando = new { response_type = "ephemeral", text = Responder(usuario, comando, args) };
            }
            JsonElement? botones = null;
            if (tipo == "interactive")
            {
                var datos = raiz.GetProperty("payload");
                string clase = datos.TryGetProperty("type", out var ct2) ? ct2.GetString() ?? "" : "";
                if (clase == "view_submission") respuestaComando = ProcesarEnvio(datos);   // null = cerrar la ventana
                else if (clase == "block_actions") botones = datos.Clone();                // se atiende después de confirmar
            }
            string ack = JsonSerializer.Serialize(respuestaComando == null
                ? (object)new { envelope_id = idSobre.GetString() }
                : new { envelope_id = idSobre.GetString(), payload = respuestaComando });
            await ws.SendAsync(Encoding.UTF8.GetBytes(ack), WebSocketMessageType.Text, true, ct);
            if (botones is JsonElement apretado) _ = Task.Run(() => ProcesarBoton(apretado));

            // Mensajes escritos en el canal de consultas: se confirma primero (arriba) y se contesta después.
            if (tipo == "events_api")
            {
                try
                {
                    var carga = raiz.GetProperty("payload");
                    string idEvento = carga.TryGetProperty("event_id", out var ie) ? ie.GetString() ?? "" : "";
                    if (EsRepetido(idEvento)) continue;
                    var evento = carga.GetProperty("event");
                    string? canal = Texto(evento, "channel"), hilo = Texto(evento, "thread_ts");
                    string? contestar = MensajeDelCanal(evento);
                    string usuarioMensaje = Texto(evento, "user") ?? "";
                    if (contestar != null && canal is string canalDestino)
                        _ = Task.Run(() => TratarMensajeAsync(contestar, usuarioMensaje, canalDestino, hilo));
                }
                catch { /* un mensaje raro no debe cortar la conexión */ }
            }
        }
    }

    private static string? Texto(JsonElement e, string nombre) =>
        e.TryGetProperty(nombre, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // Slack puede reenviar un evento si tarda en recibir la confirmación: se recuerdan los últimos.
    private static readonly Queue<string> eventosVistos = new();
    private static bool EsRepetido(string idEvento)
    {
        if (idEvento == "") return false;
        lock (eventosVistos)
        {
            if (eventosVistos.Contains(idEvento)) return true;
            eventosVistos.Enqueue(idEvento);
            while (eventosVistos.Count > 200) eventosVistos.Dequeue();
            return false;
        }
    }

    /// Devuelve el texto a contestar, o null si hay que ignorar el mensaje
    /// (otro canal, otra persona, un bot, ediciones, avisos del sistema…).
    private static string? MensajeDelCanal(JsonElement evento)
    {
        if (Texto(evento, "type") != "message") return null;
        if (evento.TryGetProperty("subtype", out _) || evento.TryGetProperty("bot_id", out _)) return null;
        string canalConfigurado = Ajustes.Valor("slack.txt", "canal_consultas");
        if (canalConfigurado == "" || !(Texto(evento, "channel") ?? "").Equals(canalConfigurado, StringComparison.OrdinalIgnoreCase))
            return null;
        string texto = (Texto(evento, "text") ?? "").Trim();
        if (texto == "") return null;
        // En el canal, cualquier otra persona se ignora en silencio (para no llenarlo de avisos),
        // salvo que escriba "id": sirve para saber cuál es su ID de Slack al configurar el programa.
        if (!(Texto(evento, "user") ?? "").Equals(Ajustes.Valor("slack.txt", "dueno_id"), StringComparison.OrdinalIgnoreCase)
            && SinTildes(texto) != "id")
            return null;
        return texto;
    }

    private static string MensajeId(string usuario) =>
        $"Tu ID de Slack es `{usuario}`. Copialo y pegalo en Configuración → Slack → ID de Slack del dueño.";

    private static async Task PublicarAsync(string canal, string texto, string? hilo)
    {
        using var pedido = new HttpRequestMessage(HttpMethod.Post, "https://slack.com/api/chat.postMessage");
        pedido.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Ajustes.Valor("slack.txt", "token"));
        pedido.Content = System.Net.Http.Json.JsonContent.Create(new
        {
            channel = canal, text = texto, thread_ts = hilo, unfurl_links = false, unfurl_media = false
        }, options: new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
        using var respuesta = await Http.SendAsync(pedido);
        using var json = JsonDocument.Parse(await respuesta.Content.ReadAsStringAsync());
        if (!json.RootElement.GetProperty("ok").GetBoolean())
            throw new InvalidOperationException(json.RootElement.TryGetProperty("error", out var e) ? e.GetString()! : "Slack rechazó el mensaje");
    }

    private static async Task<string?> LeerAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var memoria = new MemoryStream();
        WebSocketReceiveResult r;
        do
        {
            r = await ws.ReceiveAsync(buffer, ct);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            memoria.Write(buffer, 0, r.Count);
        } while (!r.EndOfMessage);
        return Encoding.UTF8.GetString(memoria.ToArray());
    }

    // ---------- Comandos ----------

    private static string Responder(string usuario, string comando, string args)
    {
        if (comando.Equals("/almacen", StringComparison.OrdinalIgnoreCase) && SinTildes(args) == "id")
            return MensajeId(usuario);
        // Solo el dueño. Cualquier otra persona recibe un aviso y no se consulta nada.
        if (!usuario.Equals(Ajustes.Valor("slack.txt", "dueno_id"), StringComparison.OrdinalIgnoreCase))
            return $"No tenés permiso para usar este comando. (Tu ID de Slack es `{usuario}`)";
        try
        {
            string sub, resto;
            if (comando.Equals("/almacen", StringComparison.OrdinalIgnoreCase))
            {
                var partes = args.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                sub = partes.Length > 0 ? partes[0] : "";
                resto = partes.Length > 1 ? partes[1].Trim() : "";
            }
            else { sub = comando.TrimStart('/'); resto = args.Trim(); }

            return Ejecutar(sub, resto, resto, libre: false);
        }
        catch (Exception ex) { return "No pude consultar: " + ex.Message; }
    }

    /// Ejecuta una consulta. Con "libre" (canal de consultas), un texto que no es un comando se busca como producto:
    /// escribir solo "yerba" equivale a "stock yerba".
    private static string Ejecutar(string sub, string resto, string completo, bool libre)
    {
        // Formas naturales de escribir: "stock bajo", "más vendidos semana"
        if (Es(sub, "stock") && Es(resto, "bajo")) { sub = "bajo"; resto = ""; }
        if (Es(sub, "mas") && resto.StartsWith("vendidos", StringComparison.OrdinalIgnoreCase))
        { sub = "masvendidos"; resto = resto[8..].Trim(); }

        string texto = sub switch
        {
            _ when Es(sub, "stock", "producto", "buscar") => Stock(resto),
            _ when Es(sub, "proveedor") => Proveedor(resto),
            _ when Es(sub, "bajo", "bajostock", "bajo-stock", "reponer") => BajoStock(),
            _ when Es(sub, "caja") => EstadoCaja(),
            _ when Es(sub, "ventas", "venta") => Ventas(resto),
            _ when Es(sub, "masvendidos", "mas-vendidos", "vendidos", "top") => MasVendidos(resto),
            _ when Es(sub, "cuentas", "cuenta", "deudas", "deuda") => CuentasPendientes(resto),
            _ when Es(sub, "resumen", "dia") => Resumen(),
            _ when sub == "" || Es(sub, "ayuda", "help", "menu", "hola", "?") => Ayuda(),
            _ when !libre && EsPalabraDeAccion(sub) =>
                "Los cambios se piden escribiendo en el canal de consultas, sin barra: ahí aparecen los botones y la ventana del PIN.",
            _ => libre ? Stock(completo) : Ayuda()
        };
        return texto.Length > 2900 ? texto[..2900] + "\n…(resultado recortado)" : texto;
    }

    private static bool Es(string valor, params string[] opciones) =>
        opciones.Contains(SinTildes(valor));

    private static string SinTildes(string s) => string.Concat(
        s.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD)
         .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));

    private static string Ayuda() =>
        "*Consultas*\n" +
        "• `stock yerba` — busca por nombre o código de barras (también alcanza con escribir `yerba`)\n" +
        "• `proveedor lácteos` — productos de un proveedor (`proveedor lácteos queso` busca un producto de ese proveedor)\n" +
        "• `bajo` — productos con stock bajo\n" +
        "• `caja` — estado de la caja y ventas de hoy\n" +
        "• `resumen` — el día completo: caja, ventas, ingresos y gastos, stock bajo y cuentas\n" +
        "• `ventas` (`ayer`, `semana`, `mes`, `05/12`) — ventas por vendedor\n" +
        "• `masvendidos` (`semana`, `mes`) — los 10 que más facturaron\n" +
        "• `cuentas` / `cuentas juan` — lo que deben los vendedores\n" +
        "• `informe ventas mes` · `informe stock` · `informe reposicion` — Excel (con `pdf`, en PDF)\n" +
        "• `respaldo` — hace una copia de seguridad\n" +
        "\n*Cambios* (piden confirmar con el botón y el PIN del dueño)\n" +
        "• `ingreso yerba 10` — entra mercadería\n" +
        "• `ajustar yerba 40` · `ajustar yerba +3` · `ajustar yerba -2` — corrige el stock\n" +
        "• `precio yerba 3500` · `precio yerba +10%` · `precios yerba +10%` (varios)\n" +
        "• `baja yerba` · `reactivar yerba`\n" +
        "• `alta` — producto nuevo\n" +
        "• `gasto 5000 hielo` · `efectivo 3000 motivo` · `transferencia 3000 motivo`\n" +
        "• `saldar juan` — salda la cuenta corriente\n" +
        "• `anular 123` — anula una venta (si no tiene factura)\n" +
        "• `combo` · `combo baja nombre` · `combo activar nombre`\n" +
        "• `vendedor alta` · `vendedor baja juan` · `vendedor activar juan` · `vendedor pin juan`\n" +
        "_Se escriben directo en el canal de consultas._";

    private static string Esc(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
    private static string Dinero(decimal x) => "$" + x.ToString("N2", Cultura);
    private static string Cantidad(string tipo, decimal x) =>
        tipo == "UNIDAD" ? $"{x.ToString("0", Cultura)} u" : $"{x.ToString("0.000", Cultura)} kg";

    private static string Linea(string nombre, string tipo, decimal stock, decimal minimo, string extra = "")
    {
        string bajo = stock <= minimo ? $"  ⚠️ bajo (mín. {Cantidad(tipo, minimo)})" : "";
        return $"• *{Esc(nombre)}* — {Cantidad(tipo, stock)}{extra}{bajo}";
    }

    // ---------- Ventas, más vendidos, cuentas y resumen ----------

    private static DateTime Utc(DateTime dia) => DateTime.SpecifyKind(dia, DateTimeKind.Local).ToUniversalTime();

    /// Entiende "hoy", "ayer", "semana" (últimos 7 días), "mes" (desde el día 1) o una fecha (05/12 o 05/12/2026).
    /// Devuelve [desde, hasta) en días locales y una frase para el título; null si no se entiende.
    private static (DateTime Desde, DateTime Hasta, string Titulo)? Periodo(string texto, string porDefecto)
    {
        string t = SinTildes(texto);
        if (t == "") t = porDefecto;
        DateTime hoy = DateTime.Today;
        switch (t)
        {
            case "hoy": return (hoy, hoy.AddDays(1), "de hoy");
            case "ayer": return (hoy.AddDays(-1), hoy, "de ayer");
            case "semana": return (hoy.AddDays(-6), hoy.AddDays(1), "de los últimos 7 días");
            case "mes": return (new DateTime(hoy.Year, hoy.Month, 1), hoy.AddDays(1), "de este mes");
        }
        var partes = t.Replace('-', '/').Replace('.', '/').Split('/');
        if ((partes.Length == 2 || partes.Length == 3) && int.TryParse(partes[0], out int dia) && int.TryParse(partes[1], out int mes))
        {
            int año = hoy.Year;
            if (partes.Length == 3)
            {
                if (!int.TryParse(partes[2], out año)) return null;
                if (año < 100) año += 2000;
            }
            if (año < 2000 || año > 2100 || mes < 1 || mes > 12 || dia < 1 || dia > DateTime.DaysInMonth(año, mes)) return null;
            var fecha = new DateTime(año, mes, dia);
            if (partes.Length == 2 && fecha > hoy) fecha = fecha.AddYears(-1);   // "05/12" sin año: la última vez que pasó
            return (fecha, fecha.AddDays(1), "del " + fecha.ToString("dd/MM/yyyy"));
        }
        return null;
    }

    private const string FechaNoEntendida =
        "No entendí la fecha. Probá con `hoy`, `ayer`, `semana`, `mes` o una fecha como `05/12`.";

    private static string Ventas(string argumento)
    {
        if (Periodo(argumento, "hoy") is not { } p) return FechaNoEntendida;
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(@"
            SELECT d.nombre,
                   count(*) FILTER (WHERE v.estado = 'CONFIRMADA'),
                   coalesce(sum(v.total) FILTER (WHERE v.estado = 'CONFIRMADA' AND v.medio_pago = 'EFECTIVO'), 0),
                   coalesce(sum(v.total) FILTER (WHERE v.estado = 'CONFIRMADA' AND v.medio_pago = 'DIGITAL'), 0),
                   count(*) FILTER (WHERE v.estado <> 'CONFIRMADA')
            FROM venta v JOIN vendedor d ON d.id = v.vendedor_id
            WHERE v.fecha >= @desde AND v.fecha < @hasta
            GROUP BY d.nombre ORDER BY d.nombre", conexion);
        cmd.Parameters.AddWithValue("desde", Utc(p.Desde));
        cmd.Parameters.AddWithValue("hasta", Utc(p.Hasta));
        var filas = new List<(string Nombre, long Cantidad, decimal Efectivo, decimal Digital, long Anuladas)>();
        using (var r = cmd.ExecuteReader())
            while (r.Read())
                filas.Add((r.GetString(0), r.GetInt64(1), r.GetDecimal(2), r.GetDecimal(3), r.GetInt64(4)));

        long cantidad = filas.Sum(f => f.Cantidad), anuladas = filas.Sum(f => f.Anuladas);
        decimal efectivo = filas.Sum(f => f.Efectivo), digital = filas.Sum(f => f.Digital);
        if (cantidad == 0 && anuladas == 0) return $"No hay ventas {p.Titulo}.";

        var salida = new List<string>
        {
            $"*Ventas {p.Titulo}*",
            $"{cantidad} venta{(cantidad == 1 ? "" : "s")} · *Total: {Dinero(efectivo + digital)}*",
            $"• Efectivo: {Dinero(efectivo)}", $"• Digital: {Dinero(digital)}"
        };
        if (anuladas > 0) salida.Add($"_Anuladas: {anuladas}_");
        var conVentas = filas.Where(f => f.Cantidad > 0).OrderByDescending(f => f.Efectivo + f.Digital).ToList();
        if (conVentas.Count > 0)
        {
            salida.Add("\n*Por vendedor*");
            foreach (var f in conVentas)
                salida.Add($"• *{Esc(f.Nombre)}* — {f.Cantidad} venta{(f.Cantidad == 1 ? "" : "s")} · {Dinero(f.Efectivo + f.Digital)}" +
                           $" (efectivo {Dinero(f.Efectivo)} · digital {Dinero(f.Digital)})");
        }
        return string.Join("\n", salida);
    }

    private static string MasVendidos(string argumento)
    {
        if (Periodo(argumento, "semana") is not { } p) return FechaNoEntendida;
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(@"
            SELECT p.nombre, p.tipo, sum(dv.cantidad), sum(dv.subtotal)
            FROM detalle_venta dv
            JOIN venta v ON v.id = dv.venta_id AND v.estado = 'CONFIRMADA'
            JOIN producto p ON p.id = dv.producto_id
            WHERE v.fecha >= @desde AND v.fecha < @hasta
            GROUP BY p.id, p.nombre, p.tipo ORDER BY sum(dv.subtotal) DESC, p.nombre LIMIT 10", conexion);
        cmd.Parameters.AddWithValue("desde", Utc(p.Desde));
        cmd.Parameters.AddWithValue("hasta", Utc(p.Hasta));
        var lineas = new List<string>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            lineas.Add($"{lineas.Count + 1}. *{Esc(r.GetString(0))}* — {Cantidad(r.GetString(1), r.GetDecimal(2))} · {Dinero(r.GetDecimal(3))}");
        if (lineas.Count == 0) return $"No hay ventas {p.Titulo}.";
        return $"*Más vendidos {p.Titulo}* (por importe)\n" + string.Join("\n", lineas);
    }

    private static string CuentasPendientes(string busqueda)
    {
        using var conexion = BaseDatos.Abrir();
        var resumen = new List<(string Nombre, long Items, decimal Total)>();
        using (var cmd = new NpgsqlCommand(@"
            SELECT v.nombre,
                   count(i.id) FILTER (WHERE i.estado = 'PENDIENTE'),
                   coalesce(sum(i.total) FILTER (WHERE i.estado = 'PENDIENTE'), 0)
            FROM cuenta_corriente c JOIN vendedor v ON v.id = c.vendedor_id
            LEFT JOIN cuenta_item i ON i.cuenta_id = c.id
            WHERE @t = '' OR strpos(lower(v.nombre), lower(@t)) > 0
            GROUP BY v.nombre ORDER BY v.nombre", conexion))
        {
            cmd.Parameters.AddWithValue("t", busqueda);
            using var r = cmd.ExecuteReader();
            while (r.Read()) resumen.Add((r.GetString(0), r.GetInt64(1), r.GetDecimal(2)));
        }

        if (busqueda == "")
        {
            var conDeuda = resumen.Where(c => c.Items > 0).ToList();
            if (conDeuda.Count == 0) return "Ninguna cuenta corriente tiene compras pendientes de pago. 👍";
            return "*Cuentas corrientes pendientes*\n" +
                   string.Join("\n", conDeuda.Select(c => $"• *{Esc(c.Nombre)}* — {c.Items} compra{(c.Items == 1 ? "" : "s")} · {Dinero(c.Total)}")) +
                   $"\n*Total: {Dinero(conDeuda.Sum(c => c.Total))}*\n_Para ver el detalle: `cuentas nombre`_";
        }

        if (resumen.Count == 0) return $"No encontré una cuenta corriente de «{Esc(busqueda)}».";
        var salida = new List<string>();
        foreach (var c in resumen)
        {
            salida.Add($"*{Esc(c.Nombre)}* — {(c.Items == 0 ? "sin compras pendientes" : $"{c.Items} pendiente{(c.Items == 1 ? "" : "s")} · {Dinero(c.Total)}")}");
            if (c.Items == 0) continue;
            using var cmd = new NpgsqlCommand(@"
                SELECT i.fecha, i.producto, i.cantidad, i.total
                FROM cuenta_item i JOIN cuenta_corriente cc ON cc.id = i.cuenta_id JOIN vendedor v ON v.id = cc.vendedor_id
                WHERE v.nombre = @n AND i.estado = 'PENDIENTE' ORDER BY i.fecha, i.id LIMIT 30", conexion);
            cmd.Parameters.AddWithValue("n", c.Nombre);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                salida.Add($"• {r.GetDateTime(0).ToLocalTime():dd/MM HH:mm} — {Esc(r.GetString(1))} × {r.GetDecimal(2).ToString("0.###", Cultura)} · {Dinero(r.GetDecimal(3))}");
            if (c.Items > 30) salida.Add("_Se muestran las primeras 30._");
        }
        return string.Join("\n", salida);
    }

    private static string Resumen()
    {
        var salida = new List<string> { EstadoCaja() };
        using var conexion = BaseDatos.Abrir();

        decimal ingresoEfectivo = 0, ingresoTransferencia = 0, gastos = 0;
        using (var cmd = new NpgsqlCommand(@"
            SELECT tipo, coalesce(sum(monto), 0) FROM movimiento_caja
            WHERE NOT anulado AND fecha >= @d GROUP BY tipo", conexion))
        {
            cmd.Parameters.AddWithValue("d", Utc(DateTime.Today));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                decimal monto = r.GetDecimal(1);
                switch (r.GetString(0))
                {
                    case "INGRESO_EFECTIVO": ingresoEfectivo = monto; break;
                    case "INGRESO_TRANSFERENCIA": ingresoTransferencia = monto; break;
                    default: gastos += monto; break;
                }
            }
        }
        salida.Add($"\n*Ingresos y gastos de hoy*\n• Ingresos en efectivo: {Dinero(ingresoEfectivo)}\n" +
                   $"• Ingresos por transferencia: {Dinero(ingresoTransferencia)}\n• Gastos: {Dinero(gastos)}");

        using (var cmd = new NpgsqlCommand("SELECT count(*) FROM producto WHERE activo AND stock <= stock_minimo", conexion))
        {
            long bajos = Convert.ToInt64(cmd.ExecuteScalar());
            salida.Add(bajos == 0 ? "\n*Stock*: nada para reponer 👍" : $"\n*Stock bajo*: {bajos} producto{(bajos == 1 ? "" : "s")} (escribí `bajo` para verlos)");
        }

        try
        {
            using var cmd = new NpgsqlCommand("SELECT coalesce(sum(total), 0) FROM cuenta_item WHERE estado = 'PENDIENTE'", conexion);
            decimal deuda = Convert.ToDecimal(cmd.ExecuteScalar());
            if (deuda > 0) salida.Add($"*Cuentas corrientes pendientes*: {Dinero(deuda)} (escribí `cuentas`)");
        }
        catch (PostgresException) { /* todavía no se creó la tabla de cuentas */ }
        return string.Join("\n", salida);
    }

    private static string Stock(string busqueda)
    {
        if (busqueda == "") return "Escribí qué buscar. Ejemplo: `stock yerba`";
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(@"
            SELECT p.nombre, p.tipo, p.stock, p.stock_minimo, p.precio, coalesce(v.nombre, '')
            FROM producto p LEFT JOIN proveedor v ON v.id = p.proveedor_id
            WHERE p.activo AND (p.codigo_barras = @t OR strpos(lower(p.nombre), lower(@t)) > 0)
            ORDER BY p.nombre LIMIT 21", conexion);
        cmd.Parameters.AddWithValue("t", busqueda);
        var lineas = new List<string>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string tipo = r.GetString(1);
            string precio = tipo == "UNIDAD" ? Dinero(r.GetDecimal(4)) : Dinero(r.GetDecimal(4)) + "/kg";
            string prov = r.GetString(5) == "" ? "" : $" · {Esc(r.GetString(5))}";
            lineas.Add(Linea(r.GetString(0), tipo, r.GetDecimal(2), r.GetDecimal(3), $" · {precio}{prov}"));
        }
        if (lineas.Count == 0) return $"No encontré productos con «{Esc(busqueda)}».";
        bool hayMas = lineas.Count > 20;
        return $"*Resultados para «{Esc(busqueda)}»*\n" + string.Join("\n", lineas.Take(20)) +
               (hayMas ? "\n_Hay más resultados: escribí un nombre más específico._" : "");
    }

    private static string Proveedor(string busqueda)
    {
        if (busqueda == "") return "Escribí el proveedor. Ejemplo: `proveedor lácteos`, o con un producto: `proveedor lácteos queso`";
        using var conexion = BaseDatos.Abrir();

        // "proveedor cuyo yerba": el proveedor es lo más largo del principio que coincide con algún nombre;
        // lo que sobra filtra los productos de ese proveedor.
        string filtro = "";
        var palabras = busqueda.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int k = palabras.Length; k >= 1; k--)
        {
            string prefijo = string.Join(" ", palabras.Take(k));
            using var existe = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM proveedor WHERE strpos(lower(nombre), lower(@t)) > 0)", conexion);
            existe.Parameters.AddWithValue("t", prefijo);
            if ((bool)existe.ExecuteScalar()!)
            {
                busqueda = prefijo;
                filtro = string.Join(" ", palabras.Skip(k));
                break;
            }
        }

        using var cmd = new NpgsqlCommand(@"
            SELECT v.nombre, p.nombre, p.tipo, p.stock, p.stock_minimo
            FROM proveedor v JOIN producto p ON p.proveedor_id = v.id
            WHERE p.activo AND strpos(lower(v.nombre), lower(@t)) > 0
              AND (@f = '' OR strpos(lower(p.nombre), lower(@f)) > 0)
            ORDER BY v.nombre, p.nombre LIMIT 41", conexion);
        cmd.Parameters.AddWithValue("t", busqueda);
        cmd.Parameters.AddWithValue("f", filtro);
        var salida = new List<string>();
        string? actual = null;
        int total = 0;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            total++;
            if (total > 40) break;
            if (r.GetString(0) != actual)
            {
                actual = r.GetString(0);
                salida.Add($"\n*{Esc(actual)}*");
            }
            salida.Add(Linea(r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetDecimal(4)));
        }
        if (total == 0)
            return filtro == ""
                ? $"No encontré productos de un proveedor que se parezca a «{Esc(busqueda)}»."
                : $"No encontré productos con «{Esc(filtro)}» del proveedor «{Esc(busqueda)}».";
        return string.Join("\n", salida).TrimStart('\n') + (total > 40 ? "\n_Hay más productos: escribí también el nombre del producto, por ejemplo `proveedor cuyo yerba`._" : "");
    }

    private static string BajoStock()
    {
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(@"
            SELECT p.nombre, p.tipo, p.stock, p.stock_minimo, coalesce(v.nombre, '')
            FROM producto p LEFT JOIN proveedor v ON v.id = p.proveedor_id
            WHERE p.activo AND p.stock <= p.stock_minimo
            ORDER BY coalesce(v.nombre, 'zzz'), p.nombre LIMIT 41", conexion);
        var lineas = new List<string>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string prov = r.GetString(4) == "" ? "" : $" · {Esc(r.GetString(4))}";
            lineas.Add(Linea(r.GetString(0), r.GetString(1), r.GetDecimal(2), r.GetDecimal(3), prov));
        }
        if (lineas.Count == 0) return "No hay productos con stock bajo. 👍";
        return $"*Stock bajo* ({Math.Min(lineas.Count, 40)}{(lineas.Count > 40 ? "+" : "")})\n" + string.Join("\n", lineas.Take(40));
    }

    private static string EstadoCaja()
    {
        string estado = Caja.TextoEstadoInicio();
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(@"
            SELECT coalesce(sum(total) FILTER (WHERE medio_pago = 'EFECTIVO'), 0),
                   coalesce(sum(total) FILTER (WHERE medio_pago = 'DIGITAL'), 0),
                   count(*)
            FROM venta WHERE estado = 'CONFIRMADA' AND fecha >= @d", conexion);
        cmd.Parameters.AddWithValue("d", DateTime.Today.ToUniversalTime());
        using var r = cmd.ExecuteReader();
        r.Read();
        decimal efectivo = r.GetDecimal(0), digital = r.GetDecimal(1);
        return $"*Caja*: {Esc(estado)}\n*Ventas de hoy*: {r.GetInt64(2)}\n" +
               $"• Efectivo: {Dinero(efectivo)}\n• Digital: {Dinero(digital)}\n• *Total: {Dinero(efectivo + digital)}*";
    }
}
