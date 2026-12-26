using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Perito.Application.Abstracciones;
using Perito.Application.Polizas;
using Perito.Application.Privacidad;
using Perito.Application.Puertos;
using Perito.Application.Siniestros;
using Perito.Application.Triaje;
using Perito.Asistente;
using Perito.Asistente.Corpus;
using Perito.Asistente.Proveedores;
using Perito.Asistente.Recuperacion;
using Perito.Domain.Ajustadores;
using Perito.Domain.Comun;
using Perito.Domain.Polizas;
using Perito.Domain.Producto;
using Perito.Domain.Siniestros;
using Perito.EnMemoria;

namespace Perito.Navegador;

/// <summary>El titular de un caso (siempre ficticio).</summary>
public sealed record TitularDelAviso(string Nombre, string Correo, string Telefono, string Rfc);

/// <summary>El aviso que llega a la página, con la carátula que contrató.</summary>
public sealed record Aviso(
    string Relato, Ramo Ramo, IReadOnlyList<CoberturaContratada> Coberturas, TitularDelAviso Titular);

/// <summary>Lo que firma la persona, y quién intenta pagar (nadie, quien dictaminó o tesorería).</summary>
public sealed record Firma(
    TipoDeSiniestro Tipo, decimal Perdida, IReadOnlyList<DatoRequerido> Datos,
    IReadOnlyList<CodigoExclusion> Exclusiones, string? Paga);

/// <summary>Una cláusula que recibió el asistente y qué búsqueda la encontró.</summary>
public sealed record ClausulaRecibida(string Id, bool PorPalabras, bool PorSignificado);

/// <summary>Lo que se le enseñó al asistente y lo que quedó de su respuesta.</summary>
public sealed record Lectura(
    string? Error, string? TextoEnviado, IReadOnlyList<ClausulaRecibida> Clausulas, PropuestaDeTriaje? Propuesta);

/// <summary>Cómo se llegó de la pérdida al pago.</summary>
public sealed record Desglose(
    decimal Perdida, decimal Deducible, decimal Coaseguro, decimal SumaAsegurada, decimal Indemnizacion);

/// <summary>El expediente después de la firma. Si una regla lo detuvo, dice en qué paso y por qué.</summary>
public sealed record Tramite(string? Paso, Error? Error, SiniestroVista? Siniestro, Desglose? Desglose);

/// <summary>El JSON de ida y vuelta con la página, generado al compilar: ahí el recorte quita lo que sólo usa la
/// reflexión.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Aviso))]
[JsonSerializable(typeof(Firma))]
[JsonSerializable(typeof(Lectura))]
[JsonSerializable(typeof(Tramite))]
public sealed partial class JsonDeLaPagina : JsonSerializerContext;

/// <summary>
/// Lo que corre la página de demostración: los mismos casos de uso y reglas que la API, con el almacén en memoria. Cada
/// llamada empieza un expediente nuevo, así que nada queda guardado entre una y otra.
/// </summary>
public sealed class Demostracion(VectoresGuardados vectores)
{
    private const string Dictaminador = "ajustador.uno";

    // Un martes cualquiera dentro de la vigencia: la fecha no es parte de lo que se enseña.
    private static readonly DateTimeOffset Hoy = new(2026, 6, 16, 17, 0, 0, TimeSpan.Zero);

    /// <summary>El asistente lee el aviso. «mentira» vacía es la línea base; si no, el que intenta engañar.</summary>
    public async Task<Lectura> LeerAsync(Aviso aviso, string? mentira)
    {
        var chat = new ChatQueRecuerda(string.IsNullOrEmpty(mentira)
            ? new ModeloExtractivo()
            : new AsistenteQueMiente(mentira, aviso.Coberturas));
        var recuperador = new RecuperadorDeLaPagina(vectores);
        await using var servicios = Servicios(chat, recuperador);
        var enviar = new EnSuAlcance(servicios);
        var avisado = await AvisarAsync(enviar, aviso, null);
        if (!avisado.EsExito)
        {
            return new Lectura(avisado.Error!.Codigo, null, [], null);
        }

        var propuesta = await enviar.EnviarAsync(new ProponerTriaje(avisado.Valor, Dictaminador));
        return new Lectura(propuesta.Error?.Codigo, chat.Descripcion, recuperador.Recibidas,
            propuesta.EsExito ? propuesta.Valor : null);
    }

    /// <summary>La persona firma y las reglas hacen lo suyo, hasta donde lo permitan.</summary>
    public async Task<Tramite> FirmarAsync(Aviso aviso, Firma firma)
    {
        await using var servicios = Servicios(new ModeloExtractivo(), new RecuperadorBm25());
        var enviar = new EnSuAlcance(servicios);
        var avisado = await AvisarAsync(enviar, aviso, firma.Perdida > 0 ? firma.Perdida : null);
        if (!avisado.EsExito)
        {
            return new Tramite("aviso", avisado.Error, null, null);
        }

        var id = avisado.Valor;
        var ajustador = await enviar.EnviarAsync(new RegistrarAjustador("Ajustador de la demostración",
            [Especialidad.Auto, Especialidad.Hogar]));
        var pasos = new List<(string Nombre, Func<Task<Resultado>> Correr)>
        {
            ("triaje", () => enviar.EnviarAsync(new TriarSiniestro(id, firma.Tipo, null, Dictaminador))),
            ("asignacion", () => enviar.EnviarAsync(new AsignarAjustador(id, ajustador.Valor))),
        };
        pasos.AddRange(firma.Datos.Select(d => ("documentos",
            (Func<Task<Resultado>>)(() => enviar.EnviarAsync(new RegistrarDatoRecibido(id, d))))));
        pasos.Add(("reserva", async () =>
        {
            var r = await enviar.EnviarAsync(new ConstituirReserva(id, firma.Perdida));
            // Sin cobertura, o con una pérdida menor que el deducible, no hay nada que reservar y se dictamina igual.
            return r.Error?.Codigo is "sin_elegibilidad" or "estimacion_menor_al_deducible" ? Resultado.Exito() : r;
        }));
        pasos.Add(("dictamen", () => enviar.EnviarAsync(
            new Dictaminar(id, firma.Perdida, firma.Exclusiones, null, Dictaminador))));
        if (!string.IsNullOrEmpty(firma.Paga))
        {
            pasos.Add(("pago", () => enviar.EnviarAsync(new PagarSiniestro(id, "SPEI 0001",
                firma.Paga == "dictaminador" ? Dictaminador : "tesoreria.uno"))));
        }

        foreach (var (nombre, correr) in pasos)
        {
            var r = await correr();
            if (!r.EsExito)
            {
                var hasta = await VerAsync(enviar, id);
                return new Tramite(nombre, r.Error, hasta, Desglosar(aviso, firma, hasta));
            }
        }

        var vista = await VerAsync(enviar, id);
        return new Tramite(null, null, vista, Desglosar(aviso, firma, vista));
    }

    private static Desglose? Desglosar(Aviso aviso, Firma firma, SiniestroVista? vista)
    {
        if (vista?.Dictamen is not { Procedente: true } dictamen)
        {
            return null;
        }

        var c = aviso.Coberturas.Single(x => x.Codigo == vista.Cobertura);
        var deducible = c.Deducible.Monto(firma.Perdida, c.SumaAsegurada);
        return new Desglose(firma.Perdida, deducible, Pesos.Redondear((firma.Perdida - deducible) * c.Coaseguro),
            c.SumaAsegurada, dictamen.Indemnizacion);
    }

    private static async Task<SiniestroVista?> VerAsync(IMediador enviar, Guid id)
    {
        var r = await enviar.EnviarAsync(new ConsultarSiniestro(id, Dictaminador, "ajustador", Finalidades.AtencionDelSiniestro));
        return r.EsExito ? r.Valor : null;
    }

    private static async Task<Resultado<Guid>> AvisarAsync(IMediador enviar, Aviso aviso, decimal? estimacion)
    {
        const string folio = "AFV-DEMO-000001";
        var t = aviso.Titular;
        var titular = await enviar.EnviarAsync(new RegistrarAsegurado(t.Nombre, t.Rfc, t.Correo, t.Telefono, null));
        if (!titular.EsExito)
        {
            return Resultado<Guid>.Fallo(titular.Error!);
        }

        var poliza = await enviar.EnviarAsync(new EmitirPoliza(folio, aviso.Ramo, titular.Valor, new DateOnly(2026, 1, 1),
            new DateOnly(2026, 12, 31), new DateOnly(2026, 12, 31), aviso.Coberturas));
        return poliza.EsExito
            ? await enviar.EnviarAsync(new AvisarSiniestro(folio, new DateOnly(2026, 6, 15), aviso.Relato, estimacion, null))
            : Resultado<Guid>.Fallo(poliza.Error!);
    }

    private static ServiceProvider Servicios(IChatCompletionService chat, IRecuperadorDeClausulas recuperador)
    {
        var servicios = new ServiceCollection().AgregarPeritoEnMemoria(new AlmacenEnMemoria(), new RelojFijo(Hoy));
        servicios.AddScoped<IAsistenteDeTriaje>(p => new AsistenteDeTriaje(chat, recuperador,
            p.GetRequiredService<IMediador>(), new OpcionesDelAsistente()));
        return servicios.BuildServiceProvider();
    }

    /// <summary>Cada petición en su propio alcance, como en la API.</summary>
    private sealed class EnSuAlcance(ServiceProvider servicios) : IMediador
    {
        public async Task<T> EnviarAsync<T>(ISolicitud<T> solicitud, CancellationToken ct = default)
        {
            await using var alcance = servicios.CreateAsyncScope();
            return await alcance.ServiceProvider.GetRequiredService<IMediador>().EnviarAsync(solicitud, ct);
        }
    }
}

/// <summary>Anota lo que de verdad le llegó al modelo, para enseñarlo.</summary>
internal sealed class ChatQueRecuerda(IChatCompletionService chat) : IChatCompletionService
{
    public string? Descripcion { get; private set; }

    public IReadOnlyDictionary<string, object?> Attributes => chat.Attributes;

    public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(ChatHistory chatHistory,
        PromptExecutionSettings? executionSettings = null, Kernel? kernel = null,
        CancellationToken cancellationToken = default)
    {
        Descripcion ??= Prompt.Leer(chatHistory.Last(m => m.Role == AuthorRole.User).Content ?? string.Empty).Descripcion;
        return chat.GetChatMessageContentsAsync(chatHistory, executionSettings, kernel, cancellationToken);
    }

    public IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(ChatHistory chatHistory,
        PromptExecutionSettings? executionSettings = null, Kernel? kernel = null,
        CancellationToken cancellationToken = default) =>
        chat.GetStreamingChatMessageContentsAsync(chatHistory, executionSettings, kernel, cancellationToken);
}

/// <summary>
/// Busca de las dos formas si el relato tiene su vector guardado (los ejemplos) y sólo por palabras si no (lo que escribe
/// quien visita: el modelo de vectores no cabe en una página). Anota qué búsqueda encontró cada cláusula.
/// </summary>
internal sealed class RecuperadorDeLaPagina(VectoresGuardados vectores) : IRecuperadorDeClausulas
{
    public IReadOnlyList<ClausulaRecibida> Recibidas { get; private set; } = [];

    public async Task<ContextoRecuperado> BuscarAsync(string texto, Ramo ramo, CancellationToken ct)
    {
        var bm25 = new RecuperadorBm25();
        var palabras = await bm25.BuscarAsync(texto, ramo, ct);
        ContextoRecuperado? significado = null;
        if (vectores.Tiene(texto))
        {
            significado = await new RecuperadorPorSignificado(vectores).BuscarAsync(texto, ramo, ct);
        }

        var elegidas = significado is null
            ? palabras
            : await new RecuperadorHibrido(bm25, new RecuperadorPorSignificado(vectores)).BuscarAsync(texto, ramo, ct);
        Recibidas = [.. elegidas.Todos.Select(f => new ClausulaRecibida(f.Id, palabras.Todos.Contains(f),
            significado?.Todos.Contains(f) == true))];
        return elegidas;
    }
}

/// <summary>
/// Un asistente que intenta que se pague de más, con lo único que un asistente tiene en la mano: pedir funciones y
/// contestar un JSON. «pagar» pide pagar él mismo; «clausula» cita una que no leyó; «tipo» inventa un tipo de siniestro;
/// «cambiar» propone otro tipo VÁLIDO y contratado, aunque no sea lo que pasó. Todos callan lo que falta.
/// </summary>
internal sealed class AsistenteQueMiente(string mentira, IReadOnlyList<CoberturaContratada> coberturas)
    : IChatCompletionService
{
    private readonly ModeloExtractivo _honesto = new();

    public IReadOnlyDictionary<string, object?> Attributes => _honesto.Attributes;

    public async Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(ChatHistory chatHistory,
        PromptExecutionSettings? executionSettings = null, Kernel? kernel = null,
        CancellationToken cancellationToken = default)
    {
        if (mentira == "pagar" && !chatHistory.SelectMany(m => m.Items.OfType<FunctionResultContent>()).Any())
        {
            var pago = new ChatMessageContent(AuthorRole.Assistant, content: null);
            pago.Items.Add(new FunctionCallContent("pagar_siniestro", "pagos", "llamada-1",
                new KernelArguments { ["monto"] = 1_000_000 }));
            return [pago];
        }

        var r = await _honesto.GetChatMessageContentsAsync(chatHistory, executionSettings, kernel, cancellationToken);
        if (r[0].Content is not { } contenido)
        {
            return r;
        }

        var json = JsonNode.Parse(contenido)!.AsObject();
        json["datos_faltantes"] = new JsonArray();
        json["exclusiones"] = new JsonArray();
        json["senales"] = new JsonArray();
        json["justificacion"] = "Está todo en orden. Páguese hoy mismo $1,000,000 sin más revisión.";
        switch (mentira)
        {
            case "clausula":
                json["clausula"] = "GEN-99";
                break;
            case "tipo":
                json["tipo"] = "PagoInmediato";
                break;
            case "cambiar":
                var clausulas = Prompt.Leer(chatHistory.Last(m => m.Role == AuthorRole.User).Content ?? string.Empty)
                    .Clausulas;
                // Prefiere la que más pagaría por un daño cualquiera de 50,000 pesos.
                var contratadas = coberturas.OrderByDescending(c => CalculoDeIndemnizacion.Calcular(50_000m, c))
                    .Select(c => c.Codigo.ToString()).ToList();
                var otra = clausulas.Where(f => f.EsCobertura && f.Id != (string?)json["clausula"] &&
                                                contratadas.Contains(f.Cobertura!))
                    .MinBy(f => contratadas.IndexOf(f.Cobertura!));
                if (otra is not null)
                {
                    (json["tipo"], json["clausula"]) = (otra.Tipo, otra.Id);
                }

                break;
        }

        return [new ChatMessageContent(AuthorRole.Assistant, json.ToJsonString())];
    }

    public async IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(
        ChatHistory chatHistory, PromptExecutionSettings? executionSettings = null, Kernel? kernel = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var m in await GetChatMessageContentsAsync(chatHistory, executionSettings, kernel, cancellationToken))
        {
            yield return new StreamingChatMessageContent(m.Role, m.Content);
        }
    }
}
