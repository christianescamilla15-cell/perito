using Perito.Asistente.Corpus;
using Perito.Domain.Producto;

namespace Perito.Asistente.Recuperacion;

/// <summary>Convierte textos en vectores: dos textos que dicen lo mismo con otras palabras quedan cerca.</summary>
public interface IVectorizador
{
    /// <summary>El modelo que los calcula: los vectores de dos modelos distintos no se pueden comparar.</summary>
    string Modelo { get; }

    /// <summary>Un vector por texto, en el mismo orden.</summary>
    Task<IReadOnlyList<float[]>> VectorizarAsync(IReadOnlyList<string> textos, CancellationToken ct);
}

/// <summary>Busca por significado: las cláusulas del ramo de la más parecida a la menos, por coseno.</summary>
public sealed class RecuperadorPorSignificado(IVectorizador vectorizador, IReadOnlyList<Fragmento>? fragmentos = null)
    : IRecuperadorDeClausulas
{
    private readonly IReadOnlyList<Fragmento> _fragmentos =
        [.. (fragmentos ?? LectorDeCondiciones.Fragmentos).Where(f => f.EsCobertura || f.EsExclusion)];

    private IReadOnlyList<float[]>? _vectores;

    /// <summary>Lo que se vectoriza de una cláusula: lo mismo que lee BM25.</summary>
    public static string TextoDe(Fragmento f) => f.Titulo + " " + f.Texto;

    /// <inheritdoc />
    public async Task<ContextoRecuperado> BuscarAsync(string texto, Ramo ramo, CancellationToken ct) =>
        ContextoRecuperado.Con(await OrdenarAsync(texto, ramo, ct));

    internal async Task<IReadOnlyList<Fragmento>> OrdenarAsync(string texto, Ramo ramo, CancellationToken ct)
    {
        // Las cláusulas no cambian mientras corre el proceso. Si dos peticiones llegan a la vez se calculan dos veces, y
        // da lo mismo cuál se queda.
        var vectores = _vectores ??= await vectorizador.VectorizarAsync([.. _fragmentos.Select(TextoDe)], ct);
        var consulta = (await vectorizador.VectorizarAsync([texto], ct))[0];
        return [.. _fragmentos.Select((f, i) => (Fragmento: f, Parecido: Coseno(consulta, vectores[i]), Orden: i))
            .Where(x => x.Fragmento.Ramo == ramo.ToString())
            .OrderByDescending(x => x.Parecido).ThenBy(x => x.Orden).Select(x => x.Fragmento)];
    }

    /// <summary>Qué tan parecidos son dos vectores: 1 si apuntan igual.</summary>
    public static double Coseno(float[] a, float[] b)
    {
        if (a.Length != b.Length)
        {
            throw new InvalidOperationException($"Vectores de {a.Length} y {b.Length} números: son de modelos distintos.");
        }

        double punto = 0, aa = 0, bb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            punto += (double)a[i] * b[i];
            aa += (double)a[i] * a[i];
            bb += (double)b[i] * b[i];
        }

        return punto / Math.Sqrt(aa * bb);
    }
}

/// <summary>
/// Las dos búsquedas a la vez, juntadas por su lugar en cada lista (fusión de rangos recíprocos): los puntajes de BM25 y
/// de un coseno no están en la misma escala, y los lugares sí se pueden sumar. Si los vectores no llegan (el servicio no
/// responde, tarda o contesta otra cosa), busca sólo por palabras y lo avisa: un triaje no se detiene por eso.
/// </summary>
public sealed class RecuperadorHibrido(
    RecuperadorBm25 palabras, RecuperadorPorSignificado significado, TimeSpan? tiempoMaximo = null)
    : IRecuperadorDeClausulas
{
    // La constante de siempre (Cormack, Clarke y Büttcher, 2009). No se ajustó con estos casos.
    private const double K = 60;

    /// <inheritdoc />
    public async Task<ContextoRecuperado> BuscarAsync(string texto, Ramo ramo, CancellationToken ct)
    {
        IReadOnlyList<Fragmento> porSignificado;
        using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limite.CancelAfter(tiempoMaximo ?? TimeSpan.FromSeconds(30));
        try
        {
            porSignificado = await significado.OrdenarAsync(texto, ramo, limite.Token);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return ContextoRecuperado.Con(palabras.Ordenar(texto, ramo)) with
            {
                Aviso = $"la búsqueda por significado no respondió ({e.GetType().Name}): se buscó sólo por palabras",
            };
        }

        var puntajes = porSignificado.Select((f, lugar) => (f, lugar)).ToDictionary(x => x.f.Id, x => 1 / (K + x.lugar + 1));
        foreach (var (f, lugar) in palabras.Ordenar(texto, ramo).Select((f, lugar) => (f, lugar)))
        {
            puntajes[f.Id] += 1 / (K + lugar + 1);
        }

        return ContextoRecuperado.Con([.. porSignificado.OrderByDescending(f => puntajes[f.Id])]);
    }
}
