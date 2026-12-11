# LIVE-2702 · Recuperación del host ante eventos nocturnos (2026-12-10)

- **Backlog:** [`LIVE-2702`](../../live-agent-tests-backlog.md#live-2702), `TASK-2702`, `TASK-2703`, `TASK-2705` a `TASK-2708`.
- **ADR:** [ADR-0017](../adr/0017-host-event-disposition-modes.md).
- **Entorno:** laboratorio aislado `/tmp/p4e-2702-lab`; Stardew Valley `1.6.15`, SMAPI `4.5.2`, Pelican 4Ever `0.6.0`; `Xvfb :98`; mods del laboratorio: solo `Pelican4Ever`, `ConsoleCommands` y `SaveBackup`.
- **Partida:** copia de una partida dummy (`DummieC01_449617596`) renombrada a `P4E2702Lab_449617596`. La partida real del usuario no se abrió ni se modificó.

## 1. Método

1. La copia se ajustó a verano 2, año 1, con `daysPlayed = 30`, para que el rollover nativo disparase el terremoto (`DaysPlayed == 31` en `Utility.pickFarmEvent`).
2. El host se arrancó con `AutoHostSaveName`, sin entrada humana y con la API de administración local.
3. El rollover se forzó con `POST /api/rollover`.
4. Para el resto de variantes se añadió el comando de laboratorio `p4e_force_farm_event <0..5>`, que fija `Game1.farmEventOverride` antes del rollover. Así cada variante se repite sin depender del azar (aceptación de `TASK-2708`).
5. La partida base se restauró desde la copia verificada del rollover anterior antes de cada variante.

## 2. Resultados

| Modo / variante | Acción del guardia | Día | Efecto persistente comprobado |
| --- | --- | --- | --- |
| `headless`, terremoto (4) | Hoja: `vanilla.night.earthquake` → `ConfirmNativeNotice`; `AdvanceDialogue`; 1 intento | Verano 2 → 3, una vez | `daysPlayed = 31` en la partida guardada: `railroadAreaBlocked` se desbloquea en la siguiente carga |
| `agent`, terremoto (4) | Guardia acotado: `AdvanceDialogue`; 1 intento | Verano 2 → 3, una vez | Igual que el anterior |
| `human`, terremoto (4) | Ninguna. `DialogueBox` abierto, `HostMode: Human`, `WaitKind: InputWait`; el rollover no completó | Sin cambio | Prueba negativa; se detuvo el proceso |
| `headless`, meteorito (1) | Hoja: `vanilla.night.meteorite` → `ConfirmNativeNotice`; 1 intento | Una vez | Nuevo `ResourceClump` `622` en (20,11) frente a la base |
| `headless`, cápsula (0) | Hoja: `vanilla.night.capsule` → `ConfirmNativeNotice`; 1 intento | Una vez | Objeto `(BC)96` en (9,14) |
| `headless`, vendaval (5) | Hoja: `vanilla.night.windstorm` → `ConfirmNativeNotice`; 1 intento tras la espera nativa de 14 s | Una vez | `raccoonTreeFallen` en la partida |
| `headless`, búho (3) | Sin mensaje: ninguna acción; recuperación con 0 intentos | Una vez | Estatua `(BC)95` en (9,14) |
| `headless`, ataque animal (2) | Ejecutado con el escenario preparado (`p4e_main_coop`, `p4e_animal_probe`): el guardia diagnostica y recupera con 0 intentos | Una vez | El retiro del animal no se materializa con ids sintéticos de exceso; la condición de bloqueo sí se ejercitó |

**Escena de evento actual (Willy, FishShop).** Con el host en `FishShop` (verano, año 1) se reprodujo la escena de entrada de la tienda. El guardia avanzó las páginas informativas por la vía nativa y, al llegar a una pregunta del jugador, la clasificó como `PlayerChoice`, la protegió y dejó de actuar (`Protected = true`, `Escalated = true`, sin más intentos). La decisión no se respondió.

**Centro Cívico (191393).** Inyectado con `p4e_play_event`: el guardia avanzó 6 páginas de diálogo en `CommunityCenter`, respetó las fases de fundido y diagnosticó un bloqueo transitorio sin forzar la salida del evento.

**Cueva de la granja (65).** Inyectado con `p4e_play_event`: el guardia avanzó 5 páginas y, al abrirse la elección permanente de murciélagos o setas, la protegió (`PlayerChoice`, `Protected = true`) sin responder por el jugador.

**Otros casos inyectados con `p4e_play_event` (2026-12-11):**

| Caso | Id | Resultado |
| --- | --- | --- |
| Clint y el horno | `992553` | 7 páginas avanzadas por vía nativa |
| Tablón de encargos especiales | `15389722` | 8 páginas avanzadas |
| Abuelo | `2146991` | fundido y escena terminados de forma nativa; 0 intentos |
| Adopción de mascota | `897405` | avanzó, respondió `pet=No` y terminó sin abrir `NamingMenu` |

El evento `831125` (escena de pueblo con varios NPC) se inyectó pero permaneció en fase de fundido sin progreso durante 90 s; el guardia lo respetó con 0 intentos. Queda pendiente instrumentar ese fundido para distinguir un artefacto del host headless de un caso real.

## 3. Evidencia del cierre del día

- `rollover.completed` del día cerrado 29 → nuevo día 30, con `backupFileName = P4E2702Lab_449617596_20261210_203047_189`.
- `p4e-backup.json` de esa copia: `FormatVersion: 1`, `Kind: Daily`, `TotalGameDays: 30`, `GameDate: summer 3, Year 1`, `ModVersion: 0.6.0`, `GameVersion: 1.6.15` y SHA-256 por archivo.
- Sucesos registrados: `host.event.sheet.unmatched` (fase previa al aviso), `host.event.diagnosed`, `host.event.disposition.applied`, `host.event.resolved` y `host.event.recovered`.
- El aviso se confirmó con una sola acción nativa por estado de espera; no hubo reintentos.

## 4. Incidencias y pendientes

- **Incidencia de preparación:** el paquete de build copió el mod compilado en la carpeta real `Mods/Pelican4Ever` pese a indicar otra ruta. Se restauraron `Pelican4Ever.dll`, `Pelican4Ever.Core.dll` y su `.pdb` desde las copias `pre-0.6.0-20261210T0548`, con SHA-256 coincidente. La partida real no se tocó.
- **Admisión con cliente real (2026-12-10, posterior al informe inicial):** verificada con un cliente SMAPI conectado por el puente de Voyager al host de laboratorio. El rollover se ejecutó con 1 peer conectado: el host guardó y respaldó, pidió el cierre ordenado del peer, avanzó el día, confirmó el aviso del terremoto por la vía nativa y recuperó la capacidad `Rollover`. Tras la recuperación, el cliente volvió a entrar (`worldReady: true`, perfil `multiplayer_client`) y el host publicó 2 jugadores en línea. La copia del día nuevo quedó en `P4E2702Lab_449617596_20261210_223355_538` (`Kind: Daily`, `TotalGameDays: 30`, `GameDate: summer 3, Year 1`). La automatización del menú vive en `tools/lab_join_pelican.py` del proyecto Voyager (PR #24).
- **Pendiente:** variante de ataque animal con una partida que tenga un gallinero con más animales que huecos.
- **Pendiente:** resto de eventos del catálogo (Centro Cívico, Clint, Marnie, Demetrius, Willy, tablón de encargos, Abuelo) y sus dueños de control.
