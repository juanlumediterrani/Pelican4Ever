using System;
using System.Collections.Generic;

namespace Pelican4Ever.Core.Server
{
    public enum HostBlockingMenuKind
    {
        None = 0,
        SaveGameMenu = 1,
        DialogueBox = 2,
        ConfirmationDialog = 3,
        NamingMenu = 4,
        LetterViewerMenu = 5,
        Other = 6,
        ShippingMenu = 7
    }

    public enum HostEventGuardActionKind
    {
        None = 0,
        AdvanceDialogue = 1,
        AnswerDialogueQuestion = 2,
        CancelConfirmationDialog = 3,
        ExitActiveMenu = 4,
        SkipCurrentEvent = 5,
        ForceExitCurrentEvent = 6,
        ConfirmShippingMenu = 7
    }

    public sealed record HostEventGuardDecision(HostEventGuardActionKind Action, int ResponseIndex = -1)
    {
        public static readonly HostEventGuardDecision DoNothing = new(HostEventGuardActionKind.None);
    }

    public sealed class HostEventGuardInput
    {
        public bool IsMainPlayer { get; init; }
        public bool IsWorldReady { get; init; }
        public bool IsUnattendedHost { get; init; }
        public bool AutoResolveEnabled { get; init; }
        public bool IsRolloverBusy { get; init; }
        public bool IsFestival { get; init; }
        public bool IsRelayActive { get; init; }
        public bool HasActiveRenderLease { get; init; }
        public bool HasCurrentEvent { get; init; }
        public bool IsEventUp { get; init; }
        public bool IsEventSkippable { get; init; }
        public HostBlockingMenuKind ActiveMenuKind { get; init; }
        public bool CanShippingMenuReceiveInput { get; init; }
        public bool IsDialogueQuestion { get; init; }
        public bool IsDialogueTransitioning { get; init; }
        public int DialogueSafetyTimer { get; init; }
        public IReadOnlyList<string> ResponseKeys { get; init; } = Array.Empty<string>();
        public string? LastQuestionKey { get; init; }
        public bool IsExternalModDialogueOrLetter { get; init; }
        public bool AgentHostEnabled { get; init; }
        public int RenderLeaseVanillaEventTimeoutTicks { get; init; }
        public bool IsAdvancingDay { get; init; }
        public bool HasConnectedPeers { get; init; }
        public bool IsNightEventNotice { get; init; }
        public bool DialogueOwnedByEvent { get; init; }
        /// <summary>Permite una salida forzada del evento (por defecto nunca: perdería efectos y marcas).</summary>
        public bool AllowForceEventExit { get; init; }
        public int StuckTicks { get; init; }
        public int DelayTicks { get; init; }
        public int HardEventTimeoutTicks { get; init; }
    }

    /// <summary>
    /// Política pura para destrabar eventos, cinemáticas y diálogos en un anfitrión desatendido
    /// sin requerir un agente externo (parche 0.5.1).
    /// </summary>
    public static class HostEventGuardLogic
    {
        public const int DefaultRenderLeaseVanillaEventTimeoutTicks = 20 * 60;
        public const string CorazonPelicanDialogueKey = "CorazonPelican.DialogoActivo";
        public const string CorazonPelicanProrrogaMailPrefix = "CorazonPelican.Prorroga.";

        private static readonly string[] PreferredDeclineKeys =
        {
            "no",
            "leave",
            "cancel",
            "decline",
            "exit",
            "close",
            "never",
            "nothing"
        };

        public static bool IsBlockingState(
            bool hasCurrentEvent,
            bool isEventUp,
            HostBlockingMenuKind menuKind,
            bool hasActiveFarmEvent = false)
        {
            if (menuKind == HostBlockingMenuKind.SaveGameMenu)
                return false;

            return hasCurrentEvent
                || isEventUp
                || hasActiveFarmEvent
                || menuKind is HostBlockingMenuKind.DialogueBox
                    or HostBlockingMenuKind.ConfirmationDialog
                    or HostBlockingMenuKind.NamingMenu
                    or HostBlockingMenuKind.LetterViewerMenu
                    or HostBlockingMenuKind.ShippingMenu;
        }

        /// <summary>
        /// Preguntas cuya respuesta por defecto está verificada como segura en un host desatendido.
        /// Solo la adopción de mascota, que se rechaza siempre para no crear mascotas fantasma.
        /// </summary>
        public static bool IsKnownSafeDialogueQuestion(string? lastQuestionKey)
            => string.Equals(lastQuestionKey?.Trim(), "pet", StringComparison.OrdinalIgnoreCase);

        public static int ChooseDialogueResponseIndex(string? lastQuestionKey, IReadOnlyList<string>? responseKeys)
        {
            if (responseKeys == null || responseKeys.Count == 0)
                return -1;

            // Adopción de mascota en el host: rechazar siempre ("No") para no crear mascotas fantasma ni abrir NamingMenu.
            if (IsKnownSafeDialogueQuestion(lastQuestionKey))
            {
                int noIndex = FindMatchingKeyIndex(responseKeys, "no");
                if (noIndex >= 0)
                    return noIndex;
            }

            foreach (string preferred in PreferredDeclineKeys)
            {
                int idx = FindMatchingKeyIndex(responseKeys, preferred);
                if (idx >= 0)
                    return idx;
            }

            return responseKeys.Count - 1;
        }

        public static bool IsExternalControlledMenu(bool hasExternalSpeakerControl, string? mailTitle)
        {
            if (hasExternalSpeakerControl)
                return true;

            return !string.IsNullOrEmpty(mailTitle)
                && mailTitle.StartsWith(CorazonPelicanProrrogaMailPrefix, StringComparison.Ordinal);
        }

        public static HostEventGuardDecision Decide(HostEventGuardInput input)
        {
            if (input == null)
                return HostEventGuardDecision.DoNothing;

            bool isShippingMenu = input.ActiveMenuKind == HostBlockingMenuKind.ShippingMenu;
            bool canConfirmNightEventNotice = CanConfirmNightEventNotice(input);
            if (!input.IsMainPlayer
                || !input.IsWorldReady
                || !input.IsUnattendedHost
                || !input.AutoResolveEnabled
                || (input.IsRolloverBusy && !isShippingMenu && !canConfirmNightEventNotice)
                || input.IsFestival
                || input.IsRelayActive
                || (input.IsExternalModDialogueOrLetter && (input.HasActiveRenderLease || (!input.HasCurrentEvent && !input.IsEventUp)))
                || input.ActiveMenuKind == HostBlockingMenuKind.SaveGameMenu)
            {
                return HostEventGuardDecision.DoNothing;
            }

            bool isVanillaEvent = input.HasCurrentEvent || input.IsEventUp;
            bool allowUnderAgentRenderLease = isVanillaEvent || isShippingMenu;
            if (input.HasActiveRenderLease)
            {
                if (!input.AgentHostEnabled || !allowUnderAgentRenderLease)
                    return HostEventGuardDecision.DoNothing;
            }

            if (!IsBlockingState(input.HasCurrentEvent, input.IsEventUp, input.ActiveMenuKind))
                return HostEventGuardDecision.DoNothing;

            int minDelayTicks = Math.Max(0, input.DelayTicks);
            if (input.HasActiveRenderLease && input.AgentHostEnabled && allowUnderAgentRenderLease)
            {
                int leaseTimeout = input.RenderLeaseVanillaEventTimeoutTicks > 0
                    ? input.RenderLeaseVanillaEventTimeoutTicks
                    : DefaultRenderLeaseVanillaEventTimeoutTicks;
                minDelayTicks = Math.Max(minDelayTicks, leaseTimeout);
            }

            if (input.StuckTicks < minDelayTicks)
                return HostEventGuardDecision.DoNothing;

            if (isShippingMenu)
            {
                return input.CanShippingMenuReceiveInput
                    ? new HostEventGuardDecision(HostEventGuardActionKind.ConfirmShippingMenu)
                    : HostEventGuardDecision.DoNothing;
            }

            if (input.ActiveMenuKind == HostBlockingMenuKind.DialogueBox)
            {
                if (input.IsDialogueTransitioning)
                    return HostEventGuardDecision.DoNothing;

                if (canConfirmNightEventNotice)
                    return new HostEventGuardDecision(HostEventGuardActionKind.AdvanceDialogue);

                if (input.IsDialogueQuestion)
                {
                    if (input.ResponseKeys.Count == 0 || !IsKnownSafeDialogueQuestion(input.LastQuestionKey))
                        return HostEventGuardDecision.DoNothing;

                    int idx = ChooseDialogueResponseIndex(input.LastQuestionKey, input.ResponseKeys);
                    return idx >= 0
                        ? new HostEventGuardDecision(HostEventGuardActionKind.AnswerDialogueQuestion, idx)
                        : HostEventGuardDecision.DoNothing;
                }

                if (input.HasCurrentEvent && input.IsEventSkippable)
                    return new HostEventGuardDecision(HostEventGuardActionKind.SkipCurrentEvent);

                return input.DialogueSafetyTimer <= 0 || input.StuckTicks >= Math.Max(0, input.DelayTicks) + 60
                    ? new HostEventGuardDecision(HostEventGuardActionKind.AdvanceDialogue)
                    : HostEventGuardDecision.DoNothing;
            }

            if (input.ActiveMenuKind == HostBlockingMenuKind.ConfirmationDialog)
                return new HostEventGuardDecision(HostEventGuardActionKind.CancelConfirmationDialog);

            // NamingMenu implica una decisión de nombre (mascota, hijo, animal): no se cierra en automático.
            if (input.ActiveMenuKind == HostBlockingMenuKind.NamingMenu)
                return HostEventGuardDecision.DoNothing;

            if (input.ActiveMenuKind == HostBlockingMenuKind.LetterViewerMenu)
                return new HostEventGuardDecision(HostEventGuardActionKind.ExitActiveMenu);

            if (input.HasCurrentEvent || input.IsEventUp)
            {
                if (input.IsEventSkippable)
                    return new HostEventGuardDecision(HostEventGuardActionKind.SkipCurrentEvent);

                if ((input.AllowForceEventExit || (input.AgentHostEnabled && input.HasActiveRenderLease))
                    && input.StuckTicks >= Math.Max(minDelayTicks, input.HardEventTimeoutTicks))
                    return new HostEventGuardDecision(HostEventGuardActionKind.ForceExitCurrentEvent);
            }

            return HostEventGuardDecision.DoNothing;
        }

        /// <summary>
        /// Decide exclusivamente a partir de una disposición declarada en la hoja (modo
        /// <c>headless</c>, ADR-0017), aplicando antes los invariantes duros.
        /// </summary>
        public static HostEventGuardDecision DecideWithDisposition(
            HostEventGuardInput input,
            HostEventDisposition disposition)
        {
            if (input == null)
                return HostEventGuardDecision.DoNothing;

            if (!input.IsMainPlayer
                || !input.IsWorldReady
                || !input.IsUnattendedHost
                || !input.AutoResolveEnabled)
            {
                return HostEventGuardDecision.DoNothing;
            }

            if (input.IsFestival
                || input.IsRelayActive
                || input.IsExternalModDialogueOrLetter
                || input.ActiveMenuKind == HostBlockingMenuKind.SaveGameMenu
                || input.ActiveMenuKind == HostBlockingMenuKind.NamingMenu)
            {
                return HostEventGuardDecision.DoNothing;
            }

            if (input.HasActiveRenderLease
                && !(input.AgentHostEnabled && (input.HasCurrentEvent || input.IsEventUp)))
            {
                return HostEventGuardDecision.DoNothing;
            }

            if (input.IsDialogueQuestion && !IsKnownSafeDialogueQuestion(input.LastQuestionKey))
                return HostEventGuardDecision.DoNothing;

            // Invariante 7 (ADR-0017 §3.3): un diálogo en transición todavía no admite entrada.
            if (input.ActiveMenuKind == HostBlockingMenuKind.DialogueBox && input.IsDialogueTransitioning)
                return HostEventGuardDecision.DoNothing;

            // Invariante 8: durante AdvancingDay con peers conectados solo se admite confirmar
            // el ShippingMenu, que es la espera nativa normal de un rollover con jugadores.
            if (input.IsAdvancingDay
                && input.HasConnectedPeers
                && disposition != HostEventDisposition.ConfirmShipping)
            {
                return HostEventGuardDecision.DoNothing;
            }

            int minDelayTicks = Math.Max(0, input.DelayTicks);
            if (input.HasActiveRenderLease && input.AgentHostEnabled)
            {
                int leaseTimeout = input.RenderLeaseVanillaEventTimeoutTicks > 0
                    ? input.RenderLeaseVanillaEventTimeoutTicks
                    : DefaultRenderLeaseVanillaEventTimeoutTicks;
                minDelayTicks = Math.Max(minDelayTicks, leaseTimeout);
            }

            if (input.StuckTicks < minDelayTicks)
                return HostEventGuardDecision.DoNothing;

            return disposition switch
            {
                HostEventDisposition.AdvanceDialogue
                    when input.ActiveMenuKind == HostBlockingMenuKind.DialogueBox
                         && !input.IsDialogueQuestion
                         && (input.DialogueSafetyTimer <= 0 || input.StuckTicks >= minDelayTicks + 60)
                    => new HostEventGuardDecision(HostEventGuardActionKind.AdvanceDialogue),

                HostEventDisposition.AnswerKnownSafeQuestion
                    when input.ActiveMenuKind == HostBlockingMenuKind.DialogueBox
                         && input.IsDialogueQuestion
                         && input.ResponseKeys.Count > 0
                         && IsKnownSafeDialogueQuestion(input.LastQuestionKey)
                         && ChooseDialogueResponseIndex(input.LastQuestionKey, input.ResponseKeys) >= 0
                    => new HostEventGuardDecision(
                        HostEventGuardActionKind.AnswerDialogueQuestion,
                        ChooseDialogueResponseIndex(input.LastQuestionKey, input.ResponseKeys)),

                HostEventDisposition.ConfirmNativeNotice
                    when CanConfirmNightEventNotice(input)
                    => new HostEventGuardDecision(HostEventGuardActionKind.AdvanceDialogue),

                HostEventDisposition.ConfirmShipping
                    when input.ActiveMenuKind == HostBlockingMenuKind.ShippingMenu && input.CanShippingMenuReceiveInput
                    => new HostEventGuardDecision(HostEventGuardActionKind.ConfirmShippingMenu),

                HostEventDisposition.CancelConfirmation
                    when input.ActiveMenuKind == HostBlockingMenuKind.ConfirmationDialog
                    => new HostEventGuardDecision(HostEventGuardActionKind.CancelConfirmationDialog),

                HostEventDisposition.DismissLetter
                    when input.ActiveMenuKind == HostBlockingMenuKind.LetterViewerMenu
                    => new HostEventGuardDecision(HostEventGuardActionKind.ExitActiveMenu),

                HostEventDisposition.SkipEvent
                    when (input.HasCurrentEvent || input.IsEventUp) && input.IsEventSkippable
                    => new HostEventGuardDecision(HostEventGuardActionKind.SkipCurrentEvent),

                HostEventDisposition.ForceExitEvent
                    when input.HasCurrentEvent
                    => new HostEventGuardDecision(HostEventGuardActionKind.ForceExitCurrentEvent),

                _ => HostEventGuardDecision.DoNothing
            };
        }

        /// <summary>
        /// Aviso nocturno informativo (terremoto, meteorito, cápsula o vendaval) cacheado en
        /// <c>Game1.farmEvent</c>: solo puede confirmarse por la vía nativa durante
        /// <c>AdvancingDay</c>, sin peers conectados y con el diálogo asociado a la misma
        /// instancia del evento (TASK-2706).
        /// </summary>
        public static bool CanConfirmNightEventNotice(HostEventGuardInput input)
        {
            if (input == null)
                return false;

            return input.IsRolloverBusy
                && input.IsAdvancingDay
                && !input.HasConnectedPeers
                && input.IsNightEventNotice
                && input.DialogueOwnedByEvent
                && input.ActiveMenuKind == HostBlockingMenuKind.DialogueBox
                && !input.IsDialogueQuestion
                && !input.IsDialogueTransitioning;
        }

        private static int FindMatchingKeyIndex(IReadOnlyList<string> responseKeys, string needle)
        {
            for (int i = 0; i < responseKeys.Count; i++)
            {
                string key = responseKeys[i]?.Trim() ?? string.Empty;
                if (string.Equals(key, needle, StringComparison.OrdinalIgnoreCase))
                    return i;
            }

            for (int i = 0; i < responseKeys.Count; i++)
            {
                string key = responseKeys[i]?.Trim() ?? string.Empty;
                if (key.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    return i;
            }

            return -1;
        }
    }
}
