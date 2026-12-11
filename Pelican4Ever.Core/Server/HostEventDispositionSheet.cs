using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Pelican4Ever.Core.Server
{
    /// <summary>Propietario efectivo del control durante un episodio.</summary>
    public enum HostEventOwner
    {
        Host = 0,
        ExternalMod = 1,
        Relay = 2
    }

    /// <summary>Acción declarada para una coincidencia de la hoja de disposiciones (ADR-0017).</summary>
    public enum HostEventDisposition
    {
        Protect = 0,
        AdvanceDialogue = 1,
        ConfirmNativeNotice = 2,
        ConfirmShipping = 3,
        CancelConfirmation = 4,
        DismissLetter = 5,
        SkipEvent = 6,
        ForceExitEvent = 7,
        AnswerKnownSafeQuestion = 8
    }

    /// <summary>Huella nativa del episodio que se compara con las reglas (sin texto localizado).</summary>
    public sealed class HostEventFingerprint
    {
        public HostEpisodeSource Source { get; init; }
        public string EventType { get; init; } = string.Empty;
        public string EventId { get; init; } = string.Empty;
        public HostNightEventKind NightEvent { get; init; } = HostNightEventKind.None;
        public HostBlockingMenuKind MenuKind { get; init; }
        public string QuestionKey { get; init; } = string.Empty;
        public bool IsQuestion { get; init; }
        public HostEventOwner Owner { get; init; }
        public bool Festival { get; init; }
    }

    /// <summary>Campos opcionales de coincidencia de una regla; todos deben cumplirse.</summary>
    public sealed class HostEventMatch
    {
        public string? Source { get; init; }
        public string? EventType { get; init; }
        public string? EventId { get; init; }
        public string? NightEvent { get; init; }
        public string? MenuKind { get; init; }
        public string? QuestionKey { get; init; }
        public bool? IsQuestion { get; init; }
        public string? Owner { get; init; }
        public bool? Festival { get; init; }

        public bool HasAnyField =>
            Source != null || EventType != null || EventId != null || NightEvent != null
            || MenuKind != null || QuestionKey != null || IsQuestion != null
            || Owner != null || Festival != null;

        public bool Matches(HostEventFingerprint fingerprint)
        {
            if (!MatchesText(Source, fingerprint.Source.ToString())) return false;
            if (!MatchesText(EventType, fingerprint.EventType)) return false;
            if (!MatchesText(EventId, fingerprint.EventId)) return false;
            if (!MatchesText(NightEvent, fingerprint.NightEvent.ToString())) return false;
            if (!MatchesText(MenuKind, fingerprint.MenuKind.ToString())) return false;
            if (!MatchesText(QuestionKey, fingerprint.QuestionKey)) return false;
            if (!MatchesText(Owner, fingerprint.Owner.ToString())) return false;
            if (IsQuestion.HasValue && IsQuestion.Value != fingerprint.IsQuestion) return false;
            if (Festival.HasValue && Festival.Value != fingerprint.Festival) return false;
            return true;
        }

        private static bool MatchesText(string? expected, string actual)
            => expected == null || string.Equals(expected.Trim(), actual, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Regla de la hoja: huella reconocida, acción permitida y conducta al vencer.</summary>
    public sealed class HostEventDispositionRule
    {
        public string Id { get; init; } = string.Empty;
        public HostEventMatch Match { get; init; } = new();
        public string Disposition { get; init; } = nameof(HostEventDisposition.Protect);
        public string Capability { get; init; } = string.Empty;
        public int TimeoutMs { get; init; }
        public string OnTimeout { get; init; } = nameof(HostEventDisposition.Protect);
        public bool AcknowledgeRisk { get; init; }
    }

    /// <summary>Hoja declarativa ya validada.</summary>
    public sealed class HostEventDispositionSheet
    {
        public int FormatVersion { get; init; } = 1;
        public string DefaultDisposition { get; init; } = nameof(HostEventDisposition.Protect);
        public List<HostEventDispositionRule> Rules { get; init; } = new();
        public string SourceLabel { get; init; } = string.Empty;

        public HostEventDispositionRule? Find(HostEventFingerprint fingerprint)
            => Rules.FirstOrDefault(rule => rule.Match != null && rule.Match.Matches(fingerprint));

        /// <summary>
        /// Disposición efectiva para una huella (ADR-0017 §3.4): la de la primera regla que coincide
        /// o, si ninguna coincide, <see cref="DefaultDisposition"/> (nunca destructiva; ante un valor
        /// ilegible o destructivo se cae a <c>Protect</c>).
        /// </summary>
        public HostEventDisposition Resolve(HostEventFingerprint fingerprint, out HostEventDispositionRule? rule)
        {
            rule = Find(fingerprint);
            if (rule != null)
            {
                return HostEventDispositionSheetParser.TryParseDisposition(rule.Disposition, out HostEventDisposition parsed)
                    ? parsed
                    : HostEventDisposition.Protect;
            }

            return HostEventDispositionSheetParser.TryParseDisposition(DefaultDisposition, out HostEventDisposition fallback)
                && !HostEventDispositionSheetParser.IsDestructive(fallback)
                    ? fallback
                    : HostEventDisposition.Protect;
        }

        public static HostEventDispositionSheet CreateDefault()
        {
            return new HostEventDispositionSheet
            {
                FormatVersion = 1,
                DefaultDisposition = nameof(HostEventDisposition.Protect),
                SourceLabel = "default",
                Rules = new List<HostEventDispositionRule>
                {
                    NightRule("vanilla.night.earthquake", HostNightEventKind.Earthquake),
                    NightRule("vanilla.night.meteorite", HostNightEventKind.Meteorite),
                    NightRule("vanilla.night.capsule", HostNightEventKind.StrangeCapsule),
                    NightRule("vanilla.night.windstorm", HostNightEventKind.RaccoonStump),
                    new()
                    {
                        Id = "vanilla.shipping",
                        Match = new HostEventMatch { MenuKind = nameof(HostBlockingMenuKind.ShippingMenu) },
                        Disposition = nameof(HostEventDisposition.ConfirmShipping)
                    },
                    new()
                    {
                        Id = "vanilla.letter",
                        Match = new HostEventMatch { MenuKind = nameof(HostBlockingMenuKind.LetterViewerMenu) },
                        Disposition = nameof(HostEventDisposition.DismissLetter)
                    },
                    new()
                    {
                        Id = "vanilla.confirmation.cancel",
                        Match = new HostEventMatch { MenuKind = nameof(HostBlockingMenuKind.ConfirmationDialog) },
                        Disposition = nameof(HostEventDisposition.CancelConfirmation)
                    },
                    new()
                    {
                        Id = "vanilla.dialogue.pet-adoption",
                        Match = new HostEventMatch
                        {
                            MenuKind = nameof(HostBlockingMenuKind.DialogueBox),
                            QuestionKey = "pet",
                            IsQuestion = true
                        },
                        Disposition = nameof(HostEventDisposition.AnswerKnownSafeQuestion)
                    },
                    new()
                    {
                        Id = "vanilla.dialogue.informative",
                        Match = new HostEventMatch { MenuKind = nameof(HostBlockingMenuKind.DialogueBox), IsQuestion = false },
                        Disposition = nameof(HostEventDisposition.AdvanceDialogue)
                    }
                }
            };
        }

        private static HostEventDispositionRule NightRule(string id, HostNightEventKind kind) => new()
        {
            Id = id,
            Match = new HostEventMatch
            {
                Source = nameof(HostEpisodeSource.FarmEvent),
                EventType = "SoundInTheNightEvent",
                NightEvent = kind.ToString(),
                MenuKind = nameof(HostBlockingMenuKind.DialogueBox)
            },
            Disposition = nameof(HostEventDisposition.ConfirmNativeNotice),
            Capability = nameof(HostAffectedCapability.Rollover)
        };
    }

    /// <summary>Resultado de cargar y validar una hoja.</summary>
    public sealed class HostEventDispositionSheetLoadResult
    {
        public HostEventDispositionSheet? Sheet { get; init; }
        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
        public bool Ok => Sheet != null && Errors.Count == 0;
    }

    /// <summary>Lector y validador de la hoja de disposiciones (ADR-0017).</summary>
    public static class HostEventDispositionSheetParser
    {
        public const int SupportedFormatVersion = 1;

        public static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            WriteIndented = true
        };

        public static string DefaultJson
            => JsonSerializer.Serialize(HostEventDispositionSheet.CreateDefault(), JsonOptions);

        public static HostEventDispositionSheetLoadResult Parse(string json, string sourceLabel)
        {
            if (string.IsNullOrWhiteSpace(json))
                return Error("La hoja está vacía.");

            HostEventDispositionSheet? raw;
            try
            {
                raw = JsonSerializer.Deserialize<HostEventDispositionSheet>(json, JsonOptions);
            }
            catch (JsonException ex)
            {
                return Error($"JSON inválido: {ex.Message}");
            }

            if (raw == null)
                return Error("La hoja no contiene un objeto.");

            var errors = new List<string>();
            if (raw.FormatVersion != SupportedFormatVersion)
                errors.Add($"FormatVersion no soportada: {raw.FormatVersion}. Se admite {SupportedFormatVersion}.");

            if (!TryParseDisposition(raw.DefaultDisposition, out HostEventDisposition defaultDisposition))
                errors.Add($"DefaultDisposition desconocida: '{raw.DefaultDisposition}'.");
            else if (IsDestructive(defaultDisposition))
                errors.Add("DefaultDisposition no puede ser destructiva (ForceExitEvent).");

            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (HostEventDispositionRule rule in raw.Rules ?? new List<HostEventDispositionRule>())
            {
                if (string.IsNullOrWhiteSpace(rule.Id))
                    errors.Add("Una regla no tiene Id.");
                else if (!ids.Add(rule.Id.Trim()))
                    errors.Add($"Id de regla duplicado: '{rule.Id}'.");

                if (rule.Match == null || !rule.Match.HasAnyField)
                    errors.Add($"La regla '{rule.Id}' no tiene ningún campo de Match.");
                else
                {
                    if (!IsKnownEnumName<HostEpisodeSource>(rule.Match.Source))
                        errors.Add($"La regla '{rule.Id}' usa un Source desconocido: '{rule.Match.Source}'.");
                    if (!IsKnownEnumName<HostNightEventKind>(rule.Match.NightEvent))
                        errors.Add($"La regla '{rule.Id}' usa un NightEvent desconocido: '{rule.Match.NightEvent}'.");
                    if (!IsKnownEnumName<HostBlockingMenuKind>(rule.Match.MenuKind))
                        errors.Add($"La regla '{rule.Id}' usa un MenuKind desconocido: '{rule.Match.MenuKind}'.");
                    if (!IsKnownEnumName<HostEventOwner>(rule.Match.Owner))
                        errors.Add($"La regla '{rule.Id}' usa un Owner desconocido: '{rule.Match.Owner}'.");
                }

                if (!TryParseDisposition(rule.Disposition, out HostEventDisposition disposition))
                    errors.Add($"La regla '{rule.Id}' usa una Disposition desconocida: '{rule.Disposition}'.");
                else if (IsDestructive(disposition) && !rule.AcknowledgeRisk)
                    errors.Add($"La regla '{rule.Id}' usa ForceExitEvent sin AcknowledgeRisk.");

                if (!TryParseDisposition(rule.OnTimeout, out HostEventDisposition timeoutDisposition))
                    errors.Add($"La regla '{rule.Id}' usa un OnTimeout desconocido: '{rule.OnTimeout}'.");
                else if (IsDestructive(timeoutDisposition) && !rule.AcknowledgeRisk)
                    errors.Add($"La regla '{rule.Id}' usa ForceExitEvent en OnTimeout sin AcknowledgeRisk.");

                if (rule.TimeoutMs < 0)
                    errors.Add($"La regla '{rule.Id}' tiene TimeoutMs negativo.");
            }

            if (errors.Count > 0)
                return new HostEventDispositionSheetLoadResult { Errors = errors };

            return new HostEventDispositionSheetLoadResult
            {
                Sheet = new HostEventDispositionSheet
                {
                    FormatVersion = raw.FormatVersion,
                    DefaultDisposition = raw.DefaultDisposition,
                    Rules = raw.Rules ?? new List<HostEventDispositionRule>(),
                    SourceLabel = sourceLabel
                }
            };
        }

        public static bool TryParseDisposition(string? raw, out HostEventDisposition disposition)
            => Enum.TryParse(raw?.Trim(), ignoreCase: true, out disposition)
                && Enum.IsDefined(typeof(HostEventDisposition), disposition);

        public static bool IsDestructive(HostEventDisposition disposition)
            => disposition == HostEventDisposition.ForceExitEvent;

        private static bool IsKnownEnumName<T>(string? value) where T : struct, Enum
        {
            if (value == null)
                return true;
            return Enum.TryParse(value.Trim(), ignoreCase: true, out T parsed)
                && Enum.IsDefined(typeof(T), parsed);
        }

        private static HostEventDispositionSheetLoadResult Error(string message)
            => new() { Errors = new[] { message } };
    }
}
