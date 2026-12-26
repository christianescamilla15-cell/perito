using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using OllamaSharp;
using Perito.Asistente.Proveedores;
using Perito.Asistente.Recuperacion;
using Perito.Domain.Producto;
using Perito.Evaluacion;

namespace Perito.Asistente.Tests;

/// <summary>La búsqueda por significado: qué encuentra, cómo se junta con la de palabras y qué pasa si falla.</summary>
public class BusquedaPorSignificadoTests
{
    private static readonly string Eval = Conjunto.Buscar(AppContext.BaseDirectory);

    private static VectoresGuardados Guardados() => VectoresGuardados.Leer(Perito.Evaluacion.Program.ArchivoDeVectores(Eval));

    private sealed class VectorizadorDe(Func<CancellationToken, Task<IReadOnlyList<float[]>>> respuesta) : IVectorizador
    {
        public string Modelo => "de-prueba";

        public Task<IReadOnlyList<float[]>> VectorizarAsync(IReadOnlyList<string> textos, CancellationToken ct) =>
            respuesta(ct);
    }

    private static RecuperadorHibrido Hibrido(IVectorizador v, TimeSpan? tiempo = null) =>
        new(new RecuperadorBm25(), new RecuperadorPorSignificado(v), tiempo);

    [Fact]
    public async Task Encuentra_la_clausula_de_un_relato_que_no_usa_ninguna_palabra_de_la_poliza()
    {
        var relato = Conjunto.Casos(Eval, "coloquial").Single(c => c.Id == "C03").Descripcion;

        var palabras = await new RecuperadorBm25().BuscarAsync(relato, Ramo.Auto, default);
        var juntas = await Hibrido(Guardados()).BuscarAsync(relato, Ramo.Auto, default);

        Assert.DoesNotContain(palabras.Coberturas, f => f.Id == "AUT-2.1-a");
        Assert.Contains(juntas.Coberturas, f => f.Id == "AUT-2.1-a");
        Assert.Null(juntas.Aviso);
    }

    [Fact]
    public async Task Respeta_el_ramo_y_las_mismas_cuotas_que_la_de_palabras()
    {
        foreach (var caso in Conjunto.Casos(Eval, "coloquial").Where(c => c.Id is "C01" or "C43"))
        {
            var ramo = caso.Id == "C01" ? Ramo.Auto : Ramo.Hogar;
            var r = await Hibrido(Guardados()).BuscarAsync(caso.Descripcion, ramo, default);
            Assert.All(r.Todos, f => Assert.Equal(ramo.ToString(), f.Ramo));
            Assert.Equal((ContextoRecuperado.CoberturasARecuperar, ContextoRecuperado.ExclusionesARecuperar),
                (r.Coberturas.Count, r.Exclusiones.Count));
        }
    }

    [Fact]
    public async Task Si_el_servicio_de_vectores_falla_busca_por_palabras_y_lo_dice()
    {
        const string relato = "Un camión me alcanzó por detrás y chocó contra la defensa";
        var esperado = await new RecuperadorBm25().BuscarAsync(relato, Ramo.Auto, default);

        var r = await Hibrido(new VectorizadorDe(_ => throw new HttpRequestException("rechazada")))
            .BuscarAsync(relato, Ramo.Auto, default);

        Assert.Equal(esperado.Todos, r.Todos);
        Assert.Contains("HttpRequestException", r.Aviso, StringComparison.Ordinal);
        Assert.Contains("sólo por palabras", r.Aviso, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Si_el_servicio_de_vectores_se_tarda_no_detiene_el_triaje()
    {
        var lento = new VectorizadorDe(async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return [];
        });

        var r = await Hibrido(lento, TimeSpan.FromMilliseconds(50)).BuscarAsync("Estrellaron el parabrisas", Ramo.Auto, default);

        Assert.NotEmpty(r.Coberturas);
        Assert.NotNull(r.Aviso);
    }

    [Fact]
    public async Task Si_quien_pregunta_se_va_la_busqueda_se_cancela_y_no_finge_un_resultado()
    {
        using var cancelada = new CancellationTokenSource();
        await cancelada.CancelAsync();
        var v = new VectorizadorDe(ct => Task.FromCanceled<IReadOnlyList<float[]>>(ct));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Hibrido(v).BuscarAsync("Me chocaron", Ramo.Auto, cancelada.Token));
    }

    [Fact]
    public async Task El_aviso_llega_a_las_observaciones_de_la_propuesta()
    {
        var asistente = new AsistenteDeTriaje(new ModeloExtractivo(),
            Hibrido(new VectorizadorDe(_ => throw new HttpRequestException("rechazada"))), new SinPoliza(),
            new OpcionesDelAsistente());

        var g = await asistente.ProponerAsync(new(Guid.NewGuid(), Ramo.Auto,
            Perito.Domain.Privacidad.Seudonimizador.Seudonimizar("Me chocaron en la calle Olivo", [])), default);

        Assert.Contains(g.Observaciones, o => o.Contains("sólo por palabras", StringComparison.Ordinal));
    }

    [Fact]
    public void Dos_vectores_de_modelos_distintos_no_se_comparan() =>
        Assert.Throws<InvalidOperationException>(() => RecuperadorPorSignificado.Coseno([1, 0], [1, 0, 0]));

    [Fact]
    public async Task Un_texto_que_cambio_ya_no_tiene_vector_guardado_y_se_dice_en_vez_de_usar_el_viejo()
    {
        var e = await Assert.ThrowsAsync<KeyNotFoundException>(
            () => Guardados().VectorizarAsync(["Un relato que nadie calculó"], default));
        Assert.Contains("RUNBOOK", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Sin_modelo_de_vectores_se_busca_por_palabras_y_con_el_por_las_dos()
    {
        Assert.IsType<RecuperadorBm25>(Fabrica.Recuperador(new OpcionesDelAsistente()));
        Assert.IsType<RecuperadorBm25>(Fabrica.Recuperador(new OpcionesDelAsistente { ModeloDeVectores = "" }));
        Assert.IsType<RecuperadorHibrido>(Fabrica.Recuperador(new OpcionesDelAsistente { ModeloDeVectores = "bge-m3" }));
    }

    [Fact]
    public async Task Por_el_protocolo_de_Ollama_viajan_el_modelo_y_los_textos_y_faltar_un_vector_es_un_error()
    {
        var ollama = new VectoresDeOllamaFalso();
        using var http = new HttpClient(ollama) { BaseAddress = new Uri("http://ollama.prueba:11434") };
        using var cliente = new OllamaApiClient(http, "bge-m3");
        var v = new VectorizadorOllama(cliente, "bge-m3");

        Assert.Equal([[1f, 2f], [1f, 2f]], await v.VectorizarAsync(["uno", "dos"], default));
        Assert.Equal("bge-m3", (string?)ollama.Ultima!["model"]);
        Assert.Equal(["uno", "dos"], ollama.Ultima["input"]!.AsArray().Select(x => (string?)x));

        ollama.Faltan = 1;
        await Assert.ThrowsAsync<InvalidOperationException>(() => v.VectorizarAsync(["uno", "dos"], default));
    }

    private sealed class SinPoliza : Perito.Application.Abstracciones.IMediador
    {
        public Task<T> EnviarAsync<T>(Perito.Application.Abstracciones.ISolicitud<T> solicitud,
            CancellationToken ct = default) => Task.FromResult<T>(default!);
    }

    private sealed class VectoresDeOllamaFalso : HttpMessageHandler
    {
        public JsonNode? Ultima { get; private set; }

        public int Faltan { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.EndsWith("/api/embed", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            Ultima = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
            var cuantos = Ultima["input"]!.AsArray().Count - Faltan;
            var cuerpo = new JsonObject
            {
                ["model"] = "bge-m3",
                ["embeddings"] = new JsonArray([.. Enumerable.Range(0, cuantos).Select(_ => (JsonNode)new JsonArray(1f, 2f))]),
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(cuerpo.ToJsonString(), Encoding.UTF8, "application/json"),
            };
        }
    }
}
