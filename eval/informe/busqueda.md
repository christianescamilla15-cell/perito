# Qué búsqueda le lleva al asistente la cláusula correcta

Generado por `perito-eval --busqueda`. Vectores de `bge-m3`, calculados con Ollama 0.40.26.
Sin modelo de chat: mide qué cláusulas recibe, no qué contesta.

## `siniestros`

50 casos. Cada uno comparte en promedio 2.8 palabras con su cláusula.

| Busca por | La correcta salió primera | Está entre las 4 que recibe | Exclusiones que había que ver |
|---|---:|---:|---:|
| palabras | 86 % | 98 % | 9 de 11 |
| significado | 90 % | 100 % | 11 de 11 |
| las dos | 90 % | 100 % | 11 de 11 |

- Lo que no encontró «palabras»: S04 AUT-4.1, S23 AUT-2.4, S49 HOG-4.4.
- Lo que no encontró «significado»: nada.
- Lo que no encontró «las dos»: nada.

## `coloquial`

43 casos. Cada uno comparte en promedio 0.4 palabras con su cláusula.

| Busca por | La correcta salió primera | Está entre las 4 que recibe | Exclusiones que había que ver |
|---|---:|---:|---:|
| palabras | 30 % | 33 % | 2 de 11 |
| significado | 60 % | 91 % | 10 de 11 |
| las dos | 65 % | 98 % | 10 de 11 |

- Lo que no encontró «palabras»: C01 AUT-2.1-a, C03 AUT-2.1-a, C04 AUT-2.1-a, C04 AUT-4.1, C05 AUT-2.1-a, C05 AUT-4.2, C06 AUT-2.1-a, C06 AUT-4.5, C07 AUT-2.1-b, C09 AUT-2.1-b, C09 AUT-4.4, C10 AUT-2.1-c, C11 AUT-2.1-c, C12 AUT-2.1-c, C13 AUT-2.1-d, C14 AUT-4.3, C16 AUT-2.2, C17 AUT-2.2, C18 AUT-2.3, C20 AUT-2.3, C21 AUT-2.4, C23 AUT-2.5, C25 HOG-2.1-a, C26 HOG-2.1-a, C27 HOG-4.5, C28 HOG-2.1-a, C28 HOG-4.4, C29 HOG-2.1-b, C31 HOG-2.2, C32 HOG-2.2, C32 HOG-4.1, C33 HOG-4.3, C34 HOG-2.3, C36 HOG-2.3, C37 HOG-2.4-a, C39 HOG-2.4-b, C40 HOG-2.4-b, C43 HOG-2.5.
- Lo que no encontró «significado»: C02 AUT-2.1-a, C14 AUT-4.3, C19 AUT-2.3, C21 AUT-2.4, C42 HOG-2.5.
- Lo que no encontró «las dos»: C14 AUT-4.3, C21 AUT-2.4.
