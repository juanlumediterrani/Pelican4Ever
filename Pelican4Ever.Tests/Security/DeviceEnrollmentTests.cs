using System;
using Pelican4Ever.Core.Security;
using Pelican4Ever.Core.World;
using Xunit;

namespace Pelican4Ever.Tests.Security
{
    public class DeviceEnrollmentTests
    {
        private static readonly DateTimeOffset BaseTime = new(2026, 11, 11, 16, 0, 0, TimeSpan.Zero);

        [Fact]
        public void ApproveObservedDevice_AuthorizesByPrefix_WithOwnerStageNoneAndOptionalAlias()
        {
            var state = new ServerWorldState();
            using var k1 = DeviceKeyPair.Generate();
            using var k2 = DeviceKeyPair.Generate();
            string fp1 = k1.GetFingerprint();
            string fp2 = k2.GetFingerprint();

            var obs = new[]
            {
                new UnpairedHandshakeObservation
                {
                    Fingerprint = fp1,
                    PublicKeyBase64 = k1.GetPublicKeyBase64(),
                    RemoteIp = "83.44.12.34",
                    ObservedAtUtc = BaseTime.AddMinutes(-2)
                },
                new UnpairedHandshakeObservation
                {
                    Fingerprint = fp2,
                    PublicKeyBase64 = k2.GetPublicKeyBase64(),
                    RemoteIp = "83.44.12.35",
                    ObservedAtUtc = BaseTime.AddMinutes(-1)
                }
            };

            Assert.True(DeviceEnrollmentLogic.ApproveObservedDevice(
                state,
                fp1[..12],
                "alice_dc",
                obs,
                BaseTime,
                out var dev1,
                out _));
            Assert.NotNull(dev1);
            Assert.Equal("alice_dc", dev1!.Alias);
            Assert.Equal("owner", dev1.InvitedBy);
            Assert.Equal(ProbationStage.None, dev1.ProbationStage);
            Assert.Equal(DeviceStatus.Active, dev1.Status);
            Assert.Equal(0, dev1.BoundPlayerId);

            // Sin alias explícito asigna Jugador_<8hex>
            Assert.True(DeviceEnrollmentLogic.ApproveObservedDevice(
                state,
                fp2,
                null,
                obs,
                BaseTime,
                out var dev2,
                out _));
            Assert.Equal($"Jugador_{fp2[..8]}", dev2!.Alias);
            Assert.Equal("owner", dev2.InvitedBy);
            Assert.Equal(ProbationStage.None, dev2.ProbationStage);

            // Idempotente si ya estaba autorizado
            Assert.True(DeviceEnrollmentLogic.ApproveObservedDevice(
                state,
                fp1[..12],
                "otro_alias",
                obs,
                BaseTime.AddMinutes(1),
                out var dev1Again,
                out string againMsg));
            Assert.Equal(dev1.Fingerprint, dev1Again!.Fingerprint);
            Assert.Contains("ya está autorizado", againMsg, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void ApproveObservedDevice_RejectsBlacklistedExpiredAndAmbiguous()
        {
            var state = new ServerWorldState();
            using var key = DeviceKeyPair.Generate();
            string fp = key.GetFingerprint();

            var expiredObs = new[]
            {
                new UnpairedHandshakeObservation
                {
                    Fingerprint = fp,
                    PublicKeyBase64 = key.GetPublicKeyBase64(),
                    RemoteIp = "83.44.12.34",
                    ObservedAtUtc = BaseTime.AddMinutes(-20)
                }
            };

            Assert.False(DeviceEnrollmentLogic.ApproveObservedDevice(state, fp[..12], "Dr4co", expiredObs, BaseTime, out _, out _));

            var freshObs = new[]
            {
                new UnpairedHandshakeObservation
                {
                    Fingerprint = fp,
                    PublicKeyBase64 = key.GetPublicKeyBase64(),
                    RemoteIp = "83.44.12.34",
                    ObservedAtUtc = BaseTime.AddMinutes(-1)
                }
            };

            state.Blacklist.Add(new BlacklistEntry
            {
                Fingerprint = fp,
                Alias = "BadGuy",
                Reason = "Test",
                BlacklistedBy = "yuki",
                BlacklistedAtUtc = BaseTime
            });

            Assert.False(DeviceEnrollmentLogic.ApproveObservedDevice(state, fp[..12], "Dr4co", freshObs, BaseTime, out _, out string blMsg));
            Assert.Contains("lista negra", blMsg, StringComparison.OrdinalIgnoreCase);

            // Prefijo ambiguo (dos huellas distintas con mismo prefijo de 8 caracteres)
            var stateClean = new ServerWorldState();
            using var kA = DeviceKeyPair.Generate();
            using var kB = DeviceKeyPair.Generate();
            var ambigObs = new[]
            {
                new UnpairedHandshakeObservation
                {
                    Fingerprint = "deadbeef00001111" + kA.GetFingerprint()[16..],
                    PublicKeyBase64 = kA.GetPublicKeyBase64(),
                    RemoteIp = "83.44.12.34",
                    ObservedAtUtc = BaseTime
                },
                new UnpairedHandshakeObservation
                {
                    Fingerprint = "deadbeef00002222" + kB.GetFingerprint()[16..],
                    PublicKeyBase64 = kB.GetPublicKeyBase64(),
                    RemoteIp = "83.44.12.34",
                    ObservedAtUtc = BaseTime
                }
            };

            Assert.False(DeviceEnrollmentLogic.ApproveObservedDevice(stateClean, "deadbeef0000", null, ambigObs, BaseTime.AddSeconds(10), out _, out string ambMsg));
            Assert.Contains("varios", ambMsg, StringComparison.OrdinalIgnoreCase);
        }
    }
}
