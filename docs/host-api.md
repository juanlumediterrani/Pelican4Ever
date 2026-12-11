# API de Anfitrión v1 (`Pelican 4Ever` — `TASK-803` y `TASK-804`)

Contrato HTTP local para operar un servidor Pelican 4Ever desde fuera del juego. Permite supervisar el reloj en tiempo real, consultar el estado de los vecinos, coordinar tandas y ceremonias de festivales, registrar el descanso diario del host sin desconectar la sesión y programar reinicios controlados.

**Es opcional.** Pelican 4Ever funciona igual sin ella: un anfitrión humano tiene `/evento empezar`, Lewis, los comandos de consola y el rollover automático. La API no arranca hasta configurar un `AdminApiToken` propio y escucha solo en local. Un cliente posible es el anfitrión agente de **Stardew Voyager** / **OpenClaw**, que necesita además `AgentHost: true` para descansar sin desconectarse; ni este mod depende de Voyager ni Voyager de este mod.

---

## 1. Seguridad, Red y Ejecución en el Hilo Principal

1. **Escucha solo en loopback por defecto:**
   - Por defecto (`AdminApiBindAllInterfaces: false` en `config.json`), el servidor escucha únicamente en `http://127.0.0.1:{AdminApiPort}/` y `http://localhost:{AdminApiPort}/`.
   - No se emite la cabecera `Access-Control-Allow-Origin: *`.
2. **Rechazo de arranque con el token por defecto:**
   - Si `AdminApiToken` está vacío o conserva el valor por defecto `pelican4ever_secret_admin_token`, `AdminApiModule` **no arranca** el `HttpListener` y registra un error en el log de SMAPI.
3. **Autenticación obligatoria en todas las rutas:**
   - Toda ruta `/api/*` y `/api/v1/host/*` exige `Authorization: Bearer <AdminApiToken>` (o `?token=<AdminApiToken>`).
   - Sin token válido, el servidor responde `401 Unauthorized`.
4. **Despacho en el hilo principal del juego (`UpdateTicked`):**
   - Toda consulta del mundo o acción mutadora encolada desde un hilo HTTP se ejecuta en el hilo principal de Stardew Valley a través de `MainThreadActionQueue.Drain()` durante el evento `GameLoop.UpdateTicked`.

---

## 2. Rutas del Espacio Versionado `/api/v1/host/`

### `GET /api/v1/host/clock`

Devuelve la hora del juego y real, si el servidor está en tramo de madrugada (`IsNightHold`), el instante del próximo Rollover, el resultado y copia de seguridad del último Rollover y la partida servida.

**Respuesta `200 OK` (`HostClockDto`):**
```json
{
  "RealTimeUtc": "2026-10-31T15:00:00.0000000Z",
  "LocalTime": "2026-10-31T16:00:00",
  "TimeZoneId": "Europe/Madrid",
  "GameTimeOfDay": 1600,
  "TotalGameDays": 12,
  "Year": 1,
  "Season": "spring",
  "DayOfMonth": 13,
  "IsNightHold": false,
  "NextRolloverLocalTime": "2026-11-01T02:00:00",
  "SecondsUntilNextRollover": 36000,
  "LastRolloverGameDay": 11,
  "LastRolloverOutcomeSummary": "rested=3, penalized=0, untouched=1",
  "LastBackupFileName": "PelicanValley_20261031_020000_000",
  "LastBackupCreatedUtc": "2026-10-31T01:00:00.0000000Z",
  "SaveFolderName": "PelicanValley_452974881",
  "IsMultiplayerServer": true,
  "LastCheckpointName": "PelicanValley_20261031_154000_000",
  "LastCheckpointGameDay": 12,
  "LastCheckpointGameTime": 1540,
  "LastCheckpointAtUtc": "2026-10-31T14:40:00.0000000Z",
  "LastCheckpointLongestTickMs": 420
}
```

`SaveFolderName` es la carpeta de `Saves/` de la partida cargada e `IsMultiplayerServer` indica si está abierta como servidor de cooperativo; un supervisor desatendido los usa para comprobar que el servidor sirve la partida autorizada (guía: [despliegue/host-vps.md](despliegue/host-vps.md)). Los campos `LastCheckpoint*` son `null` hasta el primer checkpoint intradía.

### `GET /api/v1/host/players`

Devuelve los jugadores conectados y registrados, su ubicación y coordenadas actuales, su residencia asignada, si están dentro del festival de hoy, su `PlayerRecord` completo (estado de descanso y saciedad) y la instantánea nativa del anfitrión (`NativeHost`, o `null` si aún no hay partida cargada) para vincular el `UniqueMultiplayerID` del host con su registro persistido incluso antes del primer descanso.

**Respuesta `200 OK` (`HostPlayersResponseDto`):**
```json
{
  "TotalOnline": 2,
  "TotalRegistered": 4,
  "Players": [
    {
      "PlayerId": 1234567890,
      "Name": "VoyagerHost",
      "IsOnline": true,
      "IsHost": true,
      "LocationName": "Town",
      "TileX": 28,
      "TileY": 67,
      "ResidenceSlotId": "Pelican4Ever_Farm_01",
      "ResidenceDoorId": "Town_Door_01",
      "ResidenceFarmType": "Standard",
      "InFestival": false,
      "SleepState": "Rested",
      "LastActiveGameDay": 12,
      "RestedOnGameDay": 12,
      "LastOutcome": "Rested",
      "SatietyUsed": 40,
      "WellFedBuffsUsed": 1,
      "WellFedActive": true,
      "SpaBuffsUsed": 0,
      "SpaBuffActive": false,
      "SatietyGameDay": 12,
      "PendingMarketGold": 0,
      "IsClaimed": true,
      "OwnerTokenMasked": "a1b2...c5d6",
      "DiscordUserId": "123456789012345678",
      "DiscordAlias": "alice_discord"
    }
  ],
  "NativeHost": {
    "PlayerId": 1234567890,
    "Name": "VoyagerHost",
    "IsOnline": true,
    "LocationName": "Town",
    "TileX": 28,
    "TileY": 67,
    "IsRegistered": true,
    "SleepState": "Rested",
    "RestedOnGameDay": 12
  }
}
```

### `GET /api/v1/host/festival`

Devuelve el estado del festival de hoy, su ventana horaria, ubicación, si dispone de evento principal o ceremonia en vivo, jugadores presentes en el recinto, inscritos a la próxima tanda, tandas ejecutadas y quiénes ya han participado hoy.

**Respuesta `200 OK` (`HostFestivalDto`):**
```json
{
  "IsFestivalToday": true,
  "FestivalId": "festival_spring13",
  "FestivalName": "Festival del Huevo",
  "Season": "spring",
  "DayOfMonth": 13,
  "LocationName": "Town",
  "WindowStart": 1800,
  "WindowEnd": 2350,
  "IsWindowOpen": true,
  "HasMainEvent": true,
  "IsCeremonyFestival": false,
  "PresentPlayerIds": [1234567890, 987654321],
  "SignedUpPlayerIds": [987654321],
  "PlayedPlayerIds": [],
  "RunsCount": 0
}
```

### `GET /api/v1/host/map?location=Town`

Devuelve un `HostMapDto` con `LocationName`, `Width`, `Height`, `Tiles`, `Players`, `Warps`, `AvailableMaps`, `Season` y `GameDay`. Solo consulta ubicaciones existentes, incluidos los interiores de edificios con sus nombres únicos. Si no se encuentra la ubicación solicitada, muestra Town. Sin mundo cargado devuelve dimensiones 0.

`Tiles` es un `byte[]` serializado por System.Text.Json como **base64** (no como un array JSON). Hay que decodificarlo antes de leer el índice `y * Width + x`. Por ejemplo, las celdas `[1, 3, 8, 11]` se reciben como `"AQMICw=="`. Los valores son: 0 desconocido, 1 suelo, 2 bloqueado, 3 agua, 4 edificio, 5 camino, 6 hierba, 7 árbol, 8 salida, 9 mina, 10 NPC y 11 jugador. Es una clasificación de supervisión, no una malla de navegación.

`Players` contiene marcadores con `PlayerId`, `Name`, `TileX`, `TileY`, `IsHost`; `Warps` contiene `TileX`, `TileY`, `TargetMap`, `TargetX`, `TargetY`. Cada consulta del mundo se ejecuta en el hilo principal y exige el mismo token que las demás rutas.

### `POST /api/v1/host/festival/start`

Equivale a `/evento empezar` en `FestivalParticipationModule`. Cierra la inscripción actual y arranca la siguiente tanda del evento principal únicamente para los jugadores apuntados.

**Respuesta `200 OK` (`HostActionResultDto`):**
```json
{
  "Ok": true,
  "Message": "[Festival] Empieza el evento (tanda #1) con 2 participantes.",
  "ExecutedOnThreadId": 1,
  "EventId": 14
}
```

### `POST /api/v1/host/festival/ceremony`

Dispara la ceremonia comunitaria en vivo (`TASK-702`, Luau o Danza de las Medusas Lunares) con todos los vecinos presentes en el recinto del festival.

**Respuesta `200 OK` (`HostActionResultDto`):**
```json
{
  "Ok": true,
  "Message": "Ceremonia iniciada para 3 vecino(s) en festival_summer11.",
  "ExecutedOnThreadId": 1,
  "EventId": 15
}
```

### `POST /api/v1/host/announce`

Envía un aviso global a los jugadores conectados por chat, HUD o ambos canales, y lo registra en el log de sucesos.

**Cuerpo de petición (`HostAnnounceRequestDto`):**
```json
{
  "message": "La búsqueda de huevos comenzará en 5 minutos.",
  "channel": "both"
}
```

**Respuesta `200 OK` (`HostActionResultDto`):**
```json
{
  "Ok": true,
  "Message": "Anuncio emitido (both).",
  "ExecutedOnThreadId": 1,
  "EventId": 16
}
```

### `POST /api/v1/host/chat`

Inyecta un mensaje externo (por ejemplo, desde un puente de Discord o Putre) en el chat de todos los jugadores conectados sin generar bucle de eco en `HostEventLog`.

**Cuerpo de petición (`HostChatRequestDto`):**
```json
{
  "source": "discord",
  "author": "Putre",
  "channel": "discord",
  "message": "La Taberna está abierta, humanos."
}
```

**Respuesta `200 OK` (`HostActionResultDto`):**
```json
{
  "Ok": true,
  "Message": "Mensaje externo difundido al chat.",
  "ExecutedOnThreadId": 1
}
```

### `POST /api/v1/host/rest`

Registra el descanso diario del jugador anfitrión (`RestedOnGameDay` y `LastActiveGameDay`) sin llamar a `Game1.ExitToTitle()` ni desconectar la sesión (`TASK-804`).

**Respuesta `200 OK` (`HostActionResultDto`):**
```json
{
  "Ok": true,
  "Message": "Descanso registrado. Modo anfitrión agente activo: el servidor permanece en línea.",
  "ExecutedOnThreadId": 1,
  "EventId": 17
}
```

### `POST /api/v1/host/restart`

Programa o cancela un reinicio controlado del servidor (`TASK-804` / `TASK-1608`), equivalente al comando de consola `p4e_safe_restart`.
- Avisa a los jugadores conectados con antelación configurable (`warningMinutes`).
- Calcula e informa del progreso diario en riesgo (`ProgressAtRisk`) desde el último checkpoint intradía (o desde las 06:00 si no hubo ninguno hoy).
- `ProgressAtRisk.PendingShippingBinUnits` cuenta los objetos que hay ahora en los cajones de envío personales (carteras separadas). Cada guardado los copia aparte y la carga del mismo día los repone (`TASK-1609`); si el checkpoint previo a un `immediate` se omite o falla, lo enviado desde el último guardado se pierde sin cobrarse.
- Por defecto (`immediate: false`, `restartAfterCheckpoint: false`), espera hasta justo después del siguiente guardado/Rollover (`WaitingForNextSave: true`).
- Con `restartAfterCheckpoint: true`, reinicia justo después del siguiente checkpoint intradía completado (o tras el rollover si llega antes).
- Si se solicita `immediate: true` por causa mayor, intenta lanzar un checkpoint tras los minutos de preaviso y ejecuta el reinicio al terminar (o aunque el checkpoint se omita/falle).

**Cuerpo de petición (`HostRestartRequestDto`):**
```json
{
  "reason": "Actualización de mantenimiento",
  "immediate": false,
  "restartAfterCheckpoint": false,
  "warningMinutes": 5,
  "cancel": false
}
```

**Respuesta `200 OK` (`SafeRestartStatusDto`):**
```json
{
  "IsPending": true,
  "Mode": "after_next_save",
  "Reason": "Actualización de mantenimiento",
  "Immediate": false,
  "WaitingForNextSave": true,
  "RestartAfterCheckpoint": false,
  "WarningMinutes": 5,
  "RequestedAtUtc": "2026-10-31T15:10:00.0000000Z",
  "ExecuteNotBeforeUtc": null,
  "WarningAnnouncement": "[Reinicio Controlado] El servidor se reiniciará justo después del próximo guardado/Rollover (preaviso de 5 min)...",
  "ProgressAtRisk": {
    "CurrentGameDay": 12,
    "CurrentGameTime": 1430,
    "GameMinutesSinceMorning": 510,
    "OnlinePlayersCount": 2,
    "UnrestedActivePlayersCount": 1,
    "WouldLoseUnsavedDayProgress": true,
    "LastCheckpointAtUtc": null,
    "LastCheckpointGameTime": null,
    "PendingShippingBinUnits": 0,
    "Summary": "Progreso no guardado del día 12 (8h 30m desde las 06:00, 2 jugador(es) conectado(s), 1 sin descansar hoy). Stardew Valley solo guarda al cambiar de día (Rollover)."
  },
  "EventId": 57
}
```

### `POST /api/v1/host/checkpoint`

Ejecuta un checkpoint intradía en el hilo principal del juego (`TASK-1607`, equivalente a `p4e_checkpoint_now`). Si no hay farmhands conectados y las comprobaciones de seguridad de `CheckpointPolicy` permiten guardar, ejecuta el guardado y copia verificada síncronamente; si hay farmhands conectados, inicia el aviso y la sincronización de XP previa y devuelve `Ok: true`. Si una condición de seguridad bloquea el checkpoint (`FestivalOrEvent`, `NearRollover`, `RolloverActive`, etc.), devuelve `Ok: false` con el motivo y el `EventId` de `checkpoint.skipped`.

### Campos de cola de admisión e inactividad en `GET /api/status` (v0.5)

El DTO `ServerStatusDto` de `GET /api/status` incluye además:
- `MaxConcurrentPlayers`, `AdmissionQueueCapacity`, `AdmissionQueueCount`, `ReservedSlotsCount`, `IdleKickCount`.
- `AdmissionQueue`: lista de entradas en espera (`Position`, `IdentityPreview`, `WaitSeconds`).
- `ReservedSlots`: plazas reservadas por caída de red (`IdentityPreview`, `RemainingSeconds`).

**Respuesta `200 OK` (`HostActionResultDto`):**
```json
{
  "Ok": true,
  "Message": "Checkpoint guardado y copiado (420 ms).",
  "ExecutedOnThreadId": 1,
  "EventId": 58
}
```

### `GET /api/v1/host/events?since=N`

Devuelve la lista de solo añadir (append-only) de sucesos con `Id > N` en orden estrictamente creciente y sin duplicados. Si `LastEventId` es menor que el cursor solicitado, el registro se ha reiniciado y el cliente debe volver a consultar desde 0.
Incluye inscripciones a festivales (`festival.signup`, `festival.signup.left`), tandas iniciadas y terminadas (`festival.run.started`, `festival.run.ended`, `festival.ceremony.started`), rollover iniciado, completado y atascado en el cambio de día (`rollover.started`, `rollover.completed`, `rollover.stalled`: el mod ha tenido que volver a lanzar el fundido del cambio de día; trae `nudges` y `secondsSinceAdvance`), copia de seguridad creada (`backup.created`), checkpoints intradía (`checkpoint.created` con `backupName`, `bytes`, `totalMs`, `longestTickMs`, `slow` y `nextIntervalMinutes`; `checkpoint.skipped` con `reason` cuando tocaba y no se pudo; `checkpoint.failed` con `error`), descanso del host (`host.rested`), anuncios (`host.announcement`), reinicios controlados (`host.restart.scheduled`, `host.restart.cancelled`, `host.restart.executed`), estado de salud al arrancar (`host.lockdown`, `host.degraded`, `host.lockdown.overridden`), préstamos de dibujado (`host.render.lease.granted`, `host.render.lease.released`) y conexión/desconexión de jugadores (`player.connected`, `player.disconnected`), expulsión por mods (`player.rejected`, con el motivo), emparejamiento (`player.paired`, `player.pairing.invited`, `player.pairing.revoked`) y comandos remotos (`host.command`, `host.test.command`).

**Respuesta `200 OK` (`HostEventsResponseDto`):**
```json
{
  "SinceId": 0,
  "LastEventId": 2,
  "Events": [
    {
      "Id": 1,
      "Type": "player.connected",
      "TimestampUtc": "2026-10-31T15:01:00.0000000Z",
      "GameDay": 12,
      "GameTime": 1500,
      "Summary": "Jugador conectado: Alex",
      "Data": {
        "playerId": 987654321,
        "playerName": "Alex"
      }
    },
    {
      "Id": 2,
      "Type": "festival.signup",
      "TimestampUtc": "2026-10-31T15:02:00.0000000Z",
      "GameDay": 12,
      "GameTime": 1500,
      "Summary": "Alex se apuntó a festival_spring13.",
      "Data": {
        "festivalId": "festival_spring13",
        "playerId": 987654321,
        "playerName": "Alex",
        "signedUpCount": 1
      }
    }
  ]
}
```

### `GET /api/v1/host/commands`

Lista **cerrada** de comandos de consola de Pelican que se pueden ejecutar a distancia. Con la consola de SMAPI desactivada (servidor sin terminal) es la única forma de lanzarlos. Lo que no está en la lista no se puede invocar, aunque exista como comando.

**Respuesta `200 OK` (`HostCommandCatalogDto`):**
```json
{
  "Commands": [
    { "Command": "p4e_status", "Risk": "Read", "Usage": "p4e_status", "Available": true },
    { "Command": "p4e_checkpoint_now", "Risk": "Safe", "Usage": "p4e_checkpoint_now", "Available": true },
    { "Command": "p4e_claim_reset", "Risk": "Sensitive", "Usage": "p4e_claim_reset <nombre_o_id>", "Available": true }
  ]
}
```

`Risk`: **`Read`** solo informa (`p4e_status`, `p4e_doors`, `p4e_claim_list`, `p4e_pair_list`, `p4e_device_list`, `p4e_probation_status`); **`Safe`** cambia algo sin poder perder progreso (`p4e_checkpoint_now`: guarda y copia sin cambiar de día; `p4e_probation_admit`, `p4e_probation_watch`, `p4e_probation_graduate`, `p4e_probation_blacklist`: gestión del ciclo `#pelican-gate` / probation / blacklist); **`Sensitive`** cambia el mundo o autoriza/revoca a un jugador manualmente (`p4e_claim_reset`, `p4e_pair_approve`, `p4e_migrate_player`, `p4e_device_link`, `p4e_device_unlink`, `p4e_pair_revoke`, `p4e_blacklist_remove`, `p4e_forage_wave`, `p4e_festival_move`, `p4e_time`): requiere aprobación del dueño. Quedan fuera a propósito `p4e_rollover_now` (adelanta el día; usa `POST /api/rollover`), `p4e_safe_restart` (tiene su ruta con avisos), `p4e_migrate_save`, `p4e_give_*` y los comandos de prueba.

`p4e_time` usa la misma gramática que el comando de consola (`+X`, `-X`, `X`, `Xm`, `reset`, `set HH:mm`, `set HHMM`, `set=...`); no se añaden formatos nuevos.

Hay comandos que **solo** existen en la consola de SMAPI y no en esta lista: `p4e_checkpoint_spike` (requiere `CheckpointDebugMode`), los `p4e_farm_*`, `p4e_skill`, `p4e_weather`, `p4e_lightning` (requieren `EnableTestCommands`), `p4e_render`, `p4e_rollover_now`, `p4e_safe_restart`, `p4e_migrate_save` y `p4e_give_*`.

En conexión directa por IP, un cliente actualizado que ya estuviera autorizado responde al desafío del servidor (`P4E\x02`) durante el descubrimiento, antes de recibir la lista de personajes. El desafío caduca a los 30 segundos, está ligado a la sesión del host y solo admite una respuesta. El cliente demuestra la posesión de su clave privada asimétrica mediante firma digital ECDSA NIST P-256 sin transmitir secretos por el canal de juego; cambiar de IP no exige un nuevo emparejamiento. Tanto el servidor como el cliente deben tener esta versión. Los clientes antiguos reciben un rechazo seguro con aviso de versión. La admisión de un dispositivo nuevo se realiza con su huella digital pública en Discord (`#pelican-gate` con Yuki, en 1 paso y con su `@usuario` de Discord como alias, o aprobación manual del propietario mediante `p4e_pair_approve`).

Este desafío autentica la identidad del dispositivo y el acceso a la ranura de peón hasta la entrada al juego. El cifrado del tráfico UDP durante la partida queda fuera del alcance acordado.

### `POST /api/v1/host/command`

Ejecuta **en el hilo del juego** un comando de esa lista y devuelve lo que escribe en el registro de SMAPI mientras se ejecuta (hasta 40 líneas de 300 caracteres; lo que emita más tarde, en otros ticks, no entra). Valida el comando, el número de argumentos y su alfabeto (`A-Z a-z 0-9 . _ - @ :`, máx. 64 para huellas SHA-256) y exige una partida cargada. Todo intento, aceptado o rechazado, deja un suceso `host.command`.

**Cuerpo de petición (`HostCommandRequestDto`):**
```json
{
  "Command": "p4e_claim_reset",
  "Args": [ "mTx" ]
}
```

**Respuesta `200 OK` (`HostCommandResultDto`):**
```json
{
  "Ok": true,
  "Command": "p4e_claim_reset",
  "Risk": "Sensitive",
  "Output": [ "Posesión de 'mTx' liberada." ],
  "Message": "p4e_claim_reset ejecutado.",
  "ExecutedOnThreadId": 1,
  "EventId": 31
}
```

Un comando no permitido o con argumentos no válidos devuelve `Ok: false` con el motivo en `Message` y no se ejecuta.

### `GET /api/v1/host/render`

Estado del **servidor sin dibujado** (`HeadlessRendering`). En un servidor desatendido (`AutoHostSaveName` configurado) el host deja de dibujar con el mundo cargado: la simulación sigue a 60 Hz, la red funciona igual y cada cliente dibuja lo suyo. Sin GPU, dibujar por CPU ocupa núcleos enteros aunque nadie mire la pantalla del host. Se dibuja igualmente en el título y la carga, con la pantalla de guardado o resumen de envíos abierta (`SaveGameMenu` no empieza a guardar hasta haberse dibujado, y `ShippingMenu` aloja su `SaveGameMenu` privado en el `outro`) y mientras haya un préstamo de dibujado.

**Respuesta `200 OK` (`HostRenderStatusDto`):**
```json
{
  "HeadlessRenderingEnabled": true,
  "Drawing": false,
  "Reason": "Suppressed",
  "Leases": [],
  "Message": ""
}
```

`Reason`: `Disabled` (opción desactivada), `Attended` (sin `AutoHostSaveName`: hay una persona de host), `WorldNotReady` (título o carga), `DrawRequiredMenu` (pantalla de guardado o resumen de envíos con guardado privado), `Lease` (préstamo vigente) o `Suppressed` (sin dibujar).

### `POST /api/v1/host/render`

Pide o retira un **préstamo de dibujado** con caducidad, para quien necesite ver la pantalla del host (Stardew Voyager manejando menús, Putre o un diagnóstico). Cada solicitante tiene como mucho uno: pedirlo de nuevo lo renueva. Dura entre 1 y 120 minutos (se recorta); si quien lo pidió se cae, caduca solo y el host vuelve a no dibujar. `Minutes: 0` lo retira. No toca el estado del juego. Las capturas de `takeMapScreenshot` (las del puente de Voyager) no necesitan préstamo.

También: comando de consola `p4e_render [status] | <minutos> | off` (solicitante `console`) y, para otros mods, la API de mod `RequestRendering(requester, minutes)` / `ReleaseRendering(requester)` / `IsHostDrawing()` (`Helper.ModRegistry.GetApi<...>("Pelican4Ever.SVRTMP")`).

**Cuerpo de petición (`HostRenderRequestDto`):**
```json
{
  "Requester": "putre",
  "Minutes": 15
}
```

**Respuesta `200 OK` (`HostRenderStatusDto`):**
```json
{
  "HeadlessRenderingEnabled": true,
  "Drawing": true,
  "Reason": "Lease",
  "Leases": [
    { "Requester": "putre", "ExpiresAtUtc": "2026-11-09T05:15:00Z" }
  ],
  "Message": "Dibujado prestado a 'putre' hasta 2026-11-09T05:15:00.0000000Z."
}
```

### `GET /api/v1/host/probation`

Devuelve el estado de admisión autónoma (`MaxSlots` = 2 huecos concurrentes en fase inicial `Observing` de 15 min, `UsedSlots`, `AvailableSlots`; al pasar a `Watching` de 2 h el hueco se libera), `Tickets` (vacío por compatibilidad), la lista de dispositivos en observación/vigilancia/graduación con sus métricas conductuales (tiempo conectado, bloqueos de `VisitorGuard`, chat, economía y rollovers) y la lista negra permanente (`Blacklist`).

### `GET /api/v1/host/health`

Devuelve la instantánea atómica de salud del host (`HostHealthDto`), leída **directamente desde el hilo HTTP sin pasar por `MainThreadActionQueue`**, por lo que responde incluso si el hilo principal del juego está colgado o el servidor permanece en `Lockdown` sin partida cargada (ADR-0013).

**Respuesta `200 OK` (`HostHealthDto`):**
```json
{
  "Status": "Ok",
  "LastTickUtc": "2026-11-16T23:45:10.1234567Z",
  "SecondsSinceLastTick": 0.04,
  "SaveLoaded": true,
  "Lockdown": {
    "Reasons": [],
    "Overridden": []
  },
  "Patches": {
    "Total": 84,
    "Failed": []
  },
  "GameVersion": "1.6.15",
  "SmapiVersion": "4.5.2",
  "ModVersion": "0.4.9",
  "UptimeSeconds": 3612.5,
  "BlockingEventActive": false,
  "ActiveMenuName": null,
  "BlockingEpisode": null
}
```

`BlockingEventActive` incluye eventos de escena (`Game1.CurrentEvent`), el estado `eventUp` y el evento de granja cacheado en `Game1.farmEvent` (por ejemplo `SoundInTheNightEvent`), aunque este último no marque `eventUp`. `ActiveMenuName` es el tipo del menú abierto.

`BlockingEpisode` (TASK-2705 / ADR-0017) publica el diagnóstico del episodio bloqueante: `Active`, `HostMode` (`Human` | `Agent` | `Headless`), `Source` (`CurrentEvent` | `FarmEvent` | `MenuOnly`), `WaitKind` (`PreMessageDelay`, `InputWait`, `MenuTransition`, `Animation`, `Fade`, `Saving`, `PlayerChoice`, `ExternalOwner`, `RenderLease`, `Rollover` o `Unknown`), `Capability` afectada (`Admission`, `Save`, `Rollover` o `HostControl`), `Status`, la variante nativa `NightEvent` (`Earthquake`, `Meteorite`, `StrangeCapsule`, `Owl`, `AnimalAttack`, `RaccoonStump` o `Unknown`), `Disposition` aplicada, `RuleId`, `SheetSource` (`Default` | `Configured` | `None`), `SheetError`, `TimeoutMs`, `ProgressAgeMs` desde el último progreso medido con reloj monotónico, `Attempts`, `AttemptIssued`, `Protected` y `Escalated`. Es `null` cuando no hay episodio activo. El modo efectivo se configura con `HostMode` en `config.json` (`auto`, `human`, `agent` o `headless`).

### `GET /api/v1/host/concurrency`

Lectura estrictamente sin efectos laterales que devuelve la configuración efectiva de concurrencia ampliada, los aforos efectivos y la ocupación por mapa (aislando los festivales del override ordinario del mapa anfitrión), la última ventana de 10 s de telemetría (`LatestWindow`: mensajes y bytes por tipo y receptor separando origen del host frente a reenvío, tráfico de transporte, mediana/p95/máximo del trabajo de tick, cadencia, sobrecoste de captura, recorrido de raíces, CPU, memoria y tiempos de entrada) y, opcionalmente mediante `?history=N` (acotado `0..180`), las últimas `N` ventanas cerradas (`History`).

### `POST /api/v1/host/concurrency`

Controla en caliente la captura de telemetría de concurrencia en el hilo principal del juego.

**Cuerpo JSON (`HostConcurrencyControlRequestDto`):**
```json
{
  "action": "on"
}
```
Valores válidos para `action`: `"on"` (activa captura y parches), `"off"` (desactiva captura) o `"reset"` (reinicia contadores y ventanas). Cualquier otro valor responde `400 Bad Request` con `HostActionResultDto { "Ok": false }`.

**Respuesta `200 OK` (`HostActionResultDto`):**
```json
{
  "Ok": true,
  "Message": "Instrumentación de concurrencia activada.",
  "ExecutedOnThreadId": 1,
  "EventId": null
}
```

---

## 3. Rutas clásicas `/api/`

Rutas anteriores, mantenidas por compatibilidad con clientes externos (puente de Voyager, scripts de
supervisión). Mismas reglas de autenticación y de hilo principal.

| Método | Ruta | Efecto |
| --- | --- | --- |
| GET | `/api/status` | `ServerStatusDto`: versión del mod, reloj, `DedicatedHost`, jugadores, puertas y mercado |
| POST | `/api/rollover` | Fuerza el cambio de día (guarda, backup y cierre de peers) |
| POST | `/api/mines/reset` | Regenera los pisos mineros desocupados |
| POST | `/api/festival/reschedule` | Reprograma un festival: cuerpo `{"originalDate": "...", "newDate": "..."}`, ambos obligatorios (400 si falta uno) |

Cualquier otra ruta devuelve `404 {"error": "Not found"}`.

---

## 4. Comandos de consola no remotos

La lista de la API es un subconjunto deliberado de la consola. Estos solo se lanzan desde la
consola de SMAPI (o desde otro mod):

| Comando | Qué hace |
| --- | --- |
| `p4e_pair_reject <huella_o_alias>` | Rechaza una solicitud de alta pendiente |
| `p4e_rollover_now` | Fuerza el cambio de día (hay ruta propia: `POST /api/rollover`) |
| `p4e_safe_restart [motivo] [--immediate\|-i] [--minutes N\|-m N] [--cancel\|-c]` | Reinicio controlado (hay ruta propia) |
| `p4e_render [status\|<minutos 1-120>\|off]` | Préstamo de dibujado |
| `p4e_migrate_save [slot\|geo]` | Migra una partida a la Plaza Central |
| `p4e_give_gold <cantidad> [jugador]`, `p4e_give_item <id_o_nombre> [cantidad] [jugador]` | Depuración |
| `p4e_farm_found`, `p4e_farm_tp`, `p4e_farm_inspect`, `p4e_farm_spawn`, `p4e_lightning`, `p4e_weather`, `p4e_skill` | Pruebas de residencias: requieren `EnableTestCommands: true` |
| `p4e_checkpoint_spike [clonar] [forzar]` | Diagnóstico destructivo: requiere `CheckpointDebugMode: true` |
| `p4e_dr4co_sprite`, `p4e_putre_sprite` | Cosmética del host |

