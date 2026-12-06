# ADR-0014: Co-residencia — propiedad compartida de la residencia y progreso individual

* **Estado:** Aceptado
* **Fecha:** 2026-12-04
* **Ámbito:** `Pelican4Ever.Core/World/{VisitorPermissionLogic,ResidenceInteriorLogic,ServerWorldState}.cs`, `Pelican4Ever.Core/Pets/PetAdoptionLogic.cs`, `Modules/{FarmSlotModule,VisitorGuardModule,ClientPetAdoptionModule,MailOrderModule,EconomyModule}.cs`
* **Versión objetivo:** 0.5.10 (Épica 29 de [`backlog.md`](../../backlog.md))
* **Amplía:** [ADR-0010](0010-scalable-residences-admission-queue.md) (residencias). Fija por escrito las reglas de la Épica 23, que hasta ahora solo estaban en el backlog y en [`design.md`](../../design.md) (`RF-26`..`RF-29`).

## Contexto

La Épica 23 (v0.3.2) introdujo la co-residencia: un Propietario (`OwnerId`) y como máximo un Inquilino (`TenantId`) por residencia. Sus reglas de producto vivían en `backlog.md` §23.0 y en `design.md`, sin ADR. Las pruebas con dos jugadores reales (2026-12-04) confirmaron que el inquilinato funciona y pidieron dos ajustes:

1. **Muebles de la casa.** El inquilino debe poder recolocar los muebles y objetos de `Pelican4Ever_Farm_XX_Home`, igual que el propietario. Vanilla no restringe los muebles por dueño (`Furniture.canBeRemoved` y `GameLocation.LowPriorityLeftClick` no consultan `Cabin.owner`), y `VisitorPermissionLogic.CanEdit` ya trata al `TenantId` como residente. En cambio, `FarmSlotModule.CleanAndArrangeResidenceInterior` se ejecuta en **cada entrada** a `_Home` (evento `Warped`, también en clientes). Con la casa sin mejorar (`upgradeLevel <= 0`), `RepositionResidenceFurniture` devuelve a su sitio de fábrica todo mueble que reconoce **por nombre** (`Table`, `Chair`, `TV`, `Bed`, `Plant`) en ciertas casillas o con cierta rotación. Así se deshacen colocaciones legítimas de cualquier residente.
2. **Mascotas.** La Épica 23 (Conflicto 5, `TASK-2307`) decidió que cada residente tuviera **su propia** mascota y su propio `PetBowl`. En la práctica, `ClientPetAdoptionModule` resuelve el dueño de la granja solo con `DoorAssignment.OwnerId`, y `PetAdoptionLogic.CanTriggerAdoptionEvent` exige `playerId == currentSlotOwnerId`. El inquilino nunca dispara la adopción. Se decide que las mascotas, como los animales de granja, sean **de la residencia**.

## Decisión

### 1. Matriz de propiedad entre Propietario e Inquilino

| Ámbito | Regla | Quién puede actuar |
| --- | --- | --- |
| Casa (`_Home`), muebles y objetos de interior | **Compartida** | Ambos colocan, recogen, rotan y mueven cualquier mueble u objeto, incluidas las camas, salvo la cama asignada al otro mientras duerme en ella |
| Mejoras de casa, bodega (`_Cellar`), cueva (`_Cave`), invernadero (`_Greenhouse`), anexos | **Compartida** | Ambos |
| Edificios de la parcela y sus anexos | **Compartida** | Ambos construyen, mejoran, pintan, mueven y demuelen (Robin, Mago y buzón) |
| Animales de granja | **Compartida** | Ambos compran (Marnie presencial y por buzón), venden, mudan de edificio y cuidan. El dinero de una venta va a la cartera de quien vende |
| Mascotas y cuencos (`PetBowl`) | **Compartida** | Ambos pueden construir el cuenco y disparar la adopción. La mascota es de la residencia, no del jugador que la adoptó |
| Gestión del inquilinato y privacidad (`AccessPolicy`, `VisitorsCanEdit`, `Friends`), liberar la parcela | **Exclusiva del Propietario** | Propietario (el inquilino solo puede marcharse) |
| Cartera, `Shipping Bin`, correo, paquetes postales | **Individual** | Cada jugador |
| Habilidades y XP, recetas, saciedad, energía y sueño | **Individual** | Cada jugador |
| Relaciones con NPC, colección del Insectario | **Individual** | Cada jugador |
| Progreso en minas: piso más profundo y ascensor | **Individual** | Cada jugador (ascensor personal de [ADR-0008](0008-skill-economy-rebalance.md); piso y ganancias propios en la ficha del jugador desde 0.5.9) |

Los mundos comunitarios de [`design.md`](../../design.md) §3 no cambian: Centro Cívico, Museo y Joja siguen siendo comunitarios. La **generación** de pisos de mina comparte estado de mundo (`netWorldState`); lo que es individual es el progreso del jugador (piso alcanzado y ascensor).

### 2. La residencia es la dueña, no el jugador

Lo compartido se resuelve con `DoorAssignment.IsResident(playerId)` (`OwnerId` o `TenantId`) y nunca con `OwnerId` a secas. Toda comprobación de propiedad compartida que hoy compare con `OwnerId`, `AnnexAssignment.OwnerId` o `Pelican4Ever.OwnerId` debe pasar por `IsResident` o por su equivalente replicado (`GetFarmOwnerId` / `GetFarmTenantId`).

### 3. El mod no recoloca muebles ya colocados por un residente

La reordenación automática de muebles de inicio solo puede ejecutarse **una vez por residencia**, al crear o regenerar su interior (`_Home` nueva o reparada). La marca de "ya ordenada" va en el `modData` de la casa y la escribe el host. No se ejecuta al entrar a la casa ni desde un cliente.

### 4. Mascotas de la residencia

- La mascota se vincula a la residencia (`FarmSlotId`) y a su cuenco. `PetAdoptionRecord.OwnerPlayerId` queda como registro de quién la adoptó, no como dueño.
- Si el inquilino se marcha o es expulsado, la mascota **se queda** en la residencia. Si el propietario libera la parcela con inquilino, la mascota pasa con la residencia al nuevo titular (traspaso de `TASK-2308`).
- Una residencia puede tener tantas mascotas como cuencos construidos, adopte quien adopte.

## Consecuencias

- Sustituye la regla de "mascota propia por residente" de `backlog.md` §23.0 Conflicto 5 y del criterio 3 de `TASK-2307`.
- `design.md` (`RF-28`, `RF-34` y §4.4) se alinea con esta matriz.
- `MinCompatibleClientVersion`: los cambios de adopción y de muebles corren en módulos `Both`. Hay que calcular el suelo con `scripts/calc_min_client_version.py` al cerrar la 0.5.10. Si un cliente antiguo pudiera recolocar muebles con la reordenación aún activa, el suelo debe subir a `0.5.10`.
- Las pruebas vivas de co-residencia (`TEST-2310`, `LIVE-2310`) amplían su alcance a muebles, venta de animales y mascotas compartidas.
