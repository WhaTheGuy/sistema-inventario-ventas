using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

namespace SistemaAlmacen;

internal static class Slack
{
    // El token y los canales quedan fuera del código.
    private static readonly string Archivo = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SistemaAlmacen", "slack.txt");

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly SemaphoreSlim Turno = new(1, 1);   // evita envíos duplicados

    public static string? UltimoError { get; private set; }

    public static void EnviarEnSegundoPlano() => _ = Task.Run(ProcesarAsync);

    private static string Valor(string clave)
    {
        if (!File.Exists(Archivo)) throw new InvalidOperationException($"No existe {Archivo}");
        foreach (var linea in File.ReadAllLines(Archivo))
        {
            var partes = linea.Split('=', 2);
            if (partes.Length == 2 && partes[0].Trim().Equals(clave, StringComparison.OrdinalIgnoreCase)
                && partes[1].Trim() != "")
                return partes[1].Trim();
        }
        throw new InvalidOperationException($"Falta '{clave}=' en slack.txt");
    }

    /// Guarda un envío pendiente. Tipos: MENSAJE {canal, texto} y ARCHIVO {canal, ruta, titulo}.
    public static void Encolar(NpgsqlConnection conexion, string tipo, object datos,
                               NpgsqlTransaction? transaccion = null)
    {
        using var cmd = new NpgsqlCommand(
            "INSERT INTO envio_pendiente (tipo, datos) VALUES (@t, @d)", conexion, transaccion);
        cmd.Parameters.AddWithValue("t", tipo);
        cmd.Parameters.Add(new NpgsqlParameter("d", NpgsqlTypes.NpgsqlDbType.Jsonb)
            { Value = JsonSerializer.Serialize(datos) });
        cmd.ExecuteNonQuery();
    }

    private static string Escapar(string texto) =>
        texto.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// Envía lo pendiente. Lo que falla queda guardado y se reintenta.
    public static async Task ProcesarAsync()
    {
        await Turno.WaitAsync();
        try
        {
            // Candado en la base: solo una de las PCs envía a la vez.
            using var candado = BaseDatos.Abrir();
            using (var pedir = new NpgsqlCommand("SELECT pg_try_advisory_lock(727274)", candado))
                if (!(bool)pedir.ExecuteScalar()!) return;   // al cerrar la conexión se libera

            var pendientes = new List<(int Id, string Tipo, string Datos)>();
            using (var conexion = BaseDatos.Abrir())
            {
                using var cmd = new NpgsqlCommand(
                    "SELECT id, tipo, datos::text FROM envio_pendiente WHERE enviado IS NULL ORDER BY id LIMIT 30",
                    conexion);
                using var r = cmd.ExecuteReader();
                while (r.Read()) pendientes.Add((r.GetInt32(0), r.GetString(1), r.GetString(2)));
            }

            string? error = null;
            foreach (var p in pendientes)
            {
                try
                {
                    await EnviarAsync(p.Tipo, p.Datos);
                    using var conexion = BaseDatos.Abrir();
                    using var marcar = new NpgsqlCommand(
                        "UPDATE envio_pendiente SET enviado = now() WHERE id = @id", conexion);
                    marcar.Parameters.AddWithValue("id", p.Id);
                    marcar.ExecuteNonQuery();
                }
                catch (Exception ex) { error = ex.Message; }   // no frena los demás
            }
            UltimoError = error;
        }
        catch (Exception ex) { UltimoError = ex.Message; }
        finally { Turno.Release(); }
    }

    private static async Task EnviarAsync(string tipo, string datos)
    {
        using var json = JsonDocument.Parse(datos);
        string Dato(string clave) => json.RootElement.GetProperty(clave).GetString()!;

        if (tipo == "VENTA")
        {
            // En el canal: una sola línea. El detalle del ticket va adentro, en el hilo.
            int venta = json.RootElement.GetProperty("venta_id").GetInt32();
            decimal total; string medio, vendedor; DateTime fecha;
            using (var conexion = BaseDatos.Abrir())
            using (var cmd = new NpgsqlCommand(@"
                SELECT v.total, v.medio_pago, d.nombre, v.fecha, v.medio_digital
                FROM venta v JOIN vendedor d ON d.id = v.vendedor_id WHERE v.id = @id", conexion))
            {
                cmd.Parameters.AddWithValue("id", venta);
                using var r = cmd.ExecuteReader();
                if (!r.Read()) throw new InvalidOperationException($"No existe la venta {venta}.");
                total = r.GetDecimal(0);
                medio = r.GetString(1) == "EFECTIVO" ? "Efectivo"
                    : "Digital" + (r.IsDBNull(4) ? "" : " (" + r.GetString(4).Replace("TRANSFERENCIA", "transferencia")
                        .Replace("DEBITO", "débito").Replace("CREDITO", "crédito") + ")");
                vendedor = r.GetString(2);
                fecha = r.GetDateTime(3).ToLocalTime();
            }
            string linea = $"*Venta N.º {venta}* · ${total:N2} · {medio} · {vendedor} · {fecha:HH:mm}";
            var lineas = Ticket.Armar(venta).SkipWhile(l => !l.StartsWith("Venta N."));
            await PublicarConHiloAsync(ResolverCanal("ventas"), Escapar(linea), "#66bb6a",
                $"```{Escapar(string.Join("\n", lineas))}```");
        }
        else if (tipo == "AVISO")
        {
            string detalle = Dato("detalle");
            await PublicarConHiloAsync(ResolverCanal(Dato("canal")), Escapar(Dato("linea")), Dato("color"),
                detalle == "" ? null : Escapar(detalle));
        }
        else if (tipo == "REPOSICION")
        {
            // Una línea por proveedor; el link de WhatsApp va como enlace de Slack.
            var partes = new List<string>();
            foreach (var l in json.RootElement.GetProperty("lineas").EnumerateArray())
            {
                string t = Escapar(l.GetProperty("t").GetString()!), u = l.GetProperty("u").GetString()!;
                partes.Add(u == "" ? t : $"{t}  →  <{u}|Pedir por WhatsApp>");
            }
            await PublicarAsync(Valor(Dato("canal")), string.Join("\n", partes));
        }
        else if (tipo == "SHEETS")
            await Sheets.EnviarAsync(json.RootElement.GetProperty("filas"));
        else if (tipo == "MENSAJE")
            await PublicarAsync(Valor(Dato("canal")), Escapar(Dato("texto")));
        else if (tipo == "ARCHIVO")
        {
            // El PDF está en la PC que lo creó; la otra lo deja pendiente.
            if (!File.Exists(Dato("ruta")))
                throw new FileNotFoundException("Hay un PDF pendiente que debe enviar la caja que lo creó.");
            await SubirAsync(Valor(Dato("canal")), Dato("ruta"), Dato("titulo"));
        }
    }

    /// Canal por nombre. "anulaciones", "productos", "caja" y "sistema" son opcionales: si faltan, se usa el de ventas.
    private static string ResolverCanal(string clave)
    {
        try { return Valor(clave); }
        catch (InvalidOperationException) when (clave is "anulaciones" or "productos" or "caja" or "sistema") { return Valor("ventas"); }
    }

    /// Avisa de una línea con una franja de color; si hay detalle, va adentro del mismo mensaje (en el hilo).
    public static void Aviso(NpgsqlConnection conexion, NpgsqlTransaction? transaccion,
                             string canal, string linea, string color, string? detalle = null) =>
        Encolar(conexion, "AVISO", new { canal, linea, color, detalle = detalle ?? "" }, transaccion);

    /// Aviso sencillo: abre su propia conexión y no interrumpe nunca lo que se está haciendo.
    public static void Registrar(string canal, string linea, string color, string? detalle = null)
    {
        try
        {
            using var conexion = BaseDatos.Abrir();
            Aviso(conexion, null, canal, linea, color, detalle);
            EnviarEnSegundoPlano();
        }
        catch { }
    }

    /// Aviso inmediato (espera unos segundos): para antes de borrar o reemplazar la base, donde la cola se perdería.
    public static void AvisarYa(string canal, string linea, string color)
    {
        try { Task.Run(() => PublicarConHiloAsync(ResolverCanal(canal), Escapar(linea), color, null)).Wait(4000); }
        catch { }
    }

    private static async Task PublicarConHiloAsync(string canal, string linea, string color, string? detalle)
    {
        var respuesta = await LlamarAsync("chat.postMessage", JsonContent.Create(new
        {
            channel = canal,
            unfurl_links = false, unfurl_media = false,   // sin la vista previa de los links (wa.me)
            attachments = new[] { new { color, text = linea, fallback = linea, mrkdwn_in = new[] { "text" } } }
        }));
        if (detalle == null) return;
        try
        {
            // Si el hilo falla no se reintenta todo: así no se duplica la línea del canal.
            await LlamarAsync("chat.postMessage", JsonContent.Create(new
                { channel = canal, thread_ts = respuesta.GetProperty("ts").GetString(), text = detalle, unfurl_links = false, unfurl_media = false }));
        }
        catch { }
    }

    private static async Task<JsonElement> LlamarAsync(string metodo, HttpContent contenido)
    {
        using var pedido = new HttpRequestMessage(HttpMethod.Post, "https://slack.com/api/" + metodo);
        pedido.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Valor("token"));
        pedido.Content = contenido;
        using var respuesta = await Http.SendAsync(pedido);
        respuesta.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await respuesta.Content.ReadAsStringAsync());
        if (!json.RootElement.GetProperty("ok").GetBoolean())
            throw new InvalidOperationException("Slack respondió: " + json.RootElement.GetProperty("error").GetString());
        return json.RootElement.Clone();
    }

    // Subida de archivos en tres pasos: pedir dirección, subir y publicar en el canal.
    private static async Task SubirAsync(string canal, string ruta, string titulo)
    {
        var bytes = await File.ReadAllBytesAsync(ruta);
        var inicio = await LlamarAsync("files.getUploadURLExternal", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["filename"] = Path.GetFileName(ruta),
                ["length"] = bytes.Length.ToString()
            }));

        using (var subida = await Http.PostAsync(inicio.GetProperty("upload_url").GetString(),
                                                 new ByteArrayContent(bytes)))
            subida.EnsureSuccessStatusCode();

        var archivos = JsonSerializer.Serialize(new[]
            { new { id = inicio.GetProperty("file_id").GetString(), title = titulo } });
        await LlamarAsync("files.completeUploadExternal", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["files"] = archivos, ["channel_id"] = canal }));
    }

    private static async Task PublicarAsync(string canal, string texto) =>
        await LlamarAsync("chat.postMessage", JsonContent.Create(new { channel = canal, text = texto, unfurl_links = false, unfurl_media = false }));

    public static async Task ProbarAsync()
    {
        foreach (var canal in new[] { "ventas", "resumen", "reposicion", "informes" })
            await PublicarAsync(Valor(canal), "Prueba de conexión del Sistema Almacén.");
    }

    public static async Task MostrarEstadoAsync(IWin32Window dueño)
    {
        await Task.Run(ProcesarAsync);
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand("SELECT count(*) FROM envio_pendiente WHERE enviado IS NULL", conexion);
        long faltan = (long)cmd.ExecuteScalar()!;
        MessageBox.Show(dueño, UltimoError == null
            ? $"Sin errores. Envíos pendientes: {faltan}"
            : $"Envíos pendientes: {faltan}\n\nÚltimo error: {UltimoError}", "Slack");
    }
}
