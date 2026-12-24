using Npgsql;

namespace SistemaAlmacen;

/// Ingresos de efectivo o transferencia y gastos durante el turno.
internal static class MovimientosCaja
{
    public static void CrearTablas()
    {
        using var conexion = BaseDatos.Abrir();
        using var cmd = new NpgsqlCommand(@"
            CREATE TABLE IF NOT EXISTS movimiento_caja (
                id SERIAL PRIMARY KEY,
                sesion_caja_id INTEGER NOT NULL REFERENCES sesion_caja(id),
                tipo VARCHAR(25) NOT NULL CHECK (tipo IN ('INGRESO_EFECTIVO','INGRESO_TRANSFERENCIA','GASTO')),
                monto NUMERIC(12,2) NOT NULL CHECK (monto > 0),
                concepto VARCHAR(150) NOT NULL DEFAULT '',
                vendedor_id INTEGER REFERENCES vendedor(id),
                fecha TIMESTAMPTZ NOT NULL DEFAULT now());
            ALTER TABLE movimiento_caja ADD COLUMN IF NOT EXISTS anulado BOOLEAN NOT NULL DEFAULT FALSE;
            ALTER TABLE venta ADD COLUMN IF NOT EXISTS medio_digital VARCHAR(15)
                CHECK (medio_digital IN ('TRANSFERENCIA','QR','DEBITO','CREDITO'));", conexion);
        cmd.ExecuteNonQuery();
    }

    public static string Nombre(string tipo) => tipo switch
    {
        "INGRESO_EFECTIVO" => "Ingreso en efectivo",
        "INGRESO_TRANSFERENCIA" => "Ingreso por transferencia",
        _ => "Gasto"
    };

    /// Pide los datos y lo guarda. Devuelve true si se registró.
    public static bool Registrar(IWin32Window dueño, string tipo)
    {
        int? sesionId = Caja.SesionAbiertaId();
        if (sesionId == null) { MessageBox.Show(dueño, "La caja está cerrada."); return false; }
        if (!Sesion.Requerir(dueño)) return false;

        string titulo = tipo == "GASTO" ? "Registrar gasto" : Nombre(tipo);
        var monto = Dialogos.PedirNumero(dueño, titulo, tipo == "GASTO" ? "Monto del gasto" : "Monto que ingresa", 2, 0.01m);
        if (monto == null || monto <= 0) return false;
        string? concepto = Dialogos.PedirTexto(dueño, titulo,
            tipo == "GASTO" ? "Concepto (ejemplo: 8 kg de pan)" : "Motivo (podés dejarlo vacío)");
        if (concepto == null) return false;
        if (tipo == "GASTO" && concepto == "") { MessageBox.Show(dueño, "Escribí el concepto del gasto."); return false; }
        if (MessageBox.Show(dueño, $"{Nombre(tipo)}: ${monto.Value:N2}\n{(concepto == "" ? "" : concepto + "\n")}\n¿Confirmar?",
                titulo, MessageBoxButtons.YesNo) != DialogResult.Yes) return false;

        using var conexion = BaseDatos.Abrir();
        using var transaccion = conexion.BeginTransaction();
        using var cmd = new NpgsqlCommand(@"
            INSERT INTO movimiento_caja (sesion_caja_id, tipo, monto, concepto, vendedor_id)
            VALUES (@s, @t, @m, @c, @v)", conexion, transaccion);
        cmd.Parameters.AddWithValue("s", sesionId.Value);
        cmd.Parameters.AddWithValue("t", tipo);
        cmd.Parameters.AddWithValue("m", monto.Value);
        cmd.Parameters.AddWithValue("c", concepto);
        cmd.Parameters.AddWithValue("v", Sesion.VendedorId!.Value);
        cmd.ExecuteNonQuery();
        Slack.Aviso(conexion, transaccion, "caja",
            $"*{Nombre(tipo)}* · ${monto.Value:N2}{(concepto == "" ? "" : " · " + concepto)} · registró {Sesion.Nombre}",
            tipo == "GASTO" ? "#ff7043" : "#29b6f6");
        transaccion.Commit();
        Slack.EnviarEnSegundoPlano();
        return true;
    }
}

/// Sección con los ingresos y gastos del turno y los botones para registrar nuevos.
internal class FormMovimientos : Seccion
{
    private readonly DataGridView grilla = NuevaGrilla();
    private readonly Label resumen = new() { AutoSize = true, ForeColor = Tema.Suave, Margin = new Padding(0, 6, 0, 0) };

    public override void Enfocar() => grilla.Focus();

    public FormMovimientos() : base("Ingresos y gastos")
    {
        var ingEf = Tema.Boton("Ingreso en efectivo", true);
        var ingTr = Tema.Boton("Ingreso por transferencia");
        var gasto = Tema.Boton("Registrar gasto");
        var corregir = Tema.Boton("Corregir");
        var anular = Tema.Boton("Anular");
        Armar(Tarjeta(grilla), filtros: new Control[] { resumen },
              acciones: new Control[] { ingTr, gasto, corregir, anular }, principal: ingEf,
              nota: Sesion.EsDueño ? "Corregir y anular movimientos es del dueño."
                  : "Podés registrar ingresos y gastos. Corregir o anular los hace el dueño.");
        // Corregir y anular los hace solo la cuenta del dueño.
        corregir.Visible = anular.Visible = Sesion.EsDueño;

        ingEf.Click += (_, _) => Nuevo("INGRESO_EFECTIVO");
        ingTr.Click += (_, _) => Nuevo("INGRESO_TRANSFERENCIA");
        gasto.Click += (_, _) => Nuevo("GASTO");
        corregir.Click += (_, _) => Corregir(false);
        anular.Click += (_, _) => Corregir(true);
        Shown += (_, _) => Cargar();
    }

    private void Nuevo(string tipo)
    {
        try { if (MovimientosCaja.Registrar(this, tipo)) Cargar(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error"); }
    }

    // El dueño corrige o anula un movimiento mal cargado. Nada se borra: queda marcado como anulado.
    private void Corregir(bool anular)
    {
        try
        {
            if (grilla.CurrentRow?.DataBoundItem is not System.Data.DataRowView fila)
            { MessageBox.Show(this, "Seleccioná un movimiento de la lista."); return; }
            if ((bool)fila["Anulado"]) { MessageBox.Show(this, "Ese movimiento ya está anulado."); return; }
            int id = (int)fila["id"];
            string tipo = (string)fila["Tipo"];
            decimal monto = (decimal)fila["Monto"];
            string concepto = fila["Concepto"] as string ?? "";

            using var conexion = BaseDatos.Abrir();
            if (!Dialogos.ValidarPin(this, conexion)) return;

            string quien = Sesion.Quien;
            if (anular)
            {
                if (MessageBox.Show(this, $"¿Anular este movimiento?\n{tipo}: ${monto:N2}\n{concepto}", "Anular",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                using var transaccion = conexion.BeginTransaction();
                using var cmd = new NpgsqlCommand("UPDATE movimiento_caja SET anulado = TRUE WHERE id = @id AND NOT anulado", conexion, transaccion);
                cmd.Parameters.AddWithValue("id", id);
                if (cmd.ExecuteNonQuery() != 1) return;
                Slack.Aviso(conexion, transaccion, "caja",
                    $"*Movimiento ANULADO* · {tipo} · ${monto:N2}{(concepto == "" ? "" : " · " + concepto)} · con PIN del dueño ({quien})",
                    "#ef5350");
                transaccion.Commit();
            }
            else
            {
                var nuevoMonto = Dialogos.PedirNumero(this, "Corregir movimiento", $"{tipo}: monto correcto", 2, 0.01m, monto);
                if (nuevoMonto == null || nuevoMonto <= 0) return;
                var nuevoConcepto = Dialogos.PedirTexto(this, "Corregir movimiento", "Concepto o motivo", concepto);
                if (nuevoConcepto == null) return;
                if (tipo == "Gasto" && nuevoConcepto == "") { MessageBox.Show(this, "El gasto necesita un concepto."); return; }
                if (nuevoMonto == monto && nuevoConcepto == concepto) return;
                using var transaccion = conexion.BeginTransaction();
                using var cmd = new NpgsqlCommand("UPDATE movimiento_caja SET monto = @m, concepto = @c WHERE id = @id AND NOT anulado", conexion, transaccion);
                cmd.Parameters.AddWithValue("m", nuevoMonto.Value);
                cmd.Parameters.AddWithValue("c", nuevoConcepto);
                cmd.Parameters.AddWithValue("id", id);
                if (cmd.ExecuteNonQuery() != 1) return;
                Slack.Aviso(conexion, transaccion, "caja",
                    $"*Movimiento corregido* · {tipo} · ${monto:N2} → ${nuevoMonto.Value:N2}" +
                    $"{(nuevoConcepto == "" ? "" : " · " + nuevoConcepto)} · con PIN del dueño ({quien})",
                    "#ffa726", concepto == nuevoConcepto ? null : $"Antes: {(concepto == "" ? "(sin concepto)" : concepto)}");
                transaccion.Commit();
            }
            Slack.EnviarEnSegundoPlano();
            Cargar();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error"); }
    }

    private void Cargar()
    {
        try
        {
            using var conexion = BaseDatos.Abrir();
            var tabla = new System.Data.DataTable();
            using (var cmd = new NpgsqlCommand(@"
                SELECT m.id AS ""id"", m.anulado AS ""Anulado"", m.fecha AS ""Hora"", CASE m.tipo WHEN 'INGRESO_EFECTIVO' THEN 'Ingreso efectivo' WHEN 'INGRESO_TRANSFERENCIA' THEN 'Ingreso transferencia' ELSE 'Gasto' END AS ""Tipo"", m.monto AS ""Monto"", m.concepto AS ""Concepto"", d.nombre AS ""Registró""
                FROM movimiento_caja m
                JOIN sesion_caja s ON s.id = m.sesion_caja_id AND s.cierre IS NULL AND s.numero_caja = @n
                LEFT JOIN vendedor d ON d.id = m.vendedor_id
                ORDER BY m.id DESC", conexion))
            {
                cmd.Parameters.AddWithValue("n", Ajustes.NumeroCaja);
                using var lector = cmd.ExecuteReader();
                tabla.Load(lector);
            }
            decimal ef = 0, tr = 0, ga = 0;
            foreach (System.Data.DataRow f in tabla.Rows)
            {
                if ((bool)f["Anulado"]) continue;
                string tipo = (string)f["Tipo"]; decimal monto = (decimal)f["Monto"];
                if (tipo == "Ingreso efectivo") ef += monto; else if (tipo == "Ingreso transferencia") tr += monto; else ga += monto;
            }
            grilla.DataSource = tabla;
            grilla.Columns["id"]!.Visible = false;
            grilla.Columns["Anulado"]!.Visible = false;
            for (int i = 0; i < tabla.Rows.Count; i++)
                if ((bool)tabla.Rows[i]["Anulado"])
                {
                    grilla.Rows[i].DefaultCellStyle.ForeColor = Tema.Suave;
                    grilla.Rows[i].DefaultCellStyle.Font = new Font(grilla.Font, FontStyle.Strikeout);
                }
            grilla.Columns["Monto"]!.DefaultCellStyle.Format = "N2";
            grilla.Columns["Hora"]!.DefaultCellStyle.Format = "HH:mm";
            resumen.Text = $"Ingreso efectivo: ${ef:N2}    Ingreso transferencia: ${tr:N2}    Gastos: ${ga:N2}";
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Error"); }
    }
}
