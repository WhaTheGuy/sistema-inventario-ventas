using Npgsql;

namespace SistemaAlmacen;

/// Pide a ARCA la factura C de una venta y guarda el CAE, en el entorno elegido (prueba o producción).
internal static class Facturacion
{
    // Solo se factura si se activó en Configuración.
    public static bool Activa => Ajustes.Valor("arca.txt", "activo") == "1";

    // Una factura a la vez, para no repetir números.
    private static readonly SemaphoreSlim Turno = new(1, 1);

    /// Versión para usar desde pantallas (espera el resultado).
    public static void Emitir(int ventaId) => Task.Run(() => EmitirAsync(ventaId)).GetAwaiter().GetResult();

    public static async Task EmitirAsync(int ventaId)
    {
        await Turno.WaitAsync();
        try
        {
            decimal total; string? cae; string estado; long? intento;
            using (var conexion = BaseDatos.Abrir())
            using (var cmd = new NpgsqlCommand(
                "SELECT total, cae, estado, factura_intento FROM venta WHERE id = @id", conexion))
            {
                cmd.Parameters.AddWithValue("id", ventaId);
                using var r = cmd.ExecuteReader();
                if (!r.Read()) throw new InvalidOperationException("No se encontró la venta.");
                total = r.GetDecimal(0);
                cae = r.IsDBNull(1) ? null : r.GetString(1);
                estado = r.GetString(2);
                intento = r.IsDBNull(3) ? null : r.GetInt64(3);
            }
            if (cae != null) return;                       // ya tiene factura: no se repite
            if (estado != "CONFIRMADA") throw new InvalidOperationException("La venta no está confirmada.");

            string cuit = Arca.ValidarCuit(Ajustes.Valor("arca.txt", "cuit"));
            int punto = ArcaEntorno.PuntoVenta;
            var acceso = await ArcaConexion.ObtenerAccesoAsync(Ajustes.Carpeta);

            // Si un intento anterior se cortó, puede que ARCA sí la haya emitido.
            if (intento != null)
            {
                var previa = await ArcaConexion.ConsultarAsync(acceso, cuit, punto, intento.Value);
                if (previa is { } e && e.Total == total)
                {
                    Guardar(ventaId, punto, intento.Value, e.Cae, e.Vence);
                    return;
                }
            }

            long numero = await ArcaConexion.UltimoAsync(acceso, cuit, punto) + 1;
            Ejecutar("UPDATE venta SET factura_intento = @n WHERE id = @id AND cae IS NULL", ("n", numero), ("id", ventaId));

            var respuesta = await ArcaConexion.SolicitarAsync(acceso, cuit, punto, numero, DateTime.Today, total);
            if (!respuesta.Aprobada)
            {
                Ejecutar("UPDATE venta SET factura_intento = NULL WHERE id = @id", ("id", ventaId));
                throw new InvalidOperationException("ARCA no aprobó la factura.\n" + respuesta.Detalle);
            }
            Guardar(ventaId, punto, numero, respuesta.Cae!, respuesta.Vence!.Value);
        }
        finally { Turno.Release(); }
    }

    // ---------- Nota de crédito (al anular una venta ya facturada) ----------

    /// Devuelve un texto con el resultado, o null si la venta no tenía factura (no hace falta nota).
    public static string? EmitirNota(int ventaId) => Task.Run(() => EmitirNotaAsync(ventaId)).GetAwaiter().GetResult();

    public static async Task<string?> EmitirNotaAsync(int ventaId)
    {
        await Turno.WaitAsync();
        try
        {
            decimal total; string estado; int punto; long? factura, nota, intento; string? entornoFactura;
            using (var conexion = BaseDatos.Abrir())
            using (var cmd = new NpgsqlCommand(@"SELECT total, estado, punto_venta, numero_factura,
                       numero_nota_credito, nota_credito_intento, arca_entorno FROM venta WHERE id = @id", conexion))
            {
                cmd.Parameters.AddWithValue("id", ventaId);
                using var r = cmd.ExecuteReader();
                if (!r.Read()) throw new InvalidOperationException("No se encontró la venta.");
                total = r.GetDecimal(0); estado = r.GetString(1);
                punto = r.IsDBNull(2) ? 0 : r.GetInt32(2);
                factura = r.IsDBNull(3) ? null : r.GetInt64(3);
                nota = r.IsDBNull(4) ? null : r.GetInt64(4);
                intento = r.IsDBNull(5) ? null : r.GetInt64(5);
                entornoFactura = r.IsDBNull(6) ? null : r.GetString(6);
            }
            if (factura == null || nota != null) return null;       // sin factura, o ya tiene nota
            if (entornoFactura != ArcaEntorno.Nombre) return null;  // factura de otro entorno (p. ej. de prueba)
            if (estado != "ANULADA") throw new InvalidOperationException("La venta no está anulada.");

            string cuit = Arca.ValidarCuit(Ajustes.Valor("arca.txt", "cuit"));
            var acceso = await ArcaConexion.ObtenerAccesoAsync(Ajustes.Carpeta);

            if (intento != null)
            {
                var previa = await ArcaConexion.ConsultarAsync(acceso, cuit, punto, intento.Value, ArcaConexion.NotaCreditoC);
                if (previa is { } e && e.Total == total)
                {
                    GuardarNota(ventaId, intento.Value, e.Cae, e.Vence);
                    return $"Nota de crédito N.º {intento:00000000}, CAE {e.Cae}.";
                }
            }

            long numero = await ArcaConexion.UltimoAsync(acceso, cuit, punto, ArcaConexion.NotaCreditoC) + 1;
            Ejecutar("UPDATE venta SET nota_credito_intento = @n WHERE id = @id AND numero_nota_credito IS NULL",
                ("n", numero), ("id", ventaId));

            var respuesta = await ArcaConexion.SolicitarAsync(acceso, cuit, punto, numero, DateTime.Today, total,
                ArcaConexion.NotaCreditoC, factura.Value);
            if (!respuesta.Aprobada)
            {
                Ejecutar("UPDATE venta SET nota_credito_intento = NULL WHERE id = @id", ("id", ventaId));
                throw new InvalidOperationException("ARCA no aprobó la nota de crédito.\n" + respuesta.Detalle);
            }
            GuardarNota(ventaId, numero, respuesta.Cae!, respuesta.Vence!.Value);
            return $"Nota de crédito N.º {numero:00000000}, CAE {respuesta.Cae}.";
        }
        finally { Turno.Release(); }
    }

    private static void GuardarNota(int ventaId, long numero, string cae, DateTime vence) =>
        Ejecutar(@"UPDATE venta SET numero_nota_credito = @n, cae_nota_credito = @c, cae_nc_vencimiento = @v,
                          nota_credito_intento = NULL
                   WHERE id = @id AND numero_nota_credito IS NULL",
            ("n", numero), ("c", cae), ("v", vence), ("id", ventaId));

    // ---------- Pendientes: se reintentan solas ----------

    public static int Pendientes { get; private set; }
    public static string? UltimoError { get; private set; }
    private static int enCurso;

    // Solo se facturan las ventas hechas desde que se activó la facturación.
    private static DateTime Desde
    {
        get
        {
            string texto = Ajustes.Valor("arca.txt", "activo_desde");
            if (DateTime.TryParse(texto, null, System.Globalization.DateTimeStyles.RoundtripKind, out var d))
                return d.ToUniversalTime();
            Ajustes.GuardarValor("arca.txt", "activo_desde", DateTime.UtcNow.ToString("o"));
            return DateTime.UtcNow;
        }
    }

    /// Factura las ventas pendientes y emite las notas de crédito que falten. Se llama cada minuto.
    public static async Task ReintentarPendientesAsync()
    {
        if (!Activa) { Pendientes = 0; UltimoError = null; return; }
        if (Interlocked.Exchange(ref enCurso, 1) == 1) return;
        try
        {
            var trabajos = new List<(int Id, bool Nota)>();
            using (var conexion = BaseDatos.Abrir())
            using (var cmd = new NpgsqlCommand(@"
                SELECT id, FALSE FROM venta
                WHERE estado = 'CONFIRMADA' AND facturacion = 'SISTEMA' AND cae IS NULL AND fecha >= @desde
                UNION ALL
                SELECT id, TRUE FROM venta
                WHERE estado = 'ANULADA' AND cae IS NOT NULL AND numero_nota_credito IS NULL AND arca_entorno = @entorno
                ORDER BY 1", conexion))
            {
                cmd.Parameters.AddWithValue("desde", Desde);
                cmd.Parameters.AddWithValue("entorno", ArcaEntorno.Nombre);
                using var r = cmd.ExecuteReader();
                while (r.Read()) trabajos.Add((r.GetInt32(0), r.GetBoolean(1)));
            }
            Pendientes = trabajos.Count;
            UltimoError = null;
            foreach (var (id, nota) in trabajos.Take(10))
            {
                try
                {
                    if (nota) await EmitirNotaAsync(id); else await EmitirAsync(id);
                    Pendientes--;
                }
                catch (Exception ex)
                {
                    UltimoError = ex.Message;
                    break;           // si falla una, no se insiste con las demás hasta el próximo minuto
                }
            }
        }
        catch (Exception ex) { UltimoError = ex.Message; }
        finally { Interlocked.Exchange(ref enCurso, 0); }
    }

    private static void Guardar(int ventaId, int punto, long numero, string cae, DateTime vence) =>
        Ejecutar(@"UPDATE venta SET punto_venta = @p, numero_factura = @n, cae = @c, cae_vencimiento = @v,
                          arca_entorno = @entorno, factura_intento = NULL
                   WHERE id = @id AND cae IS NULL",
            ("p", punto), ("n", numero), ("c", cae), ("v", vence), ("entorno", ArcaEntorno.Nombre), ("id", ventaId));

    /// Al cambiar de entorno se olvidan los intentos sin terminar, que eran del otro entorno.
    public static void LimpiarIntentos() =>
        Ejecutar("UPDATE venta SET factura_intento = NULL, nota_credito_intento = NULL");

    private static void Ejecutar(string sql, params (string, object)[] parametros)
    {
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(sql, conexion);
        foreach (var (nombre, valor) in parametros) cmd.Parameters.AddWithValue(nombre, valor);
        cmd.ExecuteNonQuery();
    }
}
