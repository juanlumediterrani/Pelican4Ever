using System;
using System.Collections.Generic;
using Pelican4Ever.Core.Admin;
using Pelican4Ever.Core.Server;
using Pelican4Ever.Core.World;
using Pelican4Ever.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Menus;

namespace Pelican4Ever.Modules
{
    /// <summary>
    /// Desbloquea automáticamente eventos, cinemáticas y diálogos en el anfitrión desatendido
    /// (<c>AutoHostSaveName</c> configurado), evitando que el host quede congelado esperando entrada
    /// manual e impida checkpoints y <c>removeDisconnectedFarmers()</c> (parche 0.5.1).
    /// </summary>
    public sealed class HeadlessEventGuardModule : IModule
    {
        private const int ActionCooldownTicks = 30;
        private const int HardEventTimeoutSeconds = 20;

        private static volatile bool blockingEventSnapshot;
        private static volatile string? activeMenuNameSnapshot;

        private ModContext? context;
        private int stuckTicks;
        private int cooldownTicks;
        private bool episodeLogged;

        public string Name => "HeadlessEventGuard";

        public ModuleSide Side => ModuleSide.Host;

        /// <summary>Instantánea sin bloqueo de hilo de evento/menú activo para <c>GET /api/v1/host/health</c> (TASK-2701).</summary>
        public static (bool BlockingEventActive, string? ActiveMenuName) GetBlockingStateSnapshot()
            => (blockingEventSnapshot, activeMenuNameSnapshot);

        public void Register(ModContext ctx)
        {
            context = ctx;
            ctx.Helper.Events.GameLoop.UpdateTicked += OnUpdateTicked;
            ctx.Helper.Events.GameLoop.ReturnedToTitle += (_, _) => ResetState();
            ctx.Helper.Events.GameLoop.SaveLoaded += (_, _) => ResetState();
        }

        private void ResetState()
        {
            stuckTicks = 0;
            cooldownTicks = 0;
            episodeLogged = false;
            blockingEventSnapshot = false;
            activeMenuNameSnapshot = null;
        }

        private void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
        {
            if (context == null || !Context.IsMainPlayer || !Context.IsWorldReady)
            {
                blockingEventSnapshot = false;
                activeMenuNameSnapshot = null;
                return;
            }

            HostBlockingMenuKind menuKind = ClassifyMenu(Game1.activeClickableMenu);
            bool hasCurrentEvent = Game1.CurrentEvent != null;
            bool isEventUp = Game1.eventUp;
            blockingEventSnapshot = hasCurrentEvent || isEventUp;
            activeMenuNameSnapshot = Game1.activeClickableMenu?.GetType().Name;

            if (string.IsNullOrEmpty(context.Config.AutoHostSaveName) || !context.Config.AutoResolveHostEvents)
            {
                stuckTicks = 0;
                cooldownTicks = 0;
                episodeLogged = false;
                return;
            }

            if (!HostEventGuardLogic.IsBlockingState(hasCurrentEvent, isEventUp, menuKind))
            {
                stuckTicks = 0;
                cooldownTicks = 0;
                episodeLogged = false;
                return;
            }

            bool isShippingMenu = menuKind == HostBlockingMenuKind.ShippingMenu;
            bool hasActiveLease = HeadlessRenderModule.Leases.HasActive(DateTime.UtcNow);
            if ((DailyRolloverModule.IsBusy && !isShippingMenu)
                || Game1.isFestival()
                || HostEventRelayModule.IsRelayActive
                || (hasActiveLease && (!context.Config.AgentHost || !(hasCurrentEvent || isEventUp || isShippingMenu))))
            {
                stuckTicks = 0;
                cooldownTicks = 0;
                return;
            }

            stuckTicks++;
            if (cooldownTicks > 0)
            {
                cooldownTicks--;
                return;
            }

            DialogueBox? dialogueBox = Game1.activeClickableMenu as DialogueBox;
            ShippingMenu? shippingMenu = Game1.activeClickableMenu as ShippingMenu;
            string[] responseKeys = ExtractResponseKeys(dialogueBox);
            NPC? speaker = dialogueBox?.characterDialogue?.speaker;
            bool hasExternalSpeakerControl = speaker != null
                && (speaker.modData.ContainsKey(NpcShopkeeperLogic.CorazonPelicanControlKey)
                    || speaker.modData.ContainsKey(HostEventGuardLogic.CorazonPelicanDialogueKey));
            string? mailTitle = (Game1.activeClickableMenu as LetterViewerMenu)?.mailTitle;
            bool isExternalModDialogueOrLetter = HostEventGuardLogic.IsExternalControlledMenu(hasExternalSpeakerControl, mailTitle);

            int delayTicks = Math.Max(1, context.Config.HostEventAutoResolveDelaySeconds) * 60;
            int hardTimeoutTicks = Math.Max(delayTicks, HardEventTimeoutSeconds * 60);

            var input = new HostEventGuardInput
            {
                IsMainPlayer = true,
                IsWorldReady = true,
                IsUnattendedHost = true,
                AutoResolveEnabled = context.Config.AutoResolveHostEvents,
                IsRolloverBusy = DailyRolloverModule.IsBusy,
                IsFestival = Game1.isFestival(),
                IsRelayActive = HostEventRelayModule.IsRelayActive,
                HasActiveRenderLease = hasActiveLease,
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
                StuckTicks = stuckTicks,
                DelayTicks = delayTicks,
                HardEventTimeoutTicks = hardTimeoutTicks
            };

            HostEventGuardDecision decision = HostEventGuardLogic.Decide(input);
            if (decision.Action == HostEventGuardActionKind.None)
                return;

            ExecuteDecision(decision, dialogueBox, responseKeys);
            cooldownTicks = ActionCooldownTicks;
        }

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

            if (!episodeLogged)
            {
                episodeLogged = true;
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
                        ["location"] = location
                    });
            }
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
    }
}
