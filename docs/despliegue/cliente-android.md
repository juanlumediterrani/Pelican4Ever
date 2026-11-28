# Cliente en Android (solo modo cliente)

> **Solo modo cliente:** Android está soportado únicamente para conectarse como **jugador cliente** a un servidor Pelican 4Ever existente (alojado en PC o en un VPS Linux). No está soportado ejecutar el anfitrión/servidor desde Android.

Guía breve para instalar y conectar Pelican 4Ever en Android. Para el flujo general de emparejamiento, comandos dentro del juego y resolución de problemas comunes, consulta también [Modo cliente](cliente.md) y [Servidor preview](../servidor-preview.md).

---

## 1. Entorno probado y requisitos

| Elemento | Versión probada / requisito |
| --- | --- |
| Stardew Valley (Android) | **1.6.15.3** (`com.chucklefish.stardewvalley`, `arm64-v8a`) |
| Lanzador SMAPI Android (NRTnarathip) | **SMAPI Launcher v1.1.7** (`abc.smapi.gameloader`, build `1782643058`) |
| Núcleo SMAPI Android (NRTnarathip) | **SMAPI v4.3.2.1** (build `1762834431`) |
| Pelican 4Ever | **0.5.4+** (serie vigente en `Pelican4Ever/manifest.json`; mínimo compatible en [ADR-0012](../adr/0012-client-version-compatibility-and-branching.md)) |
| Modpack | Las mismas versiones exactas que tenga el servidor |

---

## 2. Instalación paso a paso

1. Instala **Stardew Valley 1.6.15.3** y **SMAPI Launcher v1.1.7** (`abc.smapi.gameloader`), ábrelo para conceder permisos y deja que complete el clonado inicial del juego base.
2. Descarga el ZIP del núcleo **SMAPI v4.3.2.1** y asegúrate de que su nombre **contenga exactamente `SMAPI-Android`** (si lo bajas de GitHub como `SMAPI-4.3.2.1-.1762834431.zip`, **renómbralo a `SMAPI-Android-4.3.2.1.zip`**; de lo contrario, el botón **Install SMAPI Zip** del lanzador lo rechazará pidiendo «una versión correcta de SMAPI»). Selecciónalo desde `Descargas` locales (no desde *Recientes* o la nube) usando **Install SMAPI Zip**.
3. Copia la carpeta `Pelican4Ever` y el resto del modpack exigido por el servidor dentro de la carpeta de mods del lanzador:
   ```text
   /sdcard/Android/data/abc.smapi.gameloader/files/Mods/
   ```
   Comprueba que queda `.../Mods/Pelican4Ever/manifest.json` (una carpeta por mod).
3. **Ajuste obligatorio de `SpaceCore` en Android:**
   - Instala el fork para Android de NRTnarathip (**`SpaceCore 1.28.4-nrt.3`**).
   - Abre su archivo `manifest.json` y cambia `"Version"` a **`"1.28.4"`** (sin el sufijo `-nrt.3`) para que coincida exactamente con la versión que el servidor valida en `RequiredClientMods`.
4. **No copies el `config.json` del servidor:** si existe alguno de servidor, bórralo y deja que SMAPI genere la configuración por defecto del cliente. Las opciones exclusivas de anfitrión (`AutoHostSaveName`, `RestartExitsProcess`, `HeadlessRendering`) no aplican en cliente.

---

## 3. Arranque, conexión e identidad

1. Inicia el juego desde **SMAPI Launcher**. A partir de la versión **0.5.4**, Pelican 4Ever incluye compatibilidad específica para Android (`AndroidMenuCompat` por reflexión para `CarpenterMenu` y `PurchaseAnimalsMenu`, desbloqueo de `Game1.UnlockedMultiplayer` y salto del splash inicial en `TitleMenu`).
2. En el menú principal entra en **Cooperativo → Unirse a partida LAN** (*Conexión Directa*) e introduce la **IP y puerto** del servidor (`24642` por defecto).
3. En el primer intento, el mod genera tu par de claves ECDSA P-256 en:
   ```text
   /sdcard/Android/data/abc.smapi.gameloader/files/Mods/Pelican4Ever/data/device_key.json
   ```
   y muestra tu **huella pública corta** (12 hexadecimales) para pedir la aprobación al anfitrión, igual que en [cliente.md](cliente.md).

### Personaje nuevo vs. mismo personaje que en PC

- **Personaje independiente en Android:** arranca sin copiar claves previas para generar una huella propia y solicita su aprobación al anfitrión.
- **Mismo personaje que en PC:** copia `Mods/Pelican4Ever/data/device_key.json` (y `client_token.json` si está presente) desde tu PC a Android. **No conectes el PC y el móvil a la vez** usando la misma identidad/ranura.

---

## 4. Registro de SMAPI y problemas frecuentes en Android

- **Log de SMAPI:** `/sdcard/Android/data/abc.smapi.gameloader/files/ErrorLogs/SMAPI-latest.txt`.
- **Expulsión al entrar por `SpaceCore`:** confirma que el `manifest.json` de `SpaceCore` declara `"Version": "1.28.4"` y no `"1.28.4-nrt.3"`.
- **Diferencias de versión del modpack o de Pelican 4Ever:** el servidor exige versión exacta en `RequiredClientMods` y compatibilidad mínima para Pelican 4Ever (ver [ADR-0012](../adr/0012-client-version-compatibility-and-branching.md)).

---

## 5. Referencias y descargas oficiales

| Componente | Referencia / Descarga |
| --- | --- |
| **SMAPI Launcher v1.1.7** (`abc.smapi.gameloader`, NRTnarathip) | [Releases en GitHub](https://github.com/NRTnarathip/SMAPILoader/releases) · [`SMAPI-Launcher-v1.1.7.apk`](https://github.com/NRTnarathip/SMAPILoader/releases/download/1.1.7/SMAPI-Launcher-v1.1.7.apk) |
| **Núcleo SMAPI Android v4.3.2.1** (NRTnarathip) | [Repositorio](https://github.com/NRTnarathip/SMAPI-Android-1.6) · [Releases](https://github.com/NRTnarathip/SMAPI-Android-1.6/releases) · [`SMAPI-4.3.2.1-.1762834431.zip`](https://github.com/NRTnarathip/SMAPI-Android-1.6/releases/download/SMAPI-4.3.2.1-%281762834431%29/SMAPI-4.3.2.1-.1762834431.zip) |
| **SpaceCore Android (`1.28.4-nrt.3`)** (NRTnarathip) | [Releases en GitHub](https://github.com/NRTnarathip/StardewValleyMods-Android/releases) · [`SpaceCore.1.28.4-nrt.3.zip`](https://github.com/NRTnarathip/StardewValleyMods-Android/releases/download/SpaceCore/1.28.4-nrt.3/SpaceCore.1.28.4-nrt.3.zip) |
| **Pelican 4Ever** | [Releases en GitHub](https://github.com/juanlumediterrani/Pelican4Ever/releases) · [Nexus Mods](https://www.nexusmods.com/stardewvalley/mods/55393) |
