using System;
using Pelican4Ever.Core.Players;
using Pelican4Ever.Core.Security;
using Pelican4Ever.Core.World;
using Xunit;

namespace Pelican4Ever.Tests
{
    public class ClientPairingLogicTests
    {
        private static readonly DateTimeOffset BaseTime = new(2026, 11, 11, 18, 0, 0, TimeSpan.Zero);

        [Fact]
        public void NormalizeIp_AndIsLoopbackIp_HandleIPv4MappedAndEndpoints()
        {
            Assert.Equal("83.44.12.34", ClientPairingLogic.NormalizeIp("::ffff:83.44.12.34"));
            Assert.Equal("83.44.12.34", ClientPairingLogic.NormalizeIp("83.44.12.34:24642"));
            Assert.True(ClientPairingLogic.IsLoopbackIp("127.0.0.1"));
            Assert.True(ClientPairingLogic.IsLoopbackIp("::1"));
            Assert.True(ClientPairingLogic.IsLoopbackIp("localhost"));
            Assert.False(ClientPairingLogic.IsLoopbackIp("83.44.12.34"));
        }

        [Fact]
        public void Revoke_ByAliasPrefixOrDiscordId_RevokesDeviceAndClearsClaim_WithoutMatchingIp()
        {
            var state = new ServerWorldState();
            using var k1 = DeviceKeyPair.Generate();
            using var k2 = DeviceKeyPair.Generate();
            string fp1 = k1.GetFingerprint();
            string fp2 = k2.GetFingerprint();

            var d1 = ServerDeviceRegistry.RegisterOrUpdateDevice(
                state,
                Convert.ToBase64String(k1.ExportPublicKeySpki()),
                "alice_discord",
                boundPlayerId: 2001L,
                ip: "81.1.1.1",
                nowUtc: BaseTime,
                discordUserId: "111222333444555666");
            d1.Status = DeviceStatus.Active;

            var d2 = ServerDeviceRegistry.RegisterOrUpdateDevice(
                state,
                Convert.ToBase64String(k2.ExportPublicKeySpki()),
                "bob_discord",
                boundPlayerId: 2002L,
                ip: "81.1.1.1",
                nowUtc: BaseTime,
                discordUserId: "999888777666555444");
            d2.Status = DeviceStatus.Active;

            state.Players[2001L].PlayerName = "AliceFarmer";
            state.Players[2002L].PlayerName = "BobFarmer";

            // Revocar por IP nunca debe afectar a nadie (varios vecinos pueden compartir NAT/hogar)
            Assert.False(ClientPairingLogic.Revoke(state, "81.1.1.1", out _, out _));
            Assert.Equal(DeviceStatus.Active, state.AuthorizedDevices[fp1].Status);
            Assert.Equal(DeviceStatus.Active, state.AuthorizedDevices[fp2].Status);

            // Revocar por prefijo de huella de 12 hex
            Assert.True(ClientPairingLogic.Revoke(state, fp1[..12], out var affected1, out _));
            Assert.Contains(2001L, affected1);
            Assert.Equal(DeviceStatus.Revoked, state.AuthorizedDevices[fp1].Status);
            Assert.Null(state.Players[2001L].OwnerToken);

            // El segundo dispositivo en la misma IP sigue intacto, pero se revoca por Discord ID
            Assert.Equal(DeviceStatus.Active, state.AuthorizedDevices[fp2].Status);
            Assert.True(ClientPairingLogic.Revoke(state, "999888777666555444", out var affected2, out _));
            Assert.Contains(2002L, affected2);
            Assert.Equal(DeviceStatus.Revoked, state.AuthorizedDevices[fp2].Status);
            Assert.Null(state.Players[2002L].OwnerToken);
        }

        [Fact]
        public void Revoke_RemovesResidualLegacyClientEntryAndResetsPlayerClaim()
        {
            var state = new ServerWorldState();
            var player = state.GetOrCreatePlayer(555L, "LegacyHero");
            player.OwnerToken = "legacy_tok_555";
            state.AuthorizedClients["legacy_tok_555"] = new AuthorizedClient
            {
                ClientToken = "legacy_tok_555",
                Alias = "LegacyAlias",
                BoundPlayerId = 555L,
                LastSeenIp = "77.88.99.11",
                PairedAtUtc = BaseTime
            };

            Assert.True(ClientPairingLogic.Revoke(state, "LegacyHero", out var affected, out _));
            Assert.Contains(555L, affected);
            Assert.Null(player.OwnerToken);
            Assert.Empty(state.AuthorizedClients);
        }
    }
}
