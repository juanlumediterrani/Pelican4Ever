# ADR-0015: Contrato de Topología de Mapas Puente para Voyager y Fichero de Estado sin Credenciales

* **Estado:** Aceptado
* **Fecha:** 2026-12-07
* **Ámbito:** `Pelican4Ever.Core/Admin/{BridgeMapTopologyContract,PlayerStateSnapshot}.cs`, `Pelican4Ever.Core/Config/ServerConfig.cs`, `Pelican4Ever/Framework/PlayerStateFileWriter.cs`, `Pelican4Ever/PelicanApi.cs`, `Pelican4Ever/Modules/{PersistenceModule,DailyRolloverModule,BedLogoutModule}.cs`
* **Amplía:** [ADR-0005](0005-host-plaza-and-bridge-maps.md), [ADR-0010](0010-scalable-residences-admission-queue.md) y [ADR-0013](0013-fail-closed-health-and-backup-contract.md).

## Contexto

Stardew Voyager presentaba dos bloqueos de integración con Pelican 4Ever:

1. **Mapas puente y warps propios (`SV-980`):** Pelican 4Ever genera mapas puente declarativos (`Pelican4Ever_Bridge_1..15`), gates al este de `Town`, portales de residencia y anexos cuya lógica de interceptación vive en `FarmSlotModule` y `SpatialWarpRouter`. Voyager no disponía de un contrato de datos en tiempo de ejecución ni en el adaptador SMAPI para resolver rutas multi-mapa a través de los puentes y warps propios sin hardcodear coordenadas.
2. **Acceso del cliente sin túnel ni token (`SV-981`):** `voyager pelican player` dependía de un túnel SSM y un `AdminApiToken` de administración para consultar el estado del host. Por decisión explícita del dueño (2026-12-07, opción 2 ligada a la partida), el cliente debe leer un fichero de estado público generado en disco por el servidor al guardar, sin exponer la API de administración ni requerir credenciales.

## Decisión

### 1. Topología declarativa de mapas puente y warps (`pelican-bridge-topology-v1`)

1. `BridgeMapTopologyBuilder` (`Pelican4Ever.Core/Admin/BridgeMapTopologyContract.cs`) construye un grafo determinista puro a partir de `HostPlazaLayout`, `DoorSpec`, `DoorAssignment` y `AnnexAssignment` con:
   * `SchemaVersion = "pelican-bridge-topology-v1"`, `FarmSlotCount` y `ActiveBridgeCount`.
   * `Maps`: Granja Host (`host_farm`), puentes activos (`bridge`), ancla `Town` cuando `FarmSlotCount > 16` (`town_anchor`), residencias reclamadas (`residence`) y anexos desbloqueados (`annex`).
   * `Warps`: entradas tipadas (`bridge_passage`, `town_gate`, `residence_portal`, `residence_return`, `annex_entry`, `annex_return`) con `OriginMap`/`OriginX`/`OriginY`, `DestinationMap`/`DestinationX`/`DestinationY`, `DestinationFacing`, `VanillaInterceptedTarget` opcional y `Condition` (`always`, `residence_access`, `annex_unlocked`, incluyendo `AccessibleForViewer` para el jugador local).
   * `BlockedVanillaExits`: salidas vanilla interceptadas y cerradas cuando no hay anexo desbloqueado.
2. `PelicanApi` (`Pelican4Ever/PelicanApi.cs`) expone en el `ModRegistry` (`"Pelican4Ever.SVRTMP"`) los métodos `GetBridgeMapTopologySchemaVersion()` y `GetBridgeMapTopologyJson()` para que cualquier adaptador local (como `Dr4coVoyagerBridge`) consuma el grafo vivo en host y en cliente sin acoplamiento por DLL.

### 2. Fichero de estado de solo lectura sin secretos (`pelican-player-state-v1`)

1. En el host (`Context.IsMainPlayer`), `PlayerStateFileWriter` escribe de forma atómica (`<ruta>.<pid>.tmp` → `File.Move(..., overwrite: true)`) una instantánea JSON con esquema `"pelican-player-state-v1"` en:
   * `PersistenceModule.OnSaveLoaded` (generando un `LoadId` de sesión), `PersistenceModule.FlushToSaveData` y `GameLoop.Saved`.
   * `DailyRolloverModule` tras persistir el rollover.
   * `BedLogoutModule` tras registrar el descanso del jugador cliente.
2. Ruta de salida: `ServerConfig.PlayerStateFilePath` si está configurada; si no, variable de entorno `P4E_PLAYER_STATE_PATH`; si tampoco, `<Constants.DataPath>/Pelican4Ever_State/<SaveFolderName>.json` (fuera de `Saves/<SaveFolderName>/` para no alterar las copias verificadas de `SaveBackupService`).
3. El fichero publica la identidad de partida (`Save.SaveFolderName`, `Save.UniqueIdForThisGame`, `Save.LoadId`, `FarmName`), estado `Health`, `Clock`, la lista `Players` (con `PlayerId`, `PlayerIdDigest` y `SaveId = sha256("{UniqueIdForThisGame}:{PlayerId}")`) y `BridgeTopology` (`pelican-bridge-topology-v1`).
4. **Cero credenciales:** `PlayerStateSnapshotLogic.SerializeAndVerify` prohíbe explícitamente serializar `AdminApiToken`, `OwnerToken`, `OwnerTokenMasked`, `Bearer`, `Fingerprint`, `DiscordUserId` o cualquier clave de secreto antes de escribir a disco.

## Consecuencias

* Los cambios de `PlayerStateFileWriter.cs` y `Pelican4Ever.Core/Admin/*` son exclusivos del host (`HostOnlyFiles` / `HostOnlyPrefixes` en `ClientVersionPolicy`) y no rompen la compatibilidad de clientes ni alteran `HostApiCatalog.Routes`.
* `PelicanApi.GetBridgeMapTopologyJson()` amplía la API local de SMAPI sin tocar el protocolo de red ni exigir `MinCompatibleClientVersion` superior dentro de la serie `0.6.x`.
* Cualquier consumidor que lea el fichero de estado debe verificar la identidad de partida (`SaveFolderName`, `SaveId` y/o `LoadId`) y rechazar cualquier coincidencia parcial o archivo de otra partida.
