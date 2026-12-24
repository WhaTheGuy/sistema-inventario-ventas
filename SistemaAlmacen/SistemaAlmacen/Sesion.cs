using Npgsql;

namespace SistemaAlmacen;

/// Vendedor que está usando esta PC. Se identifica con su PIN una sola vez.
internal static class Sesion
{
    public static int? VendedorId { get; private set; }
    public static string Nombre { get; private set; } = "";
    /// True si quien está en la PC es la cuenta especial del dueño (se identificó con el PIN del dueño).
    public static bool EsDueño { get; private set; }
    public static string Quien => Nombre != "" ? Nombre : "sin identificar";
    private static DateTime ultimoUso = DateTime.MinValue;
    private static readonly TimeSpan Vigencia = TimeSpan.FromMinutes(10);   // con la caja cerrada

    public static void Cerrar()
    {
        VendedorId = null;
        Nombre = "";
        EsDueño = false;
    }

    /// Crea la cuenta especial del dueño si no existe (y la columna que la marca). Se puede repetir sin daño.
    public static void Preparar(NpgsqlConnection conexion)
    {
        using var cmd = new NpgsqlCommand(@"
            ALTER TABLE vendedor ADD COLUMN IF NOT EXISTS es_dueno BOOLEAN NOT NULL DEFAULT FALSE;
            INSERT INTO vendedor (nombre, pin_hash, es_dueno)
            SELECT 'Dueño', 'DUENO', TRUE WHERE NOT EXISTS (SELECT 1 FROM vendedor WHERE es_dueno)
            ON CONFLICT DO NOTHING", conexion);
        cmd.ExecuteNonQuery();
    }

    /// Devuelve true si ya hay sesión o si el vendedor se identifica ahora.
    /// Con la caja abierta la sesión dura hasta cerrarla. Con la caja cerrada (por ejemplo, para registrar
    /// productos) dura 10 minutos desde el último uso.
    public static bool Requerir(IWin32Window dueño)
    {
        if (VendedorId != null && (EsDueño || Caja.EstaAbierta() || DateTime.Now - ultimoUso < Vigencia))
        {
            ultimoUso = DateTime.Now;
            return true;
        }
        return Iniciar(dueño);
    }

    /// Elige vendedor y pide su PIN. Si se cancela, queda la sesión anterior.
    public static bool Iniciar(IWin32Window dueño, string pregunta = "¿Quién está en la caja?", bool avisar = true, bool pantallaInicio = false)
    {
        using var conexion = BaseDatos.Abrir();
        Preparar(conexion);
        var vendedores = new List<(int Id, string Nombre, bool Dueño)>();
        using (var cmd = new NpgsqlCommand("SELECT id, nombre, es_dueno FROM vendedor WHERE activo ORDER BY es_dueno, nombre", conexion))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) vendedores.Add((r.GetInt32(0), r.GetString(1), r.GetBoolean(2)));
        if (vendedores.Count == 0)
        {
            MessageBox.Show(dueño, "Primero agregá vendedores en la sección Vendedores.");
            return false;
        }

        // Misma ventana (nombre y rol de cada uno) en la pantalla de inicio y dentro del programa.
        int i = SelectorPersona.Mostrar(dueño, pregunta,
            vendedores.Select(v => (v.Nombre, v.Dueño ? "· pide el PIN del dueño" : "vendedor")).ToList());
        if (i < 0) return false;
        if (!Dialogos.ValidarPinVendedor(dueño, conexion, vendedores[i].Id, vendedores[i].Nombre)) return false;
        VendedorId = vendedores[i].Id;
        Nombre = vendedores[i].Nombre;
        EsDueño = vendedores[i].Dueño;
        ultimoUso = DateTime.Now;
        if (avisar) Slack.Registrar("caja", $"*Sesión* · {Nombre} toma la caja · {DateTime.Now:HH:mm}", "#90a4ae");
        return true;
    }

    /// Cierra la sesión si ese vendedor fue desactivado o eliminado; actualiza su nombre.
    public static void Revisar()
    {
        if (VendedorId is not int id) return;
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand("SELECT nombre FROM vendedor WHERE id = @id AND activo", conexion);
        cmd.Parameters.AddWithValue("id", id);
        if (cmd.ExecuteScalar() is string nombre) Nombre = nombre;
        else Cerrar();
    }
}
