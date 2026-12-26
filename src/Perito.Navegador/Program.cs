using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Perito.Asistente.Recuperacion;
using Perito.Navegador;

Console.WriteLine("Perito está listo.");

/// <summary>Lo que la página puede pedir. Entra y sale JSON.</summary>
[SupportedOSPlatform("browser")]
public static partial class Puente
{
    private static Demostracion? _demostracion;

    /// <summary>Recibe los vectores de los ejemplos.</summary>
    [JSExport]
    public static void Preparar(string vectores) => _demostracion = new Demostracion(VectoresGuardados.DeJson(vectores));

    /// <summary>El asistente lee un aviso.</summary>
    [JSExport]
    public static async Task<string> Leer(string aviso, string? mentira) =>
        JsonSerializer.Serialize(await Lista().LeerAsync(De(aviso, JsonDeLaPagina.Default.Aviso), mentira),
            JsonDeLaPagina.Default.Lectura);

    /// <summary>La persona firma.</summary>
    [JSExport]
    public static async Task<string> Firmar(string aviso, string firma) =>
        JsonSerializer.Serialize(await Lista().FirmarAsync(De(aviso, JsonDeLaPagina.Default.Aviso),
            De(firma, JsonDeLaPagina.Default.Firma)), JsonDeLaPagina.Default.Tramite);

    private static Demostracion Lista() =>
        _demostracion ?? throw new InvalidOperationException("Falta llamar a Preparar.");

    private static T De<T>(string json, JsonTypeInfo<T> tipo) where T : class =>
        JsonSerializer.Deserialize(json, tipo) ?? throw new JsonException("Llegó un JSON vacío.");
}
