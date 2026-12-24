namespace SistemaAlmacen;

/// Lectura y escritura de los archivos de configuración de esta PC.
internal static class Ajustes
{
    public static readonly string Carpeta = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SistemaAlmacen");

    public static string Leer(string archivo)
    {
        string ruta = Path.Combine(Carpeta, archivo);
        return File.Exists(ruta) ? File.ReadAllText(ruta).Trim() : "";
    }

    public static void Escribir(string archivo, string contenido)
    {
        Directory.CreateDirectory(Carpeta);
        File.WriteAllText(Path.Combine(Carpeta, archivo), contenido);
    }

    // Archivos con líneas clave=valor (slack.txt y sheets.txt)
    public static string Valor(string archivo, string clave)
    {
        foreach (var linea in Leer(archivo).Split('\n'))
        {
            var partes = linea.Split('=', 2);
            if (partes.Length == 2 && partes[0].Trim().Equals(clave, StringComparison.OrdinalIgnoreCase))
                return partes[1].Trim();
        }
        return "";
    }

    /// Cambia (o agrega) una sola línea clave=valor sin tocar las demás.
    public static void GuardarValor(string archivo, string clave, string valor)
    {
        var lineas = Leer(archivo).Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l != "").ToList();
        lineas.RemoveAll(l => l.Split('=', 2)[0].Trim().Equals(clave, StringComparison.OrdinalIgnoreCase));
        lineas.Add($"{clave}={valor}");
        Escribir(archivo, string.Join(Environment.NewLine, lineas));
    }

    public static int NumeroCaja => Leer("caja.txt") == "2" ? 2 : 1;

    public static bool HayConexionConfigurada =>
        Leer("conexion.txt") is var c && c != "" && !c.Contains("CAMBIAR");
}
