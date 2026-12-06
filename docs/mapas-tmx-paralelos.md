# Mapas TMX Paralelos de los Mapas Generados por el Mod

* **Estado:** Vigente (especificación viva) — exportador implementado (`TASK-2801`)
* **Fecha:** 2026-12-03
* **Tareas:** [`TASK-2801`](../backlog.md) (exportación) · [`TASK-2802`](../backlog.md) (reincorporación de retoques, pendiente)
* **Relación:** [ADR-0005](adr/0005-host-plaza-and-bridge-maps.md) (Plaza Central y puentes) · [ADR-0009](adr/0009-annex-vanilla-composition.md) (anexos 40×32)

## 1. Propósito

*Pelican 4Ever* no distribuye sus mapas como ficheros: los **genera en memoria** en `AssetRequested` (`FarmSlotModule` + `MapCloneHelper`) a partir de los `.xnb` vanilla. Esto garantiza mapas deterministas y persistentes, pero impide abrirlos y retocarlos en **Tiled**.

Esta especificación define una **versión TMX paralela**: una copia exacta, en formato `.tmx` editable con Tiled, de cada mapa que el mod genera o modifica. El mod **sigue generando** sus mapas en tiempo de ejecución; los TMX son un espejo fiel para inspección y retoque artesanal, no la fuente de la que carga el juego (eso se decidirá en `TASK-2802`).

## 2. Inventario de Mapas Cubiertos

| Categoría | Asset en juego | Origen vanilla | Generador | Fichero TMX |
| --- | --- | --- | --- | --- |
| Modificación vanilla — Granja Host (Plaza Central) | `Maps/Pelican4Ever_HostFarm` | `Maps/Farm` | `FarmSlotModule.ComposeHostFarmMap` | `Pelican4Ever_HostFarm.tmx` |
| Modificación vanilla — Pelican Town (gates al este) | `Maps/Town` (edición) | `Maps/Town` | `MapCloneHelper.CarveTownEastGates` | `Town_Pelican4Ever.tmx` |
| Mapas puente | `Maps/Pelican4Ever_Bridge_1..15` | `Maps/BusStop` | `FarmSlotModule.ComposeBridgeMap` | `Pelican4Ever_Bridge_<N>.tmx` |
| Anexos 40×32 (8 tipos × 3 lados) | `Maps/Pelican4Ever_Annex_<Tipo>_<Lado>` | `Maps/Farm_*` | `MapCloneHelper.CreateAnnexMap` | `Pelican4Ever_Annex_<Tipo>_<Lado>.tmx` |

**Fuera de alcance:** las residencias `Pelican4Ever_Farm_XX` (usan los mapas vanilla `Maps/Farm_*` sin modificar), sus cuevas (`Maps/FarmCave`) y los mapas de otros mods (NITV, etc.).

### 2.1 Perfil de generación

Algunos mapas dependen de `FarmSlotCount` (número de puentes, paso oeste de la Granja Host, cierre del último puente y gates de `Town`). La exportación se hace para un **perfil** explícito:

* **Perfil por defecto:** `FarmSlotCount = HostPlazaLayout.MaxFarmSlotCount` (`64`), que materializa la cadena completa (15 puentes) y todas las aperturas.
* Otros perfiles (`16`, `32`) se exportan con `--slots <n>` a una carpeta distinta si hace falta comparar.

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
* Mientras `TASK-2802` no esté hecha, **un retoque en el TMX no llega al juego**: el mod sigue generando el mapa. Precedente: [`anexo-forestal-north.tmx`](../Pelican4Ever/assets/anexo-forestal-north.tmx) se retocó en Tiled y sus tiles se trasladaron a mano a `ForagingAnnexLayout`.

### 5.1 Limitaciones conocidas del formato TMX

* **Animación por tile, no por casilla.** En Tiled la animación pertenece al tile del tileset. Si el mod coloca un índice **estático** que el mismo mapa usa **animado** en otra casilla (p. ej. el acento de hierba `151` en los puentes o el agua `235` en el anexo `Fishing`), en el TMX esa casilla se verá animada. Son pocas casillas (5 por puente, 3–6 por variante `Fishing`) y se listan en `manifest.json` → `staticTilesAnimatedByTiled`. Es un efecto puramente visual; tenlo en cuenta al reincorporar retoques (`TASK-2802`).
* **Booleanos de TMXTile.** TMXTile escribe `True`/`False` pero solo lee `true`; el exportador normaliza los booleanos (`Buildable`…) al formato de Tiled antes de guardar.
* **Versión de formato.** El escritor de SMAPI declara `version="1.4"`; Tiled ≥ 1.4 lo abre y lo actualiza al guardar sin pérdida.

## 6. Reincorporación de Retoques (`TASK-2802`, pendiente)

Opciones a decidir en su propia tarea (y, si cambia la generación de mapas, en un ADR `0014+`):

1. **Carga directa:** el mod carga el TMX retocado (`LoadFromModFile<Map>`) en lugar de generarlo, perdiendo la parametrización por `FarmSlotCount` de ese mapa.
2. **Parche diferencial:** se calcula la diferencia entre el TMX retocado y el TMX generado (`manifest.json` guarda el original) y el mod la aplica sobre el mapa generado en `AssetRequested`, preservando la parametrización.
