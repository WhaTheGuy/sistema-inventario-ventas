namespace SistemaAlmacen;

/// Generador de códigos QR (modo byte, corrección de errores nivel M), sin paquetes externos.
internal static class QrCode
{
    // Datos por versión (1 a 40), nivel M.
    private static readonly int[] EccPorBloque =
        { 10,16,26,18,24,16,18,22,22,26,30,22,22,24,24,28,28,26,26,26,26,28,28,28,28,28,28,28,28,28,28,28,28,28,28,28,28,28,28,28 };
    private static readonly int[] Bloques =
        { 1,1,1,2,2,4,4,4,5,5,5,8,9,9,10,10,11,13,14,16,17,17,18,20,21,23,25,26,28,29,31,33,35,37,38,40,43,45,47,49 };

    /// Devuelve la matriz de módulos (true = negro), sin el borde blanco.
    public static bool[,] Crear(string texto)
    {
        byte[] datos = System.Text.Encoding.UTF8.GetBytes(texto);
        int version = 1;
        for (; ; version++)
        {
            if (version > 40) throw new InvalidOperationException("El texto es demasiado largo para un QR.");
            int bitsCuenta = version <= 9 ? 8 : 16;
            if (4 + bitsCuenta + datos.Length * 8 <= CodigosDeDatos(version) * 8) break;
        }
        int tamaño = version * 4 + 17;

        // 1) Bits de datos
        var bits = new List<bool>();
        void Agregar(int valor, int cantidad) { for (int i = cantidad - 1; i >= 0; i--) bits.Add(((valor >> i) & 1) != 0); }
        Agregar(0b0100, 4);
        Agregar(datos.Length, version <= 9 ? 8 : 16);
        foreach (var b in datos) Agregar(b, 8);
        int capacidad = CodigosDeDatos(version) * 8;
        Agregar(0, Math.Min(4, capacidad - bits.Count));
        while (bits.Count % 8 != 0) bits.Add(false);
        for (int relleno = 0xEC; bits.Count < capacidad; relleno ^= 0xEC ^ 0x11) Agregar(relleno, 8);
        var codigos = new byte[bits.Count / 8];
        for (int i = 0; i < bits.Count; i++) codigos[i >> 3] |= (byte)((bits[i] ? 1 : 0) << (7 - (i & 7)));

        // 2) Corrección de errores e intercalado
        byte[] todo = Intercalar(codigos, version);

        // 3) Dibujo
        var modulos = new bool[tamaño, tamaño];
        var funcion = new bool[tamaño, tamaño];
        void Poner(int x, int y, bool negro)
        { modulos[y, x] = negro; funcion[y, x] = true; }

        for (int i = 0; i < tamaño; i++) { Poner(6, i, i % 2 == 0); Poner(i, 6, i % 2 == 0); }
        void Buscador(int cx, int cy)
        {
            for (int dy = -4; dy <= 4; dy++)
                for (int dx = -4; dx <= 4; dx++)
                {
                    int x = cx + dx, y = cy + dy, d = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    if (x >= 0 && x < tamaño && y >= 0 && y < tamaño) Poner(x, y, d != 2 && d != 4);
                }
        }
        Buscador(3, 3); Buscador(tamaño - 4, 3); Buscador(3, tamaño - 4);
        var alineacion = Alineacion(version, tamaño);
        for (int i = 0; i < alineacion.Length; i++)
            for (int j = 0; j < alineacion.Length; j++)
            {
                if ((i == 0 && j == 0) || (i == 0 && j == alineacion.Length - 1) || (i == alineacion.Length - 1 && j == 0)) continue;
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                        Poner(alineacion[i] + dx, alineacion[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }
        Formato(modulos, funcion, tamaño, 0);     // reserva el lugar
        if (version >= 7)
        {
            int resto = version;
            for (int i = 0; i < 12; i++) resto = (resto << 1) ^ ((resto >> 11) * 0x1F25);
            int bitsVersion = version << 12 | resto;
            for (int i = 0; i < 18; i++)
            {
                bool bit = ((bitsVersion >> i) & 1) != 0;
                int a = tamaño - 11 + i % 3, b = i / 3;
                Poner(a, b, bit); Poner(b, a, bit);
            }
        }

        // Datos en zigzag
        int pos = 0;
        for (int derecha = tamaño - 1; derecha >= 1; derecha -= 2)
        {
            if (derecha == 6) derecha = 5;
            for (int v = 0; v < tamaño; v++)
                for (int j = 0; j < 2; j++)
                {
                    int x = derecha - j;
                    int y = ((derecha + 1) & 2) == 0 ? tamaño - 1 - v : v;
                    if (!funcion[y, x] && pos < todo.Length * 8)
                    {
                        modulos[y, x] = ((todo[pos >> 3] >> (7 - (pos & 7))) & 1) != 0;
                        pos++;
                    }
                }
        }

        // Máscara con menor penalidad
        int mejor = 0; int menor = int.MaxValue;
        for (int m = 0; m < 8; m++)
        {
            Mascara(modulos, funcion, tamaño, m);
            Formato(modulos, funcion, tamaño, m);
            int p = Penalidad(modulos, tamaño);
            if (p < menor) { menor = p; mejor = m; }
            Mascara(modulos, funcion, tamaño, m);   // deshace
        }
        Mascara(modulos, funcion, tamaño, mejor);
        Formato(modulos, funcion, tamaño, mejor);
        return modulos;
    }

    private static int ModulosTotales(int v)
    {
        int r = (16 * v + 128) * v + 64;
        if (v >= 2) { int n = v / 7 + 2; r -= (25 * n - 10) * n - 55; if (v >= 7) r -= 36; }
        return r;
    }

    private static int CodigosDeDatos(int v) => ModulosTotales(v) / 8 - EccPorBloque[v - 1] * Bloques[v - 1];

    private static int[] Alineacion(int v, int tamaño)
    {
        if (v == 1) return Array.Empty<int>();
        int n = v / 7 + 2;
        int paso = v == 32 ? 26 : (v * 4 + n * 2 + 1) / (n * 2 - 2) * 2;
        var r = new int[n];
        r[0] = 6;
        for (int i = n - 1, p = tamaño - 7; i >= 1; i--, p -= paso) r[i] = p;
        return r;
    }

    private static byte[] Intercalar(byte[] datos, int version)
    {
        int bloques = Bloques[version - 1], ecc = EccPorBloque[version - 1];
        int total = ModulosTotales(version) / 8;
        int cortos = bloques - total % bloques, largoCorto = total / bloques;
        var divisor = Divisor(ecc);
        var partes = new List<byte[]>();
        var correcciones = new List<byte[]>();
        for (int i = 0, k = 0; i < bloques; i++)
        {
            int largo = largoCorto - ecc + (i < cortos ? 0 : 1);
            var dato = datos.AsSpan(k, largo).ToArray();
            k += largo;
            partes.Add(dato);
            correcciones.Add(Resto(dato, divisor));
        }
        var resultado = new List<byte>();
        for (int i = 0; i < partes[^1].Length; i++)
            foreach (var p in partes) if (i < p.Length) resultado.Add(p[i]);
        for (int i = 0; i < ecc; i++) foreach (var c in correcciones) resultado.Add(c[i]);
        return resultado.ToArray();
    }

    private static byte Multiplicar(int x, int y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--) { z = (z << 1) ^ ((z >> 7) * 0x11D); z ^= ((y >> i) & 1) * x; }
        return (byte)z;
    }

    private static byte[] Divisor(int grado)
    {
        var r = new byte[grado];
        r[grado - 1] = 1;
        int raiz = 1;
        for (int i = 0; i < grado; i++)
        {
            for (int j = 0; j < r.Length; j++)
            {
                r[j] = Multiplicar(r[j], raiz);
                if (j + 1 < r.Length) r[j] ^= r[j + 1];
            }
            raiz = Multiplicar(raiz, 2);
        }
        return r;
    }

    private static byte[] Resto(byte[] datos, byte[] divisor)
    {
        var r = new byte[divisor.Length];
        foreach (var b in datos)
        {
            int factor = b ^ r[0];
            Array.Copy(r, 1, r, 0, r.Length - 1);
            r[^1] = 0;
            for (int i = 0; i < r.Length; i++) r[i] ^= Multiplicar(divisor[i], factor);
        }
        return r;
    }

    private static void Formato(bool[,] m, bool[,] f, int n, int mascara)
    {
        int datos = 0 << 3 | mascara;            // nivel M = 0
        int resto = datos;
        for (int i = 0; i < 10; i++) resto = (resto << 1) ^ ((resto >> 9) * 0x537);
        int bits = (datos << 10 | resto) ^ 0x5412;
        bool Bit(int i) => ((bits >> i) & 1) != 0;
        void Poner(int x, int y, bool v) { m[y, x] = v; f[y, x] = true; }
        for (int i = 0; i <= 5; i++) Poner(8, i, Bit(i));
        Poner(8, 7, Bit(6)); Poner(8, 8, Bit(7)); Poner(7, 8, Bit(8));
        for (int i = 9; i < 15; i++) Poner(14 - i, 8, Bit(i));
        for (int i = 0; i < 8; i++) Poner(n - 1 - i, 8, Bit(i));
        for (int i = 8; i < 15; i++) Poner(8, n - 15 + i, Bit(i));
        Poner(8, n - 8, true);
    }

    private static void Mascara(bool[,] m, bool[,] f, int n, int tipo)
    {
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                bool invertir = tipo switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => x * y % 2 + x * y % 3 == 0,
                    6 => (x * y % 2 + x * y % 3) % 2 == 0,
                    _ => ((x + y) % 2 + x * y % 3) % 2 == 0
                };
                if (invertir && !f[y, x]) m[y, x] ^= true;
            }
    }

    private static int Penalidad(bool[,] m, int n)
    {
        int p = 0, negros = 0;
        for (int pasada = 0; pasada < 2; pasada++)
        {
            bool Mod(int a, int b) => pasada == 0 ? m[a, b] : m[b, a];
            for (int a = 0; a < n; a++)
            {
                int corrida = 1; var linea = new System.Text.StringBuilder();
                for (int b = 0; b < n; b++)
                {
                    linea.Append(Mod(a, b) ? '1' : '0');
                    if (b > 0 && Mod(a, b) == Mod(a, b - 1)) { corrida++; if (corrida == 5) p += 3; else if (corrida > 5) p++; }
                    else corrida = 1;
                }
                string s = linea.ToString();
                foreach (var patron in new[] { "10111010000", "00001011101" })
                    for (int i = s.IndexOf(patron); i >= 0; i = s.IndexOf(patron, i + 1)) p += 40;
            }
        }
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                if (m[y, x]) negros++;
                if (x + 1 < n && y + 1 < n && m[y, x] == m[y, x + 1] && m[y, x] == m[y + 1, x] && m[y, x] == m[y + 1, x + 1]) p += 3;
            }
        int total = n * n;
        int k = (Math.Abs(negros * 20 - total * 10) + total - 1) / total - 1;
        return p + Math.Max(0, k) * 10;
    }
}
