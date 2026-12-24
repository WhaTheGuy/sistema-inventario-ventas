using Npgsql;

namespace SistemaAlmacen;

/// Deja la base como nueva para volver a cargar todo. Se abre con Ctrl+Shift+F12 (no hay botón a la vista).
internal static class Restablecer
{
    public static void Ejecutar(IWin32Window dueño)
    {
        if (Caja.EstaAbierta())
        {
            MessageBox.Show(dueño, "Cerrá la caja antes de restablecer el sistema.", "Restablecer",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        const string advertencia =
            "ATENCIÓN: ESTO BORRA TODO Y NO SE PUEDE DESHACER.\n\n" +
            "Se borrarán:\n" +
            "  • todas las ventas y cierres de caja\n" +
            "  • todos los vendedores y el PIN del dueño\n" +
            "  • todos los combos, proveedores y cuentas corrientes\n" +
            "  • los productos (queda uno solo, con stock 0)\n" +
            "  • los historiales de stock y de precios\n\n" +
            "Las facturas ya emitidas en ARCA NO se anulan: siguen existiendo allá.\n" +
            "La configuración de esta PC (ARCA, Slack, impresora) no se toca.\n" +
            "Antes se hace una copia de seguridad automática.\n\n" +
            "¿Querés continuar?";
        if (MessageBox.Show(dueño, advertencia, "RESTABLECER TODO",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

        using var conexion = BaseDatos.Abrir();
        if (!Dialogos.ValidarPin(dueño, conexion)) return;

        var escrito = Dialogos.PedirTexto(dueño, "Confirmar", "Para confirmar escribí BORRAR TODO");
        if (escrito?.Trim() != "BORRAR TODO")
        {
            MessageBox.Show(dueño, "No se escribió BORRAR TODO. No se hizo ningún cambio.");
            return;
        }

        string copia = Respaldo.Hacer();
        if (MessageBox.Show(dueño, $"Copia de seguridad:\n{copia}\n\n¿Seguir con el borrado?", "RESTABLECER TODO",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

        Slack.AvisarYa("sistema", $"*RESTABLECIMIENTO TOTAL del sistema* · se borran ventas, vendedores, combos, proveedores y cuentas corrientes · con PIN del dueño · {DateTime.Now:dd/MM HH:mm}", "#d32f2f");
        using var transaccion = conexion.BeginTransaction();
        foreach (var sql in new[]
        {
            @"TRUNCATE movimiento_caja, movimiento_stock, historial_precio, venta_combo, detalle_venta, venta, sesion_caja,
                       combo_item, combo, envio_pendiente, cuenta_item, cuenta_corriente, vendedor RESTART IDENTITY CASCADE",
            "UPDATE producto SET proveedor_id = NULL",
            "DELETE FROM proveedor",
            "ALTER SEQUENCE IF EXISTS proveedor_id_seq RESTART WITH 1",
            "DELETE FROM configuracion",
            "DELETE FROM producto WHERE id <> (SELECT min(id) FROM producto)",
            "UPDATE producto SET stock = 0",
            "SELECT setval(pg_get_serial_sequence('producto', 'id'), COALESCE((SELECT max(id) FROM producto), 1))"
        })
        {
            using var cmd = new NpgsqlCommand(sql, conexion, transaccion);
            cmd.ExecuteNonQuery();
        }
        transaccion.Commit();

        Sesion.Cerrar();
        MessageBox.Show(dueño, "Sistema restablecido. El programa se va a reiniciar.\n" +
            "Al volver a entrar se te pide crear el PIN del dueño y cargar los vendedores.", "Listo");
        Application.Restart();
        Environment.Exit(0);
    }
}
