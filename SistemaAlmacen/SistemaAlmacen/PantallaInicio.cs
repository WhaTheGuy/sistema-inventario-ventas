using System.Globalization;

namespace SistemaAlmacen;

/// Bienvenida a pantalla completa: elegir vendedor, PIN y efectivo inicial, todo con Enter.
/// Si la caja ya estaba abierta, solo pide vendedor y PIN.
internal class PantallaInicio : UserControl
{
    private enum Paso { Bienvenida, Vendedores, Pin, Efectivo }

    private readonly Action<bool> terminar;   // true = entrar a vender; false = administrar
    private readonly DateTime? abiertaDesde;  // null = la caja está cerrada
    private readonly Image logo = Logo.Imagen();
    private readonly FlowLayoutPanel columna = Columna(Tema.Fondo);
    private readonly Label lblCaja = new() { AutoSize = true, ForeColor = Tema.Suave };
    private readonly Label lblFecha = new() { AutoSize = true, ForeColor = Tema.Suave };
    private readonly System.Windows.Forms.Timer reloj = new() { Interval = 15_000 };
    private readonly List<BotonRedondo> botonesVendedor = new();
    private List<(int Id, string Nombre)> vendedores = new();
    private (int Id, string Nombre) elegido;
    private Label? lblSaludo;
    private Control? foco;
    private Paso paso;
    private bool listo;

    public PantallaInicio(DateTime? abiertaDesde, bool directoAVendedores, Action<bool> terminar)
    {
        this.abiertaDesde = abiertaDesde;
        this.terminar = terminar;
        Dock = DockStyle.Fill;
        BackColor = Tema.Fondo;
        ForeColor = Tema.Texto;
        Font = Tema.Letra(10);

        var administrar = Tema.Boton("Administrar");
        administrar.ForeColor = Tema.Suave;
        administrar.Click += (_, _) => Terminar(false);
        Resaltar(administrar);

        Controls.Add(columna);
        Controls.Add(lblCaja);
        Controls.Add(lblFecha);
        Controls.Add(administrar);

        void Acomodar()
        {
            int margen = LogicalToDeviceUnits(28);
            columna.Location = new Point(Math.Max(0, (Width - columna.Width) / 2),
                                         Math.Max(0, (Height - LogicalToDeviceUnits(60) - columna.Height) / 2));
            lblCaja.Location = new Point(margen, Height - margen - lblCaja.Height);
            lblFecha.Location = new Point(Width - margen - lblFecha.Width, Height - margen - lblFecha.Height);
            administrar.Location = new Point((Width - administrar.Width) / 2, Height - margen / 2 - administrar.Height);
        }
        Resize += (_, _) => Acomodar();
        columna.SizeChanged += (_, _) => Acomodar();
        lblFecha.SizeChanged += (_, _) => Acomodar();

        string caja = Ajustes.NumeroCaja == 1 ? "Caja" : $"Caja {Ajustes.NumeroCaja}";
        lblCaja.Text = $"{caja} · {(abiertaDesde == null ? "cerrada" : "abierta")}";
        ActualizarReloj();
        reloj.Tick += (_, _) => ActualizarReloj();
        reloj.Start();

        if (directoAVendedores) MostrarVendedores();
        else MostrarBienvenida();
        Acomodar();
    }

    public void Enfocar() => foco?.Focus();

    private static string Saludo() => DateTime.Now.Hour switch
    {
        >= 6 and < 13 => "¡Buen día!",
        >= 13 and < 20 => "¡Buenas tardes!",
        _ => "¡Buenas noches!"
    };

    private void ActualizarReloj()
    {
        string texto = DateTime.Now.ToString("dddd d 'de' MMMM · HH:mm", new CultureInfo("es-AR"));
        lblFecha.Text = char.ToUpper(texto[0]) + texto[1..];
        if (lblSaludo is { IsDisposed: false }) lblSaludo.Text = Saludo();
    }

    // ---------- armado de cada paso ----------

    private static FlowLayoutPanel Columna(Color fondo) => new()
    {
        AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
        WrapContents = false, BackColor = fondo, Margin = Padding.Empty
    };

    private static Label Texto(string texto, float tamaño, Color color, bool negrita = false, int abajo = 10) => new()
    {
        Text = texto, AutoSize = true, ForeColor = color, Font = Tema.Letra(tamaño, negrita),
        Anchor = AnchorStyles.None, Margin = new Padding(0, 0, 0, abajo), UseMnemonic = false
    };

    private void Limpiar(Paso nuevo, int anchoLogo)
    {
        paso = nuevo;
        foco = null;
        lblSaludo = null;
        botonesVendedor.Clear();
        while (columna.Controls.Count > 0)
        {
            var c = columna.Controls[0];
            columna.Controls.RemoveAt(0);
            c.Dispose();
        }
        columna.Controls.Add(new PictureBox
        {
            Image = logo, SizeMode = PictureBoxSizeMode.Zoom, Anchor = AnchorStyles.None,
            Size = new Size(LogicalToDeviceUnits(anchoLogo), LogicalToDeviceUnits(anchoLogo / 2)),
            Margin = new Padding(0, 0, 0, LogicalToDeviceUnits(28))
        });
    }

    private FlowLayoutPanel NuevaTarjeta()
    {
        var tarjeta = new TarjetaRedonda
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.None,
            Padding = new Padding(LogicalToDeviceUnits(28)), Margin = Padding.Empty
        };
        var dentro = Columna(Tema.Panel);
        dentro.Location = new Point(tarjeta.Padding.Left, tarjeta.Padding.Top);
        dentro.MinimumSize = new Size(LogicalToDeviceUnits(360), 0);
        tarjeta.Controls.Add(dentro);
        columna.Controls.Add(tarjeta);
        return dentro;
    }

    private BotonRedondo Boton(string texto, int alto, bool verde = false)
    {
        var boton = Tema.Boton(texto);
        boton.Size = new Size(LogicalToDeviceUnits(360), LogicalToDeviceUnits(alto));
        boton.Margin = new Padding(0, 0, 0, LogicalToDeviceUnits(8));
        boton.Anchor = AnchorStyles.None;
        if (verde)
        {
            boton.BackColor = Tema.Verde;
            boton.ForeColor = Color.Black;
            boton.Borde = Color.Empty;
            boton.Font = Tema.Letra(16, true);
        }
        Resaltar(boton);
        return boton;
    }

    // Marca con un borde el botón donde está parado el teclado.
    private static void Resaltar(BotonRedondo boton)
    {
        var normal = boton.Borde;
        boton.GotFocus += (_, _) => { boton.Borde = boton.BackColor == Tema.Verde ? Color.White : Tema.Verde; boton.Invalidate(); };
        boton.LostFocus += (_, _) => { boton.Borde = normal; boton.Invalidate(); };
    }

    private void Poner(Control primero)
    {
        foco = primero;
        if (IsHandleCreated) BeginInvoke(new Action(() => foco?.Focus()));
    }

    // Se cambia de paso después de terminar el evento actual (se destruyen sus controles).
    private void Ir(Action armar) => BeginInvoke(armar);

    private void MostrarBienvenida()
    {
        Limpiar(Paso.Bienvenida, 340);
        lblSaludo = Texto(Saludo(), 30, Color.White, true, 8);
        columna.Controls.Add(lblSaludo);
        columna.Controls.Add(Texto(abiertaDesde is DateTime d
            ? $"La caja está abierta desde el {d:dd/MM} a las {d:HH:mm}. Identificate para continuar."
            : "Para empezar a vender, abrí la caja.", 13, Tema.Suave, abajo: 32));
        var boton = Boton(abiertaDesde == null ? "Abrir caja  (Enter)" : "Continuar  (Enter)", 64, verde: true);
        boton.Click += (_, _) => Ir(MostrarVendedores);
        columna.Controls.Add(boton);
        Poner(boton);
    }

    private void MostrarVendedores()
    {
        try { vendedores = Sesion.Activos(); }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            if (paso != Paso.Bienvenida || columna.Controls.Count == 0) MostrarBienvenida();
            return;
        }
        Limpiar(Paso.Vendedores, 200);
        var tarjeta = NuevaTarjeta();
        tarjeta.Controls.Add(Texto(abiertaDesde == null ? "¿Quién abre la caja?" : "¿Quién está en la caja?",
            18, Color.White, true, 16));
        if (vendedores.Count == 0)
        {
            tarjeta.Controls.Add(Texto("Todavía no hay vendedores.\nTocá Administrar para agregarlos.", 11, Tema.Suave));
            return;
        }

        var lista = Columna(Tema.Panel);
        for (int i = 0; i < vendedores.Count; i++)
        {
            var vendedor = vendedores[i];
            var boton = Boton(i < 9 ? $"{i + 1}     {vendedor.Nombre}" : vendedor.Nombre, 56);
            boton.TextAlign = ContentAlignment.MiddleLeft;
            boton.Padding = new Padding(18, 0, 8, 0);
            boton.Font = Tema.Letra(13, true);
            boton.Click += (_, _) => { elegido = vendedor; Ir(MostrarPin); };
            botonesVendedor.Add(boton);
            lista.Controls.Add(boton);
        }
        // Con muchos vendedores, la lista se desplaza.
        if (vendedores.Count > 5)
        {
            lista.AutoSize = false;
            lista.AutoScroll = true;
            lista.Size = new Size(LogicalToDeviceUnits(360) + SystemInformation.VerticalScrollBarWidth,
                                  LogicalToDeviceUnits(64 * 5));
        }
        tarjeta.Controls.Add(lista);
        tarjeta.Controls.Add(Texto("Clic, o flechas y Enter", 9, Tema.Suave, abajo: 0));
        Poner(botonesVendedor[0]);
    }

    private void MostrarPin()
    {
        Limpiar(Paso.Pin, 200);
        var tarjeta = NuevaTarjeta();
        tarjeta.Controls.Add(Texto(elegido.Nombre, 18, Color.White, true, 10));
        tarjeta.Controls.Add(Texto("Escribí tu PIN y apretá Enter", 10.5f, Tema.Suave));
        var pin = new TextBox
        {
            UseSystemPasswordChar = true, MaxLength = 8, TextAlign = HorizontalAlignment.Center,
            Font = Tema.Letra(22), Width = LogicalToDeviceUnits(360), Anchor = AnchorStyles.None,
            BackColor = Tema.Fondo, ForeColor = Tema.Texto, BorderStyle = BorderStyle.FixedSingle
        };
        var aviso = Texto(" ", 10, Tema.Bajo);
        pin.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            try
            {
                using var conexion = BaseDatos.Abrir();
                bool? correcto = Dialogos.PinCorrecto(conexion, elegido.Id, pin.Text);
                if (correcto != true)
                {
                    aviso.Text = correcto == null
                        ? "Ese vendedor no tiene PIN o está inactivo." : "PIN incorrecto. Probá de nuevo.";
                    System.Media.SystemSounds.Exclamation.Play();
                    pin.Clear();
                    return;
                }
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error"); return; }
            if (abiertaDesde == null) Ir(MostrarEfectivo);
            else
            {
                Sesion.Entrar(elegido.Id, elegido.Nombre);
                Terminar(true);
            }
        };
        var volver = Boton("Cambiar vendedor  (Esc)", 40);
        volver.Click += (_, _) => Ir(MostrarVendedores);
        tarjeta.Controls.Add(pin);
        tarjeta.Controls.Add(aviso);
        tarjeta.Controls.Add(volver);
        Poner(pin);
    }

    private void MostrarEfectivo()
    {
        Limpiar(Paso.Efectivo, 200);
        var tarjeta = NuevaTarjeta();
        tarjeta.Controls.Add(Texto(elegido.Nombre, 18, Color.White, true, 10));
        tarjeta.Controls.Add(Texto("Efectivo inicial en la caja", 10.5f, Tema.Suave));
        var efectivo = new NumericUpDown
        {
            DecimalPlaces = 2, Maximum = 100_000_000, TextAlign = HorizontalAlignment.Center,
            Font = Tema.Letra(22), Width = LogicalToDeviceUnits(360), Anchor = AnchorStyles.None,
            BackColor = Tema.Fondo, ForeColor = Tema.Texto, BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 0, 0, 16)
        };
        efectivo.Enter += (_, _) => efectivo.Select(0, efectivo.Text.Length);   // escribir reemplaza el 0
        var abrir = Boton("Abrir caja  (Enter)", 56, verde: true);
        var volver = Boton("Volver  (Esc)", 40);
        void Abrir()
        {
            if (listo) return;
            try
            {
                // La sesión va antes: la base anota qué vendedor abrió la caja.
                Sesion.Entrar(elegido.Id, elegido.Nombre);
                Caja.RegistrarApertura(efectivo.Value);
            }
            catch (Exception ex)
            {
                Sesion.Cerrar();
                MessageBox.Show(this, ex.Message, "No se pudo abrir la caja");
                return;
            }
            Terminar(true);
        }
        efectivo.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Abrir();
        };
        abrir.Click += (_, _) => Abrir();
        volver.Click += (_, _) => Ir(MostrarVendedores);
        tarjeta.Controls.Add(efectivo);
        tarjeta.Controls.Add(abrir);
        tarjeta.Controls.Add(volver);
        Poner(efectivo);
    }

    private void Terminar(bool aVender)
    {
        if (listo) return;
        listo = true;
        terminar(aVender);
    }

    // ---------- teclado ----------

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && paso != Paso.Bienvenida)
        {
            Ir(paso == Paso.Vendedores ? (Action)MostrarBienvenida : MostrarVendedores);
            return true;
        }
        if (paso == Paso.Vendedores && botonesVendedor.Count > 0)
        {
            if (keyData is Keys.Up or Keys.Down)
            {
                int actual = ActiveControl is BotonRedondo b ? botonesVendedor.IndexOf(b) : -1;
                int nuevo = actual < 0 ? 0
                    : (actual + (keyData == Keys.Down ? 1 : -1) + botonesVendedor.Count) % botonesVendedor.Count;
                botonesVendedor[nuevo].Focus();
                return true;
            }
            // Las teclas 1 a 9 eligen directamente (fila de arriba o teclado numérico).
            int numero = keyData >= Keys.D1 && keyData <= Keys.D9 ? (int)keyData - (int)Keys.D1
                       : keyData >= Keys.NumPad1 && keyData <= Keys.NumPad9 ? (int)keyData - (int)Keys.NumPad1 : -1;
            if (numero >= 0 && numero < botonesVendedor.Count) { botonesVendedor[numero].PerformClick(); return true; }
        }
        if (keyData == Keys.Enter && ActiveControl is BotonRedondo boton) { boton.PerformClick(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { reloj.Dispose(); logo.Dispose(); }
        base.Dispose(disposing);
    }
}
