using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Pelican4Ever.Core.Admin;
using Pelican4Ever.Core.Players;
using Pelican4Ever.Core.Time;
using Pelican4Ever.Modules;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Locations;

namespace Pelican4Ever.Framework
{
    /// <summary>
    /// Escribe de forma atómica el fichero de estado público de solo lectura por partida
    /// (<c>pelican-player-state-v1</c>, SV-981), ligado a su identidad y libre de credenciales.
    /// </summary>
    public static class PlayerStateFileWriter
    {
        private static string currentLoadId = string.Empty;

        public static string CurrentLoadId => currentLoadId;

        public static string ResetLoadId()
        {
            currentLoadId = Guid.NewGuid().ToString("N");
            return currentLoadId;
        }

        public static void ClearLoadId()
        {
            currentLoadId = string.Empty;
        }

        public static bool TryWriteSnapshot(ModContext? context, string trigger)
        {
            if (context == null || !context.IsModEnabled || !Context.IsMainPlayer || !Context.IsWorldReady)
                return false;

            string? tempPath = null;
            try
            {
                string saveFolder = Constants.SaveFolderName ?? string.Empty;
                string uniqueId = Game1.uniqueIDForThisGame.ToString(CultureInfo.InvariantCulture);
                if (string.IsNullOrWhiteSpace(saveFolder) || string.IsNullOrWhiteSpace(uniqueId) || Game1.Date == null)
                    return false;

                string loadId = string.IsNullOrWhiteSpace(currentLoadId) ? ResetLoadId() : currentLoadId;
                string outputPath = PlayerStateSnapshotLogic.ResolveOutputPath(
                    context.Config.PlayerStateFilePath,
                    Environment.GetEnvironmentVariable(PlayerStateSnapshotLogic.OverrideEnvVarName),
                    Constants.DataPath,
                    saveFolder);

                DateTimeOffset utcNow = DateTimeOffset.UtcNow;
                PlayerStateSnapshotDto snapshot = BuildSnapshot(context, trigger, saveFolder, uniqueId, loadId, utcNow);
                string json = PlayerStateSnapshotLogic.SerializeAndVerify(snapshot);

                string? directory = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                tempPath = $"{outputPath}.{Environment.ProcessId}.tmp";
                File.WriteAllText(tempPath, json, Encoding.UTF8);
                File.Move(tempPath, outputPath, overwrite: true);
                tempPath = null;

                context.Monitor.Log($"[PlayerStateFile] Instantánea de estado escrita ({trigger}): {outputPath}", LogLevel.Trace);
                return true;
            }
            catch (Exception ex)
            {
                if (!string.IsNullOrEmpty(tempPath) && File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); }
                    catch { }
                }

                context.Monitor.Log($"[PlayerStateFile] No se pudo escribir el fichero de estado ({trigger}): {ex.Message}", LogLevel.Warn);
                return false;
            }
        }

        private static PlayerStateSnapshotDto BuildSnapshot(
            ModContext context,
            string trigger,
            string saveFolder,
            string uniqueId,
            string loadId,
            DateTimeOffset utcNow)
        {
            var cfg = context.Config;
            var state = context.WorldState;
            DateTime localNow = ServerTime.ToLocal(utcNow, ServerTime.ResolveTimeZone(cfg.TimeZoneId));
            TimeSpan rolloverTime = cfg.ParsedCalendarDayChangeTime;
            TimeSpan untilRollover = rolloverTime - localNow.TimeOfDay;
            if (untilRollover <= TimeSpan.Zero)
                untilRollover += TimeSpan.FromDays(1);
            DateTime nextRolloverLocal = localNow.Add(untilRollover);

            HostHealthDto healthDto = context.HealthTracker.BuildDto(utcNow);
            int today = Game1.Date.TotalDays;
            long hostId = Game1.MasterPlayer?.UniqueMultiplayerID ?? 0;

            var onlineFarmers = Game1.getOnlineFarmers()
                .Where(f => f != null)
                .ToDictionary(f => f.UniqueMultiplayerID, f => f);

            var players = new List<PlayerStateResidentDto>();
            foreach (PlayerRecord p in state.Players.Values.OrderBy(p => p.UniqueMultiplayerID))
            {
                bool isOnline = onlineFarmers.TryGetValue(p.UniqueMultiplayerID, out Farmer? farmer);
                var residence = state.FindResidenceOf(p.UniqueMultiplayerID);
                bool isAgentHost = p.UniqueMultiplayerID == hostId && cfg.AgentHost;
                bool isInHome = isAgentHost && isOnline && farmer?.currentLocation is FarmHouse;

                players.Add(new PlayerStateResidentDto
                {
                    PlayerId = p.UniqueMultiplayerID,
                    PlayerIdDigest = PlayerStateSnapshotLogic.ComputePlayerIdDigest(p.UniqueMultiplayerID),
                    SaveId = PlayerStateSnapshotLogic.ComputePlayerSaveId(uniqueId, p.UniqueMultiplayerID),
                    Name = !string.IsNullOrWhiteSpace(p.PlayerName) ? p.PlayerName : (farmer?.Name ?? string.Empty),
                    IsHost = p.UniqueMultiplayerID == hostId,
                    IsClaimed = PlayerAuthLogic.IsClaimed(p),
                    IsOnline = isOnline,
                    LocationName = isOnline ? (farmer?.currentLocation?.NameOrUniqueName ?? string.Empty) : string.Empty,
                    ResidenceSlotId = residence?.FarmSlotId ?? (p.FarmSlotId ?? string.Empty),
                    ResidenceDoorId = residence?.DoorId ?? string.Empty,
                    ResidenceFarmType = residence?.FarmType ?? string.Empty,
                    SleepState = SleepPolicy.GetState(p, today, isOnline, isAgentHost, isInHome).ToString(),
                    LastActiveGameDay = p.LastActiveGameDay,
                    RestedOnGameDay = p.RestedOnGameDay,
                    LastOutcome = p.LastOutcome.ToString()
                });
            }

            var topology = BridgeMapTopologyBuilder.Build(
                cfg.FarmSlotCount,
                FarmSlotModule.RegisteredDoors.Select(d => d.ToDoorSpec()).ToList(),
                state.Doors,
                state.Annexes,
                Game1.player?.UniqueMultiplayerID);

            return new PlayerStateSnapshotDto
            {
                SchemaVersion = PlayerStateSnapshotLogic.CurrentSchemaVersion,
                GeneratedAtUtc = utcNow.ToString("O"),
                Trigger = string.IsNullOrWhiteSpace(trigger) ? "Save" : trigger.Trim(),
                Save = new PlayerStateSaveIdentityDto
                {
                    SaveFolderName = saveFolder,
                    UniqueIdForThisGame = uniqueId,
                    LoadId = loadId,
                    FarmName = Game1.MasterPlayer?.farmName.Value ?? string.Empty
                },
                Health = new PlayerStateHealthDto
                {
                    Status = string.IsNullOrWhiteSpace(healthDto.Status) ? HostHealthStatus.Ok.ToString() : healthDto.Status,
                    SaveLoaded = true,
                    LastTickUtc = string.IsNullOrWhiteSpace(healthDto.LastTickUtc) ? utcNow.ToString("O") : healthDto.LastTickUtc,
                    ModVersion = string.IsNullOrWhiteSpace(healthDto.ModVersion) ? context.Manifest.Version.ToString() : healthDto.ModVersion,
                    GameVersion = string.IsNullOrWhiteSpace(healthDto.GameVersion) ? Game1.version : healthDto.GameVersion,
                    SmapiVersion = string.IsNullOrWhiteSpace(healthDto.SmapiVersion) ? Constants.ApiVersion.ToString() : healthDto.SmapiVersion
                },
                Clock = new PlayerStateClockDto
                {
                    RealTimeUtc = utcNow.ToString("O"),
                    LocalTime = localNow.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                    TimeZoneId = cfg.TimeZoneId,
                    GameTimeOfDay = Game1.timeOfDay,
                    TotalGameDays = today,
                    Year = Game1.year,
                    Season = Game1.currentSeason ?? "spring",
                    DayOfMonth = Game1.dayOfMonth,
                    IsNightHold = RealTimeClockModule.IsNightHold,
                    NextRolloverLocalTime = nextRolloverLocal.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                    SecondsUntilNextRollover = Math.Max(0, (int)untilRollover.TotalSeconds),
                    LastRolloverGameDay = state.LastRolloverGameDay,
                    SaveFolderName = saveFolder,
                    IsMultiplayerServer = Game1.IsServer && Game1.server != null
                },
                Players = players,
                BridgeTopology = topology
            };
        }
    }
}
