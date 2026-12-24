using Npgsql;

namespace SistemaAlmacen;

internal class FormVendedores : Seccion
{
    private record Vendedor(int Id, string Nombre, bool Activo);

    private readonly DataGridView lista = NuevaGrilla();
    private (Keys, Button?)[] atajos = Array.Empty<(Keys, Button?)>();
    private Button? botonEliminar;

    private Vendedor? Elegido => lista.CurrentRow?.Tag as Vendedor;

    public override void Enfocar() => lista.Focus();

    public FormVendedores() : base("Vendedores")
    {
        lista.Columns.Add("nombre", "NOMBRE");
        lista.Columns.Add("estado", "ESTADO");
        lista.Columns["nombre"]!.FillWeight = 250;

        var agregar = Tema.Boton("+ Agregar  (Insert)", true);
        var modificar = Tema.Boton("Modificar nombre / PIN  (F2)");
        var estado = Tema.Boton("Activar / desactivar  (F3)");
        var eliminar = Tema.Boton("Eliminar  (Supr)");
        var nombreDueño = Tema.Boton("Nombre de la cuenta del dueño");
        Armar(Tarjeta(lista), acciones: new Control[] { modificar, estado, eliminar, nombreDueño }, principal: agregar,
              nota: Sesion.EsDueño ? "Como dueño administrás las cuentas de los vendedores (pide PIN)."
                  : "Solo lectura: ves quiénes trabajan en el negocio. Los PIN y los cambios son del dueño.");
        botonEliminar = eliminar;
        atajos = new (Keys, Button?)[] { (Keys.Insert, agregar), (Keys.F2, modificar), (Keys.F3, estado) };
        // Los vendedores solo miran la lista; modificar es del dueño.
        if (!Sesion.EsDueño)
            foreach (var b in new Button[] { agregar, modificar, estado, eliminar, nombreDueño }) b.Visible = false;

        agregar.Click += (_, _) =>
        {
            var nombre = Dialogos.PedirTexto(this, "Agregar vendedor", "Nombre");
            if (string.IsNullOrEmpty(nombre)) return;
            var pin = Dialogos.PedirNuevoPin(this, nombre);
            if (pin != null)
                Guardar($"*Vendedor agregado* · {nombre}", "INSERT INTO vendedor (nombre, pin_hash) VALUES (@n, @p)", ("n", nombre), ("p", pin));
        };
        nombreDueño.Click += (_, _) =>
        {
            string actual;
            using (var conexion = BaseDatos.Abrir())
            using (var cmd = new NpgsqlCommand("SELECT nombre FROM vendedor WHERE es_dueno", conexion))
                actual = cmd.ExecuteScalar() as string ?? "Dueño";
            if (!Autorizado()) return;
            var nombre = Dialogos.PedirTexto(this, "Cuenta del dueño", "Nombre que va a mostrar la cuenta del dueño", actual);
            if (string.IsNullOrEmpty(nombre) || nombre == actual) return;
            Guardar($"*Nombre de la cuenta del dueño* · {actual} → {nombre}", "UPDATE vendedor SET nombre = @n WHERE es_dueno", ("n", nombre));
            Sesion.Revisar();
        };
        modificar.Click += (_, _) =>
        {
            if (Elegido is not { } v || !Autorizado()) return;
            var nombre = Dialogos.PedirTexto(this, "Modificar vendedor", "Nombre", v.Nombre);
            if (string.IsNullOrEmpty(nombre)) return;
            if (MessageBox.Show(this, "¿Cambiar también el PIN?", "Vendedor",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                var pin = Dialogos.PedirNuevoPin(this, nombre);
                if (pin != null)
                    Guardar($"*Vendedor modificado* · {v.Nombre}{(v.Nombre == nombre ? "" : " → " + nombre)} · PIN cambiado", "UPDATE vendedor SET nombre = @n, pin_hash = @p WHERE id = @id",
                        ("n", nombre), ("p", pin), ("id", v.Id));
            }
            else Guardar($"*Vendedor modificado* · {v.Nombre}{(v.Nombre == nombre ? "" : " → " + nombre)}", "UPDATE vendedor SET nombre = @n WHERE id = @id", ("n", nombre), ("id", v.Id));
        };
        estado.Click += (_, _) =>
        {
            if (Elegido is { } v && Autorizado())
                Guardar($"*Vendedor {(v.Activo ? "desactivado" : "activado")}* · {v.Nombre}", "UPDATE vendedor SET activo = NOT activo WHERE id = @id", ("id", v.Id));
        };
        // Sin ventas se borra; con ventas se oculta para no romper el historial.
        eliminar.Click += (_, _) =>
        {
            if (Elegido is not { } v) { MessageBox.Show(this, "Seleccioná un vendedor."); return; }
            if (MessageBox.Show(this, $"¿Eliminar a {v.Nombre}?", "Confirmar",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            if (!Autorizado()) return;
            Guardar($"*Vendedor eliminado* · {v.Nombre}", @"
                DELETE FROM vendedor WHERE id = @id
                    AND NOT EXISTS (SELECT 1 FROM venta WHERE vendedor_id = @id OR anulada_por = @id)
                    AND NOT EXISTS (SELECT 1 FROM sesion_caja WHERE abierta_por = @id OR cerrada_por = @id)
                    AND NOT EXISTS (SELECT 1 FROM movimiento_stock WHERE vendedor_id = @id)
                    AND NOT EXISTS (SELECT 1 FROM historial_precio WHERE vendedor_id = @id)
                    AND NOT EXISTS (SELECT 1 FROM cuenta_corriente WHERE vendedor_id = @id);
                UPDATE vendedor SET activo = FALSE, pin_hash = 'ELIMINADO',
                       nombre = left(nombre, 60) || ' (eliminado ' || id || ')'
                    WHERE id = @id", ("id", v.Id));
        };
        Shown += (_, _) => Cargar();
    }

    private bool Autorizado()
    {
        try
        {
            using var conexion = BaseDatos.Abrir();
            return Dialogos.ValidarPin(this, conexion);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error"); return false; }
    }

    private void Guardar(string aviso, string sql, params (string Nombre, object Valor)[] parametros)
    {
        try
        {
            using var conexion = BaseDatos.Abrir();
            using var cmd = new NpgsqlCommand(sql, conexion);
            foreach (var p in parametros) cmd.Parameters.AddWithValue(p.Nombre, p.Valor);
            cmd.ExecuteNonQuery();
            Slack.Registrar("sistema", aviso + " · con PIN del dueño", "#ba68c8");
            Cargar();
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            MessageBox.Show(this, "Ya existe un vendedor con ese nombre.");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error"); }
    }

    private void Cargar()
    {
        try
        {
            using var conexion = BaseDatos.Abrir();
            Sesion.Preparar(conexion);
            using var cmd = new NpgsqlCommand("SELECT id, nombre, activo FROM vendedor WHERE pin_hash IS DISTINCT FROM 'ELIMINADO' AND NOT es_dueno ORDER BY nombre", conexion);
            using var r = cmd.ExecuteReader();
            int? antes = Elegido?.Id;
            lista.Rows.Clear();
            while (r.Read())
            {
                var v = new Vendedor(r.GetInt32(0), r.GetString(1), r.GetBoolean(2));
                int n = lista.Rows.Add(v.Nombre, v.Activo ? "Activo" : "Inactivo");
                lista.Rows[n].Tag = v;
                if (!v.Activo) lista.Rows[n].DefaultCellStyle.ForeColor = Tema.Suave;
                if (v.Id == antes) lista.CurrentCell = lista.Rows[n].Cells[0];
            }
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error"); }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        Atajos.Probar(this, keyData, atajos) ||
        Atajos.Probar(this, keyData, (Keys.Delete, lista.Focused ? botonEliminar : null)) ||
        base.ProcessCmdKey(ref msg, keyData);
}
