using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace SistemaAlmacen;

/// Base de los cambios que el dueño pide desde Slack.
/// Cada cambio se propone con un mensaje y botones; al confirmar se abre una ventana que pide el PIN del dueño
/// (la ventana no deja nada escrito en el canal) y recién entonces se modifica la base.
internal static partial class SlackBot
{
    // ---------- Tipos ----------

    private sealed record Campo(string Id, string Etiqueta, string Tipo = "texto", bool Opcional = false,
                                string? Ayuda = null, string? Inicial = null, (string Texto, string Valor)[]? Opciones = null);

    /// Un dato mal cargado: se muestra en la ventana, al lado del campo, sin cerrarla.
    private sealed class ErrorDeCampo : Exception
    {
        public string Campo { get; }
        public ErrorDeCampo(string campo, string mensaje) : base(mensaje) => Campo = campo;
    }

    private sealed class Contexto
    {
        public NpgsqlConnection Con = null!;
        public NpgsqlTransaction Tx = null!;
        public int DuenoId;
        public string DuenoNombre = "";
        public Dictionary<string, string> Valores = new();
        public string Valor(string id) => Valores.TryGetValue(id, out var v) ? v.Trim() : "";
    }

    private sealed class Pendiente
    {
        public string Id = Guid.NewGuid().ToString("N")[..10];
        public string Resumen = "";
        public string TextoBoton = "Confirmar con PIN";
        public string TituloModal = "Confirmar";
        public List<Campo> Campos = new();
        public Action<Dictionary<string, string>>? Validar;          // lanza ErrorDeCampo si algo está mal
        public Func<Contexto, string> Ejecutar = _ => "";            // hace el cambio y devuelve qué pasó
        public string Canal = "", Ts = "";
        public DateTime Vence = DateTime.Now.AddMinutes(15);
    }

    /// Lo que se contesta a un pedido: solo texto, o un mensaje con botones.
    private sealed record Propuesta(string Texto, Pendiente? Pendiente = null);

    private static Propuesta Solo(string texto) => new(texto);

    // ---------- Registro de cambios pendientes ----------

    private static readonly Dictionary<string, Pendiente> pendientes = new();

    private static void Registrar(Pendiente p)
    {
        lock (pendientes)
        {
            foreach (var viejo in pendientes.Where(x => x.Value.Vence < DateTime.Now).Select(x => x.Key).ToList())
                pendientes.Remove(viejo);
            pendientes[p.Id] = p;
        }
    }

    private static Pendiente? Buscar(string id)
    {
        lock (pendientes) return pendientes.TryGetValue(id, out var p) ? p : null;
    }

    private static void Quitar(string id)
    {
        lock (pendientes) pendientes.Remove(id);
    }

    // ---------- PIN del dueño ----------

    private static readonly object candado = new();
    private static int fallosPin;
    private static DateTime bloqueadoHasta = DateTime.MinValue;
    private const int IntentosMaximos = 5;

    /// Devuelve null si el PIN es correcto, o el texto del problema. Tras 5 errores seguidos se bloquea 10 minutos.
    private static string? VerificarPin(string pin)
    {
        lock (candado)
            if (DateTime.Now < bloqueadoHasta)
                return $"Demasiados intentos. Probá de nuevo en {Math.Ceiling((bloqueadoHasta - DateTime.Now).TotalMinutes):0} minuto(s).";

        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand("SELECT valor FROM configuracion WHERE clave = 'pin_hash'", conexion);
        if (cmd.ExecuteScalar() is not string guardado)
            return "El dueño todavía no tiene PIN. Creá el PIN desde el programa y volvé a intentar.";

        bool bien;
        try { bien = pin != "" && Dialogos.Coincide(pin, guardado); }
        catch { bien = false; }

        lock (candado)
        {
            if (bien) { fallosPin = 0; return null; }
            fallosPin++;
            if (fallosPin >= IntentosMaximos)
            {
                fallosPin = 0;
                bloqueadoHasta = DateTime.Now.AddMinutes(10);
                Slack.Registrar("sistema", "⚠️ *5 PIN incorrectos seguidos desde Slack* · se bloquearon los cambios por Slack durante 10 minutos", "#ef5350");
                return "PIN incorrecto. Por seguridad se bloquearon los cambios por Slack durante 10 minutos.";
            }
            return $"PIN incorrecto. Quedan {IntentosMaximos - fallosPin} intento(s).";
        }
    }

    // ---------- Llamadas a Slack ----------

    private static async Task<JsonElement> Api(string metodo, object cuerpo)
    {
        using var pedido = new HttpRequestMessage(HttpMethod.Post, "https://slack.com/api/" + metodo);
        pedido.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Ajustes.Valor("slack.txt", "token"));
        pedido.Content = new StringContent(JsonSerializer.Serialize(cuerpo), Encoding.UTF8, "application/json");
        using var respuesta = await Http.SendAsync(pedido);
        using var json = JsonDocument.Parse(await respuesta.Content.ReadAsStringAsync());
        if (!json.RootElement.GetProperty("ok").GetBoolean())
            throw new InvalidOperationException(json.RootElement.TryGetProperty("error", out var e) ? e.GetString()! : "Slack rechazó el pedido");
        return json.RootElement.Clone();
    }

    private static string Cortar(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private static Dictionary<string, object> Plano(string texto) =>
        new() { ["type"] = "plain_text", ["text"] = texto };

    private static Dictionary<string, object> Seccion(string mrkdwn) =>
        new() { ["type"] = "section", ["text"] = new Dictionary<string, object> { ["type"] = "mrkdwn", ["text"] = Cortar(mrkdwn, 2900) } };

    private static object[] BloquesPropuesta(Pendiente p) => new object[]
    {
        Seccion(p.Resumen),
        new Dictionary<string, object>
        {
            ["type"] = "actions",
            ["elements"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["type"] = "button", ["style"] = "primary", ["text"] = Plano(Cortar(p.TextoBoton, 70)),
                    ["action_id"] = "abrir:" + p.Id, ["value"] = p.Id
                },
                new Dictionary<string, object>
                {
                    ["type"] = "button", ["text"] = Plano("Cancelar"),
                    ["action_id"] = "cancelar:" + p.Id, ["value"] = p.Id
                }
            }
        }
    };

    /// Publica el mensaje con botones y deja anotado dónde quedó para poder actualizarlo después.
    private static async Task PublicarPropuestaAsync(string canal, string? hilo, Propuesta propuesta)
    {
        if (propuesta.Pendiente is not { } p) { await PublicarAsync(canal, propuesta.Texto, hilo); return; }
        p.Canal = canal;
        Registrar(p);   // antes de publicar: el botón podría apretarse enseguida
        var cuerpo = new Dictionary<string, object>
        {
            ["channel"] = canal, ["text"] = Cortar(p.Resumen, 300), ["blocks"] = BloquesPropuesta(p),
            ["unfurl_links"] = false, ["unfurl_media"] = false
        };
        if (hilo != null) cuerpo["thread_ts"] = hilo;
        var respuesta = await Api("chat.postMessage", cuerpo);
        p.Ts = respuesta.GetProperty("ts").GetString() ?? "";
    }

    private static void ActualizarTexto(string canal, string ts, string texto)
    {
        if (canal == "" || ts == "") return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Api("chat.update", new Dictionary<string, object>
                {
                    ["channel"] = canal, ["ts"] = ts, ["text"] = Cortar(texto, 300), ["blocks"] = new object[] { Seccion(texto) }
                });
            }
            catch { /* si no se puede actualizar el mensaje, el cambio ya está hecho igual */ }
        });
    }

    // ---------- Ventana con el PIN ----------

    private static Dictionary<string, object> BloqueCampo(string blockId, string etiqueta, string tipo, bool opcional,
        string? ayuda, string? inicial, (string Texto, string Valor)[]? opciones, int minimo = 0, int maximo = 0)
    {
        var elemento = new Dictionary<string, object> { ["action_id"] = "v" };
        if (tipo == "opcion")
        {
            var lista = (opciones ?? Array.Empty<(string Texto, string Valor)>()).Take(100)
                .Select(o => new Dictionary<string, object> { ["text"] = Plano(Cortar(o.Texto, 75)), ["value"] = o.Valor }).ToList();
            elemento["type"] = "static_select";
            elemento["placeholder"] = Plano("Elegí una opción");
            elemento["options"] = lista;
            var inicialOpcion = (opciones ?? Array.Empty<(string Texto, string Valor)>()).Take(100).FirstOrDefault(o => o.Valor == inicial);
            if (inicial != null && inicialOpcion.Valor != null)
                elemento["initial_option"] = new Dictionary<string, object> { ["text"] = Plano(Cortar(inicialOpcion.Texto, 75)), ["value"] = inicialOpcion.Valor };
        }
        else
        {
            elemento["type"] = "plain_text_input";
            if (tipo == "largo") elemento["multiline"] = true;
            if (!string.IsNullOrEmpty(inicial)) elemento["initial_value"] = Cortar(inicial, 3000);
            if (minimo > 0) elemento["min_length"] = minimo;
            if (maximo > 0) elemento["max_length"] = maximo;
        }
        var bloque = new Dictionary<string, object>
        {
            ["type"] = "input", ["block_id"] = blockId, ["optional"] = opcional,
            ["label"] = Plano(Cortar(etiqueta, 150)), ["element"] = elemento
        };
        if (ayuda != null) bloque["hint"] = Plano(Cortar(ayuda, 500));
        return bloque;
    }

    private static async Task AbrirModalAsync(string triggerId, Pendiente p)
    {
        var bloques = new List<object>();
        if (p.Campos.Count == 0 || p.Resumen != "") bloques.Add(Seccion(p.Resumen == "" ? "Confirmá con tu PIN." : p.Resumen));
        foreach (var c in p.Campos)
            bloques.Add(BloqueCampo("c_" + c.Id, c.Etiqueta, c.Tipo, c.Opcional, c.Ayuda, c.Inicial, c.Opciones));
        bloques.Add(BloqueCampo("pin", "PIN del dueño", "texto", false,
            "Se escribe a la vista, solo en esta ventana. No queda en el canal.", null, null, minimo: 4, maximo: 8));

        await Api("views.open", new Dictionary<string, object>
        {
            ["trigger_id"] = triggerId,
            ["view"] = new Dictionary<string, object>
            {
                ["type"] = "modal", ["callback_id"] = p.Id,
                ["title"] = Plano(Cortar(p.TituloModal, 24)), ["submit"] = Plano("Confirmar"), ["close"] = Plano("Cancelar"),
                ["blocks"] = bloques
            }
        });
    }

    private static object Errores(string bloque, string mensaje) => new
    {
        response_action = "errors",
        errors = new Dictionary<string, string> { [bloque] = Cortar(mensaje, 2000) }
    };

    private static Dictionary<string, string> LeerValores(JsonElement vista)
    {
        var valores = new Dictionary<string, string>();
        if (!vista.TryGetProperty("state", out var estado) || !estado.TryGetProperty("values", out var bloques)) return valores;
        foreach (var bloque in bloques.EnumerateObject())
            foreach (var accion in bloque.Value.EnumerateObject())
            {
                string valor = accion.Value.TryGetProperty("selected_option", out var opcion) && opcion.ValueKind == JsonValueKind.Object
                    ? Texto(opcion, "value") ?? ""
                    : Texto(accion.Value, "value") ?? "";
                valores[bloque.Name] = valor;
            }
        return valores;
    }

    /// El dueño apretó "Confirmar" en la ventana. Devuelve la respuesta para Slack (null = cerrar la ventana).
    private static object? ProcesarEnvio(JsonElement carga)
    {
        try
        {
            string usuario = carga.GetProperty("user").GetProperty("id").GetString() ?? "";
            var vista = carga.GetProperty("view");
            string id = Texto(vista, "callback_id") ?? "";
            if (!usuario.Equals(Ajustes.Valor("slack.txt", "dueno_id"), StringComparison.OrdinalIgnoreCase))
                return Errores("pin", "No tenés permiso para hacer esto.");

            var p = Buscar(id);
            if (p == null || p.Vence < DateTime.Now)
            {
                Quitar(id);
                return Errores("pin", "Este pedido venció. Cerrá la ventana y pedilo de nuevo en el canal.");
            }

            var todos = LeerValores(vista);
            var campos = todos.Where(x => x.Key.StartsWith("c_")).ToDictionary(x => x.Key[2..], x => x.Value);

            try { p.Validar?.Invoke(campos); }
            catch (ErrorDeCampo e) { return Errores("c_" + e.Campo, e.Message); }

            string? problemaPin = VerificarPin(todos.GetValueOrDefault("pin", "").Trim());
            if (problemaPin != null) return Errores("pin", problemaPin);

            string resultado;
            try { resultado = EjecutarCambio(p, campos); }
            catch (ErrorDeCampo e) { return Errores("c_" + e.Campo, e.Message); }
            catch (Exception ex)
            {
                Quitar(id);
                string falla = "❌ *No se hizo ningún cambio.* " + Esc(ex.Message);
                ActualizarTexto(p.Canal, p.Ts, falla);
                return null;
            }

            Quitar(id);
            ActualizarTexto(p.Canal, p.Ts, "✅ " + resultado + $"\n_Confirmado con PIN · {DateTime.Now:dd/MM HH:mm}_");
            return null;
        }
        catch (Exception ex)
        {
            return Errores("pin", "No pude hacer el cambio: " + ex.Message);
        }
    }

    private static string EjecutarCambio(Pendiente p, Dictionary<string, string> campos)
    {
        using var conexion = BaseDatos.Abrir();
        int duenoId; string duenoNombre;
        using (var cmd = new NpgsqlCommand("SELECT id, nombre FROM vendedor WHERE es_dueno AND activo ORDER BY id LIMIT 1", conexion))
        {
            using var r = cmd.ExecuteReader();
            if (!r.Read()) throw new InvalidOperationException("No encontré la cuenta del dueño. Abrí el programa y revisá Vendedores.");
            duenoId = r.GetInt32(0); duenoNombre = r.GetString(1);
        }
        using var transaccion = conexion.BeginTransaction();
        var contexto = new Contexto { Con = conexion, Tx = transaccion, DuenoId = duenoId, DuenoNombre = duenoNombre, Valores = campos };
        string resultado = p.Ejecutar(contexto);
        transaccion.Commit();
        Slack.EnviarEnSegundoPlano();
        return resultado;
    }

    /// El dueño apretó un botón del mensaje (después de haber confirmado la recepción a Slack).
    private static void ProcesarBoton(JsonElement carga)
    {
        try
        {
            string usuario = carga.GetProperty("user").GetProperty("id").GetString() ?? "";
            if (!usuario.Equals(Ajustes.Valor("slack.txt", "dueno_id"), StringComparison.OrdinalIgnoreCase)) return;
            string canalMensaje = carga.TryGetProperty("channel", out var canal) ? Texto(canal, "id") ?? "" : "";
            string tsMensaje = carga.TryGetProperty("message", out var mensaje) ? Texto(mensaje, "ts") ?? "" : "";
            string disparador = Texto(carga, "trigger_id") ?? "";

            foreach (var accion in carga.GetProperty("actions").EnumerateArray())
            {
                string nombre = Texto(accion, "action_id") ?? "";
                int dos = nombre.IndexOf(':');
                if (dos < 0) continue;
                string tipo = nombre[..dos], id = nombre[(dos + 1)..];

                var p = Buscar(id);
                if (p == null || p.Vence < DateTime.Now)
                {
                    Quitar(id);
                    ActualizarTexto(canalMensaje, tsMensaje, "⌛ Este pedido venció. Escribilo de nuevo en el canal.");
                    continue;
                }
                if (tipo == "cancelar")
                {
                    Quitar(id);
                    ActualizarTexto(p.Canal != "" ? p.Canal : canalMensaje, p.Ts != "" ? p.Ts : tsMensaje, "Cancelado. No se hizo ningún cambio.");
                }
                else if (tipo == "abrir")
                {
                    _ = Task.Run(async () =>
                    {
                        try { await AbrirModalAsync(disparador, p); }
                        catch (Exception ex)
                        {
                            try
                            {
                                await PublicarAsync(p.Canal,
                                    "No pude abrir la ventana del PIN: " + ex.Message +
                                    "\nRevisá que en la app de Slack esté activada la opción *Interactivity & Shortcuts*.", null);
                            }
                            catch { }
                        }
                    });
                }
            }
        }
        catch { /* un botón raro no debe cortar la conexión */ }
    }
}
