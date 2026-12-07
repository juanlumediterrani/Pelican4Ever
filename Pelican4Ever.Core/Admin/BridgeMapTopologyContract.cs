using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Pelican4Ever.Core.World;

namespace Pelican4Ever.Core.Admin
{
    /// <summary>
    /// Contrato versionado del grafo de mapas puente, gates, portales residenciales y anexos que Pelican 4Ever
    /// publica hacia Stardew Voyager (<c>pelican-bridge-topology-v1</c>, SV-980).
    /// </summary>
    public static class BridgeMapTopologyContract
    {
        public const string CurrentSchemaVersion = "pelican-bridge-topology-v1";
    }

    public sealed class PelicanBridgeTopologySnapshotDto
    {
        public string SchemaVersion { get; set; } = BridgeMapTopologyContract.CurrentSchemaVersion;
        public int FarmSlotCount { get; set; }
        public int ActiveBridgeCount { get; set; }
        public List<PelicanBridgeMapDescriptor> Maps { get; set; } = new();
        public List<PelicanCustomWarpDescriptor> Warps { get; set; } = new();
        public Dictionary<string, List<string>> BlockedVanillaExits { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class PelicanBridgeMapDescriptor
    {
        public string Id { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Chain { get; set; } = string.Empty;
        public int Width { get; set; }
        public int Height { get; set; }
        public int? BridgeNumber { get; set; }
    }

    public sealed class PelicanWarpConditionDescriptor
    {
        public string Kind { get; set; } = "always";
        public string? DoorId { get; set; }
        public string? SlotId { get; set; }
        public string? Policy { get; set; }
        public long? OwnerId { get; set; }
        public long? TenantId { get; set; }
        public bool AccessibleForViewer { get; set; } = true;
    }

    public sealed class PelicanCustomWarpDescriptor
    {
        public string Id { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string OriginMap { get; set; } = string.Empty;
        public int OriginX { get; set; }
        public int OriginY { get; set; }
        public string DestinationMap { get; set; } = string.Empty;
        public int DestinationX { get; set; }
        public int DestinationY { get; set; }
        public int DestinationFacing { get; set; }
        public string? VanillaInterceptedTarget { get; set; }
        public PelicanWarpConditionDescriptor Condition { get; set; } = new();
    }

    /// <summary>
    /// Constructor y validador puro de la topología declarativa de mapas puente y warps propios de Pelican 4Ever.
    /// No depende de SMAPI ni de Stardew Valley.
    /// </summary>
    public static class BridgeMapTopologyBuilder
    {
        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            WriteIndented = true
        };

        private static readonly HashSet<string> AllowedMapKinds = new(StringComparer.Ordinal)
        {
            "host_farm",
            "bridge",
            "town_anchor",
            "residence",
            "annex"
        };

        private static readonly HashSet<string> AllowedWarpKinds = new(StringComparer.Ordinal)
        {
            "bridge_passage",
            "town_gate",
            "residence_portal",
            "residence_return",
            "annex_entry",
            "annex_return"
        };

        private static readonly HashSet<string> AllowedConditionKinds = new(StringComparer.Ordinal)
        {
            "always",
            "residence_access",
            "annex_unlocked"
        };

        public static PelicanBridgeTopologySnapshotDto Build(
            int farmSlotCount,
            IReadOnlyList<DoorSpec> doors,
            IReadOnlyDictionary<string, DoorAssignment> assignments,
            IReadOnlyDictionary<string, AnnexAssignment> annexes,
            long? viewerPlayerId = null)
        {
            if (doors == null)
                throw new ArgumentNullException(nameof(doors));
            if (assignments == null)
                throw new ArgumentNullException(nameof(assignments));
            if (annexes == null)
                throw new ArgumentNullException(nameof(annexes));

            int effectiveSlotCount = Math.Clamp(farmSlotCount, 1, HostPlazaLayout.MaxFarmSlotCount);
            int activeBridges = HostPlazaLayout.BridgeCount(effectiveSlotCount);
            IReadOnlyList<PlazaLocation> chain = HostPlazaLayout.Chain(effectiveSlotCount);

            var maps = new Dictionary<string, PelicanBridgeMapDescriptor>(StringComparer.OrdinalIgnoreCase);
            var warps = new List<PelicanCustomWarpDescriptor>();
            var blockedVanillaExits = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);

            foreach (PlazaLocation plaza in chain)
            {
                bool isHostFarm = string.Equals(plaza.Name, HostPlazaLayout.HostFarm, StringComparison.OrdinalIgnoreCase);
                int? bridgeNumber = HostPlazaLayout.TryParseBridgeNumber(plaza.Name, out int parsedBridge) ? parsedBridge : null;
                string mapKind = isHostFarm ? "host_farm" : "bridge";
                string mapChain = isHostFarm
                    ? "west"
                    : bridgeNumber.HasValue && bridgeNumber.Value >= 4
                        ? (bridgeNumber.Value % 2 == 0 ? "east_blacksmith" : "east_museum")
                        : "west";

                maps[plaza.Name] = new PelicanBridgeMapDescriptor
                {
                    Id = plaza.Name,
                    Kind = mapKind,
                    Chain = mapChain,
                    Width = plaza.Width,
                    Height = plaza.Height,
                    BridgeNumber = bridgeNumber
                };

                if (plaza.West is { } westPassage)
                {
                    AddPassageWarps(warps, plaza.Name, originX: 0, westPassage, "west");
                }

                if (plaza.East is { } eastPassage)
                {
                    AddPassageWarps(warps, plaza.Name, originX: plaza.Width - 1, eastPassage, "east");
                }
            }

            if (activeBridges >= 4)
            {
                const int townWidth = 130;
                const int townHeight = 110;
                maps[HostPlazaLayout.TownAnchor] = new PelicanBridgeMapDescriptor
                {
                    Id = HostPlazaLayout.TownAnchor,
                    Kind = "town_anchor",
                    Chain = "east_anchor",
                    Width = townWidth,
                    Height = townHeight
                };

                AddTownGateWarps(
                    warps,
                    gateName: "blacksmith",
                    townWidth: townWidth,
                    firstRow: HostPlazaLayout.TownEastBlacksmithGateFirstRow,
                    rowCount: HostPlazaLayout.TownEastBlacksmithGateRowCount,
                    targetBridge: HostPlazaLayout.BridgeName(4));

                if (activeBridges >= 5)
                {
                    AddTownGateWarps(
                        warps,
                        gateName: "museum",
                        townWidth: townWidth,
                        firstRow: HostPlazaLayout.TownEastMuseumGateFirstRow,
                        rowCount: HostPlazaLayout.TownEastMuseumGateRowCount,
                        targetBridge: HostPlazaLayout.BridgeName(5));
                }
            }

            foreach (DoorSpec door in doors.OrderBy(d => d.DoorId, StringComparer.Ordinal))
            {
                string plazaName = string.IsNullOrWhiteSpace(door.LocationName)
                    ? HostPlazaLayout.HostFarm
                    : door.LocationName;
                if (HostPlazaLayout.Find(plazaName, effectiveSlotCount) is not { } plazaLoc)
                    continue;

                DoorAssignment? assignment = ResolveAssignment(door, assignments);
                if (assignment == null || assignment.OwnerId == 0 || string.IsNullOrWhiteSpace(assignment.FarmSlotId))
                    continue;

                bool canEnter = viewerPlayerId.HasValue
                    ? VisitorPermissionLogic.CanEnter(assignment, viewerPlayerId.Value)
                    : assignment.Policy == AccessPolicy.Public;

                SpatialWarpRouter.GetResidenceArrivalCoordinates(
                    door.Edge,
                    assignment.FarmType,
                    out int arrivalX,
                    out int arrivalY,
                    out int arrivalFacing);

                var accessCondition = new PelicanWarpConditionDescriptor
                {
                    Kind = "residence_access",
                    DoorId = door.DoorId,
                    SlotId = assignment.FarmSlotId,
                    Policy = assignment.Policy.ToString(),
                    OwnerId = assignment.OwnerId,
                    TenantId = assignment.TenantId,
                    AccessibleForViewer = canEnter
                };

                foreach ((int ox, int oy, string suffix) in GetPortalTriggerTiles(door, plazaLoc))
                {
                    warps.Add(new PelicanCustomWarpDescriptor
                    {
                        Id = $"portal:{door.DoorId}:{suffix}",
                        Kind = "residence_portal",
                        OriginMap = plazaLoc.Name,
                        OriginX = ox,
                        OriginY = oy,
                        DestinationMap = assignment.FarmSlotId,
                        DestinationX = arrivalX,
                        DestinationY = arrivalY,
                        DestinationFacing = arrivalFacing,
                        Condition = CloneCondition(accessCondition)
                    });
                }

                VanillaExitPassage passage = ResolveVanillaPassage(assignment.FarmType);
                if (!maps.ContainsKey(assignment.FarmSlotId))
                {
                    maps[assignment.FarmSlotId] = new PelicanBridgeMapDescriptor
                    {
                        Id = assignment.FarmSlotId,
                        Kind = "residence",
                        Chain = "residence",
                        Width = passage.MapWidth,
                        Height = passage.MapHeight
                    };
                }

                PlazaReturnTarget returnTarget = PlazaTopologyVerifier.ResolvePlazaReturnTarget(
                    plazaLoc.Name,
                    door.Edge,
                    door.X,
                    door.Y,
                    effectiveSlotCount,
                    name => maps.ContainsKey(name));

                (string returnInterceptedTarget, IReadOnlyList<TilePoint> returnExitTiles) = GetResidenceReturnExits(door.Edge, passage);
                for (int i = 0; i < returnExitTiles.Count; i++)
                {
                    TilePoint exitTile = returnExitTiles[i];
                    warps.Add(new PelicanCustomWarpDescriptor
                    {
                        Id = string.Create(CultureInfo.InvariantCulture, $"return:{assignment.FarmSlotId}:{i}"),
                        Kind = "residence_return",
                        OriginMap = assignment.FarmSlotId,
                        OriginX = exitTile.X,
                        OriginY = exitTile.Y,
                        DestinationMap = returnTarget.TargetLocation,
                        DestinationX = returnTarget.TileX,
                        DestinationY = returnTarget.TileY,
                        DestinationFacing = returnTarget.FacingDirection,
                        VanillaInterceptedTarget = returnInterceptedTarget,
                        Condition = new PelicanWarpConditionDescriptor
                        {
                            Kind = "always",
                            DoorId = door.DoorId,
                            SlotId = assignment.FarmSlotId,
                            Policy = assignment.Policy.ToString(),
                            OwnerId = assignment.OwnerId,
                            TenantId = assignment.TenantId,
                            AccessibleForViewer = true
                        }
                    });
                }

                foreach (AnnexSide side in ResidenceExits.FreeSides(door.Edge))
                {
                    string vanillaTarget = VanillaTargetForSide(side);
                    AnnexAssignment? annex = FindAnnex(annexes, assignment.FarmSlotId, side);
                    if (annex != null)
                    {
                        AnnexTemplate template = AnnexTemplateCatalog.GetTemplate(annex.TemplateId);
                        maps[annex.AnnexId] = new PelicanBridgeMapDescriptor
                        {
                            Id = annex.AnnexId,
                            Kind = "annex",
                            Chain = "annex",
                            Width = template.Width,
                            Height = template.Height
                        };

                        AnnexWarpPoints pts = AnnexEntrance.For(template, annex.Side, assignment.FarmType);
                        IReadOnlyList<TilePoint> annexEntryTiles = ResidenceAnnexAccessLogic.WarpTiles(assignment.FarmType, annex.Side);
                        for (int i = 0; i < annexEntryTiles.Count; i++)
                        {
                            TilePoint entryWarpTile = annexEntryTiles[i];
                            warps.Add(new PelicanCustomWarpDescriptor
                            {
                                Id = string.Create(CultureInfo.InvariantCulture, $"annex_entry:{annex.AnnexId}:{i}"),
                                Kind = "annex_entry",
                                OriginMap = assignment.FarmSlotId,
                                OriginX = entryWarpTile.X,
                                OriginY = entryWarpTile.Y,
                                DestinationMap = annex.AnnexId,
                                DestinationX = pts.EntryTile.X,
                                DestinationY = pts.EntryTile.Y,
                                DestinationFacing = pts.FacingDirection,
                                VanillaInterceptedTarget = vanillaTarget,
                                Condition = new PelicanWarpConditionDescriptor
                                {
                                    Kind = "annex_unlocked",
                                    DoorId = door.DoorId,
                                    SlotId = assignment.FarmSlotId,
                                    Policy = assignment.Policy.ToString(),
                                    OwnerId = assignment.OwnerId,
                                    TenantId = assignment.TenantId,
                                    AccessibleForViewer = canEnter
                                }
                            });
                        }

                        warps.Add(new PelicanCustomWarpDescriptor
                        {
                            Id = $"annex_return:{annex.AnnexId}",
                            Kind = "annex_return",
                            OriginMap = annex.AnnexId,
                            OriginX = pts.ReturnExitTile.X,
                            OriginY = pts.ReturnExitTile.Y,
                            DestinationMap = assignment.FarmSlotId,
                            DestinationX = pts.ResidenceReturnTile.X,
                            DestinationY = pts.ResidenceReturnTile.Y,
                            DestinationFacing = pts.ResidenceReturnFacingDirection,
                            VanillaInterceptedTarget = assignment.FarmSlotId,
                            Condition = new PelicanWarpConditionDescriptor
                            {
                                Kind = "always",
                                DoorId = door.DoorId,
                                SlotId = assignment.FarmSlotId,
                                Policy = assignment.Policy.ToString(),
                                OwnerId = assignment.OwnerId,
                                TenantId = assignment.TenantId,
                                AccessibleForViewer = true
                            }
                        });
                    }
                    else
                    {
                        if (!blockedVanillaExits.TryGetValue(assignment.FarmSlotId, out SortedSet<string>? blocked))
                        {
                            blocked = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                            blockedVanillaExits[assignment.FarmSlotId] = blocked;
                        }
                        blocked.Add(vanillaTarget);
                        if (side == AnnexSide.North)
                            blocked.Add("Mountain");
                    }
                }
            }

            var blockedOut = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in blockedVanillaExits.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                blockedOut[kvp.Key] = kvp.Value.ToList();
            }

            return new PelicanBridgeTopologySnapshotDto
            {
                SchemaVersion = BridgeMapTopologyContract.CurrentSchemaVersion,
                FarmSlotCount = effectiveSlotCount,
                ActiveBridgeCount = activeBridges,
                Maps = maps.Values.OrderBy(m => m.Id, StringComparer.Ordinal).ToList(),
                Warps = warps.OrderBy(w => w.Id, StringComparer.Ordinal).ToList(),
                BlockedVanillaExits = blockedOut
            };
        }

        public static IReadOnlyList<string> Validate(PelicanBridgeTopologySnapshotDto? snapshot)
        {
            var errors = new List<string>();
            if (snapshot == null)
            {
                errors.Add("La topología no puede ser null.");
                return errors;
            }

            if (!string.Equals(snapshot.SchemaVersion, BridgeMapTopologyContract.CurrentSchemaVersion, StringComparison.Ordinal))
                errors.Add($"SchemaVersion debe ser '{BridgeMapTopologyContract.CurrentSchemaVersion}'.");

            if (snapshot.FarmSlotCount < 1 || snapshot.FarmSlotCount > HostPlazaLayout.MaxFarmSlotCount)
                errors.Add($"FarmSlotCount fuera de rango: {snapshot.FarmSlotCount}.");

            if (snapshot.ActiveBridgeCount < 0 || snapshot.ActiveBridgeCount > HostPlazaLayout.MaxBridges)
                errors.Add($"ActiveBridgeCount fuera de rango: {snapshot.ActiveBridgeCount}.");

            var mapIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PelicanBridgeMapDescriptor map in snapshot.Maps)
            {
                if (string.IsNullOrWhiteSpace(map.Id))
                {
                    errors.Add("Mapa sin Id.");
                    continue;
                }
                if (!mapIds.Add(map.Id))
                    errors.Add($"Mapa duplicado: '{map.Id}'.");
                if (!AllowedMapKinds.Contains(map.Kind))
                    errors.Add($"Kind de mapa desconocido en '{map.Id}': '{map.Kind}'.");
                if (map.Width <= 0 || map.Height <= 0)
                    errors.Add($"Dimensiones inválidas en mapa '{map.Id}': {map.Width}x{map.Height}.");
            }

            var warpIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (PelicanCustomWarpDescriptor warp in snapshot.Warps)
            {
                if (string.IsNullOrWhiteSpace(warp.Id))
                    errors.Add("Warp sin Id.");
                else if (!warpIds.Add(warp.Id))
                    errors.Add($"Warp duplicado: '{warp.Id}'.");

                if (!AllowedWarpKinds.Contains(warp.Kind))
                    errors.Add($"Kind de warp desconocido en '{warp.Id}': '{warp.Kind}'.");

                if (string.IsNullOrWhiteSpace(warp.OriginMap) || !mapIds.Contains(warp.OriginMap))
                    errors.Add($"OriginMap desconocido en warp '{warp.Id}': '{warp.OriginMap}'.");

                if (string.IsNullOrWhiteSpace(warp.DestinationMap) || !mapIds.Contains(warp.DestinationMap))
                    errors.Add($"DestinationMap desconocido en warp '{warp.Id}': '{warp.DestinationMap}'.");

                if (warp.Condition == null)
                    errors.Add($"Condition null en warp '{warp.Id}'.");
                else if (!AllowedConditionKinds.Contains(warp.Condition.Kind))
                    errors.Add($"Condition.Kind desconocido en warp '{warp.Id}': '{warp.Condition.Kind}'.");
            }

            return errors;
        }

        public static string Serialize(PelicanBridgeTopologySnapshotDto snapshot)
        {
            IReadOnlyList<string> errors = Validate(snapshot);
            if (errors.Count > 0)
                throw new InvalidOperationException($"Topología Pelican inválida: {string.Join("; ", errors)}");

            return JsonSerializer.Serialize(snapshot, SerializerOptions);
        }

        private static void AddPassageWarps(
            List<PelicanCustomWarpDescriptor> warps,
            string originMap,
            int originX,
            PlazaPassage passage,
            string edgeSide)
        {
            for (int y = passage.FirstRow; y < passage.FirstRow + passage.RowCount; y++)
            {
                warps.Add(new PelicanCustomWarpDescriptor
                {
                    Id = string.Create(CultureInfo.InvariantCulture, $"passage:{originMap}:{edgeSide}:{originX},{y}->{passage.TargetLocation}"),
                    Kind = "bridge_passage",
                    OriginMap = originMap,
                    OriginX = originX,
                    OriginY = y,
                    DestinationMap = passage.TargetLocation,
                    DestinationX = passage.ArrivalX,
                    DestinationY = passage.ArrivalY,
                    DestinationFacing = passage.ArrivalFacing,
                    Condition = new PelicanWarpConditionDescriptor
                    {
                        Kind = "always",
                        AccessibleForViewer = true
                    }
                });
            }
        }

        private static void AddTownGateWarps(
            List<PelicanCustomWarpDescriptor> warps,
            string gateName,
            int townWidth,
            int firstRow,
            int rowCount,
            string targetBridge)
        {
            for (int offset = 0; offset < rowCount; offset++)
            {
                int originY = firstRow + offset;
                int arrivalY = 23 + offset;
                warps.Add(new PelicanCustomWarpDescriptor
                {
                    Id = string.Create(CultureInfo.InvariantCulture, $"town_gate:{gateName}:{townWidth},{originY}->{targetBridge}"),
                    Kind = "town_gate",
                    OriginMap = HostPlazaLayout.TownAnchor,
                    OriginX = townWidth,
                    OriginY = originY,
                    DestinationMap = targetBridge,
                    DestinationX = 1,
                    DestinationY = arrivalY,
                    DestinationFacing = 1,
                    Condition = new PelicanWarpConditionDescriptor
                    {
                        Kind = "always",
                        AccessibleForViewer = true
                    }
                });
            }
        }

        private static DoorAssignment? ResolveAssignment(DoorSpec door, IReadOnlyDictionary<string, DoorAssignment> assignments)
        {
            if (assignments.TryGetValue(door.DoorId, out DoorAssignment? byDoorId) && byDoorId != null)
                return byDoorId;

            foreach (DoorAssignment candidate in assignments.Values)
            {
                if (candidate != null && string.Equals(candidate.FarmSlotId, door.DefaultSlotId, StringComparison.OrdinalIgnoreCase))
                    return candidate;
            }

            return null;
        }

        private static AnnexAssignment? FindAnnex(IReadOnlyDictionary<string, AnnexAssignment> annexes, string slotId, AnnexSide side)
        {
            foreach (AnnexAssignment annex in annexes.Values)
            {
                if (annex != null
                    && string.Equals(annex.ResidenceSlotId, slotId, StringComparison.OrdinalIgnoreCase)
                    && annex.Side == side)
                {
                    return annex;
                }
            }

            return null;
        }

        private static IReadOnlyList<(int X, int Y, string Suffix)> GetPortalTriggerTiles(DoorSpec door, PlazaLocation plaza)
        {
            return door.Edge switch
            {
                PortalEdge.North => new[]
                {
                    (door.X, door.Y, "open0"),
                    (door.X + 1, door.Y, "open1"),
                    (door.X, 0, "border0"),
                    (door.X + 1, 0, "border1")
                },
                PortalEdge.South => new[]
                {
                    (door.X, door.Y, "open0"),
                    (door.X + 1, door.Y, "open1"),
                    (door.X, plaza.Height - 1, "border0"),
                    (door.X + 1, plaza.Height - 1, "border1")
                },
                PortalEdge.West => new[]
                {
                    (door.X, door.Y, "open0"),
                    (door.X, door.Y + 1, "open1")
                },
                PortalEdge.East => new[]
                {
                    (door.X, door.Y, "open0"),
                    (door.X, door.Y + 1, "open1")
                },
                _ => Array.Empty<(int, int, string)>()
            };
        }

        private static VanillaExitPassage ResolveVanillaPassage(string? farmType)
        {
            if (!string.IsNullOrWhiteSpace(farmType) && VanillaFarmExitTable.Table.TryGetValue(farmType, out VanillaExitPassage? found))
                return found;
            if (FarmGrassLogic.IsMeadowlands(farmType) && VanillaFarmExitTable.Table.TryGetValue("Ranching", out VanillaExitPassage? ranching))
                return ranching;
            return VanillaFarmExitTable.Table["Standard"];
        }

        private static (string VanillaTarget, IReadOnlyList<TilePoint> ExitTiles) GetResidenceReturnExits(PortalEdge edge, VanillaExitPassage passage)
        {
            return edge switch
            {
                PortalEdge.South => ("Backwoods", passage.NorthExitTiles),
                PortalEdge.North => ("Forest", passage.SouthExitTiles),
                PortalEdge.West or PortalEdge.East => ("BusStop", passage.EastExitTiles),
                _ => throw new ArgumentOutOfRangeException(nameof(edge), edge, null)
            };
        }

        private static string VanillaTargetForSide(AnnexSide side) => side switch
        {
            AnnexSide.North => "Backwoods",
            AnnexSide.East => "BusStop",
            AnnexSide.South => "Forest",
            _ => throw new ArgumentOutOfRangeException(nameof(side), side, null)
        };

        private static PelicanWarpConditionDescriptor CloneCondition(PelicanWarpConditionDescriptor source) => new()
        {
            Kind = source.Kind,
            DoorId = source.DoorId,
            SlotId = source.SlotId,
            Policy = source.Policy,
            OwnerId = source.OwnerId,
            TenantId = source.TenantId,
            AccessibleForViewer = source.AccessibleForViewer
        };
    }
}
