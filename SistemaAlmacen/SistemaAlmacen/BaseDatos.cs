using Npgsql;

namespace SistemaAlmacen;

internal static class BaseDatos
{
    // La cadena de conexión (con la contraseña) queda fuera del código.
    private static readonly string Archivo = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SistemaAlmacen", "conexion.txt");

    /// True si la base está en otra PC (es decir, esta es la segunda caja).
    public static bool EsRemota
    {
        get
        {
            try
            {
                var host = new NpgsqlConnectionStringBuilder(Ajustes.Leer("conexion.txt")).Host?.ToLowerInvariant();
                return host is not (null or "" or "localhost" or "127.0.0.1" or "::1");
            }
            catch { return false; }
        }
    }

    public static bool Disponible()
    {
        try
        {
            using var conexion = Abrir();
            using var cmd = new NpgsqlCommand("SELECT 1", conexion);
            cmd.ExecuteScalar();
            return true;
        }
        catch
        {
            NpgsqlConnection.ClearAllPools();   // descarta conexiones que quedaron cortadas
            return false;
        }
    }

    /// Prueba la conexión y explica qué pasa. Definitivo = esperar no sirve (hay que corregir la configuración).
    public static (bool Ok, bool Definitivo, string Mensaje) Probar()
    {
        try
        {
            using var conexion = Abrir();
            using var cmd = new NpgsqlCommand("SELECT 1", conexion);
            cmd.ExecuteScalar();
            return (true, false, "");
        }
        catch (InvalidOperationException ex)
        {
            return (false, true, ex.Message);   // falta completar conexion.txt
        }
        catch (PostgresException ex) when (ex.SqlState == "57P03")
        {
            NpgsqlConnection.ClearAllPools();
            return (false, false, "PostgreSQL se está iniciando.");
        }
        catch (PostgresException ex) when (ex.SqlState is "28P01" or "28000")
        {
            return (false, true, "La contraseña de PostgreSQL no es correcta.");
        }
        catch (PostgresException ex) when (ex.SqlState == "3D000")
        {
            return (false, true, "No existe la base de datos indicada en la configuración (debe llamarse Almacen).");
        }
        catch (Exception ex)
        {
            NpgsqlConnection.ClearAllPools();
            return (false, false, "PostgreSQL no responde: " + (ex.InnerException?.Message ?? ex.Message));
        }
    }

    public static NpgsqlConnection Abrir()
    {
        if (!File.Exists(Archivo))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Archivo)!);
            File.WriteAllText(Archivo,
                "Host=localhost;Port=5432;Database=almacen;Username=postgres;Password=CAMBIAR");
            throw new InvalidOperationException(
                $"Completá tu contraseña en este archivo y volvé a intentar:\n{Archivo}");
        }

        var conexion = new NpgsqlConnection(File.ReadAllText(Archivo).Trim());
        conexion.Open();
        if (Sesion.VendedorId is int vendedor)
        {
            // La base anota este vendedor en los movimientos que se registren.
            using var cmd = new NpgsqlCommand("SELECT set_config('almacen.vendedor', @v, false)", conexion);
            cmd.Parameters.AddWithValue("v", vendedor.ToString());
            cmd.ExecuteNonQuery();
        }
        return conexion;
    }
}
