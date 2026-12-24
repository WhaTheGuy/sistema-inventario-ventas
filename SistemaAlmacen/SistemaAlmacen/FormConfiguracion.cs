using System.Text.Json;
using Npgsql;

namespace SistemaAlmacen;

internal class FormConfiguracion : Form
{
    private readonly TextBox dbHost = Campo(), dbPuerto = Campo(), dbBase = Campo(),
                             dbUsuario = Campo(), dbClave = Campo(true);
    private readonly ComboBox cboCaja = new() { Width = 360, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox slToken = Campo(true), slVentas = Campo(), slResumen = Campo(),
                             slReposicion = Campo(), slInformes = Campo(),
                             slAnulaciones = Campo(), slProductos = Campo(), slCaja = Campo(), slSistema = Campo(),
                             slAppToken = Campo(true), slDuenoId = Campo(), slCanalConsultas = Campo();
    private readonly TextBox shUrl = Campo(true), shClave = Campo(true);
    private readonly TextBox copiaCarpeta = Campo();
    private readonly TextBox arcaCuit = Campo(), arcaNombre = Campo(), arcaPunto = Campo(),
        arcaDomicilio = Campo(), arcaIibb = Campo(), arcaInicio = Campo(), arcaPuntoProd = Campo();
    private readonly ComboBox cboEntorno = new() { Width = 360, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox arcaActiva = new() { Text = "Facturar desde el sistema", AutoSize = true };

    private static TextBox Campo(bool oculto = false) => new() { Width = 360, UseSystemPasswordChar = oculto };

    private readonly TableLayoutPanel panel = new() { AutoSize = true, ColumnCount = 2, Padding = new Padding(24, 16, 24, 20) };

    public FormConfiguracion()
    {
        Text = "Configuración";
        Tema.Ventana(this);
        Size = new Size(720, 720);
        AutoScroll = true;
        StartPosition = FormStartPosition.CenterScreen;
        cboCaja.Items.AddRange(new object[] { "Caja 1", "Caja 2" });

        var encabezado = new Label
            { Text = "Configuración", AutoSize = true, Font = Tema.Letra(18, true), Margin = new Padding(3, 0, 3, 0) };
        panel.Controls.Add(encabezado);
        panel.SetColumnSpan(encabezado, 2);

        Titulo("Base de datos");
        Fila("Servidor", dbHost);
        Fila("Puerto", dbPuerto);
        Fila("Base", dbBase);
        Fila("Usuario", dbUsuario);
        Fila("Contraseña", dbClave);
        Fila("Esta PC es", cboCaja);
        Boton("Guardar y probar base de datos", () => { GuardarBase(); AvisarConfig("base de datos / número de caja"); return ProbarBase(); });

        Titulo("Slack (ID de cada canal)");
        Fila("Token", slToken);
        Fila("Canal ventas", slVentas);
        Fila("Canal resumen", slResumen);
        Fila("Canal reposición", slReposicion);
        Fila("Canal informes", slInformes);
        Fila("Canal anulaciones (opcional)", slAnulaciones);
        Fila("Canal productos (opcional)", slProductos);
        Fila("Canal caja (opcional)", slCaja);
        Fila("Canal sistema (opcional)", slSistema);
        Fila("Token de la app (xapp-…), consultas", slAppToken);
        Fila("ID de Slack del dueño (U…)", slDuenoId);
        Fila("ID del canal de consultas (C…)", slCanalConsultas);
        Boton("Guardar y probar Slack", async () =>
        {
            GuardarSlack();
            AvisarConfig("Slack");
            await Slack.ProbarAsync();
            SlackBot.Reiniciar();
            await Task.Delay(2500);
            return "Se envió un mensaje de prueba a los 4 canales.\nConsultas por Slack: " + SlackBot.Estado;
        });

        Titulo("Google Sheets");
        Fila("URL (/exec)", shUrl);
        Fila("Clave", shClave);
        Boton("Guardar y probar Sheets", async () =>
        {
            GuardarSheets();
            AvisarConfig("Google Sheets");
            await Sheets.EnviarAsync(JsonSerializer.SerializeToElement(Array.Empty<object>()));
            return "La planilla respondió correctamente.";
        });

        Titulo("Copias de seguridad");
        Fila("Segunda carpeta", copiaCarpeta);
        var elegir = Tema.Boton("Elegir carpeta");
        elegir.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog();
            if (d.ShowDialog(this) == DialogResult.OK) copiaCarpeta.Text = d.SelectedPath;
        };
        Fila("", elegir);
        Boton("Guardar y probar copia", () =>
        {
            Ajustes.Escribir("respaldo.txt", copiaCarpeta.Text.Trim());
            AvisarConfig("carpeta de copias de seguridad");
            return Task.FromResult(Respaldo.Hacer());
        });

        Titulo("ARCA - Factura electrónica");
        cboEntorno.Items.AddRange(new object[] { "Prueba (sin validez fiscal)", "PRODUCCIÓN (facturas reales)" });
        Fila("Entorno", cboEntorno);
        Fila("CUIT", arcaCuit);
        Fila("Nombre o razón social", arcaNombre);
        Fila("Punto de venta (prueba)", arcaPunto);
        Fila("Punto de venta (producción)", arcaPuntoProd);
        Fila("Domicilio comercial", arcaDomicilio);
        Fila("Ingresos brutos (número o condición)", arcaIibb);
        Fila("Inicio de actividades", arcaInicio);
        Fila("", arcaActiva);
        Boton("Generar pedido de certificado (del entorno elegido)", () => Task.FromResult(GenerarPedido()));
        Boton("Probar conexión con ARCA", async () =>
        {
            GuardarArca();
            AvisarConfig($"ARCA (entorno: {cboEntorno.Text})");
            return await ArcaConexion.ProbarAsync(Ajustes.Carpeta, arcaCuit.Text, ArcaEntorno.PuntoVenta);
        });

        Tema.Campos(panel);
        Controls.Add(panel);
        Cargar();
    }

    private void Titulo(string texto)
    {
        var titulo = new Label
            { Text = texto, AutoSize = true, Font = Tema.Letra(11.5f, true),
              Margin = new Padding(3, 14, 3, 6) };
        panel.Controls.Add(titulo);
        panel.SetColumnSpan(titulo, 2);
    }

    private void Fila(string texto, Control control)
    {
        panel.Controls.Add(new Label { Text = texto, AutoSize = true, Anchor = AnchorStyles.Left });
        panel.Controls.Add(control);
    }

    private void Boton(string texto, Func<Task<string>> accion)
    {
        var boton = Tema.Boton(texto);
        boton.Click += async (_, _) =>
        {
            boton.Enabled = false;
            // Si mientras tanto se cambió de sección, ya no hay dónde mostrar el aviso.
            try
            {
                string resultado = await accion();
                if (!IsDisposed) MessageBox.Show(this, resultado, "Correcto");
            }
            catch (Exception ex) { if (!IsDisposed) MessageBox.Show(this, ex.Message, "No funcionó"); }
            finally { boton.Enabled = true; }
        };
        Fila("", boton);
    }

    private void Cargar()
    {
        var datos = new NpgsqlConnectionStringBuilder();
        try { datos.ConnectionString = Ajustes.Leer("conexion.txt"); }
        catch { MessageBox.Show("conexion.txt tiene un error; completá los datos de nuevo."); }

        dbHost.Text = datos.Host ?? "localhost";
        dbPuerto.Text = datos.Port.ToString();
        dbBase.Text = datos.Database ?? "Almacen";
        dbUsuario.Text = datos.Username ?? "postgres";
        dbClave.Text = datos.Password == "CAMBIAR" ? "" : datos.Password ?? "";
        cboCaja.SelectedIndex = Ajustes.NumeroCaja - 1;

        slToken.Text = Ajustes.Valor("slack.txt", "token");
        slVentas.Text = Ajustes.Valor("slack.txt", "ventas");
        slResumen.Text = Ajustes.Valor("slack.txt", "resumen");
        slReposicion.Text = Ajustes.Valor("slack.txt", "reposicion");
        slInformes.Text = Ajustes.Valor("slack.txt", "informes");
        slAnulaciones.Text = Ajustes.Valor("slack.txt", "anulaciones");
        slProductos.Text = Ajustes.Valor("slack.txt", "productos");
        slCaja.Text = Ajustes.Valor("slack.txt", "caja");
        slSistema.Text = Ajustes.Valor("slack.txt", "sistema");
        slAppToken.Text = Ajustes.Valor("slack.txt", "app_token");
        slDuenoId.Text = Ajustes.Valor("slack.txt", "dueno_id");
        slCanalConsultas.Text = Ajustes.Valor("slack.txt", "canal_consultas");
        shUrl.Text = Ajustes.Valor("sheets.txt", "url");
        shClave.Text = Ajustes.Valor("sheets.txt", "clave");
        copiaCarpeta.Text = Ajustes.Leer("respaldo.txt");
        arcaCuit.Text = Ajustes.Valor("arca.txt", "cuit");
        arcaNombre.Text = Ajustes.Valor("arca.txt", "nombre");
        arcaDomicilio.Text = Ajustes.Valor("arca.txt", "domicilio") is { Length: > 0 } dom ? dom : "San Martin 1709";
        arcaIibb.Text = Ajustes.Valor("arca.txt", "iibb") is { Length: > 0 } ib ? ib : "280728161";
        arcaInicio.Text = Ajustes.Valor("arca.txt", "inicio") is { Length: > 0 } ini ? ini : "20/08/2024";
        arcaActiva.Checked = Ajustes.Valor("arca.txt", "activo") == "1";
        arcaPunto.Text = Ajustes.Valor("arca.txt", "ptovta") is { Length: > 0 } pv ? pv : "1";
        arcaPuntoProd.Text = Ajustes.Valor("arca.txt", "ptovta_prod");
        cboEntorno.SelectedIndex = ArcaEntorno.Produccion ? 1 : 0;
    }

    // Aviso a Slack de que se tocó la configuración (sin mostrar claves ni datos sensibles).
    private static void AvisarConfig(string que) =>
        Slack.Registrar("sistema", $"*Configuración modificada* · {que} · con PIN del dueño", "#ba68c8");

    private void GuardarBase()
    {
        if (!int.TryParse(dbPuerto.Text.Trim(), out int puerto))
            throw new InvalidOperationException("El puerto debe ser un número.");
        var datos = new NpgsqlConnectionStringBuilder
        {
            Host = dbHost.Text.Trim(), Port = puerto, Database = dbBase.Text.Trim(),
            Username = dbUsuario.Text.Trim(), Password = dbClave.Text
        };
        Ajustes.Escribir("conexion.txt", datos.ConnectionString);
        Ajustes.Escribir("caja.txt", (cboCaja.SelectedIndex + 1).ToString());
    }

    private Task<string> ProbarBase()
    {
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand("SELECT count(*) FROM producto", conexion);
        return Task.FromResult($"Conexión correcta. Productos cargados: {cmd.ExecuteScalar()}");
    }

    private void GuardarSlack() => Ajustes.Escribir("slack.txt", string.Join(Environment.NewLine,
        $"token={slToken.Text.Trim()}", $"ventas={slVentas.Text.Trim()}", $"resumen={slResumen.Text.Trim()}",
        $"reposicion={slReposicion.Text.Trim()}", $"informes={slInformes.Text.Trim()}",
        $"anulaciones={slAnulaciones.Text.Trim()}", $"productos={slProductos.Text.Trim()}",
        $"caja={slCaja.Text.Trim()}", $"sistema={slSistema.Text.Trim()}",
        $"app_token={slAppToken.Text.Trim()}", $"dueno_id={slDuenoId.Text.Trim()}",
        $"canal_consultas={slCanalConsultas.Text.Trim()}"));

    private void GuardarSheets() => Ajustes.Escribir("sheets.txt", string.Join(Environment.NewLine,
        $"url={shUrl.Text.Trim()}", $"clave={shClave.Text.Trim()}"));

    private int PuntoDeVenta() =>
        int.TryParse(arcaPunto.Text.Trim(), out var n) && n > 0
            ? n : throw new InvalidOperationException("El punto de venta de prueba debe ser un número, por ejemplo 1.");

    private void GuardarArca()
    {
        string cuit = Arca.ValidarCuit(arcaCuit.Text);
        int pruebaPunto = PuntoDeVenta();
        bool pideProduccion = cboEntorno.SelectedIndex == 1;
        bool cambia = pideProduccion != ArcaEntorno.Produccion;
        if (cambia && pideProduccion)
        {
            if (MessageBox.Show(this,
                    "Vas a pasar a PRODUCCIÓN: las facturas serán REALES y tienen valor fiscal.\n\n" +
                    "La facturación queda DESACTIVADA hasta que la tildes de nuevo, después de probar la conexión.\n\n¿Continuar?",
                    "Pasar a producción", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            { cboEntorno.SelectedIndex = 0; pideProduccion = false; cambia = ArcaEntorno.Produccion; }
        }
        if (cambia) { arcaActiva.Checked = false; Facturacion.LimpiarIntentos(); }

        // Al activar, solo se facturan las ventas hechas desde ese momento.
        string desde = arcaActiva.Checked && !cambia && Ajustes.Valor("arca.txt", "activo") == "1"
            ? Ajustes.Valor("arca.txt", "activo_desde") : "";
        Ajustes.Escribir("arca.txt", string.Join(Environment.NewLine,
            $"cuit={cuit}", $"nombre={arcaNombre.Text.Trim()}",
            $"entorno={(pideProduccion ? "PRODUCCION" : "PRUEBA")}",
            $"ptovta={pruebaPunto}", $"ptovta_prod={arcaPuntoProd.Text.Trim()}",
            $"domicilio={arcaDomicilio.Text.Trim()}", $"iibb={arcaIibb.Text.Trim()}", $"inicio={arcaInicio.Text.Trim()}",
            $"activo={(arcaActiva.Checked ? "1" : "0")}", $"activo_desde={desde}"));
    }

    private string GenerarPedido()
    {
        GuardarArca();      // aplica el entorno elegido antes de crear los archivos
        if (File.Exists(Arca.RutaClave(Ajustes.Carpeta)) && MessageBox.Show(this,
                "Ya hay un pedido generado. Si creás otro, el certificado obtenido con el anterior deja de servir.\n\n¿Crear uno nuevo?",
                "Confirmar", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return "No se cambió nada. El pedido anterior está en:\n" + Arca.RutaPedido;

        var (clave, pedido) = Arca.Generar(arcaCuit.Text, arcaNombre.Text);
        Arca.Guardar(Ajustes.Carpeta, clave, pedido);
        GuardarArca();
        Clipboard.SetText(pedido);
        return "Pedido creado y copiado (podés pegarlo con Ctrl + V).\n\nTambién quedó guardado en:\n" + Arca.RutaPedido;
    }

    /// Pide el PIN del dueño. Si todavía no hay base de datos, deja entrar para configurarla.
    public static bool PedirPermiso(IWin32Window dueño)
    {
        try
        {
            using var conexion = BaseDatos.Abrir();
            return Dialogos.ValidarPin(dueño, conexion);
        }
        catch (Exception ex)
        {
            MessageBox.Show(dueño, "No se pudo comprobar el PIN:\n" + ex.Message, "Configuración");
            return true;
        }
    }

    public static void Abrir(IWin32Window dueño)
    {
        if (!PedirPermiso(dueño)) return;
        using var ventana = new FormConfiguracion();
        ventana.ShowDialog(dueño);
    }
}
