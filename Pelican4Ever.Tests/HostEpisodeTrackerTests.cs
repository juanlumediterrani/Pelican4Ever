using Pelican4Ever.Core.Server;
using Xunit;

namespace Pelican4Ever.Tests;

public class HostEpisodeTrackerTests
{
    private static HostEpisodeObservation FarmEvent(
        long nowMs,
        string phase = "p1",
        int menuInstance = 1,
        int behavior = 4,
        bool preMessage = true,
        bool waitingForInput = false,
        bool animating = false,
        bool fading = false,
        bool saving = false,
        bool playerChoice = false,
        bool external = false,
        bool relay = false,
        bool renderLease = false,
        bool rollover = false,
        HostAffectedCapability capability = HostAffectedCapability.Admission)
        => new()
        {
            Active = true,
            Source = HostEpisodeSource.FarmEvent,
            EventTypeName = "SoundInTheNightEvent",
            MenuInstanceId = menuInstance,
            MenuKind = HostBlockingMenuKind.DialogueBox,
            PhaseKey = phase,
            NightEventBehavior = behavior,
            IsPreMessageDelay = preMessage,
            WaitingForInput = waitingForInput,
            IsAnimating = animating,
            IsFading = fading,
            IsSaving = saving,
            RequiresPlayerChoice = playerChoice,
            OwnedByExternalMod = external,
            OwnedByRelay = relay,
            HasActiveRenderLease = renderLease,
            IsRolloverBusy = rollover,
            Capability = capability,
            MonotonicNowMs = nowMs
        };

    [Fact]
    public void FarmEventWithoutCurrentEventOrEventUp_IsTrackedAsEpisode_TASK2705()
    {
        var tracker = new HostEpisodeTracker();
        HostEpisodeDiagnostic diagnostic = tracker.Observe(FarmEvent(0), delayMs: 5000);

        Assert.True(diagnostic.Active);
        Assert.Equal(HostEpisodeSource.FarmEvent, diagnostic.Source);
        Assert.Equal(HostNightEventKind.Earthquake, diagnostic.NightEventKind);
        Assert.Equal(HostEpisodeWaitKind.PreMessageDelay, diagnostic.WaitKind);
        Assert.False(diagnostic.AttemptDue);
        Assert.Equal(HostAffectedCapability.Admission, diagnostic.Capability);
    }

    [Fact]
    public void InputWait_ProducesAtMostOneAttemptPerWaitState_TASK2705()
    {
        var tracker = new HostEpisodeTracker();

        Assert.False(tracker.Observe(FarmEvent(0, preMessage: false, waitingForInput: true), 2000).AttemptDue);
        Assert.False(tracker.Observe(FarmEvent(1000, preMessage: false, waitingForInput: true), 2000).AttemptDue);

        HostEpisodeDiagnostic due = tracker.Observe(FarmEvent(2000, preMessage: false, waitingForInput: true), 2000);
        Assert.True(due.AttemptDue);
        Assert.False(due.AttemptIssued);

        tracker.MarkAttemptIssued();

        HostEpisodeDiagnostic after = tracker.Observe(FarmEvent(9000, preMessage: false, waitingForInput: true), 2000);
        Assert.False(after.AttemptDue);
        Assert.True(after.AttemptIssued);
        Assert.Equal(1, after.Attempts);
    }

    [Fact]
    public void PhaseChange_ResetsAttemptAndRestartsDeadline_TASK2705()
    {
        var tracker = new HostEpisodeTracker();
        tracker.Observe(FarmEvent(0, phase: "p1", preMessage: false, waitingForInput: true), 2000);
        Assert.True(tracker.Observe(FarmEvent(2000, phase: "p1", preMessage: false, waitingForInput: true), 2000).AttemptDue);
        tracker.MarkAttemptIssued();

        HostEpisodeDiagnostic progressed = tracker.Observe(
            FarmEvent(3000, phase: "p2", menuInstance: 2, preMessage: false, waitingForInput: true),
            2000);
        Assert.False(progressed.AttemptDue);
        Assert.Equal(0, progressed.ProgressAgeMs);

        Assert.True(tracker.Observe(
            FarmEvent(5000, phase: "p2", menuInstance: 2, preMessage: false, waitingForInput: true),
            2000).AttemptDue);
    }

    [Fact]
    public void LowFps_DeadlineUsesMonotonicTimeNotTickCount_TASK2705()
    {
        var tracker = new HostEpisodeTracker();
        tracker.Observe(FarmEvent(0, preMessage: false, waitingForInput: true), 2000);

        // Solo dos observaciones separadas 5 s: el plazo vence por tiempo, no por número de ticks.
        HostEpisodeDiagnostic diagnostic = tracker.Observe(
            FarmEvent(5000, preMessage: false, waitingForInput: true),
            2000);
        Assert.True(diagnostic.AttemptDue);
    }

    [Fact]
    public void ReplacedMenu_CountsAsProgress_TASK2705()
    {
        var tracker = new HostEpisodeTracker();
        tracker.Observe(FarmEvent(0, menuInstance: 1, preMessage: false, waitingForInput: true), 2000);
        Assert.True(tracker.Observe(FarmEvent(2000, menuInstance: 1, preMessage: false, waitingForInput: true), 2000).AttemptDue);
        tracker.MarkAttemptIssued();

        HostEpisodeDiagnostic replaced = tracker.Observe(
            FarmEvent(2100, menuInstance: 2, preMessage: false, waitingForInput: true),
            2000);
        Assert.False(replaced.AttemptDue);
        Assert.Equal(0, replaced.ProgressAgeMs);

        Assert.True(tracker.Observe(
            FarmEvent(4100, menuInstance: 2, preMessage: false, waitingForInput: true),
            2000).AttemptDue);
    }

    [Fact]
    public void UnknownBlock_IsDiagnosedWithoutAttempt_TASK2705()
    {
        var tracker = new HostEpisodeTracker();
        tracker.Observe(FarmEvent(0, preMessage: false), 1000);
        HostEpisodeDiagnostic diagnostic = tracker.Observe(FarmEvent(1000, preMessage: false), 1000);

        Assert.Equal(HostEpisodeWaitKind.Unknown, diagnostic.WaitKind);
        Assert.True(diagnostic.Escalated);
        Assert.False(diagnostic.AttemptDue);
        Assert.Equal(HostEpisodeStatus.Diagnosed, diagnostic.Status);
    }

    [Fact]
    public void ExternalOwner_IsDiagnosedWithoutAttempt_TASK2705()
    {
        var tracker = new HostEpisodeTracker();
        tracker.Observe(FarmEvent(0, external: true), 1000);
        HostEpisodeDiagnostic diagnostic = tracker.Observe(FarmEvent(1000, external: true), 1000);

        Assert.Equal(HostEpisodeWaitKind.ExternalOwner, diagnostic.WaitKind);
        Assert.True(diagnostic.Escalated);
        Assert.False(diagnostic.AttemptDue);
    }

    [Fact]
    public void RenderLease_IsNotAnInputWait_TASK2705()
    {
        var tracker = new HostEpisodeTracker();
        tracker.Observe(FarmEvent(0, renderLease: true, waitingForInput: true), 1000);
        HostEpisodeDiagnostic diagnostic = tracker.Observe(
            FarmEvent(5000, renderLease: true, waitingForInput: true),
            1000);

        Assert.Equal(HostEpisodeWaitKind.RenderLease, diagnostic.WaitKind);
        Assert.False(diagnostic.AttemptDue);
    }

    [Fact]
    public void SavingAndFading_AreNotInputWaits_TASK2705()
    {
        var tracker = new HostEpisodeTracker();
        tracker.Observe(FarmEvent(0, saving: true, waitingForInput: true), 1000);
        Assert.Equal(HostEpisodeWaitKind.Saving, tracker.Observe(FarmEvent(5000, saving: true, waitingForInput: true), 1000).WaitKind);

        tracker.Reset();
        tracker.Observe(FarmEvent(0, fading: true, waitingForInput: true), 1000);
        Assert.Equal(HostEpisodeWaitKind.Fade, tracker.Observe(FarmEvent(5000, fading: true, waitingForInput: true), 1000).WaitKind);
    }

    [Fact]
    public void RolloverWait_IsNotAttemptedOutsideShippingFlow_TASK2705()
    {
        var tracker = new HostEpisodeTracker();
        tracker.Observe(FarmEvent(0, rollover: true, waitingForInput: true), 1000);
        HostEpisodeDiagnostic diagnostic = tracker.Observe(
            FarmEvent(5000, rollover: true, waitingForInput: true),
            1000);

        Assert.Equal(HostEpisodeWaitKind.Rollover, diagnostic.WaitKind);
        Assert.False(diagnostic.AttemptDue);
        Assert.True(diagnostic.Escalated);
    }

    [Fact]
    public void ProtectedWait_DoesNotRetryUntilProgress_TASK2707()
    {
        var tracker = new HostEpisodeTracker();
        tracker.Observe(FarmEvent(0, preMessage: false, waitingForInput: true), 1000);
        Assert.True(tracker.Observe(FarmEvent(1000, preMessage: false, waitingForInput: true), 1000).AttemptDue);

        tracker.MarkProtected();

        HostEpisodeDiagnostic after = tracker.Observe(FarmEvent(5000, preMessage: false, waitingForInput: true), 1000);
        Assert.False(after.AttemptDue);
        Assert.True(after.Protected);
        Assert.True(after.Escalated);
        Assert.Equal(HostEpisodeStatus.Diagnosed, after.Status);

        HostEpisodeDiagnostic progressed = tracker.Observe(
            FarmEvent(6000, phase: "p2", preMessage: false, waitingForInput: true),
            1000);
        Assert.Equal(0, progressed.ProgressAgeMs);
        Assert.False(progressed.Protected);
    }

    [Fact]
    public void Recovery_ReportsAffectedCapability_TASK2705()
    {
        var tracker = new HostEpisodeTracker();
        tracker.Observe(FarmEvent(0, capability: HostAffectedCapability.Save), 1000);

        HostEpisodeDiagnostic recovered = tracker.Observe(
            new HostEpisodeObservation { Active = false, MonotonicNowMs = 1500 },
            1000);

        Assert.True(recovered.Recovered);
        Assert.False(recovered.Active);
        Assert.Equal(HostAffectedCapability.Save, recovered.Capability);
        Assert.Equal(HostEpisodeStatus.Recovered, recovered.Status);

        // Tras recuperar, un nuevo episodio arranca con contadores limpios.
        HostEpisodeDiagnostic next = tracker.Observe(FarmEvent(2000), 1000);
        Assert.True(next.Active);
        Assert.Equal(0, next.Attempts);
    }

    [Fact]
    public void NightEventCatalog_MapsNativeBehaviorValues()
    {
        Assert.Equal(HostNightEventKind.StrangeCapsule, HostNightEventCatalog.Classify(0));
        Assert.Equal(HostNightEventKind.Meteorite, HostNightEventCatalog.Classify(1));
        Assert.Equal(HostNightEventKind.AnimalAttack, HostNightEventCatalog.Classify(2));
        Assert.Equal(HostNightEventKind.Owl, HostNightEventCatalog.Classify(3));
        Assert.Equal(HostNightEventKind.Earthquake, HostNightEventCatalog.Classify(4));
        Assert.Equal(HostNightEventKind.RaccoonStump, HostNightEventCatalog.Classify(5));
        Assert.Equal(HostNightEventKind.Unknown, HostNightEventCatalog.Classify(99));
        Assert.Equal(HostNightEventKind.None, HostNightEventCatalog.Classify(-1));

        Assert.True(HostNightEventCatalog.HasMessage(HostNightEventKind.Earthquake));
        Assert.True(HostNightEventCatalog.HasMessage(HostNightEventKind.RaccoonStump));
        Assert.False(HostNightEventCatalog.HasMessage(HostNightEventKind.Owl));
        Assert.False(HostNightEventCatalog.HasMessage(HostNightEventKind.AnimalAttack));
    }
}
