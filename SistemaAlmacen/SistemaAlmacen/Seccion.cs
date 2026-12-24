namespace SistemaAlmacen;

/// Base de las secciones que se muestran dentro de la ventana principal:
/// título arriba, filtros, contenido en tarjetas y botones abajo.
internal class Seccion : Form
{
    protected Seccion(string titulo)
    {
        Text = titulo;
        Tema.Ventana(this);
    }

    protected static DataGridView NuevaGrilla()
    {
        var grilla = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        };
        Tema.Grilla(grilla);
        return grilla;
    }

    public static TarjetaRedonda Tarjeta(Control contenido)
    {
        var tarjeta = new TarjetaRedonda { Dock = DockStyle.Fill, Padding = new Padding(10, 6, 10, 10) };
        tarjeta.Controls.Add(contenido);
        return tarjeta;
    }

    protected void Armar(Control contenido, Control[]? filtros = null, Control[]? acciones = null,
                         Control? principal = null, Label? dato = null, string? nota = null)
    {
        var pagina = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24, 16, 24, 16) };
        pagina.Controls.Add(contenido);   // el último agregado queda más cerca del borde

        if (filtros != null)
        {
            var barra = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 4, 0, 6) };
            barra.Controls.AddRange(filtros);
            Tema.Campos(barra);
            pagina.Controls.Add(barra);
        }

        var encabezado = new Panel { Dock = DockStyle.Top, Height = LogicalToDeviceUnits(48) };
        encabezado.Controls.Add(new Label
            { Text = Text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = Tema.Letra(17, true) });
        if (dato != null)
        {
            dato.Dock = DockStyle.Right;
            dato.AutoSize = false;
            dato.Width = LogicalToDeviceUnits(360);
            dato.TextAlign = ContentAlignment.MiddleRight;
            dato.ForeColor = Tema.Suave;
            encabezado.Controls.Add(dato);
        }
        // Como en la maqueta: título, botones, aclaración, filtros y después la lista.
        if (nota != null)
            pagina.Controls.Add(new Label
            {
                Text = nota, Dock = DockStyle.Top, Height = LogicalToDeviceUnits(30), ForeColor = Tema.Suave,
                Font = Tema.Letra(9.5f), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true
            });

        if (principal != null || acciones != null)
        {
            var botones = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 4) };
            if (principal != null) botones.Controls.Add(principal);
            if (acciones != null) botones.Controls.AddRange(acciones);
            pagina.Controls.Add(botones);
        }
        pagina.Controls.Add(encabezado);
        Controls.Add(pagina);
    }

    /// Deja el cursor en la sección para que funcionen sus atajos.
    public virtual void Enfocar() => SelectNextControl(this, true, true, true, false);
}
