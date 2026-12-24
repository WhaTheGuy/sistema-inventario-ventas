namespace SistemaAlmacen;

/// Atajos de teclado que "aprietan" un botón de la ventana.
internal static class Atajos
{
    /// true si el cursor está en un campo donde se escribe (para no pisar Suprimir, flechas, etc.).
    public static bool EnTexto(Form formulario)
    {
        Control? c = formulario;
        while (c is ContainerControl cc && cc.ActiveControl != null) c = cc.ActiveControl;
        for (; c != null; c = c.Parent)
            if (c is TextBoxBase or UpDownBase or ComboBox or DateTimePicker) return true;
        return false;
    }

    /// Si la tecla tiene un botón habilitado, lo aprieta y devuelve true. Un botón null se ignora.
    public static bool Probar(Form formulario, Keys tecla, params (Keys Tecla, Button? Boton)[] mapa)
    {
        foreach (var (t, boton) in mapa)
        {
            if (t != tecla || boton == null || !boton.Enabled || !boton.Visible) continue;
            if (tecla == Keys.Delete && EnTexto(formulario)) return false;
            boton.PerformClick();
            return true;
        }
        return false;
    }
}
