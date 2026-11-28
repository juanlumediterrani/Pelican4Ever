using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using Pelican4Ever.Core.Security;
using Pelican4Ever.Core.World;

namespace Pelican4Ever.Core.Players
{
    /// <summary>
    /// Registro legado de cliente emparejado conservado únicamente para migración pasiva al modelo ECDSA (<see cref="AuthorizedDevice"/>).
    /// </summary>
    public sealed class AuthorizedClient
    {
        public string ClientToken { get; set; } = string.Empty;
        public string Alias { get; set; } = string.Empty;
        public string PairedIp { get; set; } = string.Empty;
        public string LastSeenIp { get; set; } = string.Empty;
        public long BoundPlayerId { get; set; }
        public DateTimeOffset PairedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Registro en memoria de un intento reciente de conexión para diagnóstico.
    /// </summary>
    public sealed class RecentConnectionAttempt
    {
        public string RemoteIp { get; set; } = string.Empty;
        public string MaskedToken { get; set; } = string.Empty;
        public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
        public string Outcome { get; set; } = string.Empty;
    }

    /// <summary>
    /// Utilidades de red y revocación manual de dispositivos por identidad (huella, alias, Discord ID o peón),
    /// sin emparejamiento ni revocación por dirección IP.
    /// </summary>
    public static class ClientPairingLogic
    {
        /// <summary>Normaliza una dirección IP (elimina puerto si viene en formato endpoint y convierte IPv4 mapeada en IPv6).</summary>
        public static string NormalizeIp(string? rawIp)
        {
            if (string.IsNullOrWhiteSpace(rawIp))
                return string.Empty;

            string candidate = rawIp.Trim();

            if (IPEndPoint.TryParse(candidate, out IPEndPoint? ep))
            {
                IPAddress addr = ep.Address.IsIPv4MappedToIPv6 ? ep.Address.MapToIPv4() : ep.Address;
                return addr.ToString();
            }

            if (IPAddress.TryParse(candidate, out IPAddress? parsed))
            {
                return (parsed.IsIPv4MappedToIPv6 ? parsed.MapToIPv4() : parsed).ToString();
            }

            return candidate;
        }

        /// <summary>Indica si la dirección corresponde a loopback local (el propio host o el arnés local).</summary>
        public static bool IsLoopbackIp(string? rawIp)
        {
            if (string.IsNullOrWhiteSpace(rawIp))
                return false;

            string trimmed = rawIp.Trim();
            if (string.Equals(trimmed, "localhost", StringComparison.OrdinalIgnoreCase))
                return true;

            string norm = NormalizeIp(trimmed);
            return IPAddress.TryParse(norm, out IPAddress? addr) && IPAddress.IsLoopback(addr);
        }

        /// <summary>
        /// Revoca un dispositivo autorizado o la reclamación de un jugador buscando por alias, Discord ID,
        /// huella (completa o prefijo de al menos 8 caracteres), nombre de personaje o ID de peón.
        /// Nunca revoca dispositivos por dirección IP.
        /// </summary>
        public static bool Revoke(
            ServerWorldState state,
            string? target,
            out List<long> affectedPlayerIds,
            out string summary)
        {
            affectedPlayerIds = new List<long>();
            if (state == null || string.IsNullOrWhiteSpace(target))
            {
                summary = "Debes especificar una huella, alias, Discord ID o ID de jugador a revocar.";
                return false;
            }

            string clean = target.Trim();
            int removedClients = 0;
            bool parsedId = long.TryParse(clean, out long targetPlayerId);
            var revokedFingerprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (state.AuthorizedDevices != null)
            {
                foreach (var kvp in state.AuthorizedDevices.ToList())
                {
                    AuthorizedDevice? d = kvp.Value;
                    if (d == null)
                        continue;

                    bool match =
                        string.Equals(d.Alias, clean, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrEmpty(d.DiscordUserId) && string.Equals(d.DiscordUserId, clean, StringComparison.Ordinal)) ||
                        string.Equals(d.Fingerprint, clean, StringComparison.OrdinalIgnoreCase) ||
                        (clean.Length >= 8 && d.Fingerprint.StartsWith(clean, StringComparison.OrdinalIgnoreCase)) ||
                        (parsedId && d.BoundPlayerId == targetPlayerId);

                    if (match)
                    {
                        if (d.Status != DeviceStatus.Revoked)
                        {
                            d.Status = DeviceStatus.Revoked;
                            removedClients++;
                        }
                        revokedFingerprints.Add(d.Fingerprint);
                        if (d.BoundPlayerId != 0 && !affectedPlayerIds.Contains(d.BoundPlayerId))
                            affectedPlayerIds.Add(d.BoundPlayerId);
                    }
                }
            }

            if (state.AuthorizedClients != null)
            {
                foreach (var kvp in state.AuthorizedClients.ToList())
                {
                    AuthorizedClient? c = kvp.Value;
                    if (c == null)
                        continue;

                    bool match =
                        string.Equals(c.Alias, clean, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(c.ClientToken, clean, StringComparison.OrdinalIgnoreCase) ||
                        revokedFingerprints.Contains(c.ClientToken) ||
                        (parsedId && c.BoundPlayerId == targetPlayerId);

                    if (!match && c.BoundPlayerId != 0 && state.Players.TryGetValue(c.BoundPlayerId, out PlayerRecord? boundRec))
                    {
                        match = string.Equals(boundRec.PlayerName, clean, StringComparison.OrdinalIgnoreCase) ||
                                (!string.IsNullOrWhiteSpace(boundRec.DiscordAlias) && string.Equals(boundRec.DiscordAlias, clean, StringComparison.OrdinalIgnoreCase)) ||
                                (!string.IsNullOrWhiteSpace(boundRec.DiscordUserId) && string.Equals(boundRec.DiscordUserId, clean, StringComparison.Ordinal));
                    }

                    if (match)
                    {
                        state.AuthorizedClients.Remove(kvp.Key);
                        removedClients++;
                        if (c.BoundPlayerId != 0 && !affectedPlayerIds.Contains(c.BoundPlayerId))
                            affectedPlayerIds.Add(c.BoundPlayerId);

                        foreach (PlayerRecord p in state.Players.Values.Where(p => string.Equals(p.OwnerToken, kvp.Key, StringComparison.OrdinalIgnoreCase)))
                        {
                            PlayerAuthLogic.ResetClaim(p);
                            if (!affectedPlayerIds.Contains(p.UniqueMultiplayerID))
                                affectedPlayerIds.Add(p.UniqueMultiplayerID);
                        }
                    }
                }
            }

            foreach (PlayerRecord p in state.Players.Values)
            {
                bool matchesPlayer =
                    (parsedId && p.UniqueMultiplayerID == targetPlayerId) ||
                    string.Equals(p.PlayerName, clean, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrWhiteSpace(p.DiscordAlias) && string.Equals(p.DiscordAlias, clean, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(p.DiscordUserId) && string.Equals(p.DiscordUserId, clean, StringComparison.Ordinal)) ||
                    (!string.IsNullOrWhiteSpace(p.OwnerToken) && revokedFingerprints.Contains(p.OwnerToken.Trim()));

                if (!string.IsNullOrWhiteSpace(p.OwnerToken) && matchesPlayer)
                {
                    if (state.AuthorizedClients != null && state.AuthorizedClients.Remove(p.OwnerToken.Trim()))
                        removedClients++;
                    PlayerAuthLogic.ResetClaim(p);
                    if (!affectedPlayerIds.Contains(p.UniqueMultiplayerID))
                        affectedPlayerIds.Add(p.UniqueMultiplayerID);
                }
            }

            if (removedClients == 0 && affectedPlayerIds.Count == 0)
            {
                summary = $"No se encontró ningún dispositivo emparejado para '{clean}'.";
                return false;
            }

            summary = $"Revocado '{clean}': {removedClients} dispositivo(s) emparejado(s) revocado(s) o desvinculado(s).";
            return true;
        }
    }
}
