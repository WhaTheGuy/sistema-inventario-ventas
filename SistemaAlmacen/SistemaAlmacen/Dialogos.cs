using System.Security.Cryptography;
using Npgsql;

namespace SistemaAlmacen;

internal static class Dialogos
{
    private static bool Mostrar(IWin32Window dueño, string titulo, string mensaje, Control entrada)
    {
        using var ventana = new Form
        {
            Text = titulo, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false
        };
        Tema.Ventana(ventana);
        var panel = new FlowLayoutPanel
            { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(20) };
        var aceptar = Tema.Boton("Aceptar", true);
        aceptar.DialogResult = DialogResult.OK;
        var cancelar = Tema.Boton("Cancelar");
        cancelar.DialogResult = DialogResult.Cancel;
        entrada.Width = entrada.LogicalToDeviceUnits(340);
        entrada.Font = Tema.Letra(12);
        entrada.Margin = new Padding(0, 0, 0, 16);
        var botones = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        botones.Controls.AddRange(new Control[] { aceptar, cancelar });
        panel.Controls.AddRange(new Control[]
        {
            new Label { Text = mensaje, AutoSize = true, MaximumSize = new Size(420, 0), Font = Tema.Letra(11),
                        Margin = new Padding(0, 0, 0, 10), UseMnemonic = false },
            entrada, botones
        });
        Tema.Campos(panel);
        ventana.Controls.Add(panel);
        ventana.AcceptButton = aceptar;
        ventana.CancelButton = cancelar;
        ventana.Shown += (_, _) => entrada.Focus();
        return ventana.ShowDialog(dueño) == DialogResult.OK;
    }

    public static decimal? PedirNumero(IWin32Window dueño, string titulo, string mensaje,
                                       int decimales, decimal minimo = 0, decimal inicial = 0,
                                       bool esCantidad = false)
    {
        var numero = new NumericUpDown { DecimalPlaces = decimales, Minimum = minimo, Maximum = 100_000_000 };
        numero.Value = Math.Clamp(inicial, numero.Minimum, numero.Maximum);
        numero.Enter += (_, _) => numero.Select(0, numero.Text.Length);
        // Un código de barras tiene 8 cifras o más: no puede ser una cantidad.
        bool escaneado = false;
        numero.TextChanged += (_, _) =>
        {
            if (esCantidad && numero.Text.Count(char.IsDigit) >= 8) escaneado = true;
        };
        if (!Mostrar(dueño, titulo, mensaje, numero)) return null;
        if (escaneado)
        {
            System.Media.SystemSounds.Exclamation.Play();
            MessageBox.Show(dueño,
                "Parece que se escaneó un código en lugar de ingresar la cantidad.\nNo se cargó nada; volvé a escanear.",
                "Cantidad no válida", MessageBoxButtons.OK, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button1);
            return null;
        }
        return numero.Value;
    }

    public static string? PedirTexto(IWin32Window dueño, string titulo, string mensaje, string inicial = "")
    {
        var texto = new TextBox { Text = inicial, MaxLength = 80 };
        return Mostrar(dueño, titulo, mensaje, texto) ? texto.Text.Trim() : null;
    }

    /// Devuelve la posición elegida, o -1 si se cancela.
    public static int Elegir(IWin32Window dueño, string titulo, IEnumerable<string> opciones)
    {
        var lista = new ListBox { Height = 220 };
        lista.Items.AddRange(opciones.Cast<object>().ToArray());
        lista.SelectedIndex = 0;
        return Mostrar(dueño, titulo, "Elegí una opción:", lista) ? lista.SelectedIndex : -1;
    }

    private static string? PedirPin(IWin32Window dueño, string mensaje)
    {
        var texto = new TextBox { UseSystemPasswordChar = true, MaxLength = 8 };
        return Mostrar(dueño, "PIN", mensaje, texto) ? texto.Text : null;
    }

    internal static byte[] Hash(string pin, byte[] sal) =>
        Rfc2898DeriveBytes.Pbkdf2(pin, sal, 100_000, HashAlgorithmName.SHA256, 32);

    internal static bool Coincide(string pin, string guardado)
    {
        var partes = guardado.Split(':');
        return CryptographicOperations.FixedTimeEquals(
            Hash(pin, Convert.FromBase64String(partes[0])), Convert.FromBase64String(partes[1]));
    }

    /// Pide un PIN nuevo dos veces y devuelve lo que se guarda en la base (nunca el PIN).
    public static string? PedirNuevoPin(IWin32Window dueño, string deQuien)
    {
        var nuevo = PedirPin(dueño, $"PIN nuevo de {deQuien} (4 a 8 números).");
        if (nuevo == null) return null;
        if (nuevo.Length < 4 || !nuevo.All(char.IsAsciiDigit))
        { MessageBox.Show(dueño, "El PIN debe tener de 4 a 8 números."); return null; }
        if (PedirPin(dueño, "Repetí el PIN.") != nuevo)
        { MessageBox.Show(dueño, "Los PIN no coinciden."); return null; }

        var sal = RandomNumberGenerator.GetBytes(16);
        return Convert.ToBase64String(sal) + ":" + Convert.ToBase64String(Hash(nuevo, sal));
    }

    /// PIN del dueño. Si ya está identificado con su cuenta especial no se vuelve a pedir.
    public static bool ValidarPin(IWin32Window dueño, NpgsqlConnection conexion) =>
        Sesion.EsDueño || PinDelDueño(dueño, conexion);

    /// Pide siempre el PIN del dueño. La primera vez permite crearlo.
    private static bool PinDelDueño(IWin32Window dueño, NpgsqlConnection conexion)
    {
        using var leer = new NpgsqlCommand("SELECT valor FROM configuracion WHERE clave = 'pin_hash'", conexion);
        if (leer.ExecuteScalar() is not string guardado)
        {
            var hash = PedirNuevoPin(dueño, "el DUEÑO (todavía no existe)");
            if (hash == null) return false;
            using var guardar = new NpgsqlCommand(
                "INSERT INTO configuracion (clave, valor) VALUES ('pin_hash', @v)", conexion);
            guardar.Parameters.AddWithValue("v", hash);
            guardar.ExecuteNonQuery();
            return true;
        }

        var pin = PedirPin(dueño, "Ingresá el PIN del DUEÑO.");
        if (pin == null) return false;
        if (Coincide(pin, guardado)) return true;
        MessageBox.Show(dueño, "PIN incorrecto. No se hizo ningún cambio.");
        return false;
    }

    public static bool ValidarPinVendedor(IWin32Window dueño, NpgsqlConnection conexion, int id, string nombre)
    {
        using var leer = new NpgsqlCommand("SELECT pin_hash, es_dueno FROM vendedor WHERE id = @id AND activo", conexion);
        leer.Parameters.AddWithValue("id", id);
        string? guardado = null;
        bool esDueño = false;
        using (var r = leer.ExecuteReader())
            if (r.Read()) { guardado = r.GetString(0); esDueño = r.GetBoolean(1); }
        if (esDueño) return PinDelDueño(dueño, conexion);   // la cuenta del dueño usa el PIN del dueño
        if (guardado == null)
        {
            MessageBox.Show(dueño, $"{nombre} no tiene PIN o está inactivo. Revisalo en Vendedores.");
            return false;
        }
        var pin = PedirPin(dueño, $"PIN de {nombre}.");
        if (pin == null) return false;
        if (Coincide(pin, guardado)) return true;
        MessageBox.Show(dueño, "PIN incorrecto.");
        return false;
    }
}
