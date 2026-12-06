# Documentación de Pelican 4Ever

> **Para agentes de IA:** NO cargues `docs/` a ciegas. Entra siempre por [`AGENTS.md`](../AGENTS.md) en la raíz: define el enrutamiento condicional código → ADR, prohíbe leer `docs/archive/`, `docs/verifications/` y traducciones `*.en.md` / `*.zh-CN.md`, y fija el protocolo de *write-back*.

Índice de la documentación viva del proyecto. Lo que no aparece aquí (o está en
[`archive/`](archive/) / [`verifications/`](verifications/)) es histórico o evidencia fechada: informes de una fecha concreta, planes de una épica cerrada o procedimientos que ya han sido sustituidos por estas guías.

## Guías de despliegue

Cada guía existe en **español** (original), **inglés** (`*.en.md`) y **chino simplificado**
(`*.zh-CN.md`). Los nombres de fichero, comandos, claves de configuración y rutas se mantienen
idénticos en los tres idiomas.

| Guía | Idiomas | Para quién | Qué cubre |
| --- | --- | --- | --- |
| Anfitrión en un VPS | [ES](despliegue/host-vps.md) · [EN](despliegue/host-vps.en.md) · [中文](despliegue/host-vps.zh-CN.md) | Anfitrión | Servidor 24/7 en un VPS Linux: instalación, `Xvfb`, systemd, firewall, copias, actualizaciones y diagnóstico |
| Anfitrión en local | [ES](despliegue/host-local.md) · [EN](despliegue/host-local.en.md) · [中文](despliegue/host-local.zh-CN.md) | Anfitrión | Partida anfitriona en tu propio equipo: configuración, altas de jugadores |
| Modo cliente | [ES](despliegue/cliente.md) · [EN](despliegue/cliente.en.md) · [中文](despliegue/cliente.zh-CN.md) | Jugador | Instalar el mod, conectarse a un servidor, emparejamiento por huella, comandos de chat |
| Cliente Android *(solo cliente)* | [ES](despliegue/cliente-android.md) · [EN](despliegue/cliente-android.en.md) · [中文](despliegue/cliente-android.zh-CN.md) | Jugador (Android) | Instalación en Android (**solo modo cliente**), SMAPI `v4.3.2.1` (`SMAPI Launcher v1.1.7`), ajuste de `SpaceCore` y rutas de dispositivo |
| Servidor preview | [ES](servidor-preview.md) · [EN](servidor-preview.en.md) · [中文](servidor-preview.zh-CN.md) | Tester | Entrar en el **servidor oficial de pruebas**, con sus requisitos de modpack y la aprobación de dispositivo |

## Referencia

Cada documento de referencia existe en **español** (original), **inglés** (`*.en.md`) y **chino
simplificado** (`*.zh-CN.md`).

| Documento | Idiomas | Contenido |
| --- | --- | --- |
| Índice operativo del Brain | [ES](../AGENTS.md) | Punto de entrada para agentes de IA: enrutamiento condicional, rutas prohibidas y *write-back* |
| API de anfitrión | [ES](host-api.md) · [EN](host-api.en.md) · [中文](host-api.zh-CN.md) | API REST de anfitrión v1: rutas, autenticación, comandos remotos permitidos y sucesos |
| ADR | [índice](adr/) · [EN](adr/README.en.md) · [中文](adr/README.zh-CN.md) | Registros de decisiones de arquitectura (fuente única en español) |
| Arquitectura | [ES](../architecture.md) · [EN](../architecture.en.md) · [中文](../architecture.zh-CN.md) | Arquitectura técnica del sistema |
| Especificación del sistema (GSS) / Diseño | [ES](../design.md) · [EN](../design.en.md) · [中文](../design.zh-CN.md) | Especificación general del sistema (`RF`/`RNF`), subsistemas y reglas del mundo |
| Recortes canónicos de anexos | [ES](anexos-ventanas-recorte.md) | Tabla oficial 40×32 de los 8 tipos × 3 orientaciones (`North`/`East`/`South`) (**solo en español**) |
| Mapas TMX paralelos | [ES](mapas-tmx-paralelos.md) | Exportación a `.tmx` (Tiled) de la Granja Host, `Town`, puentes y anexos que el mod genera en memoria (**solo en español**) |
| Minas, Caverna y Volcán | [ES](minas-progreso-y-validacion.md) | Reglas multijugador del ascensor, cofres personales y reinicio cada 12 h (**solo en español**) |
| Pruebas de residencias y anexos | [ES](pruebas-residencias.md) | Comandos `p4e_farm_*` y guía de validación en vivo (**solo en español**) |
| Paridad de desbloqueo de recetas | [ES](backlog/recipe-unlock-parity.md) | Matriz de eventos, correo y fallbacks de recetas en multijugador (**solo en español**) |
| Backlog técnico | [ES](../backlog.md) | Hoja de ruta de desarrollo: épicas, tareas y su resolución (**solo en español**) |
| Pruebas vivas (agentes) | [ES](../live-agent-tests-backlog.md) | Batería de pruebas vivas y carga reproducibles por agentes autónomos (**solo en español**) |
| Pruebas con jugadores | [ES](../test-users-tasks.md) | Calibración y verificaciones visuales o interactivas con jugadores humanos (**solo en español**) |
| Cosmética del host | [ES](../agents/README.md) | Sprite del dragón y utilidades de pixel art (**solo en español**) |

## Panel web (fuera de `main` y `dev`)

El Dashboard web **no está** en `main` ni en `dev`: vive en la rama `feat/web-panel`, donde además
está refactorizado para servirse desde `assets/dashboard.html` en vez de una constante embebida en
el DLL. La API REST (`/api/v1/host/*` y `/api/*`) no depende del panel y sigue igual.

Para recuperar el panel:

```bash
git checkout feat/web-panel -- Pelican4Ever/assets/dashboard.html \
    Pelican4Ever.Core/Admin/AdminApiLogic.cs Pelican4Ever/Modules/AdminApiModule.cs \
    Pelican4Ever.Tests/AdminApiLogicTests.cs scripts/
```

## Reglas de la casa

- El juego es **Stardew Valley 1.6.15** en PC/Linux con **SMAPI 4.1+** (probado en `4.5.2`). En **Android (solo modo cliente)** está probado en **Stardew Valley 1.6.15.3** con **SMAPI v4.3.2.1** (**SMAPI Launcher v1.1.7**, fork NRTnarathip).
- El mod se llama **Pelican 4Ever** (`Pelican4Ever.SVRTMP`); la versión vigente se declara en [`Pelican4Ever/manifest.json`](../Pelican4Ever/manifest.json) y la compatibilidad mínima de cliente en [ADR-0012](adr/0012-client-version-compatibility-and-branching.md).
- El servidor expone **un solo puerto público**: UDP `24642`. La API de anfitrión (`8085`) se
  queda en loopback.
- `config.json` se **valida al arrancar**: si algo no cuadra, el mod no se registra (sin modo
  degradado para configuración; para parches Harmony de `Experience`, ver [ADR-0013](adr/0013-fail-closed-health-and-backup-contract.md) propuesto).
- El anfitrión es siempre un jugador local: **no existe modo servidor dedicado nativo**. La
  opción `DedicatedServerMode` no se usa en el código actual.
- Las versiones del modpack que exige el servidor son **exactas** (no *major.minor*). La del
  propio mod se compara por *major.minor* junto con `MinCompatibleClientVersion` ([ADR-0012](adr/0012-client-version-compatibility-and-branching.md)).
- La identidad de cada jugador es su **clave de dispositivo** (ECDSA P-256), no su IP: cambiar de
  IP no obliga a volver a emparejarse.

## Historial y verificaciones

Los documentos archivados están en [`archive/`](archive/) con una nota al principio de cada uno
explicando su estado. No los borres sin revisar: algunos contienen el detalle técnico (formatos de
datos, inventarios de bugs) que todavía no se ha trasplantado a las guías vivas.

Los protocolos e informes puntuales de verificación en vivo se guardan en [`verifications/`](verifications/). Ni `archive/` ni `verifications/` deben cargarse como verdad normativa por agentes (ver [`AGENTS.md`](../AGENTS.md)).
