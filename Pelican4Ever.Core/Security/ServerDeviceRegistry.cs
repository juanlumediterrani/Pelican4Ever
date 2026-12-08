using System;
using System.Collections.Generic;
using System.Linq;
using Pelican4Ever.Core.Players;
using Pelican4Ever.Core.World;

namespace Pelican4Ever.Core.Security
{
    /// <summary>
    /// Lógica pura de dominio para el registro de dispositivos autorizados en el host (TASK-1802).
    /// </summary>
    public static class ServerDeviceRegistry
    {
        /// <summary>
        /// Registra o actualiza un dispositivo en la lista blanca del servidor.
        /// Valida la clave pública SPKI y asegura que la huella digital calculada coincida.
        /// </summary>
        public static AuthorizedDevice RegisterOrUpdateDevice(
            ServerWorldState state,
            string publicKeyBase64,
            string alias,
            long boundPlayerId = 0,
            string? ip = null,
            DateTimeOffset? nowUtc = null,
            string? discordUserId = null,
            bool setAsPrimaryOwner = true)
        {
            if (state == null)
                throw new ArgumentNullException(nameof(state));
            if (string.IsNullOrWhiteSpace(publicKeyBase64))
                throw new ArgumentException("La clave pública no puede estar vacía.", nameof(publicKeyBase64));
            if (string.IsNullOrWhiteSpace(alias))
                throw new ArgumentException("El alias no puede estar vacío.", nameof(alias));

            byte[] spki;
            try
            {
                spki = Convert.FromBase64String(publicKeyBase64.Trim());
            }
            catch (FormatException ex)
            {
                throw new ArgumentException("La clave pública no es una cadena Base64 válida.", nameof(publicKeyBase64), ex);
            }

            if (spki.Length == 0)
                throw new ArgumentException("Los bytes de la clave pública están vacíos.", nameof(publicKeyBase64));

            string fingerprint = DeviceSignatureVerifier.ComputeFingerprint(spki);
            if (!DeviceSignatureVerifier.IsValidFingerprint(fingerprint))
                throw new InvalidOperationException("No se pudo calcular una huella digital válida para la clave pública proporcionada.");

            DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
            string cleanAlias = alias.Trim();
            string normIp = ClientPairingLogic.NormalizeIp(ip);

            state.AuthorizedDevices ??= new Dictionary<string, AuthorizedDevice>(StringComparer.OrdinalIgnoreCase);

            string cleanDiscordUserId = string.IsNullOrWhiteSpace(discordUserId) ? string.Empty : discordUserId.Trim();

            if (!state.AuthorizedDevices.TryGetValue(fingerprint, out AuthorizedDevice? device) || device == null)
            {
                device = new AuthorizedDevice
                {
                    Fingerprint = fingerprint,
                    PublicKeyBase64 = Convert.ToBase64String(spki),
                    Alias = cleanAlias,
                    Status = DeviceStatus.Active,
                    BoundPlayerId = boundPlayerId,
                    CreatedAtUtc = now,
                    LastSeenUtc = now,
                    LastSeenIp = normIp,
                    DiscordUserId = cleanDiscordUserId
                };
                state.AuthorizedDevices[fingerprint] = device;
            }
            else
            {
                device.Alias = cleanAlias;
                device.Status = DeviceStatus.Active;
                if (boundPlayerId != 0)
                    device.BoundPlayerId = boundPlayerId;
                device.LastSeenUtc = now;
                if (!string.IsNullOrEmpty(normIp))
                    device.LastSeenIp = normIp;
                if (!string.IsNullOrEmpty(cleanDiscordUserId))
                    device.DiscordUserId = cleanDiscordUserId;
            }

            if (boundPlayerId != 0)
            {
                bool hasPlayerName = state.Players != null
                    && state.Players.TryGetValue(boundPlayerId, out PlayerRecord? existingRec)
                    && !string.IsNullOrWhiteSpace(existingRec?.PlayerName);
                PlayerRecord record = state.GetOrCreatePlayer(boundPlayerId, hasPlayerName ? string.Empty : cleanAlias);
                bool hasActivePrimary = !string.IsNullOrWhiteSpace(record.OwnerToken)
                    && IsDeviceBoundToPlayer(state, record.OwnerToken, boundPlayerId);
                if (setAsPrimaryOwner || !hasActivePrimary)
                    record.OwnerToken = fingerprint;
                if (string.IsNullOrWhiteSpace(record.DiscordAlias))
                    record.DiscordAlias = device.Alias;
                if (string.IsNullOrWhiteSpace(record.DiscordUserId) && !string.IsNullOrWhiteSpace(device.DiscordUserId))
                    record.DiscordUserId = device.DiscordUserId;
            }

            return device;
        }

        /// <summary>
        /// Comprueba si una huella digital corresponde a un dispositivo registrado y con estado activo.
        /// </summary>
        public static bool IsDeviceAuthorized(ServerWorldState state, string? fingerprint, out AuthorizedDevice? device)
        {
            device = null;
            if (state?.AuthorizedDevices == null || string.IsNullOrWhiteSpace(fingerprint))
                return false;

            string cleanFp = fingerprint.Trim();
            if (state.AuthorizedDevices.TryGetValue(cleanFp, out device) && device != null)
            {
                return device.Status == DeviceStatus.Active;
            }

            return false;
        }

        /// <summary>
        /// Revoca un dispositivo registrado, impidiendo futuras conexiones.
        /// </summary>
        public static bool RevokeDevice(ServerWorldState state, string fingerprint, out AuthorizedDevice? revoked)
        {
            revoked = null;
            if (state?.AuthorizedDevices == null || string.IsNullOrWhiteSpace(fingerprint))
                return false;

            string cleanFp = fingerprint.Trim();
            if (state.AuthorizedDevices.TryGetValue(cleanFp, out revoked) && revoked != null)
            {
                revoked.Status = DeviceStatus.Revoked;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Elimina definitivamente el registro de un dispositivo de la lista blanca.
        /// </summary>
        public static bool RemoveDevice(ServerWorldState state, string fingerprint)
        {
            if (state?.AuthorizedDevices == null || string.IsNullOrWhiteSpace(fingerprint))
                return false;

            return state.AuthorizedDevices.Remove(fingerprint.Trim());
        }

        /// <summary>
        /// Devuelve todos los dispositivos activos vinculados al identificador de peón indicado,
        /// ordenados deterministamente por fecha de alta y huella.
        /// </summary>
        public static IReadOnlyList<AuthorizedDevice> GetDevicesByPlayerId(ServerWorldState state, long playerId)
        {
            if (state?.AuthorizedDevices == null || playerId == 0)
                return Array.Empty<AuthorizedDevice>();

            return state.AuthorizedDevices.Values
                .Where(d => d != null && d.Status == DeviceStatus.Active && d.BoundPlayerId == playerId)
                .OrderBy(d => d.CreatedAtUtc)
                .ThenBy(d => d.Fingerprint, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Indica si la huella digital pertenece a un dispositivo activo vinculado al peón indicado.
        /// </summary>
        public static bool IsDeviceBoundToPlayer(ServerWorldState state, string? fingerprint, long playerId)
        {
            if (state?.AuthorizedDevices == null || playerId == 0 || string.IsNullOrWhiteSpace(fingerprint))
                return false;

            string cleanFp = fingerprint.Trim();
            return state.AuthorizedDevices.TryGetValue(cleanFp, out AuthorizedDevice? dev)
                && dev != null
                && dev.Status == DeviceStatus.Active
                && dev.BoundPlayerId == playerId;
        }

        /// <summary>
        /// Busca el dispositivo activo principal vinculado al identificador de peón indicado.
        /// Prioriza el dispositivo referenciado por <see cref="PlayerRecord.OwnerToken"/> si sigue activo;
        /// en su defecto devuelve el más antiguo.
        /// </summary>
        public static AuthorizedDevice? GetDeviceByPlayerId(ServerWorldState state, long playerId)
        {
            if (state?.AuthorizedDevices == null || playerId == 0)
                return null;

            if (state.Players != null
                && state.Players.TryGetValue(playerId, out PlayerRecord? rec)
                && !string.IsNullOrWhiteSpace(rec?.OwnerToken)
                && state.AuthorizedDevices.TryGetValue(rec.OwnerToken.Trim(), out AuthorizedDevice? primary)
                && primary != null
                && primary.Status == DeviceStatus.Active
                && primary.BoundPlayerId == playerId)
            {
                return primary;
            }

            return GetDevicesByPlayerId(state, playerId).FirstOrDefault();
        }

        internal static PlayerRecord? FindTargetPlayer(ServerWorldState state, string cleanTarget)
        {
            if (state.Players == null)
                return null;

            if (long.TryParse(cleanTarget, out long id) && state.Players.TryGetValue(id, out PlayerRecord? byId))
                return byId;

            return state.Players.Values.FirstOrDefault(p =>
                p != null && string.Equals(p.PlayerName, cleanTarget, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Vincula explícitamente un dispositivo (ya autorizado o en observación ECDSA reciente) a un peón existente
        /// sin revocar los demás dispositivos del mismo jugador, respetando <paramref name="maxDevicesPerPlayer"/>.
        /// Hereda la etapa de observación del dispositivo principal del peón si existe.
        /// </summary>
        public static bool LinkDevice(
            ServerWorldState state,
            string deviceIdentifier,
            string targetPlayerIdentifier,
            DateTimeOffset nowUtc,
            int maxDevicesPerPlayer,
            out AuthorizedDevice? linkedDevice,
            out PlayerRecord? targetPlayer,
            out string message,
            IReadOnlyCollection<UnpairedHandshakeObservation>? recentObservations = null)
        {
            linkedDevice = null;
            targetPlayer = null;

            if (state == null)
                throw new ArgumentNullException(nameof(state));
            if (string.IsNullOrWhiteSpace(deviceIdentifier))
            {
                message = "Debes especificar la huella digital o alias del dispositivo.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(targetPlayerIdentifier))
            {
                message = "Debes especificar el nombre o identificador del personaje.";
                return false;
            }
            if (maxDevicesPerPlayer < 1)
                maxDevicesPerPlayer = 1;

            string cleanDevice = deviceIdentifier.Trim();
            string cleanTarget = targetPlayerIdentifier.Trim();

            targetPlayer = FindTargetPlayer(state, cleanTarget);
            if (targetPlayer == null)
            {
                message = $"No se encontró ningún personaje registrado con ID o nombre '{cleanTarget}'.";
                return false;
            }

            state.AuthorizedDevices ??= new Dictionary<string, AuthorizedDevice>(StringComparer.OrdinalIgnoreCase);

            List<AuthorizedDevice> devMatches = state.AuthorizedDevices.Values
                .Where(d => d != null && (
                    string.Equals(d.Fingerprint, cleanDevice, StringComparison.OrdinalIgnoreCase) ||
                    (cleanDevice.Length >= 8 && d.Fingerprint.StartsWith(cleanDevice, StringComparison.OrdinalIgnoreCase)) ||
                    string.Equals(d.Alias, cleanDevice, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            if (devMatches.Count > 1)
            {
                message = $"El identificador '{cleanDevice}' coincide con varios dispositivos registrados; usa al menos 8 caracteres de su huella.";
                return false;
            }

            AuthorizedDevice? existingDev = devMatches.Count == 1 ? devMatches[0] : null;
            string publicKeyBase64;
            string fingerprint;
            string alias;
            string? remoteIp = null;
            string? discordUserId = null;

            if (existingDev != null)
            {
                if (ProbationAndBlacklistLogic.IsBlacklisted(state, existingDev.Fingerprint, existingDev.DiscordUserId, out BlacklistEntry? bl))
                {
                    message = $"El dispositivo está en lista negra ({bl?.Reason ?? "sin motivo"}).";
                    return false;
                }

                if (existingDev.Status == DeviceStatus.Active && existingDev.BoundPlayerId != 0 && existingDev.BoundPlayerId != targetPlayer.UniqueMultiplayerID)
                {
                    message = $"El dispositivo '{existingDev.Alias}' ya está vinculado a otro personaje ({existingDev.BoundPlayerId}); desvincúlalo primero con p4e_device_unlink.";
                    return false;
                }

                if (existingDev.Status == DeviceStatus.Active && existingDev.BoundPlayerId == targetPlayer.UniqueMultiplayerID)
                {
                    linkedDevice = existingDev;
                    message = $"El dispositivo '{existingDev.Alias}' ya está vinculado a '{targetPlayer.PlayerName}' ({targetPlayer.UniqueMultiplayerID}).";
                    return true;
                }

                publicKeyBase64 = existingDev.PublicKeyBase64;
                fingerprint = existingDev.Fingerprint;
                alias = !string.IsNullOrWhiteSpace(existingDev.Alias)
                    ? existingDev.Alias
                    : (!string.IsNullOrWhiteSpace(targetPlayer.DiscordAlias) ? targetPlayer.DiscordAlias : targetPlayer.PlayerName);
                remoteIp = existingDev.LastSeenIp;
                discordUserId = !string.IsNullOrWhiteSpace(existingDev.DiscordUserId)
                    ? existingDev.DiscordUserId
                    : targetPlayer.DiscordUserId;
            }
            else if (recentObservations != null)
            {
                List<UnpairedHandshakeObservation> matches = recentObservations
                    .Where(o =>
                        o != null &&
                        (nowUtc - o.ObservedAtUtc) <= ProbationAndBlacklistLogic.UnpairedObservationTtl &&
                        (string.Equals(o.Fingerprint, cleanDevice, StringComparison.OrdinalIgnoreCase) ||
                         (cleanDevice.Length >= 8 && o.Fingerprint.StartsWith(cleanDevice, StringComparison.OrdinalIgnoreCase))))
                    .GroupBy(o => o.Fingerprint, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.OrderByDescending(x => x.ObservedAtUtc).First())
                    .ToList();

                if (matches.Count > 1)
                {
                    message = $"El prefijo '{cleanDevice}' coincide con varios dispositivos recientes; especifica más caracteres.";
                    return false;
                }

                if (matches.Count != 1)
                {
                    message = $"El dispositivo '{cleanDevice}' no está autorizado ni tiene una observación ECDSA reciente válida (últimos 15 min).";
                    return false;
                }

                UnpairedHandshakeObservation match = matches[0];
                if (ProbationAndBlacklistLogic.IsBlacklisted(state, match.Fingerprint, targetPlayer.DiscordUserId, out BlacklistEntry? bl))
                {
                    message = $"El dispositivo está en lista negra ({bl?.Reason ?? "sin motivo"}).";
                    return false;
                }

                publicKeyBase64 = match.PublicKeyBase64;
                fingerprint = match.Fingerprint;
                alias = !string.IsNullOrWhiteSpace(targetPlayer.DiscordAlias)
                    ? targetPlayer.DiscordAlias
                    : targetPlayer.PlayerName;
                remoteIp = match.RemoteIp;
                discordUserId = targetPlayer.DiscordUserId;
            }
            else
            {
                message = $"El dispositivo '{cleanDevice}' no está autorizado ni tiene una observación ECDSA reciente válida.";
                return false;
            }

            IReadOnlyList<AuthorizedDevice> currentDevices = GetDevicesByPlayerId(state, targetPlayer.UniqueMultiplayerID);
            if (currentDevices.Count >= maxDevicesPerPlayer)
            {
                message = $"El personaje '{targetPlayer.PlayerName}' ({targetPlayer.UniqueMultiplayerID}) ya alcanzó el máximo de {maxDevicesPerPlayer} dispositivo(s) vinculado(s). Desvincula uno con p4e_device_unlink.";
                return false;
            }

            AuthorizedDevice? primaryDevice = GetDeviceByPlayerId(state, targetPlayer.UniqueMultiplayerID);

            linkedDevice = RegisterOrUpdateDevice(
                state,
                publicKeyBase64,
                alias,
                targetPlayer.UniqueMultiplayerID,
                remoteIp,
                nowUtc,
                discordUserId,
                setAsPrimaryOwner: false);

            if (primaryDevice != null && primaryDevice.Fingerprint != linkedDevice.Fingerprint)
            {
                if (linkedDevice.ProbationStage == ProbationStage.None && primaryDevice.ProbationStage != ProbationStage.None)
                    linkedDevice.ProbationStage = primaryDevice.ProbationStage;
                if (!linkedDevice.GraduatedAtUtc.HasValue && primaryDevice.GraduatedAtUtc.HasValue)
                    linkedDevice.GraduatedAtUtc = primaryDevice.GraduatedAtUtc;
                if (string.IsNullOrWhiteSpace(linkedDevice.InvitedBy) && !string.IsNullOrWhiteSpace(primaryDevice.InvitedBy))
                    linkedDevice.InvitedBy = primaryDevice.InvitedBy;
            }

            string shortFp = fingerprint.Length >= 12 ? fingerprint[..12] : fingerprint;
            int totalCount = GetDevicesByPlayerId(state, targetPlayer.UniqueMultiplayerID).Count;
            message = $"Dispositivo '{linkedDevice.Alias}' ({shortFp}...) vinculado a '{targetPlayer.PlayerName}' ({targetPlayer.UniqueMultiplayerID}). Dispositivos activos: {totalCount}/{maxDevicesPerPlayer}.";
            return true;
        }

        /// <summary>
        /// Desvincula un dispositivo de su peón (y opcionalmente lo revoca).
        /// Si era el dispositivo principal (<see cref="PlayerRecord.OwnerToken"/>), promueve al siguiente dispositivo activo del peón.
        /// </summary>
        public static bool UnlinkDevice(
            ServerWorldState state,
            string deviceIdentifier,
            out AuthorizedDevice? unlinkedDevice,
            out long affectedPlayerId,
            out string message,
            bool revokeDevice = true)
        {
            unlinkedDevice = null;
            affectedPlayerId = 0;

            if (state == null)
                throw new ArgumentNullException(nameof(state));
            if (string.IsNullOrWhiteSpace(deviceIdentifier))
            {
                message = "Debes especificar la huella digital (o prefijo de al menos 8 caracteres) del dispositivo a desvincular.";
                return false;
            }

            if (state.AuthorizedDevices == null || state.AuthorizedDevices.Count == 0)
            {
                message = "No hay dispositivos registrados en el servidor.";
                return false;
            }

            string clean = deviceIdentifier.Trim();
            List<AuthorizedDevice> matches = state.AuthorizedDevices.Values
                .Where(d => d != null && (
                    string.Equals(d.Fingerprint, clean, StringComparison.OrdinalIgnoreCase) ||
                    (clean.Length >= 8 && d.Fingerprint.StartsWith(clean, StringComparison.OrdinalIgnoreCase)) ||
                    string.Equals(d.Alias, clean, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            if (matches.Count == 0)
            {
                message = $"No se encontró ningún dispositivo que coincida con '{clean}'.";
                return false;
            }

            if (matches.Count > 1)
            {
                message = $"'{clean}' coincide con {matches.Count} dispositivos; especifica al menos 8 caracteres de su huella.";
                return false;
            }

            AuthorizedDevice target = matches[0];
            unlinkedDevice = target;
            affectedPlayerId = target.BoundPlayerId;
            target.BoundPlayerId = 0;
            if (revokeDevice)
                target.Status = DeviceStatus.Revoked;

            if (affectedPlayerId != 0 && state.Players != null && state.Players.TryGetValue(affectedPlayerId, out PlayerRecord? rec) && rec != null)
            {
                if (!string.IsNullOrWhiteSpace(rec.OwnerToken)
                    && string.Equals(rec.OwnerToken.Trim(), target.Fingerprint, StringComparison.OrdinalIgnoreCase))
                {
                    AuthorizedDevice? nextPrimary = GetDevicesByPlayerId(state, affectedPlayerId).FirstOrDefault();
                    rec.OwnerToken = nextPrimary?.Fingerprint;
                }
            }

            string shortFp = target.Fingerprint.Length >= 12 ? target.Fingerprint[..12] : target.Fingerprint;
            message = $"Dispositivo '{target.Alias}' ({shortFp}...) desvinculado" +
                      (revokeDevice ? " y revocado" : string.Empty) +
                      (affectedPlayerId != 0 ? $" del personaje {affectedPlayerId}." : ".");
            return true;
        }

        /// <summary>
        /// Migra clientes heredados de Schema v1 (AuthorizedClients) hacia AuthorizedDevices si disponen de clave o huella válida.
        /// </summary>
        public static int MigrateLegacyClients(ServerWorldState state, DateTimeOffset nowUtc)
        {
            if (state == null)
                throw new ArgumentNullException(nameof(state));

            state.AuthorizedDevices ??= new System.Collections.Generic.Dictionary<string, AuthorizedDevice>(StringComparer.OrdinalIgnoreCase);
            int migrated = 0;

            if (state.AuthorizedClients != null)
            {
                foreach (var (token, client) in state.AuthorizedClients)
                {
                    if (string.IsNullOrWhiteSpace(token) || client == null)
                        continue;

                    // Si el token ya tiene formato de huella digital válida (64 hex)
                    if (DeviceSignatureVerifier.IsValidFingerprint(token))
                    {
                        if (!state.AuthorizedDevices.ContainsKey(token))
                        {
                            state.AuthorizedDevices[token] = new AuthorizedDevice
                            {
                                Fingerprint = token.ToLowerInvariant(),
                                Alias = client.Alias,
                                Status = DeviceStatus.Active,
                                BoundPlayerId = client.BoundPlayerId,
                                CreatedAtUtc = client.PairedAtUtc != DateTimeOffset.MinValue ? client.PairedAtUtc : nowUtc,
                                LastSeenUtc = nowUtc,
                                LastSeenIp = client.LastSeenIp
                            };
                            migrated++;
                        }
                    }
                }
            }

            return migrated;
        }
    }
}
