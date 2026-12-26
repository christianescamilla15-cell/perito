using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Perito.Asistente.Recuperacion;

/// <summary>Cómo se guardan los vectores.</summary>
internal sealed record ArchivoDeVectores(string Modelo, string Motor, SortedDictionary<string, string> Vectores);

/// <summary>El lector y el escritor se generan al compilar: en el navegador no hay reflexión de la que fiarse.</summary>
[JsonSourceGenerationOptions]
[JsonSerializable(typeof(ArchivoDeVectores))]
internal sealed partial class JsonDeVectores : JsonSerializerContext
{
    public static JsonDeVectores Legible { get; } = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}

/// <summary>
/// Vectores ya calculados, para medir la búsqueda por significado sin red ni modelo (así corre el CI). Cada uno se guarda
/// con la huella del modelo y del texto: si un texto cambia, su vector ya no existe y la medición se detiene, en vez de
/// comparar en silencio contra uno viejo.
/// </summary>
public sealed class VectoresGuardados(string modelo, string motor, IReadOnlyDictionary<string, string> vectores)
    : IVectorizador
{
    /// <inheritdoc />
    public string Modelo => modelo;

    /// <summary>Con qué se calcularon.</summary>
    public string Motor => motor;

    /// <summary>Cuántos hay.</summary>
    public int Cuantos => vectores.Count;

    /// <summary>Si hay vector de ese texto.</summary>
    public bool Tiene(string texto) => vectores.ContainsKey(Llave(modelo, texto));

    /// <summary>Lee el archivo versionado.</summary>
    public static VectoresGuardados Leer(string ruta) => DeJson(File.ReadAllText(ruta));

    /// <summary>Lee el contenido del archivo versionado.</summary>
    public static VectoresGuardados DeJson(string json)
    {
        var a = JsonSerializer.Deserialize(json, JsonDeVectores.Legible.ArchivoDeVectores)
                ?? throw new InvalidDataException("El archivo de vectores está vacío.");
        return new VectoresGuardados(a.Modelo, a.Motor, a.Vectores);
    }

    /// <summary>Calcula los vectores de los textos dados.</summary>
    public static async Task<VectoresGuardados> CalcularAsync(IVectorizador origen, string motor,
        IReadOnlyCollection<string> textos, CancellationToken ct = default)
    {
        var vectores = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var lote in textos.Distinct().Chunk(16))
        {
            foreach (var (texto, vector) in lote.Zip(await origen.VectorizarAsync(lote, ct)))
            {
                vectores[Llave(origen.Modelo, texto)] = Empacar(vector);
            }
        }

        return new VectoresGuardados(origen.Modelo, motor, vectores);
    }

    /// <summary>Sólo los de esos textos.</summary>
    public VectoresGuardados SoloDe(IEnumerable<string> textos) => new(modelo, motor,
        textos.Select(t => Llave(modelo, t)).Distinct().ToDictionary(l => l, l => vectores[l], StringComparer.Ordinal));

    /// <summary>Escribe el archivo, siempre en el mismo orden.</summary>
    public void Escribir(string ruta) => File.WriteAllText(ruta, AJson());

    /// <summary>El contenido del archivo.</summary>
    public string AJson() => JsonSerializer.Serialize(
        new ArchivoDeVectores(modelo, motor, new SortedDictionary<string, string>(
            vectores.ToDictionary(v => v.Key, v => v.Value), StringComparer.Ordinal)), JsonDeVectores.Legible.ArchivoDeVectores) + "\n";

    /// <summary>
    /// Qué tienen de distinto los guardados, o nada. No se piden iguales bit por bit: otra máquina redondea distinto el
    /// último decimal, y eso no cambia ningún orden.
    /// </summary>
    public async Task<string?> DiferenciaAsync(VectoresGuardados guardados, IReadOnlyCollection<string> textos)
    {
        if (guardados.Modelo != modelo || guardados.Cuantos != vectores.Count)
        {
            return $"guardados: {guardados.Cuantos} de {guardados.Modelo}; calculados: {vectores.Count} de {modelo}";
        }

        foreach (var texto in textos)
        {
            var parecido = RecuperadorPorSignificado.Coseno((await VectorizarAsync([texto], default))[0],
                (await guardados.VectorizarAsync([texto], default))[0]);
            if (parecido < 0.999)
            {
                return $"el vector guardado de «{texto[..Math.Min(60, texto.Length)]}…» se parece {parecido:0.0000} al del modelo";
            }
        }

        return null;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<float[]>> VectorizarAsync(IReadOnlyList<string> textos, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<float[]>>([.. textos.Select(t => vectores.TryGetValue(Llave(modelo, t), out var v)
            ? Desempacar(v)
            : throw new KeyNotFoundException($"No hay vector guardado de «{t[..Math.Min(60, t.Length)]}…». Si cambió un " +
                                             "texto, hay que volver a calcularlos (RUNBOOK, «Vectores»)."))]);

    private static string Llave(string modelo, string texto) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(modelo + "\n" + texto)))[..24];

    // Con 16 bits por número sobra para comparar, y el archivo pesa la mitad.
    private static string Empacar(float[] v) =>
        Convert.ToBase64String(MemoryMarshal.AsBytes(v.Select(x => (Half)x).ToArray().AsSpan()));

    private static float[] Desempacar(string v) =>
        [.. MemoryMarshal.Cast<byte, Half>(Convert.FromBase64String(v)).ToArray().Select(x => (float)x)];
}
