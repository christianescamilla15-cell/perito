#!/usr/bin/env bash
# Arma la página de demostración: lo de demo/ y el programa compilado para el navegador.
#   herramientas/armar_demo.sh CARPETA_NUEVA
set -euo pipefail
destino=${1:?uso: $0 CARPETA_NUEVA}
[ ! -e "$destino" ] || { echo "$destino ya existe: elija una carpeta nueva" >&2; exit 2; }
raiz=$(cd "$(dirname "$0")/.." && pwd)
mkdir -p "$destino"
destino=$(cd "$destino" && pwd)
publicado=$(mktemp -d)
trap 'rm -rf "$publicado"' EXIT
# Desde su carpeta: ahí está el global.json que fija el SDK, y con él la versión del programa que corre en el navegador.
(cd "$raiz/src/Perito.Navegador" && dotnet publish -c Release -o "$publicado" -v q --nologo)
cp -r "$raiz/demo/." "$publicado/wwwroot/_framework" "$destino"
# Quien la publica ya comprime cada archivo al servirlo.
find "$destino/_framework" \( -name '*.br' -o -name '*.gz' \) -delete
du -sh "$destino"
