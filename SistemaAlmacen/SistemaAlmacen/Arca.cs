using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SistemaAlmacen;

/// Clave privada y pedido de certificado, para el entorno elegido (prueba o producción).
internal static class Arca
{
    public static string Alias => ArcaEntorno.Alias;

    // La clave privada queda en la carpeta reservada del programa y no se comparte.
    public static string RutaClave(string carpetaPrograma) => Path.Combine(carpetaPrograma, "arca", ArcaEntorno.ArchivoClave);

    // El pedido sí se sube a ARCA, así que queda en Documentos, fácil de encontrar.
    public static string RutaPedido => ArcaEntorno.RutaPedido;

    /// Devuelve las 11 cifras del CUIT o avisa que está mal escrito.
    public static string ValidarCuit(string texto)
    {
        string cuit = texto.Replace("-", "").Replace(" ", "");
        if (cuit.Length != 11 || !cuit.All(c => c >= '0' && c <= '9'))
            throw new InvalidOperationException("El CUIT debe tener 11 números.");
        int[] pesos = { 5, 4, 3, 2, 7, 6, 5, 4, 3, 2 };
        int suma = 0;
        for (int i = 0; i < 10; i++) suma += (cuit[i] - '0') * pesos[i];
        int verificador = (11 - suma % 11) % 11;
        if (verificador != cuit[10] - '0')
            throw new InvalidOperationException("El CUIT no es válido. Revisá los números.");
        return cuit;
    }

    /// Crea una clave nueva y el pedido de certificado, ambos en formato de texto (PEM).
    public static (string Clave, string Pedido) Generar(string cuit, string nombre)
    {
        if (string.IsNullOrWhiteSpace(nombre))
            throw new InvalidOperationException("Escribí el nombre o razón social.");

        var datos = new X500DistinguishedNameBuilder();
        // Se agregan al revés porque .NET los escribe en orden inverso (queda C, O, CN, serialNumber).
        // ARCA exige el campo serialNumber con el texto "CUIT nnnnnnnnnnn".
        datos.Add("2.5.4.5", "CUIT " + ValidarCuit(cuit), UniversalTagNumber.PrintableString);
        datos.AddCommonName(Alias);
        datos.AddOrganizationName(nombre.Trim());
        datos.AddCountryOrRegion("AR");

        using var rsa = RSA.Create(2048);
        var pedido = new CertificateRequest(datos.Build(), rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return (rsa.ExportPkcs8PrivateKeyPem(), pedido.CreateSigningRequestPem());
    }

    /// Guarda los dos archivos. Si ya había una clave, la conserva con otro nombre.
    public static void Guardar(string carpetaPrograma, string clave, string pedido)
    {
        string rutaClave = RutaClave(carpetaPrograma);
        Directory.CreateDirectory(Path.GetDirectoryName(rutaClave)!);
        Directory.CreateDirectory(Path.GetDirectoryName(RutaPedido)!);
        if (File.Exists(rutaClave))
            File.Move(rutaClave, rutaClave + $".anterior-{DateTime.Now:yyyyMMdd-HHmmss}");
        File.WriteAllText(rutaClave, clave);
        File.WriteAllText(RutaPedido, pedido);
    }
}
