# Android Client Guide (client mode only)

> **Client mode only:** Android is supported solely for connecting as a **client player** to an existing Pelican 4Ever server (hosted on PC or a Linux VPS). Running a host/server on Android is not supported.

Short guide to install and connect Pelican 4Ever on Android. For the general device-pairing flow, in-game commands, and shared troubleshooting, also see [Client mode](cliente.en.md) and [Preview server](../servidor-preview.en.md).

---

## 1. Tested Environment and Requirements

| Item | Tested version / requirement |
| --- | --- |
| Stardew Valley (Android) | **1.6.15.3** (`com.chucklefish.stardewvalley`, `arm64-v8a`) |
| SMAPI Android Launcher (NRTnarathip) | **SMAPI Launcher v1.1.7** (`abc.smapi.gameloader`, build `1782643058`) |
| SMAPI Android Core (NRTnarathip) | **SMAPI v4.3.2.1** (build `1762834431`) |
| Pelican 4Ever | **0.5.4+** (current series in `Pelican4Ever/manifest.json`; minimum compatible version in [ADR-0012](../adr/0012-client-version-compatibility-and-branching.md)) |
| Modpack | The exact same versions the server runs |

---

## 2. Step-by-Step Installation

1. Install **Stardew Valley 1.6.15.3** and **SMAPI Launcher v1.1.7** (`abc.smapi.gameloader`), open it to grant storage permissions, and let it finish the initial game cloning step.
2. Download the **SMAPI v4.3.2.1** core ZIP and make sure its filename **literally contains `SMAPI-Android`** (if downloaded from GitHub as `SMAPI-4.3.2.1-.1762834431.zip`, **rename it to `SMAPI-Android-4.3.2.1.zip`**; otherwise **Install SMAPI Zip** will reject it asking for a valid SMAPI file). Pick it from local `Downloads` (not *Recents* or cloud providers) via **Install SMAPI Zip**.
3. Copy the `Pelican4Ever` folder and the rest of the modpack required by the server into the launcher's `Mods/` directory:
   ```text
   /sdcard/Android/data/abc.smapi.gameloader/files/Mods/
   ```
   Verify that `.../Mods/Pelican4Ever/manifest.json` exists (one folder per mod).
3. **Mandatory `SpaceCore` adjustment on Android:**
   - Install NRTnarathip's Android fork (**`SpaceCore 1.28.4-nrt.3`**).
   - Open its `manifest.json` and change `"Version"` to **`"1.28.4"`** (without the `-nrt.3` suffix) so it matches the exact version validated by the server in `RequiredClientMods`.
4. **Do not copy the server's `config.json`:** if one from a server is present, delete it and let SMAPI generate the default client configuration. Host-only options (`AutoHostSaveName`, `RestartExitsProcess`, `HeadlessRendering`) do not apply on a client.

---

## 3. Launch, Connection, and Identity

1. Launch the game from **SMAPI Launcher**. Starting in **0.5.4**, Pelican 4Ever includes built-in Android compatibility (`AndroidMenuCompat` reflection wrappers for `CarpenterMenu` and `PurchaseAnimalsMenu`, unlocking `Game1.UnlockedMultiplayer`, and skipping the initial `TitleMenu` splash).
2. In the main menu go to **Co-op → Join LAN Game** (*Direct Connection*) and enter the server's **IP and port** (`24642` by default).
3. On your first connection attempt, the mod generates your ECDSA P-256 key pair at:
   ```text
   /sdcard/Android/data/abc.smapi.gameloader/files/Mods/Pelican4Ever/data/device_key.json
   ```
   and displays your **short public fingerprint** (12 hex characters) to request host approval, just as described in [cliente.en.md](cliente.en.md).

### New Character vs. Sharing Your PC Character

- **Independent Android character:** launch without copying existing keys to generate a new fingerprint and request host approval.
- **Same character as on PC:** copy `Mods/Pelican4Ever/data/device_key.json` (and `client_token.json` if present) from your PC to Android. **Do not connect PC and mobile at the same time** using the same identity/slot.

---

## 4. SMAPI Log and Common Android Issues

- **SMAPI log:** `/sdcard/Android/data/abc.smapi.gameloader/files/ErrorLogs/SMAPI-latest.txt`.
- **Kicked on join because of `SpaceCore`:** verify that `SpaceCore`'s `manifest.json` declares `"Version": "1.28.4"` rather than `"1.28.4-nrt.3"`.
- **Modpack or Pelican 4Ever version mismatch:** the server requires exact versions for `RequiredClientMods` and checks the minimum compatible client version for Pelican 4Ever (see [ADR-0012](../adr/0012-client-version-compatibility-and-branching.md)).

---

## 5. References and Downloads

| Component | Reference / Download |
| --- | --- |
| **SMAPI Launcher v1.1.7** (`abc.smapi.gameloader`, NRTnarathip) | [GitHub Releases](https://github.com/NRTnarathip/SMAPILoader/releases) · [`SMAPI-Launcher-v1.1.7.apk`](https://github.com/NRTnarathip/SMAPILoader/releases/download/1.1.7/SMAPI-Launcher-v1.1.7.apk) |
| **SMAPI Android Core v4.3.2.1** (NRTnarathip) | [Repository](https://github.com/NRTnarathip/SMAPI-Android-1.6) · [Releases](https://github.com/NRTnarathip/SMAPI-Android-1.6/releases) · [`SMAPI-4.3.2.1-.1762834431.zip`](https://github.com/NRTnarathip/SMAPI-Android-1.6/releases/download/SMAPI-4.3.2.1-%281762834431%29/SMAPI-4.3.2.1-.1762834431.zip) |
| **SpaceCore Android (`1.28.4-nrt.3`)** (NRTnarathip) | [GitHub Releases](https://github.com/NRTnarathip/StardewValleyMods-Android/releases) · [`SpaceCore.1.28.4-nrt.3.zip`](https://github.com/NRTnarathip/StardewValleyMods-Android/releases/download/SpaceCore/1.28.4-nrt.3/SpaceCore.1.28.4-nrt.3.zip) |
| **Pelican 4Ever** | [GitHub Releases](https://github.com/juanlumediterrani/Pelican4Ever/releases) · [Nexus Mods](https://www.nexusmods.com/stardewvalley/mods/55393) |
