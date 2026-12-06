using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Pelican4Ever.Core.Admin;
using Pelican4Ever.Core.Config;
using Pelican4Ever.Core.World;
using Pelican4Ever.Framework;
using Pelican4Ever.Models;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.GameData;
using StardewValley.Menus;
using StardewValley.Network;

namespace Pelican4Ever.Modules
{
    public sealed partial class FarmSlotModule
    {
        /// <summary>Motor de aforo por mapa y reservas previas al fundido (ADR-0011, TASK-3005).</summary>
        public static readonly LocationCapacityLogic LocationCapacity = new();

        /// <summary>Seguimiento por receptor de copias completas y deltas para raíces residenciales (ADR-0011, TASK-3006).</summary>
        public static readonly ResidenceRootSyncTracker ResidenceSyncTracker = new();

        private static bool hostSyncedExtendedConcurrency;
        private static int hostDefaultLocationCapacity = ServerConfig.DefaultMapCapacity;
        private static readonly Dictionary<string, int> hostLocationCapacityOverrides = new(StringComparer.OrdinalIgnoreCase);
        private static int hostFarmerDeltaBroadcastPeriod = 3;
        private static bool extendedConcurrencyServerPatchesApplied;
        private static bool extendedConcurrencyClientPatchesApplied;

        private sealed class PendingWarpAuthState
        {
            public LocationRequest OriginalRequest = null!;
            public int WarpOffsetX;
            public int WarpOffsetY;
            public long AttemptId;
            public string TargetLocation = string.Empty;
            public string ResolvedTargetLocation = string.Empty;
            public bool IsStructure;
            public int TileX;
            public int TileY;
            public int FacingDirection;
            public LocationEntryOrigin Origin;
            public long SentAtMs;
        }

        private sealed class ForcedEntryOriginScope : IDisposable
        {
            private bool disposed;

            public void Dispose()
            {
                if (disposed)
                    return;
                disposed = true;
                if (forcedEntryOriginStack.Count > 0)
                    forcedEntryOriginStack.Pop();
            }
        }

        private static PendingWarpAuthState? pendingClientWarpAuth;
        private static long nextWarpAttemptId;
        private static long approvedWarpAttemptId;
        private static string? approvedEffectiveTarget;
        private static string? approvedOriginalTarget;
        private static string? deniedWarpTarget;
        private static int deniedWarpCooldownTicks;
        private static readonly Dictionary<string, LocationOccupancyEntryDto> replicatedLocationOccupancy = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<long, string> lastObservedPlayerRoots = new();
        private static readonly Dictionary<long, string> lastObservedPlayerLocations = new();
        private static readonly Stack<LocationEntryOrigin> forcedEntryOriginStack = new();
        private static int inReadActiveLocationDepth;
        private static int lastOccupancySyncTick;
        private static string lastOccupancySyncSignature = string.Empty;
        private static MethodInfo? gameServerSendLocationMethod;
        private static FieldInfo? game1MultiplayerField;

        public static IDisposable BeginForcedEntryOrigin(LocationEntryOrigin origin)
        {
            forcedEntryOriginStack.Push(origin);
            return new ForcedEntryOriginScope();
        }

        private static LocationEntryOrigin CurrentEntryOrigin()
        {
            return forcedEntryOriginStack.Count > 0
                ? forcedEntryOriginStack.Peek()
                : LocationEntryOrigin.Voluntary;
        }

        private static bool IsExtendedConcurrencyActive()
        {
            if (context == null)
                return false;
            return Context.IsMainPlayer ? context.Config.ExtendedConcurrency : hostSyncedExtendedConcurrency;
        }

        private static void ConfigureLocationCapacity()
        {
            if (context == null)
                return;

            if (Context.IsMainPlayer)
            {
                LocationCapacity.Configure(
                    context.Config.ExtendedConcurrency,
                    context.Config.DefaultLocationCapacity,
                    context.Config.LocationCapacityOverrides);
            }
            else
            {
                LocationCapacity.Configure(
                    hostSyncedExtendedConcurrency,
                    hostDefaultLocationCapacity,
                    hostLocationCapacityOverrides);
            }
        }

        private static void ApplyClientFarmerDeltaBroadcastPeriod(int period)
        {
            Multiplayer? mp = GetMultiplayerInstance();
            if (mp != null)
            {
                mp.farmerDeltaBroadcastPeriod = Math.Clamp(period, 1, 15);
            }
        }

        private static void ResetHostConcurrencyStateOnSaveLoaded()
        {
            LocationCapacity.Clear();
            ResidenceSyncTracker.Clear();
            lastObservedPlayerRoots.Clear();
            lastObservedPlayerLocations.Clear();
            forcedEntryOriginStack.Clear();
            lastOccupancySyncSignature = string.Empty;
            lastOccupancySyncTick = 0;
            ConfigureLocationCapacity();
        }

        private static void ResetClientConcurrencyStateOnSaveLoaded()
        {
            LocationCapacity.Clear();
            ResidenceSyncTracker.Clear();
            pendingClientWarpAuth = null;
            approvedWarpAttemptId = 0;
            approvedEffectiveTarget = null;
            approvedOriginalTarget = null;
            deniedWarpTarget = null;
            deniedWarpCooldownTicks = 0;
            replicatedLocationOccupancy.Clear();
            lastObservedPlayerRoots.Clear();
            lastObservedPlayerLocations.Clear();
            forcedEntryOriginStack.Clear();
            ConfigureLocationCapacity();
        }

        private static void ResetConcurrencyStateOnReturnToTitle()
        {
            hostSyncedExtendedConcurrency = false;
            hostDefaultLocationCapacity = ServerConfig.DefaultMapCapacity;
            hostLocationCapacityOverrides.Clear();
            hostFarmerDeltaBroadcastPeriod = 3;
            pendingClientWarpAuth = null;
            approvedWarpAttemptId = 0;
            approvedEffectiveTarget = null;
            approvedOriginalTarget = null;
            deniedWarpTarget = null;
            deniedWarpCooldownTicks = 0;
            replicatedLocationOccupancy.Clear();
            lastObservedPlayerRoots.Clear();
            lastObservedPlayerLocations.Clear();
            forcedEntryOriginStack.Clear();
            lastOccupancySyncSignature = string.Empty;
            lastOccupancySyncTick = 0;
            LocationCapacity.Clear();
            ResidenceSyncTracker.Clear();
            ApplyClientFarmerDeltaBroadcastPeriod(3);
            ConfigureLocationCapacity();
        }

        private void OnPeerDisconnected(object? sender, PeerDisconnectedEventArgs e)
        {
            long peerId = e.Peer.PlayerID;
            LocationCapacity.OnPlayerDisconnected(peerId);
            ResidenceSyncTracker.OnPeerDisconnected(peerId);
            lastObservedPlayerRoots.Remove(peerId);
            lastObservedPlayerLocations.Remove(peerId);
        }

        private static void ApplyHostSyncedConcurrencyConfig(SyncDoorsPayload payload)
        {
            hostSyncedExtendedConcurrency = payload.ExtendedConcurrency;
            hostDefaultLocationCapacity = payload.DefaultLocationCapacity > 0
                ? payload.DefaultLocationCapacity
                : ServerConfig.DefaultMapCapacity;
            hostLocationCapacityOverrides.Clear();
            if (payload.LocationCapacityOverrides != null)
            {
                foreach (var ov in payload.LocationCapacityOverrides)
                {
                    if (!string.IsNullOrWhiteSpace(ov.Key))
                        hostLocationCapacityOverrides[ov.Key.Trim()] = ov.Value;
                }
            }

            hostFarmerDeltaBroadcastPeriod = Math.Clamp(payload.FarmerDeltaBroadcastPeriod, 1, 15);
            ConfigureLocationCapacity();

            if (hostSyncedExtendedConcurrency)
            {
                ApplyClientFarmerDeltaBroadcastPeriod(hostFarmerDeltaBroadcastPeriod);
                EnsureClientExtendedConcurrencyPatches();
            }
            else
            {
                ApplyClientFarmerDeltaBroadcastPeriod(3);
            }
        }

        private static void EnsureClientVisitorAnnexStubs(DoorAssignment? myDoor)
        {
            if (context == null || Context.IsMainPlayer || !IsExtendedConcurrencyActive() || Game1.locations == null)
                return;

            foreach (AnnexAssignment annex in context.WorldState.Annexes.Values)
            {
                if (annex == null || string.IsNullOrWhiteSpace(annex.AnnexId))
                    continue;

                // Los anexos propios se piden por RequestAnnexLocation -> SyncAnnexLocation,
                // que espera Game1.getLocationFromName == null para ejecutar RetainSyncedOwnPrivateLocation.
                if (myDoor != null &&
                    !string.IsNullOrEmpty(myDoor.FarmSlotId) &&
                    string.Equals(annex.ResidenceSlotId, myDoor.FarmSlotId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (Game1.getLocationFromName(annex.AnnexId) != null)
                    continue;

                try
                {
                    GameLocation? stub = Game1.CreateGameLocation(annex.AnnexId);
                    if (stub != null && Game1.getLocationFromName(annex.AnnexId) == null)
                    {
                        Game1.locations.Add(stub);
                    }
                }
                catch (Exception ex)
                {
                    context.Monitor.Log($"[FarmSlotModule] No se pudo instanciar marcador de anexo visitante {annex.AnnexId}: {ex.Message}", LogLevel.Trace);
                }
            }
        }

        private static void OnLocalPlayerWarpedConcurrency(WarpedEventArgs e)
        {
            if (Game1.player == null)
                return;

            approvedWarpAttemptId = 0;
            approvedEffectiveTarget = null;
            approvedOriginalTarget = null;

            if (!IsExtendedConcurrencyActive())
                return;

            string newLocName = e.NewLocation?.NameOrUniqueName ?? string.Empty;
            if (!string.Equals(newLocName, deniedWarpTarget, StringComparison.OrdinalIgnoreCase))
            {
                deniedWarpCooldownTicks = 0;
                deniedWarpTarget = null;
            }

            if (Context.IsMainPlayer)
            {
                LocationCapacity.ConfirmArrival(Game1.player.UniqueMultiplayerID, newLocName, null, DateTimeOffset.UtcNow);
                TrackPlayerLocationObservation(Game1.player);
            }
        }

        public static bool TryGetReplicatedOccupancy(string? locationName, out int occupied, out int capacity)
        {
            occupied = 0;
            capacity = 0;
            if (string.IsNullOrWhiteSpace(locationName) || !IsExtendedConcurrencyActive())
                return false;

            string cleanName = locationName.Trim();
            string? festId = ResolveActiveFestivalIdForTarget(cleanName);

            if (Context.IsMainPlayer)
            {
                capacity = LocationCapacity.GetCapacityForLocation(cleanName, festId);
                string? festLoc = festId != null ? Game1.whereIsTodaysFest : null;
                var liveMap = CollectHostLiveOccupantsMap();
                IReadOnlyList<LocationOccupancyInfo> snap = LocationCapacity.GetOccupancySnapshot(liveMap, DateTimeOffset.UtcNow, festLoc, festId);
                LocationOccupancyInfo? match = snap.FirstOrDefault(s => string.Equals(s.LocationName, cleanName, StringComparison.OrdinalIgnoreCase));
                occupied = match != null ? match.CurrentOccupants + match.ActiveReservations : 0;
                return true;
            }

            capacity = LocationCapacity.GetCapacityForLocation(cleanName, festId);
            if (replicatedLocationOccupancy.TryGetValue(cleanName, out LocationOccupancyEntryDto? entry) && entry != null)
            {
                occupied = Math.Max(0, entry.CurrentOccupants + entry.ActiveReservations);
                if (entry.Capacity > 0)
                    capacity = entry.Capacity;
            }
            return true;
        }

        private static void HandleOccupancyChatCommand(string[] command, ChatBox chat)
        {
            if (context == null)
                return;

            if (!IsExtendedConcurrencyActive())
            {
                chat.addInfoMessage(I18n.Get("concurrency.occupancy_disabled"));
                return;
            }

            var entries = new List<(string LocationName, int Total, int Capacity)>();
            if (Context.IsMainPlayer)
            {
                string? festLoc = Context.IsWorldReady && !string.IsNullOrWhiteSpace(Game1.whereIsTodaysFest)
                    ? Game1.whereIsTodaysFest
                    : null;
                string? festId = festLoc != null && Context.IsWorldReady && Utility.isFestivalDay(Game1.dayOfMonth, Game1.season)
                    ? $"festival_{Game1.currentSeason}{Game1.dayOfMonth}"
                    : null;

                foreach (LocationOccupancyInfo info in LocationCapacity.GetOccupancySnapshot(CollectHostLiveOccupantsMap(), DateTimeOffset.UtcNow, festLoc, festId))
                {
                    int total = info.CurrentOccupants + info.ActiveReservations;
                    if (total > 0)
                        entries.Add((info.LocationName, total, info.Capacity));
                }
            }
            else
            {
                foreach (var kv in replicatedLocationOccupancy)
                {
                    if (kv.Value == null)
                        continue;
                    int total = Math.Max(0, kv.Value.CurrentOccupants + kv.Value.ActiveReservations);
                    if (total > 0)
                    {
                        int cap = kv.Value.Capacity > 0
                            ? kv.Value.Capacity
                            : LocationCapacity.GetCapacityForLocation(kv.Key, ResolveActiveFestivalIdForTarget(kv.Key));
                        entries.Add((kv.Key, total, cap));
                    }
                }
                entries.Sort((a, b) =>
                {
                    int cmp = b.Total.CompareTo(a.Total);
                    return cmp != 0 ? cmp : string.Compare(a.LocationName, b.LocationName, StringComparison.OrdinalIgnoreCase);
                });
            }

            if (entries.Count == 0)
            {
                chat.addInfoMessage(I18n.Get("concurrency.occupancy_empty"));
                return;
            }

            chat.addInfoMessage(I18n.Get("concurrency.occupancy_header", new
            {
                limit = context.Config.EffectiveMaxConcurrentPlayers
            }));
            foreach (var item in entries.Take(12))
            {
                chat.addInfoMessage($"- {GetLocationLabelForHud(item.LocationName)}: {item.Total}/{item.Capacity}");
            }
        }

        private static Multiplayer? GetMultiplayerInstance()
        {
            game1MultiplayerField ??= AccessTools.Field(typeof(Game1), "multiplayer");
            return game1MultiplayerField?.GetValue(null) as Multiplayer;
        }

        private static GameLocation GetLocationRootObject(GameLocation location)
        {
            GameLocation rootTarget = location.GetRootLocation();
            return GetMultiplayerInstance()?.locationRoot(rootTarget)?.Value
                ?? rootTarget.Root?.Value
                ?? rootTarget;
        }

        private static string GetLocationRootName(GameLocation? location)
        {
            if (location == null)
                return string.Empty;

            GameLocation rootLoc = GetLocationRootObject(location);
            return rootLoc.NameOrUniqueName ?? location.NameOrUniqueName ?? string.Empty;
        }

        private static int CountFarmersInLocationTree(GameLocation? location, long? onlyPlayerId = null)
        {
            if (location == null)
                return 0;

            int count = 0;
            if (location.farmers != null)
            {
                foreach (Farmer f in location.farmers)
                {
                    if (f != null && (!onlyPlayerId.HasValue || f.UniqueMultiplayerID == onlyPlayerId.Value))
                        count++;
                }
            }

            if (location.buildings != null)
            {
                foreach (Building b in location.buildings)
                {
                    GameLocation? indoors = b?.indoors.Value;
                    if (indoors == null || ReferenceEquals(indoors, location))
                        continue;

                    // Los interiores no instanciados (_Cellar / _Greenhouse) forman su propia raíz en Game1.locations.
                    if (!indoors.isStructure.Value && !string.IsNullOrEmpty(b!.nonInstancedIndoorsName.Value))
                        continue;

                    if (indoors.farmers != null)
                    {
                        foreach (Farmer f in indoors.farmers)
                        {
                            if (f != null && (!onlyPlayerId.HasValue || f.UniqueMultiplayerID == onlyPlayerId.Value))
                                count++;
                        }
                    }
                }
            }

            return count;
        }

        private static string GetLocationLabelForHud(string? locationName)
        {
            if (string.IsNullOrWhiteSpace(locationName))
                return string.Empty;

            return GetPlazaLocationLabel(locationName);
        }

        private static string? ResolveHomePortalLocationName(string? residenceSlotId)
        {
            if (string.IsNullOrWhiteSpace(residenceSlotId))
                return null;

            DoorModel? door = RegisteredDoors.FirstOrDefault(d =>
                string.Equals(d.DefaultSlotId, residenceSlotId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (door == null)
                return null;

            return string.IsNullOrWhiteSpace(door.LocationName)
                ? HostPlazaLayout.HostFarm
                : door.LocationName.Trim();
        }

        private static Dictionary<string, string>? BuildActivePassiveFestivalMapReplacements()
        {
            if (!Context.IsWorldReady || Game1.netWorldState?.Value?.ActivePassiveFestivals == null)
                return null;

            Dictionary<string, string>? map = null;
            foreach (string activeId in Game1.netWorldState.Value.ActivePassiveFestivals)
            {
                if (!Utility.TryGetPassiveFestivalData(activeId, out PassiveFestivalData? data) || data == null)
                    continue;
                if (Game1.dayOfMonth < data.StartDay || Game1.dayOfMonth > data.EndDay || data.Season != Game1.season)
                    continue;
                if (data.MapReplacements == null || data.MapReplacements.Count == 0)
                    continue;

                map ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in data.MapReplacements)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                        map[kv.Key] = kv.Value;
                }
            }

            return map;
        }

        private static string ResolveVanillaTargetForGate(string rawTarget, bool hasClubCard)
        {
            bool hasPamHouseUpgrade = Game1.MasterPlayer?.mailReceived.Contains("pamHouseUpgrade") == true;
            Dictionary<string, string>? passiveMapReplacements = BuildActivePassiveFestivalMapReplacements();
            return LocationCapacityLogic.ResolveVanillaWarpTarget(
                rawTarget,
                hasPamHouseUpgrade,
                hasClubCard,
                passiveMapReplacements);
        }

        private static string? ResolveActiveFestivalIdForTarget(string? resolvedTarget)
        {
            if (!Context.IsWorldReady ||
                string.IsNullOrWhiteSpace(resolvedTarget) ||
                string.IsNullOrWhiteSpace(Game1.whereIsTodaysFest))
            {
                return null;
            }

            if (!Utility.isFestivalDay(Game1.dayOfMonth, Game1.season))
                return null;

            return string.Equals(resolvedTarget.Trim(), Game1.whereIsTodaysFest.Trim(), StringComparison.OrdinalIgnoreCase)
                ? $"festival_{Game1.currentSeason}{Game1.dayOfMonth}"
                : null;
        }

        private static (string? ResidenceSlotId, IReadOnlyCollection<string>? AnnexIds) GetPlayerResidenceSlotAndAnnexes(long playerId)
        {
            string? slotId = context?.WorldState.FindResidenceOf(playerId)?.FarmSlotId;
            if (string.IsNullOrWhiteSpace(slotId) || context == null)
                return (slotId, null);

            var annexIds = new List<string>();
            foreach (AnnexAssignment annex in context.WorldState.Annexes.Values)
            {
                if (string.Equals(annex.ResidenceSlotId, slotId, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(annex.AnnexId))
                {
                    annexIds.Add(annex.AnnexId);
                }
            }
            return (slotId, annexIds);
        }

        private static int CountLiveOccupantsForCapacity(string? locationName, long excludePlayerId)
        {
            if (string.IsNullOrWhiteSpace(locationName) || !Context.IsWorldReady)
                return 0;

            long hostId = Game1.MasterPlayer?.UniqueMultiplayerID ?? 0L;
            bool skipDedicatedHost = Game1.HasDedicatedHost;
            int count = 0;

            foreach (Farmer f in Game1.getOnlineFarmers())
            {
                if (f == null || f.UniqueMultiplayerID == excludePlayerId)
                    continue;
                if (skipDedicatedHost && f.UniqueMultiplayerID == hostId)
                    continue;

                string loc = f.currentLocation?.NameOrUniqueName ?? string.Empty;
                if (string.Equals(loc, locationName, StringComparison.OrdinalIgnoreCase))
                    count++;
            }

            return count;
        }

        private static Dictionary<string, int> CollectHostLiveOccupantsMap()
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (!Context.IsWorldReady)
                return counts;

            long hostId = Game1.MasterPlayer?.UniqueMultiplayerID ?? 0L;
            foreach (Farmer f in Game1.getOnlineFarmers())
            {
                if (f == null || f.UniqueMultiplayerID == hostId)
                    continue;

                string loc = f.currentLocation?.NameOrUniqueName ?? string.Empty;
                if (string.IsNullOrEmpty(loc))
                    continue;

                counts.TryGetValue(loc, out int prev);
                counts[loc] = prev + 1;
            }
            return counts;
        }

        internal static Dictionary<string, int> GetLiveOccupantsSnapshot() => CollectHostLiveOccupantsMap();

        private static void TickConcurrencyWarpClientState()
        {
            if (deniedWarpCooldownTicks > 0)
            {
                deniedWarpCooldownTicks--;
                if (deniedWarpCooldownTicks == 0)
                    deniedWarpTarget = null;
            }

            if (pendingClientWarpAuth == null || context == null || Context.IsMainPlayer)
                return;

            long elapsedMs = Environment.TickCount64 - pendingClientWarpAuth.SentAtMs;
            if (elapsedMs < 2500L)
                return;

            PendingWarpAuthState timedOut = pendingClientWarpAuth;
            pendingClientWarpAuth = null;

            long masterId = Game1.MasterPlayer?.UniqueMultiplayerID ?? 0L;
            if (masterId != 0L)
            {
                context.Helper.Multiplayer.SendMessage(
                    new LocationEntryCancelPayload { AttemptId = timedOut.AttemptId },
                    ModMessages.LocationEntryCancel,
                    new[] { context.Manifest.UniqueID },
                    new[] { masterId });
            }

            deniedWarpTarget = timedOut.ResolvedTargetLocation;
            deniedWarpCooldownTicks = 90;
            HaltAndNudgeOffWarp();
            Game1.addHUDMessage(new HUDMessage(
                I18n.Get("concurrency.location_request_timeout_hud", new { location = GetLocationLabelForHud(timedOut.ResolvedTargetLocation) }),
                HUDMessage.error_type));
        }

        private static void TickConcurrencyHostState()
        {
            if (!Context.IsMainPlayer || !IsExtendedConcurrencyActive() || context == null || !Context.IsWorldReady)
                return;

            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
            foreach (Farmer f in Game1.getOnlineFarmers())
            {
                if (f == null)
                    continue;

                string curLocName = f.currentLocation?.NameOrUniqueName ?? string.Empty;
                if (!string.IsNullOrEmpty(curLocName))
                    LocationCapacity.ConfirmArrival(f.UniqueMultiplayerID, curLocName, null, nowUtc);

                TrackPlayerLocationObservation(f);
            }

            if (Game1.otherFarmers.Count > 0 && Game1.ticks - lastOccupancySyncTick >= 60)
            {
                BroadcastLocationOccupancySync(nowUtc);
            }
        }

        private static void TrackPlayerLocationObservation(Farmer f)
        {
            long fid = f.UniqueMultiplayerID;
            string curLocName = f.currentLocation?.NameOrUniqueName ?? string.Empty;
            lastObservedPlayerLocations[fid] = curLocName;

            GameLocation? curLoc = f.currentLocation;
            string curRoot = GetLocationRootName(curLoc);
            if (lastObservedPlayerRoots.TryGetValue(fid, out string? prevRoot) &&
                string.Equals(prevRoot, curRoot, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            lastObservedPlayerRoots[fid] = curRoot;
            if (!Context.IsMainPlayer || !IsExtendedConcurrencyActive() || curLoc == null)
                return;

            string? slotId = LocationCullingLogic.TryResolveResidenceSlotId(curLocName, curRoot);
            if (string.IsNullOrEmpty(slotId))
                return;

            DoorAssignment? residentDoor = context?.WorldState.FindResidenceOf(fid);
            if (residentDoor != null &&
                string.Equals(residentDoor.FarmSlotId, slotId, StringComparison.OrdinalIgnoreCase))
            {
                EnsurePeerSyncedWithResidenceSlot(fid, slotId);
            }
            else
            {
                EnsurePeerSyncedWithRoot(fid, GetLocationRootObject(curLoc));
            }
        }

        private static void BroadcastLocationOccupancySync(DateTimeOffset nowUtc)
        {
            if (context == null || !Context.IsMainPlayer)
                return;

            string? festLoc = Context.IsWorldReady && !string.IsNullOrWhiteSpace(Game1.whereIsTodaysFest)
                ? Game1.whereIsTodaysFest
                : null;
            string? festId = festLoc != null && Context.IsWorldReady && Utility.isFestivalDay(Game1.dayOfMonth, Game1.season)
                ? $"festival_{Game1.currentSeason}{Game1.dayOfMonth}"
                : null;

            IReadOnlyList<LocationOccupancyInfo> snapshot = LocationCapacity.GetOccupancySnapshot(
                CollectHostLiveOccupantsMap(),
                nowUtc,
                festLoc,
                festId);
            var payload = new LocationOccupancySyncPayload();
            var sigParts = new List<string>(snapshot.Count);

            foreach (LocationOccupancyInfo item in snapshot)
            {
                if (item.CurrentOccupants <= 0 && item.ActiveReservations <= 0)
                    continue;

                payload.Locations[item.LocationName] = new LocationOccupancyEntryDto
                {
                    CurrentOccupants = item.CurrentOccupants,
                    ActiveReservations = item.ActiveReservations,
                    Capacity = item.Capacity
                };
                sigParts.Add($"{item.LocationName}:{item.CurrentOccupants}:{item.ActiveReservations}:{item.Capacity}");
            }

            lastOccupancySyncTick = Game1.ticks;
            string signature = string.Join(";", sigParts);
            if (string.Equals(signature, lastOccupancySyncSignature, StringComparison.Ordinal))
                return;

            lastOccupancySyncSignature = signature;
            context.Helper.Multiplayer.SendMessage(
                payload,
                ModMessages.LocationOccupancySync,
                new[] { context.Manifest.UniqueID });
        }

        private static void ApplyDirectHomeRedirect(
            string residenceSlotId,
            ref LocationRequest locationRequest,
            ref int tileX,
            ref int tileY,
            ref int facingDirectionAfterWarp)
        {
            DoorAssignment? assignment = context?.WorldState.Doors.Values
                .FirstOrDefault(d => string.Equals(d.FarmSlotId, residenceSlotId, StringComparison.OrdinalIgnoreCase));
            DoorModel? door = RegisteredDoors.FirstOrDefault(d => string.Equals(d.DefaultSlotId, residenceSlotId, StringComparison.OrdinalIgnoreCase));

            if (door != null)
            {
                GetResidenceArrivalCoordinates(door, assignment?.FarmType, out tileX, out tileY, out facingDirectionAfterWarp);
            }
            else
            {
                var template = FarmTemplateCatalog.GetTemplate(assignment?.FarmType);
                tileX = template.CabinTileX;
                tileY = template.CabinTileY + 2;
                facingDirectionAfterWarp = 2;
            }

            locationRequest = Game1.getLocationRequest(residenceSlotId);
        }

        private static bool EvaluateLocationCapacityGate(
            ref LocationRequest locationRequest,
            ref int tileX,
            ref int tileY,
            ref int facingDirectionAfterWarp)
        {
            if (context == null || Game1.player == null)
                return true;

            string targetName = locationRequest.Name ?? string.Empty;
            if (string.IsNullOrWhiteSpace(targetName))
                return true;

            string resolvedTarget = ResolveVanillaTargetForGate(targetName, Game1.player.hasClubCard);
            string curLocName = Game1.currentLocation?.NameOrUniqueName ?? string.Empty;
            if (!string.IsNullOrEmpty(curLocName) &&
                string.Equals(curLocName, resolvedTarget, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            LocationEntryOrigin origin = CurrentEntryOrigin();
            if (origin != LocationEntryOrigin.Voluntary ||
                Game1.warpingForForcedRemoteEvent ||
                Game1.killScreen ||
                Game1.newDay)
            {
                return true;
            }

            long localPlayerId = Game1.player.UniqueMultiplayerID;

            if (Context.IsMainPlayer)
            {
                long attemptId = Interlocked.Increment(ref nextWarpAttemptId);
                var (mySlot, myAnnexes) = GetPlayerResidenceSlotAndAnnexes(localPlayerId);
                GameLocation? targetLocObj = locationRequest.Location
                    ?? Game1.getLocationFromName(resolvedTarget, locationRequest.IsStructure);
                string? targetRootName = targetLocObj != null ? GetLocationRootName(targetLocObj) : resolvedTarget;
                int liveOccupants = CountLiveOccupantsForCapacity(resolvedTarget, localPlayerId);
                string? homePortalLoc = ResolveHomePortalLocationName(mySlot);
                string? activeFestId = ResolveActiveFestivalIdForTarget(resolvedTarget);

                LocationEntryDecision decision = LocationCapacity.TryRequestEntry(
                    localPlayerId,
                    resolvedTarget,
                    attemptId,
                    liveOccupants,
                    DateTimeOffset.UtcNow,
                    origin,
                    curLocName,
                    mySlot,
                    myAnnexes,
                    targetRootName,
                    context.Config.FarmSlotCount,
                    homePortalLoc,
                    activeFestId);

                if (!decision.Allowed)
                {
                    HaltAndNudgeOffWarp();
                    Game1.addHUDMessage(new HUDMessage(
                        I18n.Get("concurrency.location_full_hud", new
                        {
                            location = GetLocationLabelForHud(decision.TargetLocationName),
                            current = decision.OccupiedCount,
                            capacity = decision.Capacity
                        }),
                        HUDMessage.error_type));
                    return false;
                }

                if (decision.Exemption == LocationEntryExemption.TransitBridgeToOwnResidence)
                {
                    ApplyDirectHomeRedirect(
                        decision.EffectiveTargetLocationName,
                        ref locationRequest,
                        ref tileX,
                        ref tileY,
                        ref facingDirectionAfterWarp);
                    Game1.addHUDMessage(new HUDMessage(
                        I18n.Get("concurrency.bridge_full_redirect_home_hud", new { bridge = GetLocationLabelForHud(decision.TargetLocationName) }),
                        HUDMessage.newQuest_type));
                }

                return true;
            }

            // Cliente remoto: si esta llamada corresponde a una entrada recién autorizada por el host, dejar continuar el fundido.
            if (approvedWarpAttemptId != 0 &&
                (string.Equals(approvedEffectiveTarget, resolvedTarget, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(approvedOriginalTarget, targetName, StringComparison.OrdinalIgnoreCase)))
            {
                approvedWarpAttemptId = 0;
                approvedEffectiveTarget = null;
                approvedOriginalTarget = null;
                return true;
            }

            if (deniedWarpCooldownTicks > 0 &&
                (string.Equals(deniedWarpTarget, resolvedTarget, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(deniedWarpTarget, targetName, StringComparison.OrdinalIgnoreCase)))
            {
                HaltAndNudgeOffWarp();
                return false;
            }

            if (pendingClientWarpAuth != null)
            {
                Game1.player.Halt();
                Game1.player.completelyStopAnimatingOrDoingAction();
                return false;
            }

            long clientAttemptId = Interlocked.Increment(ref nextWarpAttemptId);
            int savedOffsetX = Game1.nextFarmerWarpOffsetX;
            int savedOffsetY = Game1.nextFarmerWarpOffsetY;
            Game1.nextFarmerWarpOffsetX = 0;
            Game1.nextFarmerWarpOffsetY = 0;

            pendingClientWarpAuth = new PendingWarpAuthState
            {
                OriginalRequest = locationRequest,
                WarpOffsetX = savedOffsetX,
                WarpOffsetY = savedOffsetY,
                AttemptId = clientAttemptId,
                TargetLocation = targetName,
                ResolvedTargetLocation = resolvedTarget,
                IsStructure = locationRequest.IsStructure,
                TileX = tileX,
                TileY = tileY,
                FacingDirection = facingDirectionAfterWarp,
                Origin = origin,
                SentAtMs = Environment.TickCount64
            };

            Game1.player.Halt();
            Game1.player.completelyStopAnimatingOrDoingAction();

            long hostId = Game1.MasterPlayer?.UniqueMultiplayerID ?? 0L;
            if (hostId == 0L)
            {
                PendingWarpAuthState? restored = pendingClientWarpAuth;
                pendingClientWarpAuth = null;
                if (restored != null)
                {
                    Game1.nextFarmerWarpOffsetX = restored.WarpOffsetX;
                    Game1.nextFarmerWarpOffsetY = restored.WarpOffsetY;
                }
                return true;
            }

            context.Helper.Multiplayer.SendMessage(
                new LocationEntryRequestPayload
                {
                    AttemptId = clientAttemptId,
                    CurrentLocation = curLocName,
                    TargetLocation = resolvedTarget,
                    IsStructure = locationRequest.IsStructure,
                    TileX = tileX,
                    TileY = tileY,
                    FacingDirection = facingDirectionAfterWarp,
                    Origin = (int)LocationEntryOrigin.Voluntary
                },
                ModMessages.LocationEntryRequest,
                new[] { context.Manifest.UniqueID },
                new[] { hostId });

            return false;
        }

        private static void HandleLocationEntryRequest(long fromPlayerId, LocationEntryRequestPayload? req)
        {
            if (req == null || context == null || !Context.IsMainPlayer)
                return;

            var (playerSlot, playerAnnexes) = GetPlayerResidenceSlotAndAnnexes(fromPlayerId);
            Farmer? senderFarmer = Game1.GetPlayer(fromPlayerId);
            bool senderHasClubCard = senderFarmer?.hasClubCard == true;
            string resolvedTarget = ResolveVanillaTargetForGate(req.TargetLocation, senderHasClubCard);

            GameLocation? targetLocObj = Game1.getLocationFromName(resolvedTarget, req.IsStructure);
            string? targetRootName = targetLocObj != null ? GetLocationRootName(targetLocObj) : resolvedTarget;
            int liveOccupants = CountLiveOccupantsForCapacity(resolvedTarget, fromPlayerId);
            string? homePortalLoc = ResolveHomePortalLocationName(playerSlot);
            string? activeFestId = ResolveActiveFestivalIdForTarget(resolvedTarget);

            // El host nunca confía en exenciones forzadas declaradas por un cliente remoto;
            // las transiciones forzadas legítimas del cliente se eximen localmente antes de pedir entrada.
            LocationEntryDecision decision = LocationCapacity.TryRequestEntry(
                fromPlayerId,
                resolvedTarget,
                req.AttemptId,
                liveOccupants,
                DateTimeOffset.UtcNow,
                LocationEntryOrigin.Voluntary,
                req.CurrentLocation,
                playerSlot,
                playerAnnexes,
                targetRootName,
                context.Config.FarmSlotCount,
                homePortalLoc,
                activeFestId);

            if (decision.Allowed)
            {
                string? targetSlot = LocationCullingLogic.TryResolveResidenceSlotId(
                    decision.EffectiveTargetLocationName,
                    targetRootName);
                if (!string.IsNullOrEmpty(targetSlot))
                {
                    bool isResidentTarget = !string.IsNullOrEmpty(playerSlot) &&
                        string.Equals(playerSlot, targetSlot, StringComparison.OrdinalIgnoreCase);

                    if (isResidentTarget || decision.Exemption == LocationEntryExemption.TransitBridgeToOwnResidence)
                    {
                        EnsurePeerSyncedWithResidenceSlot(fromPlayerId, targetSlot);
                    }
                    else if (targetLocObj != null)
                    {
                        EnsurePeerSyncedWithRoot(fromPlayerId, GetLocationRootObject(targetLocObj));
                    }
                }
            }

            context.Helper.Multiplayer.SendMessage(
                new LocationEntryResponsePayload
                {
                    AttemptId = req.AttemptId,
                    Allowed = decision.Allowed,
                    TargetLocation = decision.TargetLocationName,
                    EffectiveTargetLocation = decision.EffectiveTargetLocationName,
                    IsStructure = req.IsStructure,
                    TileX = req.TileX,
                    TileY = req.TileY,
                    FacingDirection = req.FacingDirection,
                    OccupiedCount = decision.OccupiedCount,
                    Capacity = decision.Capacity,
                    Exemption = (int)decision.Exemption
                },
                ModMessages.LocationEntryResponse,
                new[] { context.Manifest.UniqueID },
                new[] { fromPlayerId });
        }

        private static void HandleLocationEntryResponse(LocationEntryResponsePayload? resp)
        {
            if (resp == null || Context.IsMainPlayer || pendingClientWarpAuth == null)
                return;

            if (resp.AttemptId != pendingClientWarpAuth.AttemptId)
                return;

            PendingWarpAuthState pending = pendingClientWarpAuth;
            pendingClientWarpAuth = null;

            if (resp.Allowed)
            {
                string effectiveTarget = string.IsNullOrWhiteSpace(resp.EffectiveTargetLocation)
                    ? pending.ResolvedTargetLocation
                    : resp.EffectiveTargetLocation;
                int tx = resp.TileX;
                int ty = resp.TileY;
                int facing = resp.FacingDirection;
                LocationRequest req;

                if (resp.Exemption == (int)LocationEntryExemption.TransitBridgeToOwnResidence)
                {
                    req = Game1.getLocationRequest(effectiveTarget);
                    ApplyDirectHomeRedirect(effectiveTarget, ref req, ref tx, ref ty, ref facing);
                    Game1.addHUDMessage(new HUDMessage(
                        I18n.Get("concurrency.bridge_full_redirect_home_hud", new { bridge = GetLocationLabelForHud(resp.TargetLocation) }),
                        HUDMessage.newQuest_type));
                }
                else
                {
                    // Conservar la solicitud original (callbacks OnLoad / OnWarp de CarpenterMenu,
                    // PurchaseAnimalsMenu, MailOrder, warpHome, etc.) refrescando su instancia de mapa.
                    req = pending.OriginalRequest;
                    GameLocation? refreshedLoc = Game1.getLocationFromName(req.Name, req.IsStructure);
                    if (refreshedLoc != null)
                        req.Location = refreshedLoc;

                    Game1.nextFarmerWarpOffsetX = pending.WarpOffsetX;
                    Game1.nextFarmerWarpOffsetY = pending.WarpOffsetY;
                }

                approvedWarpAttemptId = resp.AttemptId;
                approvedEffectiveTarget = effectiveTarget;
                approvedOriginalTarget = pending.TargetLocation;
                Game1.warpFarmer(req, tx, ty, facing);
                return;
            }

            deniedWarpTarget = string.IsNullOrWhiteSpace(resp.TargetLocation)
                ? pending.ResolvedTargetLocation
                : resp.TargetLocation;
            deniedWarpCooldownTicks = 90;
            HaltAndNudgeOffWarp();
            Game1.addHUDMessage(new HUDMessage(
                I18n.Get("concurrency.location_full_hud", new
                {
                    location = GetLocationLabelForHud(deniedWarpTarget),
                    current = resp.OccupiedCount,
                    capacity = resp.Capacity
                }),
                HUDMessage.error_type));
        }

        private static void HandleLocationEntryCancel(long fromPlayerId, LocationEntryCancelPayload? cancel)
        {
            if (cancel == null || !Context.IsMainPlayer)
                return;

            LocationCapacity.CancelReservation(fromPlayerId, cancel.AttemptId);
        }

        private static void HandleLocationOccupancySync(LocationOccupancySyncPayload? sync)
        {
            if (sync == null || Context.IsMainPlayer)
                return;

            replicatedLocationOccupancy.Clear();
            if (sync.Locations == null)
                return;

            foreach (var kv in sync.Locations)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                    replicatedLocationOccupancy[kv.Key] = kv.Value;
            }
        }

        private static void HaltAndNudgeOffWarp()
        {
            Farmer? p = Game1.player;
            if (p == null)
                return;

            p.Halt();
            p.completelyStopAnimatingOrDoingAction();

            GameLocation? curLoc = Game1.currentLocation;
            if (curLoc == null || curLoc.isCollidingWithWarpOrDoor(p.GetBoundingBox(), p) == null)
                return;

            Vector2 offset = p.FacingDirection switch
            {
                0 => new Vector2(0f, 16f),
                1 => new Vector2(-16f, 0f),
                2 => new Vector2(0f, -16f),
                _ => new Vector2(16f, 0f)
            };

            Rectangle candidateBox = p.GetBoundingBox();
            candidateBox.Offset((int)offset.X, (int)offset.Y);
            if (!curLoc.isCollidingPosition(candidateBox, Game1.viewport, isFarmer: true, 0, glider: false, p))
            {
                p.Position += offset;
            }
        }

        private static void ApplyExtendedConcurrencyServerPatches(Harmony harmony)
        {
            if (extendedConcurrencyServerPatchesApplied)
                return;
            extendedConcurrencyServerPatchesApplied = true;

            PatchSafe(harmony, "GameServer.sendLocation",
                AccessTools.Method(typeof(GameServer), "sendLocation", new[] { typeof(long), typeof(GameLocation), typeof(bool) }),
                prefix: new HarmonyMethod(typeof(FarmSlotModule), nameof(Prefix_GameServer_SendLocation)),
                criticality: PatchCriticality.Integrity);

            PatchSafe(harmony, "Multiplayer.broadcastLocationMessage",
                AccessTools.Method(typeof(Multiplayer), "broadcastLocationMessage", new[] { typeof(GameLocation), typeof(OutgoingMessage) }),
                prefix: new HarmonyMethod(typeof(FarmSlotModule), nameof(Prefix_Multiplayer_BroadcastLocationMessage)),
                criticality: PatchCriticality.Integrity);

            PatchSafe(harmony, "GameServer.rebroadcastClientMessage",
                AccessTools.Method(typeof(GameServer), "rebroadcastClientMessage", new[] { typeof(IncomingMessage), typeof(long) }),
                prefix: new HarmonyMethod(typeof(FarmSlotModule), nameof(Prefix_GameServer_RebroadcastClientMessage)),
                criticality: PatchCriticality.Integrity);
        }

        private static void ApplyExtendedConcurrencyClientPatches(Harmony harmony)
        {
            if (extendedConcurrencyClientPatchesApplied)
                return;
            extendedConcurrencyClientPatchesApplied = true;

            PatchSafe(harmony, "Multiplayer.readActiveLocation",
                AccessTools.Method(typeof(Multiplayer), "readActiveLocation", new[] { typeof(IncomingMessage) }),
                prefix: new HarmonyMethod(typeof(FarmSlotModule), nameof(Prefix_Multiplayer_ReadActiveLocation)),
                postfix: new HarmonyMethod(typeof(FarmSlotModule), nameof(Postfix_Multiplayer_ReadActiveLocation)),
                finalizer: new HarmonyMethod(typeof(FarmSlotModule), nameof(Finalizer_Multiplayer_ReadActiveLocation)),
                criticality: PatchCriticality.Integrity);

            PatchSafe(harmony, "Farmer.performPassoutWarp",
                AccessTools.Method(typeof(Farmer), nameof(Farmer.performPassoutWarp), new[] { typeof(Farmer), typeof(string), typeof(Point), typeof(bool) }),
                prefix: new HarmonyMethod(typeof(FarmSlotModule), nameof(Prefix_Farmer_PerformPassoutWarp)),
                finalizer: new HarmonyMethod(typeof(FarmSlotModule), nameof(Finalizer_Farmer_PerformPassoutWarp)),
                criticality: PatchCriticality.Integrity);

            PatchSafe(harmony, "Game1.eventFinished",
                AccessTools.Method(typeof(Game1), nameof(Game1.eventFinished), Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(FarmSlotModule), nameof(Prefix_Game1_EventFinished)),
                finalizer: new HarmonyMethod(typeof(FarmSlotModule), nameof(Finalizer_Game1_EventFinished)),
                criticality: PatchCriticality.Integrity);
        }

        private static void EnsureClientExtendedConcurrencyPatches()
        {
            if (extendedConcurrencyClientPatchesApplied || context == null)
                return;

            ApplyExtendedConcurrencyClientPatches(context.Harmony);
        }

        public static void Prefix_Game1_EventFinished(out IDisposable? __state)
        {
            __state = IsExtendedConcurrencyActive()
                ? BeginForcedEntryOrigin(LocationEntryOrigin.EventOrFestivalEnd)
                : null;
        }

        public static Exception? Finalizer_Game1_EventFinished(Exception? __exception, IDisposable? __state)
        {
            __state?.Dispose();
            return __exception;
        }

        public static void Prefix_Farmer_PerformPassoutWarp(Farmer who, out IDisposable? __state)
        {
            __state = who != null && who.IsLocalPlayer && IsExtendedConcurrencyActive()
                ? BeginForcedEntryOrigin(LocationEntryOrigin.Passout)
                : null;
        }

        public static Exception? Finalizer_Farmer_PerformPassoutWarp(Exception? __exception, IDisposable? __state)
        {
            __state?.Dispose();
            return __exception;
        }

        public static void Prefix_Multiplayer_ReadActiveLocation(out (string? StructureName, GameLocation? ParentRoot) __state)
        {
            inReadActiveLocationDepth++;
            __state = default;

            if (Context.IsMainPlayer || Game1.locationRequest != null || Game1.currentLocation == null)
                return;

            GameLocation cur = Game1.currentLocation;
            GameLocation? parent = cur.ParentBuilding?.GetParentLocation();
            if (parent == null && cur.isStructure.Value)
                parent = cur.Root?.Value;

            if (parent != null && !ReferenceEquals(parent, cur) && !string.IsNullOrEmpty(cur.NameOrUniqueName))
            {
                __state = (cur.NameOrUniqueName, parent);
            }
        }

        public static void Postfix_Multiplayer_ReadActiveLocation((string? StructureName, GameLocation? ParentRoot) __state)
        {
            if (__state.StructureName == null || __state.ParentRoot == null || Context.IsMainPlayer || Game1.locationRequest != null)
                return;

            string? parentName = __state.ParentRoot.NameOrUniqueName;
            if (string.IsNullOrEmpty(parentName))
                return;

            GameLocation? currentParent = Game1.getLocationFromName(parentName);
            if (currentParent == null || ReferenceEquals(currentParent, __state.ParentRoot))
                return;

            // Si readActiveLocation sustituyó el mapa padre en Game1.locations, reenlazar la instancia
            // viva del interior (Barn/Coop/Shed/Cabin) para no dejar Game1.currentLocation huérfano.
            foreach (Building b in currentParent.buildings)
            {
                GameLocation? indoors = b?.indoors.Value;
                if (indoors == null)
                    continue;

                if (string.Equals(b!.GetIndoorsName(), __state.StructureName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(indoors.NameOrUniqueName, __state.StructureName, StringComparison.OrdinalIgnoreCase))
                {
                    Game1.currentLocation = indoors;
                    if (Game1.player != null)
                        Game1.player.currentLocation = indoors;
                    break;
                }
            }
        }

        public static Exception? Finalizer_Multiplayer_ReadActiveLocation(Exception? __exception)
        {
            if (inReadActiveLocationDepth > 0)
                inReadActiveLocationDepth--;
            return __exception;
        }

        private static bool EvaluateClientResidenceAlwaysActive(
            GameLocation location,
            string baseSlotId,
            long? ownerId,
            long? tenantId)
        {
            if (inReadActiveLocationDepth > 0)
                return true;

            long localId = Game1.player?.UniqueMultiplayerID ?? 0L;
            if ((ownerId.HasValue && ownerId.Value == localId) ||
                (tenantId.HasValue && tenantId.Value == localId))
            {
                return true;
            }

            if (CountFarmersInLocationTree(location, onlyPlayerId: localId) > 0)
                return true;

            string targetRoot = GetLocationRootName(location);
            if (string.IsNullOrEmpty(targetRoot))
                return false;

            string? curRoot = Game1.player?.currentLocation != null
                ? GetLocationRootName(Game1.player.currentLocation)
                : null;
            if (!string.IsNullOrEmpty(curRoot) && string.Equals(curRoot, targetRoot, StringComparison.OrdinalIgnoreCase))
                return true;

            string? reqName = Game1.locationRequest?.Name;
            if (!string.IsNullOrEmpty(reqName))
            {
                GameLocation? reqLoc = Game1.locationRequest?.Location ?? Game1.getLocationFromName(reqName, Game1.locationRequest!.IsStructure);
                string reqRoot = reqLoc != null ? GetLocationRootName(reqLoc) : reqName;
                if (string.Equals(reqRoot, targetRoot, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            if (!string.IsNullOrEmpty(approvedEffectiveTarget))
            {
                GameLocation? appLoc = Game1.getLocationFromName(approvedEffectiveTarget);
                string appRoot = appLoc != null ? GetLocationRootName(appLoc) : approvedEffectiveTarget;
                if (string.Equals(appRoot, targetRoot, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            _ = baseSlotId;
            return false;
        }

        private static (
            bool IsResidence,
            string? ResidenceSlotId,
            long? OwnerId,
            long? TenantId,
            HashSet<long> OccupantsInRootTree,
            HashSet<long> PeersWithAuthorizedEntry)
            ResolveResidenceInterestForRoot(string? locationName, string? rootName)
        {
            var emptyOcc = new HashSet<long>();
            var emptyRes = new HashSet<long>();

            string? slotId = LocationCullingLogic.TryResolveResidenceSlotId(locationName, rootName);
            if (string.IsNullOrEmpty(slotId) || context == null)
                return (false, null, null, null, emptyOcc, emptyRes);

            string canonicalRoot = !string.IsNullOrWhiteSpace(rootName) ? rootName.Trim() : (locationName?.Trim() ?? slotId);

            DoorAssignment? door = context.WorldState.Doors.Values
                .FirstOrDefault(d => string.Equals(d.FarmSlotId, slotId, StringComparison.OrdinalIgnoreCase));
            AnnexAssignment? annex = !string.IsNullOrEmpty(locationName)
                ? context.WorldState.FindAnnexById(locationName)
                : null;

            long? ownerId = door?.OwnerId ?? annex?.OwnerId;
            long? tenantId = door?.TenantId;

            if ((!ownerId.HasValue || !tenantId.HasValue) && Game1.getLocationFromName(slotId) is GameLocation slotLoc)
            {
                ownerId ??= slotLoc.GetFarmOwnerId();
                tenantId ??= slotLoc.GetFarmTenantId();
            }

            long currentDay = Game1.MasterPlayer?.stats.DaysPlayed ?? 0;
            foreach (Farmer f in Game1.getOnlineFarmers())
            {
                if (f == null)
                    continue;

                long fId = f.UniqueMultiplayerID;
                if (f.currentLocation != null)
                {
                    string fRoot = GetLocationRootName(f.currentLocation);
                    if (string.Equals(fRoot, canonicalRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        emptyOcc.Add(fId);
                    }
                    continue;
                }

                // En el instante de conexión (`sendLocation` antes de aparecer el personaje en mapa),
                // conservar interés sobre su punto de reaparición autorizado dentro de esa raíz/residencia.
                string? spawnLoc = !string.IsNullOrWhiteSpace(f.disconnectLocation.Value) && f.disconnectDay.Value == currentDay
                    ? f.disconnectLocation.Value
                    : f.lastSleepLocation.Value;
                if (!string.IsNullOrWhiteSpace(spawnLoc))
                {
                    GameLocation? spawnObj = Game1.getLocationFromName(spawnLoc);
                    string spawnRoot = spawnObj != null ? GetLocationRootName(spawnObj) : spawnLoc;
                    string? spawnSlot = LocationCullingLogic.TryResolveResidenceSlotId(spawnLoc, spawnRoot);
                    bool matchesRoot = string.Equals(spawnRoot, canonicalRoot, StringComparison.OrdinalIgnoreCase)
                        || (string.Equals(canonicalRoot, slotId, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(spawnSlot, slotId, StringComparison.OrdinalIgnoreCase) &&
                            spawnLoc.StartsWith(slotId, StringComparison.OrdinalIgnoreCase) &&
                            spawnLoc.EndsWith(ResidenceUpgradeLogic.CabinHomeSuffix, StringComparison.OrdinalIgnoreCase));

                    if (matchesRoot && (door == null || VisitorPermissionLogic.CanEnter(door, fId)))
                    {
                        emptyOcc.Add(fId);
                    }
                }
            }

            HashSet<long> reservedPeers = LocationCapacity.GetPeersWithReservationForRoot(canonicalRoot, DateTimeOffset.UtcNow);
            return (true, slotId, ownerId, tenantId, emptyOcc, reservedPeers);
        }

        private static void SendLocationSnapshotToPeer(long peerId, GameLocation rootLocation, bool forceCurrent = false)
        {
            if (!Context.IsMainPlayer || Game1.server == null || rootLocation == null || peerId == 0L)
                return;

            long hostId = Game1.MasterPlayer?.UniqueMultiplayerID ?? 0L;
            if (peerId == hostId || !Game1.otherFarmers.ContainsKey(peerId))
                return;

            gameServerSendLocationMethod ??= AccessTools.Method(
                typeof(GameServer),
                "sendLocation",
                new[] { typeof(long), typeof(GameLocation), typeof(bool) });
            gameServerSendLocationMethod?.Invoke(Game1.server, new object[] { peerId, rootLocation, forceCurrent });
        }

        private static void EnsurePeerSyncedWithRoot(long peerId, GameLocation? rootLocation)
        {
            if (!Context.IsMainPlayer || !IsExtendedConcurrencyActive() || rootLocation == null || peerId == 0L)
                return;

            long hostId = Game1.MasterPlayer?.UniqueMultiplayerID ?? 0L;
            if (peerId == hostId || !Game1.otherFarmers.ContainsKey(peerId))
                return;

            GameLocation canonicalRoot = GetLocationRootObject(rootLocation);
            string canonicalRootName = canonicalRoot.NameOrUniqueName;
            if (!string.IsNullOrEmpty(canonicalRootName) &&
                ResidenceSyncTracker.NeedsFullSnapshotBeforeDeltas(peerId, canonicalRootName))
            {
                SendLocationSnapshotToPeer(peerId, canonicalRoot, forceCurrent: false);
            }
        }

        private static void EnsurePeerSyncedWithResidenceSlot(long peerId, string? residenceSlotId)
        {
            if (!Context.IsMainPlayer || !IsExtendedConcurrencyActive() || string.IsNullOrWhiteSpace(residenceSlotId) || peerId == 0L)
                return;

            long hostId = Game1.MasterPlayer?.UniqueMultiplayerID ?? 0L;
            if (peerId == hostId || !Game1.otherFarmers.ContainsKey(peerId))
                return;

            var syncedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (GameLocation loc in Game1.locations)
            {
                if (loc == null)
                    continue;

                string rootName = GetLocationRootName(loc);
                string? locSlot = LocationCullingLogic.TryResolveResidenceSlotId(loc.NameOrUniqueName, rootName);
                if (!string.Equals(locSlot, residenceSlotId, StringComparison.OrdinalIgnoreCase))
                    continue;

                GameLocation rootLoc = GetLocationRootObject(loc);
                string canonicalRootName = rootLoc.NameOrUniqueName;
                if (!syncedRoots.Add(canonicalRootName))
                    continue;

                if (ResidenceSyncTracker.NeedsFullSnapshotBeforeDeltas(peerId, canonicalRootName))
                    SendLocationSnapshotToPeer(peerId, rootLoc, forceCurrent: false);
            }
        }

        private static void EnsureInterestedPeersSyncedForAnnex(AnnexAssignment? annex)
        {
            if (!Context.IsMainPlayer || !IsExtendedConcurrencyActive() || annex == null || string.IsNullOrWhiteSpace(annex.AnnexId))
                return;

            if (Game1.getLocationFromName(annex.AnnexId) is not GameLocation annexLoc)
                return;

            string rootName = GetLocationRootName(annexLoc);
            var interest = ResolveResidenceInterestForRoot(annex.AnnexId, rootName);
            if (!interest.IsResidence)
                return;

            var interested = LocationCullingLogic.FilterInterestedPeers(
                Game1.otherFarmers.Keys,
                excludeSenderPeerId: null,
                interest.OwnerId,
                interest.TenantId,
                interest.OccupantsInRootTree,
                interest.PeersWithAuthorizedEntry);

            GameLocation rootObj = GetLocationRootObject(annexLoc);
            foreach (long pid in interested)
                EnsurePeerSyncedWithRoot(pid, rootObj);
        }

        public static bool Prefix_GameServer_SendLocation(long peer, GameLocation location, bool force_current)
        {
            if (!Context.IsMainPlayer || !IsExtendedConcurrencyActive() || location == null)
                return true;

            string rootName = GetLocationRootName(location);
            var interest = ResolveResidenceInterestForRoot(location.NameOrUniqueName, rootName);
            if (!interest.IsResidence)
                return true;

            if (force_current ||
                LocationCullingLogic.ShouldPeerReceiveResidenceRoot(
                    peer,
                    interest.OwnerId,
                    interest.TenantId,
                    interest.OccupantsInRootTree,
                    interest.PeersWithAuthorizedEntry))
            {
                ResidenceSyncTracker.RecordFullSync(peer, rootName);
                return true;
            }

            ConcurrencyMetricsTracker.RecordFilteredResidenceSend(1);
            return false;
        }

        public static bool Prefix_Multiplayer_BroadcastLocationMessage(GameLocation loc, OutgoingMessage message)
        {
            if (Game1.IsClient || !Context.IsMainPlayer || !IsExtendedConcurrencyActive() || loc == null || Game1.server == null)
                return true;

            string rootName = GetLocationRootName(loc);
            var interest = ResolveResidenceInterestForRoot(loc.NameOrUniqueName, rootName);
            if (!interest.IsResidence)
                return true;

            var candidatePeers = Game1.otherFarmers.Keys.ToList();
            if (candidatePeers.Count == 0)
            {
                ResidenceSyncTracker.RecordDeltaBroadcast(rootName, Array.Empty<long>());
                return false;
            }

            var interestedPeers = LocationCullingLogic.FilterInterestedPeers(
                candidatePeers,
                excludeSenderPeerId: null,
                interest.OwnerId,
                interest.TenantId,
                interest.OccupantsInRootTree,
                interest.PeersWithAuthorizedEntry);

            ResidenceSyncTracker.InvalidateRootForAbsentPeers(rootName, interestedPeers);

            GameLocation rootLoc = GetLocationRootObject(loc);
            foreach (long pid in interestedPeers)
            {
                bool sentFull = false;
                if (ResidenceSyncTracker.NeedsFullSnapshotBeforeDeltas(pid, rootName))
                {
                    SendLocationSnapshotToPeer(pid, rootLoc, forceCurrent: false);
                    sentFull = true;
                }

                if (!LocationCullingLogic.ShouldSkipRedundantDeltaAfterFullSync(message.MessageType, sentFull))
                    Game1.server.sendMessage(pid, message);
            }

            ResidenceSyncTracker.RecordDeltaBroadcast(rootName, interestedPeers);

            int skipped = candidatePeers.Count - interestedPeers.Count;
            if (skipped > 0)
                ConcurrencyMetricsTracker.RecordFilteredResidenceSend(skipped);

            return false;
        }

        public static bool Prefix_GameServer_RebroadcastClientMessage(IncomingMessage message, long peerID)
        {
            if (!Context.IsMainPlayer || !IsExtendedConcurrencyActive() || Game1.server == null || message == null)
                return true;

            if (peerID != Multiplayer.AllPlayers || (message.MessageType != 6 && message.MessageType != 7))
                return true;

            byte[]? rawData = message.Data;
            if (rawData == null || rawData.Length == 0)
                return true;

            string locName;
            bool isStructure;
            try
            {
                using var ms = new MemoryStream(rawData, writable: false);
                using var reader = new BinaryReader(ms);
                isStructure = reader.ReadByte() != 0;
                locName = reader.ReadString();
            }
            catch
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(locName))
                return true;

            GameLocation? locObj = Game1.getLocationFromName(locName, isStructure);
            string rootName = locObj != null ? GetLocationRootName(locObj) : locName;
            var interest = ResolveResidenceInterestForRoot(locName, rootName);
            if (!interest.IsResidence)
                return true;

            var candidatePeers = Game1.otherFarmers.Keys.Where(k => k != message.FarmerID).ToList();
            var interestedPeers = candidatePeers.Count == 0
                ? new List<long>()
                : LocationCullingLogic.FilterInterestedPeers(
                    candidatePeers,
                    excludeSenderPeerId: message.FarmerID,
                    interest.OwnerId,
                    interest.TenantId,
                    interest.OccupantsInRootTree,
                    interest.PeersWithAuthorizedEntry);

            var allInterestedIncludingSender = new HashSet<long>(interestedPeers);
            if (LocationCullingLogic.ShouldPeerReceiveResidenceRoot(
                message.FarmerID,
                interest.OwnerId,
                interest.TenantId,
                interest.OccupantsInRootTree,
                interest.PeersWithAuthorizedEntry))
            {
                allInterestedIncludingSender.Add(message.FarmerID);
            }

            ResidenceSyncTracker.InvalidateRootForAbsentPeers(rootName, allInterestedIncludingSender);

            if (interestedPeers.Count > 0)
            {
                var outgoing = new OutgoingMessage(message);
                GameLocation? rootLoc = locObj != null ? GetLocationRootObject(locObj) : null;
                ConcurrencyMetricsTracker.BeginRebroadcastScope();
                try
                {
                    foreach (long pid in interestedPeers)
                    {
                        bool sentFull = false;
                        if (rootLoc != null && ResidenceSyncTracker.NeedsFullSnapshotBeforeDeltas(pid, rootName))
                        {
                            SendLocationSnapshotToPeer(pid, rootLoc, forceCurrent: false);
                            sentFull = true;
                        }

                        if (!LocationCullingLogic.ShouldSkipRedundantDeltaAfterFullSync(message.MessageType, sentFull))
                            Game1.server.sendMessage(pid, outgoing);
                    }
                }
                finally
                {
                    ConcurrencyMetricsTracker.EndRebroadcastScope();
                }
            }

            ResidenceSyncTracker.RecordClientDeltaRebroadcast(rootName, message.FarmerID, interestedPeers);

            int skipped = candidatePeers.Count - interestedPeers.Count;
            if (skipped > 0)
                ConcurrencyMetricsTracker.RecordFilteredResidenceSend(skipped);

            return false;
        }
    }
}
