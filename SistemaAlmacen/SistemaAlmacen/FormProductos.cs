using System.Data;
using Npgsql;

namespace SistemaAlmacen;

internal class FormProductos : Form
{
    private readonly TextBox txtBuscar = new()
        { PlaceholderText = "Buscar o escanear código y Enter", Font = Tema.Letra(11.5f) };
    private readonly CheckBox chkBajas = new()
        { Text = "Ver dados de baja", AutoSize = true, ForeColor = Tema.Texto, Margin = new Padding(20, 18, 0, 0) };
    private readonly BotonRedondo btnVender = BotonMenu("Vender");
    private readonly BotonRedondo btnProductos = BotonMenu("Productos");
    private readonly BotonRedondo btnCombos = BotonMenu("Combos/Descuentos");
    private readonly BotonRedondo btnVentas = BotonMenu("Ventas realizadas");
    private readonly BotonRedondo btnInformes = BotonMenu("Informes");
    private readonly BotonRedondo btnVendedores = BotonMenu("Vendedores");
    private readonly BotonRedondo btnProveedores = BotonMenu("Proveedores");
    private readonly BotonRedondo btnCuentas = BotonMenu("Cuentas corrientes");
    private readonly BotonRedondo btnConfig = BotonMenu("Configuración");
    private readonly Avatar avatar = new();
    private readonly Label lblQuien = new()
        { AutoSize = true, Font = Tema.Letra(11, true), ForeColor = Tema.Texto, Margin = Padding.Empty };
    private readonly Label lblDetalle = new()
        { AutoSize = true, Font = Tema.Letra(9.5f), ForeColor = Tema.Suave, Margin = Padding.Empty };
    private readonly Pastilla pastillaCaja = new() { Height = 34 };
    private readonly ToolTip ayuda = new();
    private readonly Label lblNota = new()
        { Dock = DockStyle.Top, Height = 30, ForeColor = Tema.Suave, Font = Tema.Letra(9.5f),
          TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private Label? tituloAdmin;
    private readonly BotonRedondo btnCaja = Tema.Boton("Abrir caja", true);
    private readonly BotonRedondo btnSesion = Tema.Boton("Cambiar vendedor");
    private readonly BotonRedondo btnMovimientos = BotonMenu("Ingresos y gastos");
    private readonly System.Windows.Forms.Timer reloj = new() { Interval = 60_000 };
    private readonly System.Windows.Forms.Timer vigia = new() { Interval = 10_000 };
    private readonly Button btnNuevo = Tema.Boton("+ Nuevo producto  (Insert)", true);
    private readonly Button btnAjustar = Tema.Boton("Ajustar stock  (F3)");
    private readonly Button btnIngresar = Tema.Boton("Ingresar stock  (F5)");
    private readonly Button btnEditar = Tema.Boton("Editar  (F2)");
    private readonly Button btnPrecio = Tema.Boton("Cambiar precio  (F4)");
    private readonly Button btnPorcentaje = Tema.Boton("Precios por %");
    private readonly BotonRedondo btnEstado = Tema.Boton("Dar de baja  (Supr)");
    private readonly Button btnEliminar = Tema.Boton("Eliminar  (Supr)");
    private readonly DataGridView grilla = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
        AllowUserToDeleteRows = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
    };
    private readonly Panel contenido = new() { Dock = DockStyle.Fill, BackColor = Tema.Fondo };
    private readonly Panel pagina = new() { Dock = DockStyle.Fill, Padding = new Padding(24, 16, 24, 12) };
    private FormVenta? venta;       // sigue abierta mientras se mira otra sección
    private Form? seccion;          // Combos, Ventas realizadas, Informes, etc.

    private static BotonRedondo BotonMenu(string texto) => new()
    {
        Text = texto, ConPunto = false, Radio = 8, TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(12, 0, 4, 0), Margin = new Padding(0, 0, 0, 2),
        BackColor = Tema.Lateral, ForeColor = Tema.Texto, Font = Tema.Letra(10.5f),
        Cursor = Cursors.Hand, UseVisualStyleBackColor = false
    };

    private void Marcar(BotonRedondo activo)
    {
        foreach (var b in new[] { btnVender, btnMovimientos, btnProductos, btnCombos, btnProveedores, btnCuentas, btnVentas, btnInformes, btnVendedores, btnConfig })
        {
            b.Activo = b == activo;
            b.BackColor = b.Activo ? Tema.Acento : Tema.Lateral;
            b.ForeColor = b.Activo ? Tema.Oscuro : Tema.Texto;
            b.Font = Tema.Letra(10.5f, b.Activo);
            b.Invalidate();
        }
    }

    private void ArmarPantalla()
    {
        var lateral = new Panel
        {
            Dock = DockStyle.Left, Width = LogicalToDeviceUnits(220), BackColor = Tema.Lateral,
            Padding = new Padding(12)
        };

        var menu = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            BackColor = Tema.Lateral
        };
        Label Titulo(string texto) => new()
        {
            Text = texto, Size = new Size(LogicalToDeviceUnits(196), LogicalToDeviceUnits(22)),
            Font = Tema.Letra(8), ForeColor = Tema.Suave, BackColor = Tema.Lateral,
            TextAlign = ContentAlignment.BottomLeft, Padding = new Padding(12, 0, 0, 2),
            Margin = new Padding(0, 6, 0, 0)
        };
        void Grupo(Label titulo, params BotonRedondo[] botones)
        {
            menu.Controls.Add(titulo);
            foreach (var b in botones)
            {
                b.Size = new Size(LogicalToDeviceUnits(196), LogicalToDeviceUnits(34));
                menu.Controls.Add(b);
            }
        }
        Grupo(Titulo("VENDER"), btnVender);
        Grupo(Titulo("CAJA"), btnMovimientos, btnCuentas, btnVentas);
        Grupo(Titulo("PRODUCTOS"), btnProductos, btnCombos, btnProveedores);
        Grupo(Titulo("EQUIPO"), btnVendedores);
        tituloAdmin = Titulo("ADMINISTRACIÓN · DUEÑO");
        Grupo(tituloAdmin, btnInformes, btnConfig);

        var marca = new PictureBox
        {
            Dock = DockStyle.Top, Height = LogicalToDeviceUnits(100), BackColor = Tema.Lateral,
            SizeMode = PictureBoxSizeMode.Zoom, Image = Logo.Imagen(), Padding = new Padding(0, 2, 0, 14)
        };

        // El último control agregado queda más cerca del borde.
        lateral.Controls.Add(menu);
        lateral.Controls.Add(marca);

        // Barra inferior: quién está, estado de la caja y las dos acciones de la sesión.
        var barra = new Panel
        {
            Dock = DockStyle.Bottom, Height = LogicalToDeviceUnits(68), BackColor = Tema.Lateral,
            Padding = new Padding(16, 0, 16, 0)
        };
        barra.Paint += (_, e) =>
        {
            using var lapiz = new Pen(Color.FromArgb(51, 51, 51));
            e.Graphics.DrawLine(lapiz, 0, 0, barra.Width, 0);
        };
        var textos = new FlowLayoutPanel
        {
            AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            Margin = new Padding(12, 0, 16, 0), BackColor = Tema.Lateral
        };
        textos.Controls.Add(lblQuien);
        textos.Controls.Add(lblDetalle);
        pastillaCaja.Height = LogicalToDeviceUnits(32);
        pastillaCaja.Margin = new Padding(0, LogicalToDeviceUnits(18), 14, 0);
        avatar.Size = new Size(LogicalToDeviceUnits(42), LogicalToDeviceUnits(42));
        avatar.Margin = new Padding(0, LogicalToDeviceUnits(13), 0, 0);
        textos.Margin = new Padding(12, LogicalToDeviceUnits(12), 16, 0);
        var izquierda = new FlowLayoutPanel
        {
            Dock = DockStyle.Left, AutoSize = true, WrapContents = false, BackColor = Tema.Lateral
        };
        izquierda.Controls.Add(avatar);
        izquierda.Controls.Add(textos);
        izquierda.Controls.Add(pastillaCaja);
        btnSesion.Size = new Size(LogicalToDeviceUnits(190), LogicalToDeviceUnits(42));
        btnCaja.Size = new Size(LogicalToDeviceUnits(150), LogicalToDeviceUnits(42));
        btnSesion.Margin = new Padding(0, 0, 10, 0);
        btnCaja.Margin = Padding.Empty;
        foreach (var b in new[] { btnSesion, btnCaja })
        {
            b.Radio = 10; b.BackColor = Tema.Lateral; b.ForeColor = Tema.Texto;
            b.Borde = Color.FromArgb(119, 119, 119); b.Font = Tema.Letra(10);
        }
        var derecha2 = new FlowLayoutPanel
        {
            Dock = DockStyle.Right, AutoSize = true, WrapContents = false, BackColor = Tema.Lateral,
            Padding = new Padding(0, LogicalToDeviceUnits(13), 0, 0)
        };
        derecha2.Controls.Add(btnSesion);
        derecha2.Controls.Add(btnCaja);
        barra.Controls.Add(derecha2);
        barra.Controls.Add(izquierda);

        Tema.Grilla(grilla);

        var encabezado = new Panel { Dock = DockStyle.Top, Height = LogicalToDeviceUnits(52) };
        encabezado.Controls.Add(new Label
            { Text = "Productos", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = Tema.Letra(17, true) });

        var buscador = new FlowLayoutPanel { Dock = DockStyle.Top, Height = LogicalToDeviceUnits(66), WrapContents = false };
        var campo = new CampoRedondo(txtBuscar, "Ctrl+F")
            { Width = LogicalToDeviceUnits(460), Height = LogicalToDeviceUnits(54), Margin = new Padding(0, 4, 0, 0) };
        buscador.Controls.Add(campo);
        buscador.Controls.Add(chkBajas);

        var acciones = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 4) };
        acciones.Controls.AddRange(new Control[]
            { btnNuevo, btnIngresar, btnEditar, btnPrecio, btnPorcentaje, btnAjustar, btnEstado, btnEliminar });
        btnEliminar.Visible = false;   // solo se ve en la lista de dados de baja

        pagina.Controls.Add(Seccion.Tarjeta(grilla));
        pagina.Controls.Add(buscador);
        pagina.Controls.Add(lblNota);
        pagina.Controls.Add(acciones);
        pagina.Controls.Add(encabezado);
        contenido.Controls.Add(pagina);

        Controls.Add(contenido);
        Controls.Add(lateral);
        Controls.Add(barra);
        Marcar(btnProductos);
    }

    // Muestra una de las tres cosas que puede haber a la derecha del menú.
    private void Ver(Control actual, BotonRedondo boton)
    {
        pagina.Visible = actual == pagina;
        if (venta != null) venta.Visible = actual == venta;
        actual.BringToFront();
        Marcar(boton);
    }

    // La venta se muestra dentro de la ventana principal.
    private void MostrarVenta() => Ejecutar(() =>
    {
        if (venta == null && !Caja.EstaAbierta())
        {
            MostrarSeccion(() => new VenderCajaCerrada(() => Ejecutar(AbrirOCerrarCaja)), btnVender);
            return;
        }
        CerrarSeccion();
        if (venta == null)
        {
            var nueva = new FormVenta
                { TopLevel = false, FormBorderStyle = FormBorderStyle.None, Dock = DockStyle.Fill };
            contenido.Controls.Add(nueva);
            nueva.Show();
            nueva.BringToFront();
            if (!nueva.Iniciar())
            {
                contenido.Controls.Remove(nueva);
                nueva.Dispose();
                Ver(pagina, btnProductos);
                return;
            }
            venta = nueva;
            venta.SesionCambiada += () => Ejecutar(ActualizarBotonCaja);
        }
        Ver(venta, btnVender);
        venta.EnfocarBusqueda();
    });

    /// Descarta la venta. Devuelve false si hay una sin confirmar y no se quiere descartar.
    private bool CerrarVenta()
    {
        if (venta == null) return true;
        if (!venta.PuedeSalir()) return false;
        contenido.Controls.Remove(venta);
        venta.Dispose();
        venta = null;
        if (seccion == null) Ver(pagina, btnProductos);
        return true;
    }

    private void IrAProductos()
    {
        if (!CerrarVenta()) return;
        CerrarSeccion();
        Ver(pagina, btnProductos);
        Cargar();   // actualiza el stock
        txtBuscar.Focus();
    }

    // Las otras secciones también se muestran dentro de la ventana principal.
    private void MostrarSeccion(Func<Form> crear, BotonRedondo boton) => Ejecutar(() =>
    {
        CerrarSeccion();
        var nueva = crear();
        nueva.TopLevel = false;
        nueva.FormBorderStyle = FormBorderStyle.None;
        nueva.Dock = DockStyle.Fill;
        contenido.Controls.Add(nueva);
        seccion = nueva;
        nueva.Show();
        Ver(nueva, boton);
        if (nueva is Seccion s) s.Enfocar();
        else nueva.SelectNextControl(nueva, true, true, true, false);
    });

    // Al salir de una sección se actualiza lo que haya podido cambiar.
    private void CerrarSeccion()
    {
        if (seccion == null) return;
        contenido.Controls.Remove(seccion);
        seccion.Dispose();
        seccion = null;
        Ejecutar(() =>
        {
            Sesion.Revisar();
            ActualizarBotonCaja();
            venta?.Actualizar();
        });
        Cargar();
    }

    private static void Desplegar(Button boton, params (string Texto, Action Accion)[] opciones)
    {
        var menu = new ContextMenuStrip { Font = Tema.Letra(11) };
        foreach (var o in opciones) menu.Items.Add(o.Texto, null, (_, _) => o.Accion());
        menu.Show(boton, new Point(boton.Width, 0));
    }

    public FormProductos()
    {
        Text = "La Mendocina - Almacén & Fiambrería";
        // Mismo ícono del programa en la barra de tareas y la ventana (si el .exe lo tiene).
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        Size = new Size(1200, 700);
        MinimumSize = new Size(1000, 640);
        StartPosition = FormStartPosition.CenterScreen;
        WindowState = FormWindowState.Maximized;
        BackColor = Tema.Fondo;
        ForeColor = Tema.Texto;
        ArmarPantalla();

        txtBuscar.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Cargar(true);
            txtBuscar.SelectAll();
        };
        chkBajas.CheckedChanged += (_, _) =>
        {
            bool bajas = chkBajas.Checked;
            btnEstado.Text = bajas ? "Reactivar" : "Dar de baja";
            btnEstado.Atajo = bajas ? "" : "Supr";
            btnEliminar.Visible = bajas;
            btnAjustar.Enabled = btnEditar.Enabled = btnPrecio.Enabled = btnPorcentaje.Enabled = !bajas;
            Cargar();
        };
        btnVender.Click += (_, _) => { MostrarVenta(); Ejecutar(ActualizarBotonCaja); };
        btnCaja.Click += (_, _) => Ejecutar(AbrirOCerrarCaja);
        btnSesion.Click += (_, _) => Ejecutar(() =>
        {
            if (!Sesion.Iniciar(this)) return;
            ActualizarBotonCaja();
            venta?.Actualizar();
        });
        btnProductos.Click += (_, _) => IrAProductos();
        btnVentas.Click += (_, _) => MostrarSeccion(() => new FormHistorial(), btnVentas);
        btnCombos.Click += (_, _) => MostrarSeccion(() => new FormCombos(), btnCombos);
        btnProveedores.Click += (_, _) => MostrarSeccion(() => new FormProveedores(), btnProveedores);
        btnCuentas.Click += (_, _) => MostrarSeccion(() => new FormCuentas(), btnCuentas);
        btnVendedores.Click += (_, _) => MostrarSeccion(() => new FormVendedores(), btnVendedores);
        btnInformes.Click += (_, _) => MostrarSeccion(
            () => new FormInformes(() => Ejecutar(ImprimirReposicion), () => Ejecutar(EnviarReposicionASlack)), btnInformes);
        btnConfig.Click += (_, _) => Desplegar(btnConfig,
            ("Ajustes (PIN del dueño)", () => Ejecutar(() =>
            {
                if (!CerrarVenta()) return;   // puede cambiar la base o el número de caja
                if (FormConfiguracion.PedirPermiso(this))
                    MostrarSeccion(() => new FormConfiguracion(), btnConfig);
            })),
            ("Copia de seguridad", () => Respaldo.HacerConAviso(this)),
            ("Restaurar copia", () => Ejecutar(() =>
            {
                if (!CerrarVenta()) return;
                CerrarSeccion();
                Ver(pagina, btnProductos);
                Respaldo.Restaurar(this);
                Cargar();
            })),
            ("Estado de Slack", MostrarSlack));
        reloj.Tick += async (_, _) =>
        {
            Slack.EnviarEnSegundoPlano();   // reintenta cada minuto
            try { await Task.Run(Facturacion.ReintentarPendientesAsync); } catch { }
            MostrarPendientesArca();
        };
        reloj.Start();
        Slack.EnviarEnSegundoPlano();
        vigia.Tick += async (_, _) => await VigilarConexion();
        vigia.Start();
        FormClosing += (_, e) =>
        {
            // Con la caja abierta no se puede cerrar el programa (sí si Windows se apaga o se pierde la conexión).
            if (e.CloseReason == CloseReason.UserClosing)
            {
                bool abierta;
                try { abierta = Caja.EstaAbierta(); } catch { abierta = false; }
                if (abierta)
                {
                    e.Cancel = true;
                    MessageBox.Show(this, "La caja está abierta. Cerrala antes de salir del programa.",
                        "Caja abierta", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
            }
            if (venta != null && !venta.PuedeSalir()) e.Cancel = true;
        };
        btnNuevo.Click += (_, _) => Abrir(new FormNuevoProducto());
        btnEditar.Click += (_, _) => Ejecutar(EditarProducto);
        btnPrecio.Click += (_, _) => Ejecutar(() => CambiarPrecios(false));
        btnPorcentaje.Click += (_, _) => Ejecutar(() => CambiarPrecios(true));
        btnAjustar.Click += (_, _) => Ejecutar(AjustarStock);
        btnEstado.Click += (_, _) => Ejecutar(CambiarEstado);
        btnEliminar.Click += (_, _) => Ejecutar(EliminarProducto);
        btnIngresar.Click += (_, _) => Ejecutar(IngresarStock);
        btnMovimientos.Click += (_, _) => MostrarSeccion(() => new FormMovimientos(), btnMovimientos);
        grilla.CellFormatting += FormatearCelda;
        Shown += (_, _) => { try { Proveedores.CrearTablas(); MovimientosCaja.CrearTablas(); Cuentas.CrearTablas(); } catch { }
            try { Combos.CrearColumnas(); } catch { }
            try { SlackBot.Iniciar(); } catch { } Cargar(); Ejecutar(() =>
        {
            // Si la caja quedó abierta, hay que identificarse de nuevo.
            if (Caja.EstaAbierta() && Sesion.VendedorId == null) { Caja.AvisarSiAbierta(this); Sesion.Iniciar(this); }
            ActualizarBotonCaja();
        }); txtBuscar.Focus(); };
    }

    private void MostrarPendientesArca()
    {
        const string titulo = "La Mendocina - Almacén & Fiambrería";
        Text = Facturacion.Activa && Facturacion.Pendientes > 0
            ? $"{titulo}   |   ARCA: {Facturacion.Pendientes} pendiente(s) de registrar" : titulo;
    }

    // En la segunda caja: si se pierde la principal, espera y se reconecta.
    private async Task VigilarConexion()
    {
        if (!BaseDatos.EsRemota) return;
        vigia.Stop();
        if (!await Task.Run(BaseDatos.Disponible))
        {
            if (!FormEspera.Esperar(Form.ActiveForm ?? this))
            {
                Application.Exit();
                vigia.Start();   // por si se cancela la salida
                return;
            }
            Cargar();
            Ejecutar(ActualizarBotonCaja);
            venta?.Actualizar();
        }
        vigia.Start();
    }

    private async void MostrarSlack()
    {
        try { await Slack.MostrarEstadoAsync(this); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error"); }
    }

    // Genera el PDF y lo abre para imprimirlo desde el visor.
    private void ImprimirReposicion()
    {
        var tabla = Informes.Consultar(Informes.Reposicion, DateTime.Today, DateTime.Today);
        if (tabla.Rows.Count == 0) { MessageBox.Show(this, "No hay productos para reponer."); return; }
        string carpeta = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Almacen");
        Directory.CreateDirectory(carpeta);
        string ruta = Path.Combine(carpeta, $"Reposicion {DateTime.Now:yyyy-MM-dd HHmmss}.pdf");
        Informes.GuardarPdf(tabla, "", ruta);
        Informes.Abrir(ruta);
    }

    private void EnviarReposicionASlack()
    {
        using var conexion = BaseDatos.Abrir();
        Caja.EncolarReposicion(conexion);
        Slack.EnviarEnSegundoPlano();
        MessageBox.Show(this, "La reposición quedó en la cola de envío a Slack.");
    }

    // El mismo botón abre o cierra según el estado de la caja.
    private bool estabaAbierta;

    private void AbrirOCerrarCaja()
    {
        if (Caja.EstaAbierta())
        {
            if (!CerrarVenta()) return;
            Caja.Cerrar(this);
        }
        else Caja.Abrir(this);
        ActualizarBotonCaja();
        Cargar();
        if (seccion is VenderCajaCerrada && Caja.EstaAbierta()) MostrarVenta();   // ya se puede vender
    }

    private void ActualizarBotonCaja()
    {
        DateTime? desde = Caja.AbiertaDesde();
        bool abierta = desde != null;
        // La sesión solo se cierra cuando la caja pasa de abierta a cerrada; con la caja cerrada vence sola.
        if (!abierta && estabaAbierta) Sesion.Cerrar();
        estabaAbierta = abierta;
        btnCaja.Text = abierta ? "Cerrar caja" : "Abrir caja";
        btnSesion.Visible = true;
        btnMovimientos.Visible = abierta;
        if (!abierta && seccion is FormMovimientos) IrAProductos();
        btnSesion.Text = Sesion.VendedorId == null ? "⇄  Iniciar sesión" : "⇄  Cambiar vendedor";
        btnCaja.Borde = abierta ? Tema.Rojo : Tema.Verde;
        btnCaja.ForeColor = abierta ? Color.FromArgb(255, 138, 128) : Color.FromArgb(143, 211, 145);
        btnCaja.Font = Tema.Letra(10, true);
        string caja = Ajustes.NumeroCaja == 1 ? "Caja" : $"Caja {Ajustes.NumeroCaja}";
        bool haySesion = Sesion.VendedorId != null;
        string desdeTexto = desde is not DateTime d ? ""
            : d.Date == DateTime.Today ? $" · desde las {d:HH:mm}" : $" · desde el {d:dd/MM}";
        AplicarPermisos();
        bool arcaActiva = Facturacion.Activa;
        avatar.Mostrar(haySesion ? Sesion.Nombre : "", haySesion ? Tema.Bajo : Tema.Suave);
        lblQuien.Text = haySesion ? Sesion.Nombre : "Sin vendedor";
        // Debajo del nombre: en qué modo está ARCA.
        lblDetalle.Text = !arcaActiva ? "ARCA: DESACTIVADA" : ArcaEntorno.Produccion ? "ARCA: PRODUCCIÓN" : "ARCA: PRUEBA";
        lblDetalle.ForeColor = arcaActiva ? Tema.Bajo : Tema.Suave;
        pastillaCaja.Mostrar($"●  {caja} {(abierta ? "abierta" + desdeTexto : "cerrada")}",
            abierta ? Tema.Verde : Tema.Rojo, abierta ? Color.FromArgb(31, 51, 36) : Color.FromArgb(58, 31, 31));
        ayuda.SetToolTip(pastillaCaja,
            !arcaActiva ? "ARCA: DESACTIVADA" : ArcaEntorno.Produccion ? "ARCA: PRODUCCIÓN" : "ARCA: PRUEBA");
    }

    private void EditarProducto()
    {
        var f = Uno();
        if (f != null) Abrir(new FormNuevoProducto((int)f["id"]));
    }

    /// Lo que solo puede hacer el dueño se ve únicamente con la cuenta especial del dueño.
    private bool? eraDueño;

    private void AplicarPermisos()
    {
        bool dueño = Sesion.EsDueño;
        foreach (Control c in new Control[]
                 { btnInformes, btnConfig, btnEditar, btnPrecio, btnPorcentaje, btnAjustar, btnEstado, chkBajas })
            c.Visible = dueño;
        if (tituloAdmin != null) tituloAdmin.Visible = dueño;
        lblNota.Text = dueño
            ? "Como dueño también podés editar, cambiar precios, ajustar stock y dar de baja."
            : "Podés ver, buscar, crear productos nuevos e ingresar stock. Editar, precios, ajustes y bajas son del dueño.";
        // Combos, proveedores y vendedores los ve cualquiera, pero solo el dueño los modifica.
        string ver = dueño ? "" : " (ver)";
        btnCombos.Text = "Combos / Descuentos" + ver;
        btnProveedores.Text = "Proveedores" + ver;
        btnVendedores.Text = "Vendedores" + ver;
        bool cambio = eraDueño != null && eraDueño != dueño;
        eraDueño = dueño;
        if (dueño) return;
        btnEliminar.Visible = false;
        if (chkBajas.Checked) chkBajas.Checked = false;
        if (seccion is FormInformes or FormConfiguracion || (cambio && seccion is FormVendedores or FormProveedores or FormCombos))
            IrAProductos();
    }

    private void Abrir(Form ventana)
    {
        using (ventana)
            if (ventana.ShowDialog(this) == DialogResult.OK) Cargar();
    }

    private void Ejecutar(Action accion)
    {
        try { accion(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    private List<DataRow> Seleccionados() =>
        grilla.SelectedRows.Cast<DataGridViewRow>()
              .Select(f => ((DataRowView)f.DataBoundItem!).Row).ToList();

    private DataRow? Uno()
    {
        var filas = Seleccionados();
        if (filas.Count == 1) return filas[0];
        MessageBox.Show(this, "Seleccioná un solo producto.");
        return null;
    }

    private void Cargar(bool avisarSiVacio = false) => Ejecutar(() =>
    {
        string texto = txtBuscar.Text.Trim();
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(@"
            SELECT id, codigo_barras AS ""Código"", nombre AS ""Producto"", tipo AS ""Tipo"",
                   precio AS ""Precio"", stock AS ""Stock"", stock_minimo AS ""Mínimo""
            FROM producto
            WHERE activo = @activo
              AND (@t = '' OR codigo_barras = @t OR strpos(lower(nombre), lower(@t)) > 0)
            ORDER BY nombre", conexion);
        cmd.Parameters.AddWithValue("activo", !chkBajas.Checked);
        cmd.Parameters.AddWithValue("t", texto);
        var tabla = new DataTable();
        using (var lector = cmd.ExecuteReader()) tabla.Load(lector);
        grilla.DataSource = tabla;
        grilla.Columns["id"]!.Visible = false;
        grilla.Columns["Mínimo"]!.Visible = false;
        grilla.Columns["Producto"]!.DisplayIndex = 0;
        grilla.Columns["Producto"]!.FillWeight = 220;
        grilla.Columns["Tipo"]!.DisplayIndex = 1;
        grilla.Columns["Precio"]!.DisplayIndex = 2;
        grilla.Columns["Stock"]!.DisplayIndex = 3;
        grilla.Columns["Código"]!.DisplayIndex = 4;
        grilla.Columns["Precio"]!.DefaultCellStyle.Format = "$ #,##0.00";
        grilla.Columns["Precio"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        grilla.Columns["Stock"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;

        if (avisarSiVacio && texto != "" && tabla.Rows.Count == 0)
            MessageBox.Show(this, "No se encontró ningún producto.", "Aviso");
    });

    // Muestra "14 u" o "5,000 kg" y resalta el stock bajo.
    private void FormatearCelda(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0) return;
        if (grilla.Columns[e.ColumnIndex].Name == "Tipo" && e.Value is string tipoProducto)
        {
            e.Value = tipoProducto == "UNIDAD" ? "Unidad" : "Kilo";
            e.FormattingApplied = true;
            return;
        }
        if (e.Value is not decimal valor) return;
        if (grilla.Columns[e.ColumnIndex].Name != "Stock") return;
        var celdas = grilla.Rows[e.RowIndex].Cells;
        e.Value = celdas["Tipo"].Value as string == "UNIDAD" ? $"{valor:0} u" : $"{valor:0.000} kg";
        if (celdas["Mínimo"].Value is decimal minimo && valor <= minimo)
        {
            e.Value += "  · bajo";
            e.CellStyle!.ForeColor = Tema.Bajo;
        }
        e.FormattingApplied = true;
    }

    // Corrige errores: se indica cuánto hay realmente.
    private void IngresarStock()
    {
        using var f = new FormIngresoStock();
        if (f.ShowDialog(this) == DialogResult.OK) Cargar();
    }

    private void AjustarStock()
    {
        var fila = Uno();
        if (fila == null) return;
        // Cambiar el stock directamente es solo del dueño: pide su PIN.
        using (var pin = BaseDatos.Abrir())
            if (!Dialogos.ValidarPin(this, pin)) return;
        bool unidad = (string)fila["Tipo"] == "UNIDAD";
        decimal anterior = (decimal)fila["Stock"];
        string medida = unidad ? "u" : "kg";
        string formato = unidad ? "0" : "0.000";

        var nuevo = Dialogos.PedirNumero(this, "Ajustar stock",
            $"{fila["Producto"]}: hay cargado {anterior.ToString(formato)} {medida}. Escribí la cantidad correcta (total).",
            unidad ? 0 : 3, 0, anterior, esCantidad: true);
        if (nuevo == null || nuevo == anterior) return;

        if (MessageBox.Show(this,
                $"El stock pasará de {anterior.ToString(formato)} a {nuevo.Value.ToString(formato)} {medida}.",
                "¿Confirmar ajuste?", MessageBoxButtons.YesNo) != DialogResult.Yes) return;

        using var conexion = BaseDatos.Abrir();
        using var transaccion = conexion.BeginTransaction();
        using var cmd = new NpgsqlCommand(
            "UPDATE producto SET stock = @nuevo WHERE id = @id AND stock = @anterior", conexion, transaccion);
        cmd.Parameters.AddWithValue("nuevo", nuevo.Value);
        cmd.Parameters.AddWithValue("anterior", anterior);
        cmd.Parameters.AddWithValue("id", (int)fila["id"]);
        if (cmd.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("El stock cambió mientras tanto. Volvé a buscar e intentá otra vez.");

        using var movimiento = new NpgsqlCommand(
            "INSERT INTO movimiento_stock (producto_id, tipo, cantidad) VALUES (@id, 'AJUSTE', @diferencia)",
            conexion, transaccion);
        movimiento.Parameters.AddWithValue("id", (int)fila["id"]);
        movimiento.Parameters.AddWithValue("diferencia", nuevo.Value - anterior);
        movimiento.ExecuteNonQuery();
        Slack.Aviso(conexion, transaccion, "productos",
            $"*Ajuste de stock* · {fila["Producto"]} · {anterior.ToString(formato)} → {nuevo.Value.ToString(formato)} {medida}" +
            $" ({nuevo.Value - anterior:+0.###;-0.###}) · con PIN del dueño", "#ffd54f");
        transaccion.Commit();
        Slack.EnviarEnSegundoPlano();
        Cargar();
    }

    private void CambiarPrecios(bool porPorcentaje)
    {
        var filas = porPorcentaje ? Seleccionados() : new List<DataRow>();
        if (!porPorcentaje)
        {
            var fila = Uno();
            if (fila == null) return;
            filas.Add(fila);
        }
        if (filas.Count == 0) { MessageBox.Show(this, "Seleccioná los productos."); return; }
        if (!Sesion.Requerir(this)) return;

        var dato = porPorcentaje
            ? Dialogos.PedirNumero(this, "Cambiar precios",
                "Porcentaje (10 sube 10 %, -10 baja 10 %). Usá Ctrl + clic para elegir varios.", 2, -99)
            : Dialogos.PedirNumero(this, "Cambiar precio", $"Nuevo precio de {filas[0]["Producto"]}", 2);
        if (dato == null || dato == 0) return;

        var cambios = filas.Select(f =>
        {
            decimal anterior = (decimal)f["Precio"];
            decimal nuevo = porPorcentaje
                ? Math.Round(anterior * (1 + dato.Value / 100), 2, MidpointRounding.AwayFromZero)
                : dato.Value;
            return (Id: (int)f["id"], Nombre: (string)f["Producto"], Anterior: anterior, Nuevo: nuevo);
        }).ToList();

        if (cambios.Any(c => c.Nuevo <= 0)) { MessageBox.Show(this, "El precio debe ser mayor a cero."); return; }

        string resumen = string.Join("\n", cambios.Take(15).Select(c => $"{c.Nombre}: {c.Anterior:N2} → {c.Nuevo:N2}"));
        if (cambios.Count > 15) resumen += $"\n... y {cambios.Count - 15} más";
        if (MessageBox.Show(this, resumen, "¿Confirmar precios?", MessageBoxButtons.YesNo) != DialogResult.Yes) return;

        using var conexion = BaseDatos.Abrir();
        if (!Dialogos.ValidarPin(this, conexion)) return;
        using var transaccion = conexion.BeginTransaction();
        foreach (var c in cambios)
        {
            // Si otra caja cambió el precio mientras tanto, se cancela todo.
            using var cmd = new NpgsqlCommand(
                "UPDATE producto SET precio = @nuevo WHERE id = @id AND precio = @anterior",
                conexion, transaccion);
            cmd.Parameters.AddWithValue("nuevo", c.Nuevo);
            cmd.Parameters.AddWithValue("id", c.Id);
            cmd.Parameters.AddWithValue("anterior", c.Anterior);
            if (cmd.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Un precio cambió mientras tanto. Volvé a buscar e intentá otra vez.");

            using var historial = new NpgsqlCommand(
                "INSERT INTO historial_precio (producto_id, precio_anterior, precio_nuevo) VALUES (@id, @anterior, @nuevo)",
                conexion, transaccion);
            historial.Parameters.AddWithValue("id", c.Id);
            historial.Parameters.AddWithValue("anterior", c.Anterior);
            historial.Parameters.AddWithValue("nuevo", c.Nuevo);
            historial.ExecuteNonQuery();
        }
        if (cambios.Count == 1)
        {
            var c = cambios[0];
            Slack.Aviso(conexion, transaccion, "productos",
                $"*Cambio de precio* · {c.Nombre} · ${c.Anterior:N2} → ${c.Nuevo:N2} ({(c.Nuevo - c.Anterior) / c.Anterior * 100:+0.#;-0.#} %) · {Sesion.Nombre} (con PIN del dueño)",
                "#ffa726");
        }
        else
        {
            Slack.Aviso(conexion, transaccion, "productos",
                $"*Cambio de precios* · {cambios.Count} productos ({dato.Value:+0.##;-0.##} %) · {Sesion.Nombre} (con PIN del dueño)",
                "#ffa726", string.Join("\n", cambios.Select(c => $"{c.Nombre}: ${c.Anterior:N2} → ${c.Nuevo:N2}")));
        }
        transaccion.Commit();
        Slack.EnviarEnSegundoPlano();
        Cargar();
    }

    // Borra un producto dado de baja, solo si nunca se vendió ni está en un combo.
    private void EliminarProducto()
    {
        var fila = Uno();
        if (fila == null) return;
        int id = (int)fila["id"];
        string nombre = (string)fila["Producto"];
        if (MessageBox.Show(this, $"¿Eliminar definitivamente {nombre}?\nNo se puede deshacer.", "Eliminar producto",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

        using var conexion = BaseDatos.Abrir();
        if (!Dialogos.ValidarPin(this, conexion)) return;

        using var transaccion = conexion.BeginTransaction();
        bool Existe(string sql)
        {
            using var c = new NpgsqlCommand(sql, conexion, transaccion);
            c.Parameters.AddWithValue("id", id);
            return (bool)c.ExecuteScalar()!;
        }
        if (Existe("SELECT EXISTS (SELECT 1 FROM detalle_venta WHERE producto_id = @id)"))
        {
            MessageBox.Show(this, $"{nombre} tiene ventas registradas: no se puede eliminar para no alterar el historial.\nQueda dado de baja.",
                "No se puede eliminar", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (Existe("SELECT EXISTS (SELECT 1 FROM combo_item WHERE producto_id = @id)"))
        {
            MessageBox.Show(this, $"{nombre} forma parte de un combo. Sacalo del combo (o eliminá el combo) y probá de nuevo.",
                "No se puede eliminar", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        foreach (var sql in new[]
        {
            "DELETE FROM movimiento_stock WHERE producto_id = @id",
            "DELETE FROM historial_precio WHERE producto_id = @id",
            "DELETE FROM producto WHERE id = @id"
        })
        {
            using var cmd = new NpgsqlCommand(sql, conexion, transaccion);
            cmd.Parameters.AddWithValue("id", id);
            cmd.ExecuteNonQuery();
        }
        transaccion.Commit();
        Slack.Registrar("productos", $"*Producto ELIMINADO* · {nombre} · con PIN del dueño", "#ef5350");
        Cargar();
    }

    private void CambiarEstado()
    {
        var fila = Uno();
        if (fila == null) return;
        bool reactivar = chkBajas.Checked;
        string accion = reactivar ? "reactivar" : "dar de baja";
        if (MessageBox.Show(this, $"¿Querés {accion} {fila["Producto"]}?", "Confirmar",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        using var conexion = BaseDatos.Abrir();
        // Dar de baja o reactivar un producto es solo del dueño.
        if (!Dialogos.ValidarPin(this, conexion)) return;
        using var cmd = new NpgsqlCommand("UPDATE producto SET activo = @a WHERE id = @id", conexion);
        cmd.Parameters.AddWithValue("a", reactivar);
        cmd.Parameters.AddWithValue("id", (int)fila["id"]);
        cmd.ExecuteNonQuery();
        Slack.Aviso(conexion, null, "productos",
            $"*Producto {(reactivar ? "reactivado" : "dado de baja")}* · {fila["Producto"]} · con PIN del dueño",
            reactivar ? "#66bb6a" : "#ef5350");
        Slack.EnviarEnSegundoPlano();
        Cargar();
    }

    // Atajos de la lista de productos (en la pantalla de venta los maneja la propia venta).
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (venta == null && pagina.Visible)
        {
            if (keyData == (Keys.Control | Keys.Shift | Keys.F12)) { Ejecutar(() => Restablecer.Ejecutar(this)); return true; }
            if (keyData == (Keys.Control | Keys.F)) { txtBuscar.Focus(); txtBuscar.SelectAll(); return true; }
            if (Atajos.Probar(this, keyData, (Keys.Insert, btnNuevo), (Keys.F5, btnIngresar))) return true;
            if (Sesion.EsDueño)   // lo demás es del dueño (también son botones)
            {
                bool bajas = chkBajas.Checked;
                if (keyData == Keys.F2 && !bajas) { Ejecutar(EditarProducto); return true; }
                if (keyData == Keys.F3 && !bajas) { Ejecutar(AjustarStock); return true; }
                if (keyData == Keys.F4 && !bajas) { Ejecutar(() => CambiarPrecios(false)); return true; }
                if (keyData == Keys.Delete && grilla.Focused && !Atajos.EnTexto(this))
                { Ejecutar(bajas ? EliminarProducto : CambiarEstado); return true; }
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}

/// "Vender" con la caja cerrada: avisa y deja abrirla desde ahí (como en la maqueta).
internal class VenderCajaCerrada : Seccion
{
    public VenderCajaCerrada(Action abrir) : base("Vender")
    {
        var abrirCaja = Tema.Boton("Abrir caja", true);
        abrirCaja.Click += (_, _) => abrir();
        var aviso = new Label
        {
            Text = "La caja está cerrada. Para vender hay que abrirla.", AutoSize = true,
            ForeColor = Tema.Suave, Font = Tema.Letra(10.5f), Margin = new Padding(0, 0, 0, 12)
        };
        var tarjeta = new TarjetaRedonda { Dock = DockStyle.Top, Height = LogicalToDeviceUnits(130), Padding = new Padding(28) };
        var pila = new FlowLayoutPanel
            { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Tema.Panel };
        pila.Controls.Add(aviso);
        pila.Controls.Add(abrirCaja);
        tarjeta.Controls.Add(pila);
        var contenido = new Panel { Dock = DockStyle.Fill };
        contenido.Controls.Add(tarjeta);
        Armar(contenido);
        Shown += (_, _) => abrirCaja.Focus();
    }
}
