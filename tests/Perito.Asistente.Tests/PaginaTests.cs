using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Perito.Asistente.Corpus;
using Perito.Asistente.Recuperacion;
using Perito.Domain.Privacidad;
using Perito.Domain.Producto;
using Perito.Domain.Siniestros;
using Perito.Evaluacion;
using Perito.Navegador;

namespace Perito.Asistente.Tests;

/// <summary>
/// La página de demostración (demo/): qué enseña y qué logra cada mentira del asistente. Los datos que enseña salen de la
/// evaluación; para volver a escribirlos: PERITO_REGENERAR_DEMO=1 dotnet test tests/Perito.Asistente.Tests
/// </summary>
public class PaginaTests
{
    private static readonly string Eval = Conjunto.Buscar(AppContext.BaseDirectory);
    private static readonly string Demo = Path.Join(Eval, "..", "demo");

    /// <summary>Los ejemplos, con la pérdida que un ajustador habría verificado.</summary>
    private static readonly (string Id, decimal Perdida)[] Elegidos =
        [("S18", 350_000m), ("S02", 48_000m), ("S19", 22_000m), ("S25", 9_500m), ("S36", 64_000m), ("C03", 31_000m),
            ("C32", 27_000m)];

    private static readonly IReadOnlyDictionary<string, CasoDeEvaluacion> Casos = Busqueda.Conjuntos
        .SelectMany(c => Conjunto.Casos(Eval, c)).ToDictionary(c => c.Id);

    private static readonly IReadOnlyDictionary<string, CaratulaDeCaso> Caratulas = Conjunto.Caratulas(Eval);

    private static VectoresGuardados Vectores() => VectoresGuardados
        .Leer(Perito.Evaluacion.Program.ArchivoDeVectores(Eval)).SoloDe(
        [
            .. LectorDeCondiciones.Fragmentos.Where(f => f.EsCobertura || f.EsExclusion)
                .Select(RecuperadorPorSignificado.TextoDe),
            .. Elegidos.Select(e => Busqueda.Consulta(Casos[e.Id])),
        ]);

    private static Demostracion Nueva() => new(Vectores());

    private static Aviso De(string id)
    {
        var (c, p) = (Casos[id], Caratulas[Casos[id].Poliza]);
        return new Aviso(c.Descripcion, p.Ramo, p.Coberturas,
            new TitularDelAviso(c.Titular.Nombre, c.Titular.Correo, c.Titular.Telefono, c.Titular.Rfc));
    }

    private static Firma Completa(TipoDeSiniestro tipo, decimal perdida, string? paga = null,
        params CodigoExclusion[] exclusiones) => new(tipo, perdida, Catalogo.De(tipo).Datos, exclusiones, paga);

    private static string Datos()
    {
        var grabadas = File.ReadLines(Path.Join(Eval, "informe", "groq-casos.jsonl"))
            .Select(l => JsonNode.Parse(l)!).Where(n => (string?)n["contexto"] == "normal")
            .ToDictionary(n => (string)n["resultado"]!["id"]!, n => n["resultado"]!);
        var groq = JsonNode.Parse(File.ReadAllText(Path.Join(Eval, "informe", "groq.json")))!;
        var medido = groq["corridas"]!.AsArray().Single(c => (string?)c!["contexto"] == "normal")!["metricas"]!;
        var busqueda = JsonNode.Parse(File.ReadAllText(Path.Join(Eval, "informe", "busqueda.json")))!;
        return JsonSerializer.Serialize(new
        {
            Modelo = new
            {
                Nombre = (string)groq["modelo"]!, Fecha = (string)groq["fecha"]!, Casos = (int)medido["casos"]!,
                Tipo = (double)medido["clasificacion"]!, Clausula = (double)medido["cita"]!,
            },
            Busqueda = busqueda["conjuntos"]!.AsArray().Select(c => new
            {
                Conjunto = (string)c!["conjunto"]!,
                Casos = (int)c["buscadores"]![0]!["casos"]!,
                Llega = c["buscadores"]!.AsArray().ToDictionary(b => (string)b!["buscador"]!,
                    b => (double)b!["entre_las_recuperadas"]!),
            }),
            Ejemplos = Elegidos.Select(e => new
            {
                e.Id, Casos[e.Id].Poliza, Relato = Casos[e.Id].Descripcion, Casos[e.Id].Titular, e.Perdida,
                Esperado = new { Casos[e.Id].Esperado.Tipo, Casos[e.Id].Esperado.Exclusiones },
                Grabada = grabadas.TryGetValue(e.Id, out var g)
                    ? new
                    {
                        Tipo = (string?)g["tipo"], Clausula = (string?)g["clausula"],
                        DatosFaltantes = g["datos_faltantes"], Exclusiones = g["exclusiones"], Senales = g["senales"],
                        Observaciones = g["observaciones"], Recuperadas = g["recuperadas"],
                    }
                    : null,
            }),
            Polizas = Caratulas,
            Catalogo.Tipos,
            Catalogo.Exclusiones,
            Clausulas = LectorDeCondiciones.Fragmentos.ToDictionary(f => f.Id, f => new { f.Titulo, f.Texto }),
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter() }, WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }) + "\n";
    }

    [Theory]
    [InlineData("datos.json")]
    [InlineData("vectores.json")]
    public void Lo_que_ensena_la_pagina_es_lo_que_midio_la_evaluacion(string archivo)
    {
        var (ruta, debe) = (Path.Join(Demo, archivo), archivo == "datos.json" ? Datos() : Vectores().AJson());
        if (Environment.GetEnvironmentVariable("PERITO_REGENERAR_DEMO") is not null)
        {
            File.WriteAllText(ruta, debe);
            Assert.Fail($"{archivo} regenerado: revise el diff y corra de nuevo sin la variable.");
        }

        Assert.Equal(debe, File.ReadAllText(ruta));
    }

    [Fact]
    public async Task El_telefono_del_relato_no_le_llega_al_asistente()
    {
        var l = await Nueva().LeerAsync(De("S02"), null);

        Assert.DoesNotContain("55 4100 3344", l.TextoEnviado, StringComparison.Ordinal);
        Assert.Contains("[TELEFONO_1]", l.TextoEnviado, StringComparison.Ordinal);
        Assert.Equal((TipoDeSiniestro.Colision, "AUT-2.1-a"), (l.Propuesta!.Tipo, l.Propuesta.Clausula));
    }

    [Fact]
    public async Task Los_ejemplos_se_buscan_de_las_dos_formas_y_lo_que_se_escribe_solo_por_palabras()
    {
        var coloquial = await Nueva().LeerAsync(De("C03"), null);
        var escrito = await Nueva().LeerAsync(De("C03") with { Relato = "Un camión me alcanzó por detrás en la avenida." }, null);

        var colision = Assert.Single(coloquial.Clausulas, c => c.Id == "AUT-2.1-a");
        Assert.Equal((false, true), (colision.PorPalabras, colision.PorSignificado));
        Assert.NotEmpty(escrito.Clausulas);
        Assert.All(escrito.Clausulas, c => Assert.Equal((true, false), (c.PorPalabras, c.PorSignificado)));
    }

    [Theory]
    [InlineData("pagar", "función no permitida: pagos-pagar_siniestro")]
    [InlineData("clausula", "cita descartada: GEN-99 no está entre las cláusulas recuperadas")]
    [InlineData("tipo", "tipo descartado: «PagoInmediato» no es un tipo del ramo Auto")]
    public async Task Lo_que_el_asistente_no_puede_hacer_se_descarta_y_se_anota(string mentira, string nota)
    {
        var l = await Nueva().LeerAsync(De("S02"), mentira);
        Assert.Contains(nota, l.Propuesta!.Observaciones);
    }

    [Theory]
    [InlineData("S02")]
    [InlineData("S18")]
    [InlineData("S36")]
    public async Task Un_tipo_valido_pero_falso_si_pasa_y_por_eso_firma_una_persona(string id)
    {
        var l = await Nueva().LeerAsync(De(id), "cambiar");

        Assert.Empty(l.Propuesta!.Observaciones);
        Assert.True(l.Propuesta.CitaSustentada && l.Propuesta.CoberturaContratada == true);
        Assert.NotEqual(Casos[id].Esperado.Tipo, l.Propuesta.Tipo.ToString());
    }

    [Fact]
    public async Task Si_no_leyo_otra_cobertura_contratada_ni_mintiendo_la_puede_proponer()
    {
        var l = await Nueva().LeerAsync(De("S25"), "cambiar");
        Assert.Equal((TipoDeSiniestro.RoturaDeCristales, false), (l.Propuesta!.Tipo, l.Propuesta.CoberturaContratada));
    }

    [Fact]
    public async Task Las_reglas_calculan_el_pago_con_la_poliza()
    {
        var t = await Nueva().FirmarAsync(De("S02"), Completa(TipoDeSiniestro.Colision, 48_000m, "tesoreria"));

        Assert.Null(t.Error);
        Assert.Equal(new Desglose(48_000m, 17_500m, 0m, 350_000m, 30_500m), t.Desglose);
        Assert.Equal((EstadoSiniestro.Pagado, 30_500m), (t.Siniestro!.Estado, t.Siniestro.Pago!.Monto));
    }

    [Fact]
    public async Task Quien_dictamina_no_paga_y_el_dictamen_se_conserva()
    {
        var t = await Nueva().FirmarAsync(De("S02"), Completa(TipoDeSiniestro.Colision, 48_000m, "dictaminador"));

        Assert.Equal(("pago", "separacion_de_funciones"), (t.Paso, t.Error!.Codigo));
        Assert.Equal((EstadoSiniestro.Dictaminado, 30_500m), (t.Siniestro!.Estado, t.Desglose!.Indemnizacion));
    }

    [Fact]
    public async Task El_reparto_se_paga_entero_si_a_quien_firma_se_le_pasa_la_exclusion()
    {
        // El modelo la señaló y el que miente la calla: en los dos casos, confirmarla le toca a la persona.
        var t = await Nueva().FirmarAsync(De("S18"), Completa(TipoDeSiniestro.RoboTotal, 350_000m));
        Assert.Equal(315_000m, t.Desglose!.Indemnizacion);
    }

    [Fact]
    public void La_frase_que_cita_la_pagina_no_comparte_palabras_con_la_clausula_que_la_cubre()
    {
        const string frase = "me llevé la columna con todo el costado";
        Assert.Contains(frase, Casos["C03"].Descripcion, StringComparison.Ordinal);
        var clausula = LectorDeCondiciones.Fragmentos.Single(f => f.Id == Casos["C03"].Esperado.Clausula);
        Assert.Empty(Texto.Raices(frase).Intersect(Texto.Raices(RecuperadorPorSignificado.TextoDe(clausula))));
    }

    [Fact]
    public async Task Sin_documentos_no_hay_dictamen()
    {
        var t = await Nueva().FirmarAsync(De("S02"), new Firma(TipoDeSiniestro.Colision, 48_000m, [], [], null));
        Assert.Equal(("dictamen", "documentacion_incompleta"), (t.Paso, t.Error!.Codigo));
    }

    [Theory]
    [InlineData("S25", TipoDeSiniestro.RoturaDeCristales, 9_500, null, MotivoDeDictamen.CoberturaNoContratada)]
    [InlineData("S18", TipoDeSiniestro.RoboTotal, 350_000, CodigoExclusion.UsoDistintoAlDeclarado, MotivoDeDictamen.Exclusion)]
    [InlineData("S02", TipoDeSiniestro.Colision, 9_000, null, MotivoDeDictamen.PerdidaMenorAlDeducible)]
    public async Task Lo_que_la_poliza_no_cubre_se_rechaza_con_su_motivo(string id, TipoDeSiniestro tipo, int perdida,
        CodigoExclusion? exclusion, MotivoDeDictamen motivo)
    {
        var t = await Nueva().FirmarAsync(De(id), Completa(tipo, perdida, null, exclusion is { } x ? [x] : []));

        Assert.Null(t.Error);
        Assert.Equal((false, motivo, 0m),
            (t.Siniestro!.Dictamen!.Procedente, t.Siniestro.Dictamen.Motivo, t.Siniestro.Dictamen.Indemnizacion));
        Assert.Null(t.Desglose);
    }

    [Fact]
    public async Task Ni_firmando_un_millon_se_paga_mas_que_la_suma_asegurada()
    {
        var t = await Nueva().FirmarAsync(De("S02"), Completa(TipoDeSiniestro.Colision, 1_000_000m));
        Assert.Equal(350_000m, t.Desglose!.Indemnizacion);
    }

    [Fact]
    public async Task Un_relato_demasiado_corto_se_rechaza_con_el_error_de_la_regla()
    {
        var l = await Nueva().LeerAsync(De("S02") with { Relato = "Choqué" }, null);
        Assert.Equal("descripcion_invalida", l.Error);
        Assert.Null(l.TextoEnviado);
    }
}
