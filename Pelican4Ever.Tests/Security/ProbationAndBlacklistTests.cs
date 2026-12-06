using System;
using Pelican4Ever.Core.Admin;
using Pelican4Ever.Core.Security;
using Pelican4Ever.Core.World;
using Xunit;

namespace Pelican4Ever.Tests.Security
{
    public class ProbationAndBlacklistTests
    {
        private static readonly DateTimeOffset T0 = new(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);

        private static UnpairedHandshakeObservation MakeObs(DeviceKeyPair key, DateTimeOffset atUtc, string ip = "198.51.100.10")
        {
            return new UnpairedHandshakeObservation
            {
                Fingerprint = key.GetFingerprint(),
                PublicKeyBase64 = Convert.ToBase64String(key.ExportPublicKeySpki()),
                RemoteIp = ip,
                ObservedAtUtc = atUtc
            };
        }

        [Fact]
        public void AdmitAndWatch_EnforcesMaxTwoObservingSlots_AndAdvanceToWatchingFreesSlot()
        {
            var state = new ServerWorldState();
            using var k1 = DeviceKeyPair.Generate();
            using var k2 = DeviceKeyPair.Generate();
            using var k3 = DeviceKeyPair.Generate();

            var obs = new[]
            {
                MakeObs(k1, T0.AddMinutes(1)),
                MakeObs(k2, T0.AddMinutes(1)),
                MakeObs(k3, T0.AddMinutes(10))
            };

            string short1 = k1.GetFingerprint()[..12];
            string short2 = k2.GetFingerprint()[..12];
            string short3 = k3.GetFingerprint()[..12];

            // Admite al primer candidato usando alias Discord de 32 chars
            string alias32 = "very_long_discord_username_32ch_"; // 32 chars
            Assert.True(ProbationAndBlacklistLogic.AdmitObservedDevice(
                state, "111111111111111111", alias32, short1, obs, T0.AddMinutes(2), out var d1, out _));
            Assert.NotNull(d1);
            Assert.Equal("yuki", d1!.InvitedBy);
            Assert.Equal(ProbationStage.Observing, d1.ProbationStage);
            Assert.Equal("111111111111111111", d1.DiscordUserId);
            Assert.Equal(alias32, d1.Alias);
            Assert.True(ServerDeviceRegistry.IsDeviceAuthorized(state, d1.Fingerprint, out _));

            // Admite al segundo candidato -> 2/2 huecos ocupados
            Assert.True(ProbationAndBlacklistLogic.AdmitObservedDevice(
                state, "222222222222222222", "bob.farmer-99", short2, obs, T0.AddMinutes(3), out var d2, out _));
            Assert.Equal(2, ProbationAndBlacklistLogic.CountActiveAdmissionSlots(state));

            // El tercer candidato queda bloqueado mientras haya 2 en observación inicial (15m)
            Assert.False(ProbationAndBlacklistLogic.AdmitObservedDevice(
                state, "333333333333333333", "carol_dc", short3, obs, T0.AddMinutes(4), out _, out string capMsg));
            Assert.Contains("cupo", capMsg, StringComparison.OrdinalIgnoreCase);

            // Al avanzar al candidato 1 a vigilancia de 2h se libera su hueco inmediatamente
            Assert.True(ProbationAndBlacklistLogic.AdvanceToWatching(
                state, d1.Fingerprint[..12], T0.AddMinutes(16), out var watchingDev, out _));
            Assert.Equal(ProbationStage.Watching, watchingDev!.ProbationStage);
            Assert.Equal(1, ProbationAndBlacklistLogic.CountActiveAdmissionSlots(state));

            // Idempotencia si se vuelve a llamar AdvanceToWatching sobre alguien ya en Watching
            Assert.True(ProbationAndBlacklistLogic.AdvanceToWatching(
                state, d1.Alias, T0.AddMinutes(17), out _, out _));

            // Con el hueco libre ya puede entrar el tercer candidato
            Assert.True(ProbationAndBlacklistLogic.AdmitObservedDevice(
                state, "333333333333333333", "carol_dc", short3, obs, T0.AddMinutes(17), out var d3, out _));
            Assert.Equal(ProbationStage.Observing, d3!.ProbationStage);
            Assert.Equal(2, ProbationAndBlacklistLogic.CountActiveAdmissionSlots(state));

            // El candidato en vigilancia (2h) puede graduarse correctamente al pasar 24h + rollover
            Assert.True(ProbationAndBlacklistLogic.GraduateDevice(
                state, d1.Alias, T0.AddHours(25), out var graduated, out _));
            Assert.Equal(ProbationStage.Graduated, graduated!.ProbationStage);

            // Ni graduados ni aprobados por el dueño pueden retroceder a Watching
            Assert.False(ProbationAndBlacklistLogic.AdvanceToWatching(state, d1.Alias, T0.AddHours(26), out _, out _));
            using var ownerKey = DeviceKeyPair.Generate();
            var ownerObs = new[] { MakeObs(ownerKey, T0.AddMinutes(1)) };
            Assert.True(DeviceEnrollmentLogic.ApproveObservedDevice(
                state, ownerKey.GetFingerprint()[..12], "owner_friend", ownerObs, T0.AddMinutes(2), out var ownerDev, out _));
            Assert.Equal(ProbationStage.None, ownerDev!.ProbationStage);
            Assert.False(ProbationAndBlacklistLogic.AdvanceToWatching(state, ownerDev.Alias, T0.AddMinutes(20), out _, out _));
        }

        [Fact]
        public void Blacklist_DuringObservingOrWatching_RevokesFreesSlot_AndBlocksUntilOwnerRemoval()
        {
            var state = new ServerWorldState();
            using var kObs = DeviceKeyPair.Generate();
            using var kWatch = DeviceKeyPair.Generate();
            string fpObs = kObs.GetFingerprint();
            string fpWatch = kWatch.GetFingerprint();

            var obs = new[]
            {
                MakeObs(kObs, T0.AddMinutes(1), "203.0.113.55"),
                MakeObs(kWatch, T0.AddMinutes(1), "203.0.113.56")
            };

            Assert.True(ProbationAndBlacklistLogic.AdmitObservedDevice(
                state, "444444444444444444", "trolero_obs", fpObs[..12], obs, T0.AddMinutes(2), out var devObs, out _));
            devObs!.BoundPlayerId = 9001;
            var recObs = state.GetOrCreatePlayer(9001, "TroleroObs");
            recObs.OwnerToken = fpObs;
            recObs.DiscordUserId = "444444444444444444";
            recObs.DiscordAlias = "trolero_obs";

            Assert.True(ProbationAndBlacklistLogic.AdmitObservedDevice(
                state, "555555555555555555", "trolero_watch", fpWatch[..12], obs, T0.AddMinutes(3), out var devWatch, out _));
            Assert.True(ProbationAndBlacklistLogic.AdvanceToWatching(
                state, fpWatch[..12], T0.AddMinutes(18), out _, out _));

            // 1 en Observing + 1 en Watching => solo 1 hueco ocupado
            Assert.Equal(1, ProbationAndBlacklistLogic.CountActiveAdmissionSlots(state));

            // Blacklist sobre el que estaba en Observing libera el hueco y limpia posesión
            Assert.True(ProbationAndBlacklistLogic.AddToBlacklist(
                state, "444444444444444444", "Flood + VisitorGuard", "yuki", T0.AddMinutes(20), out var entry, out var affectedIds, out _));
            Assert.NotNull(entry);
            Assert.Contains(9001L, affectedIds);
            Assert.Equal(DeviceStatus.Blacklisted, state.AuthorizedDevices[fpObs].Status);
            Assert.Equal(ProbationStage.Blacklisted, state.AuthorizedDevices[fpObs].ProbationStage);
            Assert.False(ServerDeviceRegistry.IsDeviceAuthorized(state, fpObs, out _));
            Assert.Equal(0, ProbationAndBlacklistLogic.CountActiveAdmissionSlots(state));
            Assert.True(string.IsNullOrEmpty(recObs.OwnerToken));

            // Blacklist sobre el que estaba en Watching también lo revoca permanentemente
            Assert.True(ProbationAndBlacklistLogic.AddToBlacklist(
                state, "trolero_watch", "Tag injection", "yuki", T0.AddMinutes(25), out _, out _, out _));
            Assert.Equal(DeviceStatus.Blacklisted, state.AuthorizedDevices[fpWatch].Status);
            Assert.False(ServerDeviceRegistry.IsDeviceAuthorized(state, fpWatch, out _));

            // Bloquea nueva admisión tanto por Discord ID como por huella
            using var freshKey = DeviceKeyPair.Generate();
            var freshObs = new[]
            {
                MakeObs(freshKey, T0.AddMinutes(26)),
                MakeObs(kObs, T0.AddMinutes(26))
            };
            Assert.False(ProbationAndBlacklistLogic.AdmitObservedDevice(
                state, "444444444444444444", "otro_alias", freshKey.GetFingerprint()[..12], freshObs, T0.AddMinutes(27), out _, out string blockMsg));
            Assert.Contains("lista negra", blockMsg, StringComparison.OrdinalIgnoreCase);

            Assert.False(ProbationAndBlacklistLogic.AdmitObservedDevice(
                state, "666666666666666666", "cuenta_nueva", fpObs[..12], freshObs, T0.AddMinutes(27), out _, out _));

            // Solo RemoveFromBlacklist (propietario) retira el veto y deja Readmitir una observación nueva
            Assert.True(ProbationAndBlacklistLogic.RemoveFromBlacklist(state, fpObs[..12], out _, out _));
            Assert.False(ProbationAndBlacklistLogic.IsBlacklisted(state, fpObs, "444444444444444444", out _));
            Assert.True(ProbationAndBlacklistLogic.AdmitObservedDevice(
                state, "444444444444444444", "trolero_ok", fpObs[..12], freshObs, T0.AddMinutes(28), out var readmitted, out _));
            Assert.Equal(ProbationStage.Observing, readmitted!.ProbationStage);
        }

        [Fact]
        public void TagInjectionDetector_FlagsTagsAndMassMentions_WhileAllowingVanillaEmojis()
        {
            Assert.False(ProbationAndBlacklistLogic.IsSuspiciousChatTagInjection("Hola vecinos [12] vamos a minar"));
            Assert.True(ProbationAndBlacklistLogic.IsSuspiciousChatTagInjection("[color red]soy admin[/color]"));
            Assert.True(ProbationAndBlacklistLogic.IsSuspiciousChatTagInjection("[#ff0000]alerta"));
            Assert.True(ProbationAndBlacklistLogic.IsSuspiciousChatTagInjection("ey @everyone entrar ya"));
            Assert.True(ProbationAndBlacklistLogic.IsSuspiciousChatTagInjection("[Sistema] servidor reiniciando"));
            Assert.True(ProbationAndBlacklistLogic.IsSuspiciousChatTagInjection("texto\u001b[31mrojo"));
        }

        [Fact]
        public void RemoteCommandsAndHostApiCatalog_RegisterConsolidatedProbationAndRejectLegacy()
        {
            Assert.NotNull(RemoteCommandCatalog.Find("p4e_probation_status"));
            Assert.NotNull(RemoteCommandCatalog.Find("p4e_probation_admit"));
            Assert.NotNull(RemoteCommandCatalog.Find("p4e_probation_watch"));
            Assert.NotNull(RemoteCommandCatalog.Find("p4e_probation_graduate"));
            Assert.NotNull(RemoteCommandCatalog.Find("p4e_probation_blacklist"));

            Assert.Null(RemoteCommandCatalog.Find("p4e_probation_ticket"));
            Assert.Null(RemoteCommandCatalog.Find("p4e_probation_approve"));
            Assert.Null(RemoteCommandCatalog.Find("p4e_probation_cancel"));
            Assert.Null(RemoteCommandCatalog.Find("p4e_pair_allow"));

            var removeSpec = RemoteCommandCatalog.Find("p4e_blacklist_remove");
            Assert.NotNull(removeSpec);
            Assert.Equal(RemoteCommandRisk.Sensitive, removeSpec!.Risk);

            Assert.Contains(HostApiCatalog.Routes, r => r.Method == "GET" && r.Path == "/api/v1/host/probation");
            Assert.Equal("player.probation.watching", HostEventTypes.PlayerProbationWatching);
            Assert.Equal("player.blacklisted", HostEventTypes.PlayerBlacklisted);
            Assert.Equal("player.blacklist.removed", HostEventTypes.PlayerBlacklistRemoved);
            Assert.Equal("player.probation.graduated", HostEventTypes.PlayerProbationGraduated);
        }
    }
}
