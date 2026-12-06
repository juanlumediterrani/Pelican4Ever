using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Pelican4Ever.Core.Players;
using Pelican4Ever.Core.World;

namespace Pelican4Ever.Core.Security
{
    /// <summary>Registro permanente en lista negra; solo el propietario puede revocarlo.</summary>
    public sealed class BlacklistEntry
    {
        public string Fingerprint { get; set; } = string.Empty;
        public string DiscordUserId { get; set; } = string.Empty;
        public string Alias { get; set; } = string.Empty;
        public string LastKnownIp { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
        public string BlacklistedBy { get; set; } = "yuki";
        public DateTimeOffset BlacklistedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    }

    /// <summary>Intento reciente de conexión no autorizada con firma ECDSA válida (en memoria, sin IP pública en Discord).</summary>
    public sealed class UnpairedHandshakeObservation
    {
        public string Fingerprint { get; set; } = string.Empty;
        public string PublicKeyBase64 { get; set; } = string.Empty;
        public string RemoteIp { get; set; } = string.Empty;
        public DateTimeOffset ObservedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    }

    /// <summary>Métricas de comportamiento acumuladas por el host para descartar uso indebido.</summary>
    public sealed class PlayerBehaviorMetrics
    {
        public int VisitorDeniedCount { get; set; }
        public string LastVisitorDeniedSummary { get; set; } = string.Empty;
        public DateTimeOffset LastVisitorDeniedAtUtc { get; set; } = DateTimeOffset.MinValue;
        public int ChatMessageCount { get; set; }
        public int ChatFloodHits { get; set; }
        public int ChatTagInjectionHits { get; set; }
        public int ConnectCount { get; set; }
        public long TotalOnlineSeconds { get; set; }
        public DateTimeOffset LastConnectedUtc { get; set; } = DateTimeOffset.MinValue;
        public int RolloversPassed { get; set; }
        public int RolloversPenalized { get; set; }
    }

    /// <summary>
    /// Reglas puras para admisión autónoma por #pelican-gate con límite de 2 invitados simultáneos en observación inicial (15m)
    /// —que liberan hueco al pasar a vigilancia (2h)— y lista negra irrevocable salvo por el propietario.
    /// </summary>
    public static class ProbationAndBlacklistLogic
    {
        public const int MaxConcurrentAdmissionSlots = 2;
        public const int MaxConcurrentPutreSlots = MaxConcurrentAdmissionSlots;
        public const int MaxRecentUnpairedObservations = 32;
        public static readonly TimeSpan UnpairedObservationTtl = TimeSpan.FromMinutes(15);

        private static readonly Regex DiscordIdPattern = new(@"^\d{15,22}$", RegexOptions.Compiled);
        private static readonly Regex AliasPattern = new(@"^[A-Za-z0-9_.-]{2,32}$", RegexOptions.Compiled);
        private static readonly Regex HexPrefixPattern = new(@"^[0-9a-fA-F]{8,64}$", RegexOptions.Compiled);

        public static bool IsValidDiscordId(string? value) =>
            !string.IsNullOrWhiteSpace(value) && DiscordIdPattern.IsMatch(value.Trim());

        public static bool IsValidAlias(string? value) =>
            !string.IsNullOrWhiteSpace(value) && AliasPattern.IsMatch(value.Trim());

        public static bool IsValidFingerprintPrefix(string? value) =>
            !string.IsNullOrWhiteSpace(value) && HexPrefixPattern.IsMatch(value.Trim());

        public static bool IsAutonomousGateInvite(string? invitedBy) =>
            !string.IsNullOrWhiteSpace(invitedBy) &&
            (string.Equals(invitedBy.Trim(), "yuki", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(invitedBy.Trim(), "putre", StringComparison.OrdinalIgnoreCase));

        public static bool IsBlacklisted(
            ServerWorldState state,
            string? fingerprint,
            string? discordUserId,
            out BlacklistEntry? entry)
        {
            entry = null;
            if (state == null)
                return false;

            string cleanFp = (fingerprint ?? string.Empty).Trim();
            string cleanDiscord = (discordUserId ?? string.Empty).Trim();

            if (state.Blacklist != null)
            {
                foreach (BlacklistEntry candidate in state.Blacklist)
                {
                    if (candidate == null)
                        continue;

                    if (!string.IsNullOrEmpty(cleanFp) &&
                        !string.IsNullOrEmpty(candidate.Fingerprint) &&
                        string.Equals(candidate.Fingerprint, cleanFp, StringComparison.OrdinalIgnoreCase))
                    {
                        entry = candidate;
                        return true;
                    }

                    if (!string.IsNullOrEmpty(cleanDiscord) &&
                        !string.IsNullOrEmpty(candidate.DiscordUserId) &&
                        string.Equals(candidate.DiscordUserId, cleanDiscord, StringComparison.Ordinal))
                    {
                        entry = candidate;
                        return true;
                    }
                }
            }

            if (!string.IsNullOrEmpty(cleanFp) &&
                state.AuthorizedDevices != null &&
                state.AuthorizedDevices.TryGetValue(cleanFp, out AuthorizedDevice? dev) &&
                dev != null &&
                dev.Status == DeviceStatus.Blacklisted)
            {
                entry = new BlacklistEntry
                {
                    Fingerprint = dev.Fingerprint,
                    DiscordUserId = dev.DiscordUserId,
                    Alias = dev.Alias,
                    LastKnownIp = dev.LastSeenIp,
                    Reason = "Dispositivo marcado como Blacklisted",
                    BlacklistedBy = string.IsNullOrWhiteSpace(dev.InvitedBy) ? "owner" : dev.InvitedBy
                };
                return true;
            }

            return false;
        }

        /// <summary>
        /// Cuenta los huecos de admisión ocupados por invitados autónomos en observación inicial (15m).
        /// Quienes avanzan a vigilancia (2h), se gradúan o entran en lista negra liberan su hueco.
        /// </summary>
        public static int CountActiveAdmissionSlots(ServerWorldState state)
        {
            if (state?.AuthorizedDevices == null)
                return 0;

            return state.AuthorizedDevices.Values.Count(d =>
                d != null &&
                IsAutonomousGateInvite(d.InvitedBy) &&
                d.Status == DeviceStatus.Active &&
                d.ProbationStage == ProbationStage.Observing);
        }

        /// <summary>Alias de compatibilidad para <see cref="CountActiveAdmissionSlots"/>.</summary>
        public static int CountPutreActiveSlots(ServerWorldState state, DateTimeOffset _ = default) =>
            CountActiveAdmissionSlots(state);

        public static bool AdmitObservedDevice(
            ServerWorldState state,
            string discordUserId,
            string alias,
            string fingerprintPrefix,
            IReadOnlyCollection<UnpairedHandshakeObservation> observations,
            DateTimeOffset nowUtc,
            out AuthorizedDevice? device,
            out string message)
        {
            device = null;
            if (state == null)
                throw new ArgumentNullException(nameof(state));

            string cleanDiscord = (discordUserId ?? string.Empty).Trim();
            string cleanAlias = (alias ?? string.Empty).Trim();
            string cleanFp = (fingerprintPrefix ?? string.Empty).Trim().ToLowerInvariant();

            if (!IsValidDiscordId(cleanDiscord))
            {
                message = "El identificador de Discord no es válido.";
                return false;
            }

            if (!IsValidAlias(cleanAlias))
            {
                message = "El alias debe tener entre 2 y 32 caracteres [A-Za-z0-9_.-].";
                return false;
            }

            if (!IsValidFingerprintPrefix(cleanFp))
            {
                message = "La huella debe tener al menos 8 caracteres hexadecimales (ej. 12 caracteres).";
                return false;
            }

            if (IsBlacklisted(state, null, cleanDiscord, out BlacklistEntry? blDiscord))
            {
                message = $"Usuario de Discord en lista negra ({blDiscord?.Reason ?? "sin motivo"}). Solo el propietario puede retirarla.";
                return false;
            }

            AuthorizedDevice? existingForDiscord = state.AuthorizedDevices?.Values.FirstOrDefault(d =>
                d != null &&
                d.Status == DeviceStatus.Active &&
                string.Equals(d.DiscordUserId, cleanDiscord, StringComparison.Ordinal));
            if (existingForDiscord != null)
            {
                message = $"Este usuario de Discord ya tiene el dispositivo '{existingForDiscord.Alias}' autorizado.";
                return false;
            }

            // Buscar en observaciones recientes en memoria (con clave ECDSA verificada)
            List<UnpairedHandshakeObservation> matches = (observations ?? Array.Empty<UnpairedHandshakeObservation>())
                .Where(o =>
                    o != null &&
                    (nowUtc - o.ObservedAtUtc) <= UnpairedObservationTtl &&
                    o.Fingerprint.StartsWith(cleanFp, StringComparison.OrdinalIgnoreCase))
                .GroupBy(o => o.Fingerprint, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(x => x.ObservedAtUtc).First())
                .ToList();

            if (matches.Count == 0)
            {
                message = $"No se ha visto ninguna conexión reciente verificada con huella '{cleanFp}'. Conéctate primero una vez al servidor.";
                return false;
            }

            if (matches.Count > 1)
            {
                message = $"El prefijo '{cleanFp}' coincide con varios dispositivos; introduce más caracteres de la huella.";
                return false;
            }

            UnpairedHandshakeObservation match = matches[0];
            if (IsBlacklisted(state, match.Fingerprint, cleanDiscord, out BlacklistEntry? blFp))
            {
                message = $"Dispositivo en lista negra ({blFp?.Reason ?? "sin motivo"}). Solo el propietario puede retirarla.";
                return false;
            }

            if (state.AuthorizedDevices != null &&
                state.AuthorizedDevices.TryGetValue(match.Fingerprint, out AuthorizedDevice? existing) &&
                existing != null &&
                existing.Status == DeviceStatus.Active)
            {
                message = $"El dispositivo '{existing.Alias}' ya estaba autorizado.";
                return false;
            }

            int usedSlots = CountActiveAdmissionSlots(state);
            if (usedSlots >= MaxConcurrentAdmissionSlots)
            {
                message = $"Cupo lleno ({usedSlots}/{MaxConcurrentAdmissionSlots} invitados en observación inicial de 15m).";
                return false;
            }

            device = ServerDeviceRegistry.RegisterOrUpdateDevice(
                state,
                match.PublicKeyBase64,
                cleanAlias,
                boundPlayerId: 0,
                ip: match.RemoteIp,
                nowUtc: nowUtc,
                discordUserId: cleanDiscord);

            device.InvitedBy = "yuki";
            device.DiscordUserId = cleanDiscord;
            device.ProbationStage = ProbationStage.Observing;
            device.GraduatedAtUtc = null;

            message = $"Dispositivo '{device.Alias}' ({device.Fingerprint[..12]}...) admitido en observación inicial (15m) ({usedSlots + 1}/{MaxConcurrentAdmissionSlots} huecos).";
            return true;
        }

        public static bool AdvanceToWatching(
            ServerWorldState state,
            string target,
            DateTimeOffset nowUtc,
            out AuthorizedDevice? device,
            out string message)
        {
            device = null;
            if (state == null || string.IsNullOrWhiteSpace(target))
            {
                message = "Debes indicar huella, alias o Discord ID.";
                return false;
            }

            device = FindAuthorizedDevice(state, target.Trim());
            if (device == null)
            {
                message = $"No se encontró ningún dispositivo activo para '{target}'.";
                return false;
            }

            if (device.Status == DeviceStatus.Blacklisted || device.ProbationStage == ProbationStage.Blacklisted)
            {
                message = $"El dispositivo '{device.Alias}' está en lista negra y no puede pasar a vigilancia.";
                return false;
            }

            if (device.Status != DeviceStatus.Active)
            {
                message = $"El dispositivo '{device.Alias}' no está activo (estado: {device.Status}).";
                return false;
            }

            if (device.ProbationStage == ProbationStage.Graduated)
            {
                message = $"El dispositivo '{device.Alias}' ya está graduado.";
                return false;
            }

            if (device.ProbationStage == ProbationStage.Watching)
            {
                message = $"El dispositivo '{device.Alias}' ya se encontraba en fase de vigilancia (2h); hueco de admisión libre.";
                return true;
            }

            if (device.ProbationStage != ProbationStage.Observing)
            {
                message = $"El dispositivo '{device.Alias}' no está en observación inicial (etapa: {device.ProbationStage}).";
                return false;
            }

            device.ProbationStage = ProbationStage.Watching;
            message = $"Dispositivo '{device.Alias}' ({device.Fingerprint[..Math.Min(12, device.Fingerprint.Length)]}...) pasó a vigilancia de 2h; hueco de admisión liberado.";
            return true;
        }

        public static bool GraduateDevice(
            ServerWorldState state,
            string target,
            DateTimeOffset nowUtc,
            out AuthorizedDevice? device,
            out string message)
        {
            device = null;
            if (state == null || string.IsNullOrWhiteSpace(target))
            {
                message = "Debes indicar huella, alias o Discord ID.";
                return false;
            }

            device = FindAuthorizedDevice(state, target.Trim());
            if (device == null)
            {
                message = $"No se encontró ningún dispositivo activo para '{target}'.";
                return false;
            }

            if (device.Status == DeviceStatus.Blacklisted || device.ProbationStage == ProbationStage.Blacklisted)
            {
                message = $"El dispositivo '{device.Alias}' está en lista negra y no puede graduarse.";
                return false;
            }

            device.ProbationStage = ProbationStage.Graduated;
            device.GraduatedAtUtc = nowUtc;
            message = $"Dispositivo '{device.Alias}' graduado; supera la observación y vigilancia.";
            return true;
        }

        public static bool AddToBlacklist(
            ServerWorldState state,
            string target,
            string reason,
            string blacklistedBy,
            DateTimeOffset nowUtc,
            out BlacklistEntry? entry,
            out List<long> affectedPlayerIds,
            out string message)
        {
            entry = null;
            affectedPlayerIds = new List<long>();
            if (state == null || string.IsNullOrWhiteSpace(target))
            {
                message = "Debes especificar huella, alias, Discord ID o ID de jugador.";
                return false;
            }

            string clean = target.Trim();
            string cleanReason = string.IsNullOrWhiteSpace(reason) ? "Uso indebido detectado" : reason.Trim();
            string cleanActor = string.IsNullOrWhiteSpace(blacklistedBy) ? "yuki" : blacklistedBy.Trim();

            state.Blacklist ??= new List<BlacklistEntry>();
            AuthorizedDevice? device = FindAuthorizedDevice(state, clean);

            string fp = device?.Fingerprint ?? string.Empty;
            string discordId = device?.DiscordUserId ?? (IsValidDiscordId(clean) ? clean : string.Empty);
            string alias = device?.Alias ?? clean;
            string ip = device?.LastSeenIp ?? string.Empty;

            if (string.IsNullOrEmpty(fp) && DeviceSignatureVerifier.IsValidFingerprint(clean))
            {
                fp = clean.ToLowerInvariant();
            }

            if (device == null && string.IsNullOrEmpty(fp) && string.IsNullOrEmpty(discordId))
            {
                message = $"No se encontró ningún invitado, dispositivo ni ID válido para '{clean}'.";
                return false;
            }

            if (device != null)
            {
                device.Status = DeviceStatus.Blacklisted;
                device.ProbationStage = ProbationStage.Blacklisted;
                if (device.BoundPlayerId != 0 && !affectedPlayerIds.Contains(device.BoundPlayerId))
                    affectedPlayerIds.Add(device.BoundPlayerId);
            }

            if (!string.IsNullOrEmpty(fp) && state.Players != null)
            {
                foreach (PlayerRecord p in state.Players.Values.Where(p =>
                    string.Equals(p.OwnerToken, fp, StringComparison.OrdinalIgnoreCase)))
                {
                    PlayerAuthLogic.ResetClaim(p);
                    if (!affectedPlayerIds.Contains(p.UniqueMultiplayerID))
                        affectedPlayerIds.Add(p.UniqueMultiplayerID);
                }
            }

            if (state.AuthorizedClients != null && !string.IsNullOrEmpty(fp))
            {
                state.AuthorizedClients.Remove(fp);
            }

            BlacklistEntry? existing = state.Blacklist.FirstOrDefault(b =>
                b != null && (
                    (!string.IsNullOrEmpty(fp) && string.Equals(b.Fingerprint, fp, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(discordId) && string.Equals(b.DiscordUserId, discordId, StringComparison.Ordinal))));

            if (existing != null)
            {
                if (string.IsNullOrEmpty(existing.Fingerprint) && !string.IsNullOrEmpty(fp)) existing.Fingerprint = fp;
                if (string.IsNullOrEmpty(existing.DiscordUserId) && !string.IsNullOrEmpty(discordId)) existing.DiscordUserId = discordId;
                existing.Reason = cleanReason;
                existing.BlacklistedBy = cleanActor;
                existing.BlacklistedAtUtc = nowUtc;
                entry = existing;
            }
            else
            {
                entry = new BlacklistEntry
                {
                    Fingerprint = fp,
                    DiscordUserId = discordId,
                    Alias = alias,
                    LastKnownIp = ip,
                    Reason = cleanReason,
                    BlacklistedBy = cleanActor,
                    BlacklistedAtUtc = nowUtc
                };
                state.Blacklist.Add(entry);
            }

            string fpDisplay = string.IsNullOrEmpty(fp) ? "-" : (fp.Length >= 12 ? fp[..12] : fp);
            message = $"'{alias}' (huella: {fpDisplay}, discord: {(string.IsNullOrEmpty(discordId) ? "-" : discordId)}) añadido a la LISTA NEGRA: {cleanReason}.";
            return true;
        }

        public static bool RemoveFromBlacklist(
            ServerWorldState state,
            string target,
            out BlacklistEntry? removed,
            out string message)
        {
            removed = null;
            if (state?.Blacklist == null || string.IsNullOrWhiteSpace(target))
            {
                message = "No se encontró ninguna entrada coincidente en la lista negra.";
                return false;
            }

            string clean = target.Trim();
            BlacklistEntry? match = state.Blacklist.FirstOrDefault(b =>
                b != null && (
                    string.Equals(b.DiscordUserId, clean, StringComparison.Ordinal) ||
                    string.Equals(b.Alias, clean, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(b.Fingerprint) && (
                        string.Equals(b.Fingerprint, clean, StringComparison.OrdinalIgnoreCase) ||
                        (clean.Length >= 8 && b.Fingerprint.StartsWith(clean, StringComparison.OrdinalIgnoreCase))))));

            if (match == null)
            {
                message = $"No existe '{clean}' en la lista negra.";
                return false;
            }

            state.Blacklist.RemoveAll(b =>
                b != null && (
                    (!string.IsNullOrEmpty(match.Fingerprint) && string.Equals(b.Fingerprint, match.Fingerprint, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(match.DiscordUserId) && string.Equals(b.DiscordUserId, match.DiscordUserId, StringComparison.Ordinal))));

            if (state.AuthorizedDevices != null && !string.IsNullOrEmpty(match.Fingerprint) &&
                state.AuthorizedDevices.TryGetValue(match.Fingerprint, out AuthorizedDevice? dev) &&
                dev != null && dev.Status == DeviceStatus.Blacklisted)
            {
                dev.Status = DeviceStatus.Revoked;
                dev.ProbationStage = ProbationStage.None;
            }

            removed = match;
            message = $"'{match.Alias}' retirado de la lista negra por el propietario.";
            return true;
        }

        private static readonly Regex SuspiciousChatTagRegex = new(
            @"\[(/?color\b|font\b|img\b|#[0-9a-fA-F]{3,8})|</?color\b|@(?:everyone|here)\b|^\s*\[(?:sistema|system|admin|servidor|server|discord)\]",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// Detecta intentos de inyección de etiquetas de formato o suplantación en mensajes de chat del juego.
        /// Permite emojis numéricos vanilla de Stardew (p. ej. <c>[12]</c>).
        /// </summary>
        public static bool IsSuspiciousChatTagInjection(string? message)
        {
            if (string.IsNullOrEmpty(message))
                return false;

            foreach (char ch in message)
            {
                if (char.IsControl(ch) && ch != '\t' && ch != '\r' && ch != '\n')
                    return true;
            }

            return SuspiciousChatTagRegex.IsMatch(message);
        }

        private static AuthorizedDevice? FindAuthorizedDevice(ServerWorldState state, string clean)
        {
            if (state?.AuthorizedDevices == null)
                return null;

            if (state.AuthorizedDevices.TryGetValue(clean, out AuthorizedDevice? exact))
                return exact;

            bool parsedId = long.TryParse(clean, out long playerId);
            return state.AuthorizedDevices.Values.FirstOrDefault(d =>
                d != null && (
                    string.Equals(d.DiscordUserId, clean, StringComparison.Ordinal) ||
                    string.Equals(d.Alias, clean, StringComparison.OrdinalIgnoreCase) ||
                    (parsedId && d.BoundPlayerId == playerId) ||
                    (clean.Length >= 8 && d.Fingerprint.StartsWith(clean, StringComparison.OrdinalIgnoreCase))));
        }
    }
}
