using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using Netcode;
using Pelican4Ever.Core.Admin;
using Pelican4Ever.Core.Server;
using Pelican4Ever.Core.World;
using Pelican4Ever.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Events;
using StardewValley.Menus;

namespace Pelican4Ever.Modules
{
    /// <summary>
    /// Guardia de eventos del anfitrión (ADR-0017). Sigue la identidad y el progreso del episodio
    /// (incluido el evento de granja cacheado en <c>Game1.farmEvent</c>) con reloj monotónico y
    /// aplica la política del modo efectivo: <c>human</c> no actúa, <c>agent</c> usa acciones
    /// nativas acotadas y <c>headless</c> obedece la hoja declarativa de disposiciones.
    /// </summary>
    public sealed class HeadlessEventGuardModule : IModule
    {
        private const int ActionCooldownTicks = 30;
        private const int HardEventTimeoutSeconds = 20;

        private static readonly Stopwatch MonotonicClock = Stopwatch.StartNew();
        private static readonly FieldInfo? NightBehaviorField = AccessTools.Field(typeof(SoundInTheNightEvent), "behavior");
        private static readonly FieldInfo? NightShowedMessageField = AccessTools.Field(typeof(SoundInTheNightEvent), "showedMessage");
        private static readonly FieldInfo? NightFinishedField = AccessTools.Field(typeof(SoundInTheNightEvent), "finished");
        private static readonly FieldInfo? NightTimerField = AccessTools.Field(typeof(SoundInTheNightEvent), "timer");
        private static readonly FieldInfo? NightTimeUntilTextField = AccessTools.Field(typeof(SoundInTheNightEvent), "timeUntilText");

        private static volatile bool blockingEventSnapshot;
        private static volatile string? activeMenuNameSnapshot;
        private static volatile HostEpisodeDiagnostic? episodeSnapshot;
        private static volatile string hostModeSnapshot = HostModeResolver.Human;
        private static volatile string dispositionSnapshot = nameof(HostEventDisposition.Protect);
        private static volatile string ruleIdSnapshot = string.Empty;
        private static volatile string sheetSourceSnapshot = "None";
        private static volatile string sheetErrorSnapshot = string.Empty;
        private static volatile int timeoutMsSnapshot;

        private readonly HostEpisodeTracker episodeTracker = new();
        private readonly Dictionary<string, RuntimeSheetEntry> runtimeEntries = new(StringComparer.Ordinal);

        private ModContext? context;
        private HostEventDispositionSheet? dispositionSheet;
        private bool sheetReloadPending;
        private HostMode hostMode = HostMode.Human;
        private string runtimeSheetPath = string.Empty;
        private string lastRuntimeStatusKey = string.Empty;
        private bool hostModeConflictLogged;
        private int stuckTicks;
        private int cooldownTicks;
        private bool escalationLogged;

        public string Name => "HeadlessEventGuard";

        public ModuleSide Side => ModuleSide.Host;

        /// <summary>Instantánea sin bloqueo de hilo de evento/menú activo para <c>GET /api/v1/host/health</c> (TASK-2701).</summary>
        public static (bool BlockingEventActive, string? ActiveMenuName) GetBlockingStateSnapshot()
            => (blockingEventSnapshot, activeMenuNameSnapshot);

        /// <summary>Diagnóstico sin bloqueo de hilo del episodio bloqueante para <c>GET /api/v1/host/health</c> (TASK-2705).</summary>
        public static HostEpisodeDiagnostic? GetEpisodeSnapshot() => episodeSnapshot;

        /// <summary>Modo, disposición y origen de la hoja publicados en <c>GET /api/v1/host/health</c> (ADR-0017).</summary>
        public static (string HostMode, string Disposition, string RuleId, string SheetSource, string SheetError, int TimeoutMs) GetPolicySnapshot()
            => (hostModeSnapshot, dispositionSnapshot, ruleIdSnapshot, sheetSourceSnapshot, sheetErrorSnapshot, timeoutMsSnapshot);

        public void Register(ModContext ctx)
        {
            context = ctx;
            ctx.Helper.Events.GameLoop.UpdateTicked += OnUpdateTicked;
            ctx.Helper.Events.GameLoop.ReturnedToTitle += (_, _) => ResetState();
            ctx.Helper.Events.GameLoop.SaveLoaded += (_, _) =>
            {
                ResetState();
                ReloadHostMode();
                ReloadDispositionSheet();
            };
            ctx.Helper.Events.GameLoop.DayStarted += (_, _) =>
            {
                // ADR-0017 §3.1: la hoja nunca cambia a mitad de un episodio; si hay uno
                // abierto, la recarga se aplaza hasta que el host se recupere.
                if (episodeSnapshot != null)
                {
                    sheetReloadPending = true;
                    return;
                }

                ReloadHostMode();
                ReloadDispositionSheet();
            };

            ReloadHostMode();
            ReloadDispositionSheet();
        }

        private void ResetState()
        {
            stuckTicks = 0;
            cooldownTicks = 0;
            escalationLogged = false;
            blockingEventSnapshot = false;
            activeMenuNameSnapshot = null;
            episodeSnapshot = null;
            sheetReloadPending = false;
            episodeTracker.Reset();
        }

        private void ReloadHostMode()
        {
            if (context == null)
                return;

            hostMode = HostModeResolver.Resolve(
                context.Config.HostMode,
                !string.IsNullOrEmpty(context.Config.AutoHostSaveName),
                context.Config.AgentHost);
            hostModeSnapshot = hostMode.ToString();

            if (!hostModeConflictLogged
                && ((hostMode == HostMode.Agent && !context.Config.AgentHost)
                    || (hostMode == HostMode.Headless && context.Config.AgentHost)))
            {
                hostModeConflictLogged = true;
                context.Monitor.Log(
                    $"[HeadlessEventGuard] HostMode='{HostModeResolver.Describe(hostMode)}' contradice AgentHost={context.Config.AgentHost}; manda HostMode.",
                    LogLevel.Warn);
            }
        }

        private void ReloadDispositionSheet()
        {
            if (context == null)
                return;

            runtimeSheetPath = HostEventSheetPaths.ResolveRuntimeSheet(
                context.Config.EventDispositionRuntimePath,
                context.Helper.DirectoryPath,
                Constants.DataPath);

            if (hostMode != HostMode.Headless)
            {
                dispositionSheet = null;
                sheetSourceSnapshot = "None";
                sheetErrorSnapshot = string.Empty;
                return;
            }

            LoadRuntimeEntries();

            string configuredSetting = context.Config.EventDispositionSheetPath;
            if (string.IsNullOrWhiteSpace(configuredSetting))
            {
                string defaultPath = HostEventSheetPaths.ResolveConfiguredSheet(
                    null,
                    context.Helper.DirectoryPath,
                    Constants.DataPath);
                TryEnsureDefaultSheetFile(defaultPath);
                ApplySheet(HostEventDispositionSheetParser.Parse(HostEventDispositionSheetParser.DefaultJson, "default"), "Default");
                return;
            }

            string configuredPath = HostEventSheetPaths.ResolveConfiguredSheet(
                configuredSetting,
                context.Helper.DirectoryPath,
                Constants.DataPath);
            try
            {
                string json = File.ReadAllText(configuredPath);
                ApplySheet(HostEventDispositionSheetParser.Parse(json, configuredPath), "Configured");
            }
            catch (Exception ex)
            {
                ApplySheet(
                    new HostEventDispositionSheetLoadResult { Errors = new[] { $"No se pudo leer '{configuredPath}': {ex.Message}" } },
                    "Configured");
            }
        }

        private void TryEnsureDefaultSheetFile(string path)
        {
            try
            {
                if (!File.Exists(path))
                    File.WriteAllText(path, HostEventDispositionSheetParser.DefaultJson);
            }
            catch (Exception ex)
            {
                context?.Monitor.Log(
                    $"[HeadlessEventGuard] No se pudo escribir la hoja por defecto en '{path}': {ex.Message}",
                    LogLevel.Trace);
            }
        }

        private void ApplySheet(HostEventDispositionSheetLoadResult result, string source)
        {
            if (result.Ok && result.Sheet != null)
            {
                dispositionSheet = result.Sheet;
                sheetSourceSnapshot = source;
                sheetErrorSnapshot = string.Empty;
                context?.Monitor.Log(
                    $"[HeadlessEventGuard] Hoja de disposiciones '{source}' cargada: {result.Sheet.Rules.Count} reglas.",
                    LogLevel.Info);
                return;
            }

            dispositionSheet = null;
            sheetSourceSnapshot = source;
            sheetErrorSnapshot = string.Join(" | ", result.Errors);
            context?.Monitor.Log(
                $"[HeadlessEventGuard] Hoja de disposiciones inválida ({source}): {sheetErrorSnapshot}. Se protege todo evento.",
                LogLevel.Error);
            AdminApiModule.EventLog.Append(
                HostEventTypes.HostEventSheetInvalid,
                Game1.Date?.TotalDays ?? 0,
                Game1.timeOfDay,
                $"Hoja de disposiciones inválida: {sheetErrorSnapshot}",
                new Dictionary<string, object?> { ["source"] = source });
        }

        private void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
        {
            if (context == null || !Context.IsMainPlayer || !Context.IsWorldReady)
            {
                blockingEventSnapshot = false;
                activeMenuNameSnapshot = null;
                episodeSnapshot = null;
                episodeTracker.Reset();
                stuckTicks = 0;
                cooldownTicks = 0;
                escalationLogged = false;
                return;
            }

            IClickableMenu? menu = Game1.activeClickableMenu;
            HostBlockingMenuKind menuKind = ClassifyMenu(menu);
            bool hasCurrentEvent = Game1.CurrentEvent != null;
            bool isEventUp = Game1.eventUp;
            FarmEvent? farmEvent = Game1.farmEvent;

            blockingEventSnapshot = hasCurrentEvent || isEventUp || farmEvent != null;
            activeMenuNameSnapshot = menu?.GetType().Name;

            bool autoResolve = hostMode != HostMode.Human
                && context.Config.AutoResolveHostEvents
                && !string.IsNullOrEmpty(context.Config.AutoHostSaveName);
            bool blocking = HostEventGuardLogic.IsBlockingState(hasCurrentEvent, isEventUp, menuKind, farmEvent != null);
            bool farmEventFinished = farmEvent is SoundInTheNightEvent && ReadBool(NightFinishedField, farmEvent);
            long nowMs = MonotonicClock.ElapsedMilliseconds;

            if (!blocking || farmEventFinished)
            {
                HandleRecovery(nowMs);
                episodeSnapshot = null;
                if (sheetReloadPending)
                {
                    sheetReloadPending = false;
                    ReloadHostMode();
                    ReloadDispositionSheet();
                }
                stuckTicks = 0;
                cooldownTicks = 0;
                escalationLogged = false;
                dispositionSnapshot = nameof(HostEventDisposition.Protect);
                ruleIdSnapshot = string.Empty;
                timeoutMsSnapshot = 0;
                return;
            }

            TickState state = BuildObservation(menu, menuKind, farmEvent, hasCurrentEvent, isEventUp, nowMs);

            HostEventDispositionRule? rule = null;
            HostEventDisposition disposition = hostMode == HostMode.Headless && dispositionSheet != null
                ? dispositionSheet.Resolve(state.Fingerprint, out rule)
                : HostEventDisposition.Protect;

            int baseDelayMs = Math.Max(1, context.Config.HostEventAutoResolveDelaySeconds) * 1000;
            int delayMs = rule != null && rule.TimeoutMs > 0 ? rule.TimeoutMs : baseDelayMs;
            timeoutMsSnapshot = delayMs;

            if (hostMode == HostMode.Headless)
            {
                dispositionSnapshot = disposition.ToString();
                ruleIdSnapshot = rule?.Id ?? string.Empty;
            }
            else
            {
                dispositionSnapshot = nameof(HostEventDisposition.Protect);
                ruleIdSnapshot = string.Empty;
            }

            HostEpisodeDiagnostic diagnostic = episodeTracker.Observe(state.Observation, delayMs);
            episodeSnapshot = diagnostic;

            if (hostMode == HostMode.Headless)
                PublishRuntimeEntry(state.Fingerprint, diagnostic, disposition, rule);

            if (diagnostic.Escalated && !escalationLogged)
            {
                escalationLogged = true;
                context.Monitor.Log(
                    $"[HeadlessEventGuard] Episodio sin acción autorizada ({diagnostic.Source}/{diagnostic.WaitKind}, capacidad={diagnostic.Capability}, espera={diagnostic.ProgressAgeMs} ms): se diagnostica sin actuar.",
                    LogLevel.Warn);
                AdminApiModule.EventLog.Append(
                    HostEventTypes.HostEventDiagnosed,
                    Game1.Date?.TotalDays ?? 0,
                    Game1.timeOfDay,
                    $"Host diagnostica bloqueo sin acción autorizada: {diagnostic.Source}/{diagnostic.WaitKind} ({diagnostic.Capability}).",
                    new Dictionary<string, object?>
                    {
                        ["episode"] = diagnostic.EpisodeKey,
                        ["waitKind"] = diagnostic.WaitKind.ToString(),
                        ["capability"] = diagnostic.Capability.ToString(),
                        ["progressAgeMs"] = diagnostic.ProgressAgeMs,
                        ["nightEvent"] = diagnostic.NightEventKind.ToString(),
                        ["hostMode"] = hostModeSnapshot,
                        ["ruleId"] = ruleIdSnapshot
                    });
            }
            else if (!diagnostic.Escalated)
            {
                escalationLogged = false;
            }

            // El plazo se mide en tiempo monotónico, no en ticks: un host con pocos FPS no
            // prolonga la espera. Se mantiene la escala de Decide (DelayTicks = segundos * 60).
            stuckTicks = (int)Math.Min(int.MaxValue, diagnostic.ProgressAgeMs * 60 / 1000);

            if (!autoResolve)
                return;

            if (cooldownTicks > 0)
            {
                cooldownTicks--;
                return;
            }

            if (!diagnostic.AttemptDue)
                return;

            DialogueBox? dialogueBox = menu as DialogueBox;
            ShippingMenu? shippingMenu = menu as ShippingMenu;
            string[] responseKeys = ExtractResponseKeys(dialogueBox);
            NPC? speaker = dialogueBox?.characterDialogue?.speaker;
            bool hasExternalSpeakerControl = speaker != null
                && (speaker.modData.ContainsKey(NpcShopkeeperLogic.CorazonPelicanControlKey)
                    || speaker.modData.ContainsKey(HostEventGuardLogic.CorazonPelicanDialogueKey));
            string? mailTitle = (menu as LetterViewerMenu)?.mailTitle;
            bool isExternalModDialogueOrLetter = HostEventGuardLogic.IsExternalControlledMenu(hasExternalSpeakerControl, mailTitle);

            int delayTicks = Math.Max(1, delayMs) * 60 / 1000;
            int hardTimeoutTicks = Math.Max(delayTicks, HardEventTimeoutSeconds * 60);

            var input = new HostEventGuardInput
            {
                IsMainPlayer = true,
                IsWorldReady = true,
                IsUnattendedHost = hostMode != HostMode.Human,
                AutoResolveEnabled = context.Config.AutoResolveHostEvents,
                IsRolloverBusy = DailyRolloverModule.IsBusy,
                IsFestival = Game1.isFestival(),
                IsRelayActive = HostEventRelayModule.IsRelayActive,
                HasActiveRenderLease = HeadlessRenderModule.Leases.HasActive(DateTime.UtcNow),
                HasCurrentEvent = hasCurrentEvent,
                IsEventUp = isEventUp,
                IsEventSkippable = Game1.CurrentEvent?.skippable ?? false,
                ActiveMenuKind = menuKind,
                CanShippingMenuReceiveInput = AndroidMenuCompat.ShippingCanReceiveInput(shippingMenu),
                IsDialogueQuestion = dialogueBox?.isQuestion ?? false,
                IsDialogueTransitioning = dialogueBox?.transitioning ?? false,
                DialogueSafetyTimer = dialogueBox?.safetyTimer ?? 0,
                ResponseKeys = responseKeys,
                LastQuestionKey = Game1.currentLocation?.lastQuestionKey,
                IsExternalModDialogueOrLetter = isExternalModDialogueOrLetter,
                AgentHostEnabled = context.Config.AgentHost,
                RenderLeaseVanillaEventTimeoutTicks = HardEventTimeoutSeconds * 60,
                IsAdvancingDay = DailyRolloverModule.IsAdvancingDay,
                HasConnectedPeers = Game1.otherFarmers.Count > 0,
                IsNightEventNotice = state.IsNightEventNotice,
                DialogueOwnedByEvent = state.DialogueOwnedByEvent,
                StuckTicks = stuckTicks,
                DelayTicks = delayTicks,
                HardEventTimeoutTicks = hardTimeoutTicks
            };

            HostEventGuardDecision decision;
            bool usedTimeout = false;
            if (hostMode == HostMode.Headless)
                decision = DecideHeadless(input, rule, disposition, diagnostic, out usedTimeout);
            else
                decision = HostEventGuardLogic.Decide(input);

            if (decision.Action == HostEventGuardActionKind.None)
            {
                episodeTracker.MarkProtected();
                AdminApiModule.EventLog.Append(
                    HostEventTypes.HostEventProtected,
                    Game1.Date?.TotalDays ?? 0,
                    Game1.timeOfDay,
                    $"Host protege la espera sin acción autorizada ({diagnostic.WaitKind}, {diagnostic.Capability}).",
                    new Dictionary<string, object?>
                    {
                        ["episode"] = diagnostic.EpisodeKey,
                        ["waitKind"] = diagnostic.WaitKind.ToString(),
                        ["hostMode"] = hostModeSnapshot,
                        ["ruleId"] = ruleIdSnapshot
                    });
                return;
            }

            if (hostMode == HostMode.Headless)
            {
                string appliedRuleId = rule?.Id ?? "DefaultDisposition";
                AdminApiModule.EventLog.Append(
                    HostEventTypes.HostEventDispositionApplied,
                    Game1.Date?.TotalDays ?? 0,
                    Game1.timeOfDay,
                    $"Hoja aplicó '{appliedRuleId}': {disposition}{(usedTimeout ? " (OnTimeout)" : string.Empty)}.",
                    new Dictionary<string, object?>
                    {
                        ["ruleId"] = rule?.Id ?? string.Empty,
                        ["disposition"] = disposition.ToString(),
                        ["usedTimeout"] = usedTimeout,
                        ["capability"] = rule?.Capability ?? string.Empty
                    });
            }

            if (usedTimeout)
            {
                AdminApiModule.EventLog.Append(
                    HostEventTypes.HostEventTimeout,
                    Game1.Date?.TotalDays ?? 0,
                    Game1.timeOfDay,
                    $"Timeout de la regla '{rule?.Id}': se aplica OnTimeout.",
                    new Dictionary<string, object?>
                    {
                        ["ruleId"] = rule?.Id ?? string.Empty,
                        ["progressAgeMs"] = diagnostic.ProgressAgeMs
                    });
            }

            ExecuteDecision(decision, dialogueBox, responseKeys);
            episodeTracker.MarkAttemptIssued();
            cooldownTicks = ActionCooldownTicks;
        }

        private static HostEventGuardDecision DecideHeadless(
            HostEventGuardInput input,
            HostEventDispositionRule? rule,
            HostEventDisposition disposition,
            HostEpisodeDiagnostic diagnostic,
            out bool usedTimeout)
        {
            usedTimeout = false;
            HostEventGuardDecision decision = HostEventGuardLogic.DecideWithDisposition(input, disposition);
            if (decision.Action != HostEventGuardActionKind.None || rule == null)
                return decision;

            if (HostEventDispositionSheetParser.TryParseDisposition(rule.OnTimeout, out HostEventDisposition onTimeout)
                && onTimeout != HostEventDisposition.Protect
                && diagnostic.ProgressAgeMs >= Math.Max(1, rule.TimeoutMs))
            {
                usedTimeout = true;
                return HostEventGuardLogic.DecideWithDisposition(input, onTimeout);
            }

            return decision;
        }

        private void HandleRecovery(long nowMs)
        {
            HostEpisodeDiagnostic recovery = episodeTracker.Observe(
                new HostEpisodeObservation { Active = false, MonotonicNowMs = nowMs },
                1000);
            if (!recovery.Recovered || context == null)
                return;

            context.Monitor.Log(
                $"[HeadlessEventGuard] Capacidad recuperada ({recovery.Capability}, espera={recovery.WaitKind}, intentos={recovery.Attempts}).",
                LogLevel.Info);
            AdminApiModule.EventLog.Append(
                HostEventTypes.HostEventRecovered,
                Game1.Date?.TotalDays ?? 0,
                Game1.timeOfDay,
                $"Host recuperó la capacidad {recovery.Capability} tras el episodio {recovery.EpisodeKey}.",
                new Dictionary<string, object?>
                {
                    ["capability"] = recovery.Capability.ToString(),
                    ["episode"] = recovery.EpisodeKey,
                    ["attempts"] = recovery.Attempts,
                    ["nightEvent"] = recovery.NightEventKind.ToString(),
                    ["hostMode"] = hostModeSnapshot
                });
        }

        private TickState BuildObservation(
            IClickableMenu? menu,
            HostBlockingMenuKind menuKind,
            FarmEvent? farmEvent,
            bool hasCurrentEvent,
            bool isEventUp,
            long nowMs)
        {
            DialogueBox? dialogueBox = menu as DialogueBox;
            ShippingMenu? shippingMenu = menu as ShippingMenu;
            Event? currentEvent = Game1.CurrentEvent;
            int menuInstanceId = menu == null ? 0 : RuntimeHelpers.GetHashCode(menu);
            int dialogueCharIndex = dialogueBox?.characterIndexInDialogue ?? -1;

            bool isSaving = Game1.game1?.IsSaving == true
                || menu is SaveGameMenu
                || SaveGame.IsProcessing
                || CheckpointModule.IsSaving
                || CheckpointSpikeModule.IsSaving;
            bool isFading = Game1.globalFade || Game1.fadeToBlack;
            bool isRolloverBusy = DailyRolloverModule.IsBusy;
            bool isAdvancingDay = DailyRolloverModule.IsAdvancingDay;
            bool hasConnectedPeers = Game1.otherFarmers.Count > 0;
            bool hasActiveLease = HeadlessRenderModule.Leases.HasActive(DateTime.UtcNow);
            bool agentHost = context!.Config.AgentHost;
            bool isVanillaEvent = hasCurrentEvent || isEventUp || farmEvent != null;
            bool leaseAllowed = hasActiveLease && agentHost
                && (isVanillaEvent || menuKind == HostBlockingMenuKind.ShippingMenu);

            NPC? speaker = dialogueBox?.characterDialogue?.speaker;
            bool hasExternalSpeakerControl = speaker != null
                && (speaker.modData.ContainsKey(NpcShopkeeperLogic.CorazonPelicanControlKey)
                    || speaker.modData.ContainsKey(HostEventGuardLogic.CorazonPelicanDialogueKey));
            string? mailTitle = (menu as LetterViewerMenu)?.mailTitle;
            bool festival = Game1.isFestival();
            bool externalOwner = HostEventGuardLogic.IsExternalControlledMenu(hasExternalSpeakerControl, mailTitle)
                || festival;

            int nightBehavior = -1;
            bool showedMessage = false;
            bool finished = false;
            float timer = 0f;
            float timeUntilText = 0f;
            if (farmEvent is SoundInTheNightEvent night)
            {
                nightBehavior = ReadNightBehavior(night);
                showedMessage = ReadBool(NightShowedMessageField, night);
                finished = ReadBool(NightFinishedField, night);
                timer = ReadFloat(NightTimerField, night);
                timeUntilText = ReadFloat(NightTimeUntilTextField, night);
            }

            bool nightMessagePending = !string.IsNullOrEmpty(Game1.messageAfterPause) || Game1.pauseTime > 0f;
            bool dialogueReady = dialogueBox != null && !dialogueBox.transitioning && dialogueBox.safetyTimer <= 0;
            bool dialogueOwnedByFarmEvent = farmEvent != null && ReferenceEquals(Game1.afterDialogues?.Target, farmEvent);
            bool farmEventWaitingForInput = farmEvent != null
                && !finished
                && showedMessage
                && !nightMessagePending
                && (dialogueOwnedByFarmEvent ? dialogueReady : menu == null);
            bool farmEventPreMessage = farmEvent != null
                && !finished
                && (!showedMessage || nightMessagePending)
                && (timer <= timeUntilText + 1f || nightMessagePending);

            HostNightEventKind nightEventKind = HostNightEventCatalog.Classify(nightBehavior);
            bool isNightEventNotice = farmEvent is SoundInTheNightEvent
                && HostNightEventCatalog.HasMessage(nightEventKind)
                && showedMessage
                && !nightMessagePending
                && dialogueOwnedByFarmEvent
                && dialogueBox != null
                && dialogueReady
                && !dialogueBox.isQuestion;
            bool rolloverAllowsNightNotice = isRolloverBusy
                && isAdvancingDay
                && !hasConnectedPeers
                && isNightEventNotice;

            bool menuWaitingForInput = menuKind switch
            {
                HostBlockingMenuKind.DialogueBox => dialogueReady,
                HostBlockingMenuKind.ConfirmationDialog => true,
                HostBlockingMenuKind.NamingMenu => true,
                HostBlockingMenuKind.LetterViewerMenu => true,
                HostBlockingMenuKind.ShippingMenu => AndroidMenuCompat.ShippingCanReceiveInput(shippingMenu),
                _ => false
            };

            bool currentEventWaitingForInput = currentEvent != null
                && (dialogueReady || (menu == null && !currentEvent.playerControlSequence));

            string phaseKey;
            if (currentEvent != null)
            {
                phaseKey = $"E:{currentEvent.id}:{currentEvent.currentCommand}:{currentEvent.eventCommands?.Length ?? 0}:{menuInstanceId}:{dialogueCharIndex}";
            }
            else if (farmEvent != null)
            {
                phaseKey = $"F:{farmEvent.GetType().Name}:{nightBehavior}:{showedMessage}:{finished}:{dialogueOwnedByFarmEvent}:{menuInstanceId}:{dialogueCharIndex}";
            }
            else
            {
                phaseKey = $"M:{menuKind}:{menuInstanceId}:{dialogueCharIndex}";
            }

            HostAffectedCapability capability = isSaving
                ? HostAffectedCapability.Save
                : isRolloverBusy
                    ? HostAffectedCapability.Rollover
                    : Game1.IsMultiplayer
                        ? HostAffectedCapability.Admission
                        : HostAffectedCapability.HostControl;

            HostEpisodeSource source = currentEvent != null
                ? HostEpisodeSource.CurrentEvent
                : farmEvent != null
                    ? HostEpisodeSource.FarmEvent
                    : HostEpisodeSource.MenuOnly;

            string eventTypeName = currentEvent?.GetType().Name
                ?? farmEvent?.GetType().Name
                ?? menu?.GetType().Name
                ?? string.Empty;

            HostEventOwner owner = HostEventRelayModule.IsRelayActive
                ? HostEventOwner.Relay
                : externalOwner
                    ? HostEventOwner.ExternalMod
                    : HostEventOwner.Host;

            var fingerprint = new HostEventFingerprint
            {
                Source = source,
                EventType = eventTypeName,
                EventId = currentEvent?.id ?? string.Empty,
                NightEvent = nightEventKind,
                MenuKind = menuKind,
                QuestionKey = Game1.currentLocation?.lastQuestionKey ?? string.Empty,
                IsQuestion = dialogueBox?.isQuestion == true,
                Owner = owner,
                Festival = festival
            };

            return new TickState
            {
                Observation = new HostEpisodeObservation
                {
                    Active = true,
                    Source = source,
                    EventTypeName = eventTypeName,
                    EventId = currentEvent?.id ?? string.Empty,
                    MenuInstanceId = menuInstanceId,
                    MenuKind = menuKind,
                    PhaseKey = phaseKey,
                    NightEventBehavior = nightBehavior,
                    IsPreMessageDelay = farmEventPreMessage,
                    WaitingForInput = farmEventWaitingForInput || currentEventWaitingForInput || menuWaitingForInput,
                    IsAnimating = dialogueBox?.transitioning == true,
                    IsFading = isFading,
                    IsSaving = isSaving,
                    RequiresPlayerChoice = dialogueBox?.isQuestion == true
                        && !HostEventGuardLogic.IsKnownSafeDialogueQuestion(Game1.currentLocation?.lastQuestionKey),
                    OwnedByExternalMod = externalOwner,
                    OwnedByRelay = HostEventRelayModule.IsRelayActive,
                    HasActiveRenderLease = hasActiveLease && !leaseAllowed,
                    IsRolloverBusy = isRolloverBusy && !rolloverAllowsNightNotice,
                    Capability = capability,
                    MonotonicNowMs = nowMs
                },
                Fingerprint = fingerprint,
                IsNightEventNotice = isNightEventNotice,
                DialogueOwnedByEvent = dialogueOwnedByFarmEvent
            };
        }

        private void PublishRuntimeEntry(
            HostEventFingerprint fingerprint,
            HostEpisodeDiagnostic diagnostic,
            HostEventDisposition disposition,
            HostEventDispositionRule? rule)
        {
            if (string.IsNullOrEmpty(runtimeSheetPath))
                return;

            string ruleId = rule?.Id ?? string.Empty;
            string key = $"{fingerprint.Source}|{fingerprint.EventType}|{fingerprint.EventId}|{fingerprint.NightEvent}|{fingerprint.MenuKind}|{fingerprint.QuestionKey}|{fingerprint.IsQuestion}|{fingerprint.Owner}|{fingerprint.Festival}";
            string statusKey = $"{key}|{disposition}|{ruleId}|{diagnostic.Status}|{diagnostic.Attempts}|{diagnostic.Protected}|{diagnostic.Escalated}";
            if (statusKey == lastRuntimeStatusKey)
                return;

            lastRuntimeStatusKey = statusKey;
            string now = DateTime.UtcNow.ToString("O");
            bool created = false;
            if (!runtimeEntries.TryGetValue(key, out RuntimeSheetEntry? entry) || entry == null)
            {
                entry = new RuntimeSheetEntry { Key = key, FirstSeenUtc = now };
                runtimeEntries[key] = entry;
                created = true;
            }

            entry.Source = fingerprint.Source.ToString();
            entry.EventType = fingerprint.EventType;
            entry.EventId = fingerprint.EventId;
            entry.NightEvent = fingerprint.NightEvent.ToString();
            entry.MenuKind = fingerprint.MenuKind.ToString();
            entry.QuestionKey = fingerprint.QuestionKey;
            entry.IsQuestion = fingerprint.IsQuestion;
            entry.Owner = fingerprint.Owner.ToString();
            entry.Festival = fingerprint.Festival;
            entry.Disposition = disposition.ToString();
            entry.RuleId = ruleId;
            entry.Capability = rule?.Capability ?? diagnostic.Capability.ToString();
            entry.Status = diagnostic.Status.ToString();
            entry.Attempts = diagnostic.Attempts;
            entry.Protected = diagnostic.Protected;
            entry.LastSeenUtc = now;

            if (created && ruleId.Length == 0 && context != null)
            {
                context.Monitor.Log(
                    $"[HeadlessEventGuard] Episodio sin regla en la hoja ({entry.EventType}/{entry.NightEvent}/{entry.MenuKind}); se aplica DefaultDisposition={disposition}.",
                    LogLevel.Info);
                AdminApiModule.EventLog.Append(
                    HostEventTypes.HostEventSheetUnmatched,
                    Game1.Date?.TotalDays ?? 0,
                    Game1.timeOfDay,
                    $"Episodio sin regla en la hoja: {entry.EventType}/{entry.NightEvent}/{entry.MenuKind}.",
                    new Dictionary<string, object?> { ["key"] = key, ["disposition"] = disposition.ToString() });
            }

            TryWriteRuntimeSheet();
        }

        private void LoadRuntimeEntries()
        {
            runtimeEntries.Clear();
            lastRuntimeStatusKey = string.Empty;
            if (string.IsNullOrEmpty(runtimeSheetPath) || !File.Exists(runtimeSheetPath))
                return;

            try
            {
                string json = File.ReadAllText(runtimeSheetPath);
                List<RuntimeSheetEntry>? entries = JsonSerializer.Deserialize<List<RuntimeSheetEntry>>(
                    json,
                    HostEventDispositionSheetParser.JsonOptions);
                if (entries == null)
                    return;

                foreach (RuntimeSheetEntry entry in entries)
                {
                    if (!string.IsNullOrEmpty(entry.Key))
                        runtimeEntries[entry.Key] = entry;
                }
            }
            catch (Exception ex)
            {
                context?.Monitor.Log(
                    $"[HeadlessEventGuard] No se pudo leer la hoja de ejecución '{runtimeSheetPath}': {ex.Message}",
                    LogLevel.Warn);
            }
        }

        private void TryWriteRuntimeSheet()
        {
            try
            {
                string? directory = Path.GetDirectoryName(runtimeSheetPath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                string json = JsonSerializer.Serialize(
                    runtimeEntries.Values.OrderBy(value => value.Key).ToList(),
                    HostEventDispositionSheetParser.JsonOptions);
                string temporary = runtimeSheetPath + "." + Environment.ProcessId + ".tmp";
                File.WriteAllText(temporary, json);
                File.Move(temporary, runtimeSheetPath, overwrite: true);
            }
            catch (Exception ex)
            {
                context?.Monitor.Log(
                    $"[HeadlessEventGuard] No se pudo escribir la hoja de ejecución '{runtimeSheetPath}': {ex.Message}",
                    LogLevel.Warn);
            }
        }

        private static int ReadNightBehavior(SoundInTheNightEvent night)
        {
            if (NightBehaviorField?.GetValue(night) is NetInt behavior)
                return behavior.Value;
            return -1;
        }

        private static bool ReadBool(FieldInfo? field, object instance)
            => field?.GetValue(instance) is bool value && value;

        private static float ReadFloat(FieldInfo? field, object instance)
            => field?.GetValue(instance) is float value ? value : 0f;

        private void ExecuteDecision(
            HostEventGuardDecision decision,
            DialogueBox? dialogueBox,
            IReadOnlyList<string> responseKeys)
        {
            if (context == null)
                return;

            string eventId = Game1.CurrentEvent?.id ?? string.Empty;
            string location = Game1.currentLocation?.NameOrUniqueName ?? string.Empty;
            string detail = decision.Action.ToString();

            switch (decision.Action)
            {
                case HostEventGuardActionKind.AnswerDialogueQuestion when dialogueBox != null:
                {
                    int idx = decision.ResponseIndex;
                    string key = idx >= 0 && idx < responseKeys.Count ? responseKeys[idx] : string.Empty;
                    detail = $"AnswerDialogueQuestion({Game1.currentLocation?.lastQuestionKey ?? "?"}={key})";
                    dialogueBox.safetyTimer = 0;
                    dialogueBox.selectedResponse = idx;
                    int clickX = dialogueBox.x + 16;
                    int clickY = dialogueBox.y + 16;
                    if (dialogueBox.responseCC != null && idx >= 0 && idx < dialogueBox.responseCC.Count)
                    {
                        var bounds = dialogueBox.responseCC[idx].bounds;
                        clickX = bounds.Center.X;
                        clickY = bounds.Center.Y;
                    }
                    dialogueBox.receiveLeftClick(clickX, clickY, playSound: false);
                    break;
                }

                case HostEventGuardActionKind.AdvanceDialogue when dialogueBox != null:
                {
                    detail = "AdvanceDialogue";
                    dialogueBox.safetyTimer = 0;
                    dialogueBox.receiveLeftClick(dialogueBox.x + 16, dialogueBox.y + 16, playSound: false);
                    break;
                }

                case HostEventGuardActionKind.CancelConfirmationDialog when Game1.activeClickableMenu is ConfirmationDialog confirm:
                {
                    detail = "CancelConfirmationDialog";
                    confirm.cancel();
                    break;
                }

                case HostEventGuardActionKind.ExitActiveMenu:
                {
                    detail = $"ExitActiveMenu({Game1.activeClickableMenu?.GetType().Name ?? "null"})";
                    Game1.exitActiveMenu();
                    break;
                }

                case HostEventGuardActionKind.SkipCurrentEvent when Game1.CurrentEvent != null:
                {
                    detail = $"SkipCurrentEvent({eventId})";
                    Game1.CurrentEvent.skipEvent();
                    break;
                }

                case HostEventGuardActionKind.ForceExitCurrentEvent when Game1.CurrentEvent != null:
                {
                    detail = $"ForceExitCurrentEvent({eventId})";
                    Game1.CurrentEvent.exitEvent();
                    break;
                }

                case HostEventGuardActionKind.ConfirmShippingMenu when Game1.activeClickableMenu is ShippingMenu shipping:
                {
                    if (!AndroidMenuCompat.ShippingCanReceiveInput(shipping))
                        return;

                    if (shipping.currentPage != -1 && shipping.backButton != null)
                    {
                        detail = $"ConfirmShippingMenu(backFromPage={shipping.currentPage})";
                        var backBounds = shipping.backButton.bounds;
                        shipping.receiveLeftClick(backBounds.Center.X, backBounds.Center.Y, playSound: false);
                        break;
                    }

                    if (shipping.okButton == null)
                        return;

                    detail = "ConfirmShippingMenu(okButton)";
                    var okBounds = shipping.okButton.bounds;
                    shipping.receiveLeftClick(okBounds.Center.X, okBounds.Center.Y, playSound: false);
                    break;
                }

                default:
                    return;
            }

            HostEpisodeDiagnostic? episode = episodeSnapshot;
            context.Monitor.Log(
                $"[HeadlessEventGuard] Resolviendo bloqueo en host desatendido ({detail}) en '{location}'.",
                LogLevel.Info);
            AdminApiModule.EventLog.Append(
                HostEventTypes.HostEventResolved,
                Game1.Date?.TotalDays ?? 0,
                Game1.timeOfDay,
                $"Host desatendido resolvió bloqueo: {detail} ({location})",
                new Dictionary<string, object?>
                {
                    ["action"] = detail,
                    ["eventId"] = eventId,
                    ["location"] = location,
                    ["episode"] = episode?.EpisodeKey ?? string.Empty,
                    ["waitKind"] = episode?.WaitKind.ToString() ?? string.Empty,
                    ["nightEvent"] = episode?.NightEventKind.ToString() ?? string.Empty,
                    ["hostMode"] = hostModeSnapshot,
                    ["ruleId"] = ruleIdSnapshot
                });
        }

        private static HostBlockingMenuKind ClassifyMenu(IClickableMenu? menu) => menu switch
        {
            null => HostBlockingMenuKind.None,
            SaveGameMenu => HostBlockingMenuKind.SaveGameMenu,
            DialogueBox => HostBlockingMenuKind.DialogueBox,
            ConfirmationDialog => HostBlockingMenuKind.ConfirmationDialog,
            NamingMenu => HostBlockingMenuKind.NamingMenu,
            LetterViewerMenu => HostBlockingMenuKind.LetterViewerMenu,
            ShippingMenu => HostBlockingMenuKind.ShippingMenu,
            _ => HostBlockingMenuKind.Other
        };

        private static string[] ExtractResponseKeys(DialogueBox? dialogueBox)
        {
            if (dialogueBox?.responses == null || dialogueBox.responses.Length == 0)
                return Array.Empty<string>();

            var keys = new string[dialogueBox.responses.Length];
            for (int i = 0; i < dialogueBox.responses.Length; i++)
                keys[i] = dialogueBox.responses[i]?.responseKey ?? string.Empty;
            return keys;
        }

        private sealed class TickState
        {
            public HostEpisodeObservation Observation { get; init; } = new();
            public HostEventFingerprint Fingerprint { get; init; } = new();
            public bool IsNightEventNotice { get; init; }
            public bool DialogueOwnedByEvent { get; init; }
        }

        private sealed class RuntimeSheetEntry
        {
            public RuntimeSheetEntry()
            {
            }

            public string Key { get; set; } = string.Empty;
            public string Source { get; set; } = string.Empty;
            public string EventType { get; set; } = string.Empty;
            public string EventId { get; set; } = string.Empty;
            public string NightEvent { get; set; } = string.Empty;
            public string MenuKind { get; set; } = string.Empty;
            public string QuestionKey { get; set; } = string.Empty;
            public bool IsQuestion { get; set; }
            public string Owner { get; set; } = string.Empty;
            public bool Festival { get; set; }
            public string Disposition { get; set; } = string.Empty;
            public string RuleId { get; set; } = string.Empty;
            public string Capability { get; set; } = string.Empty;
            public string Status { get; set; } = string.Empty;
            public int Attempts { get; set; }
            public bool Protected { get; set; }
            public string FirstSeenUtc { get; set; } = string.Empty;
            public string LastSeenUtc { get; set; } = string.Empty;
        }
    }
}
