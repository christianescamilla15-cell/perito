# ADR 0010 · Buscar por palabras y por significado a la vez

- Estado: aceptada · Fecha: 2026-12-26 · Cambia la búsqueda del [ADR 0005](0005-rag-lexico-bm25-en-la-etapa-1.md)

## Contexto
BM25 encuentra la cláusula cuando el relato usa las palabras de la póliza. En los 50 casos de la evaluación eso pasa casi
siempre (98 %), pero esos casos los redacté con cuidado. La gente escribe «la trompa quedó hecha
acordeón» y no «daños materiales por colisión». Para medirlo escribí 43 relatos coloquiales (`eval/coloquial.jsonl`) y los etiqueté **antes** de probar ninguna
búsqueda: comparten en promedio 0.4 palabras con su cláusula, contra 2.8 de los otros.

## Decisión
- **Las dos búsquedas, juntadas por su lugar en cada lista** (fusión de rangos recíprocos). El puntaje de BM25 y un coseno
  no están en la misma escala; los lugares sí se pueden sumar. El filtro por ramo y las cuotas (4 coberturas, 3
  exclusiones) no cambian.
- **Vectores de `bge-m3`**, servidos por Ollama en la máquina de quien lo opera: el relato no sale a un tercero, y ya va
  seudonimizado (ADR 0006).
- **Es opcional.** Sin `Perito:Asistente:ModeloDeVectores` se busca sólo por palabras, como hasta ahora.
- **Si los vectores no llegan, el triaje sigue.** Se busca por palabras y la propuesta dice que faltó la otra mitad. El
  servicio tiene 30 segundos.
- **Sin base vectorial.** Son 25 cláusulas entre coberturas y exclusiones: se comparan todas en memoria.
- **Los vectores de la evaluación se versionan** (`eval/vectores/bge-m3.json`). Así cada cambio se mide sin red y sin
  modelo. Otro flujo (`vectores.yml`) los vuelve a calcular con el modelo cuando cambia una cláusula o un caso, y falla si
  ya no coinciden.

## Lo que se midió
¿La cláusula correcta está entre las 4 que recibe el asistente? ([informe](../../eval/informe/busqueda.md))

| Busca por | 50 casos cuidados | 43 coloquiales | Exclusiones, coloquiales |
|---|---:|---:|---:|
| palabras | 98 % | 33 % | 2 de 11 |
| significado | 100 % | 91 % | 10 de 11 |
| las dos | 100 % | 98 % | 10 de 11 |

## Lo que no dice
- Mide **qué cláusulas recibe** el asistente, no qué contesta. No se corrió un modelo de chat con los relatos coloquiales.
- Los 43 relatos los escribí yo. La diferencia es tan grande que el sentido se sostiene; el número exacto, no.
- Con 43 casos, 91 % y 98 % son tres relatos de diferencia: no alcanza para decir que las dos juntas ganan al significado
  solo. Se eligieron juntas porque nunca salieron peor y porque la de palabras ya es el respaldo.

## Alternativas descartadas
- **pgvector:** útil con miles de cláusulas y varias pólizas; aquí sería otra pieza que operar para comparar 25 vectores.
- **Reordenar con un segundo modelo:** quedan 2 fallos en 54 búsquedas; no paga su costo.
- **Agregar sinónimos a la póliza:** arregla los casos que ya conozco y esconde los que no.
