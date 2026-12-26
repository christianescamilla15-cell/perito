import { TEXTOS } from './textos.mjs';

const pedido = new URLSearchParams(location.search).get('lang');
const idioma = Object.hasOwn(TEXTOS, pedido) ? pedido : navigator.language.startsWith('es') ? 'es' : 'en';
const T = TEXTOS[idioma];
const $ = (selector, en = document) => en.querySelector(selector);
const llenar = (texto, datos) => texto.replace(/\{(\w+)\}/g, (_, dato) => datos[dato]);
const dinero = (n) => `$${n.toLocaleString('en-US', n % 1 ? { minimumFractionDigits: 2, maximumFractionDigits: 2 } : {})}`;
const parte = (n) => `${Math.round(n * 1000) / 10}${idioma === 'es' ? ' ' : ''}%`;
const fecha = (iso) => new Date(`${iso}T12:00:00Z`).toLocaleDateString(idioma === 'es' ? 'es-MX' : 'en-US', { day: 'numeric', month: 'long', year: 'numeric' });
const lista = (cosas) => new Intl.ListFormat(idioma, { type: 'conjunction' }).format(cosas);

function nodo(etiqueta, contenido = '', atributos = {}) {
  const n = document.createElement(etiqueta);
  n.append(...[contenido].flat());
  for (const [nombre, valor] of Object.entries(atributos)) n.setAttribute(nombre, valor);
  return n;
}

document.documentElement.lang = idioma;
document.title = `Perito · ${T.titulo}`;
$('meta[name="description"]').content = T.descripcion;
for (const n of document.querySelectorAll('[data-t]')) n.textContent = T[n.dataset.t];
const otro = idioma === 'es' ? 'en' : 'es';
Object.assign($('#idioma'), { textContent: T.otro_idioma, href: `?lang=${otro}`, hreflang: otro, lang: otro });

const fallo = (error) => {
  $('#estado').textContent = T.sin_programa;
  throw error;
};
const traer = (archivo) => fetch(archivo).then((r) => r.ok ? r : Promise.reject(new Error(`${archivo}: ${r.status}`)));
const D = await traer('datos.json').then((r) => r.json()).catch(fallo);
const definicion = Object.fromEntries(D.tipos.map((t) => [t.tipo, t]));
const exclusionDe = Object.fromEntries(D.exclusiones.map((x) => [x.clausula, x]));
let programa = null;                          // el .NET, cuando termine de bajar
let turno = 0;                                // sólo cuenta la respuesta de lo último que se pidió

// ------------------------------------------------------------------------------------------------------- el aviso

const caso = $('#caso');
const relato = $('#relato');
const poliza = $('#poliza');
caso.append(...D.ejemplos.map((e) => new Option(T.casos[e.id], e.id)), new Option(T.propio, ''));
poliza.append(...Object.keys(D.polizas).map((p) => new Option(T.polizas[p], p)));

const ejemplo = () => D.ejemplos.find((e) => e.id === caso.value && e.relato === relato.value && e.poliza === poliza.value);
const titular = () => (D.ejemplos.find((e) => e.id === caso.value) ?? D.ejemplos[0]).titular;
const avisoActual = () => JSON.stringify({ relato: relato.value, titular: titular(), ...D.polizas[poliza.value] });
const contratada = (tipo) => D.polizas[poliza.value].coberturas.some((c) => c.codigo === definicion[tipo].cobertura);

function deducible({ tipo, valor }) {
  if (tipo === 'Fijo') return llenar(T.deducible_fijo, { monto: dinero(valor) });
  return llenar(tipo === 'PorcentajeSuma' ? T.deducible_suma : T.deducible_perdida, { parte: parte(valor) });
}

function pintarCaratula() {
  $('#caratula').replaceChildren(...D.polizas[poliza.value].coberturas.map((c) => nodo('li', [
    nodo('span', T.cobertura[c.codigo]),
    nodo('span', [dinero(c.sumaAsegurada), deducible(c.deducible), c.coaseguro ? llenar(T.coaseguro_de, { parte: parte(c.coaseguro) }) : '']
      .filter(Boolean).join(' · ')),
  ])));
}

// --------------------------------------------------------------------------------------------------- el asistente

const casilla = (tipo, nombre, valor, texto, abajo = '') => nodo('label', [
  nodo('input', '', { type: tipo, name: nombre, value: valor }),
  nodo('span', abajo ? [texto, nodo('small', abajo)] : texto),
]);
$('#cual').append(...['grabado', 'basico', 'miente'].map((c) => casilla('radio', 'cual', c, T[c], T[`${c}_que`])));
$('#mentira').append(...Object.entries(T.mentiras).map(([valor, texto]) => new Option(texto, valor)));
const quien = () => $('[name="cual"]:checked').value;
const elegir = (cual) => { $(`[name="cual"][value="${cual}"]`).checked = true; };

const notaDe = (nota) => T.nota.reduce((texto, [patron, dicho]) => texto.replace(patron, dicho), nota);
const clausula = (id) => `${id} · ${D.clausulas[id].titulo}`;

function hallada(c) {
  return T[c.porPalabras && c.porSignificado ? 'hallada_las_dos' : c.porSignificado ? 'hallada_significado' : 'hallada_palabras'];
}

function remate(p) {
  if (quien() === 'grabado') return p.observaciones.some((o) => o.startsWith('tipo descartado: «Dana')) ? T.remate_modelo_fallo : '';
  if (quien() !== 'miente') return '';
  if ($('#mentira').value !== 'cambiar') return T[`remate_${$('#mentira').value}`];
  return p.tipo && contratada(p.tipo) ? T.remate_cambiar : T.remate_cambiar_no;
}

function pintarPropuesta(lectura, p) {
  $('#enviado').replaceChildren(...lectura.textoEnviado.split(/(\[[A-Z]+_\d+\])/).map((t, i) => i % 2 ? nodo('mark', t) : t));
  $('#cuantas').textContent = llenar(T.cuantas, { n: lectura.clausulas.length });
  $('#clausulas').replaceChildren(...lectura.clausulas.map((c) => nodo('li', [
    nodo('b', clausula(c.id), { lang: 'es' }), nodo('span', D.clausulas[c.id].texto, { lang: 'es' }), nodo('br'), nodo('small', hallada(c)),
  ])));
  const nombres = (valores, de) => valores.map((v) => de(v)).join(', ');
  const campos = [
    ['campo_tipo', p.tipo ? T.tipo[p.tipo] : T.no_dijo],
    ['campo_clausula', p.clausula ? clausula(p.clausula) : T.no_dijo],
    ['campo_cubierto', p.tipo ? T[contratada(p.tipo) ? 'si' : 'no'] : ''],
    ['campo_falta', nombres(p.datosFaltantes, (d) => T.dato[d]) || T.nada],
    ['campo_revisar', nombres(p.exclusiones, (x) => T.exclusion[exclusionDe[x].exclusion]) || T.nada],
    ['campo_senales', nombres(p.senales, (s) => T.senal[s]) || T.ninguna],
  ];
  $('#respuesta').replaceChildren(...campos.filter(([, valor]) => valor).map(([c, valor]) => nodo('div', [nodo('dt', T[c]), nodo('dd', valor)])));
  $('#descartado').replaceChildren(...p.observaciones.map((o) => nodo('li', notaDe(o))));
  $('#remate').textContent = remate(p);
  $('#propuesta').hidden = false;
}

async function leer() {
  const mio = ++turno;
  const conGrabada = Boolean(ejemplo()?.grabada);
  $('[value="grabado"]').disabled = !conGrabada;
  if (!conGrabada && quien() === 'grabado') elegir('basico');
  const cual = quien();
  $('#que-intenta').hidden = cual !== 'miente';
  $('#de-donde').textContent = cual === 'grabado'
    ? llenar(T.de_grabado, { modelo: D.modelo.nombre.split('/').at(-1), fecha: fecha(D.modelo.fecha) })
    : conGrabada ? '' : T.sin_grabar;
  borrarResultado();
  if (!programa) return;
  const lectura = JSON.parse(await programa.Leer(avisoActual(), cual === 'miente' ? $('#mentira').value : ''));
  if (mio !== turno) return;
  $('#firmar').disabled = Boolean(lectura.error);
  if (lectura.error) {
    $('#propuesta').hidden = true;
    $('#de-donde').textContent = T.error[lectura.error] ?? llenar(T.otro_error, { codigo: lectura.error });
    return;
  }
  let { propuesta } = lectura;
  if (cual === 'grabado') {
    propuesta = ejemplo().grabada;
    lectura.clausulas = propuesta.recuperadas.map((id) => ({ id, porPalabras: true, porSignificado: false }));
  }
  pintarPropuesta(lectura, propuesta);
  llenarFirma(propuesta);
}

// ----------------------------------------------------------------------------------------------------- la persona

const tipo = $('#tipo');
let propuestaActual = null;

function opcionesDeLaFirma() {
  const d = definicion[tipo.value];
  const poner = (en, opciones) => $(en).replaceChildren($('legend', $(en)), ...(d ? opciones() : [nodo('p', T.sin_opciones, { class: 'nota' })]));
  poner('#documentos', () => d.datos.map((dato) => {
    const c = casilla('checkbox', 'dato', dato, T.dato[dato]);
    $('input', c).checked = !propuestaActual.datosFaltantes.includes(dato);
    return c;
  }));
  poner('#exclusiones', () => D.exclusiones.filter((x) => x.aplica.includes(d.cobertura)).map((x) =>
    casilla('checkbox', 'exclusion', x.exclusion, T.exclusion[x.exclusion], propuestaActual.exclusiones.includes(x.clausula) ? T.la_senalo : '')));
  borrarResultado();
}

function llenarFirma(propuesta) {
  propuestaActual = propuesta;
  const { ramo } = D.polizas[poliza.value];
  tipo.replaceChildren(new Option(T.elige, ''), ...D.tipos.filter((t) => t.ramo === ramo).map((t) => new Option(T.tipo[t.tipo], t.tipo)));
  tipo.value = propuesta.tipo ?? '';
  opcionesDeLaFirma();
}

const marcadas = (nombre) => [...document.querySelectorAll(`[name="${nombre}"]:checked`)].map((c) => c.value);

// ----------------------------------------------------------------------------------------------------- las reglas

function borrarResultado() {
  $('#resultado').hidden = true;
  $('#espera').hidden = false;
}

function explicar(error, siniestro) {
  return T.error[error.codigo]
    ? llenar(T.error[error.codigo], { faltan: lista((siniestro?.datosPendientes ?? []).map((d) => T.dato[d])) })
    : llenar(T.otro_error, error);
}

function filas({ perdida, deducible: quita, coaseguro, sumaAsegurada, indemnizacion }) {
  return [
    ['fila_perdida', dinero(perdida)], ['fila_deducible', `− ${dinero(quita)}`],
    coaseguro && ['fila_coaseguro', `− ${dinero(coaseguro)}`],
    perdida - quita - coaseguro > sumaAsegurada && ['fila_tope', dinero(sumaAsegurada)],
    ['fila_pago', dinero(indemnizacion)],
  ].filter(Boolean).map(([t, valor]) => nodo('tr', [nodo('th', T[t], { scope: 'row' }), nodo('td', valor)]));
}

/** Lo que las reglas no pueden saber: si lo firmado fue lo que pasó. En los ejemplos, la evaluación sí lo sabe. */
async function veredicto(dictamen, perdida) {
  const debia = ejemplo()?.esperado;
  if (!debia) return '';
  const exclusiones = debia.exclusiones.map((x) => exclusionDe[x].exclusion);
  const olvidadas = exclusiones.filter((x) => !dictamen.exclusiones.includes(x));
  if (debia.tipo === tipo.value && !olvidadas.length) return T.bien;
  const { siniestro } = JSON.parse(await programa.Firmar(avisoActual(),
    JSON.stringify({ tipo: debia.tipo, perdida, datos: definicion[debia.tipo].datos, exclusiones, paga: null })));
  const de_mas = dictamen.indemnizacion - siniestro.dictamen.indemnizacion;
  return [
    de_mas ? llenar(T[de_mas > 0 ? 'de_mas' : 'de_menos'], { monto: dinero(Math.abs(de_mas)) }) : '',
    debia.tipo === tipo.value ? llenar(T.mal_exclusion, { debia: lista(olvidadas.map((x) => T.exclusion[x])) })
      : llenar(T.mal_tipo, { debia: T.tipo[debia.tipo] }),
  ].filter(Boolean).join(' ');
}

async function firmar(paga = null) {
  const mio = ++turno;
  if (!tipo.value) return tipo.focus();
  const firma = { tipo: tipo.value, perdida: Number($('#perdida').value), datos: marcadas('dato'), exclusiones: marcadas('exclusion'), paga };
  const { error, siniestro, desglose } = JSON.parse(await programa.Firmar(avisoActual(), JSON.stringify(firma)));
  const dictamen = siniestro?.dictamen;
  const juicio = dictamen ? await veredicto(dictamen, firma.perdida) : '';
  if (mio !== turno) return;
  const monto = $('#monto');
  monto.textContent = dictamen ? dinero(dictamen.indemnizacion) : T.detenido;
  monto.classList.toggle('texto', !dictamen);
  $('#motivo').textContent = !dictamen ? explicar(error, siniestro)
    : dictamen.procedente ? llenar(T.se_paga, { clausula: definicion[tipo.value].clausula })
      : llenar(T.motivo[dictamen.motivo], { clausula: dictamen.clausula, exclusion: lista(dictamen.exclusiones.map((x) => T.exclusion[x])) });
  $('#cuenta').hidden = !desglose;
  $('#cuenta tbody').replaceChildren(...(desglose ? filas(desglose) : []));
  $('#veredicto').textContent = juicio;
  $('#pago').hidden = !dictamen?.procedente;
  $('#pagado').textContent = !paga ? '' : error ? explicar(error, siniestro) : llenar(T.pagado, { monto: dinero(siniestro.pago.monto) });
  $('#espera').hidden = true;
  $('#resultado').hidden = false;
}

// ------------------------------------------------------------------------------------------------------- arranque

function ponerCaso() {
  const e = D.ejemplos.find((x) => x.id === caso.value);
  relato.value = e?.relato ?? '';
  if (e) {
    poliza.value = e.poliza;
    if (e.grabada && quien() !== 'miente') elegir('grabado');
  } else {
    relato.focus();
  }
  $('#perdida').value = e?.perdida ?? 30000;
  pintarCaratula();
  return leer();
}

caso.addEventListener('change', ponerCaso);
relato.addEventListener('change', leer);
poliza.addEventListener('change', () => { pintarCaratula(); leer(); });
$('#cual').addEventListener('change', leer);
$('#mentira').addEventListener('change', leer);
tipo.addEventListener('change', opcionesDeLaFirma);
$('#persona').addEventListener('input', (e) => { if (e.target !== tipo) borrarResultado(); });
$('#firmar').addEventListener('click', () => firmar());
for (const boton of document.querySelectorAll('[data-paga]')) boton.addEventListener('click', () => firmar(boton.dataset.paga));

const { modelo } = D;
$('#verdad-modelo').textContent = llenar(T.verdad_modelo, {
  fecha: fecha(modelo.fecha), casos: modelo.casos, tipo: Math.round(modelo.tipo * modelo.casos), clausula: Math.round(modelo.clausula * modelo.casos),
});
$('#medida tbody').replaceChildren(...D.busqueda.map((b) => nodo('tr', [
  nodo('th', llenar(T.conjuntos[b.conjunto], { n: b.casos }), { scope: 'row' }),
  ...['palabras', 'las dos'].map((como) => nodo('td', parte(Math.round(b.llega[como] * 100) / 100))),
])));
elegir('grabado');
await ponerCaso();
$('#expediente').hidden = false;

const [vectores, { dotnet }] = await Promise.all([
  traer('vectores.json').then((r) => r.text()), import('./_framework/dotnet.js'),
]).catch(fallo);
const { getAssemblyExports, getConfig } = await dotnet.create().catch(fallo);
const { Puente } = await getAssemblyExports(getConfig().mainAssemblyName).catch(fallo);
Puente.Preparar(vectores);
programa = Puente;
await leer().catch(fallo);
$('#estado').textContent = T.listo;
document.documentElement.dataset.listo = '';
