# ADR-0016: Vinculación de Múltiples Dispositivos por Peón y Respaldo de Identidad Local

* **Estado:** Aceptado
* **Fecha:** 2026-12-09
* **Ámbito:** `Pelican4Ever.Core/Security/{ServerDeviceRegistry,FarmhandAuthLogic,DeviceMigrationLogic}.cs`, `Pelican4Ever.Core/Admin/RemoteCommands.cs`, `Pelican4Ever.Core/Config/ServerConfig.cs`, `Pelican4Ever/Modules/ClientSecurityModule.cs`, `Pelican4Ever/Framework/ClientIdentity.cs`
* **Amplía:** [ADR-0007](0007-dispositivo-identidad-y-acceso-seguro.md)

## Contexto

[ADR-0007](0007-dispositivo-identidad-y-acceso-seguro.md) sustituyó los tokens compartidos por pares de claves ECDSA NIST P-256 por dispositivo, pero toda la capa de autorización asumía una relación estricta 1:1 entre dispositivo y peón:

1. `ServerDeviceRegistry.GetDeviceByPlayerId` devolvía el primer dispositivo activo mediante `FirstOrDefault` (dependiente del orden del diccionario), bloqueando al resto de dispositivos del mismo jugador con `DeniedBelongsToAnother` en `FarmhandAuthLogic.AuthorizeSlotSelection`.
2. `FarmhandAuthLogic.GetSanitizedFarmhandUserId` enviaba la huella de un único dispositivo en `farmer.userID.Value`, provocando que cualquier segundo dispositivo del mismo jugador viera la ranura marcada como «[De otro jugador]» en `FarmhandMenu`.
3. `DeviceMigrationLogic.MigratePlayer` (`p4e_migrate_player`) vinculaba un nuevo dispositivo sin revocar los anteriores del mismo peón, dejando dispositivos activos huérfanos en conflicto.
4. En el cliente, `ClientIdentity.InitializeDeviceKey` solo consultaba el respaldo `GlobalData` (`pelican4ever-device-key`) cuando el fichero local estaba corrupto, pero no cuando faltaba (p. ej. al reemplazar la carpeta del mod durante una actualización), generando una clave nueva y sobrescribiendo el respaldo anterior.

## Decisión

1. **Múltiples dispositivos autorizados por peón (`MaxDevicesPerPlayer`):**
   - Un peón puede tener hasta `ServerConfig.MaxDevicesPerPlayer` dispositivos activos vinculados simultáneamente (por defecto **3**, configurable entre **1** y **5**).
   - Solo puede haber **una sesión conectada simultáneamente** por peón; si el peón ya está en línea, las conexiones entrantes de sus otros dispositivos son rechazadas explícitamente con el aviso `Tu granjero ya está conectado desde otro dispositivo.`.
   - `ServerDeviceRegistry.GetDevicesByPlayerId` devuelve todos los dispositivos `Active` vinculados al peón ordenados deterministamente por `CreatedAtUtc` y `Fingerprint`. `GetDeviceByPlayerId` prioriza el dispositivo referenciado por `PlayerRecord.OwnerToken` (si sigue activo) o el más antiguo.
   - `FarmhandAuthLogic.AuthorizeSlotSelection` concede `AllowedExisting` a cualquier dispositivo activo vinculado al peón (`IsDeviceBoundToPlayer`) y mantiene `DeniedBelongsToAnother` frente a dispositivos ajenos.
2. **Serialización de `farmer.userID.Value` por receptor:**
   - `FarmhandAuthLogic.GetSanitizedFarmhandUserId(state, playerId, record, viewerFingerprint)` devuelve la huella digital del receptor cuando está vinculado al peón solicitado.
   - En `ClientSecurityModule.Prefix_SendAvailableFarmhands`, `farmer.userID.Value` se ajusta temporalmente para el receptor durante la serialización de `WriteFull` y se restaura en `finally`, manteniendo compatibilidad con clientes `0.6.x` sin subir `MinCompatibleClientVersion`.
   - En `ClientSecurityModule.Prefix_CheckFarmhandRequest`, una vez superada la autorización ECDSA de la ranura (`AllowedClaimedNew` o `AllowedExisting`), el servidor alinea `serverFarmer.userID.Value` con la huella verificada del dispositivo entrante antes de ceder a vanilla `GameServer.authCheck(userId, farmer2)`, evitando que la comprobación nativa rechace a un segundo dispositivo autorizado.
3. **Gestión explícita frente a migración:**
   - Se añaden los comandos de consola en el host y se exponen en `RemoteCommandCatalog` (`POST /api/v1/host/command`):
     - `p4e_device_link <huella_o_prefijo> <peon_o_nombre>` (`Sensitive`): vincula un dispositivo autorizado o en observación ECDSA reciente (15 min) al peón indicado, heredando su `ProbationStage`, `GraduatedAtUtc` e `InvitedBy` del dispositivo principal sin revocar los existentes.
     - `p4e_device_unlink <huella_o_prefijo>` (`Sensitive`): desvincula y revoca un dispositivo concreto; si era el principal (`OwnerToken`), promueve al siguiente dispositivo activo del peón.
     - `p4e_device_list <peon_o_nombre>` (`Read`): lista los dispositivos activos vinculados al peón.
   - `DeviceMigrationLogic.MigratePlayer` (`p4e_migrate_player`) representa sustitución por pérdida de dispositivo y revoca por defecto los dispositivos anteriores vinculados al mismo peón (`keepOtherDevices = false`), incluso si `OwnerToken` ya apuntaba al dispositivo nuevo.
4. **Respaldo de identidad local en el cliente (`ClientIdentity`):**
   - Si falta `data/device_key.json` (y su `.tmp`), `ClientIdentity.InitializeDeviceKey` restaura automáticamente la clave PKCS#8 desde `GlobalData` (`pelican4ever-device-key`) antes de generar una nueva.
   - Nunca sobrescribe una clave previa distinta en `GlobalData` sin archivarla primero en `pelican4ever-device-key-prev` y registrar un aviso en el log.

## Consecuencias

* Un jugador puede alternar entre varios dispositivos (p. ej. PC y móvil) sobre el mismo peón sin perder acceso ni crear ranuras duplicadas.
* Los cambios del servidor son retrocompatibles con los clientes `0.6.x` y no modifican `HostApiCatalog.Routes`.
* Las actualizaciones del mod en cliente que reemplacen la carpeta del mod conservan la identidad criptográfica mientras exista el almacenamiento `GlobalData` de SMAPI.
