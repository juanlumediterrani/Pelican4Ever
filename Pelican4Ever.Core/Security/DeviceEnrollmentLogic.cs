using System;
using System.Collections.Generic;
using System.Linq;
using Pelican4Ever.Core.World;

namespace Pelican4Ever.Core.Security
{
    /// <summary>
    /// Aprobación manual por el propietario de un dispositivo recién observado por handshake ECDSA (P4E\x02).
    /// </summary>
    public static class DeviceEnrollmentLogic
    {
        /// <summary>
        /// Aprueba un dispositivo a partir únicamente de una observación reciente de handshake ECDSA válido
        /// y opcionalmente un alias legible (por defecto <c>Jugador_&lt;fp&gt;</c>), sin depender de IP ni invitaciones.
        /// </summary>
        public static bool ApproveObservedDevice(
            ServerWorldState state,
            string fingerprintPrefix,
            string? aliasOverride,
            IReadOnlyCollection<UnpairedHandshakeObservation> observations,
            DateTimeOffset nowUtc,
            out AuthorizedDevice? approvedDevice,
            out string message)
        {
            approvedDevice = null;
            if (state == null)
                throw new ArgumentNullException(nameof(state));

            string cleanFp = (fingerprintPrefix ?? string.Empty).Trim().ToLowerInvariant();
            if (!ProbationAndBlacklistLogic.IsValidFingerprintPrefix(cleanFp))
            {
                message = "La huella debe tener al menos 8 caracteres hexadecimales (ej. 12 caracteres).";
                return false;
            }

            List<UnpairedHandshakeObservation> matches = (observations ?? Array.Empty<UnpairedHandshakeObservation>())
                .Where(o =>
                    o != null &&
                    (nowUtc - o.ObservedAtUtc) <= ProbationAndBlacklistLogic.UnpairedObservationTtl &&
                    o.Fingerprint.StartsWith(cleanFp, StringComparison.OrdinalIgnoreCase))
                .GroupBy(o => o.Fingerprint, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(x => x.ObservedAtUtc).First())
                .ToList();

            if (matches.Count == 0)
            {
                message = $"No se encontró ninguna conexión ECDSA reciente para '{cleanFp}'.";
                return false;
            }

            if (matches.Count > 1)
            {
                message = $"El prefijo '{cleanFp}' coincide con varios dispositivos recientes; especifica más caracteres.";
                return false;
            }

            UnpairedHandshakeObservation match = matches[0];
            if (ProbationAndBlacklistLogic.IsBlacklisted(state, match.Fingerprint, null, out BlacklistEntry? bl))
            {
                message = $"El dispositivo está en lista negra ({bl?.Reason ?? "sin motivo"}). Retira la lista negra primero con p4e_blacklist_remove.";
                return false;
            }

            if (ServerDeviceRegistry.IsDeviceAuthorized(state, match.Fingerprint, out AuthorizedDevice? existing) && existing != null)
            {
                approvedDevice = existing;
                string shortExisting = match.Fingerprint.Length >= 12 ? match.Fingerprint[..12] : match.Fingerprint;
                message = $"El dispositivo '{existing.Alias}' (huella: {shortExisting}) ya está autorizado.";
                return true;
            }

            string prefix8 = match.Fingerprint.Length >= 8 ? match.Fingerprint[..8] : match.Fingerprint;
            string alias = !string.IsNullOrWhiteSpace(aliasOverride)
                ? aliasOverride.Trim()
                : $"Jugador_{prefix8}";

            approvedDevice = ServerDeviceRegistry.RegisterOrUpdateDevice(
                state,
                match.PublicKeyBase64,
                alias,
                boundPlayerId: 0,
                ip: match.RemoteIp,
                nowUtc: nowUtc);

            approvedDevice.InvitedBy = "owner";
            approvedDevice.ProbationStage = ProbationStage.None;
            approvedDevice.GraduatedAtUtc = null;

            string shortFp = match.Fingerprint.Length >= 12 ? match.Fingerprint[..12] : match.Fingerprint;
            message = $"¡Dispositivo '{approvedDevice.Alias}' (huella: {shortFp}) aprobado correctamente!";
            return true;
        }
    }
}
