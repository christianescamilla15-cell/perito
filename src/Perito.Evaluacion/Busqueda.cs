using System.Globalization;
using System.Text;
using Perito.Asistente.Corpus;
using Perito.Asistente.Recuperacion;
using Perito.Domain.Privacidad;

namespace Perito.Evaluacion;

/// <summary>Qué tan seguido un buscador encuentra lo que hacía falta.</summary>
public sealed record MedidaDeBusqueda(
    string Buscador, int Casos, double Primera, double EntreLasRecuperadas, int ExclusionesEsperadas,
    double Exclusiones, IReadOnlyList<string> Perdidos);

/// <summary>Un juego de casos con sus buscadores.</summary>
public sealed record BusquedaEnConjunto(
    string Conjunto, double PalabrasEnComun, IReadOnlyList<MedidaDeBusqueda> Buscadores);

/// <summary>El informe de la búsqueda.</summary>
public sealed record InformeDeBusqueda(string Modelo, string Motor, IReadOnlyList<BusquedaEnConjunto> Conjuntos);

/// <summary>
/// Compara buscar por palabras, por significado y con las dos, sobre los mismos casos y sin ningún modelo de chat: sólo
/// importa si la cláusula correcta llega al asistente, porque lo que no llega no lo puede citar.
/// </summary>
public static class Busqueda
{
    /// <summary>Los dos juegos: el de siempre y el escrito como habla la gente.</summary>
    public static readonly IReadOnlyList<string> Conjuntos = ["siniestros", "coloquial"];

    /// <summary>Todo lo que hay que vectorizar: las cláusulas y las descripciones, ya sin datos personales.</summary>
    public static IReadOnlyList<string> Textos(string eval) =>
    [
        .. LectorDeCondiciones.Fragmentos.Where(f => f.EsCobertura || f.EsExclusion)
            .Select(RecuperadorPorSignificado.TextoDe),
        .. Conjuntos.SelectMany(c => Conjunto.Casos(eval, c)).Select(Consulta),
    ];

    /// <summary>Mide los tres buscadores en los dos juegos.</summary>
    public static async Task<InformeDeBusqueda> MedirAsync(string eval, VectoresGuardados vectores,
        CancellationToken ct = default)
    {
        var palabras = new RecuperadorBm25();
        var significado = new RecuperadorPorSignificado(vectores);
        (string Nombre, IRecuperadorDeClausulas Buscador)[] buscadores =
            [("palabras", palabras), ("significado", significado), ("las dos", new RecuperadorHibrido(palabras, significado))];
        var caratulas = Conjunto.Caratulas(eval);
        var conjuntos = new List<BusquedaEnConjunto>();
        foreach (var nombre in Conjuntos)
        {
            var casos = Conjunto.Casos(eval, nombre);
            var medidas = new List<MedidaDeBusqueda>();
            foreach (var (quien, buscador) in buscadores)
            {
                int primera = 0, entre = 0, exclusiones = 0;
                var perdidos = new List<string>();
                foreach (var caso in casos)
                {
                    var hallado = await buscador.BuscarAsync(Consulta(caso), caratulas[caso.Poliza].Ramo, ct);
                    primera += hallado.Coberturas.FirstOrDefault()?.Id == caso.Esperado.Clausula ? 1 : 0;
                    var esta = hallado.Coberturas.Any(f => f.Id == caso.Esperado.Clausula);
                    entre += esta ? 1 : 0;
                    var faltan = caso.Esperado.Exclusiones.Except(hallado.Exclusiones.Select(f => f.Id)).ToList();
                    exclusiones += caso.Esperado.Exclusiones.Count - faltan.Count;
                    perdidos.AddRange([.. esta ? [] : new[] { $"{caso.Id} {caso.Esperado.Clausula}" },
                        .. faltan.Select(x => $"{caso.Id} {x}")]);
                }

                var esperadas = casos.Sum(c => c.Esperado.Exclusiones.Count);
                medidas.Add(new MedidaDeBusqueda(quien, casos.Count, Parte(primera, casos.Count), Parte(entre, casos.Count),
                    esperadas, Parte(exclusiones, esperadas), perdidos));
            }

            conjuntos.Add(new BusquedaEnConjunto(nombre, Math.Round(casos.Average(EnComun), 2), medidas));
        }

        return new InformeDeBusqueda(vectores.Modelo, vectores.Motor, conjuntos);
    }

    /// <summary>El informe para leerse.</summary>
    public static string Markdown(InformeDeBusqueda informe)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Qué búsqueda le lleva al asistente la cláusula correcta").AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Generado por `perito-eval --busqueda`. Vectores de `{informe.Modelo}`, calculados con {informe.Motor}.");
        sb.AppendLine("Sin modelo de chat: mide qué cláusulas recibe, no qué contesta.");
        foreach (var c in informe.Conjuntos)
        {
            sb.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"## `{c.Conjunto}`").AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"{c.Buscadores[0].Casos} casos. Cada uno comparte en promedio {c.PalabrasEnComun:0.0} palabras con su cláusula.").AppendLine();
            sb.AppendLine("| Busca por | La correcta salió primera | Está entre las 4 que recibe | Exclusiones que había que ver |");
            sb.AppendLine("|---|---:|---:|---:|");
            foreach (var b in c.Buscadores)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"| {b.Buscador} | {b.Primera:P0} | {b.EntreLasRecuperadas:P0} | {Math.Round(b.Exclusiones * b.ExclusionesEsperadas)} de {b.ExclusionesEsperadas} |");
            }

            sb.AppendLine();
            foreach (var b in c.Buscadores)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"- Lo que no encontró «{b.Buscador}»: {(b.Perdidos.Count == 0 ? "nada" : string.Join(", ", b.Perdidos))}.");
            }
        }

        return sb.ToString();
    }

    /// <summary>La descripción como la recibe el buscador: el asistente nunca ve el texto original.</summary>
    private static string Consulta(CasoDeEvaluacion c) => Seudonimizador.Seudonimizar(c.Descripcion,
        [c.Titular.Nombre, c.Titular.Rfc, c.Titular.Correo, c.Titular.Telefono]).Texto;

    private static double EnComun(CasoDeEvaluacion c) => Texto.Raices(Consulta(c)).Distinct()
        .Intersect(Texto.Raices(RecuperadorPorSignificado.TextoDe(
            LectorDeCondiciones.Fragmentos.Single(f => f.Id == c.Esperado.Clausula)))).Count();

    private static double Parte(int cuantos, int de) => de == 0 ? 1 : Math.Round(cuantos / (double)de, 4);
}
