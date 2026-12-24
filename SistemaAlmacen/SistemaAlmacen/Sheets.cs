using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

namespace SistemaAlmacen;

internal static class Sheets
{
    private static readonly string Archivo = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SistemaAlmacen", "sheets.txt");

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    private static string Valor(string nombre)
    {
        if (!File.Exists(Archivo)) throw new InvalidOperationException($"No existe {Archivo}");
        foreach (var linea in File.ReadAllLines(Archivo))
        {
            var partes = linea.Split('=', 2);
            if (partes.Length == 2 && partes[0].Trim().Equals(nombre, StringComparison.OrdinalIgnoreCase))
                return partes[1].Trim();
        }
        throw new InvalidOperationException($"Falta '{nombre}=' en sheets.txt");
    }

    // Ventas de la caja que se cierra y anulaciones hechas mientras estuvo abierta.
    public static void Encolar(NpgsqlConnection conexion, NpgsqlTransaction transaccion,
                               int sesionId, DateTime apertura)
    {
        var filas = new List<object[]>();
        using (var cmd = new NpgsqlCommand(@"
            SELECT v.id, v.fecha, d.nombre, v.medio_pago, v.total, v.estado,
                   (SELECT string_agg(
                        CASE WHEN p.tipo = 'UNIDAD' THEN trunc(x.cantidad)::text || ' u '
                             ELSE trunc(x.cantidad * 1000)::text || ' g ' END || p.nombre, ', ')
                    FROM detalle_venta x JOIN producto p ON p.id = x.producto_id WHERE x.venta_id = v.id)
            FROM venta v JOIN vendedor d ON d.id = v.vendedor_id
            WHERE v.sesion_caja_id = @s OR v.fecha_anulacion >= @a
            ORDER BY v.id", conexion, transaccion))
        {
            cmd.Parameters.AddWithValue("s", sesionId);
            cmd.Parameters.AddWithValue("a", apertura);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var fecha = r.GetDateTime(1);
                filas.Add(new object[]
                {
                    // El ID incluye la fecha: no se pisa si se reinicia la numeración.
                    $"V{r.GetInt32(0)}-{fecha:yyyyMMddHHmmss}", r.GetInt32(0),
                    fecha.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), r.GetString(2), r.GetString(3),
                    r.GetDecimal(4), r.GetString(5), r.IsDBNull(6) ? "" : r.GetString(6)
                });
            }
        }
        if (filas.Count > 0) Slack.Encolar(conexion, "SHEETS", new { filas }, transaccion);
    }

    // Convierte la página de error en texto legible.
    private static string Resumir(string html)
    {
        var texto = Regex.Replace(html, @"<(script|style)[\s\S]*?</\1>|<[^>]+>", " ", RegexOptions.IgnoreCase);
        texto = Regex.Replace(System.Net.WebUtility.HtmlDecode(texto), @"\s+", " ").Trim();
        return texto.Length > 300 ? texto[..300] : texto;
    }

    public static async Task EnviarAsync(JsonElement filas)
    {
        // StringContent informa el largo del envío (más compatible).
        using var contenido = new StringContent(
            JsonSerializer.Serialize(new { clave = Valor("clave"), filas }),
            System.Text.Encoding.UTF8, "application/json");
        using var respuesta = await Http.PostAsync(Valor("url"), contenido);
        var texto = await respuesta.Content.ReadAsStringAsync();
        if (!respuesta.IsSuccessStatusCode || !texto.TrimStart().StartsWith('{'))
            throw new InvalidOperationException(
                $"Google respondió {(int)respuesta.StatusCode} desde {respuesta.RequestMessage?.RequestUri?.Host}: " +
                Resumir(texto));
        using var json = JsonDocument.Parse(texto);
        if (!json.RootElement.GetProperty("ok").GetBoolean())
            throw new InvalidOperationException("Sheets: " + json.RootElement.GetProperty("error").GetString());
    }
}
