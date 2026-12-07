using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pelican4Ever.Core.Config;

namespace Pelican4Ever.Core.Admin
{
    public sealed class PlayerStateSaveIdentityDto
    {
        public string SaveFolderName { get; set; } = string.Empty;
        public string UniqueIdForThisGame { get; set; } = string.Empty;
        public string LoadId { get; set; } = string.Empty;
        public string FarmName { get; set; } = string.Empty;
    }

    public sealed class PlayerStateHealthDto
    {
        public string Status { get; set; } = string.Empty;
        public bool SaveLoaded { get; set; }
        public string LastTickUtc { get; set; } = string.Empty;
        public string ModVersion { get; set; } = string.Empty;
        public string GameVersion { get; set; } = string.Empty;
        public string SmapiVersion { get; set; } = string.Empty;
    }

    public sealed class PlayerStateClockDto
    {
        public string RealTimeUtc { get; set; } = string.Empty;
        public string LocalTime { get; set; } = string.Empty;
        public string TimeZoneId { get; set; } = string.Empty;
        public int GameTimeOfDay { get; set; }
        public int TotalGameDays { get; set; }
        public int Year { get; set; }
        public string Season { get; set; } = string.Empty;
        public int DayOfMonth { get; set; }
        public bool IsNightHold { get; set; }
        public string NextRolloverLocalTime { get; set; } = string.Empty;
        public int SecondsUntilNextRollover { get; set; }
        public int LastRolloverGameDay { get; set; } = -1;
        public string SaveFolderName { get; set; } = string.Empty;
        public bool IsMultiplayerServer { get; set; }
    }

    public sealed class PlayerStateResidentDto
    {
        public long PlayerId { get; set; }
        public string PlayerIdDigest { get; set; } = string.Empty;
        public string SaveId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool IsHost { get; set; }
        public bool IsClaimed { get; set; }
        public bool IsOnline { get; set; }
        public string LocationName { get; set; } = string.Empty;
        public string ResidenceSlotId { get; set; } = string.Empty;
        public string ResidenceDoorId { get; set; } = string.Empty;
        public string ResidenceFarmType { get; set; } = string.Empty;
        public string SleepState { get; set; } = string.Empty;
        public int LastActiveGameDay { get; set; } = -1;
        public int RestedOnGameDay { get; set; } = -1;
        public string LastOutcome { get; set; } = string.Empty;
    }

    public sealed class PlayerStateSnapshotDto
    {
        public string SchemaVersion { get; set; } = PlayerStateSnapshotLogic.CurrentSchemaVersion;
        public string GeneratedAtUtc { get; set; } = string.Empty;
        public string Trigger { get; set; } = string.Empty;
        public PlayerStateSaveIdentityDto Save { get; set; } = new();
        public PlayerStateHealthDto Health { get; set; } = new();
        public PlayerStateClockDto Clock { get; set; } = new();
        public List<PlayerStateResidentDto> Players { get; set; } = new();
        public PelicanBridgeTopologySnapshotDto? BridgeTopology { get; set; }
    }

    /// <summary>
    /// Lógica pura para construir, validar y serializar el fichero de estado de solo lectura sin secretos
    /// generado en disco por Pelican 4Ever (<c>pelican-player-state-v1</c>, SV-981).
    /// </summary>
    public static class PlayerStateSnapshotLogic
    {
        public const string CurrentSchemaVersion = "pelican-player-state-v1";
        public const string DefaultDirectoryName = "Pelican4Ever_State";
        public const string OverrideEnvVarName = "P4E_PLAYER_STATE_PATH";

        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            WriteIndented = true
        };

        private static readonly Regex Hex16Regex = new("^[0-9a-f]{16}$", RegexOptions.Compiled);
        private static readonly Regex Hex64Regex = new("^[0-9a-f]{64}$", RegexOptions.Compiled);
        private static readonly Regex DecimalDigitsRegex = new("^[0-9]+$", RegexOptions.Compiled);

        private static readonly HashSet<string> ForbiddenExactKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "AdminApiToken",
            "OwnerToken",
            "OwnerTokenMasked",
            "Bearer",
            "Token",
            "Secret",
            "Password",
            "PrivateKey",
            "Fingerprint",
            "ShortFingerprint",
            "DeviceKey",
            "Authorization"
        };

        private static readonly string[] ForbiddenKeyFragments =
        {
            "token",
            "secret",
            "password",
            "privatekey",
            "bearer",
            "fingerprint",
            "devicekey",
            "authorization"
        };

        public static string ComputePlayerIdDigest(long playerId)
        {
            string raw = playerId.ToString(CultureInfo.InvariantCulture);
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
            return Convert.ToHexString(hash).ToLowerInvariant()[..16];
        }

        public static string ComputePlayerSaveId(string uniqueIdForThisGame, long playerId)
        {
            if (string.IsNullOrWhiteSpace(uniqueIdForThisGame) || !DecimalDigitsRegex.IsMatch(uniqueIdForThisGame.Trim()))
                throw new ArgumentException("uniqueIdForThisGame debe contener solo dígitos decimales.", nameof(uniqueIdForThisGame));

            string payload = string.Create(CultureInfo.InvariantCulture, $"{uniqueIdForThisGame.Trim()}:{playerId}");
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        public static string ResolveOutputPath(
            string? configuredPath,
            string? envPath,
            string? dataPath,
            string? saveFolderName)
        {
            if (!string.IsNullOrWhiteSpace(configuredPath))
                return ValidateExplicitPath(configuredPath.Trim(), nameof(configuredPath));

            if (!string.IsNullOrWhiteSpace(envPath))
                return ValidateExplicitPath(envPath.Trim(), nameof(envPath));

            if (string.IsNullOrWhiteSpace(dataPath))
                throw new ArgumentException("dataPath es obligatorio cuando no hay ruta explícita configurada.", nameof(dataPath));

            if (string.IsNullOrWhiteSpace(saveFolderName))
                throw new ArgumentException("saveFolderName no puede estar vacío.", nameof(saveFolderName));

            string cleanFolder = saveFolderName.Trim();
            if (cleanFolder.Contains('/')
                || cleanFolder.Contains('\\')
                || cleanFolder.Contains("..", StringComparison.Ordinal)
                || cleanFolder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || cleanFolder is "." or "..")
            {
                throw new ArgumentException($"saveFolderName inválido para construir ruta segura: '{saveFolderName}'.", nameof(saveFolderName));
            }

            return Path.Combine(dataPath.Trim(), DefaultDirectoryName, $"{cleanFolder}.json");
        }

        public static IReadOnlyList<string> Validate(PlayerStateSnapshotDto? snapshot)
        {
            var errors = new List<string>();
            if (snapshot == null)
            {
                errors.Add("El snapshot no puede ser null.");
                return errors;
            }

            if (!string.Equals(snapshot.SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal))
                errors.Add($"SchemaVersion debe ser '{CurrentSchemaVersion}'.");

            if (string.IsNullOrWhiteSpace(snapshot.GeneratedAtUtc)
                || !DateTimeOffset.TryParse(snapshot.GeneratedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _))
            {
                errors.Add("GeneratedAtUtc debe ser un instante ISO-8601 válido.");
            }

            if (string.IsNullOrWhiteSpace(snapshot.Trigger))
                errors.Add("Trigger no puede estar vacío.");

            if (snapshot.Save == null)
            {
                errors.Add("Save no puede ser null.");
            }
            else
            {
                if (string.IsNullOrWhiteSpace(snapshot.Save.SaveFolderName))
                    errors.Add("Save.SaveFolderName no puede estar vacío.");
                if (string.IsNullOrWhiteSpace(snapshot.Save.UniqueIdForThisGame)
                    || !DecimalDigitsRegex.IsMatch(snapshot.Save.UniqueIdForThisGame))
                {
                    errors.Add("Save.UniqueIdForThisGame debe ser numérico decimal.");
                }
                if (string.IsNullOrWhiteSpace(snapshot.Save.LoadId))
                    errors.Add("Save.LoadId no puede estar vacío.");
            }

            if (snapshot.Health == null || string.IsNullOrWhiteSpace(snapshot.Health.Status))
                errors.Add("Health.Status no puede estar vacío.");

            if (snapshot.Clock == null)
            {
                errors.Add("Clock no puede ser null.");
            }
            else
            {
                if (string.IsNullOrWhiteSpace(snapshot.Clock.SaveFolderName))
                    errors.Add("Clock.SaveFolderName no puede estar vacío.");
                else if (snapshot.Save != null
                    && !string.Equals(snapshot.Clock.SaveFolderName, snapshot.Save.SaveFolderName, StringComparison.Ordinal))
                {
                    errors.Add("Clock.SaveFolderName debe coincidir con Save.SaveFolderName.");
                }

                if (snapshot.Clock.SecondsUntilNextRollover < 0)
                    errors.Add("Clock.SecondsUntilNextRollover no puede ser negativo.");
            }

            if (snapshot.Players == null)
            {
                errors.Add("Players no puede ser null.");
            }
            else
            {
                var seenPlayerIds = new HashSet<long>();
                foreach (PlayerStateResidentDto player in snapshot.Players)
                {
                    if (!seenPlayerIds.Add(player.PlayerId))
                        errors.Add($"PlayerId duplicado en Players: {player.PlayerId}.");

                    if (string.IsNullOrWhiteSpace(player.PlayerIdDigest) || !Hex16Regex.IsMatch(player.PlayerIdDigest))
                        errors.Add($"PlayerIdDigest inválido para jugador {player.PlayerId}.");
                    else if (!string.Equals(player.PlayerIdDigest, ComputePlayerIdDigest(player.PlayerId), StringComparison.Ordinal))
                        errors.Add($"PlayerIdDigest no coincide con PlayerId {player.PlayerId}.");

                    if (string.IsNullOrWhiteSpace(player.SaveId) || !Hex64Regex.IsMatch(player.SaveId))
                    {
                        errors.Add($"SaveId inválido para jugador {player.PlayerId}.");
                    }
                    else if (snapshot.Save != null
                        && DecimalDigitsRegex.IsMatch(snapshot.Save.UniqueIdForThisGame)
                        && !string.Equals(player.SaveId, ComputePlayerSaveId(snapshot.Save.UniqueIdForThisGame, player.PlayerId), StringComparison.Ordinal))
                    {
                        errors.Add($"SaveId no coincide con UniqueIdForThisGame y PlayerId {player.PlayerId}.");
                    }
                }
            }

            if (snapshot.BridgeTopology != null)
            {
                foreach (string topoError in BridgeMapTopologyBuilder.Validate(snapshot.BridgeTopology))
                {
                    errors.Add($"BridgeTopology: {topoError}");
                }
            }

            return errors;
        }

        public static bool ContainsForbiddenSecretKeys(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return false;

            using JsonDocument doc = JsonDocument.Parse(json);
            return InspectElementForSecrets(doc.RootElement);
        }

        public static string SerializeAndVerify(PlayerStateSnapshotDto snapshot)
        {
            IReadOnlyList<string> errors = Validate(snapshot);
            if (errors.Count > 0)
                throw new InvalidOperationException($"Snapshot de estado inválido: {string.Join("; ", errors)}");

            string json = JsonSerializer.Serialize(snapshot, SerializerOptions);
            if (ContainsForbiddenSecretKeys(json))
                throw new InvalidOperationException("El snapshot serializado contiene claves o valores secretos prohibidos.");

            return json;
        }

        private static string ValidateExplicitPath(string candidate, string paramName)
        {
            if (candidate.IndexOf('\0') >= 0)
                throw new ArgumentException("La ruta contiene un carácter nulo.", paramName);

            return candidate;
        }

        private static bool InspectElementForSecrets(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (JsonProperty prop in element.EnumerateObject())
                    {
                        if (IsForbiddenKey(prop.Name) || InspectElementForSecrets(prop.Value))
                            return true;
                    }
                    return false;

                case JsonValueKind.Array:
                    foreach (JsonElement item in element.EnumerateArray())
                    {
                        if (InspectElementForSecrets(item))
                            return true;
                    }
                    return false;

                case JsonValueKind.String:
                    string? raw = element.GetString();
                    if (string.IsNullOrEmpty(raw))
                        return false;
                    return raw.Contains("Bearer ", StringComparison.OrdinalIgnoreCase)
                        || raw.Contains(ServerConfig.DefaultInsecureAdminToken, StringComparison.OrdinalIgnoreCase)
                        || raw.Contains(ServerConfig.ExampleAdminTokenPlaceholder, StringComparison.Ordinal);

                default:
                    return false;
            }
        }

        private static bool IsForbiddenKey(string key)
        {
            if (ForbiddenExactKeys.Contains(key))
                return true;

            string normalized = new string(key.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            for (int i = 0; i < ForbiddenKeyFragments.Length; i++)
            {
                if (normalized.Contains(ForbiddenKeyFragments[i], StringComparison.Ordinal))
                    return true;
            }

            return false;
        }
    }
}
