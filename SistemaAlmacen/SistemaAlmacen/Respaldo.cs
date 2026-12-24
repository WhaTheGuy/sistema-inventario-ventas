using System.Diagnostics;
using Npgsql;

namespace SistemaAlmacen;

internal static class Respaldo
{
    private const int CopiasAGuardar = 30;

    private static readonly string Config = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SistemaAlmacen");

    /// Crea la copia y devuelve un texto con el resultado.
    public static string Hacer()
    {
        if (BaseDatos.EsRemota) return "La copia de seguridad se hace en la caja principal.";

        var datos = new NpgsqlConnectionStringBuilder(
            File.ReadAllText(Path.Combine(Config, "conexion.txt")).Trim());

        string carpeta = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Almacen", "Copias");
        Directory.CreateDirectory(carpeta);
        string nombre = $"almacen_{DateTime.Now:yyyy-MM-dd_HHmmss}.backup";
        string archivo = Path.Combine(carpeta, nombre);

        var inicio = new ProcessStartInfo(BuscarHerramienta("pg_dump.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
        };
        foreach (var a in new[] { "-F", "c", "-w", "-h", datos.Host!, "-p", datos.Port.ToString(),
                                  "-U", datos.Username!, "-f", archivo, datos.Database! })
            inicio.ArgumentList.Add(a);
        inicio.Environment["PGPASSWORD"] = datos.Password;   // no queda en la línea de comandos

        using (var proceso = Process.Start(inicio)!)
        {
            var errores = proceso.StandardError.ReadToEndAsync();
            if (!proceso.WaitForExit(120_000))
            {
                proceso.Kill();
                File.Delete(archivo);
                throw new TimeoutException("La copia tardó demasiado.");
            }
            if (proceso.ExitCode != 0)
            {
                File.Delete(archivo);
                throw new InvalidOperationException(errores.Result);
            }
        }
        Depurar(carpeta);

        // Segunda ubicación (pendrive o carpeta sincronizada), escrita en respaldo.txt
        string opcion = Path.Combine(Config, "respaldo.txt");
        string externa = File.Exists(opcion) ? File.ReadAllText(opcion).Trim().Trim('"') : "";
        if (externa == "")
            return $"Copia guardada en {archivo}\n\nFalta configurar una segunda ubicación fuera de la PC.";
        if (!Directory.Exists(externa))
            return $"Copia guardada en {archivo}\n\nATENCIÓN: no se encontró {externa}";

        File.Copy(archivo, Path.Combine(externa, nombre), true);
        Depurar(externa);
        return $"Copia guardada en:\n{archivo}\ny en {externa}";
    }

    private static string BuscarHerramienta(string exe)
    {
        string raiz = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PostgreSQL");
        var encontrado = !Directory.Exists(raiz) ? null : Directory.GetDirectories(raiz)
            .OrderByDescending(d => int.TryParse(Path.GetFileName(d), out var v) ? v : 0)
            .Select(d => Path.Combine(d, "bin", exe))
            .FirstOrDefault(f => File.Exists(f));
        return encontrado ?? throw new FileNotFoundException($"No se encontró {exe} en {raiz}");
    }

    // Conserva solo las copias más nuevas creadas por el sistema.
    private static void Depurar(string carpeta)
    {
        foreach (var viejo in Directory.GetFiles(carpeta, "almacen_*.backup")
                     .OrderByDescending(f => Path.GetFileName(f)).Skip(CopiasAGuardar))
            File.Delete(viejo);
    }

    /// Reemplaza TODOS los datos por los de una copia. Antes guarda una copia de lo actual.
    public static void Restaurar(IWin32Window dueño)
    {
        try
        {
            if (BaseDatos.EsRemota)
            { MessageBox.Show(dueño, "La restauración se hace en la caja principal."); return; }
            if (Caja.EstaAbierta())
            { MessageBox.Show(dueño, "Primero cerrá la caja."); return; }
            using (var conexion = BaseDatos.Abrir())
                if (!Dialogos.ValidarPin(dueño, conexion)) return;

            string carpeta = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Almacen", "Copias");
            using var elegir = new OpenFileDialog
            {
                Title = "Elegí la copia de seguridad", Filter = "Copias (*.backup)|*.backup",
                InitialDirectory = Directory.Exists(carpeta) ? carpeta : ""
            };
            if (elegir.ShowDialog(dueño) != DialogResult.OK) return;

            if (MessageBox.Show(dueño,
                    $"Se van a REEMPLAZAR todos los datos actuales por los de:\n{Path.GetFileName(elegir.FileName)}\n\n" +
                    "Se pierde todo lo hecho después de esa copia. Antes se guarda una copia de lo actual.\n\n¿Continuar?",
                    "Restaurar copia", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            Cursor.Current = Cursors.WaitCursor;
            Slack.AvisarYa("sistema", $"*Restauración de copia de seguridad* · {Path.GetFileName(elegir.FileName)} · con PIN del dueño · {DateTime.Now:dd/MM HH:mm}", "#ffa726");
            var datos = new NpgsqlConnectionStringBuilder(
                File.ReadAllText(Path.Combine(Config, "conexion.txt")).Trim());

            // Red de seguridad: si esta copia falla, no se restaura nada.
            Hacer();
            NpgsqlConnection.ClearAllPools();

            var inicio = new ProcessStartInfo(BuscarHerramienta("pg_restore.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
            };
            // --single-transaction: si algo falla, la base queda como estaba.
            foreach (var a in new[] { "--single-transaction", "--clean", "--if-exists", "--no-owner",
                                      "-w", "-h", datos.Host!, "-p", datos.Port.ToString(),
                                      "-U", datos.Username!, "-d", datos.Database!, elegir.FileName })
                inicio.ArgumentList.Add(a);
            inicio.Environment["PGPASSWORD"] = datos.Password;

            using var proceso = Process.Start(inicio)!;
            var errores = proceso.StandardError.ReadToEndAsync();
            if (!proceso.WaitForExit(300_000))
            {
                proceso.Kill();
                throw new TimeoutException("La restauración tardó demasiado. La base no se modificó.");
            }
            if (proceso.ExitCode != 0)
                throw new InvalidOperationException(
                    "No se pudo restaurar; la base quedó como estaba.\n\n" + errores.Result);

            MessageBox.Show(dueño, "Copia restaurada. El programa se va a reiniciar.", "Restaurar copia");
            Application.Restart();
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            MessageBox.Show(dueño, ex.Message, "Restaurar copia", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { Cursor.Current = Cursors.Default; }
    }

    /// Copia sin cartel que haya que aceptar: avisa con una franja abajo que desaparece sola.
    /// Si hay algo que atender (no se encontró la segunda ubicación o falló), ahí sí muestra un cartel.
    public static void HacerSilenciosa(IWin32Window dueño)
    {
        try
        {
            Cursor.Current = Cursors.WaitCursor;
            string resultado = Hacer();
            if (resultado.Contains("ATENCIÓN"))
                MessageBox.Show(dueño, resultado, "Copia de seguridad", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else if (resultado.StartsWith("Copia guardada en:"))
                Franja(dueño as Form, "Copia de seguridad guardada");
            else if (resultado.Contains("Falta configurar"))
                Franja(dueño as Form, "Copia de seguridad guardada (falta configurar una segunda ubicación)");
            else
                Franja(dueño as Form, resultado);
        }
        catch (Exception ex)
        {
            MessageBox.Show(dueño, "No se pudo hacer la copia:\n" + ex.Message, "Copia de seguridad",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { Cursor.Current = Cursors.Default; }
    }

    private static void Franja(Form? ventana, string texto)
    {
        if (ventana == null || ventana.IsDisposed) return;
        var franja = new Label
        {
            Text = texto, Dock = DockStyle.Bottom, Height = ventana.LogicalToDeviceUnits(30),
            TextAlign = ContentAlignment.MiddleCenter, BackColor = Color.FromArgb(30, 30, 30),
            ForeColor = Color.FromArgb(102, 187, 106), Font = new Font("Segoe UI", 10f)
        };
        ventana.Controls.Add(franja);
        franja.BringToFront();
        var reloj = new System.Windows.Forms.Timer { Interval = 5000 };
        reloj.Tick += (_, _) =>
        {
            reloj.Stop();
            reloj.Dispose();
            ventana.Controls.Remove(franja);
            franja.Dispose();
        };
        reloj.Start();
    }

    public static void HacerConAviso(IWin32Window dueño)
    {
        try
        {
            Cursor.Current = Cursors.WaitCursor;
            MessageBox.Show(dueño, Hacer(), "Copia de seguridad");
        }
        catch (Exception ex)
        {
            MessageBox.Show(dueño, "No se pudo hacer la copia:\n" + ex.Message, "Copia de seguridad",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { Cursor.Current = Cursors.Default; }
    }
}
