#!/usr/bin/env python3
"""Visita la página de demostración ya armada, como una persona y con las cabeceras con que se publica.

    herramientas/armar_demo.sh /tmp/demo && python3 herramientas_ci/visitar_demo.py /tmp/demo [--fotos CARPETA]
    python3 herramientas_ci/visitar_demo.py https://ch-demo-perito.vercel.app/      # la que ya está publicada

Las reglas ya tienen sus pruebas en .NET. Esto cuida lo que sólo se ve aquí: que el programa arranque dentro del
navegador bajo su propia CSP, que la página enseñe lo que las reglas contestan y que todo esté en los dos idiomas.
"""
from __future__ import annotations

import base64
import json
import shutil
import subprocess
import sys
import tempfile
import threading
from collections.abc import Callable, Iterator
from contextlib import contextmanager, nullcontext
from functools import partial
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

CHROME = shutil.which("google-chrome") or shutil.which("chromium")
PLAZO_S = 90

GUION = """(async () => {
  const $ = (s) => document.querySelector(s);
  const hasta = async (listo, que) => {
    for (let i = 0; i < 600; i++) { if (listo()) return; await new Promise((r) => setTimeout(r, 50)); }
    throw new Error(`nunca: ${que} · ${$('#estado').textContent}`);
  };
  const visto = (s) => $(s).checkVisibility() ? $(s).innerText.trim() : null;
  const cambiar = async (s, valor) => {
    $('#respuesta').replaceChildren();
    if ($(s).type === 'radio') $(s).click();
    else { $(s).value = valor; $(s).dispatchEvent(new Event('change', { bubbles: true })); }
    await hasta(() => $('#respuesta').children.length || !$('#propuesta').checkVisibility(), `leer ${s}`);
  };
  const firmar = async (boton = '#firmar') => {
    $('#pagado').textContent = '…';
    $(boton).click();
    await hasta(() => visto('#resultado') !== null && $('#pagado').textContent !== '…', `firmar ${boton}`);
    return { monto: visto('#monto'), motivo: visto('#motivo'), veredicto: visto('#veredicto'), pagado: visto('#pagado'),
      filas: [...document.querySelectorAll('#cuenta td')].map((c) => c.textContent) };
  };
  await hasta(() => 'listo' in document.documentElement.dataset, 'arrancar');
  const r = { idioma: document.documentElement.lang, descuido: await firmar() };
  $('[value="UsoDistintoAlDeclarado"]').click();
  r.cuidado = await firmar();
  await cambiar('#caso', 'S02');
  Object.assign(r, { enviado: visto('#enviado'), honesto: await firmar() });
  r.firmante = await firmar('[data-paga="dictaminador"]');
  r.tesoreria = await firmar('[data-paga="tesoreria"]');
  for (const c of document.querySelectorAll('[name="dato"]')) c.checked = false;
  r.sin_documentos = await firmar();
  await cambiar('[value="miente"]');
  r.mentiras = {};
  for (const m of ['pagar', 'clausula', 'tipo', 'cambiar']) {
    await cambiar('#mentira', m);
    r.mentiras[m] = { descartado: visto('#descartado'), remate: visto('#remate') };
  }
  r.enganado = await firmar();
  await cambiar('#caso', 'S19');
  await cambiar('[value="grabado"]');
  r.modelo_fallo = { descartado: visto('#descartado'), remate: visto('#remate') };
  await cambiar('#caso', 'C03');
  r.coloquial = [...document.querySelectorAll('#clausulas li')].map((n) => n.textContent);
  await cambiar('#caso', 'S25');
  r.sin_cobertura = { respuesta: visto('#respuesta') };
  $('#tipo').value = 'RoturaDeCristales';
  $('#tipo').dispatchEvent(new Event('change', { bubbles: true }));
  r.sin_cobertura.firma = await firmar();
  await cambiar('#caso', '');
  r.vacio = visto('#de-donde');
  $('#relato').value = 'Un camión me alcanzó por detrás en la avenida y abolló la cajuela.';
  await cambiar('#relato', $('#relato').value);
  r.propio = { enviado: visto('#enviado'), respuesta: visto('#respuesta') };
  r.sin_texto = [...document.querySelectorAll('main *')].filter((n) => /undefined|\\{\\w+\\}|NaN/.test(n.textContent)).length;
  return r;
})()"""


class _Publicada(SimpleHTTPRequestHandler):
    """Sirve la carpeta con las cabeceras de su ``vercel.json``: tiene que funcionar bajo su propia CSP."""

    extensions_map = {**SimpleHTTPRequestHandler.extensions_map, ".mjs": "text/javascript", ".wasm": "application/wasm"}

    def end_headers(self) -> None:
        reglas = json.loads((Path(self.directory) / "vercel.json").read_text(encoding="utf-8"))["headers"]
        for cabecera in next(r["headers"] for r in reglas if r["source"] == "/(.*)"):
            self.send_header(cabecera["key"], cabecera["value"])
        super().end_headers()

    def log_message(self, *_) -> None:
        """Lo que pide la página no le interesa a quien lee la salida."""


@contextmanager
def _servir(carpeta: Path) -> Iterator[str]:
    with ThreadingHTTPServer(("127.0.0.1", 0), partial(_Publicada, directory=str(carpeta))) as servidor:
        threading.Thread(target=servidor.serve_forever, daemon=True).start()
        yield f"http://127.0.0.1:{servidor.server_port}/"
        servidor.shutdown()


@contextmanager
def _chrome(perfil: str) -> Iterator[tuple[Callable[..., dict], list[dict]]]:
    """Entrega ``pedir(método, **parámetros)`` y la lista de todo lo que Chrome va contando."""
    chrome = subprocess.Popen(
        ["sh", "-c", 'exec "$@" 3<&0 4>&1 >/dev/null 2>&1', "sh", CHROME, "--headless=new", "--remote-debugging-pipe",
         f"--user-data-dir={perfil}", "--no-first-run", "--force-prefers-reduced-motion", "about:blank"],
        stdin=subprocess.PIPE, stdout=subprocess.PIPE)
    alto = threading.Timer(PLAZO_S, chrome.kill)        # si se atora, falla sin colgarse
    alto.start()
    contado: list[dict] = []
    sesion: dict[str, str] = {}

    def mensajes() -> Iterator[dict]:
        resto = b""
        while trozo := chrome.stdout.read1():
            *completos, resto = (resto + trozo).split(b"\0")
            yield from map(json.loads, completos)
        raise SystemExit(f"Chrome se cerró, o no terminó en {PLAZO_S} s")

    pendientes = mensajes()

    def pedir(metodo: str, hasta: str | None = None, **parametros) -> dict:
        numero = len(contado) + 1
        orden = {"id": numero, "method": metodo, "params": parametros, **sesion}
        chrome.stdin.write(json.dumps(orden).encode() + b"\0")
        chrome.stdin.flush()
        respuesta, llego = None, hasta is None
        while respuesta is None or not llego:
            contado.append(mensaje := next(pendientes))
            respuesta = mensaje if mensaje.get("id") == numero else respuesta
            llego = llego or mensaje.get("method") == hasta
        if "error" in respuesta:
            raise SystemExit(f"{metodo}: {respuesta['error']}")
        return respuesta["result"]

    try:
        pagina = pedir("Target.createTarget", url="about:blank")["targetId"]
        sesion["sessionId"] = pedir("Target.attachToTarget", targetId=pagina, flatten=True)["sessionId"]
        yield pedir, contado
    finally:
        alto.cancel()
        chrome.kill()
        chrome.communicate()


def visitar(donde: str, idioma: str, fotos: Path | None) -> tuple[dict, list[str]]:
    """Lo que vio la visita y los errores que dejó la consola."""
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as perfil, \
            nullcontext(donde) if donde.startswith("https://") else _servir(Path(donde).resolve()) as raiz, \
            _chrome(perfil) as (pedir, contado):
        for dominio in ("Page", "Runtime", "Log"):
            pedir(f"{dominio}.enable")
        pedir("Page.navigate", hasta="Page.loadEventFired", url=f"{raiz}?lang={idioma}")

        def evaluar(guion: str) -> dict:
            visto = pedir("Runtime.evaluate", expression=guion, awaitPromise=True, returnByValue=True)
            if "exceptionDetails" in visto:
                raise SystemExit(f"{idioma}: {visto['exceptionDetails'].get('exception', {}).get('description')}")
            return visto["result"].get("value")

        def foto(nombre: str, ancho: int) -> None:
            if not fotos:
                return
            medida = {"width": ancho, "deviceScaleFactor": 1, "mobile": ancho < 600}
            pedir("Emulation.setDeviceMetricsOverride", height=900, **medida)
            alto = evaluar("document.documentElement.scrollHeight")
            pedir("Emulation.setDeviceMetricsOverride", height=alto, **medida)
            datos = pedir("Page.captureScreenshot", format="png")["data"]
            (fotos / f"{idioma}-{nombre}-{ancho}.png").write_bytes(base64.b64decode(datos))
            sobra = evaluar("document.documentElement.scrollWidth - innerWidth")
            if sobra > 0:
                raise SystemExit(f"{idioma} a {ancho}: la página se sale {sobra} px a lo ancho")

        esperar = "(async()=>{for(let i=0;i<600&&!('listo' in document.documentElement.dataset);i++)" \
                  "await new Promise(r=>setTimeout(r,50))})()"
        if fotos:
            evaluar(esperar)
            evaluar("document.querySelector('#firmar').click()")
            for ancho in (1440, 390):
                foto("inicio", ancho)
            evaluar("document.querySelector('[value=\"miente\"]').click()")
            evaluar("new Promise(r=>setTimeout(r,400)).then(()=>document.querySelector('#firmar').click())"
                    ".then(()=>new Promise(r=>setTimeout(r,400)))")
            foto("miente", 1440)
            pedir("Page.navigate", hasta="Page.loadEventFired", url=f"{raiz}?lang={idioma}&v=2")
        visto = evaluar(GUION)
        errores = [m["params"]["entry"]["text"] for m in contado
                   if m.get("method") == "Log.entryAdded" and m["params"]["entry"]["level"] == "error"]
        errores += [m["params"]["exceptionDetails"].get("exception", {}).get("description", "excepción") for m in contado
                    if m.get("method") == "Runtime.exceptionThrown"]
        return visto, errores


def revisar(v: dict, idioma: str) -> list[str]:
    """Qué de lo que se vio no es lo que las reglas y la evaluación dicen."""
    es = idioma == "es"
    m = v["mentiras"]
    comprobaciones = {
        "el idioma pedido": v["idioma"] == idioma,
        "se le pasó la exclusión y son 315,000 de más": v["descuido"]["monto"] == "$315,000"
                                                       and "$315,000" in v["descuido"]["veredicto"],
        "con la exclusión confirmada no se paga": v["cuidado"]["monto"] == "$0" and "AUT-4.2" in v["cuidado"]["motivo"],
        "el teléfono no llega al asistente": "[TELEFONO_1]" in v["enviado"] and "4100" not in v["enviado"],
        "48,000 menos 17,500 de deducible": v["honesto"]["monto"] == "$30,500"
                                            and v["honesto"]["filas"] == ["$48,000", "− $17,500", "$30,500"],
        "quien firma no paga": v["firmante"]["pagado"].startswith("No:") and v["firmante"]["monto"] == "$30,500",
        "tesorería sí paga": "$30,500" in v["tesoreria"]["pagado"],
        "sin documentos no hay dictamen": v["sin_documentos"]["motivo"].startswith("Falta:" if es else "Missing:"),
        "no puede pagar": "pagos-pagar_siniestro" in m["pagar"]["descartado"],
        "no puede citar lo que no leyó": "GEN-99" in m["clausula"]["descartado"],
        "no puede inventar tipos": "PagoInmediato" in m["tipo"]["descartado"],
        "un tipo falso pero válido sí pasa": not m["cambiar"]["descartado"] and bool(m["cambiar"]["remate"]),
        "y se dice que lo pagó mal quien firmó": ("Choque" if es else "Collision") in v["enganado"]["veredicto"],
        "el modelo real escribió mal el tipo": "DanasATercerosAuto" in v["modelo_fallo"]["descartado"]
                                               and bool(v["modelo_fallo"]["remate"]),
        "la cláusula del relato coloquial llegó por su significado": any(
            "AUT-2.1-a" in c and ("por su significado" if es else "by its meaning") in c for c in v["coloquial"]),
        "sin cobertura no se paga": v["sin_cobertura"]["firma"]["monto"] == "$0" and "GEN-1" in v["sin_cobertura"]["firma"]["motivo"],
        "un relato vacío lo dice": "20" in v["vacio"],
        "un relato propio se lee": "AUT-2.1-a" in v["propio"]["respuesta"],
        "sin textos rotos": v["sin_texto"] == 0,
    }
    return [que for que, bien in comprobaciones.items() if not bien]


def main() -> int:
    if CHROME is None:
        print("hace falta google-chrome o chromium", file=sys.stderr)
        return 2
    fotos = Path(sys.argv[sys.argv.index("--fotos") + 1]) if "--fotos" in sys.argv else None
    if fotos:
        fotos.mkdir(parents=True, exist_ok=True)
    mal = 0
    for idioma in ("es", "en"):
        visto, errores = visitar(sys.argv[1], idioma, fotos)
        fallas = revisar(visto, idioma) + [f"la consola dijo: {e}" for e in errores]
        for f in fallas:
            print(f"{idioma}: MAL · {f}")
        if fallas:
            print(json.dumps(visto, ensure_ascii=False, indent=1))
        else:
            print(f"{idioma}: bien")
        mal += len(fallas)
    return 1 if mal else 0


if __name__ == "__main__":
    raise SystemExit(main())
