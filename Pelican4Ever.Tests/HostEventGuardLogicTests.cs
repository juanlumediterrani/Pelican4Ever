using Pelican4Ever.Core.Server;
using Xunit;

namespace Pelican4Ever.Tests;

public class HostEventGuardLogicTests
{
    [Fact]
    public void HumanHost_NeverInterferes()
    {
        var input = new HostEventGuardInput
        {
            IsMainPlayer = true,
            IsWorldReady = true,
            IsUnattendedHost = false,
            AutoResolveEnabled = true,
            HasCurrentEvent = true,
            IsEventSkippable = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            StuckTicks = 1000,
            DelayTicks = 300,
            HardEventTimeoutTicks = 900
        };

        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(input).Action);
    }

    [Fact]
    public void Guards_SkipDuringRolloverFestivalRelayOrRenderLease()
    {
        var baseIn = new HostEventGuardInput
        {
            IsMainPlayer = true,
            IsWorldReady = true,
            IsUnattendedHost = true,
            AutoResolveEnabled = true,
            HasCurrentEvent = true,
            IsEventSkippable = true,
            StuckTicks = 1000,
            DelayTicks = 300,
            HardEventTimeoutTicks = 900
        };

        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = baseIn.IsMainPlayer, IsWorldReady = baseIn.IsWorldReady, IsUnattendedHost = true, AutoResolveEnabled = true,
            HasCurrentEvent = true, IsEventSkippable = true, StuckTicks = 1000, DelayTicks = 300, HardEventTimeoutTicks = 900,
            IsRolloverBusy = true
        }).Action);

        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            HasCurrentEvent = true, IsEventSkippable = true, StuckTicks = 1000, DelayTicks = 300, HardEventTimeoutTicks = 900,
            IsFestival = true
        }).Action);

        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            HasCurrentEvent = true, IsEventSkippable = true, StuckTicks = 1000, DelayTicks = 300, HardEventTimeoutTicks = 900,
            IsRelayActive = true
        }).Action);

        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            HasCurrentEvent = true, IsEventSkippable = true, StuckTicks = 1000, DelayTicks = 300, HardEventTimeoutTicks = 900,
            HasActiveRenderLease = true
        }).Action);
    }

    [Fact]
    public void WaitsForGraceDelayBeforeActing()
    {
        var early = new HostEventGuardInput
        {
            IsMainPlayer = true,
            IsWorldReady = true,
            IsUnattendedHost = true,
            AutoResolveEnabled = true,
            HasCurrentEvent = true,
            IsEventSkippable = true,
            StuckTicks = 299,
            DelayTicks = 300,
            HardEventTimeoutTicks = 900
        };

        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(early).Action);
    }

    [Fact]
    public void PetAdoptionQuestion_SelectsNo()
    {
        var input = new HostEventGuardInput
        {
            IsMainPlayer = true,
            IsWorldReady = true,
            IsUnattendedHost = true,
            AutoResolveEnabled = true,
            HasCurrentEvent = true,
            IsEventUp = true,
            IsEventSkippable = false,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            IsDialogueQuestion = true,
            LastQuestionKey = "pet",
            ResponseKeys = new[] { "Yes", "No" },
            StuckTicks = 300,
            DelayTicks = 300,
            HardEventTimeoutTicks = 900
        };

        var decision = HostEventGuardLogic.Decide(input);
        Assert.Equal(HostEventGuardActionKind.AnswerDialogueQuestion, decision.Action);
        Assert.Equal(1, decision.ResponseIndex);
    }

    [Fact]
    public void GenericQuestion_PrefersDeclineOrLastResponse()
    {
        Assert.Equal(0, HostEventGuardLogic.ChooseDialogueResponseIndex("shop", new[] { "Leave", "Buy" }));
        Assert.Equal(1, HostEventGuardLogic.ChooseDialogueResponseIndex("cave", new[] { "Mushrooms", "Bats" }));
    }

    [Fact]
    public void UnknownDialogueQuestion_IsProtected_TASK2707()
    {
        var input = new HostEventGuardInput
        {
            IsMainPlayer = true,
            IsWorldReady = true,
            IsUnattendedHost = true,
            AutoResolveEnabled = true,
            HasCurrentEvent = true,
            IsEventUp = true,
            IsEventSkippable = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            IsDialogueQuestion = true,
            LastQuestionKey = "cave",
            ResponseKeys = new[] { "Mushrooms", "Bats" },
            StuckTicks = 300,
            DelayTicks = 300,
            HardEventTimeoutTicks = 900
        };

        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(input).Action);
    }

    [Fact]
    public void NonQuestionDialogue_AdvancesWhenReady()
    {
        var input = new HostEventGuardInput
        {
            IsMainPlayer = true,
            IsWorldReady = true,
            IsUnattendedHost = true,
            AutoResolveEnabled = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            IsDialogueQuestion = false,
            DialogueSafetyTimer = 0,
            StuckTicks = 300,
            DelayTicks = 300,
            HardEventTimeoutTicks = 900
        };

        Assert.Equal(HostEventGuardActionKind.AdvanceDialogue, HostEventGuardLogic.Decide(input).Action);
    }

    [Fact]
    public void SkippableEvent_SkipsWhenNoQuestionOpen()
    {
        var input = new HostEventGuardInput
        {
            IsMainPlayer = true,
            IsWorldReady = true,
            IsUnattendedHost = true,
            AutoResolveEnabled = true,
            HasCurrentEvent = true,
            IsEventUp = true,
            IsEventSkippable = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            IsDialogueQuestion = false,
            StuckTicks = 300,
            DelayTicks = 300,
            HardEventTimeoutTicks = 900
        };

        Assert.Equal(HostEventGuardActionKind.SkipCurrentEvent, HostEventGuardLogic.Decide(input).Action);
    }

    [Fact]
    public void NonSkippableEvent_WithoutMenu_ForceExitsAfterHardTimeout()
    {
        var beforeHardTimeout = new HostEventGuardInput
        {
            IsMainPlayer = true,
            IsWorldReady = true,
            IsUnattendedHost = true,
            AutoResolveEnabled = true,
            HasCurrentEvent = true,
            IsEventUp = true,
            IsEventSkippable = false,
            StuckTicks = 500,
            DelayTicks = 300,
            HardEventTimeoutTicks = 900
        };
        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(beforeHardTimeout).Action);

        var afterHardTimeout = new HostEventGuardInput
        {
            IsMainPlayer = true,
            IsWorldReady = true,
            IsUnattendedHost = true,
            AutoResolveEnabled = true,
            HasCurrentEvent = true,
            IsEventUp = true,
            IsEventSkippable = false,
            StuckTicks = 900,
            DelayTicks = 300,
            HardEventTimeoutTicks = 900
        };
        // TASK-2707: sin autorización explícita no se fuerza la salida del evento.
        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(afterHardTimeout).Action);

        var explicitlyAllowed = new HostEventGuardInput
        {
            IsMainPlayer = true,
            IsWorldReady = true,
            IsUnattendedHost = true,
            AutoResolveEnabled = true,
            HasCurrentEvent = true,
            IsEventUp = true,
            IsEventSkippable = false,
            AllowForceEventExit = true,
            StuckTicks = 900,
            DelayTicks = 300,
            HardEventTimeoutTicks = 900
        };
        Assert.Equal(HostEventGuardActionKind.ForceExitCurrentEvent, HostEventGuardLogic.Decide(explicitlyAllowed).Action);
    }

    [Fact]
    public void ConfirmationAndLetterMenus_AreDismissed_NamingIsProtected_TASK2707()
    {
        Assert.Equal(HostEventGuardActionKind.CancelConfirmationDialog, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            ActiveMenuKind = HostBlockingMenuKind.ConfirmationDialog,
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 900
        }).Action);

        // NamingMenu es una decisión (nombre de mascota, hijo o animal): espera protegida.
        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            ActiveMenuKind = HostBlockingMenuKind.NamingMenu,
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 900
        }).Action);

        Assert.Equal(HostEventGuardActionKind.ExitActiveMenu, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            ActiveMenuKind = HostBlockingMenuKind.LetterViewerMenu,
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 900
        }).Action);
    }

    [Fact]
    public void ExternalModDialogueAndProrrogaLetter_AreNeverDismissed_CP605()
    {
        Assert.True(HostEventGuardLogic.IsExternalControlledMenu(true, null));
        Assert.True(HostEventGuardLogic.IsExternalControlledMenu(false, "CorazonPelican.Prorroga.comp-1"));
        Assert.False(HostEventGuardLogic.IsExternalControlledMenu(false, "Robin_Mail"));

        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            IsExternalModDialogueOrLetter = true,
            StuckTicks = 2000, DelayTicks = 300, HardEventTimeoutTicks = 900
        }).Action);

        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            ActiveMenuKind = HostBlockingMenuKind.LetterViewerMenu,
            IsExternalModDialogueOrLetter = true,
            StuckTicks = 2000, DelayTicks = 300, HardEventTimeoutTicks = 900
        }).Action);
    }

    [Fact]
    public void AgentHostRenderLease_ResolvesVanillaCutscenesAfterTimeout_WhilePreservingMenusAndExternalDialogues_TASK2701()
    {
        // Menú normal (tienda/cofre) con render_lease activo en AgentHost sigue respetado siempre.
        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            AgentHostEnabled = true, HasActiveRenderLease = true,
            ActiveMenuKind = HostBlockingMenuKind.LetterViewerMenu,
            StuckTicks = 5000, DelayTicks = 300, HardEventTimeoutTicks = 900,
            RenderLeaseVanillaEventTimeoutTicks = 1200
        }).Action);

        // Diálogo protegido de Corazón Pelican tampoco se cierra aunque haya evento o lease.
        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            AgentHostEnabled = true, HasActiveRenderLease = true,
            HasCurrentEvent = true, IsEventUp = true, IsEventSkippable = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            IsExternalModDialogueOrLetter = true,
            StuckTicks = 5000, DelayTicks = 300, HardEventTimeoutTicks = 900,
            RenderLeaseVanillaEventTimeoutTicks = 1200
        }).Action);

        // Cutscene vanilla matinal bloqueando AgentHost con render_lease: respeta antes de 1200 ticks y resuelve tras el umbral.
        var vanillaCutsceneBeforeTimeout = new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            AgentHostEnabled = true, HasActiveRenderLease = true,
            HasCurrentEvent = true, IsEventUp = true, IsEventSkippable = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            StuckTicks = 1199, DelayTicks = 300, HardEventTimeoutTicks = 900,
            RenderLeaseVanillaEventTimeoutTicks = 1200
        };
        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(vanillaCutsceneBeforeTimeout).Action);

        var vanillaCutsceneAfterTimeout = new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            AgentHostEnabled = true, HasActiveRenderLease = true,
            HasCurrentEvent = true, IsEventUp = true, IsEventSkippable = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            StuckTicks = 1200, DelayTicks = 300, HardEventTimeoutTicks = 900,
            RenderLeaseVanillaEventTimeoutTicks = 1200
        };
        Assert.Equal(HostEventGuardActionKind.SkipCurrentEvent, HostEventGuardLogic.Decide(vanillaCutsceneAfterTimeout).Action);

        var unskippableEventAfterTimeout = new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            AgentHostEnabled = true, HasActiveRenderLease = true,
            HasCurrentEvent = true, IsEventUp = true, IsEventSkippable = false,
            StuckTicks = 1200, DelayTicks = 300, HardEventTimeoutTicks = 900,
            RenderLeaseVanillaEventTimeoutTicks = 1200
        };
        Assert.Equal(HostEventGuardActionKind.ForceExitCurrentEvent, HostEventGuardLogic.Decide(unskippableEventAfterTimeout).Action);
    }

    [Fact]
    public void RecognizedNightNotice_DuringAdvancingDayWithoutPeers_IsConfirmedNatively_TASK2706()
    {
        var allowed = new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            IsRolloverBusy = true, IsAdvancingDay = true, HasConnectedPeers = false,
            IsNightEventNotice = true, DialogueOwnedByEvent = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            IsDialogueQuestion = false, IsDialogueTransitioning = false,
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
        };

        Assert.True(HostEventGuardLogic.CanConfirmNightEventNotice(allowed));
        Assert.Equal(HostEventGuardActionKind.AdvanceDialogue, HostEventGuardLogic.Decide(allowed).Action);
    }

    [Fact]
    public void RecognizedNightNotice_IsNotConfirmedOutsideItsNativeConditions_TASK2706()
    {
        HostEventGuardInput peers = new()
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            IsRolloverBusy = true, IsAdvancingDay = true, HasConnectedPeers = true,
            IsNightEventNotice = true, DialogueOwnedByEvent = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
        };
        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(peers).Action);

        HostEventGuardInput notAdvancing = new()
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            IsRolloverBusy = true, IsAdvancingDay = false, HasConnectedPeers = false,
            IsNightEventNotice = true, DialogueOwnedByEvent = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
        };
        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(notAdvancing).Action);

        HostEventGuardInput otherEpisodeMenu = new()
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            IsRolloverBusy = true, IsAdvancingDay = true, HasConnectedPeers = false,
            IsNightEventNotice = true, DialogueOwnedByEvent = false,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
        };
        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(otherEpisodeMenu).Action);

        HostEventGuardInput question = new()
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            IsRolloverBusy = true, IsAdvancingDay = true, HasConnectedPeers = false,
            IsNightEventNotice = true, DialogueOwnedByEvent = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            IsDialogueQuestion = true, ResponseKeys = new[] { "Yes", "No" },
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
        };
        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(question).Action);

        HostEventGuardInput beforeDeadline = new()
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            IsRolloverBusy = true, IsAdvancingDay = true, HasConnectedPeers = false,
            IsNightEventNotice = true, DialogueOwnedByEvent = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            StuckTicks = 299, DelayTicks = 300, HardEventTimeoutTicks = 1200
        };
        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(beforeDeadline).Action);

        HostEventGuardInput saveMenu = new()
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            IsRolloverBusy = true, IsAdvancingDay = true, HasConnectedPeers = false,
            IsNightEventNotice = true, DialogueOwnedByEvent = true,
            ActiveMenuKind = HostBlockingMenuKind.SaveGameMenu,
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
        };
        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(saveMenu).Action);
    }

    [Fact]
    public void SheetDisposition_ConfirmNativeNotice_RequiresNativeNoticeConditions_ADR0017()
    {
        var allowed = new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            IsRolloverBusy = true, IsAdvancingDay = true, HasConnectedPeers = false,
            IsNightEventNotice = true, DialogueOwnedByEvent = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
        };
        Assert.Equal(HostEventGuardActionKind.AdvanceDialogue,
            HostEventGuardLogic.DecideWithDisposition(allowed, HostEventDisposition.ConfirmNativeNotice).Action);

        var withPeers = new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            IsRolloverBusy = true, IsAdvancingDay = true, HasConnectedPeers = true,
            IsNightEventNotice = true, DialogueOwnedByEvent = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
        };
        Assert.Equal(HostEventGuardActionKind.None,
            HostEventGuardLogic.DecideWithDisposition(withPeers, HostEventDisposition.ConfirmNativeNotice).Action);
    }

    [Fact]
    public void SheetDisposition_ForceExitEvent_IsAuthorizedByRule_ADR0017()
    {
        var input = new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            HasCurrentEvent = true,
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
        };

        Assert.Equal(HostEventGuardActionKind.ForceExitCurrentEvent,
            HostEventGuardLogic.DecideWithDisposition(input, HostEventDisposition.ForceExitEvent).Action);
    }

    [Fact]
    public void SheetDisposition_RespectsHardInvariants_ADR0017()
    {
        HostEventGuardInput Base() => new()
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
        };

        Assert.Equal(HostEventGuardActionKind.None,
            HostEventGuardLogic.DecideWithDisposition(new HostEventGuardInput
            {
                IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
                ActiveMenuKind = HostBlockingMenuKind.DialogueBox, IsExternalModDialogueOrLetter = true,
                StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
            }, HostEventDisposition.AdvanceDialogue).Action);

        Assert.Equal(HostEventGuardActionKind.None,
            HostEventGuardLogic.DecideWithDisposition(new HostEventGuardInput
            {
                IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
                ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
                IsDialogueQuestion = true, LastQuestionKey = "cave", ResponseKeys = new[] { "Mushrooms", "Bats" },
                StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
            }, HostEventDisposition.AdvanceDialogue).Action);

        Assert.Equal(HostEventGuardActionKind.None,
            HostEventGuardLogic.DecideWithDisposition(Base(), HostEventDisposition.Protect).Action);

        Assert.Equal(HostEventGuardActionKind.None,
            HostEventGuardLogic.DecideWithDisposition(new HostEventGuardInput
            {
                IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
                ActiveMenuKind = HostBlockingMenuKind.SaveGameMenu,
                StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
            }, HostEventDisposition.AdvanceDialogue).Action);

        Assert.Equal(HostEventGuardActionKind.None,
            HostEventGuardLogic.DecideWithDisposition(new HostEventGuardInput
            {
                IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
                ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
                StuckTicks = 299, DelayTicks = 300, HardEventTimeoutTicks = 1200
            }, HostEventDisposition.AdvanceDialogue).Action);
    }

    [Fact]
    public void SheetDisposition_ProtectsDialogueNotReadyForInput_ADR0017Invariant7()
    {
        HostEventGuardInput Dialogue(bool transitioning, int safetyTimer, int stuck) => new()
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            IsDialogueTransitioning = transitioning, DialogueSafetyTimer = safetyTimer,
            StuckTicks = stuck, DelayTicks = 300, HardEventTimeoutTicks = 1200
        };

        Assert.Equal(HostEventGuardActionKind.None,
            HostEventGuardLogic.DecideWithDisposition(Dialogue(true, 0, 300), HostEventDisposition.AdvanceDialogue).Action);
        Assert.Equal(HostEventGuardActionKind.None,
            HostEventGuardLogic.DecideWithDisposition(Dialogue(false, 500, 300), HostEventDisposition.AdvanceDialogue).Action);
        Assert.Equal(HostEventGuardActionKind.AdvanceDialogue,
            HostEventGuardLogic.DecideWithDisposition(Dialogue(false, 500, 360), HostEventDisposition.AdvanceDialogue).Action);
        Assert.Equal(HostEventGuardActionKind.AdvanceDialogue,
            HostEventGuardLogic.DecideWithDisposition(Dialogue(false, 0, 300), HostEventDisposition.AdvanceDialogue).Action);

        var petTransitioning = new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox, IsDialogueTransitioning = true,
            IsDialogueQuestion = true, LastQuestionKey = "pet", ResponseKeys = new[] { "Yes", "No" },
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
        };
        Assert.Equal(HostEventGuardActionKind.None,
            HostEventGuardLogic.DecideWithDisposition(petTransitioning, HostEventDisposition.AnswerKnownSafeQuestion).Action);
    }

    [Fact]
    public void SheetDisposition_AdvancingDayWithPeers_OnlyConfirmsShipping_ADR0017Invariant8()
    {
        var dialogue = new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            IsRolloverBusy = true, IsAdvancingDay = true, HasConnectedPeers = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
        };
        Assert.Equal(HostEventGuardActionKind.None,
            HostEventGuardLogic.DecideWithDisposition(dialogue, HostEventDisposition.AdvanceDialogue).Action);

        var letter = new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            IsRolloverBusy = true, IsAdvancingDay = true, HasConnectedPeers = true,
            ActiveMenuKind = HostBlockingMenuKind.LetterViewerMenu,
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
        };
        Assert.Equal(HostEventGuardActionKind.None,
            HostEventGuardLogic.DecideWithDisposition(letter, HostEventDisposition.DismissLetter).Action);

        var shipping = new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            IsRolloverBusy = true, IsAdvancingDay = true, HasConnectedPeers = true,
            ActiveMenuKind = HostBlockingMenuKind.ShippingMenu, CanShippingMenuReceiveInput = true,
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
        };
        Assert.Equal(HostEventGuardActionKind.ConfirmShippingMenu,
            HostEventGuardLogic.DecideWithDisposition(shipping, HostEventDisposition.ConfirmShipping).Action);
    }

    [Fact]
    public void SheetDisposition_AnswersOnlyKnownSafeQuestions_ADR0017()
    {
        var pet = new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            IsDialogueQuestion = true, LastQuestionKey = "pet", ResponseKeys = new[] { "Yes", "No" },
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
        };
        HostEventGuardDecision decision = HostEventGuardLogic.DecideWithDisposition(pet, HostEventDisposition.AnswerKnownSafeQuestion);
        Assert.Equal(HostEventGuardActionKind.AnswerDialogueQuestion, decision.Action);
        Assert.Equal(1, decision.ResponseIndex);

        var cave = new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            IsDialogueQuestion = true, LastQuestionKey = "cave", ResponseKeys = new[] { "Mushrooms", "Bats" },
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
        };
        Assert.Equal(HostEventGuardActionKind.None,
            HostEventGuardLogic.DecideWithDisposition(cave, HostEventDisposition.AnswerKnownSafeQuestion).Action);
    }

    [Fact]
    public void SheetDisposition_HumanHostAndRenderLeaseNeverAct_ADR0017()
    {
        Assert.Equal(HostEventGuardActionKind.None,
            HostEventGuardLogic.DecideWithDisposition(new HostEventGuardInput
            {
                IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = false, AutoResolveEnabled = true,
                ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
                StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
            }, HostEventDisposition.AdvanceDialogue).Action);

        Assert.Equal(HostEventGuardActionKind.None,
            HostEventGuardLogic.DecideWithDisposition(new HostEventGuardInput
            {
                IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
                HasActiveRenderLease = true, AgentHostEnabled = false,
                ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
                StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
            }, HostEventDisposition.AdvanceDialogue).Action);
    }

    [Fact]
    public void SheetDisposition_CancelConfirmationAndDismissLetter_ADR0017()
    {
        Assert.Equal(HostEventGuardActionKind.CancelConfirmationDialog,
            HostEventGuardLogic.DecideWithDisposition(new HostEventGuardInput
            {
                IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
                ActiveMenuKind = HostBlockingMenuKind.ConfirmationDialog,
                StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
            }, HostEventDisposition.CancelConfirmation).Action);

        Assert.Equal(HostEventGuardActionKind.ExitActiveMenu,
            HostEventGuardLogic.DecideWithDisposition(new HostEventGuardInput
            {
                IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
                ActiveMenuKind = HostBlockingMenuKind.LetterViewerMenu,
                StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
            }, HostEventDisposition.DismissLetter).Action);
    }

    [Fact]
    public void SheetDisposition_AnswerKnownSafeQuestion_WithoutResponses_DoesNothing_ADR0017()
    {
        Assert.Equal(HostEventGuardActionKind.None,
            HostEventGuardLogic.DecideWithDisposition(new HostEventGuardInput
            {
                IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
                ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
                IsDialogueQuestion = true, LastQuestionKey = "pet", ResponseKeys = Array.Empty<string>(),
                StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
            }, HostEventDisposition.AnswerKnownSafeQuestion).Action);
    }

    [Fact]
    public void DefaultSheetAndPolicy_ConfirmTheEarthquakeNotice_ADR0017()
    {
        HostEventDispositionSheetLoadResult sheet = HostEventDispositionSheetParser.Parse(
            HostEventDispositionSheetParser.DefaultJson,
            "default");
        HostEventDispositionRule rule = sheet.Sheet!.Find(new HostEventFingerprint
        {
            Source = HostEpisodeSource.FarmEvent,
            EventType = "SoundInTheNightEvent",
            NightEvent = HostNightEventKind.Earthquake,
            MenuKind = HostBlockingMenuKind.DialogueBox,
            Owner = HostEventOwner.Host
        })!;
        Assert.True(HostEventDispositionSheetParser.TryParseDisposition(rule.Disposition, out HostEventDisposition disposition));

        HostEventGuardDecision decision = HostEventGuardLogic.DecideWithDisposition(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            IsRolloverBusy = true, IsAdvancingDay = true, HasConnectedPeers = false,
            IsNightEventNotice = true, DialogueOwnedByEvent = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
        }, disposition);

        Assert.Equal(HostEventGuardActionKind.AdvanceDialogue, decision.Action);
    }

    [Fact]
    public void SheetDisposition_ConfirmShipping_RequiresReadyMenu_ADR0017()
    {
        Assert.Equal(HostEventGuardActionKind.ConfirmShippingMenu,
            HostEventGuardLogic.DecideWithDisposition(new HostEventGuardInput
            {
                IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
                IsRolloverBusy = true, ActiveMenuKind = HostBlockingMenuKind.ShippingMenu, CanShippingMenuReceiveInput = true,
                StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
            }, HostEventDisposition.ConfirmShipping).Action);

        Assert.Equal(HostEventGuardActionKind.None,
            HostEventGuardLogic.DecideWithDisposition(new HostEventGuardInput
            {
                IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
                IsRolloverBusy = true, ActiveMenuKind = HostBlockingMenuKind.ShippingMenu, CanShippingMenuReceiveInput = false,
                StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
            }, HostEventDisposition.ConfirmShipping).Action);
    }

    [Fact]
    public void ShippingMenu_IsBlockingAndConfirmedOnlyWhenReadyDuringRollover()
    {
        Assert.True(HostEventGuardLogic.IsBlockingState(false, false, HostBlockingMenuKind.ShippingMenu));

        // Mientras dura el intro, el outro o SaveGameMenu interno (CanShippingMenuReceiveInput=false), no se pulsa.
        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            IsRolloverBusy = true,
            ActiveMenuKind = HostBlockingMenuKind.ShippingMenu,
            CanShippingMenuReceiveInput = false,
            StuckTicks = 1000, DelayTicks = 300, HardEventTimeoutTicks = 1200
        }).Action);

        // Respeta la espera mínima configurada.
        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            IsRolloverBusy = true,
            ActiveMenuKind = HostBlockingMenuKind.ShippingMenu,
            CanShippingMenuReceiveInput = true,
            StuckTicks = 299, DelayTicks = 300, HardEventTimeoutTicks = 1200
        }).Action);

        // Listo para entrada tras la espera: confirma ShippingMenu aunque DailyRolloverModule esté ocupado.
        Assert.Equal(HostEventGuardActionKind.ConfirmShippingMenu, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            IsRolloverBusy = true,
            ActiveMenuKind = HostBlockingMenuKind.ShippingMenu,
            CanShippingMenuReceiveInput = true,
            StuckTicks = 300, DelayTicks = 300, HardEventTimeoutTicks = 1200
        }).Action);

        // Otros menús siguen ignorados mientras el rollover está ocupado.
        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            IsRolloverBusy = true,
            ActiveMenuKind = HostBlockingMenuKind.DialogueBox,
            StuckTicks = 1000, DelayTicks = 300, HardEventTimeoutTicks = 1200
        }).Action);
    }

    [Fact]
    public void ShippingMenu_RespectsHumanHostAutoResolveToggleAndRenderLeases()
    {
        // Anfitrión humano o auto-resolve desactivado: nunca interfiere.
        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = false, AutoResolveEnabled = true,
            IsRolloverBusy = true, ActiveMenuKind = HostBlockingMenuKind.ShippingMenu, CanShippingMenuReceiveInput = true,
            StuckTicks = 1500, DelayTicks = 300, HardEventTimeoutTicks = 1200
        }).Action);

        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = false,
            IsRolloverBusy = true, ActiveMenuKind = HostBlockingMenuKind.ShippingMenu, CanShippingMenuReceiveInput = true,
            StuckTicks = 1500, DelayTicks = 300, HardEventTimeoutTicks = 1200
        }).Action);

        // Con render lease sin AgentHost: no interfiere.
        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            AgentHostEnabled = false, HasActiveRenderLease = true,
            IsRolloverBusy = true, ActiveMenuKind = HostBlockingMenuKind.ShippingMenu, CanShippingMenuReceiveInput = true,
            StuckTicks = 1500, DelayTicks = 300, HardEventTimeoutTicks = 1200, RenderLeaseVanillaEventTimeoutTicks = 1200
        }).Action);

        // En AgentHost con render lease: respeta RenderLeaseVanillaEventTimeoutTicks y exige CanShippingMenuReceiveInput.
        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            AgentHostEnabled = true, HasActiveRenderLease = true,
            IsRolloverBusy = true, ActiveMenuKind = HostBlockingMenuKind.ShippingMenu, CanShippingMenuReceiveInput = true,
            StuckTicks = 1199, DelayTicks = 300, HardEventTimeoutTicks = 1200, RenderLeaseVanillaEventTimeoutTicks = 1200
        }).Action);

        Assert.Equal(HostEventGuardActionKind.None, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            AgentHostEnabled = true, HasActiveRenderLease = true,
            IsRolloverBusy = true, ActiveMenuKind = HostBlockingMenuKind.ShippingMenu, CanShippingMenuReceiveInput = false,
            StuckTicks = 1200, DelayTicks = 300, HardEventTimeoutTicks = 1200, RenderLeaseVanillaEventTimeoutTicks = 1200
        }).Action);

        Assert.Equal(HostEventGuardActionKind.ConfirmShippingMenu, HostEventGuardLogic.Decide(new HostEventGuardInput
        {
            IsMainPlayer = true, IsWorldReady = true, IsUnattendedHost = true, AutoResolveEnabled = true,
            AgentHostEnabled = true, HasActiveRenderLease = true,
            IsRolloverBusy = true, ActiveMenuKind = HostBlockingMenuKind.ShippingMenu, CanShippingMenuReceiveInput = true,
            StuckTicks = 1200, DelayTicks = 300, HardEventTimeoutTicks = 1200, RenderLeaseVanillaEventTimeoutTicks = 1200
        }).Action);
    }
}
