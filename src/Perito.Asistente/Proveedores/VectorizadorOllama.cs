using OllamaSharp;
using OllamaSharp.Models;
using Perito.Asistente.Recuperacion;

namespace Perito.Asistente.Proveedores;

/// <summary>Los vectores de un modelo que sirve Ollama. El texto le llega ya sin datos personales, como al de chat.</summary>
public sealed class VectorizadorOllama(OllamaApiClient cliente, string modelo) : IVectorizador, IDisposable
{
    /// <inheritdoc />
    public string Modelo => modelo;

    /// <inheritdoc />
    public async Task<IReadOnlyList<float[]>> VectorizarAsync(IReadOnlyList<string> textos, CancellationToken ct)
    {
        var respuesta = await cliente.EmbedAsync(new EmbedRequest { Model = modelo, Input = [.. textos] }, ct);
        return respuesta.Embeddings.Count == textos.Count
            ? respuesta.Embeddings
            : throw new InvalidOperationException(
                $"Se pidieron {textos.Count} vectores y llegaron {respuesta.Embeddings.Count}.");
    }

    /// <inheritdoc />
    public void Dispose() => cliente.Dispose();
}
