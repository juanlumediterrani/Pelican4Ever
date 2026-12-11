using System;

namespace Pelican4Ever.Core.Server
{
    /// <summary>
    /// Variante nativa de <c>SoundInTheNightEvent</c> (constantes públicas de Stardew 1.6).
    /// Se clasifica por el entero sincronizado <c>behavior</c>, nunca por el texto localizado del aviso.
    /// </summary>
    public enum HostNightEventKind
    {
        None = -1,
        StrangeCapsule = 0,
        Meteorite = 1,
        AnimalAttack = 2,
        Owl = 3,
        Earthquake = 4,
        RaccoonStump = 5,
        Unknown = 6
    }

    /// <summary>Catálogo puro de las variantes nocturnas que el host puede tener cacheadas en <c>Game1.farmEvent</c>.</summary>
    public static class HostNightEventCatalog
    {
        public static HostNightEventKind Classify(int behavior) => behavior switch
        {
            0 => HostNightEventKind.StrangeCapsule,
            1 => HostNightEventKind.Meteorite,
            2 => HostNightEventKind.AnimalAttack,
            3 => HostNightEventKind.Owl,
            4 => HostNightEventKind.Earthquake,
            5 => HostNightEventKind.RaccoonStump,
            < 0 => HostNightEventKind.None,
            _ => HostNightEventKind.Unknown
        };

        /// <summary>Variantes que muestran un aviso y esperan su callback <c>afterDialogues</c>.</summary>
        public static bool HasMessage(HostNightEventKind kind) => kind
            is HostNightEventKind.StrangeCapsule
            or HostNightEventKind.Meteorite
            or HostNightEventKind.Earthquake
            or HostNightEventKind.RaccoonStump;
    }

    /// <summary>Dónde está el estado que mantiene bloqueado al host.</summary>
    public enum HostEpisodeSource
    {
        None = 0,
        CurrentEvent = 1,
        FarmEvent = 2,
        MenuOnly = 3
    }

    /// <summary>Qué está esperando el episodio en este momento.</summary>
    public enum HostEpisodeWaitKind
    {
        None = 0,
        /// <summary>Espera nativa previa al aviso (7 s o 14 s, fundido, sonido).</summary>
        PreMessageDelay = 1,
        /// <summary>Diálogo o menú listo para recibir entrada.</summary>
        InputWait = 2,
        /// <summary>Menú abriéndose, escribiendo texto o cerrando.</summary>
        MenuTransition = 3,
        Animation = 4,
        Fade = 5,
        Saving = 6,
        /// <summary>Pregunta que el jugador debería decidir.</summary>
        PlayerChoice = 7,
        /// <summary>El control pertenece a otro mod o al relevo de eventos.</summary>
        ExternalOwner = 8,
        /// <summary>Hay un préstamo de render activo sin permiso para resolver.</summary>
        RenderLease = 9,
        /// <summary>El rollover está ocupado y este menú no forma parte de su flujo.</summary>
        Rollover = 10,
        Unknown = 11
    }

    /// <summary>Capacidad del host que el episodio impide usar.</summary>
    public enum HostAffectedCapability
    {
        None = 0,
        Admission = 1,
        Save = 2,
        Rollover = 3,
        HostControl = 4
    }

    /// <summary>Resultado acumulado del episodio para diagnóstico.</summary>
    public enum HostEpisodeStatus
    {
        None = 0,
        Waiting = 1,
        Attempted = 2,
        Diagnosed = 3,
        Recovered = 4
    }

    /// <summary>
    /// Observación de un único tick del hilo del juego. Todos los campos se leen del estado nativo
    /// (instancia de evento, instancia de menú, fase, variante) o de señales de control del host.
    /// </summary>
    public sealed class HostEpisodeObservation
    {
        public bool Active { get; init; }
        public HostEpisodeSource Source { get; init; }
        public string EventTypeName { get; init; } = string.Empty;
        public string EventId { get; init; } = string.Empty;
        public int MenuInstanceId { get; init; }
        public HostBlockingMenuKind MenuKind { get; init; }
        public string PhaseKey { get; init; } = string.Empty;
        public int NightEventBehavior { get; init; } = -1;
        public bool IsPreMessageDelay { get; init; }
        public bool WaitingForInput { get; init; }
        public bool IsAnimating { get; init; }
        public bool IsFading { get; init; }
        public bool IsSaving { get; init; }
        public bool RequiresPlayerChoice { get; init; }
        public bool OwnedByExternalMod { get; init; }
        public bool OwnedByRelay { get; init; }
        public bool HasActiveRenderLease { get; init; }
        public bool IsRolloverBusy { get; init; }
        public HostAffectedCapability Capability { get; init; }
        /// <summary>Reloj monotónico en milisegundos (nunca la hora del juego).</summary>
        public long MonotonicNowMs { get; init; }
    }

    /// <summary>Instantánea del episodio tras aplicar la política de progreso y plazos.</summary>
    public sealed class HostEpisodeDiagnostic
    {
        public bool Active { get; init; }
        public string EpisodeKey { get; init; } = string.Empty;
        public HostEpisodeSource Source { get; init; }
        public HostEpisodeWaitKind WaitKind { get; init; }
        public HostAffectedCapability Capability { get; init; }
        public HostEpisodeStatus Status { get; init; }
        public HostNightEventKind NightEventKind { get; init; } = HostNightEventKind.None;
        public long ProgressAgeMs { get; init; }
        /// <summary>El episodio admite una acción nativa y el plazo desde el último progreso ha vencido.</summary>
        public bool AttemptDue { get; init; }
        public bool AttemptIssued { get; init; }
        public int Attempts { get; init; }
        /// <summary>La espera quedó protegida: venció el plazo pero la política no autorizó ninguna acción.</summary>
        public bool Protected { get; init; }
        /// <summary>El caso no tiene una acción autorizada: se diagnostica y se escala sin actuar.</summary>
        public bool Escalated { get; init; }
        public bool Recovered { get; init; }
    }

    /// <summary>
    /// Sigue la identidad y el progreso de un episodio bloqueante para que el guardia actúe como mucho
    /// una vez por estado de espera y nunca durante animaciones, fundidos, guardados o esperas ajenas.
    /// La identidad se compone de estado nativo (tipo, id, instancia de menú y fase), sin texto localizado.
    /// </summary>
    public sealed class HostEpisodeTracker
    {
        private bool active;
        private string episodeKey = string.Empty;
        private string phaseKey = string.Empty;
        private int menuInstanceId;
        private HostEpisodeWaitKind waitKind;
        private HostAffectedCapability capability;
        private HostNightEventKind nightEventKind = HostNightEventKind.None;
        private HostEpisodeSource source;
        private long lastProgressMs;
        private bool attemptIssued;
        private bool protectedWait;
        private bool escalated;
        private int attempts;

        public void Reset()
        {
            active = false;
            episodeKey = string.Empty;
            phaseKey = string.Empty;
            menuInstanceId = 0;
            waitKind = HostEpisodeWaitKind.None;
            capability = HostAffectedCapability.None;
            nightEventKind = HostNightEventKind.None;
            source = HostEpisodeSource.None;
            lastProgressMs = 0;
            attemptIssued = false;
            protectedWait = false;
            escalated = false;
            attempts = 0;
        }

        /// <summary>Registra que el guardia ejecutó la acción permitida para el estado de espera actual.</summary>
        public void MarkAttemptIssued()
        {
            if (!active || attemptIssued || protectedWait)
                return;

            attemptIssued = true;
            attempts++;
        }

        /// <summary>
        /// El plazo venció pero la política no autorizó ninguna acción (decisión de jugador, escena ajena o
        /// menú desconocido): se protege la espera para no reintentar hasta observar progreso y se diagnostica.
        /// </summary>
        public void MarkProtected()
        {
            if (!active || attemptIssued || protectedWait)
                return;

            protectedWait = true;
            escalated = true;
        }

        public HostEpisodeDiagnostic Observe(HostEpisodeObservation observation, int delayMs)
        {
            if (observation == null)
                throw new ArgumentNullException(nameof(observation));

            delayMs = Math.Max(1, delayMs);

            if (!observation.Active)
            {
                if (!active)
                    return new HostEpisodeDiagnostic { Status = HostEpisodeStatus.None };

                var recovered = new HostEpisodeDiagnostic
                {
                    Active = false,
                    EpisodeKey = episodeKey,
                    Source = source,
                    WaitKind = HostEpisodeWaitKind.None,
                    Capability = capability,
                    Status = HostEpisodeStatus.Recovered,
                    NightEventKind = nightEventKind,
                    Attempts = attempts,
                    AttemptIssued = attemptIssued,
                    Recovered = true
                };
                Reset();
                return recovered;
            }

            string key = BuildEpisodeKey(observation);
            bool identityChanged = !active || !string.Equals(key, episodeKey, StringComparison.Ordinal);
            HostEpisodeWaitKind newWaitKind = ClassifyWaitKind(observation);

            bool progressed = identityChanged
                || !string.Equals(observation.PhaseKey, phaseKey, StringComparison.Ordinal)
                || observation.MenuInstanceId != menuInstanceId
                || newWaitKind != waitKind;

            if (identityChanged)
            {
                active = true;
                episodeKey = key;
                source = observation.Source;
                attempts = 0;
            }

            if (progressed)
            {
                lastProgressMs = observation.MonotonicNowMs;
                phaseKey = observation.PhaseKey;
                menuInstanceId = observation.MenuInstanceId;
                waitKind = newWaitKind;
                attemptIssued = false;
                protectedWait = false;
                escalated = false;
            }

            capability = observation.Capability;
            nightEventKind = HostNightEventCatalog.Classify(observation.NightEventBehavior);

            long progressAgeMs = Math.Max(0, observation.MonotonicNowMs - lastProgressMs);
            bool attemptDue = false;
            if (progressAgeMs >= delayMs)
            {
                if (waitKind is HostEpisodeWaitKind.InputWait or HostEpisodeWaitKind.PlayerChoice)
                {
                    attemptDue = !attemptIssued && !protectedWait;
                }
                else if (waitKind is HostEpisodeWaitKind.Unknown
                    or HostEpisodeWaitKind.ExternalOwner
                    or HostEpisodeWaitKind.Rollover
                    or HostEpisodeWaitKind.MenuTransition)
                {
                    escalated = true;
                }
            }

            HostEpisodeStatus status = progressAgeMs < delayMs
                ? HostEpisodeStatus.Waiting
                : protectedWait
                    ? HostEpisodeStatus.Diagnosed
                    : attemptIssued
                        ? HostEpisodeStatus.Attempted
                        : escalated
                            ? HostEpisodeStatus.Diagnosed
                            : HostEpisodeStatus.Waiting;

            return new HostEpisodeDiagnostic
            {
                Active = true,
                EpisodeKey = episodeKey,
                Source = source,
                WaitKind = waitKind,
                Capability = capability,
                Status = status,
                NightEventKind = nightEventKind,
                ProgressAgeMs = progressAgeMs,
                AttemptDue = attemptDue,
                AttemptIssued = attemptIssued,
                Attempts = attempts,
                Protected = protectedWait,
                Escalated = escalated
            };
        }

        private static string BuildEpisodeKey(HostEpisodeObservation observation)
        {
            string owner = observation.Source switch
            {
                HostEpisodeSource.FarmEvent => observation.EventTypeName,
                HostEpisodeSource.CurrentEvent => observation.EventTypeName + ":" + observation.EventId,
                HostEpisodeSource.MenuOnly => "Menu:" + observation.MenuKind,
                _ => "None"
            };
            return observation.Source + "|" + owner;
        }

        private static HostEpisodeWaitKind ClassifyWaitKind(HostEpisodeObservation observation)
        {
            if (!observation.Active)
                return HostEpisodeWaitKind.None;
            if (observation.OwnedByRelay)
                return HostEpisodeWaitKind.ExternalOwner;
            if (observation.OwnedByExternalMod)
                return HostEpisodeWaitKind.ExternalOwner;
            if (observation.IsSaving)
                return HostEpisodeWaitKind.Saving;
            if (observation.IsRolloverBusy && observation.MenuKind != HostBlockingMenuKind.ShippingMenu)
                return HostEpisodeWaitKind.Rollover;
            if (observation.HasActiveRenderLease)
                return HostEpisodeWaitKind.RenderLease;
            if (observation.IsFading)
                return HostEpisodeWaitKind.Fade;
            if (observation.IsPreMessageDelay)
                return HostEpisodeWaitKind.PreMessageDelay;
            if (observation.RequiresPlayerChoice)
                return HostEpisodeWaitKind.PlayerChoice;
            if (observation.IsAnimating)
                return HostEpisodeWaitKind.Animation;
            if (observation.WaitingForInput)
                return HostEpisodeWaitKind.InputWait;
            return HostEpisodeWaitKind.Unknown;
        }
    }
}
