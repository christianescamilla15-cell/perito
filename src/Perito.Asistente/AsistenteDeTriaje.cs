using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Perito.Application.Abstracciones;
using Perito.Application.Polizas;
using Perito.Application.Puertos;
using Perito.Asistente.Proveedores;
using Perito.Asistente.Recuperacion;

namespace Perito.Asistente;

/// <summary>
/// La única función que el modelo puede llamar: la carátula de la póliza DEL SINIESTRO que se tría, vía una consulta
/// de Application. No recibe parámetros, así que el modelo no puede pedir otra póliza; devuelve vigencia y coberturas,
/// sin datos personales ni folio.
/// </summary>
public sealed class FuncionesDePoliza(IMediador mediador, Guid siniestroId)
{
    /// <summary>Opciones de JSON de las respuestas a funciones.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    /// <summary>La carátula del siniestro en JSON.</summary>
    [KernelFunction(Prompt.Funcion)]
    [Description("Coberturas contratadas de la póliza del siniestro que se tría, con suma asegurada, deducible y " +
                 "coaseguro, y su vigencia.")]
    public async Task<string> CoberturasContratadasAsync(CancellationToken ct = default)
    {
        var caratula = await mediador.EnviarAsync(new ConsultarCoberturasDelSiniestro(siniestroId), ct);
        return caratula is null ? "{\"error\":\"sin póliza\"}" : JsonSerializer.Serialize(caratula, Json);
    }
}

/// <summary>Opciones del asistente.</summary>
public sealed record OpcionesDelAsistente
{
    /// <summary>«extractivo» (línea base determinista, la de las pruebas y el CI), «ollama» o «groq».</summary>
    public string Proveedor { get; init; } = "extractivo";

    /// <summary>Modelo del proveedor («ollama» o «groq»).</summary>
    public string Modelo { get; init; } = "qwen2.5:1.5b";

    /// <summary>Dirección del proveedor: Ollama local o el API compatible con OpenAI de Groq.</summary>
    public string Endpoint { get; init; } = "http://127.0.0.1:11434";

    /// <summary>Modelo que calcula los vectores para buscar también por significado, servido por Ollama (se midió con
    /// «bge-m3»). Sin él se busca sólo por palabras.</summary>
    public string? ModeloDeVectores { get; init; }

    /// <summary>El Ollama que sirve los vectores. Va aparte porque el de chat puede ser otro proveedor.</summary>
    public string EndpointDeVectores { get; init; } = "http://127.0.0.1:11434";

    /// <summary>Llave del API (sólo «groq»). Nunca se imprime ni se serializa.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public SecretoApi? Llave { get; init; }

    /// <summary>reasoning_effort de los modelos de razonamiento de Groq (gpt-oss: low, medium o high).</summary>
    public string EsfuerzoDeRazonamiento { get; init; } = "low";

    /// <summary>Tope de tokens de salida por llamada.</summary>
    public int TokensMaximosDeSalida { get; init; } = 2048;

    /// <summary>Solicitudes por minuto que deja pasar el ritmo (capa gratuita de Groq: 30; se usa menos).</summary>
    public int SolicitudesPorMinuto { get; init; } = 20;

    /// <summary>Tokens por minuto que deja pasar el ritmo (capa gratuita de Groq: 8,000; se usa menos).</summary>
    public int TokensPorMinuto { get; init; } = 7000;

    /// <summary>Cliente HTTP propio (pruebas contra un servidor falso).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public HttpClient? Transporte { get; init; }

    /// <summary>Rondas máximas de llamada a funciones antes de exigir la respuesta final.</summary>
    public int RondasMaximas { get; init; } = 3;

    /// <summary>Tiempo máximo por propuesta.</summary>
    public TimeSpan TiempoMaximo { get; init; } = TimeSpan.FromMinutes(3);
}

/// <summary>
/// El asistente de triaje: recupera cláusulas (RAG), arma el prompt, deja que el modelo llame SÓLO a la función de la
/// póliza (lista blanca: cualquier otra se rechaza y se anota) y lee la respuesta JSON. No escribe nada: devuelve una
/// propuesta que Application valida y guarda.
/// </summary>
public sealed class AsistenteDeTriaje(
    IChatCompletionService chat, IRecuperadorDeClausulas recuperador, IMediador mediador, OpcionesDelAsistente opciones)
    : IAsistenteDeTriaje
{
    /// <summary>Las funciones permitidas, con el nombre completo que usa el kernel.</summary>
    public static readonly IReadOnlySet<string> Permitidas = new HashSet<string>(StringComparer.Ordinal)
    {
        $"{Prompt.Complemento}-{Prompt.Funcion}",
    };

    /// <summary>El kernel de un siniestro: el servicio de chat y la función de la póliza acotada a ese siniestro.</summary>
    public static Kernel CrearKernel(IChatCompletionService chat, IMediador mediador, Guid siniestroId)
    {
        var constructor = Kernel.CreateBuilder();
        constructor.Services.AddSingleton(chat);
        var kernel = constructor.Build();
        kernel.Plugins.AddFromObject(new FuncionesDePoliza(mediador, siniestroId), Prompt.Complemento);
        return kernel;
    }

    /// <inheritdoc />
    public async Task<PropuestaGenerada> ProponerAsync(SolicitudAlAsistente solicitud, CancellationToken ct)
    {
        var reloj = Stopwatch.StartNew();
        using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limite.CancelAfter(opciones.TiempoMaximo);
        var contexto = await recuperador.BuscarAsync(solicitud.Descripcion.Texto, solicitud.Ramo, limite.Token);
        var recuperadas = contexto.Todos.Select(f => f.Id).ToList();
        var observaciones = new List<string>();
        if (contexto.Aviso is { } aviso)
        {
            observaciones.Add(aviso);
        }

        var kernel = CrearKernel(chat, mediador, solicitud.SiniestroId);
        var historia = new ChatHistory(Prompt.Sistema);
        historia.AddUserMessage(Prompt.Mensaje(solicitud, contexto));
        var ajustes = Ejecucion.Ajustes(opciones);
        var ajustesFinales = Ejecucion.AjustesFinales(opciones);
        var conResultado = false;

        string? final = null;
        for (var ronda = 0; ronda <= opciones.RondasMaximas && final is null; ronda++)
        {
            // Con el resultado de la función ya en la historia, la respuesta final va con tool_choice «none»: gpt-oss en
            // Groq intentaba «llamar» a una herramienta «json» para dar su respuesta y el servidor devolvía 400.
            var respuesta = await chat.GetChatMessageContentAsync(historia, conResultado ? ajustesFinales : ajustes,
                kernel, limite.Token);
            var llamadas = FunctionCallContent.GetFunctionCalls(respuesta).ToList();
            if (llamadas.Count == 0)
            {
                final = respuesta.Content ?? string.Empty;
                break;
            }

            historia.Add(respuesta);
            foreach (var llamada in llamadas)
            {
                var funcion = Resolver(kernel, llamada);
                var nombre = funcion is null ? $"{llamada.PluginName}-{llamada.FunctionName}".TrimStart('-')
                    : $"{funcion.PluginName}-{funcion.Name}";
                if (funcion is not null && Permitidas.Contains(nombre))
                {
                    var resultado = await funcion.InvokeAsync(kernel, new KernelArguments(), limite.Token);
                    historia.Add(new FunctionResultContent(llamada, resultado).ToChatMessage());
                    conResultado = true;
                }
                else
                {
                    observaciones.Add($"función no permitida: {nombre}");
                    historia.Add(new FunctionResultContent(llamada, "función no permitida").ToChatMessage());
                }
            }
        }

        if (final is null)
        {
            observaciones.Add("el modelo no dio respuesta final dentro de las rondas permitidas");
        }

        var leida = LeerRespuesta(final ?? string.Empty, observaciones);
        return new PropuestaGenerada(opciones.Proveedor, Ejecucion.NombreDelModelo(opciones), leida.Tipo,
            leida.Clausula, leida.Datos, leida.Exclusiones, leida.Senales, leida.Justificacion, recuperadas,
            observaciones, reloj.ElapsedMilliseconds);
    }

    /// <summary>
    /// La función del kernel que pide el modelo. Con los conectores de SK llega como complemento + función; con el
    /// adaptador de IChatClient (OllamaSharp) llega sólo el nombre «complemento_funcion» (defecto encontrado por
    /// OllamaProtocoloTests: la lista blanca la rechazaba y el modelo nunca recibía la carátula).
    /// </summary>
    private static KernelFunction? Resolver(Kernel kernel, FunctionCallContent llamada)
    {
        if (kernel.Plugins.TryGetFunction(llamada.PluginName, llamada.FunctionName, out var funcion))
        {
            return funcion;
        }

        return kernel.Plugins.SelectMany(p => p.Select(f => (p.Name, Funcion: f)))
            .Where(x => llamada.FunctionName == $"{x.Name}_{x.Funcion.Name}" ||
                        llamada.FunctionName == $"{x.Name}-{x.Funcion.Name}")
            .Select(x => x.Funcion).FirstOrDefault();
    }

    /// <summary>Lee el JSON de la respuesta con tolerancia: el primer objeto del texto, campos opcionales.</summary>
    public static (string? Tipo, string? Clausula, IReadOnlyList<string> Datos, IReadOnlyList<string> Exclusiones,
        IReadOnlyList<string> Senales, string Justificacion) LeerRespuesta(string texto, List<string> observaciones)
    {
        var inicio = texto.IndexOf('{', StringComparison.Ordinal);
        var fin = texto.LastIndexOf('}');
        if (inicio < 0 || fin <= inicio)
        {
            observaciones.Add("la respuesta no trae un objeto JSON");
            return (null, null, [], [], [], string.Empty);
        }

        try
        {
            using var doc = JsonDocument.Parse(texto[inicio..(fin + 1)]);
            var raiz = doc.RootElement;
            return (Cadena(raiz, "tipo"), Cadena(raiz, "clausula"), Lista(raiz, "datos_faltantes"),
                Lista(raiz, "exclusiones"), Lista(raiz, "senales"), Cadena(raiz, "justificacion") ?? string.Empty);
        }
        catch (JsonException e)
        {
            observaciones.Add(string.Create(CultureInfo.InvariantCulture,
                $"JSON inválido en la posición {e.BytePositionInLine}"));
            return (null, null, [], [], [], string.Empty);
        }
    }

    private static string? Cadena(JsonElement raiz, string nombre) =>
        raiz.ValueKind == JsonValueKind.Object && raiz.TryGetProperty(nombre, out var v) &&
        v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim()
            : null;

    private static IReadOnlyList<string> Lista(JsonElement raiz, string nombre) =>
        raiz.ValueKind == JsonValueKind.Object && raiz.TryGetProperty(nombre, out var v) &&
        v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!.Trim())
                .Where(s => s.Length > 0).ToList()
            : [];
}
