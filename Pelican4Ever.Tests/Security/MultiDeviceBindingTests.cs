using System;
using System.Collections.Generic;
using Pelican4Ever.Core.Config;
using Pelican4Ever.Core.Players;
using Pelican4Ever.Core.Security;
using Pelican4Ever.Core.World;
using Xunit;

namespace Pelican4Ever.Tests.Security
{
    public class MultiDeviceBindingTests
    {
        private readonly DateTimeOffset BaseTime = new(2026, 12, 9, 0, 30, 0, TimeSpan.Zero);

        [Fact]
        public void LinkDevice_AllowsMultipleDevicesForSamePlayer_RegardlessOfDictionaryOrder()
        {
            var state = new ServerWorldState();
            long playerId = 1001L;
            var player = state.GetOrCreatePlayer(playerId, "mTx");

            using var pcKey = DeviceKeyPair.Generate();
            using var mobileKey = DeviceKeyPair.Generate();
            using var strangerKey = DeviceKeyPair.Generate();

            string pcFp = pcKey.GetFingerprint();
            string mobileFp = mobileKey.GetFingerprint();
            string strangerFp = strangerKey.GetFingerprint();

            // Insertar el dispositivo secundario primero y el principal después en el diccionario
            var pcDev = ServerDeviceRegistry.RegisterOrUpdateDevice(state, pcKey.GetPublicKeyBase64(), "mTx-PC", playerId, "10.0.0.1", BaseTime);
            pcDev.ProbationStage = ProbationStage.Graduated;
            pcDev.GraduatedAtUtc = BaseTime.AddHours(-24);
            pcDev.InvitedBy = "owner";

            var mobileObs = new UnpairedHandshakeObservation
            {
                Fingerprint = mobileFp,
                PublicKeyBase64 = mobileKey.GetPublicKeyBase64(),
                RemoteIp = "10.0.0.2",
                ObservedAtUtc = BaseTime.AddMinutes(-2)
            };

            bool ok = ServerDeviceRegistry.LinkDevice(
                state,
                mobileFp[..12],
                "mTx",
                BaseTime,
                ServerConfig.DefaultMaxDevicesPerPlayer,
                out AuthorizedDevice? linkedMobile,
                out PlayerRecord? rec,
                out string msg,
                new[] { mobileObs });

            Assert.True(ok, msg);
            Assert.NotNull(linkedMobile);
            Assert.Equal(playerId, linkedMobile!.BoundPlayerId);
            Assert.Equal(ProbationStage.Graduated, linkedMobile.ProbationStage);
            Assert.Equal(pcDev.GraduatedAtUtc, linkedMobile.GraduatedAtUtc);
            Assert.Equal(pcFp, player.OwnerToken); // El principal no se sobrescribe

            // Ambos dispositivos autorizados pueden seleccionar la ranura
            Assert.Equal(SlotSelectionResult.AllowedExisting, FarmhandAuthLogic.AuthorizeSlotSelection(state, playerId, pcFp, out _));
            Assert.Equal(SlotSelectionResult.AllowedExisting, FarmhandAuthLogic.AuthorizeSlotSelection(state, playerId, mobileFp, out _));

            // Cada receptor recibe su propia huella en userID.Value
            Assert.Equal(pcFp, FarmhandAuthLogic.GetSanitizedFarmhandUserId(state, playerId, rec, pcFp));
            Assert.Equal(mobileFp, FarmhandAuthLogic.GetSanitizedFarmhandUserId(state, playerId, rec, mobileFp));

            // Un tercero autorizado sin vínculo sigue bloqueado
            ServerDeviceRegistry.RegisterOrUpdateDevice(state, strangerKey.GetPublicKeyBase64(), "Intruder", 0, "10.0.0.99", BaseTime);
            Assert.Equal(SlotSelectionResult.DeniedBelongsToAnother, FarmhandAuthLogic.AuthorizeSlotSelection(state, playerId, strangerFp, out _));
        }

        [Fact]
        public void LinkDevice_EnforcesMaxDevicesAndRejectsDeviceBoundToAnotherPlayer()
        {
            var state = new ServerWorldState();
            state.GetOrCreatePlayer(1001L, "Alice");
            state.GetOrCreatePlayer(1002L, "Bob");

            using var d1 = DeviceKeyPair.Generate();
            using var d2 = DeviceKeyPair.Generate();
            using var d3 = DeviceKeyPair.Generate();
            using var bobDev = DeviceKeyPair.Generate();

            ServerDeviceRegistry.RegisterOrUpdateDevice(state, d1.GetPublicKeyBase64(), "Alice-1", 1001L, nowUtc: BaseTime);
            ServerDeviceRegistry.RegisterOrUpdateDevice(state, d2.GetPublicKeyBase64(), "Alice-2", 0, nowUtc: BaseTime);
            ServerDeviceRegistry.RegisterOrUpdateDevice(state, d3.GetPublicKeyBase64(), "Alice-3", 0, nowUtc: BaseTime);
            ServerDeviceRegistry.RegisterOrUpdateDevice(state, bobDev.GetPublicKeyBase64(), "Bob-1", 1002L, nowUtc: BaseTime);

            Assert.True(ServerDeviceRegistry.LinkDevice(state, d2.GetFingerprint(), "Alice", BaseTime, maxDevicesPerPlayer: 2, out _, out _, out string okMsg), okMsg);

            // Superar el máximo de 2 dispositivos falla
            Assert.False(ServerDeviceRegistry.LinkDevice(state, d3.GetFingerprint(), "Alice", BaseTime, maxDevicesPerPlayer: 2, out _, out _, out string maxMsg));
            Assert.Contains("máximo de 2", maxMsg);

            // Ligar un dispositivo que ya pertenece a Bob falla
            Assert.False(ServerDeviceRegistry.LinkDevice(state, bobDev.GetFingerprint(), "Alice", BaseTime, maxDevicesPerPlayer: 3, out _, out _, out string otherMsg));
            Assert.Contains("otro personaje", otherMsg);
        }

        [Fact]
        public void UnlinkDevice_RevokesDeviceAndPromotesNextPrimaryOwner()
        {
            var state = new ServerWorldState();
            long playerId = 1001L;
            var player = state.GetOrCreatePlayer(playerId, "mTx");

            using var d1 = DeviceKeyPair.Generate();
            using var d2 = DeviceKeyPair.Generate();

            ServerDeviceRegistry.RegisterOrUpdateDevice(state, d1.GetPublicKeyBase64(), "PC", playerId, nowUtc: BaseTime);
            ServerDeviceRegistry.RegisterOrUpdateDevice(state, d2.GetPublicKeyBase64(), "Movil", 0, nowUtc: BaseTime.AddMinutes(1));
            Assert.True(ServerDeviceRegistry.LinkDevice(state, d2.GetFingerprint(), "mTx", BaseTime.AddMinutes(1), 3, out _, out _, out _));

            Assert.Equal(d1.GetFingerprint(), player.OwnerToken);

            // Desvincular el principal promueve al segundo como OwnerToken
            bool unlinked = ServerDeviceRegistry.UnlinkDevice(state, d1.GetFingerprint()[..12], out _, out long affectedId, out string msg);
            Assert.True(unlinked, msg);
            Assert.Equal(playerId, affectedId);
            Assert.Equal(DeviceStatus.Revoked, state.AuthorizedDevices[d1.GetFingerprint()].Status);
            Assert.Equal(d2.GetFingerprint(), player.OwnerToken);
            Assert.Equal(SlotSelectionResult.DeniedDeviceNotAuthorized, FarmhandAuthLogic.AuthorizeSlotSelection(state, playerId, d1.GetFingerprint(), out _));
            Assert.Equal(SlotSelectionResult.AllowedExisting, FarmhandAuthLogic.AuthorizeSlotSelection(state, playerId, d2.GetFingerprint(), out _));

            // Desvincular el último limpia OwnerToken
            Assert.True(ServerDeviceRegistry.UnlinkDevice(state, d2.GetFingerprint()[..12], out _, out _, out _));
            Assert.Null(player.OwnerToken);
        }

        [Fact]
        public void MigratePlayer_ByDefaultRevokesPreviousDevices_UnlessKeepOtherDevicesIsTrue()
        {
            var state = new ServerWorldState();
            long playerId = 1001L;
            state.GetOrCreatePlayer(playerId, "mTx");

            using var oldDev = DeviceKeyPair.Generate();
            using var newDev = DeviceKeyPair.Generate();
            using var extraDev = DeviceKeyPair.Generate();

            ServerDeviceRegistry.RegisterOrUpdateDevice(state, oldDev.GetPublicKeyBase64(), "OldPC", playerId, nowUtc: BaseTime);
            ServerDeviceRegistry.RegisterOrUpdateDevice(state, newDev.GetPublicKeyBase64(), "NewPC", 0, nowUtc: BaseTime.AddMinutes(5));

            bool ok = DeviceMigrationLogic.MigratePlayer(state, newDev.GetFingerprint(), "mTx", BaseTime.AddMinutes(5), out _, out _, out string msg);
            Assert.True(ok, msg);
            Assert.Equal(DeviceStatus.Revoked, state.AuthorizedDevices[oldDev.GetFingerprint()].Status);
            Assert.Equal(0L, state.AuthorizedDevices[oldDev.GetFingerprint()].BoundPlayerId);
            Assert.Single(ServerDeviceRegistry.GetDevicesByPlayerId(state, playerId));

            // Con keepOtherDevices = true conserva el existente
            ServerDeviceRegistry.RegisterOrUpdateDevice(state, extraDev.GetPublicKeyBase64(), "Tablet", 0, nowUtc: BaseTime.AddMinutes(10));
            bool okKeep = DeviceMigrationLogic.MigratePlayer(state, extraDev.GetFingerprint(), "mTx", BaseTime.AddMinutes(10), out _, out _, out _, keepOtherDevices: true);
            Assert.True(okKeep);
            Assert.Equal(2, ServerDeviceRegistry.GetDevicesByPlayerId(state, playerId).Count);

            // Aunque OwnerToken ya coincida con extraDev, MigratePlayer (keepOtherDevices: false) revoca el dispositivo anterior restante
            bool okCleanup = DeviceMigrationLogic.MigratePlayer(state, extraDev.GetFingerprint(), "mTx", BaseTime.AddMinutes(15), out _, out _, out string cleanupMsg);
            Assert.True(okCleanup, cleanupMsg);
            Assert.Equal(DeviceStatus.Revoked, state.AuthorizedDevices[newDev.GetFingerprint()].Status);
            Assert.Equal(0L, state.AuthorizedDevices[newDev.GetFingerprint()].BoundPlayerId);
            Assert.Single(ServerDeviceRegistry.GetDevicesByPlayerId(state, playerId));
        }

        [Fact]
        public void ServerConfig_Validate_ChecksMaxDevicesPerPlayerBounds()
        {
            var cfg = new ServerConfig { MaxDevicesPerPlayer = 0 };
            Assert.Contains(cfg.Validate(), e => e.Contains(nameof(ServerConfig.MaxDevicesPerPlayer)));

            cfg.MaxDevicesPerPlayer = ServerConfig.MaxDevicesPerPlayerLimit + 1;
            Assert.Contains(cfg.Validate(), e => e.Contains(nameof(ServerConfig.MaxDevicesPerPlayer)));

            cfg.MaxDevicesPerPlayer = 3;
            Assert.DoesNotContain(cfg.Validate(), e => e.Contains(nameof(ServerConfig.MaxDevicesPerPlayer)));
        }
    }
}
