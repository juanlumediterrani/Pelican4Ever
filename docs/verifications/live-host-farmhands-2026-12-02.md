# Laboratorio en vivo Host + farmhands · 2026-12-02

* **Fecha:** 2026-12-02
* **Commit verificado:** `180ac85` (`Pelican4Ever 0.5.7b`, SMAPI 4.5.2, Stardew Valley 1.6.15).
* **Entorno:** Linux local, 8 núcleos, 15 GiB RAM, render por software (`Xvfb` + `llvmpipe`), sin GPU.
* **Topología:** 1 host + 2 farmhands en directorios aislados (`XDG_CONFIG_HOME`, `XDG_DATA_HOME`,
  `XDG_CACHE_HOME`, `Mods/` y `device_key.json` propios), puentes `25555/25556/25557` y API del
  host en `18090`. Partida de laboratorio derivada de `Pelican4Ever_453279822`; las partidas
  reales no se tocaron.
* **NITV:** el DLL 1.3.4 instalado está compilado para `net8` y rompía
  `FarmSlot.NiTV.PlayerProgression` (`NullableContextAttribute`) con el runtime `net6` del juego.
  Para el laboratorio se recompiló el 1.3.4 publicado contra `net6`; con ello el host arranca
  `Ok` con 180 parches y 0 fallidos.

---

## 1. Corrección del laboratorio: `AdminApiPort` en clientes

Los dos farmhands se crearon inicialmente con `AdminApiPort = 0`. `ServerConfig.Validate` lo
rechaza («AdminApiPort debe situarse entre 1024 y 65535»), Pelican quedaba **DESACTIVADO** en el
cliente y, sin `FarmSlotModule`, `BedFurniture.ApplyWakeUpPosition` no llevaba el parche
`_PatchedBy<Pelican4Ever>`. El resultado era `KeyNotFoundException: Required location
'Pelican4Ever_Farm_XX_Home' not found` en `Client.setUpGame()` seguido de un bucle de
`NullReferenceException` en `GameLocation.UpdateWhenCurrentLocation`.

Con puertos válidos por cliente (`18091`, `18092`) y su token propio:

* Ambos clientes cargan `64 residencias/puertas válidas` y aplican sus parches.
* `TotalOnline = 3` (host + 2 farmhands), **0 excepciones** y **0 `Required location`**.
* `p4e_farm_tp` los deja en `Pelican4Ever_Farm_04` (Foraging) y `Farm_05` (Fishing) sin errores.

No es un defecto de Pelican 4Ever: era configuración inválida del laboratorio.

---

## 2. Resultados por prueba

### LIVE-915 · anexos (parcial)

* `p4e_annex_validate all` (host): **Anexos 24/24 OK · Residencias 24/24 OK** para las 8
  plantillas y las 3 orientaciones (tamaño, bordes, transitabilidad y bonificaciones).
* **Pendiente:** recorrido físico ida/vuelta por los 24 anexos con host y farmhand y cambio de
  estación (requiere construir los anexos y avanzar 28 rollovers por estación).

### LIVE-2404 · NITV (parcial)

* Host + 2 farmhands con `Pelican4Ever`, `NatureInTheValley`, `NatureInValleyContent`,
  `SmolHooman.WildAnimalsInTheValley` y `Pelican4Ever.NITVCompat`.
* Teletransporte a `Farm_04` (Foraging → bioma 1) y `Farm_05` (Fishing → bioma 2): ambos
  clientes en su residencia, **0 excepciones SMAPI**.
* **Pendiente:** `GET /characters` del puente solo publica aldeanos (`isVillager`), no `NatCreature`;
  el conteo de fauna exige `p4e_load_metrics` (solo consola). Redes, Insectario, `locationCap`,
  permisos de visitante y donaciones por personaje no se automatizaron en este laboratorio.

### LIVE-2501 · fail-closed y watchdog (parcial)

* Versión no verificada (`VerifiedGameVersions=["9.9.9"]`, `AllowUnverifiedGameVersion=false`):
  `GET /api/v1/host/health` → `Status=Lockdown`, `SaveLoaded=false`,
  `Lockdown.Reasons=["UnverifiedGameVersion:1.6.15"]`; UDP `24642` no escucha.
* Watchdog con `NOTIFY_SOCKET` falso: **3 × `WATCHDOG=1` en 40 s** (pulso de 15 s, umbral 120 s).
* **Pendiente:** bloqueo del hilo principal >5 s (no hay hook que bloquee solo el hilo principal
  sin congelar también el HTTP/watchdog) y fallo simulado de parche `Security` (desactivar
  `ClientSecurity` no registra sus parches y el host queda `Ok`, así que no equivale a un parche
  que falla).

### LIVE-2502 · copia y restauración (completa)

* Checkpoint manual (`POST /api/v1/host/checkpoint`): manifiesto `p4e-backup.json` v1,
  `Kind=Checkpoint`, 7 archivos, SHA-256 **7/7** correctos, `ServerWorldState` dentro del save.
* Rotación: `CheckpointRetention=2` + 3 checkpoints → quedan exactamente 2 carpetas.
* Copia diaria (`BackupRetentionDays=1` + `POST /api/rollover`): `Kind=Daily`, v1,
  `TotalGameDays=7`, `GameDate="spring 8, Year 1"`, SHA-256 **7/7**; se observó la carpeta
  `.partial` y su sustitución atómica.
* Restauración con el `saves_restore` real de `pelican-ops` (`9caaf9a`), sustituyendo solo
  `systemctl` por un runner que para/arranca el SMAPI del laboratorio y usando la API local:
  `files_restored=7`, `health_status="Ok"`, partida anterior intacta en
  `pre-restore/20261202T021117Z/` (7 archivos, 55.415.354 B), host rearrancado con
  `TotalGameDays=7` coincidente con el manifiesto.
* Fail-closed: una copia con `SaveGameInfo` alterado se rechaza con `PreconditionFailed`
  **antes** de parar el host, que sigue `Ok`.

### LIVE-2503 · carga (parcial)

* 3 jugadores simultáneos (host + 2 farmhands) sin excepciones; save de 27.633.942 B.
* 4/8/12/16 clientes **no es viable en este equipo**: render por software (~300 % CPU por
  farmhand), ~1 GiB RAM por cliente y `load average` 16 sobre 8 núcleos. Necesita la VM de
  referencia con render headless real.

### LIVE-2209 y LIVE-2310 · no ejecutables con la automatización actual

* `p4e_mail_orders` es solo consola y no está en la lista remota; colocar pedidos, abrir
  `CarpenterMenu`/`AnimalPage` y reconectar clientes exigen interacción de menú nativa que este
  laboratorio no automatiza.

---

## 3. Incidencias operativas

* El primer arranque del laboratorio usó el `Mods/` real (el lanzador era un symlink y SMAPI
  resolvía el directorio base al juego): varios mods reescribieron su `config.json` a las 01:35.
  No se tocaron partidas reales. El laboratorio se reconstruyó con binarios propios por instancia.
* El build de Pelican se desplegó en `Mods/Pelican4Ever` del juego real, como hace el propio
  paquete de build; no es un cambio de repositorio.
* El laboratorio se detuvo al terminar: sin procesos SMAPI/Xvfb ni puertos abiertos.
