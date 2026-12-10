using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using Lidgren.Network;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Netcode;
using Pelican4Ever.Core.Admin;
using Pelican4Ever.Core.Networking;
using Pelican4Ever.Core.Players;
using Pelican4Ever.Core.Security;
using Pelican4Ever.Framework;
using Pelican4Ever.Models;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Network;
using StardewValley.SaveSerialization;

namespace Pelican4Ever.Modules
{
    /// <summary>
    /// Módulo de seguridad, emparejamiento asimétrico ECDSA P-256 (<c>P4E\x02</c>) y protección contra usurpación de personajes.
    /// </summary>
    public sealed class ClientSecurityModule : IModule
    {
        private const string PairingSidecarFileName = "pelican4ever_pairing.json";
        private const int MaxRecentAttempts = 25;
        private static readonly ServerChallengeManager serverChallenges = new();
        private sealed class VerifiedConnection
        {
            public string Fingerprint { get; init; } = string.Empty;
            public byte[] PublicKeySpki { get; init; } = Array.Empty<byte>();
        }
        private static readonly ConditionalWeakTable<NetConnection, VerifiedConnection> verifiedConnections = new();

        private static ModContext? context;
        private static readonly Dictionary<long, string> playerRemoteIps = new();
        private static readonly List<RecentConnectionAttempt> recentConnectionAttempts = new();
        private static readonly Dictionary<string, DateTimeOffset> lastBlockedLogByIp = new(StringComparer.OrdinalIgnoreCase);
        private static readonly List<UnpairedHandshakeObservation> recentUnpairedObservations = new();

        public string Name => "ClientSecurity";

        public ModuleSide Side => ModuleSide.Both;

        /// <summary>Cola de admisión y reservas de reconexión del servidor (TASK-2402).</summary>
        public static AdmissionLogic Admission { get; } = new();

        private sealed record QueuedConnectionCallbacks(
            GameServer GameServer,
            string UserId,
            Action<OutgoingMessage> SendMessage);

        private static readonly Dictionary<string, QueuedConnectionCallbacks> queuedCallbacks = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, long> connectionToPlayerId = new(StringComparer.Ordinal);
        private static readonly Dictionary<long, string> playerToConnectionId = new();
        private static readonly Dictionary<long, DisconnectClassification> pendingPlayerDisconnectClassifications = new();
        private static readonly Dictionary<string, long> pendingUnclaimedOffers = new(StringComparer.Ordinal);

        public static void MarkPlayerDisconnectClassification(long playerId, DisconnectClassification classification)
        {
            if (playerId == 0)
                return;
            pendingPlayerDisconnectClassifications[playerId] = classification;
        }

        public static void MarkAllActiveDisconnectClassification(DisconnectClassification classification)
        {
            foreach (long playerId in playerToConnectionId.Keys)
            {
                pendingPlayerDisconnectClassifications[playerId] = classification;
            }
        }

        public void Register(ModContext ctx)
        {
            context = ctx;

            // Inicializar o verificar identidad del cliente local
            ClientIdentity.Initialize(ctx.Helper, ctx.Monitor);
            if (!string.IsNullOrEmpty(ClientIdentity.DeviceFingerprint))
            {
                string shortFp = ClientIdentity.DeviceFingerprint.Length >= 12
                    ? ClientIdentity.DeviceFingerprint[..12]
                    : ClientIdentity.DeviceFingerprint;
                ctx.Monitor.Log($"[ClientSecurity] Huella ECDSA del dispositivo: {shortFp} (completa en data/device_key.json).", LogLevel.Info);
            }
            Admission.Configure(
                ctx.Config.EffectiveMaxConcurrentPlayers,
                ctx.Config.AdmissionQueueCapacity,
                ctx.Config.ReconnectGraceMinutes,
                ctx.Config.ExtendedConcurrency);

            // Eventos de ciclo de vida y multijugador
            ctx.Helper.Events.GameLoop.SaveLoaded += OnSaveLoaded;
            ctx.Helper.Events.GameLoop.ReturnedToTitle += OnReturnedToTitle;
            ctx.Helper.Events.GameLoop.UpdateTicked += OnUpdateTicked;
            ctx.Helper.Events.Specialized.UnvalidatedUpdateTicked += OnUnvalidatedUpdateTicked;
            ctx.Helper.Events.Multiplayer.PeerDisconnected += OnPeerDisconnected;

            // Comandos de consola de administración en el host
            ctx.AddCommand("p4e_claim_list", "Lista los peones registrados y su estado de posesión/huella/Discord.", OnConsoleClaimList);
            ctx.AddCommand("p4e_claim_reset", "Libera la posesión de un peón para que pueda ser reclamado de nuevo: p4e_claim_reset <nombre_o_id>", OnConsoleClaimReset);
            ctx.AddCommand("p4e_pair_list", "Lista los dispositivos ECDSA autorizados y conexiones recientes bloqueadas.", OnConsolePairList);
            ctx.AddCommand("p4e_pair_approve", "Aprueba manualmente un dispositivo observado por su huella: p4e_pair_approve <huella> [alias_o_peon]", OnConsolePairApprove);
            ctx.AddCommand("p4e_migrate_player", "Migra explícitamente un peón existente al nuevo dispositivo con respaldo verificable: p4e_migrate_player <huella_o_alias> <peon_o_nombre>", OnConsoleMigratePlayer);
            ctx.AddCommand("p4e_device_link", "Vincula un dispositivo adicional (observado o autorizado) a un peón sin revocar los existentes: p4e_device_link <huella_o_prefijo> <peon_o_nombre>", OnConsoleDeviceLink);
            ctx.AddCommand("p4e_device_unlink", "Desvincula y revoca un dispositivo concreto de su peón: p4e_device_unlink <huella_o_prefijo>", OnConsoleDeviceUnlink);
            ctx.AddCommand("p4e_device_list", "Lista los dispositivos activos vinculados a un peón: p4e_device_list <peon_o_nombre>", OnConsoleDeviceList);
            ctx.AddCommand("p4e_pair_revoke", "Revoca un dispositivo emparejado o desvincula un jugador: p4e_pair_revoke <huella_alias_discord_o_id>", OnConsolePairRevoke);
            ctx.AddCommand("p4e_probation_status", "Lista cupos de admisión (2 máx. en observación inicial), dispositivos en observación/vigilancia y lista negra.", OnConsoleProbationStatus);
            ctx.AddCommand("p4e_probation_admit", "Admite un dispositivo observado en #pelican-gate (15m iniciales): p4e_probation_admit <discord_id> <alias> <huella>", OnConsoleProbationAdmit);
            ctx.AddCommand("p4e_probation_watch", "Pasa un dispositivo de observación inicial (15m) a vigilancia (2h), liberando hueco: p4e_probation_watch <objetivo>", OnConsoleProbationWatch);
            ctx.AddCommand("p4e_probation_graduate", "Gradúa un dispositivo tras observación/vigilancia: p4e_probation_graduate <huella_o_alias_o_discord>", OnConsoleProbationGraduate);
            ctx.AddCommand("p4e_probation_blacklist", "Añade permanentemente a lista negra, revoca acceso y expulsa: p4e_probation_blacklist <objetivo> <motivo...>", OnConsoleProbationBlacklist);
            ctx.AddCommand("p4e_blacklist_remove", "Retira una entrada de la lista negra (solo propietario): p4e_blacklist_remove <huella_o_alias_o_discord>", OnConsoleBlacklistRemove);

            ApplyHarmonyPatches(ctx.Harmony);
        }

        private void OnReturnedToTitle(object? sender, ReturnedToTitleEventArgs e)
        {
            serverChallenges.Clear();
            playerRemoteIps.Clear();
            recentUnpairedObservations.Clear();
            queuedCallbacks.Clear();
            connectionToPlayerId.Clear();
            playerToConnectionId.Clear();
            pendingPlayerDisconnectClassifications.Clear();
            pendingUnclaimedOffers.Clear();
            Admission.ClearAll();
        }

        private void OnSaveLoaded(object? sender, SaveLoadedEventArgs e)
        {
            if (!Context.IsMainPlayer || context == null)
                return;

            playerRemoteIps.Clear();
            recentUnpairedObservations.Clear();
            queuedCallbacks.Clear();
            connectionToPlayerId.Clear();
            playerToConnectionId.Clear();
            pendingPlayerDisconnectClassifications.Clear();
            pendingUnclaimedOffers.Clear();
            Admission.ClearAll();
            Admission.Configure(
                context.Config.EffectiveMaxConcurrentPlayers,
                context.Config.AdmissionQueueCapacity,
                context.Config.ReconnectGraceMinutes,
                context.Config.ExtendedConcurrency);
            ApplyMultiplayerConcurrencySettings();

            LoadAndMergePairingSidecar();
            SyncServerTokensFromWorldState();
            SavePairingSidecar();
        }

        private static string? GetPairingSidecarPath()
        {
            string? savePath = Constants.CurrentSavePath;
            return string.IsNullOrWhiteSpace(savePath) ? null : Path.Combine(savePath, PairingSidecarFileName);
        }

        private static void LoadAndMergePairingSidecar()
        {
            if (context == null || !Context.IsMainPlayer)
                return;

            string? path = GetPairingSidecarPath();
            if (string.IsNullOrEmpty(path))
                return;

            if (!SidecarPersistence.LoadAndMerge(path, context.WorldState, out string? error) && !string.IsNullOrEmpty(error))
            {
                context.Monitor.Log($"[ClientSecurity] {error}", LogLevel.Warn);
            }
        }

        public static void SavePairingSidecar()
        {
            if (context == null || !Context.IsMainPlayer)
                return;

            string? path = GetPairingSidecarPath();
            if (string.IsNullOrEmpty(path))
                return;

            try
            {
                SidecarPersistence.SaveAtomic(path, context.WorldState);
            }
            catch (Exception ex)
            {
                context.Monitor.Log($"[ClientSecurity] No se pudo guardar {PairingSidecarFileName}: {ex.Message}", LogLevel.Warn);
            }
        }

        private void OnPeerDisconnected(object? sender, PeerDisconnectedEventArgs e)
        {
            if (!Context.IsMainPlayer || context == null || e.Peer.IsHost)
                return;

            playerRemoteIps.Remove(e.Peer.PlayerID);
        }

        private void OnUnvalidatedUpdateTicked(object? sender, UnvalidatedUpdateTickedEventArgs e)
        {
            if (context == null || Context.IsWorldReady)
                return;

            // Mientras espera en FarmhandMenu (cola de admisión en gameMode=0 o aprobación en gameMode=6),
            // Stardew pausa TitleMenu si pierde el foco (Game1._update retorna al tener pauseWhenOutOfFocus && multiplayerMode == 0)
            // y SMAPI detiene UpdateTicked durante gameMode=6. Bombear FarmhandMenu aquí garantiza recepción continua en segundo plano.
            if (Game1.game1 != null
                && !Game1.game1.IsActiveNoOverlay
                && Program.releaseBuild
                && Game1.multiplayerMode == 0
                && (Game1.options == null || Game1.options.pauseWhenOutOfFocus))
            {
                FarmhandMenu? fhMenu = Game1.activeClickableMenu as FarmhandMenu
                    ?? (Game1.activeClickableMenu is TitleMenu ? TitleMenu.subMenu as FarmhandMenu : null);
                if (fhMenu?.client != null && fhMenu.client.connectionStarted)
                {
                    fhMenu.update(Game1.currentGameTime ?? new GameTime());
                }
            }
        }

        private void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
        {
            if (context == null || !Context.IsWorldReady)
                return;

            // Host: supervisar cola de admisión y reservas de reconexión cada ~1 segundo (TASK-2402)
            if (Context.IsMainPlayer && e.IsMultipleOf(60))
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                bool removedDead = false;
                foreach (var kv in queuedCallbacks.ToList())
                {
                    if (!kv.Value.GameServer.isConnectionActive(kv.Key))
                    {
                        queuedCallbacks.Remove(kv.Key);
                        Admission.OnDisconnected(kv.Key, DisconnectClassification.VoluntaryExit, now);
                        removedDead = true;
                    }
                }

                var promoted = Admission.PromoteEligible(now);
                if (promoted.Count > 0 || removedDead)
                {
                    ProcessPromotedAndNotifyQueue(promoted);
                }
            }
        }

        /// <summary>
        /// Sincroniza serverFarmer.userID.Value con el identificador público higienizado del dispositivo.
        /// NUNCA serializa claves privadas, tokens legados secretos ni códigos en la red nativa (TASK-1805).
        /// </summary>
        public static void SyncServerTokensFromWorldState()
        {
            if (context == null || !Context.IsMainPlayer || Game1.netWorldState?.Value?.farmhandData == null)
                return;

            foreach (var (playerId, playerRecord) in context.WorldState.Players)
            {
                if (Game1.netWorldState.Value.farmhandData.TryGetValue(playerId, out Farmer? f) && f != null)
                {
                    f.userID.Value = FarmhandAuthLogic.GetSanitizedFarmhandUserId(context.WorldState, playerId, playerRecord);
                }
            }
        }

        private void OnConsoleClaimList(string command, string[] args)
        {
            if (context == null) return;

            if (!Context.IsMainPlayer)
            {
                context.Monitor.Log("Este comando solo puede ejecutarse en el Host.", LogLevel.Warn);
                return;
            }

            var players = context.WorldState.Players.Values.OrderBy(p => p.UniqueMultiplayerID).ToList();
            context.Monitor.Log($"=== Posesión de peones ({players.Count} registrados) ===", LogLevel.Info);
            foreach (var p in players)
            {
                bool isClaimed = PlayerAuthLogic.IsClaimed(p);
                AuthorizedDevice? dev = null;
                if (!string.IsNullOrWhiteSpace(p.OwnerToken))
                    context.WorldState.AuthorizedDevices?.TryGetValue(p.OwnerToken, out dev);
                dev ??= context.WorldState.AuthorizedDevices?.Values.FirstOrDefault(d => d != null && d.BoundPlayerId == p.UniqueMultiplayerID);
                string dcAlias = !string.IsNullOrWhiteSpace(p.DiscordAlias) ? p.DiscordAlias : (dev?.Alias ?? string.Empty);
                string dcId = !string.IsNullOrWhiteSpace(p.DiscordUserId) ? p.DiscordUserId : (dev?.DiscordUserId ?? string.Empty);
                string dcInfo = string.IsNullOrWhiteSpace(dcAlias)
                    ? (string.IsNullOrWhiteSpace(dcId) ? string.Empty : $", Discord: {dcId}")
                    : (string.IsNullOrWhiteSpace(dcId) ? $", Discord: @{dcAlias}" : $", Discord: @{dcAlias} ({dcId})");

                string claimText = isClaimed
                    ? $"Reclamado [Dispositivo: {PlayerAuthLogic.MaskToken(p.OwnerToken)}{dcInfo}]"
                    : $"Libre / Sin reclamar{dcInfo}";

                context.Monitor.Log($"  [{p.UniqueMultiplayerID}] {p.PlayerName} (Granja: {p.FarmSlotId ?? "ninguna"}): {claimText}", LogLevel.Info);
            }
        }

        private void OnConsoleClaimReset(string command, string[] args)
        {
            if (context == null) return;

            if (!Context.IsMainPlayer)
            {
                context.Monitor.Log("Este comando solo puede ejecutarse en el Host.", LogLevel.Warn);
                return;
            }

            if (args.Length == 0)
            {
                context.Monitor.Log("Uso: p4e_claim_reset <nombre_o_id>", LogLevel.Warn);
                return;
            }

            string target = string.Join(" ", args).Trim();
            PlayerRecord? found = null;

            if (long.TryParse(target, out long targetId))
            {
                context.WorldState.Players.TryGetValue(targetId, out found);
            }

            if (found == null)
            {
                found = context.WorldState.Players.Values.FirstOrDefault(p =>
                    string.Equals(p.PlayerName, target, StringComparison.OrdinalIgnoreCase));
            }

            if (found == null)
            {
                context.Monitor.Log($"No se encontró ningún jugador registrado con '{target}'.", LogLevel.Error);
                return;
            }

            if (!string.IsNullOrWhiteSpace(found.OwnerToken))
            {
                context.WorldState.AuthorizedClients?.Remove(found.OwnerToken.Trim());
            }

            PlayerAuthLogic.ResetClaim(found);

            // También limpiar el NetString en farmhandData si existe
            if (Game1.netWorldState?.Value?.farmhandData != null
                && Game1.netWorldState.Value.farmhandData.TryGetValue(found.UniqueMultiplayerID, out Farmer? f)
                && f != null)
            {
                f.userID.Value = string.Empty;
            }

            SavePairingSidecar();
            PersistenceModule.FlushToSaveData(context, "ClaimReset");
            context.Monitor.Log($"Posesión del peón {found.UniqueMultiplayerID} ({found.PlayerName}) restablecida. Ahora está libre para ser reclamado.", LogLevel.Info);
        }

        private void OnConsolePairList(string command, string[] args)
        {
            if (context == null) return;

            if (!Context.IsMainPlayer)
            {
                context.Monitor.Log("Este comando solo puede ejecutarse en el Host.", LogLevel.Warn);
                return;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;

            string mode = context.Config.RequirePairingWhitelist ? "ACTIVA" : "DESACTIVADA";
            context.Monitor.Log($"=== Lista Blanca y Emparejamiento ECDSA ({mode}) ===", LogLevel.Info);

            var devices = context.WorldState.AuthorizedDevices.Values.OrderBy(d => d.Alias, StringComparer.OrdinalIgnoreCase).ToList();
            context.Monitor.Log($"Dispositivos autorizados (ECDSA P-256) ({devices.Count}):", LogLevel.Info);
            if (devices.Count == 0)
            {
                context.Monitor.Log("  (ninguno)", LogLevel.Info);
            }
            else
            {
                foreach (var d in devices)
                {
                    string ipInfo = string.IsNullOrWhiteSpace(d.LastSeenIp) ? "IP no registrada" : $"IP {d.LastSeenIp}";
                    string shortFp = d.Fingerprint.Length >= 12 ? d.Fingerprint[..12] : d.Fingerprint;
                    string discordInfo = string.IsNullOrWhiteSpace(d.DiscordUserId) ? "" : $", Discord: {d.DiscordUserId}";
                    string probInfo = d.ProbationStage == ProbationStage.None ? "" : $", Etapa: {d.ProbationStage}";
                    context.Monitor.Log($"  - @{d.Alias} [Peón: {d.BoundPlayerId}{discordInfo}{probInfo}, {ipInfo}, Estado: {d.Status}, Huella: {shortFp}...]", LogLevel.Info);
                }
            }

            var clients = context.WorldState.AuthorizedClients.Values.OrderBy(c => c.Alias, StringComparer.OrdinalIgnoreCase).ToList();
            if (clients.Count > 0)
            {
                context.Monitor.Log($"Dispositivos emparejados legacy residuales ({clients.Count}):", LogLevel.Info);
                foreach (var c in clients)
                {
                    string ipInfo = string.IsNullOrWhiteSpace(c.LastSeenIp) ? "IP no registrada" : $"IP {c.LastSeenIp}";
                    context.Monitor.Log($"  - {c.Alias} [Peón: {c.BoundPlayerId}, {ipInfo}, ID: {PlayerAuthLogic.MaskToken(c.ClientToken)}]", LogLevel.Info);
                }
            }

            var recentObs = GetRecentUnpairedObservationsSnapshot(now)
                .Where(o => !ServerDeviceRegistry.IsDeviceAuthorized(context.WorldState, o.Fingerprint, out _))
                .OrderByDescending(o => o.ObservedAtUtc)
                .ToList();
            context.Monitor.Log($"Conexiones ECDSA recientes sin autorizar (últimos 15 min) ({recentObs.Count}):", LogLevel.Info);
            if (recentObs.Count == 0)
            {
                context.Monitor.Log("  (ninguna)", LogLevel.Info);
            }
            else
            {
                foreach (var obs in recentObs)
                {
                    string shortFp = obs.Fingerprint.Length >= 12 ? obs.Fingerprint[..12] : obs.Fingerprint;
                    context.Monitor.Log(
                        $"  - Huella: {shortFp}... | IP: {obs.RemoteIp} | Visto: {obs.ObservedAtUtc:HH:mm:ss} UTC",
                        LogLevel.Info);
                }
            }

            if (recentConnectionAttempts.Count > 0)
            {
                context.Monitor.Log($"Intentos recientes bloqueados ({recentConnectionAttempts.Count}):", LogLevel.Info);
                foreach (var att in recentConnectionAttempts.TakeLast(10))
                {
                    context.Monitor.Log($"  - IP {att.RemoteIp} ({att.TimestampUtc:HH:mm:ss} UTC): {att.Outcome}", LogLevel.Info);
                }
            }
        }

        private static void FinishPairApprove(AuthorizedDevice? device, string message, string flushTag)
        {
            if (context == null)
                return;

            SavePairingSidecar();
            PersistenceModule.FlushToSaveData(context, flushTag);

            int today = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : 0;
            int time = Context.IsWorldReady ? Game1.timeOfDay : 600;
            AdminApiModule.EventLog.Append(
                HostEventTypes.PlayerPaired,
                today,
                time,
                message,
                new Dictionary<string, object?>
                {
                    ["alias"] = device?.Alias,
                    ["fingerprint"] = device?.Fingerprint,
                    ["boundPlayerId"] = device?.BoundPlayerId
                });

            context.Monitor.Log(message, LogLevel.Info);
        }

        private void OnConsolePairApprove(string command, string[] args)
        {
            if (context == null) return;

            if (!Context.IsMainPlayer)
            {
                context.Monitor.Log("Este comando solo puede ejecutarse en el Host.", LogLevel.Warn);
                return;
            }

            if (args.Length == 0)
            {
                context.Monitor.Log("Uso: p4e_pair_approve <huella> [alias_o_peon]", LogLevel.Warn);
                return;
            }

            string target = args[0].Trim();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var observations = GetRecentUnpairedObservationsSnapshot(now);

            if (args.Length > 1)
            {
                string secondArg = args[1].Trim();
                bool targetPlayerExists = long.TryParse(secondArg, out long parsedPlayerId)
                    ? context.WorldState.Players.ContainsKey(parsedPlayerId)
                    : context.WorldState.Players.Values.Any(p =>
                        p != null && string.Equals(p.PlayerName, secondArg, StringComparison.OrdinalIgnoreCase));

                if (targetPlayerExists)
                {
                    // Si se especifica peón existente, crear respaldo verificable y migrar explícitamente
                    string? sidecarPath = GetPairingSidecarPath();
                    if (!string.IsNullOrEmpty(sidecarPath))
                    {
                        if (DeviceMigrationLogic.CreateVerifiableBackup(sidecarPath, context.WorldState, now, out VerifiableBackupResult? backup, out string? backupErr))
                        {
                            context.Monitor.Log($"[ClientSecurity] Copia de seguridad verificada: {Path.GetFileName(backup?.BackupPath)} (SHA-256: {backup?.Sha256Checksum[..12]}...).", LogLevel.Info);
                        }
                        else
                        {
                            context.Monitor.Log($"[ClientSecurity] Error creando respaldo verificable previo a migración: {backupErr}", LogLevel.Warn);
                        }
                    }

                    if (!DeviceMigrationLogic.MigratePlayer(context.WorldState, target, secondArg, now, out AuthorizedDevice? dev, out PlayerRecord? rec, out string migMsg, observations))
                    {
                        context.Monitor.Log(migMsg, LogLevel.Warn);
                        return;
                    }

                    SyncServerTokensFromWorldState();
                    FinishPairApprove(dev, migMsg, "PairApproveMigrate");
                    return;
                }

                if (DeviceEnrollmentLogic.ApproveObservedDevice(context.WorldState, target, secondArg, observations, now, out AuthorizedDevice? obsDev, out string obsMsg))
                {
                    FinishPairApprove(obsDev, obsMsg, "PairApproveObserved");
                    return;
                }

                context.Monitor.Log(
                    $"No existe ningún peón llamado '{secondArg}' para migrar y no pudo aprobarse '{target}': {obsMsg}",
                    LogLevel.Warn);
                return;
            }

            if (!DeviceEnrollmentLogic.ApproveObservedDevice(context.WorldState, target, null, observations, now, out AuthorizedDevice? device, out string message))
            {
                context.Monitor.Log(message, LogLevel.Warn);
                return;
            }

            FinishPairApprove(device, message, "PairApprove");
        }

        private void OnConsoleMigratePlayer(string command, string[] args)
        {
            if (context == null) return;

            if (!Context.IsMainPlayer)
            {
                context.Monitor.Log("Este comando solo puede ejecutarse en el Host.", LogLevel.Warn);
                return;
            }

            if (args.Length < 2)
            {
                context.Monitor.Log("Uso: p4e_migrate_player <huella_o_alias> <peon_o_nombre>", LogLevel.Warn);
                return;
            }

            string targetDevice = args[0].Trim();
            string targetPlayer = args[1].Trim();
            string? sidecarPath = GetPairingSidecarPath();
            if (string.IsNullOrEmpty(sidecarPath))
            {
                context.Monitor.Log("[ClientSecurity] No hay una partida activa cargada con ruta en disco para migración.", LogLevel.Warn);
                return;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;

            // 1. Respaldo verificable con suma SHA-256 antes de cualquier cambio
            if (!DeviceMigrationLogic.CreateVerifiableBackup(sidecarPath, context.WorldState, now, out VerifiableBackupResult? backup, out string? backupError))
            {
                context.Monitor.Log($"[ClientSecurity] Error crítico al crear la copia de seguridad verificable previa a la migración: {backupError}", LogLevel.Error);
                return;
            }

            context.Monitor.Log($"[ClientSecurity] Copia de seguridad verificada: {Path.GetFileName(backup?.BackupPath)} (SHA-256: {backup?.Sha256Checksum[..12]}...).", LogLevel.Info);

            // 2. Ejecutar la migración atómica y purgar credenciales legadas
            var observations = GetRecentUnpairedObservationsSnapshot(now);
            if (!DeviceMigrationLogic.MigratePlayer(context.WorldState, targetDevice, targetPlayer, now, out AuthorizedDevice? dev, out PlayerRecord? rec, out string message, observations))
            {
                context.Monitor.Log(message, LogLevel.Warn);
                return;
            }

            SavePairingSidecar();
            PersistenceModule.FlushToSaveData(context, "PlayerMigrated");
            SyncServerTokensFromWorldState();

            int today = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : 0;
            int time = Context.IsWorldReady ? Game1.timeOfDay : 600;
            AdminApiModule.EventLog.Append(
                HostEventTypes.PlayerPaired,
                today,
                time,
                message,
                new Dictionary<string, object?>
                {
                    ["alias"] = dev?.Alias,
                    ["fingerprint"] = dev?.Fingerprint,
                    ["boundPlayerId"] = dev?.BoundPlayerId,
                    ["backup"] = backup?.BackupPath
                });

            context.Monitor.Log(message, LogLevel.Info);
        }

        private void OnConsoleDeviceLink(string command, string[] args)
        {
            if (context == null) return;

            if (!Context.IsMainPlayer)
            {
                FailCommand("Este comando solo puede ejecutarse en el Host.");
                return;
            }

            if (args.Length < 2)
            {
                FailCommand("Uso: p4e_device_link <huella_o_prefijo> <peon_o_nombre>");
                return;
            }

            string targetDevice = args[0].Trim();
            string targetPlayer = string.Join(" ", args.Skip(1)).Trim();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var observations = GetRecentUnpairedObservationsSnapshot(now);

            if (!ServerDeviceRegistry.LinkDevice(
                    context.WorldState,
                    targetDevice,
                    targetPlayer,
                    now,
                    context.Config.MaxDevicesPerPlayer,
                    out AuthorizedDevice? dev,
                    out PlayerRecord? rec,
                    out string message,
                    observations))
            {
                FailCommand(message);
                return;
            }

            SavePairingSidecar();
            PersistenceModule.FlushToSaveData(context, "DeviceLinked");
            SyncServerTokensFromWorldState();

            int today = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : 0;
            int time = Context.IsWorldReady ? Game1.timeOfDay : 600;
            AdminApiModule.EventLog.Append(
                HostEventTypes.PlayerPaired,
                today,
                time,
                message,
                new Dictionary<string, object?>
                {
                    ["action"] = "device_link",
                    ["alias"] = dev?.Alias,
                    ["fingerprint"] = dev?.Fingerprint,
                    ["boundPlayerId"] = rec?.UniqueMultiplayerID
                });

            context.Monitor.Log(message, LogLevel.Info);
        }

        private void OnConsoleDeviceUnlink(string command, string[] args)
        {
            if (context == null) return;

            if (!Context.IsMainPlayer)
            {
                FailCommand("Este comando solo puede ejecutarse en el Host.");
                return;
            }

            if (args.Length < 1)
            {
                FailCommand("Uso: p4e_device_unlink <huella_o_prefijo>");
                return;
            }

            string targetDevice = string.Join(" ", args).Trim();
            if (!ServerDeviceRegistry.UnlinkDevice(
                    context.WorldState,
                    targetDevice,
                    out AuthorizedDevice? unlinked,
                    out long affectedPlayerId,
                    out string message))
            {
                FailCommand(message);
                return;
            }

            SyncServerTokensFromWorldState();
            SavePairingSidecar();
            PersistenceModule.FlushToSaveData(context, "DeviceUnlinked");

            if (affectedPlayerId != 0 && Game1.getOnlineFarmers().Any(p => p.UniqueMultiplayerID == affectedPlayerId && p.UniqueMultiplayerID != Game1.player.UniqueMultiplayerID))
            {
                foreach (var kv in connectionToPlayerId.ToList())
                {
                    if (kv.Value == affectedPlayerId
                        && unlinked != null
                        && HasValidEarlyProof(kv.Key, ResolveRemoteIpByConnectionId(kv.Key), out string connFp, out _)
                        && string.Equals(connFp, unlinked.Fingerprint, StringComparison.OrdinalIgnoreCase))
                    {
                        DisconnectConnectionById(kv.Key, "Tu dispositivo ha sido desvinculado del servidor.");
                    }
                }
            }

            int today = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : 0;
            int time = Context.IsWorldReady ? Game1.timeOfDay : 600;
            AdminApiModule.EventLog.Append(
                HostEventTypes.PlayerPairingRevoked,
                today,
                time,
                message,
                new Dictionary<string, object?>
                {
                    ["action"] = "device_unlink",
                    ["fingerprint"] = unlinked?.Fingerprint,
                    ["affectedPlayerId"] = affectedPlayerId
                });

            context.Monitor.Log(message, LogLevel.Info);
        }

        private void OnConsoleDeviceList(string command, string[] args)
        {
            if (context == null) return;

            if (!Context.IsMainPlayer)
            {
                FailCommand("Este comando solo puede ejecutarse en el Host.");
                return;
            }

            if (args.Length < 1)
            {
                FailCommand("Uso: p4e_device_list <peon_o_nombre>");
                return;
            }

            string targetPlayer = string.Join(" ", args).Trim();
            PlayerRecord? rec = null;
            if (long.TryParse(targetPlayer, out long id) && context.WorldState.Players.TryGetValue(id, out PlayerRecord? byId))
                rec = byId;
            else
                rec = context.WorldState.Players.Values.FirstOrDefault(p => p != null && string.Equals(p.PlayerName, targetPlayer, StringComparison.OrdinalIgnoreCase));

            if (rec == null)
            {
                FailCommand($"No se encontró ningún personaje registrado con ID o nombre '{targetPlayer}'.");
                return;
            }

            IReadOnlyList<AuthorizedDevice> devices = ServerDeviceRegistry.GetDevicesByPlayerId(context.WorldState, rec.UniqueMultiplayerID);
            if (devices.Count == 0)
            {
                context.Monitor.Log($"El personaje '{rec.PlayerName}' ({rec.UniqueMultiplayerID}) no tiene dispositivos activos vinculados.", LogLevel.Info);
                return;
            }

            context.Monitor.Log($"Dispositivos activos de '{rec.PlayerName}' ({rec.UniqueMultiplayerID}) [{devices.Count}/{context.Config.MaxDevicesPerPlayer}]:", LogLevel.Info);
            foreach (AuthorizedDevice d in devices)
            {
                string shortFp = d.Fingerprint.Length >= 12 ? d.Fingerprint[..12] : d.Fingerprint;
                bool isPrimary = string.Equals(rec.OwnerToken, d.Fingerprint, StringComparison.OrdinalIgnoreCase);
                string primaryTag = isPrimary ? " [principal]" : string.Empty;
                string lastSeen = d.LastSeenUtc != DateTimeOffset.MinValue ? d.LastSeenUtc.ToString("yyyy-MM-dd HH:mm:ssZ") : "nunca";
                context.Monitor.Log($"  - {shortFp} ({d.Alias}){primaryTag} | etapa={d.ProbationStage} | último={lastSeen} | ip={d.LastSeenIp}", LogLevel.Info);
            }
        }

        private void OnConsolePairRevoke(string command, string[] args)
        {
            if (context == null) return;

            if (!Context.IsMainPlayer)
            {
                context.Monitor.Log("Este comando solo puede ejecutarse en el Host.", LogLevel.Warn);
                return;
            }

            if (args.Length == 0)
            {
                context.Monitor.Log("Uso: p4e_pair_revoke <huella_alias_discord_o_id>", LogLevel.Warn);
                return;
            }

            string target = string.Join(" ", args).Trim();
            if (!ClientPairingLogic.Revoke(context.WorldState, target, out List<long> affectedPlayerIds, out string summary))
            {
                context.Monitor.Log(summary, LogLevel.Warn);
                return;
            }

            foreach (long playerId in affectedPlayerIds)
            {
                if (Game1.netWorldState?.Value?.farmhandData != null
                    && Game1.netWorldState.Value.farmhandData.TryGetValue(playerId, out Farmer? f)
                    && f != null)
                {
                    f.userID.Value = string.Empty;
                }

                if (Game1.getOnlineFarmers().Any(p => p.UniqueMultiplayerID == playerId && p.UniqueMultiplayerID != Game1.player.UniqueMultiplayerID))
                {
                    Game1.server?.kick(playerId);
                }
            }

            SavePairingSidecar();
            PersistenceModule.FlushToSaveData(context, "PairRevoke");

            int today = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : 0;
            int time = Context.IsWorldReady ? Game1.timeOfDay : 600;
            AdminApiModule.EventLog.Append(
                HostEventTypes.PlayerPairingRevoked,
                today,
                time,
                summary,
                new Dictionary<string, object?> { ["target"] = target, ["affectedPlayers"] = affectedPlayerIds.Count });

            context.Monitor.Log(summary, LogLevel.Info);
        }

        private static void FailCommand(string message)
        {
            context?.Monitor.Log(message, LogLevel.Warn);
            if (RemoteCommandOutput.IsCapturing)
                throw new InvalidOperationException(message);
        }

        private static void RecordUnpairedObservation(string fingerprint, byte[] pubKeySpki, string remoteIp, DateTimeOffset nowUtc)
        {
            recentUnpairedObservations.RemoveAll(o =>
                o == null ||
                (nowUtc - o.ObservedAtUtc) > ProbationAndBlacklistLogic.UnpairedObservationTtl ||
                string.Equals(o.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase));

            recentUnpairedObservations.Add(new UnpairedHandshakeObservation
            {
                Fingerprint = fingerprint,
                PublicKeyBase64 = Convert.ToBase64String(pubKeySpki),
                RemoteIp = remoteIp,
                ObservedAtUtc = nowUtc
            });

            while (recentUnpairedObservations.Count > ProbationAndBlacklistLogic.MaxRecentUnpairedObservations)
                recentUnpairedObservations.RemoveAt(0);
        }

        private static List<UnpairedHandshakeObservation> GetRecentUnpairedObservationsSnapshot(DateTimeOffset nowUtc)
        {
            recentUnpairedObservations.RemoveAll(o =>
                o == null || (nowUtc - o.ObservedAtUtc) > ProbationAndBlacklistLogic.UnpairedObservationTtl);
            return recentUnpairedObservations.ToList();
        }

        private static void EvictBlacklistedPlayers(string? fingerprint, IEnumerable<long> affectedPlayerIds)
        {
            HashSet<long> targetIds = new(affectedPlayerIds ?? Array.Empty<long>());

            if (Game1.netWorldState?.Value?.farmhandData != null)
            {
                var fhData = Game1.netWorldState.Value.farmhandData;
                foreach (long fhId in fhData.Keys.ToList())
                {
                    if (!fhData.TryGetValue(fhId, out Farmer? fh) || fh == null)
                        continue;

                    bool matchesId = targetIds.Contains(fhId);
                    bool matchesFp = !string.IsNullOrEmpty(fingerprint) &&
                        string.Equals(fh.userID.Value, fingerprint, StringComparison.OrdinalIgnoreCase);

                    if (matchesId || matchesFp)
                    {
                        fh.userID.Value = string.Empty;
                        targetIds.Add(fhId);
                    }
                }
            }

            foreach (Farmer online in Game1.getOnlineFarmers())
            {
                if (online.UniqueMultiplayerID == Game1.player?.UniqueMultiplayerID)
                    continue;

                bool matchesOnline = targetIds.Contains(online.UniqueMultiplayerID) ||
                    (!string.IsNullOrEmpty(fingerprint) &&
                     string.Equals(online.userID.Value, fingerprint, StringComparison.OrdinalIgnoreCase));

                if (matchesOnline)
                    Game1.server?.kick(online.UniqueMultiplayerID);
            }
        }

        private void OnConsoleProbationStatus(string command, string[] args)
        {
            if (context == null || !Context.IsMainPlayer)
            {
                FailCommand("Este comando solo está disponible en el servidor anfitrión.");
                return;
            }

            int used = ProbationAndBlacklistLogic.CountActiveAdmissionSlots(context.WorldState);
            int max = ProbationAndBlacklistLogic.MaxConcurrentAdmissionSlots;

            context.Monitor.Log($"Estado Admisión (#pelican-gate) — Cupos en observación inicial (15m): {used}/{max} (libres: {Math.Max(0, max - used)}).", LogLevel.Info);

            var observing = (context.WorldState.AuthorizedDevices?.Values ?? Enumerable.Empty<AuthorizedDevice>())
                .Where(d => d != null && ProbationAndBlacklistLogic.IsAutonomousGateInvite(d.InvitedBy) && d.ProbationStage == ProbationStage.Observing)
                .OrderBy(d => d.CreatedAtUtc)
                .ToList();
            context.Monitor.Log($"Dispositivos en observación inicial 15m ({observing.Count}):", LogLevel.Info);
            foreach (var d in observing)
            {
                string shortFp = d.Fingerprint.Length >= 12 ? d.Fingerprint[..12] : d.Fingerprint;
                context.Monitor.Log($"  - @{d.Alias} (huella {shortFp}, Discord {d.DiscordUserId}, peón {d.BoundPlayerId}, alta {d.CreatedAtUtc:yyyy-MM-ddTHH:mm:ssZ})", LogLevel.Info);
            }

            var watching = (context.WorldState.AuthorizedDevices?.Values ?? Enumerable.Empty<AuthorizedDevice>())
                .Where(d => d != null && ProbationAndBlacklistLogic.IsAutonomousGateInvite(d.InvitedBy) && d.ProbationStage == ProbationStage.Watching)
                .OrderBy(d => d.CreatedAtUtc)
                .ToList();
            context.Monitor.Log($"Dispositivos en vigilancia 2h - hueco libre ({watching.Count}):", LogLevel.Info);
            foreach (var d in watching)
            {
                string shortFp = d.Fingerprint.Length >= 12 ? d.Fingerprint[..12] : d.Fingerprint;
                context.Monitor.Log($"  - @{d.Alias} (huella {shortFp}, Discord {d.DiscordUserId}, peón {d.BoundPlayerId}, alta {d.CreatedAtUtc:yyyy-MM-ddTHH:mm:ssZ})", LogLevel.Info);
            }

            var bl = context.WorldState.Blacklist ?? new List<BlacklistEntry>();
            context.Monitor.Log($"Lista negra ({bl.Count}):", LogLevel.Info);
            foreach (var b in bl)
            {
                string shortFp = b.Fingerprint.Length >= 12 ? b.Fingerprint[..12] : b.Fingerprint;
                context.Monitor.Log($"  - {b.Alias} (huella {shortFp}, Discord {b.DiscordUserId}, por {b.BlacklistedBy}): {b.Reason}", LogLevel.Info);
            }
        }

        private void OnConsoleProbationAdmit(string command, string[] args)
        {
            if (context == null || !Context.IsMainPlayer)
            {
                FailCommand("Este comando solo está disponible en el servidor anfitrión.");
                return;
            }

            if (args.Length < 3)
            {
                FailCommand("Uso: p4e_probation_admit <discord_id> <alias> <huella>");
                return;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            var observations = GetRecentUnpairedObservationsSnapshot(now);
            if (!ProbationAndBlacklistLogic.AdmitObservedDevice(
                    context.WorldState,
                    args[0],
                    args[1],
                    args[2],
                    observations,
                    now,
                    out AuthorizedDevice? device,
                    out string message))
            {
                FailCommand(message);
                return;
            }

            SavePairingSidecar();
            PersistenceModule.FlushToSaveData(context, "ProbationAdmit");

            int today = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : 0;
            int time = Context.IsWorldReady ? Game1.timeOfDay : 600;
            AdminApiModule.EventLog.Append(
                HostEventTypes.PlayerPaired,
                today,
                time,
                message,
                new Dictionary<string, object?>
                {
                    ["alias"] = device?.Alias,
                    ["fingerprint"] = device?.Fingerprint,
                    ["discordUserId"] = device?.DiscordUserId,
                    ["invitedBy"] = device?.InvitedBy,
                    ["probationStage"] = device?.ProbationStage.ToString()
                });

            context.Monitor.Log(message, LogLevel.Info);
        }

        private void OnConsoleProbationWatch(string command, string[] args)
        {
            if (context == null || !Context.IsMainPlayer)
            {
                FailCommand("Este comando solo está disponible en el servidor anfitrión.");
                return;
            }

            if (args.Length < 1)
            {
                FailCommand("Uso: p4e_probation_watch <objetivo>");
                return;
            }

            string target = string.Join(" ", args).Trim();
            if (!ProbationAndBlacklistLogic.AdvanceToWatching(
                    context.WorldState,
                    target,
                    DateTimeOffset.UtcNow,
                    out AuthorizedDevice? device,
                    out string message))
            {
                FailCommand(message);
                return;
            }

            bool wasAlreadyWatching = message.Contains("ya se encontraba", StringComparison.OrdinalIgnoreCase);
            SavePairingSidecar();
            PersistenceModule.FlushToSaveData(context, "ProbationWatch");

            if (!wasAlreadyWatching)
            {
                int today = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : 0;
                int time = Context.IsWorldReady ? Game1.timeOfDay : 600;
                AdminApiModule.EventLog.Append(
                    HostEventTypes.PlayerProbationWatching,
                    today,
                    time,
                    message,
                    new Dictionary<string, object?>
                    {
                        ["alias"] = device?.Alias,
                        ["fingerprint"] = device?.Fingerprint,
                        ["discordUserId"] = device?.DiscordUserId,
                        ["boundPlayerId"] = device?.BoundPlayerId
                    });
            }

            context.Monitor.Log(message, LogLevel.Info);
        }

        private void OnConsoleProbationGraduate(string command, string[] args)
        {
            if (context == null || !Context.IsMainPlayer)
            {
                FailCommand("Este comando solo está disponible en el servidor anfitrión.");
                return;
            }

            if (args.Length < 1)
            {
                FailCommand("Uso: p4e_probation_graduate <huella_o_alias_o_discord>");
                return;
            }

            string target = string.Join(" ", args).Trim();
            if (!ProbationAndBlacklistLogic.GraduateDevice(
                    context.WorldState,
                    target,
                    DateTimeOffset.UtcNow,
                    out AuthorizedDevice? device,
                    out string message))
            {
                FailCommand(message);
                return;
            }

            SavePairingSidecar();
            PersistenceModule.FlushToSaveData(context, "ProbationGraduate");

            int today = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : 0;
            int time = Context.IsWorldReady ? Game1.timeOfDay : 600;
            AdminApiModule.EventLog.Append(
                HostEventTypes.PlayerProbationGraduated,
                today,
                time,
                message,
                new Dictionary<string, object?>
                {
                    ["alias"] = device?.Alias,
                    ["fingerprint"] = device?.Fingerprint,
                    ["discordUserId"] = device?.DiscordUserId,
                    ["boundPlayerId"] = device?.BoundPlayerId
                });

            context.Monitor.Log(message, LogLevel.Info);
        }

        private void OnConsoleProbationBlacklist(string command, string[] args)
        {
            if (context == null || !Context.IsMainPlayer)
            {
                FailCommand("Este comando solo está disponible en el servidor anfitrión.");
                return;
            }

            if (args.Length < 2)
            {
                FailCommand("Uso: p4e_probation_blacklist <objetivo> <motivo...>");
                return;
            }

            string target = args[0];
            string reason = string.Join(" ", args.Skip(1)).Trim();
            if (!ProbationAndBlacklistLogic.AddToBlacklist(
                    context.WorldState,
                    target,
                    reason,
                    "yuki",
                    DateTimeOffset.UtcNow,
                    out BlacklistEntry? entry,
                    out List<long> affectedIds,
                    out string message))
            {
                FailCommand(message);
                return;
            }

            EvictBlacklistedPlayers(entry?.Fingerprint, affectedIds);
            SavePairingSidecar();
            PersistenceModule.FlushToSaveData(context, "ProbationBlacklist");

            int today = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : 0;
            int time = Context.IsWorldReady ? Game1.timeOfDay : 600;
            AdminApiModule.EventLog.Append(
                HostEventTypes.PlayerBlacklisted,
                today,
                time,
                message,
                new Dictionary<string, object?>
                {
                    ["alias"] = entry?.Alias,
                    ["fingerprint"] = entry?.Fingerprint,
                    ["discordUserId"] = entry?.DiscordUserId,
                    ["reason"] = entry?.Reason,
                    ["blacklistedBy"] = entry?.BlacklistedBy,
                    ["affectedPlayers"] = affectedIds.Count
                });

            context.Monitor.Log(message, LogLevel.Info);
        }

        private void OnConsoleBlacklistRemove(string command, string[] args)
        {
            if (context == null || !Context.IsMainPlayer)
            {
                FailCommand("Este comando solo está disponible en el servidor anfitrión.");
                return;
            }

            if (args.Length < 1)
            {
                FailCommand("Uso: p4e_blacklist_remove <huella_o_alias_o_discord>");
                return;
            }

            string target = string.Join(" ", args).Trim();
            if (!ProbationAndBlacklistLogic.RemoveFromBlacklist(
                    context.WorldState,
                    target,
                    out BlacklistEntry? removed,
                    out string message))
            {
                FailCommand(message);
                return;
            }

            SavePairingSidecar();
            PersistenceModule.FlushToSaveData(context, "BlacklistRemove");

            int today = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : 0;
            int time = Context.IsWorldReady ? Game1.timeOfDay : 600;
            AdminApiModule.EventLog.Append(
                HostEventTypes.PlayerBlacklistRemoved,
                today,
                time,
                message,
                new Dictionary<string, object?>
                {
                    ["alias"] = removed?.Alias,
                    ["fingerprint"] = removed?.Fingerprint,
                    ["discordUserId"] = removed?.DiscordUserId
                });

            context.Monitor.Log(message, LogLevel.Info);
        }

        // ─────────────────────────── Resolución de IP e Inspección Lidgren ───────────────────────────

        private static string ResolveRemoteIpByConnectionId(string? connectionId)
        {
            if (string.IsNullOrWhiteSpace(connectionId) || Game1.server is not GameServer gs)
                return string.Empty;

            try
            {
                var serversField = AccessTools.Field(typeof(GameServer), "servers");
                if (serversField?.GetValue(gs) is not IEnumerable servers)
                    return string.Empty;

                foreach (object? srv in servers)
                {
                    if (srv is not LidgrenServer ls)
                        continue;

                    var netServer = AccessTools.Field(typeof(LidgrenServer), "server")?.GetValue(ls);
                    if (netServer == null)
                        continue;

                    var connsProp = AccessTools.Property(netServer.GetType(), "Connections");
                    if (connsProp?.GetValue(netServer) is not IEnumerable conns)
                        continue;

                    var getConnIdMethod = AccessTools.Method(typeof(LidgrenServer), "getConnectionId");
                    foreach (object? conn in conns)
                    {
                        if (conn == null)
                            continue;

                        string? id = getConnIdMethod?.Invoke(ls, new[] { conn }) as string;
                        if (string.Equals(id, connectionId, StringComparison.Ordinal))
                        {
                            var ep = AccessTools.Property(conn.GetType(), "RemoteEndPoint")?.GetValue(conn) as IPEndPoint;
                            if (ep != null)
                                return ClientPairingLogic.NormalizeIp(ep.Address.ToString());
                        }
                    }
                }
            }
            catch
            {
                // Ignorar fallos de reflexión en red
            }

            return string.Empty;
        }

        private static bool TryVerifyConnectionHail(
            string connectionId,
            string remoteIp,
            out string fingerprint,
            out byte[] pubKeySpki)
        {
            fingerprint = string.Empty;
            pubKeySpki = Array.Empty<byte>();
            if (context == null || string.IsNullOrWhiteSpace(connectionId) || Game1.server is not GameServer gs)
                return false;

            try
            {
                if (AccessTools.Field(typeof(GameServer), "servers")?.GetValue(gs) is not IEnumerable servers)
                    return false;

                foreach (object? server in servers)
                {
                    if (server is not LidgrenServer lidgren || lidgren.server == null)
                        continue;

                    foreach (NetConnection connection in lidgren.server.Connections)
                    {
                        if (!string.Equals(lidgren.getConnectionId(connection), connectionId, StringComparison.Ordinal))
                            continue;

                        if (verifiedConnections.TryGetValue(connection, out VerifiedConnection? verified))
                        {
                            fingerprint = verified.Fingerprint;
                            pubKeySpki = verified.PublicKeySpki;
                            return true;
                        }

                        NetIncomingMessage? hail = connection.RemoteHailMessage;
                        if (hail == null)
                            return false;

                        if (!DeviceAuthWire.TryParseHailPayload(
                                hail.Data,
                                out byte[]? nonce,
                                out _,
                                out byte[]? parsedPubKey,
                                out byte[]? sig) || nonce == null || parsedPubKey == null || sig == null)
                        {
                            return false;
                        }

                        if (!serverChallenges.TryVerifyAndConsume(
                                remoteIp,
                                nonce,
                                parsedPubKey,
                                sig,
                                DateTimeOffset.UtcNow,
                                out string verifiedFp,
                                out string failureReason))
                        {
                            context.Monitor.Log($"[ClientSecurity] Verificación de conexión fallida desde {remoteIp}: {failureReason}", LogLevel.Trace);
                            return false;
                        }

                        fingerprint = verifiedFp;
                        pubKeySpki = parsedPubKey;
                        verifiedConnections.Add(connection, new VerifiedConnection { Fingerprint = fingerprint, PublicKeySpki = pubKeySpki });
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                context.Monitor.Log($"[ClientSecurity] No se pudo verificar el desafío de conexión: {ex.GetType().Name}.", LogLevel.Warn);
            }

            return false;
        }

        private static bool HasValidEarlyProof(string connectionId, string remoteIp, out string verifiedToken) =>
            HasValidEarlyProof(connectionId, remoteIp, out verifiedToken, out _);

        private static bool HasValidEarlyProof(string connectionId, string remoteIp, out string verifiedToken, out bool alreadyHandled)
        {
            verifiedToken = string.Empty;
            alreadyHandled = false;
            if (context == null)
                return false;

            try
            {
                if (!TryVerifyConnectionHail(connectionId, remoteIp, out string fingerprint, out byte[] pubKeySpki))
                    return false;

                string fpShortLog = fingerprint.Length >= 12 ? fingerprint[..12] : fingerprint;
                if (ProbationAndBlacklistLogic.IsBlacklisted(context.WorldState, fingerprint, null, out BlacklistEntry? blEntry))
                {
                    context.Monitor.Log($"[ClientSecurity] Dispositivo bloqueado por lista negra ({fpShortLog}...) desde IP {remoteIp}: {blEntry?.Reason}", LogLevel.Warn);
                    alreadyHandled = true;
                    RecordConnectionAttempt(remoteIp, fingerprint, $"Bloqueado (lista negra: {fpShortLog})", logWarn: false);
                    DisconnectConnectionById(connectionId, "Access permanently denied (blacklisted). Only the server owner can revoke it.");
                    return false;
                }

                // Comprobar si la huella digital está autorizada en la lista blanca del servidor
                bool isAuthorized = ServerDeviceRegistry.IsDeviceAuthorized(context.WorldState, fingerprint, out AuthorizedDevice? matchedDevice);

                isAuthorized |= context.WorldState.AuthorizedClients != null &&
                    context.WorldState.AuthorizedClients.Values.Any(c =>
                        string.Equals(c.ClientToken, fingerprint, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(c.Alias, fingerprint, StringComparison.OrdinalIgnoreCase));

                isAuthorized |= context.WorldState.Players.Values.Any(p =>
                    string.Equals(p.OwnerToken, fingerprint, StringComparison.OrdinalIgnoreCase));

                if (!isAuthorized)
                {
                    DateTimeOffset obsNow = DateTimeOffset.UtcNow;
                    RecordUnpairedObservation(fingerprint, pubKeySpki, remoteIp, obsNow);

                    string fpShort = fingerprint.Length >= 12 ? fingerprint[..12] : fingerprint;
                    context.Monitor.Log($"[ClientSecurity] Dispositivo ECDSA sin emparejar observado: huella {fpShort}... desde IP {remoteIp}.", LogLevel.Info);
                    alreadyHandled = true;
                    RecordConnectionAttempt(remoteIp, fingerprint, $"Observado para #pelican-gate ({fpShort})", logWarn: false);
                    // La huella va primero: en Android el diálogo puede salir desplazado y cortar el final del texto.
                    DisconnectConnectionById(connectionId, $"{fpShort}: Pairing Code, write this in the #pelican-gate channel on Discord to verify your device.");
                    return false;
                }

                if (matchedDevice != null)
                {
                    matchedDevice.LastSeenUtc = DateTimeOffset.UtcNow;
                    string normIp = ClientPairingLogic.NormalizeIp(remoteIp);
                    if (!string.IsNullOrEmpty(normIp))
                        matchedDevice.LastSeenIp = normIp;
                }

                verifiedToken = fingerprint;
                return true;
            }
            catch (Exception ex)
            {
                context.Monitor.Log($"[ClientSecurity] No se pudo verificar el desafío de conexión: {ex.GetType().Name}.", LogLevel.Warn);
            }
            return false;
        }

        private static void DisconnectConnectionById(string? connectionId, string reason)
        {
            if (string.IsNullOrWhiteSpace(connectionId) || Game1.server is not GameServer gs)
                return;

            try
            {
                var serversField = AccessTools.Field(typeof(GameServer), "servers");
                if (serversField?.GetValue(gs) is not IEnumerable servers)
                    return;

                foreach (object? srv in servers)
                {
                    if (srv is not LidgrenServer ls)
                        continue;

                    var netServer = AccessTools.Field(typeof(LidgrenServer), "server")?.GetValue(ls);
                    if (netServer == null)
                        continue;

                    var connsProp = AccessTools.Property(netServer.GetType(), "Connections");
                    if (connsProp?.GetValue(netServer) is not IEnumerable conns)
                        continue;

                    var getConnIdMethod = AccessTools.Method(typeof(LidgrenServer), "getConnectionId");
                    foreach (object? conn in conns)
                    {
                        if (conn == null)
                            continue;

                        string? id = getConnIdMethod?.Invoke(ls, new[] { conn }) as string;
                        if (string.Equals(id, connectionId, StringComparison.Ordinal))
                        {
                            AccessTools.Method(conn.GetType(), "Disconnect", new[] { typeof(string) })?.Invoke(conn, new object[] { reason });
                            return;
                        }
                    }
                }
            }
            catch
            {
                // Ignorar
            }
        }

        private static void RecordBlockedAttempt(string remoteIp, string? token) =>
            RecordConnectionAttempt(remoteIp, token, "Bloqueado (IP sin invitación ni dispositivo emparejado)", logWarn: true);

        private static void RecordConnectionAttempt(string remoteIp, string? token, string outcome, bool logWarn)
        {
            string ip = string.IsNullOrWhiteSpace(remoteIp) ? "desconocida" : remoteIp;
            DateTimeOffset now = DateTimeOffset.UtcNow;

            recentConnectionAttempts.Add(new RecentConnectionAttempt
            {
                RemoteIp = ip,
                MaskedToken = PlayerAuthLogic.MaskToken(token),
                TimestampUtc = now,
                Outcome = outcome
            });

            while (recentConnectionAttempts.Count > MaxRecentAttempts)
                recentConnectionAttempts.RemoveAt(0);

            if (logWarn && (!lastBlockedLogByIp.TryGetValue(ip, out DateTimeOffset lastLog) || (now - lastLog).TotalSeconds >= 60))
            {
                lastBlockedLogByIp[ip] = now;
                context?.Monitor.Log(
                    $"[ClientSecurity] Conexión bloqueada desde IP {ip} (dispositivo {PlayerAuthLogic.MaskToken(token)}): no está en lista blanca ni tiene código de pairing pendiente.",
                    LogLevel.Warn);
            }
        }

        private void ApplyHarmonyPatches(Harmony harmony)
        {
            _ = harmony;
            if (context is not ModContext ctx)
                return;

            bool allOk = true;

            // 1. Inyección de token en el cliente al presentarse al servidor
            allOk &= ctx.Patch(
                "Client.sendPlayerIntroduction",
                Name,
                PatchCriticality.Security,
                AccessTools.Method(typeof(Client), nameof(Client.sendPlayerIntroduction)),
                prefix: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Prefix_Client_SendPlayerIntroduction)),
                finalizer: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Finalizer_Client_SendPlayerIntroduction)));

            // 2. Override de getUserID en las implementaciones concretas de Client (IP directa, Steam y GOG Galaxy).
            var patchedGetUserID = new HashSet<MethodBase>();
            void PatchGetUserID(Type? clientType, bool optional)
            {
                if (clientType == null)
                {
                    if (optional)
                        ctx.PatchRegistry.RecordSkippedOptional("SDKClient.getUserID", Name, PatchCriticality.Security, "SDK opcional no cargado.");
                    return;
                }

                var method = AccessTools.Method(clientType, "getUserID");
                if (method == null || method.IsAbstract || !patchedGetUserID.Add(method))
                    return;

                allOk &= ctx.Patch(
                    $"{clientType.Name}.getUserID",
                    Name,
                    PatchCriticality.Security,
                    method,
                    prefix: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Prefix_Client_GetUserID)),
                    optional: optional);
            }

            PatchGetUserID(typeof(Client), optional: false);
            PatchGetUserID(typeof(LidgrenClient), optional: false);
            PatchGetUserID(AccessTools.TypeByName("StardewValley.SDKs.Steam.SteamNetClient"), optional: true);
            PatchGetUserID(AccessTools.TypeByName("StardewValley.SDKs.GogGalaxy.GalaxyNetClient"), optional: true);

            allOk &= ctx.Patch(
                "LidgrenServer.sendVersionInfo",
                Name,
                PatchCriticality.Security,
                AccessTools.Method(typeof(LidgrenServer), "sendVersionInfo"),
                prefix: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Prefix_SendVersionInfo)));
            allOk &= ctx.Patch(
                "LidgrenServer.initialize",
                Name,
                PatchCriticality.Integrity,
                AccessTools.Method(typeof(LidgrenServer), nameof(LidgrenServer.initialize)),
                postfix: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Postfix_LidgrenServer_Initialize)),
                transpiler: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Transpile_LidgrenServer_Initialize)));
            allOk &= ctx.Patch(
                "Server.onDisconnect",
                Name,
                PatchCriticality.Integrity,
                AccessTools.Method(typeof(Server), nameof(Server.onDisconnect)),
                postfix: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Postfix_Server_OnDisconnect)));
            allOk &= ctx.Patch(
                "LidgrenServer.kick",
                Name,
                PatchCriticality.Integrity,
                AccessTools.Method(typeof(LidgrenServer), nameof(LidgrenServer.kick)),
                prefix: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Prefix_LidgrenServer_Kick)));
            allOk &= ctx.Patch(
                "Multiplayer.processIncomingMessage",
                Name,
                PatchCriticality.Integrity,
                AccessTools.Method(typeof(Multiplayer), nameof(Multiplayer.processIncomingMessage)),
                prefix: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Prefix_Multiplayer_ProcessIncomingMessage)));
            allOk &= ctx.Patch(
                "Client.processIncomingMessage",
                Name,
                PatchCriticality.Integrity,
                AccessTools.Method(typeof(Client), "processIncomingMessage", new[] { typeof(IncomingMessage) }),
                prefix: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Prefix_Client_ProcessIncomingMessage)));
            allOk &= ctx.Patch(
                "LidgrenClient.receiveHandshake",
                Name,
                PatchCriticality.Security,
                AccessTools.Method(typeof(LidgrenClient), "receiveHandshake"),
                prefix: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Prefix_ReceiveHandshake)));

            // 3. Sincronización proactiva de tokens y filtro de lista blanca por IP antes de enviar la lista de peones
            allOk &= ctx.Patch(
                "GameServer.sendAvailableFarmhands",
                Name,
                PatchCriticality.Security,
                AccessTools.Method(typeof(GameServer), nameof(GameServer.sendAvailableFarmhands)),
                prefix: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Prefix_SendAvailableFarmhands)));

            // 4. Validación y reclamo autoritativo en el host (GameServer.checkFarmhandRequest)
            allOk &= ctx.Patch(
                "GameServer.checkFarmhandRequest",
                Name,
                PatchCriticality.Security,
                AccessTools.Method(typeof(GameServer), nameof(GameServer.checkFarmhandRequest)),
                prefix: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Prefix_CheckFarmhandRequest)));

            // 5. Bloqueo visual y control de pertenencia de ranuras en FarmhandMenu
            allOk &= ctx.Patch(
                "FarmhandSlot.ctor",
                Name,
                PatchCriticality.Security,
                AccessTools.Constructor(typeof(FarmhandMenu.FarmhandSlot), new[] { typeof(FarmhandMenu), typeof(Farmer) }),
                postfix: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Postfix_FarmhandSlot_Ctor)));

            // 6. Etiqueta visual "[De otro jugador]" en las ranuras bloqueadas
            allOk &= ctx.Patch(
                "FarmhandSlot.drawSlotName",
                Name,
                PatchCriticality.Experience,
                AccessTools.Method(typeof(FarmhandMenu.FarmhandSlot), "drawSlotName"),
                postfix: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Postfix_FarmhandSlot_DrawSlotName)));

            // 7. Ordenación inteligente del menú de peones (personajes propios primero)
            allOk &= ctx.Patch(
                "FarmhandMenu.ctor",
                Name,
                PatchCriticality.Experience,
                AccessTools.Constructor(typeof(FarmhandMenu), new[] { typeof(Client) }),
                postfix: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Postfix_FarmhandMenu_Ctor)));

            // 8. Mostrar el motivo real y huella ECDSA en cliente cuando el servidor rechaza la conexión
            allOk &= ctx.Patch(
                "LidgrenClient.clientRemotelyDisconnected",
                Name,
                PatchCriticality.Experience,
                AccessTools.Method(typeof(LidgrenClient), "clientRemotelyDisconnected", new[] { typeof(NetConnectionStatus), typeof(string) }),
                postfix: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Postfix_LidgrenClient_ClientRemotelyDisconnected)));
            // FarmhandMenu, al ver client.connectionMessage, pasa a approvingFarmhand y llama a
            // Multiplayer.clientRemotelyDisconnected, que vuelve al título con el genérico
            // "The server has closed the connection" y tapa el motivo (p. ej. la huella para #pelican-gate).
            allOk &= ctx.Patch(
                "Multiplayer.clientRemotelyDisconnected",
                Name,
                PatchCriticality.Experience,
                AccessTools.Method(typeof(Multiplayer), nameof(Multiplayer.clientRemotelyDisconnected), new[] { typeof(Multiplayer.DisconnectType) }),
                prefix: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Prefix_Multiplayer_ClientRemotelyDisconnected)));
            allOk &= ctx.Patch(
                "FarmhandMenu.getStatusText",
                Name,
                PatchCriticality.Experience,
                AccessTools.Method(typeof(FarmhandMenu), "getStatusText", Type.EmptyTypes),
                postfix: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Postfix_FarmhandMenu_GetStatusText)));
            allOk &= ctx.Patch(
                "LoadGameMenu.drawStatusText",
                Name,
                PatchCriticality.Experience,
                AccessTools.Method(typeof(LoadGameMenu), "drawStatusText", new[] { typeof(SpriteBatch) }),
                prefix: new HarmonyMethod(typeof(ClientSecurityModule), nameof(Prefix_LoadGameMenu_DrawStatusText)));

            if (allOk)
                ctx.Monitor.Log("[ClientSecurityModule] Parches Harmony de seguridad y posesión aplicados correctamente.", LogLevel.Trace);
        }

        // ─────────────────────────── Parches Harmony ───────────────────────────

        public static void Prefix_Client_SendPlayerIntroduction(Client __instance)
        {
            if (Game1.player == null)
                return;

            Game1.player.modData[ClientVersionGuardModule.ProtocolKey] = ClientVersionGuardModule.ProtocolRevision;

            if (!string.IsNullOrWhiteSpace(ClientIdentity.DeviceFingerprint))
            {
                Game1.player.userID.Value = ClientIdentity.DeviceFingerprint;
            }
        }

        public static void Finalizer_Client_SendPlayerIntroduction()
        {
            Game1.player?.modData.Remove(ClientVersionGuardModule.ProtocolKey);
        }

        public static bool Prefix_Client_GetUserID(ref string __result)
        {
            if (!string.IsNullOrWhiteSpace(ClientIdentity.DeviceFingerprint))
            {
                __result = ClientIdentity.DeviceFingerprint;
                return false;
            }
            return true;
        }

        public static bool Prefix_LidgrenClient_GetUserID(ref string __result) => Prefix_Client_GetUserID(ref __result);

        public static bool Prefix_SendVersionInfo(LidgrenServer __instance, NetIncomingMessage message)
        {
            try
            {
                if (context == null || !Context.IsMainPlayer)
                    return true;

                string clientIp = message?.SenderEndPoint?.Address?.ToString() ?? string.Empty;
                System.Net.IPEndPoint? remoteEndPoint = message?.SenderEndPoint;
                if (string.IsNullOrEmpty(clientIp) || __instance?.server == null || remoteEndPoint == null)
                    return true;

                var challenge = serverChallenges.Issue(clientIp, DateTimeOffset.UtcNow, string.Empty);
                byte[] challengePayload = DeviceAuthWire.PackDiscoveryChallenge(challenge);

                NetOutgoingMessage response = __instance.server.CreateMessage();
                response.Write(Multiplayer.protocolVersion);
                response.Write("StardewValley");
                response.Write(challengePayload);
                __instance.server.SendDiscoveryResponse(response, remoteEndPoint);
                return false;
            }
            catch (Exception ex)
            {
                // Fail-open hacia el handshake vanilla para no romper el descubrimiento en LAN/local.
                LogHandshakeFailureOnce(ex);
                return true;
            }
        }

        private static long lastHandshakeErrorMs;

        private static void LogHandshakeFailureOnce(Exception ex)
        {
            try
            {
                long now = Environment.TickCount64;
                if (now - lastHandshakeErrorMs < 10_000)
                    return;
                lastHandshakeErrorMs = now;
                context?.Monitor.Log($"[ClientSecurity] Fallo inesperado en sendVersionInfo (fail-open a vanilla): {ex.GetType().Name}: {ex.Message}", LogLevel.Warn);
            }
            catch
            {
                // Nunca romper el juego desde el propio manejador de errores.
            }
        }

        public static bool Prefix_ReceiveHandshake(LidgrenClient __instance, NetIncomingMessage msg)
        {
            try
            {
                return Prefix_ReceiveHandshakeInner(__instance, msg);
            }
            catch (Exception ex)
            {
                // Fail-open hacia el handshake vanilla ante paquetes malformados o rarezas del runtime.
                LogHandshakeFailureOnce(ex);
                return true;
            }
        }

        private static bool Prefix_ReceiveHandshakeInner(LidgrenClient __instance, NetIncomingMessage msg)
        {
            int remaining = msg.LengthBytes - (int)(msg.Position / 8);
            if (remaining != DeviceAuthWire.DiscoveryChallengePayloadLength)
                return true;

            byte[] rawPayload = msg.ReadBytes(DeviceAuthWire.DiscoveryChallengePayloadLength);

            if (!DeviceAuthWire.TryParseDiscoveryChallenge(rawPayload, string.Empty, out DeviceAuthChallenge? challenge) || challenge == null)
                return true;

            DeviceKeyPair? keyPair = ClientIdentity.DeviceKey;
            if (keyPair == null && context != null)
            {
                keyPair = ClientIdentity.InitializeDeviceKey(context.Helper);
            }

            if (keyPair == null)
                return true;

            byte[] signBytes = challenge.BuildSignBytes();
            byte[] signature = keyPair.Sign(signBytes);
            byte[] hailPayload = DeviceAuthWire.PackHailPayload(challenge.Nonce, challenge.TimestampUtc, keyPair.ExportPublicKeySpki(), signature);

            NetOutgoingMessage hail = __instance.client.CreateMessage();
            hail.Write(hailPayload);
            __instance.client.Connect(msg.SenderEndPoint.Address.ToString(), msg.SenderEndPoint.Port, hail);
            return false;
        }

        public static int GetDesiredMaximumConnections(int vanillaMax)
        {
            if (context == null)
                return vanillaMax;
            return Math.Max(1, context.Config.EffectiveMaxConcurrentPlayers + context.Config.AdmissionQueueCapacity);
        }

        public static void Postfix_LidgrenServer_Initialize()
        {
            ApplyMultiplayerConcurrencySettings();
        }

        private static void ApplyMultiplayerConcurrencySettings()
        {
            if (context == null)
                return;

            Multiplayer? multiplayer = AccessTools.Field(typeof(Game1), "multiplayer")?.GetValue(null) as Multiplayer;
            if (multiplayer == null)
                return;

            multiplayer.playerLimit = context.Config.EffectiveMaxConcurrentPlayers;
            multiplayer.farmerDeltaBroadcastPeriod = context.Config.ExtendedConcurrency
                ? context.Config.FarmerDeltaBroadcastPeriod
                : 3;
        }

        public static IEnumerable<CodeInstruction> Transpile_LidgrenServer_Initialize(IEnumerable<CodeInstruction> instructions)
        {
            var setMaxConn = AccessTools.PropertySetter(typeof(NetPeerConfiguration), nameof(NetPeerConfiguration.MaximumConnections));
            var helper = AccessTools.Method(typeof(ClientSecurityModule), nameof(GetDesiredMaximumConnections));
            foreach (var instr in instructions)
            {
                if (instr.Calls(setMaxConn))
                {
                    yield return new CodeInstruction(OpCodes.Call, helper);
                }
                yield return instr;
            }
        }

        public static void Prefix_Multiplayer_ProcessIncomingMessage(IncomingMessage msg)
        {
            if (msg == null || !Context.IsMainPlayer)
                return;

            if (msg.MessageType == Multiplayer.disconnecting && msg.FarmerID != 0)
            {
                MarkPlayerDisconnectClassification(msg.FarmerID, DisconnectClassification.VoluntaryExit);
            }
        }

        public static void Prefix_LidgrenServer_Kick(long disconnectee)
        {
            if (Context.IsMainPlayer && disconnectee != 0 && !pendingPlayerDisconnectClassifications.ContainsKey(disconnectee))
            {
                pendingPlayerDisconnectClassifications[disconnectee] = DisconnectClassification.AdminKick;
            }
        }

        public static void Postfix_Server_OnDisconnect(string connectionId)
        {
            if (!Context.IsMainPlayer || context == null || string.IsNullOrWhiteSpace(connectionId))
                return;

            var classification = DisconnectClassification.NetworkDrop;
            if (connectionToPlayerId.Remove(connectionId, out long playerId))
            {
                playerToConnectionId.Remove(playerId);
                if (pendingPlayerDisconnectClassifications.Remove(playerId, out var explicitClass))
                {
                    classification = explicitClass;
                }
            }

            queuedCallbacks.Remove(connectionId);
            pendingUnclaimedOffers.Remove(connectionId);
            var promoted = Admission.OnDisconnected(connectionId, classification, DateTimeOffset.UtcNow);
            context.Monitor.Log($"[Admission] OnDisconnected conn={connectionId} class={classification} promoted={promoted.Count} remainingQueue={queuedCallbacks.Count}", LogLevel.Trace);
            if (promoted.Count > 0 || queuedCallbacks.Count > 0)
            {
                ProcessPromotedAndNotifyQueue(promoted);
            }
        }

        private const string QueueMessageWirePrefix = "Strings\\UI:P4E_Queue:";

        private static string FormatQueuePositionMessage(int position, int capacity)
        {
            string fallback = $"Servidor lleno. Tu posición en la cola de espera: {position}/{capacity}.";
            string textStr = fallback;
            if (context != null)
            {
                var text = context.Helper.Translation.Get("admission.queue_position", new { position, capacity });
                if (text.HasValue())
                    textStr = text.ToString();
            }
            return $"{QueueMessageWirePrefix}{position}/{capacity}:{textStr}";
        }

        public static bool Prefix_Client_ProcessIncomingMessage(Client __instance, IncomingMessage message)
        {
            if (__instance == null || message == null || message.MessageType != Multiplayer.connectionMessage)
                return true;

            // Mientras el cliente espera en cola (o espera a que el host termine de cargar), el juego ya recibió
            // respuesta del servidor; marcamos handshake completado para evitar el timeout fijo de 45s en Client.connect().
            AccessTools.Field(typeof(Client), "hasHandshaked")?.SetValue(__instance, true);
            AccessTools.Field(typeof(Client), "timeoutTime")?.SetValue(__instance, null);

            string raw = message.Reader.ReadString();
            if (raw.StartsWith("Strings\\UI:P4E_Queue:", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("Strings/UI:P4E_Queue:", StringComparison.OrdinalIgnoreCase))
            {
                string rest = raw.Substring(QueueMessageWirePrefix.Length);
                int colonIdx = rest.IndexOf(':');
                string counts = colonIdx >= 0 ? rest.Substring(0, colonIdx) : rest;
                string fallback = colonIdx >= 0 ? rest.Substring(colonIdx + 1) : raw;

                int slashIdx = counts.IndexOf('/');
                if (slashIdx > 0 &&
                    int.TryParse(counts.Substring(0, slashIdx), out int pos) &&
                    int.TryParse(counts.Substring(slashIdx + 1), out int cap) &&
                    context != null)
                {
                    var text = context.Helper.Translation.Get("admission.queue_position", new { position = pos, capacity = cap });
                    __instance.connectionMessage = text.HasValue() ? text.ToString() : fallback;
                }
                else
                {
                    __instance.connectionMessage = fallback;
                }
                return false;
            }

            try
            {
                __instance.connectionMessage = Game1.content.LoadString(raw);
            }
            catch
            {
                __instance.connectionMessage = raw;
            }
            return false;
        }

        private static string GetAdmissionQueueFullMessage()
        {
            string fallback = "El servidor y la cola de espera están llenos. Inténtalo más tarde.";
            if (context == null)
                return fallback;
            var text = context.Helper.Translation.Get("admission.queue_full");
            return text.HasValue() ? text.ToString() : fallback;
        }

        private static void ProcessPromotedAndNotifyQueue(IReadOnlyList<QueuedConnectionInfo> promoted)
        {
            foreach (var item in promoted)
            {
                bool hasCb = queuedCallbacks.Remove(item.ConnectionId, out var cb);
                bool active = hasCb && cb != null && cb.GameServer.isConnectionActive(item.ConnectionId);
                context?.Monitor.Log($"[Admission] Promote conn={item.ConnectionId} hasCb={hasCb} isActive={active}", LogLevel.Trace);
                if (active && cb != null)
                {
                    cb.GameServer.sendAvailableFarmhands(cb.UserId, item.ConnectionId, cb.SendMessage);
                }
            }

            if (context == null)
                return;

            var remaining = Admission.GetQueueSnapshot();
            foreach (var entry in remaining)
            {
                if (queuedCallbacks.TryGetValue(entry.ConnectionId, out var cb) && cb.GameServer.isConnectionActive(entry.ConnectionId))
                {
                    cb.SendMessage(new OutgoingMessage(
                        Multiplayer.connectionMessage,
                        Game1.player,
                        FormatQueuePositionMessage(entry.Position, context.Config.AdmissionQueueCapacity)));
                }
            }
        }

        public static bool Prefix_SendAvailableFarmhands(
            GameServer __instance,
            string userId,
            string connectionId,
            Action<OutgoingMessage> sendMessage)
        {
            ConcurrencyMetricsTracker.MarkConnectionHandshakeStart(connectionId);
            SyncServerTokensFromWorldState();

            string verifiedFingerprint = string.Empty;
            bool requireWhitelistForConn = false;

            if (context != null && Context.IsMainPlayer)
            {
                string remoteIp = ResolveRemoteIpByConnectionId(connectionId);
                bool isLoopback = ClientPairingLogic.IsLoopbackIp(remoteIp);
                requireWhitelistForConn = context.Config.RequirePairingWhitelist && !isLoopback;

                if (requireWhitelistForConn)
                {
                    if (!HasValidEarlyProof(connectionId, remoteIp, out verifiedFingerprint, out bool alreadyHandled))
                    {
                        if (!alreadyHandled)
                        {
                            RecordBlockedAttempt(remoteIp, userId);
                            DisconnectConnectionById(connectionId, "Acceso denegado: debes contar con un cliente actualizado y dispositivo autorizado.");
                        }
                        return false;
                    }

                    if (!FarmhandAuthLogic.CanAccessFarmhandList(context.WorldState, true, isLoopback, verifiedFingerprint, out string failureReason))
                    {
                        RecordBlockedAttempt(remoteIp, verifiedFingerprint);
                        DisconnectConnectionById(connectionId, failureReason);
                        return false;
                    }
                }
                else
                {
                    TryVerifyConnectionHail(connectionId, remoteIp, out verifiedFingerprint, out _);
                }
            }

            string callerIdentity = !string.IsNullOrEmpty(verifiedFingerprint)
                ? verifiedFingerprint
                : (!string.IsNullOrWhiteSpace(userId) ? userId.Trim() : string.Empty);

            // TASK-2402: Cola de admisión y reservas de reconexión
            if (context != null && Context.IsMainPlayer)
            {
                string identityKey = !string.IsNullOrEmpty(callerIdentity) ? callerIdentity : $"conn:{connectionId}";
                var decision = Admission.TryRequestAdmission(connectionId, identityKey, DateTimeOffset.UtcNow);
                if (decision.Outcome == AdmissionOutcome.Rejected)
                {
                    DisconnectConnectionById(connectionId, GetAdmissionQueueFullMessage());
                    return false;
                }

                if (decision.Outcome == AdmissionOutcome.Queued)
                {
                    queuedCallbacks[connectionId] = new QueuedConnectionCallbacks(__instance, userId, sendMessage);
                    context.Monitor.Log($"[Admission] Queued conn={connectionId} pos={decision.QueuePosition}/{context.Config.AdmissionQueueCapacity}", LogLevel.Trace);
                    sendMessage(new OutgoingMessage(
                        Multiplayer.connectionMessage,
                        Game1.player,
                        FormatQueuePositionMessage(decision.QueuePosition, context.Config.AdmissionQueueCapacity)));
                    return false;
                }

                queuedCallbacks.Remove(connectionId);
            }

            // TASK-2404: Cuando el juego está disponible, filtrar la lista de peones para enviar solo
            // el peón ligado al dispositivo o un único peón sin reclamar (nunca exponer los de otros ni saturar el saludo).
            if (context != null && Context.IsMainPlayer && __instance.isGameAvailable() && Game1.netWorldState?.Value?.farmhandData != null)
            {
                var multiplayer = context.Helper.Reflection.GetField<Multiplayer>(typeof(Game1), "multiplayer").GetValue();
                var availableRefs = new Dictionary<long, NetRef<Farmer>>();
                var candidates = new List<(long PlayerId, bool IsUnclaimed)>();
                var farmhandUserIds = new Dictionary<long, string?>();
                foreach (NetRef<Farmer> netRef in Game1.netWorldState.Value.farmhandData.FieldDict.Values)
                {
                    Farmer f = netRef.Value;
                    if (f == null)
                        continue;
                    if ((!f.isActive() || multiplayer.isDisconnecting(f.UniqueMultiplayerID)) && __instance.IsFarmhandAvailable(f))
                    {
                        long id = f.UniqueMultiplayerID;
                        availableRefs[id] = netRef;
                        candidates.Add((id, string.IsNullOrWhiteSpace(f.userID.Value)));
                        farmhandUserIds[id] = f.userID.Value;
                    }
                }

                var reservedOtherOffers = new HashSet<long>();
                foreach (var kv in pendingUnclaimedOffers)
                {
                    if (!string.Equals(kv.Key, connectionId, StringComparison.Ordinal))
                        reservedOtherOffers.Add(kv.Value);
                }

                IReadOnlyList<long> filteredIds = FarmhandAuthLogic.FilterAvailableFarmhandIds(
                    context.WorldState,
                    callerIdentity,
                    candidates,
                    requireWhitelist: requireWhitelistForConn,
                    farmhandUserIds: farmhandUserIds,
                    reservedUnclaimedIds: reservedOtherOffers);

                if (filteredIds.Count == 0
                    && requireWhitelistForConn
                    && !string.IsNullOrEmpty(callerIdentity)
                    && ServerDeviceRegistry.IsDeviceAuthorized(context.WorldState, callerIdentity, out AuthorizedDevice? callerDev)
                    && callerDev != null
                    && callerDev.BoundPlayerId != 0
                    && Game1.getOnlineFarmers().Any(p => p != null && p.UniqueMultiplayerID == callerDev.BoundPlayerId))
                {
                    context.Monitor.Log($"[ClientSecurity] Conexión {connectionId} ({callerIdentity[..Math.Min(12, callerIdentity.Length)]}...) rechazada: el peón {callerDev.BoundPlayerId} ya está conectado desde otro dispositivo.", LogLevel.Info);
                    DisconnectConnectionById(connectionId, "Tu granjero ya está conectado desde otro dispositivo.");
                    return false;
                }

                if (filteredIds.Count == 1
                    && availableRefs.TryGetValue(filteredIds[0], out NetRef<Farmer>? offeredRef)
                    && string.IsNullOrWhiteSpace(offeredRef.Value?.userID.Value))
                {
                    pendingUnclaimedOffers[connectionId] = filteredIds[0];
                }
                else
                {
                    pendingUnclaimedOffers.Remove(connectionId);
                }

                using var memoryStream = new MemoryStream();
                using var binaryWriter = new BinaryWriter(memoryStream);
                binaryWriter.Write(Game1.year);
                binaryWriter.Write(Game1.seasonIndex);
                binaryWriter.Write(Game1.dayOfMonth);
                binaryWriter.Write((byte)filteredIds.Count);
                foreach (long id in filteredIds)
                {
                    if (!availableRefs.TryGetValue(id, out NetRef<Farmer>? item))
                        continue;
                    Farmer? itemFarmer = item.Value;
                    string? savedUserId = itemFarmer?.userID.Value;
                    try
                    {
                        if (itemFarmer != null && !string.IsNullOrEmpty(callerIdentity))
                        {
                            context.WorldState.Players.TryGetValue(id, out PlayerRecord? rec);
                            itemFarmer.userID.Value = FarmhandAuthLogic.GetSanitizedFarmhandUserId(context.WorldState, id, rec, callerIdentity);
                        }
                        item.Serializer = SaveSerializer.GetSerializer(typeof(Farmer));
                        item.WriteFull(binaryWriter);
                    }
                    finally
                    {
                        item.Serializer = null;
                        if (itemFarmer != null)
                            itemFarmer.userID.Value = savedUserId;
                    }
                }

                memoryStream.Seek(0L, SeekOrigin.Begin);
                context.Monitor.Log($"[Admission] Sending {filteredIds.Count} filtered farmhand(s) ({memoryStream.Length} B) to conn={connectionId}.", LogLevel.Trace);
                sendMessage(new OutgoingMessage(9, Game1.player, memoryStream.ToArray()));
                return false;
            }

            return true;
        }

        public static bool Prefix_CheckFarmhandRequest(
            GameServer __instance,
            ref string userId,
            string connectionId,
            NetFarmerRoot farmer,
            Action<OutgoingMessage> sendMessage)
        {
            if (farmer?.Value == null)
            {
                __instance.sendAvailableFarmhands(userId, connectionId, sendMessage);
                return false;
            }

            bool compatible = farmer.Value.modData.TryGetValue(ClientVersionGuardModule.ProtocolKey, out string? protocol)
                && protocol == ClientVersionGuardModule.ProtocolRevision;
            farmer.Value.modData.Remove(ClientVersionGuardModule.ProtocolKey);
            if (context?.Config.RequireClientMod == true && !compatible)
            {
                context.Monitor.Log("[ClientVersionGuard] Cliente rechazado: actualiza las DLL del mod y reinicia Stardew.", LogLevel.Warn);
                DisconnectConnectionById(connectionId, "Se requiere actualizar Pelican 4Ever a la versión del servidor.");
                return false;
            }

            long farmhandId = farmer.Value.UniqueMultiplayerID;
            ConcurrencyMetricsTracker.BindConnectionToPlayer(connectionId, farmhandId);
            if (!Game1.netWorldState.Value.farmhandData.TryGetValue(farmhandId, out Farmer? serverFarmer) || serverFarmer == null)
            {
                context?.Monitor.Log($"[ClientSecurity] El peón {farmhandId} pedido por la conexión {connectionId} ya no existe; se reenvía la lista.", LogLevel.Warn);
                __instance.sendAvailableFarmhands(userId, connectionId, sendMessage);
                return false;
            }

            pendingUnclaimedOffers.Remove(connectionId);

            if (context != null)
            {
                string remoteIp = ResolveRemoteIpByConnectionId(connectionId);
                bool isLoopback = ClientPairingLogic.IsLoopbackIp(remoteIp);

                if (context.Config.RequirePairingWhitelist && !isLoopback)
                {
                    if (!HasValidEarlyProof(connectionId, remoteIp, out string verifiedFingerprint, out bool alreadyHandled))
                    {
                        if (!alreadyHandled)
                        {
                            context.Monitor.Log("[ClientSecurity] Rechazado intento de selección de ranura sin prueba de posesión de clave válida.", LogLevel.Warn);
                            DisconnectConnectionById(connectionId, "No se ha verificado la identidad del dispositivo.");
                        }
                        return false;
                    }

                    if (!string.IsNullOrEmpty(remoteIp))
                    {
                        playerRemoteIps[farmhandId] = remoteIp;
                    }

                    var slotAuth = FarmhandAuthLogic.AuthorizeSlotSelection(
                        context.WorldState,
                        farmhandId,
                        verifiedFingerprint,
                        out string slotMessage);

                    if (slotAuth == SlotSelectionResult.DeniedBelongsToAnother ||
                        slotAuth == SlotSelectionResult.DeniedAlreadyHasBoundPlayer ||
                        slotAuth == SlotSelectionResult.DeniedDeviceNotAuthorized ||
                        slotAuth == SlotSelectionResult.DeniedNoIdentity)
                    {
                        context.Monitor.Log($"[ClientSecurity] RECHAZADO: Conexión {connectionId} ({verifiedFingerprint[..12]}...) no puede acceder a ranura {farmhandId}: {slotMessage}", LogLevel.Warn);
                        __instance.sendAvailableFarmhands(userId, connectionId, sendMessage);
                        return false;
                    }

                    var playerRecord = context.WorldState.GetOrCreatePlayer(farmhandId, serverFarmer.Name);
                    bool identitySynced = false;

                    if (slotAuth == SlotSelectionResult.AllowedClaimedNew)
                    {
                        if (context.WorldState.AuthorizedDevices.TryGetValue(verifiedFingerprint, out AuthorizedDevice? dev) && dev != null)
                        {
                            dev.BoundPlayerId = farmhandId;
                            if (!string.IsNullOrWhiteSpace(dev.Alias))
                                playerRecord.DiscordAlias = dev.Alias;
                            if (!string.IsNullOrWhiteSpace(dev.DiscordUserId))
                                playerRecord.DiscordUserId = dev.DiscordUserId;
                        }
                        playerRecord.OwnerToken = verifiedFingerprint;
                        serverFarmer.userID.Value = verifiedFingerprint;
                        SavePairingSidecar();
                        PersistenceModule.FlushToSaveData(context, "SlotClaimed");
                        context.Monitor.Log($"[ClientSecurity] Peón libre {farmhandId} ('{serverFarmer.Name}') reclamado por el dispositivo {verifiedFingerprint[..12]}...", LogLevel.Info);
                    }
                    else if (context.WorldState.AuthorizedDevices.TryGetValue(verifiedFingerprint, out AuthorizedDevice? boundDev) && boundDev != null)
                    {
                        context.Monitor.Log($"[ClientSecurity] Acceso concedido al peón {farmhandId} ('{serverFarmer.Name}') desde dispositivo '{boundDev.Alias}' ({verifiedFingerprint[..12]}...).", LogLevel.Info);
                        if (!string.IsNullOrWhiteSpace(boundDev.Alias) && string.IsNullOrWhiteSpace(playerRecord.DiscordAlias))
                        {
                            playerRecord.DiscordAlias = boundDev.Alias;
                            identitySynced = true;
                        }
                        if (!string.IsNullOrWhiteSpace(boundDev.DiscordUserId) && string.IsNullOrWhiteSpace(playerRecord.DiscordUserId))
                        {
                            playerRecord.DiscordUserId = boundDev.DiscordUserId;
                            identitySynced = true;
                        }
                        if (identitySynced)
                            PersistenceModule.FlushToSaveData(context, "DiscordIdentitySync");
                    }

                    // Vanilla GameServer.authCheck compara farmhandData[id].userID.Value == userId; alinear con el dispositivo autorizado que entra.
                    serverFarmer.userID.Value = verifiedFingerprint;
                    userId = verifiedFingerprint;
                    connectionToPlayerId[connectionId] = farmhandId;
                    playerToConnectionId[farmhandId] = connectionId;
                    return true;
                }

                if (TryVerifyConnectionHail(connectionId, remoteIp, out string verifiedFp, out _))
                {
                    if (!string.IsNullOrEmpty(remoteIp))
                    {
                        playerRemoteIps[farmhandId] = remoteIp;
                    }

                    var playerRecord = context.WorldState.GetOrCreatePlayer(farmhandId, serverFarmer.Name);
                    if (string.IsNullOrWhiteSpace(playerRecord.OwnerToken))
                    {
                        playerRecord.OwnerToken = verifiedFp;
                        if (string.IsNullOrWhiteSpace(serverFarmer.userID.Value))
                            serverFarmer.userID.Value = verifiedFp;
                        if (context.WorldState.AuthorizedDevices.TryGetValue(verifiedFp, out AuthorizedDevice? dev) && dev != null)
                        {
                            if (dev.BoundPlayerId == 0)
                                dev.BoundPlayerId = farmhandId;
                            if (!string.IsNullOrWhiteSpace(dev.Alias))
                                playerRecord.DiscordAlias = dev.Alias;
                            if (!string.IsNullOrWhiteSpace(dev.DiscordUserId))
                                playerRecord.DiscordUserId = dev.DiscordUserId;
                        }
                        SavePairingSidecar();
                        PersistenceModule.FlushToSaveData(context, "SlotClaimed");
                    }
                    else if (ServerDeviceRegistry.IsDeviceBoundToPlayer(context.WorldState, verifiedFp, farmhandId)
                             || string.Equals(playerRecord.OwnerToken.Trim(), verifiedFp, StringComparison.OrdinalIgnoreCase))
                    {
                        serverFarmer.userID.Value = verifiedFp;
                    }

                    userId = verifiedFp;
                }
            }

            connectionToPlayerId[connectionId] = farmhandId;
            playerToConnectionId[farmhandId] = connectionId;
            return true;
        }

        public static void Postfix_FarmhandSlot_Ctor(FarmhandMenu.FarmhandSlot __instance, Farmer farmer)
        {
            if (farmer != null)
            {
                string slotIdentifier = farmer.userID.Value ?? string.Empty;
                bool belongsToAnother = PlayerAuthLogic.BelongsToAnotherClient(
                    slotIdentifier,
                    ClientIdentity.DeviceFingerprint);

                // Sobrescribe el valor calculado por el juego nativo (que comparó contra GetUserID() de Steam/GOG)
                AccessTools.Field(typeof(FarmhandMenu.FarmhandSlot), "_belongsToAnotherPlayer")?.SetValue(__instance, belongsToAnother);
            }
        }

        public static void Postfix_FarmhandSlot_DrawSlotName(FarmhandMenu.FarmhandSlot __instance, SpriteBatch b, int i)
        {
            if (__instance.BelongsToAnotherPlayer())
            {
                var menu = AccessTools.Field(typeof(FarmhandMenu.FarmhandSlot), "menu")?.GetValue(__instance) as FarmhandMenu;
                if (menu != null && i < menu.slotButtons.Count)
                {
                    var btn = menu.slotButtons[i];
                    Vector2 pos = new Vector2(btn.bounds.X + 128 + 36, btn.bounds.Y + 68);
                    Utility.drawTextWithShadow(b, "[De otro jugador]", Game1.smallFont, pos, Color.IndianRed);
                }
            }
        }

        public static void Postfix_FarmhandMenu_Ctor(FarmhandMenu __instance)
        {
            if (__instance.MenuSlots == null || __instance.MenuSlots.Count <= 1)
                return;

            __instance.MenuSlots.Sort((a, b) =>
            {
                int Score(LoadGameMenu.MenuSlot slot)
                {
                    if (slot is FarmhandMenu.FarmhandSlot fs)
                    {
                        if (fs.BelongsToAnotherPlayer())
                            return 2; // Partidas de otros al final
                        if (fs.Farmer.isCustomized.Value)
                            return 0; // Mis personajes primero
                        return 1; // Hueco libre nuevo en medio
                    }
                    return 1;
                }

                return Score(a).CompareTo(Score(b));
            });
        }

        public static void Postfix_LidgrenClient_ClientRemotelyDisconnected(LidgrenClient __instance, NetConnectionStatus status, string message)
        {
            _ = status;
            if (__instance == null || string.IsNullOrWhiteSpace(message))
                return;
            if (string.Equals(message, Multiplayer.kicked, StringComparison.Ordinal) ||
                string.Equals(message, "Timed out", StringComparison.OrdinalIgnoreCase))
                return;

            pendingServerDisconnectReason = message;
            pendingServerDisconnectReasonUtc = DateTimeOffset.UtcNow;

            if (!string.Equals(__instance.connectionMessage, message, StringComparison.Ordinal))
            {
                __instance.connectionMessage = message;
                context?.Monitor.Log($"[ClientSecurity] Desconectado por el servidor: {message}", LogLevel.Alert);
            }
        }

        /// <summary>Motivo textual del último rechazo remoto, para mostrarlo en lugar del aviso genérico al volver al título.</summary>
        private static string? pendingServerDisconnectReason;
        private static DateTimeOffset pendingServerDisconnectReasonUtc;
        private static readonly TimeSpan ServerDisconnectReasonTtl = TimeSpan.FromSeconds(30);

        public static bool Prefix_Multiplayer_ClientRemotelyDisconnected(Multiplayer.DisconnectType disconnectType)
        {
            string? reason = pendingServerDisconnectReason;
            pendingServerDisconnectReason = null;
            if (string.IsNullOrWhiteSpace(reason) ||
                DateTimeOffset.UtcNow - pendingServerDisconnectReasonUtc > ServerDisconnectReasonTtl ||
                !Game1.game1.IsMainInstance)
            {
                return true;
            }

            try
            {
                Multiplayer.LogDisconnect(disconnectType);
                Game1.ExitToTitle(() =>
                {
                    (Game1.activeClickableMenu as TitleMenu)?.skipToTitleButtons();
                    // ConfirmationDialog dimensiona su ancho con el texto sin partir: lo partimos antes para que no se salga de pantalla.
                    int maxWidth = Math.Max(320, Math.Min(900, Game1.uiViewport.Width - 256));
                    string wrapped = Game1.parseText(reason, Game1.dialogueFont, maxWidth);
                    TitleMenu.subMenu = new ConfirmationDialog(wrapped, null)
                    {
                        okButton = { visible = false }
                    };
                });
                return false;
            }
            catch (Exception ex)
            {
                context?.Monitor.Log($"[ClientSecurity] No se pudo mostrar el motivo de desconexión: {ex.GetType().Name}.", LogLevel.Warn);
                return true;
            }
        }

        public static void Postfix_FarmhandMenu_GetStatusText(FarmhandMenu __instance, ref string __result)
        {
            if (__instance?.client != null && __instance.client.timedOut && !string.IsNullOrWhiteSpace(__instance.client.connectionMessage))
            {
                __result = __instance.client.connectionMessage;
            }
        }

        public static bool Prefix_LoadGameMenu_DrawStatusText(LoadGameMenu __instance, SpriteBatch b)
        {
            if (__instance is FarmhandMenu fh && fh.client != null && fh.client.timedOut && !string.IsNullOrWhiteSpace(fh.client.connectionMessage))
            {
                string wrapped = Game1.parseText(fh.client.connectionMessage, Game1.dialogueFont, Math.Max(320, __instance.width - 96));
                Vector2 size = Game1.dialogueFont.MeasureString(wrapped);
                Vector2 pos = new Vector2(
                    __instance.xPositionOnScreen + (__instance.width - size.X) / 2f,
                    __instance.yPositionOnScreen + (__instance.height - size.Y) / 2f);
                Utility.drawTextWithShadow(b, wrapped, Game1.dialogueFont, pos, Game1.textColor);
                return false;
            }
            return true;
        }
    }
}
