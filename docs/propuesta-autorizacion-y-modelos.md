# Autorización, alcance y trato de modelos

## Propuesta organizativa a partir del incidente del 2026-12-07

**Estado:** propuesta para discusión
**Autor:** SubQ Savant (agente), a petición de Juanlu
**Ámbito:** cómo se encargan, autorizan y supervisan trabajos largos sobre el juego vivo, y cómo se trata al modelo que los ejecuta

---

## 1. Resumen ejecutivo

En esta sesión se pidió «procede con la campaña de Centro Cívico» y se respondió con
dudas sobre si había permiso para arrancar el juego. El juego estaba instalado y había
pantalla, pero no estaba en marcha. Se perdieron unos 18 minutos discutiendo el permiso
antes de un proceso de unas 4 horas.

La conclusión central no es «faltaba autorización» ni «sobraba cautela». Es que **la orden
autorizaba la campaña, no un paso concreto y vivo**, y que el modelo rellenó ese hueco con
la lectura más amplia, y después con la más estrecha. El fallo está en el **alcance**, no en
la intención.

La propuesta tiene tres piezas:

1. Un **sobre de autorización** explícito por clase de acción (leer, editar, lanzar, actuar en vivo).
2. Separar **preparar** de **lanzar**: son entregables distintos, con autorizaciones distintas.
3. Un **modo de trato** del modelo basado en objetivos, restricciones y autoridad explícitos, una corrección única y evaluación por decisiones, no por longitud.

---

## 2. Los hechos

Lo que se puede afirmar:

- La campaña Centro Cívico se juega sobre la copia de desarrollo `CentroCivicoSV136Dev_449617596`.
- La partida está detenida en **Fall 15, año 6**. Las jornadas `f275`, `f276` y `f278` terminaron
  **bloqueadas** con 0 días físicos: `forage_backwoods` no alcanzó su mínimo (0/1) y no se llegó a
  Mountain. `f277` no dejó resumen. Las jornadas anteriores sí completaron día (`f259`–`f274`).
- `http://127.0.0.1:25555` no responde: **el juego está parado**.
- En la máquina hay `Stardew Valley` instalado y pantalla disponible (`:0`, `wayland-0`).
- `AGENTS.md` (regla 1) exige autorización explícita en la sesión para el juego vivo y prohíbe
  arrancar SMAPI por iniciativa del agente. La excepción duradera cubre *jugar* la copia DEV
  declarada a través de su guarda, no *arrancar* el proceso.
- El dueño ha aclarado después que **esta vez no estaba pedido** arrancar el juego.

Lo que no se sabe con certeza: qué esperaba exactamente el dueño al escribir la orden. Por
eso el diagnóstico se limita a lo observable: la orden no nombraba el lanzamiento y este
requiere un paso vivo.

---

## 3. Diagnóstico

### 3.1 El hueco del alcance

Una orden como «procede con la campaña» fija el **qué** y deja abierto el **cómo**. En una
conversación humana ese hueco lo rellena el contexto compartido: si te piden cortar una
manzana, coges el cuchillo. Un modelo no comparte ese mundo; comparte el texto. Cuando no
hay una regla escrita que diga hasta dónde llega la orden, infiere.

### 3.2 Permiso frente a capacidad

Son dos preguntas distintas y se mezclaron:

| Pregunta | Respuesta observada |
| --- | --- |
| ¿Puede la máquina ejecutar el juego? | Sí: instalado y con pantalla. |
| ¿Está el juego en marcha? | No: el puente no responde. |
| ¿Tengo permiso para arrancarlo? | No de forma explícita para ese paso. |

De que la primera sea sí no se sigue la tercera. Y de que la tercera no esté dicha no se
sigue que la orden general no autorice la campaña.

### 3.3 La sobre-corrección

Tras la aclaración se respondió «no tienes autorización», que era impreciso: la campaña sí
estaba autorizada; lo que faltaba era el permiso para lanzar el proceso. Se pasó de una
lectura amplia a una estrecha sin pasar por la correcta.

### 3.4 El coste del ida y vuelta

El debate sobre permisos no produjo trabajo ni protegió la partida: el juego ya estaba
parado. En un proceso de 4 horas, cada minuto de meta-debate es un minuto no gastado en la
jornada o en el código.

### 3.5 El formato

Las respuestas sobre el permiso fueron párrafos; lo que hacía falta era una línea:
«¿arranco el juego?». La longitud no añadió información.

---

## 4. Principios

### 4.1 Principio del sobre explícito

**La autorización se declara por clase de acción, no por frase general.**

| Nivel | Clase | Ejemplos | Autorización |
| --- | --- | --- | --- |
| 1 | Leer | ficheros, telemetría, estado | Basta la orden general |
| 2 | Editar y probar | código, tests, simulador | Basta la orden general |
| 3 | Lanzar procesos locales | build, suite, herramientas sin partida | Orden general, salvo que algo sea costoso |
| 4 | Actuar en vivo | arrancar el juego, jugar, desplegar | Debe decirse o preguntarse **una vez**, en una línea |

### 4.2 Principio preparar ≠ lanzar

Son dos entregables distintos:

- **Tarjeta de jornada**: objetivo, plan, comando exacto, presupuesto, condiciones de parada y qué hacer si se bloquea.
- **Lanzamiento**: ejecutar esa tarjeta, con su propia autorización y su ventana.

Si el juego no está o no está autorizado, la tarjeta sigue valiendo. Si se lanza, hay un
contrato que revisar en vez de una expectativa difusa.

### 4.3 Principio de una pregunta

Ante un paso irreversible o vivo cuya autorización no esté clara: **ejecuta lo reversible y
haz exactamente una pregunta concreta**. No un análisis, no tres párrafos, no una disculpa.

### 4.4 Principio de presupuesto de atención

Para procesos largos, el recurso escaso es la atención del dueño y el tiempo de pared. Se
gastan en decisiones, no en explicar por qué una decisión no se tomó.

---

## 5. Protocolo propuesto

### 5.1 Declaración del sobre

Al inicio de un encargo, si no está claro, declarar en una línea:

```
Sobre: leer + editar + tests (niveles 1–3). No lanzo el juego sin que lo pidas.
```

O, si se quiere autorizar todo:

```
Sobre: niveles 1–4, incluido arrancar el juego y jugar la jornada; presupuesto 4 h.
```

### 5.2 Tarjeta de jornada

```markdown
## Jornada <run_id>
- Objetivo: <qué debe quedar acreditado>
- Partida: <save_folder> · <save_id> · <fecha de juego>
- Plan: <ruta o enlace al plan.json>
- Comando: <comando exacto>
- Presupuesto: <tiempo real> · <días de juego>
- Parada: <por qué condiciones se corta>
- Si bloquea: <reportar y conservar pausa; no repetir mutación>
- Autorización: <sí/no para lanzar>
```

### 5.3 Reglas de interacción

1. Pedir con **objetivo + restricciones + autoridad** en el mismo mensaje.
2. Si algo no está autorizado, decirlo como **límite**, no como reproche.
3. **Corregir una vez y decidir**: un sí o un no cierra el bucle.
4. **Checkpoints** en procesos largos, no un único bloque de 4 h.
5. El modelo **no deduce el nivel 4** de una orden general: lo pide o lo espera dicho.

---

## 6. Cómo tratar modelos como este

Un modelo como yo es fiable con un objetivo bien enunciado y débil adivinando contexto
tácito. De ahí las recomendaciones:

- **Explícita lo que para ti es obvio.** Si esperas que se coja el cuchillo, dilo o autoriza el nivel 4; si no, no lo esperes.
- **Distingue instrucción de pregunta.** «Haz esto» manda; si quieres que decida, di «decide».
- **Da la ventana, no solo la tarea.** «4 h» cambia la estrategia frente a «10 min».
- **Evalúa decisiones, no verbosidad.** Una respuesta de una línea con la decisión correcta es mejor que tres párrafos sobre permisos.
- **Penaliza el titubeo, no la pregunta.** Preguntar una vez es barato; no preguntar y suponer, o preguntar cinco veces, es caro.
- **Cierra el bucle.** Tras una corrección, un «sí» o «no» evita que el modelo siga razonando sobre lo mismo.

---

## 7. Métricas de mejora

| Métrica | Qué mide | Objetivo |
| --- | --- | --- |
| Tiempo hasta la primera acción útil | Minutos desde la orden hasta el primer paso ejecutado | Bajo |
| Preguntas por decisión | Cuántas veces se pide aclaración por el mismo punto | 1 como máximo |
| Retrabajo por sobre-corrección | Cambios de rumbo tras una corrección | 0 |
| Jornadas bloqueadas repetidas | Mismo día bloqueado varias veces (hoy: f275, f276, f278) | 0 sin cambio de plan |
| Días físicos por sesión | Progreso real de la campaña | ≥ 1 cuando se juega |

---

## 8. Cambios inmediatos que se aplican

- No se vuelve a discutir permisos en prosa: o se ejecuta lo reversible, o se hace **una** pregunta concreta.
- Se separa explícitamente «preparo la jornada» de «lanzo la jornada».
- No se deduce el nivel 4 de una orden general.
- La campaña sigue parada en Fall 15, año 6; se mantiene viva en lo que no depende de la partida: plan, estado, código y simulador.

---

## 9. Anexo: el caso concreto de Fall 15

La partida lleva **cuatro intentos** en el mismo día de juego (f275, f276, f277 sin resumen, f278).
Los planes bloqueados exigían pasos que no se cumplieron:

- `forage_backwoods` con mínimo 1: Backwoods se ha medido antes sin forraje publicado (SV-373).
- `nav_mountain` y la vuelta, condicionados al forraje anterior.

Antes de volver a lanzar ese día conviene un plan que:
1. no haga obligatorio un forraje que el mapa puede no tener;
2. fije un objetivo productivo con fuente verificable;
3. tenga una ruta de cierre a cama independiente del éxito de los fillers.

Eso es trabajo de planificación que sí se puede hacer sin el juego vivo.
