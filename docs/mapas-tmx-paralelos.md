# Mapas TMX Paralelos de los Mapas Generados por el Mod

* **Estado:** Vigente (especificación viva) — exportador implementado (`TASK-2801`)
* **Fecha:** 2026-12-03
* **Tareas:** [`TASK-2801`](../backlog.md) (exportación) · [`TASK-2802`](../backlog.md) (reincorporación de retoques: se trasladan a código)
* **Relación:** [ADR-0005](adr/0005-host-plaza-and-bridge-maps.md) (Plaza Central y puentes) · [ADR-0009](adr/0009-annex-vanilla-composition.md) (anexos 40×32)

## 1. Propósito

*Pelican 4Ever* no distribuye sus mapas como ficheros: los **genera en memoria** en `AssetRequested` (`FarmSlotModule` + `MapCloneHelper`) a partir de los `.xnb` vanilla. Esto garantiza mapas deterministas y persistentes, pero impide abrirlos y retocarlos en **Tiled**.

Esta especificación define una **versión TMX paralela**: una copia exacta, en formato `.tmx` editable con Tiled, de cada mapa que el mod genera o modifica. El mod **sigue generando** sus mapas en tiempo de ejecución; los TMX son un espejo fiel para inspección y retoque artesanal, no la fuente de la que carga el juego (eso se decidirá en `TASK-2802`).

## 2. Inventario de Mapas Cubiertos

| Categoría | Asset en juego | Origen vanilla | Generador | Fichero TMX |
| --- | --- | --- | --- | --- |
| Modificación vanilla — Granja Host (Plaza Central) | `Maps/Pelican4Ever_HostFarm` | `Maps/Farm` | `FarmSlotModule.ComposeHostFarmMap` | `Pelican4Ever_HostFarm.tmx` |
| Modificación vanilla — Pelican Town (gates al este) | `Maps/Town` (edición) | `Maps/Town` | `MapCloneHelper.CarveTownEastGates` | `Town_Pelican4Ever.tmx` |
| Mapas puente (3 dibujos) | `Maps/Pelican4Ever_Bridge_1..15` | `Maps/BusStop` | `FarmSlotModule.ComposeBridgeMap` | `Pelican4Ever_Bridge_Abierto.tmx` (1, 2, 4–13), `Pelican4Ever_Bridge_OesteSellado.tmx` (3, fin de la cadena oeste) y `Pelican4Ever_Bridge_EsteSellado.tmx` (14 y 15, fin de las cadenas de `Town`) |
| Anexos 40×32 (8 tipos × 3 lados) | `Maps/Pelican4Ever_Annex_<Tipo>_<Lado>` | `Maps/Farm_*` | `MapCloneHelper.CreateAnnexMap` | `Pelican4Ever_Annex_<Tipo>_<Lado>.tmx` |

**Fuera de alcance:** las residencias `Pelican4Ever_Farm_XX` (usan los mapas vanilla `Maps/Farm_*` sin modificar), sus cuevas (`Maps/FarmCave`) y los mapas de otros mods (NITV, etc.).

### 2.1 Perfil de generación

Algunos mapas dependen de `FarmSlotCount` (número de puentes, paso oeste de la Granja Host, cierre del último puente y gates de `Town`). La exportación se hace para un **perfil** explícito:

* **Perfil por defecto:** `FarmSlotCount = HostPlazaLayout.MaxFarmSlotCount` (`64`). No se toma el de `config.json` porque con `16` no existirían los gates de `Town` ni el puente con el este sellado: el perfil máximo es el que contiene todos los dibujos que el mod puede generar.
* Otros perfiles (`16`, `32`) se exportan con `--slots <n>` a una carpeta distinta si hace falta comparar.

### 2.2 Un TMX por dibujo, no por mapa del juego

El perfil de `64` produce 41 mapas en el juego, pero solo **29 dibujos distintos**. El exportador agrupa los mapas cuyas capas, casillas, tilesets y propiedades coinciden, ignorando lo que el generador pone en cada instancia y no se dibuja: la propiedad `Warp`, el nombre (`@Description`) y el destino de `MinecartTransport` (el Puente 1 lleva `Pelican4Ever_Plaza`). Cada grupo se exporta una sola vez con el primer mapa como representante, y `manifest.json` → `designs` lista qué mapas del juego usan cada fichero. Así un retoque se hace una vez y no en cada copia.

Los 24 anexos son todos dibujos distintos; los 15 puentes se reducen a 3. Los TMX de exportaciones anteriores que ya no corresponden a ningún dibujo se retiran si no están retocados a mano (`TMX-06`); si lo están, se conservan con aviso.

Las puertas se leen de `Pelican4Ever/assets/doors.json` con la misma validación que en el juego (`DoorCatalogValidator`).

## 3. Requisitos

| ID | Requisito |
| --- | --- |
| `TMX-01` | **Paridad exacta con el juego.** Cada TMX se produce llamando al **mismo código** que usa el mod en `AssetRequested` (sin duplicar lógica de composición). Si el generador cambia, re-exportar reproduce el cambio. |
| `TMX-02` | **Fuente vanilla real.** Los mapas base se leen de `Content/Maps/*.xnb` del juego instalado (ruta de `GamePath` en `local.props` o variable `STARDEW_CONTENT_DIR`), sin depender de un volcado previo `Content (unpacked)`. |
| `TMX-03` | **Formato compatible con Tiled y SMAPI.** Escrito con el propio escritor TMX de SMAPI (`TMXTile`, el de `patch export`): ortogonal, capas en CSV, `tilewidth = tileheight = 16`. Se conservan propiedades de mapa (`Warp`, `Outdoors`, `ViewportClamp`…), propiedades de capa, propiedades de índice de tileset (`Passable`, `Water`, `Type`…), propiedades de casilla (`Action`, `Passable` en `Back`…) como objetos `TileData` en un `objectgroup` homónimo de la capa (convención de SMAPI/`TMXTile`) y animaciones de tiles. |
| `TMX-04` | **Tilesets abribles en Tiled.** Cada hoja se referencia como `<nombre>.png` junto al TMX. Las hojas vanilla se extraen del `.xnb` a PNG en la carpeta de salida; la hoja propia `z_Pelican4Ever_SteppingStones` se copia de `assets/stepping_stones.png`. Los nombres de tileset conservan el `Id` del juego (p. ej. `untitled tile sheet`) para que la estacionalidad siga funcionando. |
| `TMX-05` | **Validación de ida y vuelta.** Tras escribir cada TMX, se recarga con el lector TMX de SMAPI (`TMXTile`) y se compara casilla a casilla (hoja, índice, propiedades, animación) y propiedad a propiedad con el mapa en memoria. Cualquier diferencia hace fallar la exportación, salvo la limitación de formato de §5.1, que se registra por casilla en `manifest.json` (`staticTilesAnimatedByTiled`). |
| `TMX-06` | **Retoques a salvo.** El exportador registra en `manifest.json` el SHA-256 de cada TMX que genera. Al re-exportar, **no sobrescribe** un TMX cuyo hash ya no coincide con el registrado (retocado a mano): deja la versión nueva como `<nombre>.generado.tmx` y lo avisa. `--force` sobrescribe de forma explícita. |
| `TMX-08` | **Un fichero por dibujo.** Los mapas del juego con el mismo dibujo comparten un único TMX (§2.2); `manifest.json` registra qué mapas cubre cada uno. |
| `TMX-07` | **Sin activos vanilla en Git.** Los PNG extraídos del juego (`maps/tmx/*.png`, salvo los propios del mod) están en `.gitignore`; se regeneran localmente. Los `.tmx` y `manifest.json` sí se versionan. |

## 4. Uso

```bash
dotnet run --project tools/MapRenderer -c Release -- exporttmx --out maps/tmx
```

Opciones:

* `--out <dir>`: carpeta de salida (por defecto `maps/tmx`).
* `--slots <n>`: perfil `FarmSlotCount` (por defecto `64`).
* `--force`: sobrescribe también los TMX retocados a mano.
* `STARDEW_CONTENT_DIR`: carpeta `Content` del juego si no se usa `GamePath` de `local.props`.

Abre cualquier `maps/tmx/*.tmx` en Tiled (≥ 1.10). Los tilesets están en la misma carpeta.

## 5. Reglas para Retocar en Tiled

* No renombres tilesets ni capas (`Back`, `Buildings`, `Paths`, `Front`, `AlwaysFront`, `Front2`…): el juego los busca por nombre.
* Las propiedades de casilla se editan en el objeto `TileData` de la capa correspondiente; recuerda que en `Back` **cualquier** `Passable` hace la casilla intransitable ([ADR-0009](adr/0009-annex-vanilla-composition.md) §4).
* No cambies el tamaño de los mapas: los warps, portales (`doors.json`), pasos de puente y áreas de despeje 3×4 dependen de coordenadas fijas ([ADR-0005](adr/0005-host-plaza-and-bridge-maps.md)).
* **Un retoque en el TMX no llega al juego por sí solo**: el mod sigue generando el mapa y no lee los TMX. Cuando el retoque es definitivo, se traslada a código como una lista de casillas en el generador y se re-exporta para comprobar que el TMX generado coincide casilla a casilla con el retocado (§6). Precedentes: [`anexo-forestal-north.tmx`](../Pelican4Ever/assets/anexo-forestal-north.tmx) (`ForagingAnnexLayout`) y la Granja Host (`HostFarmRetouches`).

### 5.1 Limitaciones conocidas del formato TMX

* **Animación por tile, no por casilla.** En Tiled la animación pertenece al tile del tileset. Si el mod coloca un índice **estático** que el mismo mapa usa **animado** en otra casilla (p. ej. el acento de hierba `151` en los puentes o el agua `235` en el anexo `Fishing`), en el TMX esa casilla se verá animada. Son pocas casillas (5 por puente, 3–6 por variante `Fishing`) y se listan en `manifest.json` → `staticTilesAnimatedByTiled`. Es un efecto puramente visual; tenlo en cuenta al reincorporar retoques (`TASK-2802`).
* **Booleanos de TMXTile.** TMXTile escribe `True`/`False` pero solo lee `true`; el exportador normaliza los booleanos (`Buildable`…) al formato de Tiled antes de guardar.
* **Versión de formato.** El escritor de SMAPI declara `version="1.4"`; Tiled ≥ 1.4 lo abre y lo actualiza al guardar sin pérdida.

## 6. Reincorporación de Retoques (`TASK-2802`)

**Decisión (2026-12-10):** los TMX son una herramienta de ajuste fino, no una fuente del juego. Ni carga directa ni parche diferencial automático: cada retoque definitivo se traslada a mano al generador como datos de casillas en `Pelican4Ever.Core/World/`, aplicados al final de la composición del mapa. Así se conserva la parametrización por `FarmSlotCount` y la paridad `TMX-01`.

Procedimiento:

1. Comparar el TMX retocado con la última exportación (casillas por capa y propiedades).
2. Añadir las casillas al generador (p. ej. [`HostFarmRetouches`](../Pelican4Ever.Core/World/HostFarmRetouches.cs) para la Granja Host). Al sustituir el gráfico de una casilla se conservan sus propiedades, como hace Tiled.
3. Re-exportar con `exporttmx` a una carpeta temporal y comprobar cero diferencias con el TMX retocado.
4. Sustituir el TMX del repositorio por el exportado y actualizar su hash en `manifest.json`, para que vuelva a ser espejo del generador.

Si el generador cambió después de la exportación sobre la que se retocó, revisar visualmente las casillas vecinas antes de decidir cuál prevalece. Con la Granja Host pasó con las sombras del camino norte (`ca4c175`): prevaleció el retoque.
