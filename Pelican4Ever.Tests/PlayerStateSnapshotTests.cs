using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Pelican4Ever.Core.Admin;
using Pelican4Ever.Core.Config;
using Pelican4Ever.Core.World;
using Xunit;

namespace Pelican4Ever.Tests
{
    public class PlayerStateSnapshotTests
    {
        private static PlayerStateSnapshotDto CreateValidSnapshot()
        {
            const long hostId = 1234567890L;
            const long clientId = -1349064639806311618L;
            const string uniqueId = "449617596";

            return new PlayerStateSnapshotDto
            {
                SchemaVersion = PlayerStateSnapshotLogic.CurrentSchemaVersion,
                GeneratedAtUtc = "2026-12-07T17:00:00.0000000Z",
                Trigger = "Saved",
                Save = new PlayerStateSaveIdentityDto
                {
                    SaveFolderName = "PelicanValley_449617596",
                    UniqueIdForThisGame = uniqueId,
                    LoadId = "0123456789abcdef0123456789abcdef",
                    FarmName = "Niu"
                },
                Health = new PlayerStateHealthDto
                {
                    Status = "Ok",
                    SaveLoaded = true,
                    LastTickUtc = "2026-12-07T17:00:00.0000000Z",
                    ModVersion = "0.6.0-dev",
                    GameVersion = "1.6.15",
                    SmapiVersion = "4.1.10"
                },
                Clock = new PlayerStateClockDto
                {
                    RealTimeUtc = "2026-12-07T17:00:00.0000000Z",
                    LocalTime = "2026-12-07T18:00:00",
                    TimeZoneId = "Europe/Madrid",
                    GameTimeOfDay = 1800,
                    TotalGameDays = 25,
                    Year = 1,
                    Season = "spring",
                    DayOfMonth = 25,
                    IsNightHold = false,
                    NextRolloverLocalTime = "2026-12-08T02:00:00",
                    SecondsUntilNextRollover = 28800,
                    LastRolloverGameDay = 24,
                    SaveFolderName = "PelicanValley_449617596",
                    IsMultiplayerServer = true
                },
                Players = new List<PlayerStateResidentDto>
                {
                    new()
                    {
                        PlayerId = clientId,
                        PlayerIdDigest = PlayerStateSnapshotLogic.ComputePlayerIdDigest(clientId),
                        SaveId = PlayerStateSnapshotLogic.ComputePlayerSaveId(uniqueId, clientId),
                        Name = "Dr4co",
                        IsHost = false,
                        IsClaimed = true,
                        IsOnline = false,
                        ResidenceSlotId = "Pelican4Ever_Farm_05",
                        ResidenceDoorId = "Farm_Portal_05",
                        ResidenceFarmType = "Standard",
                        SleepState = "Rested",
                        LastActiveGameDay = 25,
                        RestedOnGameDay = 25,
                        LastOutcome = "Rested"
                    },
                    new()
                    {
                        PlayerId = hostId,
                        PlayerIdDigest = PlayerStateSnapshotLogic.ComputePlayerIdDigest(hostId),
                        SaveId = PlayerStateSnapshotLogic.ComputePlayerSaveId(uniqueId, hostId),
                        Name = "Yuki",
                        IsHost = true,
                        IsClaimed = true,
                        IsOnline = true,
                        LocationName = "Farm",
                        ResidenceSlotId = "Pelican4Ever_Farm_01",
                        ResidenceDoorId = "Farm_Portal_01",
                        ResidenceFarmType = "Standard",
                        SleepState = "Awake",
                        LastActiveGameDay = 25,
                        RestedOnGameDay = -1,
                        LastOutcome = "Untouched"
                    }
                },
                BridgeTopology = BridgeMapTopologyBuilder.Build(
                    16,
                    new[] { new DoorSpec("Farm_Portal_05", "Pelican4Ever_Bridge_1", 8, 1, PortalEdge.North, "Pelican4Ever_Farm_05") },
                    new Dictionary<string, DoorAssignment>
                    {
                        ["Farm_Portal_05"] = new DoorAssignment
                        {
                            DoorId = "Farm_Portal_05",
                            FarmSlotId = "Pelican4Ever_Farm_05",
                            OwnerId = clientId,
                            Policy = AccessPolicy.Locked
                        }
                    },
                    new Dictionary<string, AnnexAssignment>(),
                    clientId)
            };
        }

        [Fact]
        public void ComputeDigests_SupportNegative64BitPlayerIds()
        {
            const long clientId = -1349064639806311618L;
            string expectedDigest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("-1349064639806311618"))).ToLowerInvariant()[..16];
            string expectedSaveId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("449617596:-1349064639806311618"))).ToLowerInvariant();

            Assert.Equal(expectedDigest, PlayerStateSnapshotLogic.ComputePlayerIdDigest(clientId));
            Assert.Equal(expectedSaveId, PlayerStateSnapshotLogic.ComputePlayerSaveId("449617596", clientId));
        }

        [Fact]
        public void SerializeAndVerify_SucceedsAndContainsNoSecrets()
        {
            PlayerStateSnapshotDto snapshot = CreateValidSnapshot();
            Assert.Empty(PlayerStateSnapshotLogic.Validate(snapshot));

            string json = PlayerStateSnapshotLogic.SerializeAndVerify(snapshot);
            Assert.False(PlayerStateSnapshotLogic.ContainsForbiddenSecretKeys(json));
            Assert.Contains(PlayerStateSnapshotLogic.CurrentSchemaVersion, json);
            Assert.Contains("PelicanValley_449617596", json);
            Assert.Contains(BridgeMapTopologyContract.CurrentSchemaVersion, json);
        }

        [Theory]
        [InlineData("{\"AdminApiToken\":\"abc\"}")]
        [InlineData("{\"Nested\":{\"OwnerToken\":\"abc\"}}")]
        [InlineData("{\"Nested\":{\"OwnerTokenMasked\":\"a1b2...c3d4\"}}")]
        [InlineData("{\"Nested\":{\"Fingerprint\":\"deadbeef\"}}")]
        [InlineData("{\"Nested\":{\"Secret\":\"xyz\"}}")]
        [InlineData("{\"Header\":\"Bearer supersecreto\"}")]
        [InlineData("{\"Value\":\"" + ServerConfig.DefaultInsecureAdminToken + "\"}")]
        public void ContainsForbiddenSecretKeys_DetectsSecretsAtAnyDepth(string json)
        {
            Assert.True(PlayerStateSnapshotLogic.ContainsForbiddenSecretKeys(json));
        }

        [Fact]
        public void Validate_RejectsMismatchedSaveFolderOrDigest()
        {
            PlayerStateSnapshotDto badClock = CreateValidSnapshot();
            badClock.Clock.SaveFolderName = "OtraPartida_999";
            Assert.Contains(PlayerStateSnapshotLogic.Validate(badClock), e => e.Contains("Clock.SaveFolderName", StringComparison.Ordinal));

            PlayerStateSnapshotDto badSaveId = CreateValidSnapshot();
            badSaveId.Players[0].SaveId = new string('0', 64);
            Assert.Contains(PlayerStateSnapshotLogic.Validate(badSaveId), e => e.Contains("SaveId no coincide", StringComparison.Ordinal));
        }

        [Fact]
        public void ResolveOutputPath_PrioritizesConfigThenEnvThenDefaultAndRejectsTraversal()
        {
            string explicitPath = PlayerStateSnapshotLogic.ResolveOutputPath("/srv/pelican/state.json", "/tmp/env.json", "/data", "Save_1");
            Assert.Equal("/srv/pelican/state.json", explicitPath);

            string envPath = PlayerStateSnapshotLogic.ResolveOutputPath("", "/tmp/env.json", "/data", "Save_1");
            Assert.Equal("/tmp/env.json", envPath);

            string defaultPath = PlayerStateSnapshotLogic.ResolveOutputPath(null, null, "/var/stardew", "PelicanValley_449617596");
            Assert.Equal(Path.Combine("/var/stardew", PlayerStateSnapshotLogic.DefaultDirectoryName, "PelicanValley_449617596.json"), defaultPath);

            Assert.Throws<ArgumentException>(() => PlayerStateSnapshotLogic.ResolveOutputPath(null, null, "/var/stardew", "../escape"));
            Assert.Throws<ArgumentException>(() => PlayerStateSnapshotLogic.ResolveOutputPath(null, null, "/var/stardew", "sub/dir"));
        }
    }
}
