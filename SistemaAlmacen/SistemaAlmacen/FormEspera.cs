namespace SistemaAlmacen;

/// Pantalla de espera de la segunda caja: reintenta hasta que la principal responda.
internal class FormEspera : Form
{
    private readonly System.Windows.Forms.Timer reintento = new() { Interval = 3_000 };
    private bool probando;

    private FormEspera()
    {
        Text = "La Mendocina";
        ClientSize = new Size(520, 220);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Tema.Fondo;
        ForeColor = Tema.Texto;

        var titulo = new Label
            { Text = "Esperando a la caja principal…", Dock = DockStyle.Top, Height = 70,
              TextAlign = ContentAlignment.BottomCenter, Font = Tema.Letra(16, true) };
        var detalle = new Label
            { Text = "Revisá que esté encendida y que las dos PCs estén en la red.\nSe conecta sola.",
              Dock = DockStyle.Top, Height = 70, TextAlign = ContentAlignment.MiddleCenter,
              ForeColor = Tema.Suave, Font = Tema.Letra() };
        var configurar = Tema.Boton("Configuración");
        var salir = Tema.Boton("Salir");
        var botones = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 64, Padding = new Padding(130, 8, 0, 0) };
        botones.Controls.AddRange(new Control[] { configurar, salir });

        Controls.Add(detalle);
        Controls.Add(titulo);
        Controls.Add(botones);

        configurar.Click += (_, _) =>
        {
            reintento.Stop();
            FormConfiguracion.Abrir(this);
            reintento.Start();
        };
        salir.Click += (_, _) => DialogResult = DialogResult.Cancel;
        reintento.Tick += async (_, _) => await Probar();
        Shown += async (_, _) => { reintento.Start(); await Probar(); };
        FormClosed += (_, _) => reintento.Dispose();
    }

    private async Task Probar()
    {
        if (probando) return;
        probando = true;
        bool conectado = await Task.Run(BaseDatos.Disponible);
        probando = false;
        // Mientras se está en Configuración no se cierra la ventana.
        if (conectado && reintento.Enabled && !IsDisposed) DialogResult = DialogResult.OK;
    }

    /// Devuelve false si el usuario eligió Salir.
    public static bool Esperar(IWin32Window? dueño = null)
    {
        using var ventana = new FormEspera();
        return (dueño == null ? ventana.ShowDialog() : ventana.ShowDialog(dueño)) == DialogResult.OK;
    }
}
