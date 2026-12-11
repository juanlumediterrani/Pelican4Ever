# ADR-0017 · Modos de anfitrión y hoja declarativa de disposiciones ante eventos

- **Estado:** Aceptado
- **Fecha:** 2026-12-10
- **Ámbito:** `Pelican4Ever.Core/Config/ServerConfig.cs`, `Pelican4Ever.Core/Server/{HostEventGuardLogic,HostEpisodeTracker,HostEventDispositionSheet}.cs`, `Pelican4Ever/Modules/HeadlessEventGuardModule.cs`, `Pelican4Ever/Modules/DailyRolloverModule.cs`, `docs/host-api.md`.
- **Relacionados:** [ADR-0001](0001-native-daily-rollover.md) (rollover nativo y copia SHA-256), [ADR-0004](0004-host-authority-client-mod-and-satiety.md) (autoridad del host), [ADR-0013](0013-fail-closed-health-and-backup-contract.md) (`/health` y watchdog). Backlog: [TASK-2702 a TASK-2708](../../backlog.md#rollover-eventos-nocturnos) y [LIVE-2702](../../live-agent-tests-backlog.md#live-2702).
- **Sustituye/amplía:** la política de recuperación de eventos de `TASK-2702`, `TASK-2705`, `TASK-2706` y `TASK-2707`.

## Contexto

El 9 de diciembre de 2026 el rollover de las 02:00 duplicó las copias SHA-256 del día y dejó el aviso del terremoto abierto bloqueando la entrada de clientes. El host seguía procesando ticks (`Status = "Ok"`) pero la instantánea de salud no veía el evento de granja cacheado en `Game1.farmEvent`, porque solo miraba `Game1.CurrentEvent` y `Game1.eventUp`. La espera de mantenimiento venció y el host quedó a la espera de una entrada que nadie iba a dar.

La política actual trata igual a cualquier anfitrión desatendido: un único guardia con `AutoResolveHostEvents` y `HostEventAutoResolveDelaySeconds`. `AgentHost` solo altera el comportamiento ante un préstamo de render. No existe una noción explícita de **quién responde** por el host, y eso mezcla tres situaciones muy distintas:

1. **Host humano:** hay una persona mirando la pantalla; cualquier automatismo puede quitarle una decisión.
2. **Host agente:** un agente autónomo opera el host, pero puede observar, diagnosticar y reaccionar; debe poder esperar sin destruir progreso.
3. **Host headless:** no hay nadie que decida. Si el mod no decide con una configuración previa, el host queda bloqueado hasta que intervenga un operador.

La campaña `LIVE-2702` necesita una especificación que separe esas tres disposiciones y que, en headless, permita una automatización **preconfigurada y auditable** en lugar de improvisada en caliente.

## Terminología

- **Hoja de disposiciones:** tabla declarativa (JSON) que asocia una huella de evento/menú a una acción permitida, un plazo y una conducta al vencer. Se llama «hoja» porque se rellena como una tabla de respuestas preparadas antes de que ocurra el evento.
- **Hoja configurada:** la que escribe el operador (`EventDispositionSheetPath`).
- **Hoja por defecto:** la que envía el mod cuando no hay hoja configurada.
- **Hoja de ejecución (runtime):** la que el mod escribe automáticamente al aparecer un evento, con lo observado y el resultado. Nunca realimenta decisiones.

## Decisión

### 1. Modo de anfitrión explícito

`ServerConfig` incorpora `HostMode` con valores `auto` (por defecto), `human`, `agent` y `headless`.

- `auto` conserva el comportamiento actual y deriva el modo:
  - `AutoHostSaveName` vacío → `human`.
  - `AutoHostSaveName` no vacío y `AgentHost = true` → `agent`.
  - `AutoHostSaveName` no vacío y `AgentHost = false` → `headless`.
- Un valor explícito manda sobre la derivación. `AgentHost` sigue siendo una capacidad independiente (préstamo de render y control del agente); si contradice al modo explícito se registra un aviso y manda `HostMode`.
- `agent` y `headless` exigen `AutoHostSaveName`. `human` no lo exige.
- No se admite un cuarto modo ni un «modo mixto»: el modo se decide una vez por sesión y se publica en `/health`.

### 2. Política por modo

| Modo | Quién decide | Acciones automáticas | Timeout | Hoja |
| --- | --- | --- | --- | --- |
| `human` | La persona | Ninguna. El guardia solo observa y publica. | Ninguno | Se ignora |
| `agent` | El guardia acotado | Solo esperas nativas reconocidas y seguras: aviso nocturno informativo, `ShippingMenu`, avance de diálogo informativo, cierre de carta vanilla y confirmación de menús acotados. | `HostEventAutoResolveDelaySeconds` para las autorizadas; al vencer sin acción → espera protegida + diagnóstico | No se usa |
| `headless` | La hoja configurada | Solo la disposición de la regla que coincide, dentro de los invariantes duros. | `TimeoutMs` de la regla; `OnTimeout` si vence | Obligatoria (configurada o por defecto) |

En los tres modos, una decisión de jugador pendiente, un diálogo de otro mod, un festival, un relevo de eventos o un `SaveGameMenu` en curso se protegen. La diferencia es quién puede sacarlos de ahí: una persona en `human`, el agente con diagnóstico acotado en `agent`, y la hoja + operador en `headless`.

### 3. Hoja de disposiciones

#### 3.1 Ficheros y carga

- La hoja del operador se declara con `EventDispositionSheetPath`; no hay nombre implícito que se busque en disco. Las rutas relativas se resuelven desde la carpeta del mod, nunca desde el directorio de proceso.
- Si `EventDispositionSheetPath` está vacío se usa la hoja por defecto que va compilada en el mod. Como referencia para el operador, el mod deja una copia de solo lectura en `event-dispositions.default.json` dentro de la carpeta de datos de SMAPI (`Constants.DataPath`); editar esa copia no cambia nada: para personalizar, se copia a otra ruta y se apunta `EventDispositionSheetPath` a ella.
- La hoja se lee al arrancar el mod y se vuelve a leer en `SaveLoaded` y `DayStarted`. **Nunca** se recarga a mitad de un episodio: un evento no puede ser respondido por una hoja que cambió bajo sus pies. Si `DayStarted` llega con un episodio abierto, la recarga se aplaza hasta que el host se recupera.
- Hoja configurada ausente, ilegible, con `FormatVersion` desconocida o con una regla inválida → **fail-closed**: no se usa la hoja por defecto en silencio; todo episodio queda en `Protect` con diagnóstico `host.event.sheet.invalid`.
- La hoja de ejecución (`event-dispositions.runtime.json`) se escribe de forma atómica y no se lee para decidir.

#### 3.2 Esquema

```json
{
  "FormatVersion": 1,
  "DefaultDisposition": "Protect",
  "Rules": [
    {
      "Id": "vanilla.sound-in-the-night.earthquake",
      "Match": {
        "Source": "FarmEvent",
        "EventType": "SoundInTheNightEvent",
        "NightEvent": "Earthquake",
        "MenuKind": "DialogueBox"
      },
      "Disposition": "ConfirmNativeNotice",
      "Capability": "Rollover",
      "TimeoutMs": 0,
      "OnTimeout": "Protect",
      "AcknowledgeRisk": false
    }
  ]
}
```

- `FormatVersion`: obligatorio, entero, valor soportado `1`.
- `DefaultDisposition`: opcional; por defecto `Protect`. Solo admite disposiciones no destructivas. Se aplica a todo episodio que no coincide con ninguna regla (§3.4), siempre sujeto a los invariantes duros.
- `Rules[]`: ordenadas; **gana la primera regla que coincide**. El cargador rechaza `Id` duplicados, reglas sin ningún campo de `Match` y disposiciones desconocidas.
- `Match` admite: `Source` (`CurrentEvent`, `FarmEvent`, `MenuOnly`), `EventType`, `EventId`, `NightEvent` (`StrangeCapsule`, `Meteorite`, `AnimalAttack`, `Owl`, `Earthquake`, `RaccoonStump`, `Unknown`), `MenuKind`, `QuestionKey`, `IsQuestion`, `Owner` (`Host`, `ExternalMod`, `Relay`) y `Festival`.
- Disposiciones no destructivas: `Protect`, `AdvanceDialogue`, `AnswerKnownSafeQuestion`, `ConfirmNativeNotice`, `ConfirmShipping`, `CancelConfirmation`, `DismissLetter`, `SkipEvent`.
- Disposiciones destructivas: `ForceExitEvent`. Exigen `AcknowledgeRisk: true` en la misma regla; sin ello la regla se rechaza al cargar.
- `TimeoutMs`: `0` usa `HostEventAutoResolveDelaySeconds`. `OnTimeout`: `Protect` por defecto; puede ser cualquier disposición de la regla, incluida una destructiva ya reconocida.

#### 3.3 Invariantes duros (la hoja no puede anularlos)

Antes de aplicar cualquier regla se comprueban, en este orden:

1. El menú pertenece a otro mod (`CorazonPelican.*`, control de hablante externo) → `Protect`.
2. Festival activo o relevo de `HostEventRelayModule` activo → `Protect`.
3. `SaveGameMenu` abierto o guardado nativo en curso → `Protect` (se espera; nunca se pulsa).
4. Pregunta de diálogo con consecuencias → `Protect`. Solo se responde con `AnswerKnownSafeQuestion` si la pregunta está verificada como segura (adopción de mascota, que se rechaza); no existe en v1 una disposición para elegir una opción arbitraria.
5. `NamingMenu` → `Protect`.
6. Préstamo de render activo sin la autorización de `TASK-2701` → `Protect`.
7. El aviso todavía no está listo para entrada (espera nativa de 7 o 14 s, transición, `safetyTimer`) → `Protect` hasta que lo esté. Se aplica a toda disposición sobre `DialogueBox` (`AdvanceDialogue`, `AnswerKnownSafeQuestion`, `ConfirmNativeNotice`); para `AdvanceDialogue` el `safetyTimer` pendiente deja de bloquear 60 ticks después del plazo, igual que en `agent`.
8. Durante `AdvancingDay`, si hay peers conectados → `Protect`, salvo `ConfirmShipping`: el `ShippingMenu` es la espera nativa normal de un rollover con jugadores conectados.
9. Ya se emitió una acción en este estado de espera → no se repite hasta observar progreso.

#### 3.4 Relleno automático

Cuando aparece un episodio bloqueante:

1. Se calcula su huella (misma identidad nativa que `HostEpisodeTracker`: fuente, tipo, id, variante nocturna, menú y fase).
2. Se busca la primera regla que coincide en la hoja efectiva.
3. Si no hay regla, se aplica `DefaultDisposition` (`Protect` salvo que la hoja declare otra no destructiva) y se escribe/actualiza una entrada en la hoja de ejecución con la huella, la fecha, el último progreso, el diagnóstico y la disposición aplicada, con `RuleId` vacío y `host.event.sheet.unmatched`.
4. Si hay regla, se escribe igualmente la entrada con la regla aplicada y su resultado (`applied`, `protected`, `timeout` o `recovered`).

La hoja de ejecución se conserva como evidencia para que el operador pueda promover una entrada a la hoja configurada. **No se promueve sola**: una política que se autoescribe podría acabar desbloqueando algo que nadie revisó.

### 4. Timeout y bloqueo muerto

No existe un timeout universal que pulse o cierre cualquier cosa. Sería precisamente el mecanismo que perdería decisiones y progreso.

- `human`: no hay timeout automático; la persona decide.
- `agent`: el plazo `HostEventAutoResolveDelaySeconds` solo habilita acciones ya autorizadas. Si vence sin acción autorizada, el episodio pasa a **espera protegida** (`Protected`) y se diagnostica; no se fuerza nada por defecto. La vía de salida es el diagnóstico en `/health`, el aviso de `TASK-2704` y, si el hilo se cuelga de verdad, el watchdog de systemd de `ADR-0013`.
- `headless`: cada regla puede declarar `TimeoutMs` y `OnTimeout`. El valor por defecto es `Protect`. Una regla que declare `ForceExitEvent` como `OnTimeout` debe llevar `AcknowledgeRisk: true`, queda registrada en la hoja de ejecución y en `HostEventLog` antes de ejecutarse.

Un bloqueo desconocido nunca se convierte en una acción destructiva por el mero paso del tiempo.

### 5. Orden de decisión

En cada tick del hilo del juego:

1. Construir la observación nativa (evento de granja, evento de escena, menú, fase, variante, señales de guardado/fundido/transición, peers y modo).
2. Actualizar `HostEpisodeTracker` (identidad, progreso monotónico, un intento por estado de espera).
3. Aplicar invariantes duros → si falla alguno, `Protect` y diagnóstico.
4. Aplicar la política del modo:
   - `human`: `Protect`.
   - `agent`: `HostEventGuardLogic.Decide` acotado (`TASK-2705..2707`).
   - `headless`: primera regla de la hoja que coincide.
5. Revalidar inmediatamente antes de actuar: instancia del evento, fase, menú, propietario del control, peers y modo.
6. Ejecutar **una** acción nativa; marcar el intento.
7. Al vencer el plazo sin acción: aplicar `OnTimeout` (si procede) o `Protect`; diagnosticar.
8. Publicar observación, intento y resultado.

### 6. Observabilidad

`GET /api/v1/host/health` amplía `HostBlockingEpisode` con:

- `HostMode` (`Human` | `Agent` | `Headless`).
- `Disposition` (la aplicada o `Protect`).
- `RuleId` (vacío si no hubo regla).
- `SheetSource` (`Default` | `Configured` | `None`).
- `TimeoutMs`.
- `Protected` (ya existe en el contrato del guardia).

`HostEventLog` añade: `host.event.disposition.applied`, `host.event.protected`, `host.event.sheet.unmatched`, `host.event.sheet.invalid` y `host.event.timeout`.

### 7. Hoja por defecto (la que envía el mod)

| Regla | Coincidencia | Disposición | Plazo |
| --- | --- | --- | --- |
| `vanilla.night.earthquake` | `FarmEvent` + `SoundInTheNightEvent` + `Earthquake` + `DialogueBox` | `ConfirmNativeNotice` | `HostEventAutoResolveDelaySeconds` |
| `vanilla.night.meteorite` | `FarmEvent` + `SoundInTheNightEvent` + `Meteorite` + `DialogueBox` | `ConfirmNativeNotice` | `HostEventAutoResolveDelaySeconds` |
| `vanilla.night.capsule` | `FarmEvent` + `SoundInTheNightEvent` + `StrangeCapsule` + `DialogueBox` | `ConfirmNativeNotice` | `HostEventAutoResolveDelaySeconds` |
| `vanilla.night.windstorm` | `FarmEvent` + `SoundInTheNightEvent` + `RaccoonStump` + `DialogueBox` | `ConfirmNativeNotice` | `HostEventAutoResolveDelaySeconds` |
| `vanilla.shipping` | `MenuOnly` + `ShippingMenu` | `ConfirmShipping` | `HostEventAutoResolveDelaySeconds` |
| `vanilla.letter` | `MenuOnly` + `LetterViewerMenu` | `DismissLetter` | `HostEventAutoResolveDelaySeconds` |
| `vanilla.confirmation.cancel` | `ConfirmationDialog` | `CancelConfirmation` | `HostEventAutoResolveDelaySeconds` |
| `vanilla.dialogue.pet-adoption` | `DialogueBox` + `QuestionKey: pet` + `IsQuestion: true` | `AnswerKnownSafeQuestion` | `HostEventAutoResolveDelaySeconds` |
| `vanilla.dialogue.informative` | `DialogueBox` + `IsQuestion: false` | `AdvanceDialogue` | `HostEventAutoResolveDelaySeconds` |
| resto | — | `Protect` | — |

`Owl` y `AnimalAttack` no tienen mensaje: no necesitan regla y el flujo nativo termina solo.

### 8. Compatibilidad y migración

- `HostMode = auto` reproduce la configuración actual: humano → `human`; `AgentHost` → `agent`; desatendido sin agente → `headless`.
- La hoja por defecto reproduce las acciones seguras que hoy ejecuta el guardia para los casos conocidos. Cualquier diferencia de comportamiento en `headless` se documenta en [`docs/host-api.md`](../../docs/host-api.md) al implementar.
- `AgentHost` no se elimina: sigue gobernando el préstamo de render y el control del agente.
- Los cambios son solo del host (`HostOnlyFiles` / `HostOnlyPrefixes`); no alteran el protocolo de red ni el suelo `MinCompatibleClientVersion`. Tres ficheros de módulos compartidos se tocaron sin efecto en el cliente y quedan auditados como exención (`--audit-safe`, [ADR-0012](0012-client-version-compatibility-and-branching.md)): `Pelican4Ever.Core/Config/ServerConfig.cs` (campos y validación que solo lee el host), `Pelican4Ever/Modules/DailyRolloverModule.cs` (propiedad de lectura `IsAdvancingDay`) y `Pelican4Ever/Modules/FarmTestCommandsModule.cs` (comandos de laboratorio y prefijo de `Utility.pickFarmEvent`, inertes sin `EnableTestCommands`). La release que incluya este ADR calcula el suelo con:

  ```bash
  python3 scripts/calc_min_client_version.py --audit-safe Pelican4Ever.Core/Config/ServerConfig.cs --audit-safe Pelican4Ever/Modules/DailyRolloverModule.cs --audit-safe Pelican4Ever/Modules/FarmTestCommandsModule.cs --check
  ```
- No se añade ninguna ruta REST nueva: solo campos de `/health`.

## Alternativas consideradas

- **Un timeout único que desbloquee cualquier caso.** Rechazada: destruiría decisiones, efectos y marcas de progresión sin distinguir un aviso informativo de una elección.
- **Aplicar en headless la misma política que en agent.** Rechazada: sin observador, la espera protegida deja el host muerto hasta que llega un operador. Headless necesita una decisión previa.
- **Fusionar la hoja del operador con la hoja por defecto.** Rechazada: una hoja configurada debe ser predecible y completa; fusionar en silencio mezcla reglas que el operador no ve.
- **Autopromover la hoja de ejecución a la hoja configurada.** Rechazada: una política que se autoescribe puede acabar desbloqueando algo que nadie revisó.

## Consecuencias

- **A favor:** el comportamiento deja de ser uno para todos; las decisiones se protegen donde hay alguien que pueda tomarlas, y el headless obtiene una vía automática, declarativa y auditable sin depender de un timeout ciego.
- **En contra:** más configuración y más superficie de error (una hoja mal escrita debe fallar cerrada); el operador de headless tiene que mantener su hoja si quiere cubrir casos nuevos.
- **Cifras normativas:** `HostMode` por defecto `auto`; `FormatVersion = 1`; `TimeoutMs = 0` usa `HostEventAutoResolveDelaySeconds`; `OnTimeout` por defecto `Protect`; `AcknowledgeRisk = true` obligatorio para `ForceExitEvent`; un máximo de una acción por estado de espera.

## Criterios de aceptación

1. **Modo:** `auto` resuelve `human`/`agent`/`headless` según `AutoHostSaveName` y `AgentHost`; un modo explícito manda; `agent`/`headless` sin `AutoHostSaveName` fallan la validación de configuración.
2. **Humano:** con cualquier evento y cualquier plazo, el guardia no ejecuta acciones.
3. **Agente:** un aviso nocturno reconocido se confirma en `AdvancingDay` sin peers; una pregunta desconocida, un `NamingMenu`, un menú externo o un bloqueo desconocido quedan protegidos y diagnosticados; no se reintenta hasta observar progreso.
4. **Headless con hoja por defecto:** el terremoto se confirma por la vía nativa, el ferrocarril y el spa persisten tras recargar y la admisión vuelve; `ShippingMenu` se confirma; `SaveGameMenu` se espera.
5. **Hoja:** reglas válidas, `Id` duplicado, disposición desconocida, `ForceExitEvent` sin `AcknowledgeRisk`, hoja malformada → `Protect` + `host.event.sheet.invalid`, primera regla gana, `DefaultDisposition` no destructiva.
6. **Invariantes:** una regla que intente responder a un diálogo externo, un festival, un relevo, un `SaveGameMenu`, una pregunta con consecuencias o un `NamingMenu` no lo consigue.
7. **Relleno:** un episodio sin regla deja una entrada `Protect` en la hoja de ejecución; promoverla a mano cambia la decisión en el siguiente episodio, nunca en el actual.
8. **Timeout:** una regla con `TimeoutMs` y `OnTimeout: Protect` no actúa al vencer; una con `ForceExitEvent` y `AcknowledgeRisk` registra el motivo antes de actuar.
9. **No hay timeout universal:** un bloqueo protegido permanece bloqueado pero diagnosticado; nunca se convierte en salida forzada por el paso del tiempo.
10. **Sin regresiones:** la suite completa sigue en verde y `docs/host-api.md` documenta los campos nuevos.
