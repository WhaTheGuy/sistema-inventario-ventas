using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using Npgsql;
using NpgsqlTypes;

namespace SistemaAlmacen;

/// Los cambios concretos que el dueño puede pedir por Slack. Cada uno repite lo que hace el programa
/// (mismas reglas, mismas tablas y mismos avisos) pero siempre con confirmación y PIN del dueño.
internal static partial class SlackBot
{
    private const string Origen = " · desde Slack, con PIN del dueño";

    private static readonly string[] PalabrasDeAccion =
    {
        "ingreso", "entrada", "ajustar", "ajuste", "precio", "precios", "baja", "desactivar", "reactivar", "activar",
        "gasto", "efectivo", "transferencia", "saldar", "alta", "nuevo", "anular", "combo", "vendedor", "informe", "respaldo"
    };

    private static bool EsPalabraDeAccion(string sub) => PalabrasDeAccion.Contains(SinTildes(sub));

    // ---------- Entrada: mensaje escrito en el canal ----------

    private static void Analizar(string texto, out string sub, out string resto)
    {
        texto = System.Text.RegularExpressions.Regex.Replace(texto, @"<@[A-Z0-9]+>", " ");   // menciones
        texto = texto.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&amp;", "&").Trim().TrimStart('/').Trim();
        var partes = texto.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        sub = partes.Length > 0 ? partes[0] : "";
        resto = partes.Length > 1 ? partes[1].Trim() : "";
        if (Es(sub, "almacen"))   // se acepta también "almacen stock yerba"
        {
            var otras = resto.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            sub = otras.Length > 0 ? otras[0] : "";
            resto = otras.Length > 1 ? otras[1].Trim() : "";
        }
    }

    private static async Task TratarMensajeAsync(string texto, string usuario, string canal, string? hilo)
    {
        try
        {
            Analizar(texto, out string sub, out string resto);
            string completo = (sub + " " + resto).Trim();
            if (SinTildes(completo) == "id") { await PublicarAsync(canal, MensajeId(usuario), hilo); return; }

            string s = SinTildes(sub);
            if (s == "informe") { await EnviarInformeAsync(canal, hilo, resto); return; }
            if (s == "respaldo")
            {
                string resultado = await Task.Run(Respaldo.Hacer);
                await PublicarAsync(canal, "*Copia de seguridad*\n" + Esc(resultado), hilo);
                return;
            }
            var propuesta = ProponerAccion(s, resto);
            if (propuesta != null) { await PublicarPropuestaAsync(canal, hilo, propuesta); return; }

            await PublicarAsync(canal, Ejecutar(sub, resto, completo, libre: true), hilo);
        }
        catch (Exception ex)
        {
            try { await PublicarAsync(canal, "No pude hacerlo: " + Esc(ex.Message), hilo); } catch { }
        }
    }

    private static Propuesta? ProponerAccion(string s, string resto) => s switch
    {
        "ingreso" or "entrada" => ProponerIngreso(resto),
        "ajustar" or "ajuste" => ProponerAjuste(resto),
        "precio" => ProponerPrecio(resto, varios: false),
        "precios" => ProponerPrecio(resto, varios: true),
        "baja" or "desactivar" => ProponerEstado(resto, reactivar: false),
        "reactivar" or "activar" => ProponerEstado(resto, reactivar: true),
        "gasto" => ProponerMovimiento("GASTO", resto),
        "efectivo" => ProponerMovimiento("INGRESO_EFECTIVO", resto),
        "transferencia" => ProponerMovimiento("INGRESO_TRANSFERENCIA", resto),
        "saldar" => ProponerSaldar(resto),
        "alta" or "nuevo" => ProponerAlta(resto),
        "anular" => ProponerAnular(resto),
        "combo" => ProponerCombo(resto),
        "vendedor" => ProponerVendedor(resto),
        _ => null
    };

    // ---------- Ayudas para leer lo que se escribe ----------

    /// Acepta "1500", "1.500", "1.500,50", "1500,5" y "$1500". Con dinero = false, la coma o el punto son decimales.
    private static bool TryNumero(string texto, bool dinero, out decimal valor)
    {
        valor = 0;
        string s = texto.Trim().Replace("$", "").Replace(" ", "");
        if (s == "") return false;
        if (dinero)
        {
            if (s.Contains(',') && s.Contains('.')) s = s.Replace(".", "").Replace(",", ".");
            else if (s.Contains(',')) s = s.Replace(",", ".");
            else if (s.Count(c => c == '.') > 1) s = s.Replace(".", "");
            else if (s.Contains('.') && s.IndexOf('.') > 0 && s.Length - s.LastIndexOf('.') - 1 == 3) s = s.Replace(".", "");
        }
        else s = s.Replace(',', '.');
        return decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                                CultureInfo.InvariantCulture, out valor);
    }

    /// Cantidad con medida opcional: "10", "1.5", "500g", "2kg". Siempre devuelve unidades o kilos.
    private static bool TryCantidad(string token, bool unidad, bool permitirCero, out decimal valor, out string error)
    {
        valor = 0; error = "";
        string t = token.Trim().ToLowerInvariant();
        decimal divisor = 1;
        if (t.EndsWith("kg")) t = t[..^2];
        else if (t.EndsWith("gr")) { t = t[..^2]; divisor = 1000; }
        else if (t.EndsWith('g')) { t = t[..^1]; divisor = 1000; }
        else if (t.EndsWith('u')) t = t[..^1];
        if (!TryNumero(t, false, out valor)) { error = $"No entendí la cantidad «{Esc(token)}»."; return false; }
        valor /= divisor;
        if (valor < 0 || (valor == 0 && !permitirCero)) { error = "La cantidad tiene que ser mayor a cero."; return false; }
        if (unidad && valor % 1 != 0) { error = "Ese producto se cuenta por unidad: la cantidad tiene que ser un número entero."; return false; }
        return true;
    }

    /// Separa "yerba mate 10" en ("yerba mate", "10").
    private static bool UltimoToken(string texto, out string inicio, out string ultimo)
    {
        texto = texto.Trim();
        int i = texto.LastIndexOf(' ');
        inicio = i < 0 ? "" : texto[..i].Trim();
        ultimo = i < 0 ? texto : texto[(i + 1)..];
        return ultimo != "";
    }

    private static string PrimerToken(string texto, out string resto)
    {
        texto = texto.Trim();
        int i = texto.IndexOf(' ');
        resto = i < 0 ? "" : texto[(i + 1)..].Trim();
        return i < 0 ? texto : texto[..i];
    }

    private static string Num(decimal x, bool unidad) => unidad ? x.ToString("0", Cultura) : x.ToString("0.###", Cultura);

    // ---------- Búsqueda de productos ----------

    private sealed record Prod(int Id, string Nombre, string Tipo, decimal Precio, decimal Stock, bool Exacto, string Codigo)
    {
        public bool Unidad => Tipo == "UNIDAD";
        public string Medida => Unidad ? "u" : "kg";
    }

    private static List<Prod> BuscarProd(string texto, bool activos, int limite)
    {
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(@"
            SELECT id, nombre, tipo, precio, stock, coalesce(codigo_barras = @t, false), coalesce(codigo_barras, '')
            FROM producto
            WHERE activo = @a AND (codigo_barras = @t OR strpos(lower(nombre), lower(@t)) > 0)
            ORDER BY coalesce(codigo_barras = @t, false) DESC, (lower(nombre) = lower(@t)) DESC, nombre
            LIMIT @l", conexion);
        cmd.Parameters.AddWithValue("t", texto);
        cmd.Parameters.AddWithValue("a", activos);
        cmd.Parameters.AddWithValue("l", limite);
        var lista = new List<Prod>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            lista.Add(new Prod(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetDecimal(4), r.GetBoolean(5), r.GetString(6)));
        return lista;
    }

    /// Un solo producto (por nombre o código de barras). Si hay dudas, devuelve null y explica qué falta.
    private static Prod? UnProducto(string texto, bool activos, out string error)
    {
        error = "";
        texto = texto.Trim();
        if (texto == "") { error = "Falta indicar el producto."; return null; }
        var lista = BuscarProd(texto, activos, 9);
        if (lista.Count == 0)
        { error = $"No encontré {(activos ? "" : "dados de baja ")}productos con «{Esc(texto)}»."; return null; }
        if (lista.Count == 1) return lista[0];
        if (lista[0].Exacto) return lista[0];
        var iguales = lista.Where(p => p.Nombre.Equals(texto, StringComparison.OrdinalIgnoreCase)).ToList();
        if (iguales.Count == 1) return iguales[0];
        error = $"Encontré varios con «{Esc(texto)}»:\n" + string.Join("\n", lista.Take(8).Select(p => $"• {Esc(p.Nombre)}")) +
                (lista.Count > 8 ? "\n• …" : "") + "\nEscribí un nombre más específico o el código de barras.";
        return null;
    }

    // ---------- Stock ----------

    private static Propuesta ProponerIngreso(string resto)
    {
        const string uso = "Usá: `ingreso yerba 10` (el producto y cuánto entra). Para kilos: `ingreso queso 2.5`.";
        if (!UltimoToken(resto, out string texto, out string cantidadTexto) || texto == "") return Solo(uso);
        var prod = UnProducto(texto, true, out string error);
        if (prod == null) return Solo(error);
        if (!TryCantidad(cantidadTexto, prod.Unidad, false, out decimal cantidad, out error)) return Solo(error + "\n" + uso);

        var p = new Pendiente
        {
            TituloModal = "Ingreso de stock",
            Resumen = $"*Ingreso de stock* · {Esc(prod.Nombre)}\nHay {Num(prod.Stock, prod.Unidad)} {prod.Medida} → quedarían *{Num(prod.Stock + cantidad, prod.Unidad)} {prod.Medida}* (+{Num(cantidad, prod.Unidad)})"
        };
        p.Ejecutar = c =>
        {
            using (var cmd = new NpgsqlCommand("UPDATE producto SET stock = stock + @c WHERE id = @p AND activo", c.Con, c.Tx))
            {
                cmd.Parameters.AddWithValue("c", cantidad);
                cmd.Parameters.AddWithValue("p", prod.Id);
                if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("El producto ya no está activo.");
            }
            using (var mov = new NpgsqlCommand(
                "INSERT INTO movimiento_stock (producto_id, tipo, cantidad, vendedor_id) VALUES (@p, 'INGRESO', @c, @v)", c.Con, c.Tx))
            {
                mov.Parameters.AddWithValue("p", prod.Id);
                mov.Parameters.AddWithValue("c", cantidad);
                mov.Parameters.AddWithValue("v", c.DuenoId);
                mov.ExecuteNonQuery();
            }
            Slack.Aviso(c.Con, c.Tx, "productos",
                $"*Ingreso de stock* · {prod.Nombre} · +{Num(cantidad, prod.Unidad)} {prod.Medida} · {c.DuenoNombre}{Origen}", "#26a69a");
            return $"*Ingreso de stock* · {Esc(prod.Nombre)} · +{Num(cantidad, prod.Unidad)} {prod.Medida}";
        };
        return new Propuesta("", p);
    }

    private static Propuesta ProponerAjuste(string resto)
    {
        const string uso = "Usá: `ajustar yerba 40` (deja el stock en 40), `ajustar yerba +3` (suma 3) o `ajustar yerba -2` (resta 2).";
        if (!UltimoToken(resto, out string texto, out string valorTexto) || texto == "") return Solo(uso);
        var prod = UnProducto(texto, true, out string error);
        if (prod == null) return Solo(error);

        bool relativo = valorTexto.StartsWith('+') || valorTexto.StartsWith('-');
        int signo = valorTexto.StartsWith('-') ? -1 : 1;
        if (!TryCantidad(valorTexto.TrimStart('+', '-'), prod.Unidad, true, out decimal valor, out error)) return Solo(error + "\n" + uso);
        decimal nuevo = relativo ? prod.Stock + signo * valor : valor;
        if (nuevo < 0) return Solo($"El stock no puede quedar negativo: hay {Num(prod.Stock, prod.Unidad)} {prod.Medida}.");
        if (nuevo == prod.Stock) return Solo($"{Esc(prod.Nombre)} ya tiene {Num(prod.Stock, prod.Unidad)} {prod.Medida}.");
        decimal diferencia = nuevo - prod.Stock;

        var p = new Pendiente
        {
            TituloModal = "Ajustar stock",
            Resumen = $"*Ajustar stock* · {Esc(prod.Nombre)}\nHay cargado {Num(prod.Stock, prod.Unidad)} {prod.Medida} → quedaría *{Num(nuevo, prod.Unidad)} {prod.Medida}* ({(diferencia > 0 ? "+" : "")}{Num(diferencia, prod.Unidad)})"
        };
        p.Ejecutar = c =>
        {
            using (var cmd = new NpgsqlCommand("UPDATE producto SET stock = @n WHERE id = @id AND stock = @a", c.Con, c.Tx))
            {
                cmd.Parameters.AddWithValue("n", nuevo);
                cmd.Parameters.AddWithValue("a", prod.Stock);
                cmd.Parameters.AddWithValue("id", prod.Id);
                if (cmd.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException("El stock cambió mientras tanto. Volvé a pedirlo.");
            }
            using (var mov = new NpgsqlCommand(
                "INSERT INTO movimiento_stock (producto_id, tipo, cantidad, vendedor_id) VALUES (@id, 'AJUSTE', @d, @v)", c.Con, c.Tx))
            {
                mov.Parameters.AddWithValue("id", prod.Id);
                mov.Parameters.AddWithValue("d", diferencia);
                mov.Parameters.AddWithValue("v", c.DuenoId);
                mov.ExecuteNonQuery();
            }
            Slack.Aviso(c.Con, c.Tx, "productos",
                $"*Ajuste de stock* · {prod.Nombre} · {Num(prod.Stock, prod.Unidad)} → {Num(nuevo, prod.Unidad)} {prod.Medida} ({(diferencia > 0 ? "+" : "")}{Num(diferencia, prod.Unidad)}){Origen}", "#ffd54f");
            return $"*Stock ajustado* · {Esc(prod.Nombre)} · {Num(prod.Stock, prod.Unidad)} → {Num(nuevo, prod.Unidad)} {prod.Medida}";
        };
        return new Propuesta("", p);
    }

    // ---------- Precios ----------

    private static Propuesta ProponerPrecio(string resto, bool varios)
    {
        const string uso = "Usá: `precio yerba 3500` (precio nuevo) o `precio yerba +10%` (sube 10 %). " +
                           "Para varios productos a la vez: `precios yerba +10%`.";
        if (!UltimoToken(resto, out string texto, out string valorTexto) || texto == "") return Solo(uso);

        bool porcentaje = valorTexto.EndsWith('%');
        if (!TryNumero(valorTexto.TrimEnd('%'), !porcentaje, out decimal valor)) return Solo($"No entendí «{Esc(valorTexto)}».\n" + uso);
        if (porcentaje && (valor == 0 || valor <= -100)) return Solo("El porcentaje tiene que ser distinto de 0 y mayor a -100.");
        if (!porcentaje && valor <= 0) return Solo("El precio tiene que ser mayor a cero.");
        if (varios && !porcentaje) return Solo("Con `precios` usá un porcentaje, por ejemplo `precios yerba +10%`. Para un precio puntual: `precio yerba 3500`.");

        List<Prod> productos;
        if (varios)
        {
            productos = BuscarProd(texto, true, 31);
            if (productos.Count == 0) return Solo($"No encontré productos con «{Esc(texto)}».");
            if (productos.Count > 30) return Solo("Son más de 30 productos. Escribí un texto más específico.");
        }
        else
        {
            var uno = UnProducto(texto, true, out string error);
            if (uno == null) return Solo(error);
            productos = new List<Prod> { uno };
        }

        var cambios = productos.Select(x =>
        {
            decimal nuevo = porcentaje
                ? Math.Round(x.Precio * (1 + valor / 100), 2, MidpointRounding.AwayFromZero)
                : valor;
            return (Prod: x, Nuevo: nuevo);
        }).Where(x => x.Nuevo != x.Prod.Precio).ToList();
        if (cambios.Count == 0) return Solo("Con ese valor ningún precio cambia.");
        if (cambios.Any(x => x.Nuevo <= 0)) return Solo("Algún precio quedaría en cero o negativo. Revisá el valor.");

        string lista = string.Join("\n", cambios.Take(15).Select(x => $"• {Esc(x.Prod.Nombre)}: {Dinero(x.Prod.Precio)} → *{Dinero(x.Nuevo)}*"));
        if (cambios.Count > 15) lista += $"\n… y {cambios.Count - 15} más";
        var p = new Pendiente
        {
            TituloModal = cambios.Count == 1 ? "Cambiar precio" : "Cambiar precios",
            Resumen = (cambios.Count == 1 ? "*Cambio de precio*" : $"*Cambio de precios* · {cambios.Count} productos" + (porcentaje ? $" ({valor:+0.##;-0.##} %)" : "")) + "\n" + lista
        };
        p.Ejecutar = c =>
        {
            foreach (var (prod, nuevo) in cambios)
            {
                using (var cmd = new NpgsqlCommand("UPDATE producto SET precio = @n WHERE id = @id AND precio = @a", c.Con, c.Tx))
                {
                    cmd.Parameters.AddWithValue("n", nuevo);
                    cmd.Parameters.AddWithValue("id", prod.Id);
                    cmd.Parameters.AddWithValue("a", prod.Precio);
                    if (cmd.ExecuteNonQuery() != 1)
                        throw new InvalidOperationException($"El precio de {prod.Nombre} cambió mientras tanto. Volvé a pedirlo.");
                }
                using var historial = new NpgsqlCommand(
                    "INSERT INTO historial_precio (producto_id, precio_anterior, precio_nuevo, vendedor_id) VALUES (@id, @a, @n, @v)", c.Con, c.Tx);
                historial.Parameters.AddWithValue("id", prod.Id);
                historial.Parameters.AddWithValue("a", prod.Precio);
                historial.Parameters.AddWithValue("n", nuevo);
                historial.Parameters.AddWithValue("v", c.DuenoId);
                historial.ExecuteNonQuery();
            }
            if (cambios.Count == 1)
            {
                var (prod, nuevo) = cambios[0];
                Slack.Aviso(c.Con, c.Tx, "productos",
                    $"*Cambio de precio* · {prod.Nombre} · {Dinero(prod.Precio)} → {Dinero(nuevo)} ({(nuevo - prod.Precio) / prod.Precio * 100:+0.#;-0.#} %) · {c.DuenoNombre}{Origen}", "#ffa726");
                return $"*Precio cambiado* · {Esc(prod.Nombre)} · {Dinero(prod.Precio)} → {Dinero(nuevo)}";
            }
            Slack.Aviso(c.Con, c.Tx, "productos",
                $"*Cambio de precios* · {cambios.Count} productos ({valor:+0.##;-0.##} %) · {c.DuenoNombre}{Origen}", "#ffa726",
                string.Join("\n", cambios.Select(x => $"{x.Prod.Nombre}: {Dinero(x.Prod.Precio)} → {Dinero(x.Nuevo)}")));
            return $"*Precios cambiados* · {cambios.Count} productos ({valor:+0.##;-0.##} %)";
        };
        return new Propuesta("", p);
    }

    // ---------- Baja y reactivación de productos ----------

    private static Propuesta ProponerEstado(string resto, bool reactivar)
    {
        if (resto.Trim() == "") return Solo(reactivar ? "Usá: `reactivar yerba`." : "Usá: `baja yerba`.");
        var prod = UnProducto(resto, !reactivar, out string error);
        if (prod == null) return Solo(error);

        var p = new Pendiente
        {
            TituloModal = reactivar ? "Reactivar producto" : "Dar de baja",
            Resumen = reactivar
                ? $"*Reactivar* · {Esc(prod.Nombre)}\nVuelve a aparecer en las ventas."
                : $"*Dar de baja* · {Esc(prod.Nombre)}\nDeja de aparecer en las ventas (se puede reactivar)."
        };
        p.Ejecutar = c =>
        {
            using var cmd = new NpgsqlCommand("UPDATE producto SET activo = @a WHERE id = @id AND activo = @antes", c.Con, c.Tx);
            cmd.Parameters.AddWithValue("a", reactivar);
            cmd.Parameters.AddWithValue("antes", !reactivar);
            cmd.Parameters.AddWithValue("id", prod.Id);
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("El producto ya había cambiado.");
            Slack.Aviso(c.Con, c.Tx, "productos",
                $"*Producto {(reactivar ? "reactivado" : "dado de baja")}* · {prod.Nombre}{Origen}", reactivar ? "#66bb6a" : "#ef5350");
            return $"*Producto {(reactivar ? "reactivado" : "dado de baja")}* · {Esc(prod.Nombre)}";
        };
        return new Propuesta("", p);
    }

    // ---------- Ingresos y gastos de caja ----------

    private static int? SesionDeCaja(NpgsqlConnection conexion, NpgsqlTransaction? transaccion = null)
    {
        using var cmd = new NpgsqlCommand("SELECT id FROM sesion_caja WHERE numero_caja = @n AND cierre IS NULL", conexion, transaccion);
        cmd.Parameters.AddWithValue("n", Ajustes.NumeroCaja);
        return cmd.ExecuteScalar() is int id ? id : null;
    }

    private static Propuesta ProponerMovimiento(string tipo, string resto)
    {
        string palabra = tipo == "GASTO" ? "gasto" : tipo == "INGRESO_EFECTIVO" ? "efectivo" : "transferencia";
        string uso = tipo == "GASTO"
            ? "Usá: `gasto 5000 hielo` (el monto y en qué se gastó)."
            : $"Usá: `{palabra} 3000 motivo` (el monto y, si querés, el motivo).";
        string primero = PrimerToken(resto, out string concepto);
        if (!TryNumero(primero, true, out decimal monto) || monto <= 0) return Solo(uso);
        if (tipo == "GASTO" && concepto == "") return Solo("Falta decir en qué se gastó.\n" + uso);

        using (var conexion = BaseDatos.Abrir())
            if (SesionDeCaja(conexion) == null) return Solo("La caja está cerrada: no se pueden registrar ingresos ni gastos.");

        string nombre = MovimientosCaja.Nombre(tipo);
        var p = new Pendiente
        {
            TituloModal = Cortar(nombre, 24),
            Resumen = $"*{nombre}* · {Dinero(monto)}" + (concepto == "" ? "" : $"\n{Esc(concepto)}")
        };
        p.Ejecutar = c =>
        {
            int sesion = SesionDeCaja(c.Con, c.Tx) ?? throw new InvalidOperationException("La caja está cerrada.");
            using var cmd = new NpgsqlCommand(@"
                INSERT INTO movimiento_caja (sesion_caja_id, tipo, monto, concepto, vendedor_id)
                VALUES (@s, @t, @m, @c, @v)", c.Con, c.Tx);
            cmd.Parameters.AddWithValue("s", sesion);
            cmd.Parameters.AddWithValue("t", tipo);
            cmd.Parameters.AddWithValue("m", monto);
            cmd.Parameters.AddWithValue("c", concepto);
            cmd.Parameters.AddWithValue("v", c.DuenoId);
            cmd.ExecuteNonQuery();
            Slack.Aviso(c.Con, c.Tx, "caja",
                $"*{nombre}* · {Dinero(monto)}{(concepto == "" ? "" : " · " + concepto)} · registró {c.DuenoNombre}{Origen}",
                tipo == "GASTO" ? "#ff7043" : "#29b6f6");
            return $"*{nombre}* registrado · {Dinero(monto)}{(concepto == "" ? "" : " · " + Esc(concepto))}";
        };
        return new Propuesta("", p);
    }

    // ---------- Cuentas corrientes ----------

    private static Propuesta ProponerSaldar(string resto)
    {
        if (resto.Trim() == "") return Solo("Usá: `saldar juan` (el nombre del vendedor). Con `cuentas` ves quién debe.");
        var encontradas = new List<(int Id, string Nombre, long Items, decimal Total)>();
        using (var conexion = BaseDatos.Abrir())
        using (var cmd = new NpgsqlCommand(@"
            SELECT c.id, v.nombre,
                   count(i.id) FILTER (WHERE i.estado = 'PENDIENTE'),
                   coalesce(sum(i.total) FILTER (WHERE i.estado = 'PENDIENTE'), 0)
            FROM cuenta_corriente c JOIN vendedor v ON v.id = c.vendedor_id
            LEFT JOIN cuenta_item i ON i.cuenta_id = c.id
            WHERE strpos(lower(v.nombre), lower(@t)) > 0
            GROUP BY c.id, v.nombre ORDER BY v.nombre", conexion))
        {
            cmd.Parameters.AddWithValue("t", resto.Trim());
            using var r = cmd.ExecuteReader();
            while (r.Read()) encontradas.Add((r.GetInt32(0), r.GetString(1), r.GetInt64(2), r.GetDecimal(3)));
        }
        if (encontradas.Count == 0) return Solo($"No encontré una cuenta corriente de «{Esc(resto.Trim())}».");
        var exacta = encontradas.Where(x => x.Nombre.Equals(resto.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (encontradas.Count > 1 && exacta.Count == 1) encontradas = exacta;
        if (encontradas.Count > 1)
            return Solo("Encontré varias cuentas:\n" + string.Join("\n", encontradas.Select(x => $"• {Esc(x.Nombre)}")) + "\nEscribí el nombre completo.");
        var cuenta = encontradas[0];
        if (cuenta.Items == 0) return Solo($"La cuenta de {Esc(cuenta.Nombre)} no tiene nada pendiente.");

        var p = new Pendiente
        {
            TituloModal = "Saldar cuenta",
            Resumen = $"*Saldar la cuenta de {Esc(cuenta.Nombre)}*\n{cuenta.Items} producto(s) · *{Dinero(cuenta.Total)}*\nQuedan marcados como pagados y la cuenta vuelve a cero."
        };
        p.Ejecutar = c =>
        {
            using (var cmd = new NpgsqlCommand(
                "SELECT count(*), coalesce(sum(total), 0) FROM cuenta_item WHERE cuenta_id = @c AND estado = 'PENDIENTE'", c.Con, c.Tx))
            {
                cmd.Parameters.AddWithValue("c", cuenta.Id);
                using var r = cmd.ExecuteReader();
                r.Read();
                if (r.GetInt64(0) != cuenta.Items || r.GetDecimal(1) != cuenta.Total)
                    throw new InvalidOperationException("La cuenta cambió mientras tanto. Volvé a pedirlo.");
            }
            using (var cmd = new NpgsqlCommand(
                "UPDATE cuenta_item SET estado = 'SALDADO' WHERE cuenta_id = @c AND estado = 'PENDIENTE'", c.Con, c.Tx))
            {
                cmd.Parameters.AddWithValue("c", cuenta.Id);
                cmd.ExecuteNonQuery();
            }
            Slack.Aviso(c.Con, c.Tx, "caja",
                $"*Cuenta corriente saldada* · {cuenta.Nombre} · {cuenta.Items} productos · {Dinero(cuenta.Total)}{Origen}", "#66bb6a");
            return $"*Cuenta saldada* · {Esc(cuenta.Nombre)} · {Dinero(cuenta.Total)}";
        };
        return new Propuesta("", p);
    }

    // ---------- Producto nuevo ----------

    private sealed record DatosProducto(string Codigo, string Nombre, string Tipo, decimal Precio, decimal Stock,
                                        decimal Minimo, decimal Objetivo, int? ProveedorId);

    private static DatosProducto LeerProducto(Dictionary<string, string> v, bool hayProveedores)
    {
        string Valor(string id) => v.TryGetValue(id, out var x) ? x.Trim() : "";
        decimal Numero(string id, string etiqueta, bool obligatorio, decimal porDefecto)
        {
            string t = Valor(id);
            if (t == "") { if (obligatorio) throw new ErrorDeCampo(id, $"Completá {etiqueta}."); return porDefecto; }
            if (!TryNumero(t, id == "precio", out decimal n) || n < 0) throw new ErrorDeCampo(id, $"{etiqueta}: escribí un número válido.");
            return n;
        }
        string nombre = Valor("nombre");
        if (nombre == "") throw new ErrorDeCampo("nombre", "Completá el nombre.");
        string tipo = Valor("tipo");
        if (tipo != "UNIDAD" && tipo != "FRACCIONABLE") throw new ErrorDeCampo("tipo", "Elegí cómo se vende.");
        decimal precio = Numero("precio", "el precio", true, 0);
        if (precio <= 0) throw new ErrorDeCampo("precio", "El precio tiene que ser mayor a cero.");
        decimal stock = Numero("stock", "el stock", false, 0);
        decimal minimo = Numero("minimo", "el mínimo", false, 0);
        decimal objetivo = Valor("objetivo") == "" ? minimo : Numero("objetivo", "el objetivo", false, minimo);
        if (objetivo < minimo) throw new ErrorDeCampo("objetivo", "El stock objetivo no puede ser menor al mínimo.");
        if (tipo == "UNIDAD")
        {
            if (stock % 1 != 0) throw new ErrorDeCampo("stock", "Los productos por unidad llevan stock entero.");
            if (minimo % 1 != 0) throw new ErrorDeCampo("minimo", "Los productos por unidad llevan stock entero.");
            if (objetivo % 1 != 0) throw new ErrorDeCampo("objetivo", "Los productos por unidad llevan stock entero.");
        }
        int? proveedor = null;
        if (hayProveedores)
        {
            if (!int.TryParse(Valor("proveedor"), out int idProveedor)) throw new ErrorDeCampo("proveedor", "Elegí el proveedor.");
            proveedor = idProveedor;
        }
        return new DatosProducto(Valor("codigo"), nombre, tipo, precio, stock, minimo, objetivo, proveedor);
    }

    private static Propuesta ProponerAlta(string resto)
    {
        var proveedores = new List<(string Texto, string Valor)>();
        using (var conexion = BaseDatos.Abrir())
        using (var cmd = new NpgsqlCommand("SELECT id, nombre FROM proveedor WHERE activo ORDER BY nombre LIMIT 100", conexion))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) proveedores.Add((r.GetString(1), r.GetInt32(0).ToString()));
        bool hayProveedores = proveedores.Count > 0;

        var p = new Pendiente
        {
            TituloModal = "Producto nuevo",
            TextoBoton = "Abrir formulario",
            Resumen = "*Producto nuevo*\nTocá el botón para completar los datos. Al final se pide el PIN del dueño."
        };
        p.Campos.Add(new Campo("nombre", "Nombre", Inicial: resto == "" ? null : resto));
        p.Campos.Add(new Campo("tipo", "Cómo se vende", "opcion", Inicial: "UNIDAD",
            Opciones: new[] { ("Por unidad", "UNIDAD"), ("Por peso (kilos)", "FRACCIONABLE") }));
        p.Campos.Add(new Campo("precio", "Precio de venta (por unidad o por kilo)"));
        p.Campos.Add(new Campo("stock", "Stock inicial", Opcional: true, Ayuda: "Si lo dejás vacío queda en 0."));
        p.Campos.Add(new Campo("minimo", "Stock mínimo", Opcional: true, Ayuda: "Por debajo de esto aparece como stock bajo."));
        p.Campos.Add(new Campo("objetivo", "Stock objetivo", Opcional: true, Ayuda: "Hasta cuánto se repone. Si lo dejás vacío es igual al mínimo."));
        p.Campos.Add(new Campo("codigo", "Código de barras", Opcional: true));
        if (hayProveedores) p.Campos.Add(new Campo("proveedor", "Proveedor", "opcion", Opciones: proveedores.ToArray()));

        p.Validar = valores => LeerProducto(valores, hayProveedores);
        p.Ejecutar = c =>
        {
            var d = LeerProducto(c.Valores, hayProveedores);
            string proveedorNombre = "";
            if (d.ProveedorId != null)
                proveedorNombre = proveedores.FirstOrDefault(x => x.Valor == d.ProveedorId.ToString()).Texto ?? "";
            try
            {
                int id;
                using (var cmd = new NpgsqlCommand(@"
                    INSERT INTO producto (codigo_barras, nombre, tipo, precio, stock, stock_minimo, stock_objetivo, proveedor_id)
                    VALUES (@codigo, @nombre, @tipo, @precio, @stock, @minimo, @objetivo, @proveedor)
                    RETURNING id", c.Con, c.Tx))
                {
                    cmd.Parameters.AddWithValue("codigo", d.Codigo == "" ? (object)DBNull.Value : d.Codigo);
                    cmd.Parameters.AddWithValue("nombre", d.Nombre);
                    cmd.Parameters.AddWithValue("tipo", d.Tipo);
                    cmd.Parameters.AddWithValue("precio", d.Precio);
                    cmd.Parameters.AddWithValue("stock", d.Stock);
                    cmd.Parameters.AddWithValue("minimo", d.Minimo);
                    cmd.Parameters.AddWithValue("objetivo", d.Objetivo);
                    cmd.Parameters.AddWithValue("proveedor", (object?)d.ProveedorId ?? DBNull.Value);
                    id = (int)cmd.ExecuteScalar()!;
                }
                if (d.Stock > 0)
                {
                    using var mov = new NpgsqlCommand(
                        "INSERT INTO movimiento_stock (producto_id, tipo, cantidad, vendedor_id) VALUES (@id, 'INGRESO', @c, @v)", c.Con, c.Tx);
                    mov.Parameters.AddWithValue("id", id);
                    mov.Parameters.AddWithValue("c", d.Stock);
                    mov.Parameters.AddWithValue("v", c.DuenoId);
                    mov.ExecuteNonQuery();
                }
            }
            catch (PostgresException ex) when (ex.SqlState == "23505")
            {
                throw new ErrorDeCampo("codigo", "Ya hay un producto con ese código de barras o con ese nombre.");
            }
            string medida = d.Tipo == "UNIDAD" ? "u" : "kg";
            Slack.Aviso(c.Con, c.Tx, "productos",
                $"*Producto nuevo* · {d.Nombre} · {Dinero(d.Precio)} · stock {Num(d.Stock, d.Tipo == "UNIDAD")} {medida} · registró {c.DuenoNombre}{Origen}" +
                (proveedorNombre == "" ? "" : " · proveedor " + proveedorNombre),
                "#42a5f5", $"Código: {(d.Codigo == "" ? "(sin código)" : d.Codigo)}");
            return $"*Producto nuevo* · {Esc(d.Nombre)} · {Dinero(d.Precio)} · stock {Num(d.Stock, d.Tipo == "UNIDAD")} {medida}";
        };
        return new Propuesta("", p);
    }

    // ---------- Anular una venta ----------

    private static Propuesta ProponerAnular(string resto)
    {
        const string uso = "Usá: `anular 123` (el número de la venta).";
        if (!int.TryParse(resto.Trim().TrimStart('#'), out int numero)) return Solo(uso);

        string estado, medio, vendedor, facturacion; decimal total; DateTime fecha; bool tieneFactura;
        var detalle = new List<string>();
        using (var conexion = BaseDatos.Abrir())
        {
            using (var cmd = new NpgsqlCommand(@"
                SELECT v.estado, v.medio_pago, d.nombre, v.total, v.fecha, coalesce(v.facturacion, ''), v.numero_factura IS NOT NULL
                FROM venta v JOIN vendedor d ON d.id = v.vendedor_id WHERE v.id = @id", conexion))
            {
                cmd.Parameters.AddWithValue("id", numero);
                using var r = cmd.ExecuteReader();
                if (!r.Read()) return Solo($"No existe la venta N.º {numero}.");
                estado = r.GetString(0); medio = r.GetString(1) == "EFECTIVO" ? "Efectivo" : "Digital"; vendedor = r.GetString(2);
                total = r.GetDecimal(3); fecha = r.GetDateTime(4).ToLocalTime(); facturacion = r.GetString(5); tieneFactura = r.GetBoolean(6);
            }
            using (var cmd = new NpgsqlCommand(@"
                SELECT p.nombre, p.tipo, d.cantidad, d.subtotal
                FROM detalle_venta d JOIN producto p ON p.id = d.producto_id WHERE d.venta_id = @id ORDER BY d.id LIMIT 15", conexion))
            {
                cmd.Parameters.AddWithValue("id", numero);
                using var r = cmd.ExecuteReader();
                while (r.Read()) detalle.Add($"• {Esc(r.GetString(0))} × {Cantidad(r.GetString(1), r.GetDecimal(2))} · {Dinero(r.GetDecimal(3))}");
            }
        }
        if (estado != "CONFIRMADA") return Solo($"La venta N.º {numero} no se puede anular: está {estado.ToLowerInvariant()}.");
        if (tieneFactura || facturacion == "SISTEMA")
            return Solo($"La venta N.º {numero} tiene ticket fiscal o factura. Anulala desde el programa: hay que emitir la nota de crédito en ARCA.");

        var p = new Pendiente
        {
            TituloModal = "Anular venta",
            Resumen = $"*Anular la venta N.º {numero}*\n{Dinero(total)} · {medio} · vendió {Esc(vendedor)} · {fecha:dd/MM HH:mm}\n" +
                      string.Join("\n", detalle) + "\nSe devuelve el stock."
        };
        p.Campos.Add(new Campo("motivo", "Motivo de la anulación", "largo"));
        p.Validar = v => { if (!v.TryGetValue("motivo", out var m) || m.Trim() == "") throw new ErrorDeCampo("motivo", "El motivo es obligatorio."); };
        p.Ejecutar = c =>
        {
            string motivo = c.Valor("motivo");
            using (var cmd = new NpgsqlCommand(@"
                UPDATE venta SET estado = 'ANULADA', anulada_por = @quien, motivo_anulacion = @motivo, fecha_anulacion = now()
                WHERE id = @id AND estado = 'CONFIRMADA'", c.Con, c.Tx))
            {
                cmd.Parameters.AddWithValue("quien", c.DuenoId);
                cmd.Parameters.AddWithValue("motivo", motivo);
                cmd.Parameters.AddWithValue("id", numero);
                if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("La venta ya había cambiado.");
            }
            using (var cmd = new NpgsqlCommand(@"
                UPDATE producto p SET stock = p.stock + d.cantidad
                FROM (SELECT producto_id, sum(cantidad) AS cantidad FROM detalle_venta WHERE venta_id = @id GROUP BY producto_id) d
                WHERE p.id = d.producto_id;
                INSERT INTO movimiento_stock (producto_id, venta_id, tipo, cantidad, vendedor_id)
                SELECT producto_id, venta_id, 'ANULACION', cantidad, @quien FROM detalle_venta WHERE venta_id = @id", c.Con, c.Tx))
            {
                cmd.Parameters.AddWithValue("id", numero);
                cmd.Parameters.AddWithValue("quien", c.DuenoId);
                cmd.ExecuteNonQuery();
            }
            Slack.Aviso(c.Con, c.Tx, "anulaciones",
                $"*Venta N.º {numero} ANULADA* · {Dinero(total)} · {medio} · vendió {vendedor} · anuló {c.DuenoNombre}{Origen}", "#ef5350", $"Motivo: {motivo}");
            return $"*Venta N.º {numero} anulada* · {Dinero(total)} · stock devuelto";
        };
        return new Propuesta("", p);
    }

    // ---------- Combos ----------

    private sealed record DatosCombo(string Nombre, decimal Precio, decimal? Porcentaje, List<(Prod Producto, decimal Cantidad)> Items);

    private static DatosCombo LeerCombo(Dictionary<string, string> v)
    {
        string Valor(string id) => v.TryGetValue(id, out var x) ? x.Trim() : "";
        string nombre = Valor("nombre");
        if (nombre == "") throw new ErrorDeCampo("nombre", "Completá el nombre del combo.");

        var items = new List<(Prod Producto, decimal Cantidad)>();
        int linea = 0;
        foreach (var texto in Valor("productos").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            linea++;
            string cantidadTexto = PrimerToken(texto, out string nombreProducto);
            if (nombreProducto.StartsWith('x') || nombreProducto.StartsWith('×')) nombreProducto = nombreProducto[1..].Trim();
            var prod = UnProducto(nombreProducto, true, out string error);
            if (prod == null) throw new ErrorDeCampo("productos", $"Línea {linea}: " + error.Replace("*", ""));
            if (!TryCantidad(cantidadTexto, prod.Unidad, false, out decimal cantidad, out string errorCantidad))
                throw new ErrorDeCampo("productos", $"Línea {linea}: " + errorCantidad);
            int i = items.FindIndex(x => x.Producto.Id == prod.Id);
            if (i >= 0) items[i] = (prod, items[i].Cantidad + cantidad); else items.Add((prod, cantidad));
        }
        if (items.Count == 0) throw new ErrorDeCampo("productos", "Agregá al menos un producto. Una línea por producto, por ejemplo: 2 yerba");

        decimal normal = items.Sum(x => Math.Round(x.Producto.Precio * x.Cantidad, 2));
        string tipo = Valor("tipo");
        if (!TryNumero(Valor("valor"), tipo == "FIJO", out decimal valor)) throw new ErrorDeCampo("valor", "Escribí un número.");
        if (tipo == "PORCENTAJE")
        {
            if (valor <= 0 || valor >= 100) throw new ErrorDeCampo("valor", "El porcentaje debe ser mayor a 0 y menor a 100.");
            decimal precio = Math.Round(normal * (1 - valor / 100m), 2, MidpointRounding.AwayFromZero);
            if (precio <= 0) throw new ErrorDeCampo("valor", "Con ese porcentaje el combo quedaría gratis.");
            return new DatosCombo(nombre, precio, valor, items);
        }
        if (tipo != "FIJO") throw new ErrorDeCampo("tipo", "Elegí cómo se calcula el precio.");
        if (valor <= 0 || valor >= normal)
            throw new ErrorDeCampo("valor", $"El precio del combo debe ser mayor a cero y menor al precio normal ({Dinero(normal)}).");
        return new DatosCombo(nombre, valor, null, items);
    }

    private static Propuesta ProponerCombo(string resto)
    {
        string primero = PrimerToken(resto, out string nombreCombo);
        string s = SinTildes(primero);
        if (s is "baja" or "desactivar" or "activar" or "reactivar") return ProponerEstadoCombo(nombreCombo, s is "activar" or "reactivar");

        var p = new Pendiente
        {
            TituloModal = "Combo nuevo",
            TextoBoton = "Abrir formulario",
            Resumen = "*Combo nuevo*\nTocá el botón para completar los datos. Al final se pide el PIN del dueño.\n_Para activar o desactivar un combo: `combo baja nombre` / `combo activar nombre`._"
        };
        p.Campos.Add(new Campo("nombre", "Nombre del combo", Inicial: resto == "" ? null : resto));
        p.Campos.Add(new Campo("tipo", "Cómo se calcula el precio", "opcion", Inicial: "FIJO",
            Opciones: new[] { ("Precio fijo", "FIJO"), ("Porcentaje de descuento", "PORCENTAJE") }));
        p.Campos.Add(new Campo("valor", "Precio del combo o porcentaje", Ayuda: "Con precio fijo: el precio (tiene que ser menor al normal). Con porcentaje: por ejemplo 10."));
        p.Campos.Add(new Campo("productos", "Productos (uno por línea)", "largo",
            Ayuda: "Cantidad y producto. Ejemplos: 2 yerba · 500g queso · 1 7790070123456"));
        p.Validar = valores => LeerCombo(valores);
        p.Ejecutar = c =>
        {
            var d = LeerCombo(c.Valores);
            int comboId;
            try
            {
                using var cmd = new NpgsqlCommand("INSERT INTO combo (nombre, precio, porcentaje) VALUES (@n, @p, @pc) RETURNING id", c.Con, c.Tx);
                cmd.Parameters.AddWithValue("n", d.Nombre);
                cmd.Parameters.AddWithValue("p", d.Precio);
                cmd.Parameters.Add("pc", NpgsqlDbType.Numeric).Value = (object?)d.Porcentaje ?? DBNull.Value;
                comboId = (int)cmd.ExecuteScalar()!;
            }
            catch (PostgresException ex) when (ex.SqlState == "23505")
            {
                throw new ErrorDeCampo("nombre", "Ya existe un combo con ese nombre.");
            }
            foreach (var (producto, cantidad) in d.Items)
            {
                using var item = new NpgsqlCommand("INSERT INTO combo_item (combo_id, producto_id, cantidad) VALUES (@c, @p, @q)", c.Con, c.Tx);
                item.Parameters.AddWithValue("c", comboId);
                item.Parameters.AddWithValue("p", producto.Id);
                item.Parameters.AddWithValue("q", cantidad);
                item.ExecuteNonQuery();
            }
            string cuanto = d.Porcentaje is decimal pct ? $"{pct:0.##} % de descuento (hoy {Dinero(d.Precio)})" : Dinero(d.Precio);
            Slack.Aviso(c.Con, c.Tx, "sistema", $"*Combo creado* · {d.Nombre} · {cuanto}{Origen}", "#ba68c8");
            return $"*Combo creado* · {Esc(d.Nombre)} · {cuanto}";
        };
        return new Propuesta("", p);
    }

    private static Propuesta ProponerEstadoCombo(string nombre, bool activar)
    {
        if (nombre.Trim() == "") return Solo(activar ? "Usá: `combo activar nombre`." : "Usá: `combo baja nombre`.");
        var encontrados = new List<(int Id, string Nombre)>();
        using (var conexion = BaseDatos.Abrir())
        using (var cmd = new NpgsqlCommand(
            "SELECT id, nombre FROM combo WHERE activo = @a AND strpos(lower(nombre), lower(@t)) > 0 ORDER BY nombre LIMIT 9", conexion))
        {
            cmd.Parameters.AddWithValue("a", !activar);
            cmd.Parameters.AddWithValue("t", nombre.Trim());
            using var r = cmd.ExecuteReader();
            while (r.Read()) encontrados.Add((r.GetInt32(0), r.GetString(1)));
        }
        if (encontrados.Count == 0) return Solo($"No encontré un combo {(activar ? "inactivo" : "activo")} con «{Esc(nombre.Trim())}».");
        var exacto = encontrados.Where(x => x.Nombre.Equals(nombre.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (encontrados.Count > 1 && exacto.Count == 1) encontrados = exacto;
        if (encontrados.Count > 1)
            return Solo("Encontré varios combos:\n" + string.Join("\n", encontrados.Select(x => $"• {Esc(x.Nombre)}")) + "\nEscribí el nombre completo.");
        var combo = encontrados[0];

        var p = new Pendiente
        {
            TituloModal = activar ? "Activar combo" : "Desactivar combo",
            Resumen = $"*{(activar ? "Activar" : "Desactivar")} el combo* · {Esc(combo.Nombre)}"
        };
        p.Ejecutar = c =>
        {
            using var cmd = new NpgsqlCommand("UPDATE combo SET activo = @a WHERE id = @id AND activo = @antes", c.Con, c.Tx);
            cmd.Parameters.AddWithValue("a", activar);
            cmd.Parameters.AddWithValue("antes", !activar);
            cmd.Parameters.AddWithValue("id", combo.Id);
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("El combo ya había cambiado.");
            Slack.Aviso(c.Con, c.Tx, "sistema", $"*Combo {(activar ? "activado" : "desactivado")}* · {combo.Nombre}{Origen}", "#ba68c8");
            return $"*Combo {(activar ? "activado" : "desactivado")}* · {Esc(combo.Nombre)}";
        };
        return new Propuesta("", p);
    }

    // ---------- Vendedores ----------

    private static string CrearHashPin(string pin)
    {
        var sal = RandomNumberGenerator.GetBytes(16);
        return Convert.ToBase64String(sal) + ":" + Convert.ToBase64String(Dialogos.Hash(pin, sal));
    }

    private static void ValidarPinNuevo(Dictionary<string, string> v, string campo)
    {
        string pin = v.TryGetValue(campo, out var x) ? x.Trim() : "";
        if (pin.Length < 4 || pin.Length > 8 || !pin.All(char.IsAsciiDigit))
            throw new ErrorDeCampo(campo, "El PIN debe tener de 4 a 8 números.");
    }

    private static Propuesta ProponerVendedor(string resto)
    {
        const string uso = "Usá: `vendedor alta` (agrega uno), `vendedor baja nombre`, `vendedor activar nombre` o `vendedor pin nombre` (cambia el PIN).";
        string accion = SinTildes(PrimerToken(resto, out string nombre));
        if (accion == "alta" || accion == "nuevo" || accion == "agregar")
        {
            var alta = new Pendiente
            {
                TituloModal = "Vendedor nuevo",
                TextoBoton = "Abrir formulario",
                Resumen = "*Vendedor nuevo*\nTocá el botón para completar los datos. Al final se pide el PIN del dueño."
            };
            alta.Campos.Add(new Campo("nombre", "Nombre", Inicial: nombre == "" ? null : nombre));
            alta.Campos.Add(new Campo("pinvendedor", "PIN del vendedor", Ayuda: "De 4 a 8 números. Es el que va a usar en el mostrador."));
            alta.Validar = v =>
            {
                if (!v.TryGetValue("nombre", out var n) || n.Trim() == "") throw new ErrorDeCampo("nombre", "Completá el nombre.");
                ValidarPinNuevo(v, "pinvendedor");
            };
            alta.Ejecutar = c =>
            {
                string n = c.Valor("nombre");
                try
                {
                    using var cmd = new NpgsqlCommand("INSERT INTO vendedor (nombre, pin_hash) VALUES (@n, @p)", c.Con, c.Tx);
                    cmd.Parameters.AddWithValue("n", n);
                    cmd.Parameters.AddWithValue("p", CrearHashPin(c.Valor("pinvendedor")));
                    cmd.ExecuteNonQuery();
                }
                catch (PostgresException ex) when (ex.SqlState == "23505")
                {
                    throw new ErrorDeCampo("nombre", "Ya hay un vendedor con ese nombre.");
                }
                Slack.Aviso(c.Con, c.Tx, "sistema", $"*Vendedor agregado* · {n}{Origen}", "#ba68c8");
                return $"*Vendedor agregado* · {Esc(n)}";
            };
            return new Propuesta("", alta);
        }
        if (accion is not ("baja" or "desactivar" or "activar" or "reactivar" or "pin")) return Solo(uso);
        if (nombre.Trim() == "") return Solo(uso);

        bool activar = accion is "activar" or "reactivar";
        var encontrados = new List<(int Id, string Nombre, bool Activo)>();
        using (var conexion = BaseDatos.Abrir())
        using (var cmd = new NpgsqlCommand(@"
            SELECT id, nombre, activo FROM vendedor
            WHERE NOT es_dueno AND pin_hash IS DISTINCT FROM 'ELIMINADO' AND strpos(lower(nombre), lower(@t)) > 0
            ORDER BY nombre LIMIT 9", conexion))
        {
            cmd.Parameters.AddWithValue("t", nombre.Trim());
            using var r = cmd.ExecuteReader();
            while (r.Read()) encontrados.Add((r.GetInt32(0), r.GetString(1), r.GetBoolean(2)));
        }
        if (encontrados.Count == 0) return Solo($"No encontré un vendedor con «{Esc(nombre.Trim())}».");
        var exacto = encontrados.Where(x => x.Nombre.Equals(nombre.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (encontrados.Count > 1 && exacto.Count == 1) encontrados = exacto;
        if (encontrados.Count > 1)
            return Solo("Encontré varios vendedores:\n" + string.Join("\n", encontrados.Select(x => $"• {Esc(x.Nombre)}")) + "\nEscribí el nombre completo.");
        var vendedor = encontrados[0];

        if (accion == "pin")
        {
            var cambio = new Pendiente
            {
                TituloModal = "Cambiar PIN",
                TextoBoton = "Abrir formulario",
                Resumen = $"*Cambiar el PIN de {Esc(vendedor.Nombre)}*\nTocá el botón para escribir el PIN nuevo. Al final se pide el PIN del dueño."
            };
            cambio.Campos.Add(new Campo("pinvendedor", "PIN nuevo del vendedor", Ayuda: "De 4 a 8 números."));
            cambio.Validar = v => ValidarPinNuevo(v, "pinvendedor");
            cambio.Ejecutar = c =>
            {
                using var cmd = new NpgsqlCommand("UPDATE vendedor SET pin_hash = @p WHERE id = @id AND NOT es_dueno", c.Con, c.Tx);
                cmd.Parameters.AddWithValue("p", CrearHashPin(c.Valor("pinvendedor")));
                cmd.Parameters.AddWithValue("id", vendedor.Id);
                if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("El vendedor ya había cambiado.");
                Slack.Aviso(c.Con, c.Tx, "sistema", $"*Vendedor modificado* · {vendedor.Nombre} · PIN cambiado{Origen}", "#ba68c8");
                return $"*PIN cambiado* · {Esc(vendedor.Nombre)}";
            };
            return new Propuesta("", cambio);
        }

        if (vendedor.Activo == activar) return Solo($"{Esc(vendedor.Nombre)} ya está {(activar ? "activo" : "inactivo")}.");
        var estado = new Pendiente
        {
            TituloModal = activar ? "Activar vendedor" : "Desactivar vendedor",
            Resumen = $"*{(activar ? "Activar" : "Desactivar")} al vendedor* · {Esc(vendedor.Nombre)}" +
                      (activar ? "" : "\nNo va a poder entrar a la caja hasta que lo actives de nuevo.")
        };
        estado.Ejecutar = c =>
        {
            using var cmd = new NpgsqlCommand("UPDATE vendedor SET activo = @a WHERE id = @id AND activo = @antes AND NOT es_dueno", c.Con, c.Tx);
            cmd.Parameters.AddWithValue("a", activar);
            cmd.Parameters.AddWithValue("antes", !activar);
            cmd.Parameters.AddWithValue("id", vendedor.Id);
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("El vendedor ya había cambiado.");
            Slack.Aviso(c.Con, c.Tx, "sistema", $"*Vendedor {(activar ? "activado" : "desactivado")}* · {vendedor.Nombre}{Origen}", "#ba68c8");
            return $"*Vendedor {(activar ? "activado" : "desactivado")}* · {Esc(vendedor.Nombre)}";
        };
        return new Propuesta("", estado);
    }

    // ---------- Informes en Excel o PDF ----------

    private static async Task EnviarInformeAsync(string canal, string? hilo, string resto)
    {
        const string uso = "Usá: `informe ventas mes`, `informe masvendidos semana`, `informe stock` o `informe reposicion`.\n" +
                           "Se envía en Excel; agregá `pdf` para recibirlo en PDF. El período sirve para ventas y más vendidos: `hoy`, `ayer`, `semana`, `mes` o una fecha.";
        var palabras = resto.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (palabras.Count == 0) { await PublicarAsync(canal, uso, hilo); return; }
        string t = SinTildes(palabras[0]);
        palabras.RemoveAt(0);
        if (t == "mas" && palabras.Count > 0 && SinTildes(palabras[0]) == "vendidos") { t = "masvendidos"; palabras.RemoveAt(0); }
        bool pdf = palabras.RemoveAll(x => SinTildes(x) == "pdf") > 0;
        palabras.RemoveAll(x => SinTildes(x) == "excel");

        string? tipo = t switch
        {
            "ventas" or "venta" => Informes.Ventas,
            "masvendidos" or "mas-vendidos" or "vendidos" => Informes.MasVendidos,
            "stock" or "productos" => Informes.Stock,
            "reposicion" or "reponer" => Informes.Reposicion,
            _ => null
        };
        if (tipo == null) { await PublicarAsync(canal, uso, hilo); return; }

        bool conPeriodo = tipo is Informes.Ventas or Informes.MasVendidos;
        var periodo = conPeriodo ? Periodo(string.Join(" ", palabras), tipo == Informes.Ventas ? "hoy" : "semana") : null;
        if (conPeriodo && periodo == null) { await PublicarAsync(canal, FechaNoEntendida, hilo); return; }
        DateTime desde = periodo?.Desde ?? DateTime.Today, hasta = (periodo?.Hasta ?? DateTime.Today.AddDays(1)).AddDays(-1);
        string textoPeriodo = periodo == null ? "" : $"Período: {desde:dd/MM/yyyy} al {hasta:dd/MM/yyyy}. ";

        var tabla = await Task.Run(() => Informes.Consultar(tipo, desde, hasta));
        if (tabla.Rows.Count == 0) { await PublicarAsync(canal, "No hay datos para ese informe.", hilo); return; }

        string ruta = Path.Combine(Path.GetTempPath(),
            $"{tipo.Replace(' ', '_')}_{DateTime.Now:yyyyMMdd_HHmm}.{(pdf ? "pdf" : "xlsx")}");
        try
        {
            await Task.Run(() => { if (pdf) Informes.GuardarPdf(tabla, textoPeriodo, ruta); else Informes.GuardarExcel(tabla, ruta); });
            await SubirArchivoAsync(canal, hilo, ruta, $"{tipo}", $"*{tipo}* · {textoPeriodo}{Informes.Resumen(tabla)}");
        }
        catch (Exception ex) when (ex.Message.Contains("missing_scope"))
        {
            await PublicarAsync(canal, "Falta el permiso `files:write` en la app de Slack (OAuth & Permissions). Agregalo y reinstalá la app.", hilo);
        }
        finally { try { File.Delete(ruta); } catch { } }
    }

    // Subida de archivos en tres pasos: pedir dirección, subir y publicar en el canal.
    private static async Task SubirArchivoAsync(string canal, string? hilo, string ruta, string titulo, string comentario)
    {
        var bytes = await File.ReadAllBytesAsync(ruta);
        string token = Ajustes.Valor("slack.txt", "token");

        async Task<System.Text.Json.JsonElement> Formulario(string metodo, Dictionary<string, string> datos)
        {
            using var pedido = new HttpRequestMessage(HttpMethod.Post, "https://slack.com/api/" + metodo);
            pedido.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            pedido.Content = new FormUrlEncodedContent(datos);
            using var respuesta = await Http.SendAsync(pedido);
            using var json = System.Text.Json.JsonDocument.Parse(await respuesta.Content.ReadAsStringAsync());
            if (!json.RootElement.GetProperty("ok").GetBoolean())
                throw new InvalidOperationException(json.RootElement.TryGetProperty("error", out var e) ? e.GetString()! : "Slack rechazó el archivo");
            return json.RootElement.Clone();
        }

        var inicio = await Formulario("files.getUploadURLExternal",
            new Dictionary<string, string> { ["filename"] = Path.GetFileName(ruta), ["length"] = bytes.Length.ToString() });
        using (var subida = await Http.PostAsync(inicio.GetProperty("upload_url").GetString(), new ByteArrayContent(bytes)))
            subida.EnsureSuccessStatusCode();

        var datos = new Dictionary<string, string>
        {
            ["files"] = System.Text.Json.JsonSerializer.Serialize(new[] { new { id = inicio.GetProperty("file_id").GetString(), title = titulo } }),
            ["channel_id"] = canal,
            ["initial_comment"] = comentario
        };
        if (hilo != null) datos["thread_ts"] = hilo;
        await Formulario("files.completeUploadExternal", datos);
    }
}
