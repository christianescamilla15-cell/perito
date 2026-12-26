# Runbook · Perito

## Despliegue

**La API no está desplegada**: no hay imagen de contenedor, ambiente ni pipeline de entrega. Lo público es la
[página de demostración](#página-de-demostración), que no tiene servidor. El CI compila, prueba, evalúa y escanea cada
cambio. La imagen, el despliegue por pipeline con prueba de humo y la reversa ensayada
son la etapa 3 de [`docs/PLAN.md`](docs/PLAN.md).

## Correr la API en local

```bash
export DOCKER_CONFIG=${DOCKER_CONFIG:-$HOME/.docker}
docker run -d --name perito-pg --memory 512m -e POSTGRES_PASSWORD=local -p 127.0.0.1:15432:5432 \
  postgres:16-alpine@sha256:f2f98726820d0342055351c6e9d36e705f5bfffb3dd53ff556325114b08afb6d
export ConnectionStrings__Perito='Host=127.0.0.1;Port=15432;Database=perito;Username=postgres;Password=local'
export Perito__Cifrado__Llaves__k1="$(openssl rand -base64 32)"   # guárdela: sin ella no se descifra nada
export Perito__Jwt__Llave="$(openssl rand -base64 32)"
export Perito__MigrarAlArrancar=true
dotnet run --project src/Perito.Api --urls http://127.0.0.1:5080
```

En el primer arranque EF Core registra un `fail: …Database.Connection[20004]` al comprobar que la base `perito` no
existe; enseguida la crea y aplica las migraciones (esperado; probado el 2026-11-25).

Prueba de humo (otra terminal, con las mismas variables):

```bash
curl -fsS http://127.0.0.1:5080/salud                                  # ok
TOKEN=$(python3 herramientas/token_local.py suscriptor suscriptor.uno)
curl -fsS -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d '{"nombre":"Persona Ficticia","rfc":"FEML850101AB1","correo":"p@example.com","telefono":"5541002233"}' \
  http://127.0.0.1:5080/api/asegurados                                  # 201 con {"id": …}
curl -s -o /dev/null -w '%{http_code}\n' -X POST http://127.0.0.1:5080/api/asegurados      # 401 sin token
```

Al terminar: `docker rm -f -v perito-pg` (también su volumen).

Con Ollama en lugar de la línea base: `export Perito__Asistente__Proveedor=ollama Perito__Asistente__Modelo=qwen2.5:1.5b`
y un `ollama serve` local con ese modelo descargado.

## Página de demostración

`demo/` más el programa compilado para el navegador (`src/Perito.Navegador`): archivos fijos, sin servidor ni base.

```bash
herramientas/armar_demo.sh /tmp/perito-pagina                     # carpeta nueva; ~14 MB, unos 4 MB comprimidos
python3 herramientas_ci/visitar_demo.py /tmp/perito-pagina        # la recorre en Chrome, en español y en inglés
```

Se publica esa carpeta tal cual; `vercel.json` trae sus encabezados. Los ejemplos salen de la evaluación. Si cambia un caso,
una cláusula o un informe, las pruebas de `PaginaTests` fallan; los datos se rehacen con
`PERITO_REGENERAR_DEMO=1 dotnet test tests/Perito.Asistente.Tests` (esa vez dos pruebas fallan a propósito, para que nadie lo
deje puesto) y se versionan.

El SDK de la página está fijo en `src/Perito.Navegador/global.json`, porque su candado depende de la versión exacta. Para
subirlo: cambiar el número, `dotnet restore --force-evaluate` en esa carpeta y versionar el candado.

## Vectores

Por omisión el asistente busca por palabras. Para que además busque por significado hace falta Ollama con `bge-m3` (1.2 GB):

```bash
ollama pull bge-m3
export Perito__Asistente__ModeloDeVectores=bge-m3
export Perito__Asistente__EndpointDeVectores=http://127.0.0.1:11434
```

Si Ollama no responde en 30 s, la propuesta sale igual, con lo que encontró por palabras, y lo dice en sus observaciones.

Los de la evaluación están guardados en `eval/vectores/bge-m3.json`. **Si cambia el texto de una cláusula o de un caso, hay que
volver a calcularlos**: el flujo `vectores` de GitHub corre en ese mismo PR, falla y deja los nuevos como artefacto; se bajan y
se versionan. A mano, con Ollama en la máquina:

```bash
dotnet run --project src/Perito.Evaluacion -c Release -- --vectores http://127.0.0.1:11434 --motor "Ollama 0.40.26" \
  --salida eval/vectores/bge-m3.json
dotnet run --project src/Perito.Evaluacion -c Release -- --busqueda eval/informe      # el informe que sale de ellos
```

## Evaluación del asistente

```bash
dotnet run --project src/Perito.Evaluacion -c Release -- --compuerta eval/umbrales.json   # regenera eval/informe/extractivo.*
dotnet run --project src/Perito.Evaluacion -c Release -- --proveedor ollama --modelo qwen2.5:1.5b
```

Con un LLM real por Groq (nunca en el CI). La llave la crea el dueño en la consola de Groq y vive sólo en un archivo
con permisos 600; no se pasa por línea de comandos ni por variables de entorno del CI:

```bash
install -m 600 /dev/null ~/.config/perito/groq.env && "${EDITOR:-nano}" ~/.config/perito/groq.env   # GROQ_API_KEY=…
dotnet run --project src/Perito.Evaluacion -c Release -- --proveedor groq --modelo openai/gpt-oss-120b \
  --fecha "$(date +%F)" --usd-entrada 0.15 --usd-cache 0.075 --usd-salida 0.60
```

Escribe `eval/informe/groq.{json,md}` con la comparación contra la línea base. Respeta la capa gratuita (20
solicitudes y 7,000 tokens por minuto por omisión: `--rpm`, `--tpm`); cada caso terminado queda en
`eval/corridas/groq-casos.jsonl`. Si Groq corta por límite diario («corrida interrumpida … HTTP 429»), se vuelve a
correr el mismo comando cuando se restablezca y sólo hace lo que faltó. Para empezar de cero, borre ese archivo.
Para armar el informe con lo que haya en la caché (parcial, con su N), sin llamar al modelo: el mismo comando con
`--solo-cache si`. Medido el 2026-11-25: los tres contextos piden ~190 mil tokens contados, casi todo el límite
diario de la capa gratuita.

Si cambia una regla, el prompt o el corpus, el informe versionado cambia: se revisa el diff de cifras y se versiona
en el mismo commit (el CI exige que coincidan).

## Rotar la llave de cifrado

1. Agregar la nueva llave al anillo sin quitar la anterior: `Perito__Cifrado__Llaves__k2=…` y
   `Perito__Cifrado__LlaveActiva=k2`. Lo nuevo se cifra con `k2`; lo viejo se sigue leyendo con `k1`.
2. Lo cifrado con `k1` se re-cifra cuando su texto cambia. **No hay re-cifrado en lote** (etapa 3): mientras exista
   un valor con `k1`, `k1` no se puede retirar. `CifradorDeCampos.LlaveDe` dice con qué llave quedó cada valor.

## Diagnóstico

| Síntoma | Causa probable | Qué hacer |
|---|---|---|
| La API no arranca: «Falta la configuración …» | falta un secreto por variable de entorno | definir `ConnectionStrings__Perito`, `Perito__Jwt__Llave` y `Perito__Cifrado__Llaves__<id>` |
| 401 con un token recién firmado | llave distinta a la de la API, emisor/audiencia o reloj | firmar con la misma `Perito__Jwt__Llave`; emisor `perito-local`, audiencia `perito-api` |
| 400 `finalidad_invalida` al leer un siniestro o titular | falta `X-Finalidad` | `atencion_del_siniestro`, `derechos_del_titular` o `auditoria` |
| 409 `conflicto` | otro cambio guardó el mismo siniestro primero | volver a consultar y repetir la acción |
| El tablero no se mueve | trabajador apagado (`Perito__Salida__Habilitada=false`) o mensajes muertos | `SELECT id, tipo, intentos, ultimo_error FROM perito.mensajes_de_salida WHERE muerto;` corregir la causa y reencolar con `UPDATE perito.mensajes_de_salida SET muerto = false, intentos = 0, siguiente_intento = NULL WHERE id = …;` (el consumidor es idempotente) |
| 429 al pedir propuestas | límite por usuario y minuto | esperar o subir `Perito__LimiteDePropuestasPorMinuto` |
| La propuesta dice «la búsqueda por significado no respondió» | Ollama caído, lento o sin `bge-m3` | `curl 127.0.0.1:11434/api/tags`; mientras tanto se busca por palabras |
| «No hay vector guardado de …» en la evaluación | cambió un texto y no sus vectores | [Vectores](#vectores) |
| Propuestas vacías con Ollama | servidor caído o modelo sin descargar | `curl 127.0.0.1:11434/api/tags`; las observaciones de la propuesta dicen qué falló |
