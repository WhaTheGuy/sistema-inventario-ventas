namespace SistemaAlmacen;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        // Modo oscuro para todas las ventanas y avisos.
#pragma warning disable WFO5001
        Application.SetColorMode(SystemColorMode.Dark);
#pragma warning restore WFO5001
        // En una PC nueva, primero se completa la configuración.
        if (!Ajustes.HayConexionConfigurada)
        {
            using var configuracion = new FormConfiguracion();
            configuracion.ShowDialog();
        }
        // Pantalla de carga: mientras anima, espera a que PostgreSQL esté listo (hasta 60 segundos).
        while (!BaseDatos.EsRemota)
        {
            string? problema = null;
            bool definitivo = false;
            FormPantalla.Mostrar("Iniciando…", 1800, async avisar =>
            {
                avisar("Conectando con la base de datos…");
                var inicio = DateTime.UtcNow;
                (bool Ok, bool Definitivo, string Mensaje) r;
                while (true)
                {
                    r = await Task.Run(BaseDatos.Probar);
                    int segundos = (int)(DateTime.UtcNow - inicio).TotalSeconds;
                    if (r.Ok || r.Definitivo || segundos >= 60) break;
                    avisar($"Esperando a que PostgreSQL esté listo… ({segundos} s)");
                    await Task.Delay(2000);
                }
                problema = r.Ok ? null : r.Mensaje;
                definitivo = r.Definitivo;
                if (r.Ok) { avisar("Preparando el sistema…"); await Task.Delay(500); }
            });
            if (problema == null) break;

            if (definitivo)
            {
                MessageBox.Show(problema + "\n\nSe abre la configuración para corregirlo.", "Base de datos",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                using var configuracion = new FormConfiguracion();
                configuracion.ShowDialog();
                continue;
            }
            if (MessageBox.Show(
                    $"No se pudo conectar con PostgreSQL.\n\n{problema}\n\n" +
                    "Revisá que el servicio de PostgreSQL esté iniciado (Servicios de Windows → postgresql).",
                    "Base de datos", MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning) != DialogResult.Retry) return;
        }
        // La segunda caja espera a que la principal esté disponible.
        if (BaseDatos.EsRemota && !FormEspera.Esperar()) return;
        // Slack funciona desde que el programa abre, también en la pantalla de inicio (con la caja cerrada).
        try { Proveedores.CrearTablas(); MovimientosCaja.CrearTablas(); Cuentas.CrearTablas(); } catch { }
        try { Combos.CrearColumnas(); } catch { }
        try { SlackBot.Iniciar(); } catch { }
        // Pantalla de inicio: muestra el estado de la caja; permite abrirla o identificarse si ya estaba abierta.
        using (var inicio = new FormInicio())
            if (inicio.ShowDialog() == DialogResult.Cancel) return;   // se cerró la ventana: salir
        Application.Run(new FormProductos());
        // Despedida
        FormPantalla.Mostrar("Cerrando el sistema…", 1400, async avisar =>
        {
            await Task.Delay(700);
            avisar("¡Hasta pronto!");
        });
    }
}
