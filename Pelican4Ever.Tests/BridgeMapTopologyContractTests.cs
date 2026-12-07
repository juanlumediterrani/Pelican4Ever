using System;
using System.Collections.Generic;
using System.Linq;
using Pelican4Ever.Core.Admin;
using Pelican4Ever.Core.World;
using Xunit;

namespace Pelican4Ever.Tests
{
    public class BridgeMapTopologyContractTests
    {
        private static List<DoorSpec> SampleDoors() => new()
        {
            new DoorSpec("Farm_Portal_01", "Farm", 18, 1, PortalEdge.North, "Pelican4Ever_Farm_01"),
            new DoorSpec("Farm_Portal_05", "Pelican4Ever_Bridge_1", 8, 1, PortalEdge.North, "Pelican4Ever_Farm_05"),
            new DoorSpec("Farm_Portal_06", "Pelican4Ever_Bridge_1", 25, 1, PortalEdge.North, "Pelican4Ever_Farm_06"),
            new DoorSpec("Farm_Portal_17", "Pelican4Ever_Bridge_4", 8, 1, PortalEdge.North, "Pelican4Ever_Farm_17"),
            new DoorSpec("Farm_Portal_21", "Pelican4Ever_Bridge_5", 8, 1, PortalEdge.North, "Pelican4Ever_Farm_21")
        };

        [Fact]
        public void Build_16Slots_IncludesWestBridgesOnly_WithoutTownAnchor()
        {
            var assignments = new Dictionary<string, DoorAssignment>(StringComparer.OrdinalIgnoreCase);
            var annexes = new Dictionary<string, AnnexAssignment>(StringComparer.OrdinalIgnoreCase);

            PelicanBridgeTopologySnapshotDto snapshot = BridgeMapTopologyBuilder.Build(
                farmSlotCount: 16,
                doors: SampleDoors(),
                assignments: assignments,
                annexes: annexes);

            Assert.Equal(BridgeMapTopologyContract.CurrentSchemaVersion, snapshot.SchemaVersion);
            Assert.Equal(16, snapshot.FarmSlotCount);
            Assert.Equal(3, snapshot.ActiveBridgeCount);

            var mapIds = snapshot.Maps.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
            Assert.Contains("Farm", mapIds);
            Assert.Contains("Pelican4Ever_Bridge_1", mapIds);
            Assert.Contains("Pelican4Ever_Bridge_2", mapIds);
            Assert.Contains("Pelican4Ever_Bridge_3", mapIds);
            Assert.DoesNotContain("Pelican4Ever_Bridge_4", mapIds);
            Assert.DoesNotContain("Town", mapIds);

            Assert.Empty(BridgeMapTopologyBuilder.Validate(snapshot));
            Assert.Contains(snapshot.Warps, w => w.Kind == "bridge_passage" && w.OriginMap == "Farm" && w.DestinationMap == "Pelican4Ever_Bridge_1");
            Assert.Contains(snapshot.Warps, w => w.Kind == "bridge_passage" && w.OriginMap == "Pelican4Ever_Bridge_1" && w.DestinationMap == "Farm");
        }

        [Fact]
        public void Build_32And64Slots_IncludesTownEastGatesAndChains()
        {
            var assignments = new Dictionary<string, DoorAssignment>(StringComparer.OrdinalIgnoreCase);
            var annexes = new Dictionary<string, AnnexAssignment>(StringComparer.OrdinalIgnoreCase);

            PelicanBridgeTopologySnapshotDto snapshot32 = BridgeMapTopologyBuilder.Build(
                32, SampleDoors(), assignments, annexes);
            Assert.Equal(7, snapshot32.ActiveBridgeCount);
            Assert.Contains(snapshot32.Maps, m => m.Id == "Town" && m.Kind == "town_anchor");
            Assert.Contains(snapshot32.Maps, m => m.Id == "Pelican4Ever_Bridge_4" && m.Chain == "east_blacksmith");
            Assert.Contains(snapshot32.Maps, m => m.Id == "Pelican4Ever_Bridge_5" && m.Chain == "east_museum");
            Assert.Contains(snapshot32.Warps, w => w.Kind == "town_gate" && w.OriginMap == "Town" && w.OriginX == 130 && w.OriginY == 81 && w.DestinationMap == "Pelican4Ever_Bridge_4");
            Assert.Contains(snapshot32.Warps, w => w.Kind == "town_gate" && w.OriginMap == "Town" && w.OriginX == 130 && w.OriginY == 92 && w.DestinationMap == "Pelican4Ever_Bridge_5");
            Assert.Empty(BridgeMapTopologyBuilder.Validate(snapshot32));

            PelicanBridgeTopologySnapshotDto snapshot64 = BridgeMapTopologyBuilder.Build(
                64, SampleDoors(), assignments, annexes);
            Assert.Equal(15, snapshot64.ActiveBridgeCount);
            Assert.Contains(snapshot64.Maps, m => m.Id == "Pelican4Ever_Bridge_15");
            Assert.Empty(BridgeMapTopologyBuilder.Validate(snapshot64));
        }

        [Fact]
        public void Build_ClaimedResidencesAnnexesAndPermissions_AreRepresentedAccurately()
        {
            const long ownerId = 1001;
            const long tenantId = 2002;
            const long friendId = 3003;
            const long strangerId = 4004;

            var assignments = new Dictionary<string, DoorAssignment>(StringComparer.OrdinalIgnoreCase)
            {
                ["Farm_Portal_05"] = new DoorAssignment
                {
                    DoorId = "Farm_Portal_05",
                    FarmSlotId = "Pelican4Ever_Farm_05",
                    FarmType = "Standard",
                    OwnerId = ownerId,
                    TenantId = tenantId,
                    Policy = AccessPolicy.Friends,
                    Friends = new HashSet<long> { friendId }
                },
                ["Farm_Portal_06"] = new DoorAssignment
                {
                    DoorId = "Farm_Portal_06",
                    FarmSlotId = "Pelican4Ever_Farm_06",
                    FarmType = "Standard",
                    OwnerId = 9999,
                    Policy = AccessPolicy.Locked
                }
            };

            var annexes = new Dictionary<string, AnnexAssignment>(StringComparer.OrdinalIgnoreCase)
            {
                ["Pelican4Ever_Annex_05_East"] = new AnnexAssignment
                {
                    AnnexId = "Pelican4Ever_Annex_05_East",
                    ResidenceSlotId = "Pelican4Ever_Farm_05",
                    Side = AnnexSide.East,
                    TemplateId = "Foraging",
                    OwnerId = ownerId
                }
            };

            PelicanBridgeTopologySnapshotDto ownerView = BridgeMapTopologyBuilder.Build(16, SampleDoors(), assignments, annexes, ownerId);
            Assert.Empty(BridgeMapTopologyBuilder.Validate(ownerView));

            var ownPortals = ownerView.Warps.Where(w => w.Kind == "residence_portal" && w.DestinationMap == "Pelican4Ever_Farm_05").ToList();
            Assert.Equal(4, ownPortals.Count);
            Assert.All(ownPortals, w => Assert.True(w.Condition.AccessibleForViewer));

            var lockedPortals = ownerView.Warps.Where(w => w.Kind == "residence_portal" && w.DestinationMap == "Pelican4Ever_Farm_06").ToList();
            Assert.Equal(4, lockedPortals.Count);
            Assert.All(lockedPortals, w =>
            {
                Assert.False(w.Condition.AccessibleForViewer);
                Assert.Equal("Locked", w.Condition.Policy);
            });

            var returnWarp = ownerView.Warps.First(w => w.Kind == "residence_return" && w.OriginMap == "Pelican4Ever_Farm_05");
            Assert.Equal("Pelican4Ever_Bridge_1", returnWarp.DestinationMap);
            Assert.Equal("Forest", returnWarp.VanillaInterceptedTarget);
            Assert.True(returnWarp.Condition.AccessibleForViewer);

            var annexEntry = ownerView.Warps.First(w => w.Kind == "annex_entry" && w.DestinationMap == "Pelican4Ever_Annex_05_East");
            Assert.Equal("BusStop", annexEntry.VanillaInterceptedTarget);
            Assert.Equal("annex_unlocked", annexEntry.Condition.Kind);
            Assert.True(annexEntry.Condition.AccessibleForViewer);

            Assert.Contains(ownerView.Warps, w =>
                w.Kind == "annex_return"
                && w.OriginMap == "Pelican4Ever_Annex_05_East"
                && w.DestinationMap == "Pelican4Ever_Farm_05");

            Assert.True(ownerView.BlockedVanillaExits.TryGetValue("Pelican4Ever_Farm_05", out var blocked05));
            Assert.Contains("Backwoods", blocked05);
            Assert.Contains("Mountain", blocked05);
            Assert.DoesNotContain("BusStop", blocked05);

            // Inquilino y amigo pueden entrar; desconocido no.
            PelicanBridgeTopologySnapshotDto tenantView = BridgeMapTopologyBuilder.Build(16, SampleDoors(), assignments, annexes, tenantId);
            Assert.True(tenantView.Warps.First(w => w.Kind == "residence_portal" && w.DestinationMap == "Pelican4Ever_Farm_05").Condition.AccessibleForViewer);

            PelicanBridgeTopologySnapshotDto friendView = BridgeMapTopologyBuilder.Build(16, SampleDoors(), assignments, annexes, friendId);
            Assert.True(friendView.Warps.First(w => w.Kind == "residence_portal" && w.DestinationMap == "Pelican4Ever_Farm_05").Condition.AccessibleForViewer);

            PelicanBridgeTopologySnapshotDto strangerView = BridgeMapTopologyBuilder.Build(16, SampleDoors(), assignments, annexes, strangerId);
            Assert.False(strangerView.Warps.First(w => w.Kind == "residence_portal" && w.DestinationMap == "Pelican4Ever_Farm_05").Condition.AccessibleForViewer);

            string json = BridgeMapTopologyBuilder.Serialize(ownerView);
            Assert.Contains(BridgeMapTopologyContract.CurrentSchemaVersion, json);
        }
    }
}
