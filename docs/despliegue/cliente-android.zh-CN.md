# Android 客户端指南（仅限客户端模式）

> **仅限客户端模式：** Android 仅支持作为**客户端玩家**连接到现有的 Pelican 4Ever 服务器（托管在 PC 或 Linux VPS 上）。不支持在 Android 设备上运行主机/服务器模式。

在 Android 上安装与连接 Pelican 4Ever 的简明指南。关于通用的设备配对流程、游戏内命令和常见故障排查，请同时参考[客户端模式](cliente.zh-CN.md)和[preview 服务器](../servidor-preview.zh-CN.md)。

---

## 1. 已验证环境与要求

| 项目 | 已验证版本 / 要求 |
| --- | --- |
| Stardew Valley（Android） | **1.6.15.3**（`com.chucklefish.stardewvalley`，`arm64-v8a`） |
| SMAPI Android 启动器（NRTnarathip） | **SMAPI Launcher v1.1.7**（`abc.smapi.gameloader`，构建号 `1782643058`） |
| SMAPI Android 核心（NRTnarathip） | **SMAPI v4.3.2.1**（构建号 `1762834431`） |
| Pelican 4Ever | **0.5.4+**（当前系列见 `Pelican4Ever/manifest.json`；最低兼容客户端版本见 [ADR-0012](../adr/0012-client-version-compatibility-and-branching.md)） |
| 模组包 | 与服务器完全相同的精确版本 |

---

## 2. 分步安装

1. 安装 **Stardew Valley 1.6.15.3** 与 **SMAPI Launcher v1.1.7**（`abc.smapi.gameloader`），打开启动器授予存储权限并等待完成基础游戏的首次克隆初始化。
2. 下载 **SMAPI v4.3.2.1** 核心 ZIP，并确保文件名中**严格包含 `SMAPI-Android`**（如果直接从 GitHub 下载得到 `SMAPI-4.3.2.1-.1762834431.zip`，请先**重命名为 `SMAPI-Android-4.3.2.1.zip`**，否则点击 **Install SMAPI Zip** 时会被拒绝并提示选择正确的 SMAPI 文件）。通过 **Install SMAPI Zip** 从本地 `Download` 目录选取（不要从“最近”或云盘中选取）。
3. 将 `Pelican4Ever` 文件夹以及服务器所需的其余模组包复制到启动器的 `Mods/` 目录：
   ```text
   /sdcard/Android/data/abc.smapi.gameloader/files/Mods/
   ```
   确认存在 `.../Mods/Pelican4Ever/manifest.json`（每个模组一个文件夹）。
3. **Android 端 `SpaceCore` 的必要调整：**
   - 安装 NRTnarathip 的 Android 分支（**`SpaceCore 1.28.4-nrt.3`**）。
   - 打开其 `manifest.json`，将 `"Version"` 修改为 **`"1.28.4"`**（去掉 `-nrt.3` 后缀），使其与服务器在 `RequiredClientMods` 中校验的版本完全一致。
4. **不要复制服务器的 `config.json`：** 如果存在主机配置文件，请删除并让 SMAPI 自动生成客户端默认配置。仅主机选项（`AutoHostSaveName`、`RestartExitsProcess`、`HeadlessRendering`）在客户端不生效。

---

## 3. 启动、连接与身份密钥

1. 通过 **SMAPI Launcher** 启动游戏。从 **0.5.4** 版本起，Pelican 4Ever 已内置 Android 兼容支持（通过 `AndroidMenuCompat` 反射访问 `CarpenterMenu` 和 `PurchaseAnimalsMenu` 成员、自动解锁 `Game1.UnlockedMultiplayer` 并跳过 `TitleMenu` 初始开屏）。
2. 在主菜单进入**合作 → 加入局域网游戏**（*直接连接*），输入服务器的 **IP 和端口**（默认 `24642`）。
3. 首次尝试连接时，模组会在以下路径生成你的 ECDSA P-256 密钥对：
   ```text
   /sdcard/Android/data/abc.smapi.gameloader/files/Mods/Pelican4Ever/data/device_key.json
   ```
   并显示你的**短公钥指纹**（12 位十六进制字符），按[cliente.zh-CN.md](cliente.zh-CN.md)中的流程向主机申请批准即可。

### 新建角色 vs. 复用 PC 角色

- **在 Android 上使用独立角色：** 不复制旧密钥直接启动，生成新的设备指纹并向主机申请批准。
- **在手机上使用与 PC 相同的角色：** 将 PC 上的 `Mods/Pelican4Ever/data/device_key.json`（如有 `client_token.json` 也一并复制）复制到 Android 对应目录。**切勿同时在 PC 和手机上使用同一身份/槽位上线**。

---

## 4. SMAPI 日志与 Android 常见问题

- **SMAPI 日志路径：** `/sdcard/Android/data/abc.smapi.gameloader/files/ErrorLogs/SMAPI-latest.txt`。
- **进入时因 `SpaceCore` 被踢出：** 检查 `SpaceCore` 的 `manifest.json` 中声明的是 `"Version": "1.28.4"`，而不是 `"1.28.4-nrt.3"`。
- **模组包或 Pelican 4Ever 版本不匹配：** 服务器对 `RequiredClientMods` 要求精确版本一致，并对 Pelican 4Ever 校验最低兼容客户端版本（见 [ADR-0012](../adr/0012-client-version-compatibility-and-branching.md)）。

---

## 5. 参考链接与官方下载

| 组件 | 参考 / 下载 |
| --- | --- |
| **SMAPI Launcher v1.1.7**（`abc.smapi.gameloader`，NRTnarathip） | [GitHub Releases](https://github.com/NRTnarathip/SMAPILoader/releases) · [`SMAPI-Launcher-v1.1.7.apk`](https://github.com/NRTnarathip/SMAPILoader/releases/download/1.1.7/SMAPI-Launcher-v1.1.7.apk) |
| **SMAPI Android 核心 v4.3.2.1**（NRTnarathip） | [代码仓库](https://github.com/NRTnarathip/SMAPI-Android-1.6) · [Releases](https://github.com/NRTnarathip/SMAPI-Android-1.6/releases) · [`SMAPI-4.3.2.1-.1762834431.zip`](https://github.com/NRTnarathip/SMAPI-Android-1.6/releases/download/SMAPI-4.3.2.1-%281762834431%29/SMAPI-4.3.2.1-.1762834431.zip) |
| **SpaceCore Android（`1.28.4-nrt.3`）**（NRTnarathip） | [GitHub Releases](https://github.com/NRTnarathip/StardewValleyMods-Android/releases) · [`SpaceCore.1.28.4-nrt.3.zip`](https://github.com/NRTnarathip/StardewValleyMods-Android/releases/download/SpaceCore/1.28.4-nrt.3/SpaceCore.1.28.4-nrt.3.zip) |
| **Pelican 4Ever** | [GitHub Releases](https://github.com/juanlumediterrani/Pelican4Ever/releases) · [Nexus Mods](https://www.nexusmods.com/stardewvalley/mods/55393) |
