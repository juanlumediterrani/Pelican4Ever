using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Xna.Framework;
using Pelican4Ever.Core.Admin;
using Pelican4Ever.Core.Economy;
using Pelican4Ever.Core.Players;
using Pelican4Ever.Core.Security;
using Pelican4Ever.Core.Time;
using Pelican4Ever.Framework;
using Pelican4Ever.Models;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
// Aliases para los DTOs de mapa sin ambigüedad con xTile
using MapTileKind      = Pelican4Ever.Core.Admin.MapTileKind;
using MapPlayerMarker  = Pelican4Ever.Core.Admin.MapPlayerMarker;
using MapWarpInfo      = Pelican4Ever.Core.Admin.MapWarpInfo;

namespace Pelican4Ever.Modules
{
    /// <summary>
    /// Servidor HTTP local para la API REST de administración, el panel web y la API de anfitrión v1
    /// (TASK-801 a TASK-804). Es opcional: no arranca hasta configurar un token propio, y Pelican 4Ever
    /// funciona igual sin ella. Cualquier herramienta de operación puede usarla; el anfitrión agente de
    /// Stardew Voyager es solo uno de sus clientes posibles.
    /// </summary>
    public sealed class AdminApiModule : IModule
    {
        private static ModContext? context;
        private HttpListener? listener;
        private Thread? listenerThread;
        private volatile bool isRunning;

        /// <summary>Cola segura para ejecutar toda acción de la API en el hilo principal del juego (<c>UpdateTicked</c>) (TASK-803).</summary>
        public static MainThreadActionQueue ActionQueue { get; } = new();

        /// <summary>Registro de sucesos de solo añadir (<c>GET /api/v1/host/events?since=N</c>) (TASK-803).</summary>
        public static HostEventLog EventLog { get; } = new();

        /// <summary>Coordinador de reinicio controlado del servidor (<c>p4e_safe_restart</c> y <c>POST /api/v1/host/restart</c>) (TASK-804).</summary>
        public static SafeRestartCoordinator RestartCoordinator { get; } = new();

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        public string Name => "AdminApi";

        public ModuleSide Side => ModuleSide.Host;

        public void Register(ModContext ctx)
        {
            context = ctx;

            ctx.RawHelper.Events.GameLoop.GameLaunched += (_, _) => StartServer();
            ctx.RawHelper.Events.GameLoop.SaveLoaded += OnSaveLoaded;
            ctx.RawHelper.Events.GameLoop.ReturnedToTitle += OnReturnedToTitle;
            ctx.RawHelper.Events.GameLoop.UpdateTicked += OnUpdateTicked;

            ctx.AddCommand(
                "p4e_safe_restart",
                "Programa o cancela un reinicio controlado del servidor (TASK-804 / TASK-1608). Uso: p4e_safe_restart [motivo] [--immediate] [--after-checkpoint] [--minutes N] [--cancel]",
                OnConsoleSafeRestart);
        }

        private void OnSaveLoaded(object? sender, SaveLoadedEventArgs e)
        {
            if (!Context.IsMainPlayer)
            {
                StopServer();
                return;
            }

            StartServer();
        }

        private void OnReturnedToTitle(object? sender, ReturnedToTitleEventArgs e)
        {
            ActionQueue.ClearPending();
            // Mantener el servidor HTTP activo en pantalla de título y Lockdown para que /api/v1/host/health siga respondiendo.
            StartServer();
        }

        private void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
        {
            if (!Context.IsMainPlayer)
                return;

            ActionQueue.Drain();

            if (Context.IsWorldReady &&
                RestartCoordinator.ConsumeIfImmediateTimerElapsed(DateTimeOffset.UtcNow, out SafeRestartStatusDto? triggered) &&
                triggered != null)
            {
                CheckpointModule.RunBeforeImmediateRestart(() => ExecuteControlledRestart(triggered));
            }
        }

        /// <summary>
        /// Invocado desde <see cref="DailyRolloverModule"/> (<paramref name="isCheckpoint"/> = false) o
        /// <see cref="CheckpointModule"/> (<paramref name="isCheckpoint"/> = true) justo tras completarse un guardado.
        /// Si había un reinicio controlado esperando ese guardado, lo ejecuta ahora (TASK-804 / TASK-1608).
        /// </summary>
        public static void NotifySaveCompleted(bool isCheckpoint = false)
        {
            if (RestartCoordinator.ConsumeOnSaveCompleted(out SafeRestartStatusDto? triggered, isCheckpoint) && triggered != null)
            {
                ExecuteControlledRestart(triggered);
            }
        }

        private static void ExecuteControlledRestart(SafeRestartStatusDto triggered)
        {
            if (context == null)
                return;

            int today = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : 0;
            int time = Context.IsWorldReady ? Game1.timeOfDay : 600;

            string msg = $"[Reinicio Controlado] Ejecutando reinicio del servidor ({triggered.Mode}). Motivo: {triggered.Reason}";
            BroadcastToAllPlayers(msg, "both");
            context.Monitor.Log($"[AdminApiModule] {msg}", LogLevel.Warn);

            EventLog.Append(
                HostEventTypes.RestartExecuted,
                today,
                time,
                msg,
                new Dictionary<string, object?>
                {
                    ["mode"] = triggered.Mode,
                    ["reason"] = triggered.Reason,
                    ["immediate"] = triggered.Immediate
                });

            // Con RestartExitsProcess el juego se cierra al llegar al título y el supervisor lo relanza con el mod
            // actual; si no, la carga automática (AutoHostSaveName) reabre la partida en este mismo proceso
            bool exitsProcess = AutoHostModule.PrepareControlledRestart();
            context.Monitor.Log($"[AdminApiModule] Reinicio controlado: {(exitsProcess ? "se cerrará el proceso" : "vuelta al título")}.", LogLevel.Info);

            DelayedAction.functionAfterDelay(() =>
            {
                Game1.ExitToTitle();
            }, 1000);
        }

        private void OnConsoleSafeRestart(string command, string[] args)
        {
            if (context == null || !Context.IsMainPlayer)
            {
                context?.Monitor.Log("[AdminApiModule] p4e_safe_restart solo está disponible en el Host con una partida cargada.", LogLevel.Warn);
                return;
            }

            bool immediate = false;
            bool restartAfterCheckpoint = false;
            bool cancel = false;
            int? warningMinutes = null;
            var reasonWords = new List<string>();

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.Equals(arg, "--immediate", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(arg, "-i", StringComparison.OrdinalIgnoreCase))
                {
                    immediate = true;
                }
                else if (string.Equals(arg, "--after-checkpoint", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(arg, "--checkpoint", StringComparison.OrdinalIgnoreCase))
                {
                    restartAfterCheckpoint = true;
                }
                else if (string.Equals(arg, "--cancel", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(arg, "-c", StringComparison.OrdinalIgnoreCase))
                {
                    cancel = true;
                }
                else if ((string.Equals(arg, "--minutes", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(arg, "-m", StringComparison.OrdinalIgnoreCase)) &&
                         i + 1 < args.Length &&
                         int.TryParse(args[i + 1], out int parsedMins))
                {
                    warningMinutes = parsedMins;
                    i++;
                }
                else
                {
                    reasonWords.Add(arg);
                }
            }

            string reason = string.Join(" ", reasonWords);
            SafeRestartStatusDto status = ApplySafeRestartOnMainThread(new HostRestartRequestDto
            {
                Reason = reason,
                Immediate = immediate,
                RestartAfterCheckpoint = restartAfterCheckpoint,
                WarningMinutes = warningMinutes,
                Cancel = cancel
            });

            context.Monitor.Log($"[AdminApiModule] {status.WarningAnnouncement}", LogLevel.Info);
        }

        private void StartServer()
        {
            if (context == null || isRunning) return;

            int port = context.Config.AdminApiPort;
            if (port <= 0) return;

            // TASK-803 Criterio 1: con el token por defecto o vacío, el módulo NO arranca y lo registra.
            if (!AdminApiLogic.IsTokenConfiguredSecurely(context.Config.AdminApiToken))
            {
                context.Monitor.Log(
                    "[AdminApiModule] SEGURIDAD: AdminApiToken está vacío o conserva el valor por defecto ('pelican4ever_secret_admin_token'). " +
                    "El servidor HTTP de administración NO arrancará hasta configurar un token único en config.json.",
                    LogLevel.Error);
                return;
            }

            try
            {
                listener = new HttpListener();
                IReadOnlyList<string> prefixes = AdminApiLogic.GetListenerPrefixes(port, context.Config.AdminApiBindAllInterfaces);
                foreach (string prefix in prefixes)
                {
                    listener.Prefixes.Add(prefix);
                }

                listener.Start();
                isRunning = true;

                listenerThread = new Thread(ListenLoop)
                {
                    IsBackground = true,
                    Name = "Pelican4Ever-AdminApi"
                };
                listenerThread.Start();

                string bindScope = context.Config.AdminApiBindAllInterfaces ? "todas las interfaces (*)" : "127.0.0.1 (solo local)";
                context.Monitor.Log($"[AdminApiModule] Servidor API v1 y Dashboard activo en http://127.0.0.1:{port}/ ({bindScope}).", LogLevel.Info);
            }
            catch (Exception ex)
            {
                context.Monitor.Log($"[AdminApiModule] Fallo al iniciar el listener HTTP en puerto {port}: {ex.Message}", LogLevel.Error);
            }
        }

        private void StopServer()
        {
            isRunning = false;
            try
            {
                listener?.Stop();
                listener?.Close();
            }
            catch { }
        }

        private void ListenLoop()
        {
            while (isRunning && listener != null && listener.IsListening)
            {
                try
                {
                    HttpListenerContext httpCtx = listener.GetContext();
                    ThreadPool.QueueUserWorkItem(_ => ProcessRequestSafe(httpCtx));
                }
                catch (HttpListenerException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (isRunning)
                    {
                        context?.Monitor.Log($"[AdminApiModule] Error en ListenLoop: {ex}", LogLevel.Warn);
                    }
                }
            }
        }

        /// <summary>
        /// Envoltorio de último recurso: corre en un hilo del pool, donde una excepción sin capturar aborta el proceso
        /// del juego entero (SIGABRT). Nada de lo que haga un cliente HTTP puede tumbar el servidor.
        /// </summary>
        private void ProcessRequestSafe(HttpListenerContext httpCtx)
        {
            try
            {
                ProcessRequest(httpCtx);
            }
            catch (Exception ex)
            {
                context?.Monitor.Log($"[AdminApiModule] Petición {httpCtx.Request.HttpMethod} {httpCtx.Request.Url?.AbsolutePath} falló: {ex.GetType().Name}: {ex.Message}", LogLevel.Warn);
                TryWriteError(httpCtx.Response, HttpStatusCode.InternalServerError, ex.Message);
            }
        }

        /// <summary>
        /// Escribe una respuesta de error si todavía se puede. Si el cliente ya se fue o la respuesta ya se envió (por
        /// ejemplo, el 411 automático de <c>HttpListener</c>), no hay nada que hacer y no debe propagarse.
        /// </summary>
        private static void TryWriteError(HttpListenerResponse res, HttpStatusCode status, string message)
        {
            try
            {
                res.StatusCode = (int)status;
                WriteJson(res, new { error = message });
            }
            catch (Exception ex) when (ex is ObjectDisposedException or HttpListenerException or InvalidOperationException or System.IO.IOException)
            {
                // Respuesta ya cerrada: el cliente ya tiene su respuesta (o se fue).
            }
        }

        private void ProcessRequest(HttpListenerContext httpCtx)
        {
            HttpListenerRequest req = httpCtx.Request;
            HttpListenerResponse res = httpCtx.Response;

            // HttpListener ya ha contestado 411 a un POST sin longitud y ha cerrado la respuesta: no ejecutar la acción.
            if (AdminApiLogic.IsMissingRequiredBodyLength(req.HttpMethod, req.Headers["Content-Length"], req.Headers["Transfer-Encoding"]))
            {
                context?.Monitor.Log($"[AdminApiModule] Descartada {req.HttpMethod} {req.Url?.AbsolutePath} sin Content-Length (411): no se ejecuta.", LogLevel.Warn);
                TryWriteError(res, HttpStatusCode.LengthRequired, "Las peticiones POST deben llevar cuerpo (aunque sea {}).");
                return;
            }

            if (req.HttpMethod == "OPTIONS")
            {
                res.StatusCode = (int)HttpStatusCode.NoContent;
                res.Close();
                return;
            }

            string rawPath = req.Url?.AbsolutePath ?? "/";
            string normPath = HostApiCatalog.NormalizePath(rawPath);
            string method = req.HttpMethod.ToUpperInvariant();

            try
            {
                if (context == null)
                {
                    res.StatusCode = (int)HttpStatusCode.ServiceUnavailable;
                    WriteJson(res, new { error = "Contexto del servidor no inicializado." });
                    return;
                }

                // TASK-803 Criterio 1: Sin token válido, GET / y cualquier /api/ responden 401.
                string? authHeader = req.Headers["Authorization"];
                string? queryToken = req.QueryString["token"];
                ApiAccessCheckResult access = AdminApiLogic.CheckAccess(normPath, authHeader, queryToken, context.Config.AdminApiToken);
                if (!access.Allowed)
                {
                    res.StatusCode = access.StatusCode;
                    WriteJson(res, new { error = access.ErrorMessage });
                    return;
                }

                // ── Endpoints de /api/v1/host/ (TASK-803 y TASK-804) ──
                if (normPath.StartsWith(HostApiCatalog.BasePath, StringComparison.OrdinalIgnoreCase))
                {
                    HandleHostV1Request(method, normPath, req, res);
                    return;
                }

                // ── Endpoints clásicos de /api/ (TASK-801) despachados en el hilo del juego ──
                if (method == "GET" && normPath == "/api/status")
                {
                    ServerStatusDto status = ExecuteOnGameThread(BuildLegacyStatusDto);
                    WriteJson(res, status);
                }
                else if (method == "POST" && normPath == "/api/rollover")
                {
                    ExecuteOnGameThread(() =>
                    {
                        DailyRolloverModule.TriggerRolloverManual();
                        return true;
                    }, TimeSpan.FromSeconds(120));
                    WriteJson(res, new { success = true, message = "Rollover diario activado con éxito en el hilo principal." });
                }
                else if (method == "POST" && normPath == "/api/mines/reset")
                {
                    ExecuteOnGameThread(() =>
                    {
                        EconomyModule.TriggerMineResetManual();
                        return true;
                    });
                    WriteJson(res, new { success = true, message = "Regeneración de pisos mineros desocupados completada en el hilo principal." });
                }
                else if (method == "POST" && normPath == "/api/festival/reschedule")
                {
                    HandleFestivalReschedule(req, res);
                }
                else
                {
                    res.StatusCode = (int)HttpStatusCode.NotFound;
                    WriteJson(res, new { error = "Not found" });
                }
            }
            catch (Exception ex)
            {
                TryWriteError(res, HttpStatusCode.InternalServerError, ex.Message);
            }
        }

        private void HandleHostV1Request(string method, string normPath, HttpListenerRequest req, HttpListenerResponse res)
        {
            HostApiRouteSpec? route = HostApiCatalog.MatchRoute(method, normPath);
            if (route == null)
            {
                res.StatusCode = (int)HttpStatusCode.NotFound;
                WriteJson(res, new { error = $"Ruta no encontrada en /api/v1/host: {method} {normPath}" });
                return;
            }

            switch ($"{route.Method} {route.Path}")
            {
                case "GET /api/v1/host/clock":
                {
                    HostClockDto dto = ExecuteOnGameThread(BuildHostClockDto);
                    WriteJson(res, dto);
                    break;
                }

                case "GET /api/v1/host/players":
                {
                    HostPlayersResponseDto dto = ExecuteOnGameThread(BuildHostPlayersDto);
                    WriteJson(res, dto);
                    break;
                }

                case "GET /api/v1/host/festival":
                {
                    HostFestivalDto dto = ExecuteOnGameThread(FestivalParticipationModule.GetHostFestivalSnapshot);
                    WriteJson(res, dto);
                    break;
                }

                case "GET /api/v1/host/probation":
                {
                    HostProbationResponseDto dto = ExecuteOnGameThread(BuildHostProbationDto);
                    WriteJson(res, dto);
                    break;
                }

                case "GET /api/v1/host/health":
                {
                    // Lectura directa de instantánea atómica fuera de MainThreadActionQueue (ADR-0010, TASK-2503, TASK-2701).
                    HostHealthDto dto = context!.HealthTracker.BuildDto();
                    (bool blockingEvent, string? activeMenu) = HeadlessEventGuardModule.GetBlockingStateSnapshot();
                    dto.BlockingEventActive = blockingEvent;
                    dto.ActiveMenuName = activeMenu;
                    var episode = HeadlessEventGuardModule.GetEpisodeSnapshot();
                    if (episode != null)
                    {
                        var policy = HeadlessEventGuardModule.GetPolicySnapshot();
                        dto.BlockingEpisode = new HostBlockingEpisodeDto
                        {
                            Active = episode.Active,
                            HostMode = policy.HostMode,
                            Source = episode.Source.ToString(),
                            WaitKind = episode.WaitKind.ToString(),
                            Capability = episode.Capability.ToString(),
                            Status = episode.Status.ToString(),
                            NightEvent = episode.NightEventKind.ToString(),
                            Disposition = policy.Disposition,
                            RuleId = policy.RuleId,
                            SheetSource = policy.SheetSource,
                            SheetError = policy.SheetError,
                            TimeoutMs = policy.TimeoutMs,
                            ProgressAgeMs = episode.ProgressAgeMs,
                            Attempts = episode.Attempts,
                            AttemptIssued = episode.AttemptIssued,
                            Protected = episode.Protected,
                            Escalated = episode.Escalated
                        };
                    }
                    WriteJson(res, dto);
                    break;
                }

                case "GET /api/v1/host/concurrency":
                {
                    int historyCount = 0;
                    if (int.TryParse(req.QueryString["history"], out int parsedHistory))
                        historyCount = Math.Clamp(parsedHistory, 0, 180);

                    HostConcurrencyStatusDto dto = ExecuteOnGameThread(() => BuildHostConcurrencyDto(historyCount));
                    WriteJson(res, dto);
                    break;
                }

                case "POST /api/v1/host/concurrency":
                {
                    HostConcurrencyControlRequestDto? body = ReadJsonBody<HostConcurrencyControlRequestDto>(req);
                    string action = (body?.Action ?? string.Empty).Trim().ToLowerInvariant();
                    if (action is not ("on" or "off" or "reset"))
                    {
                        res.StatusCode = (int)HttpStatusCode.BadRequest;
                        WriteJson(res, new HostActionResultDto
                        {
                            Ok = false,
                            Message = "El campo 'action' debe ser 'on', 'off' o 'reset'."
                        });
                        return;
                    }

                    MainThreadExecutionResult<string> result = ExecuteWithThreadInfoOnGameThread(() =>
                    {
                        switch (action)
                        {
                            case "on":
                                ConcurrencyMetricsTracker.SetEnabled(true);
                                return "Instrumentación de concurrencia activada.";
                            case "off":
                                ConcurrencyMetricsTracker.SetEnabled(false);
                                return "Instrumentación de concurrencia desactivada.";
                            default:
                                ConcurrencyMetricsTracker.Reset();
                                return "Contadores y ventanas de instrumentación reiniciados.";
                        }
                    });

                    WriteJson(res, new HostActionResultDto
                    {
                        Ok = true,
                        Message = result.Value,
                        ExecutedOnThreadId = result.ExecutedOnThreadId
                    });
                    break;
                }

                case "POST /api/v1/host/festival/start":
                {
                    MainThreadExecutionResult<(bool Started, string Message, long? EventId)> result =
                        ExecuteWithThreadInfoOnGameThread(FestivalParticipationModule.StartRunFromHostApi);

                    WriteJson(res, new HostActionResultDto
                    {
                        Ok = result.Value.Started,
                        Message = result.Value.Message,
                        ExecutedOnThreadId = result.ExecutedOnThreadId,
                        EventId = result.Value.EventId
                    });
                    break;
                }

                case "POST /api/v1/host/festival/ceremony":
                {
                    MainThreadExecutionResult<(bool Started, string Message, long? EventId)> result =
                        ExecuteWithThreadInfoOnGameThread(FestivalParticipationModule.StartCeremonyFromHostApi);

                    WriteJson(res, new HostActionResultDto
                    {
                        Ok = result.Value.Started,
                        Message = result.Value.Message,
                        ExecutedOnThreadId = result.ExecutedOnThreadId,
                        EventId = result.Value.EventId
                    });
                    break;
                }

                case "POST /api/v1/host/announce":
                {
                    HostAnnounceRequestDto? body = ReadJsonBody<HostAnnounceRequestDto>(req);
                    if (body == null || string.IsNullOrWhiteSpace(body.Message))
                    {
                        res.StatusCode = (int)HttpStatusCode.BadRequest;
                        WriteJson(res, new { error = "El campo 'message' es obligatorio." });
                        return;
                    }

                    MainThreadExecutionResult<long> result = ExecuteWithThreadInfoOnGameThread(() =>
                    {
                        BroadcastToAllPlayers(body.Message, body.Channel);
                        int today = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : 0;
                        int time = Context.IsWorldReady ? Game1.timeOfDay : 600;
                        HostEventEntry evt = EventLog.Append(
                            HostEventTypes.HostAnnouncement,
                            today,
                            time,
                            $"Anuncio emitido ({body.Channel}): {body.Message}",
                            new Dictionary<string, object?>
                            {
                                ["message"] = body.Message,
                                ["channel"] = body.Channel
                            });
                        return evt.Id;
                    });

                    WriteJson(res, new HostActionResultDto
                    {
                        Ok = true,
                        Message = $"Anuncio emitido ({body.Channel}).",
                        ExecutedOnThreadId = result.ExecutedOnThreadId,
                        EventId = result.Value
                    });
                    break;
                }

                case "POST /api/v1/host/chat":
                {
                    HostChatRequestDto? body = ReadJsonBody<HostChatRequestDto>(req);
                    if (body == null || string.IsNullOrWhiteSpace(body.Message))
                    {
                        res.StatusCode = (int)HttpStatusCode.BadRequest;
                        WriteJson(res, new { error = "El campo 'message' es obligatorio." });
                        return;
                    }

                    MainThreadExecutionResult<bool> result = ExecuteWithThreadInfoOnGameThread(() =>
                    {
                        string author = SanitizeExternalChatText(body.Author, "Discord");
                        string source = string.IsNullOrWhiteSpace(body.Source) ? "discord" : body.Source.Trim().ToLowerInvariant();
                        string channel = string.IsNullOrWhiteSpace(body.Channel) ? "discord" : body.Channel.Trim().ToLowerInvariant();
                        string message = SanitizeExternalChatText(body.Message, string.Empty);
                        if (string.IsNullOrEmpty(message))
                            return false;

                        var payload = new ServerBroadcastPayload
                        {
                            Source = source,
                            Author = author,
                            Channel = channel,
                            Message = message,
                            ColorR = 114,
                            ColorG = 137,
                            ColorB = 218,
                            IsCritical = false
                        };

                        if (Context.IsWorldReady)
                        {
                            if (context != null && Game1.IsMultiplayer)
                            {
                                context.Helper.Multiplayer.SendMessage(
                                    payload,
                                    ChatMessages.ServerBroadcast,
                                    new[] { context.Manifest.UniqueID, "Pelican4Ever.Chat" });
                            }

                            Game1.chatBox?.addMessage($"[Discord] {author}: {payload.Message}", new Color(114, 137, 218));
                        }

                        return true;
                    });

                    WriteJson(res, new HostActionResultDto
                    {
                        Ok = result.Value,
                        Message = result.Value ? "Mensaje externo difundido al chat." : "Mensaje externo vacío tras sanitizar.",
                        ExecutedOnThreadId = result.ExecutedOnThreadId
                    });
                    break;
                }

                case "POST /api/v1/host/rest":
                {
                    // El id se lee en el hilo del juego justo tras registrar el descanso: leído después,
                    // otra acción encolada podría haber añadido un suceso y el cliente verificaría el equivocado.
                    MainThreadExecutionResult<(HostRestResult Outcome, long? EventId)> result = ExecuteWithThreadInfoOnGameThread(() =>
                    {
                        HostRestResult rest = BedLogoutModule.RestHostPlayer(triggeredFromApi: true);
                        return (rest, rest.RestRecorded ? EventLog.LastEventId : (long?)null);
                    });

                    WriteJson(res, new HostActionResultDto
                    {
                        Ok = result.Value.Outcome.RestRecorded,
                        Message = result.Value.Outcome.Message,
                        ExecutedOnThreadId = result.ExecutedOnThreadId,
                        EventId = result.Value.EventId
                    });
                    break;
                }

                case "POST /api/v1/host/restart":
                {
                    HostRestartRequestDto body = ReadJsonBody<HostRestartRequestDto>(req) ?? new HostRestartRequestDto();
                    SafeRestartStatusDto status = ExecuteOnGameThread(() => ApplySafeRestartOnMainThread(body));
                    WriteJson(res, status);
                    break;
                }

                case "POST /api/v1/host/checkpoint":
                {
                    MainThreadExecutionResult<(bool Ok, string Message, long? EventId)> result =
                        ExecuteWithThreadInfoOnGameThread(CheckpointModule.RequestFromHostApi, TimeSpan.FromSeconds(120));

                    WriteJson(res, new HostActionResultDto
                    {
                        Ok = result.Value.Ok,
                        Message = result.Value.Message,
                        ExecutedOnThreadId = result.ExecutedOnThreadId,
                        EventId = result.Value.EventId
                    });
                    break;
                }

                case "GET /api/v1/host/commands":
                {
                    HostCommandCatalogDto dto = ExecuteOnGameThread(() => new HostCommandCatalogDto
                    {
                        Commands = RemoteCommandCatalog.Commands.Select(c => new HostCommandInfoDto
                        {
                            Command = c.Name,
                            Risk = c.Risk.ToString(),
                            Usage = c.Usage,
                            Available = context != null && context.HasCommand(c.Name)
                        }).ToList()
                    });
                    WriteJson(res, dto);
                    break;
                }

                case "POST /api/v1/host/command":
                {
                    HostCommandRequestDto body = ReadJsonBody<HostCommandRequestDto>(req) ?? new HostCommandRequestDto();
                    MainThreadExecutionResult<HostCommandResultDto> result = ExecuteWithThreadInfoOnGameThread(() => RunRemoteCommandOnMainThread(body));
                    result.Value.ExecutedOnThreadId = result.ExecutedOnThreadId;
                    WriteJson(res, result.Value);
                    break;
                }

                case "GET /api/v1/host/render":
                {
                    WriteJson(res, HeadlessRenderModule.GetStatus());
                    break;
                }

                case "POST /api/v1/host/render":
                {
                    // El registro de préstamos es seguro entre hilos y no toca el juego: no hace falta ir al hilo principal.
                    HostRenderRequestDto body = ReadJsonBody<HostRenderRequestDto>(req) ?? new HostRenderRequestDto();
                    WriteJson(res, HeadlessRenderModule.RequestRendering(body.Requester, body.Minutes));
                    break;
                }

                case "GET /api/v1/host/events":
                {
                    long sinceId = 0;
                    string? rawSince = req.QueryString["since"];
                    if (!string.IsNullOrWhiteSpace(rawSince))
                        long.TryParse(rawSince, out sinceId);

                    int limit = 500;
                    string? rawLimit = req.QueryString["limit"];
                    if (!string.IsNullOrWhiteSpace(rawLimit) && int.TryParse(rawLimit, out int parsedLimit) && parsedLimit > 0)
                        limit = Math.Min(parsedLimit, 2000);

                    HostEventsResponseDto eventsDto = EventLog.GetSince(sinceId, limit);
                    WriteJson(res, eventsDto);
                    break;
                }

                case "GET /api/v1/host/map":
                {
                    string locationName = req.QueryString["location"] ?? "Town";
                    HostMapDto mapDto = ExecuteOnGameThread(() => BuildHostMapDto(locationName));
                    WriteJson(res, mapDto);
                    break;
                }
            }
        }

        private static T ExecuteOnGameThread<T>(Func<T> action, TimeSpan? timeout = null)
        {
            return ActionQueue.EnqueueAsync(action, timeout).GetAwaiter().GetResult();
        }

        private static MainThreadExecutionResult<T> ExecuteWithThreadInfoOnGameThread<T>(Func<T> action, TimeSpan? timeout = null)
        {
            return ActionQueue.EnqueueWithThreadInfoAsync(action, timeout).GetAwaiter().GetResult();
        }

        private static SafeRestartStatusDto ApplySafeRestartOnMainThread(HostRestartRequestDto request)
        {
            int today = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : 0;
            int time = Context.IsWorldReady ? Game1.timeOfDay : 600;

            if (request.Cancel)
            {
                SafeRestartStatusDto cancelled = RestartCoordinator.Cancel();
                BroadcastToAllPlayers(cancelled.WarningAnnouncement, "both");
                cancelled.EventId = EventLog.Append(
                    HostEventTypes.RestartCancelled,
                    today,
                    time,
                    cancelled.WarningAnnouncement).Id;
                return cancelled;
            }

            var onlineIds = Context.IsWorldReady
                ? Game1.getOnlineFarmers().Select(f => f.UniqueMultiplayerID).ToHashSet()
                : new HashSet<long>();

            int unrestedActive = 0;
            if (context != null)
            {
                foreach (var rec in context.WorldState.Players.Values)
                {
                    bool isOnline = onlineIds.Contains(rec.UniqueMultiplayerID);
                    if ((rec.LastActiveGameDay == today || isOnline) && rec.RestedOnGameDay != today)
                        unrestedActive++;
                }
            }

            int warningMins = request.WarningMinutes ?? (context?.Config.SafeRestartWarningMinutes ?? 5);
            SafeRestartStatusDto scheduled = RestartCoordinator.Schedule(
                request.Reason,
                request.Immediate,
                warningMins,
                today,
                time,
                onlineIds.Count,
                unrestedActive,
                DateTimeOffset.UtcNow,
                request.RestartAfterCheckpoint,
                context?.WorldState.LastCheckpoint,
                ShippingBinPersistenceModule.CountPendingUnits());

            BroadcastToAllPlayers(scheduled.WarningAnnouncement, "both");

            scheduled.EventId = EventLog.Append(
                HostEventTypes.RestartScheduled,
                today,
                time,
                scheduled.WarningAnnouncement,
                new Dictionary<string, object?>
                {
                    ["mode"] = scheduled.Mode,
                    ["reason"] = scheduled.Reason,
                    ["immediate"] = scheduled.Immediate,
                    ["restartAfterCheckpoint"] = scheduled.RestartAfterCheckpoint,
                    ["warningMinutes"] = scheduled.WarningMinutes,
                    ["waitingForNextSave"] = scheduled.WaitingForNextSave,
                    ["unrestedActivePlayers"] = scheduled.ProgressAtRisk.UnrestedActivePlayersCount,
                    ["pendingShippingBinUnits"] = scheduled.ProgressAtRisk.PendingShippingBinUnits
                }).Id;

            return scheduled;
        }

        private static void BroadcastToAllPlayers(string message, string? channel)
        {
            if (!Context.IsWorldReady)
                return;

            string normChannel = (channel ?? "both").Trim().ToLowerInvariant();
            if (normChannel is "chat" or "both")
            {
                if (context != null && Game1.IsMultiplayer)
                {
                    bool isCritical = message.StartsWith("[Reinicio Controlado]", StringComparison.OrdinalIgnoreCase);
                    context.Helper.Multiplayer.SendMessage(
                        new ServerBroadcastPayload
                        {
                            Source = "system",
                            Author = "Servidor",
                            Channel = "system",
                            Message = message,
                            ColorR = 255,
                            ColorG = 215,
                            ColorB = 0,
                            IsCritical = isCritical
                        },
                        ChatMessages.ServerBroadcast,
                        new[] { context.Manifest.UniqueID, "Pelican4Ever.Chat" });
                }

                Game1.chatBox?.addMessage(message, new Color(255, 215, 0));
            }
            if (normChannel is "hud" or "both")
            {
                Game1.addHUDMessage(new HUDMessage(message, HUDMessage.newQuest_type));
            }
        }

        private static string SanitizeExternalChatText(string? raw, string fallback)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return fallback;

            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (char.IsSurrogate(c))
                    continue;
                if (c is '\r' or '\n' or '\t')
                {
                    sb.Append(' ');
                    continue;
                }
                if (char.IsControl(c))
                    continue;
                sb.Append(c switch { '[' => '(', ']' => ')', _ => c });
            }

            string cleaned = sb.ToString().Trim();
            return string.IsNullOrEmpty(cleaned) ? fallback : cleaned;
        }

        private static HostClockDto BuildHostClockDto()
        {
            var cfg = context!.Config;
            DateTime localNow = ServerTime.LocalNow(cfg.TimeZoneId);
            TimeSpan rolloverTime = cfg.ParsedCalendarDayChangeTime;
            TimeSpan untilRollover = rolloverTime - localNow.TimeOfDay;
            if (untilRollover <= TimeSpan.Zero)
                untilRollover += TimeSpan.FromDays(1);

            DateTime nextRolloverLocal = localNow.Add(untilRollover);
            int today = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : 0;

            SaveBackupResult? liveCheckpoint = CheckpointModule.LastCheckpoint;
            Pelican4Ever.Core.World.CheckpointMetadata? savedCheckpoint = context.WorldState.LastCheckpoint;
            string? checkpointName = liveCheckpoint?.FolderName;
            if (string.IsNullOrWhiteSpace(checkpointName) && savedCheckpoint != null && !string.IsNullOrWhiteSpace(savedCheckpoint.BackupName))
                checkpointName = savedCheckpoint.BackupName;
            string? checkpointAtUtc = liveCheckpoint?.CreatedUtc.ToUniversalTime().ToString("O");
            if (string.IsNullOrWhiteSpace(checkpointAtUtc) && savedCheckpoint != null && !string.IsNullOrWhiteSpace(savedCheckpoint.SavedAtUtc))
                checkpointAtUtc = savedCheckpoint.SavedAtUtc;
            double? checkpointLongestMs = liveCheckpoint != null
                ? Math.Round(CheckpointModule.LastCheckpointLongestTickMs)
                : savedCheckpoint != null && savedCheckpoint.GameDay > 0
                    ? Math.Round(savedCheckpoint.LongestTickMs)
                    : null;

            return new HostClockDto
            {
                RealTimeUtc = DateTimeOffset.UtcNow.ToString("O"),
                LocalTime = localNow.ToString("yyyy-MM-ddTHH:mm:ss"),
                TimeZoneId = cfg.TimeZoneId,
                GameTimeOfDay = Context.IsWorldReady ? Game1.timeOfDay : 600,
                TotalGameDays = today,
                Year = Context.IsWorldReady ? Game1.year : 1,
                Season = Context.IsWorldReady && Game1.currentSeason != null ? Game1.currentSeason : "spring",
                DayOfMonth = Context.IsWorldReady ? Game1.dayOfMonth : 1,
                IsNightHold = RealTimeClockModule.IsNightHold,
                NextRolloverLocalTime = nextRolloverLocal.ToString("yyyy-MM-ddTHH:mm:ss"),
                SecondsUntilNextRollover = Math.Max(0, (int)untilRollover.TotalSeconds),
                LastRolloverGameDay = context.WorldState.LastRolloverGameDay,
                LastRolloverOutcomeSummary = DailyRolloverModule.LastRolloverOutcomeSummary,
                LastBackupFileName = DailyRolloverModule.LastBackupFileName,
                LastBackupCreatedUtc = DailyRolloverModule.LastBackupCreatedUtc,
                SaveFolderName = Context.IsWorldReady ? Constants.SaveFolderName ?? string.Empty : string.Empty,
                IsMultiplayerServer = Context.IsWorldReady && Game1.IsServer && Game1.server != null,
                LastCheckpointName = checkpointName,
                LastCheckpointGameDay = savedCheckpoint != null && savedCheckpoint.GameDay > 0 ? savedCheckpoint.GameDay : null,
                LastCheckpointGameTime = savedCheckpoint != null && savedCheckpoint.GameDay > 0 ? savedCheckpoint.GameTime : null,
                LastCheckpointAtUtc = checkpointAtUtc,
                LastCheckpointLongestTickMs = checkpointLongestMs
            };
        }

        private static HostPlayersResponseDto BuildHostPlayersDto()
        {
            var state = context!.WorldState;
            int today = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : 0;
            var onlineFarmers = Context.IsWorldReady
                ? Game1.getOnlineFarmers().ToDictionary(f => f.UniqueMultiplayerID, f => f)
                : new Dictionary<long, Farmer>();
            var inFestivalIds = Context.IsWorldReady
                ? FestivalParticipationModule.PlayersInFestival().ToHashSet()
                : new HashSet<long>();
            long hostId = Context.IsWorldReady && Game1.MasterPlayer != null ? Game1.MasterPlayer.UniqueMultiplayerID : 0;

            var response = new HostPlayersResponseDto
            {
                TotalOnline = onlineFarmers.Count,
                TotalRegistered = state.Players.Count
            };

            foreach (var p in state.Players.Values.OrderBy(p => p.UniqueMultiplayerID))
            {
                bool isOnline = onlineFarmers.TryGetValue(p.UniqueMultiplayerID, out Farmer? farmer);
                var residence = state.FindResidenceOf(p.UniqueMultiplayerID);
                bool isAgentHost = p.UniqueMultiplayerID == hostId && context!.Config.AgentHost;
                bool isInHome = isAgentHost && isOnline && farmer?.currentLocation is StardewValley.Locations.FarmHouse;

                AuthorizedDevice? boundDev = null;
                if (!string.IsNullOrWhiteSpace(p.OwnerToken) && state.AuthorizedDevices != null)
                    state.AuthorizedDevices.TryGetValue(p.OwnerToken, out boundDev);
                boundDev ??= state.AuthorizedDevices?.Values.FirstOrDefault(d => d != null && d.BoundPlayerId == p.UniqueMultiplayerID);
                string discordUserId = !string.IsNullOrWhiteSpace(p.DiscordUserId) ? p.DiscordUserId : (boundDev?.DiscordUserId ?? string.Empty);
                string discordAlias = !string.IsNullOrWhiteSpace(p.DiscordAlias) ? p.DiscordAlias : (boundDev?.Alias ?? string.Empty);

                response.Players.Add(new HostPlayerDetailDto
                {
                    PlayerId = p.UniqueMultiplayerID,
                    Name = !string.IsNullOrWhiteSpace(p.PlayerName) ? p.PlayerName : (farmer?.Name ?? string.Empty),
                    IsOnline = isOnline,
                    IsHost = p.UniqueMultiplayerID == hostId,
                    LocationName = isOnline ? (farmer?.currentLocation?.NameOrUniqueName ?? string.Empty) : string.Empty,
                    TileX = isOnline && farmer != null ? farmer.TilePoint.X : 0,
                    TileY = isOnline && farmer != null ? farmer.TilePoint.Y : 0,
                    ResidenceSlotId = residence?.FarmSlotId ?? (p.FarmSlotId ?? string.Empty),
                    ResidenceDoorId = residence?.DoorId ?? string.Empty,
                    ResidenceFarmType = residence?.FarmType ?? string.Empty,
                    InFestival = inFestivalIds.Contains(p.UniqueMultiplayerID),
                    SleepState = SleepPolicy.GetState(p, today, isOnline, isAgentHost, isInHome).ToString(),
                    LastActiveGameDay = p.LastActiveGameDay,
                    RestedOnGameDay = p.RestedOnGameDay,
                    LastOutcome = p.LastOutcome.ToString(),
                    SatietyUsed = ProjectedSatietyPoints(p, farmer),
                    WellFedBuffsUsed = p.WellFedBuffsUsed,
                    WellFedActive = p.IsWellFed(DateTimeOffset.UtcNow, farmer?.MaxStamina ?? 270, context!.Config.DailySatietyFraction, context.Config.SatietyDrainHours, context.Config.WellFedSatietyThresholdFraction),
                    SpaBuffsUsed = p.SpaBuffsUsed,
                    SpaBuffActive = p.IsSpaBuffActive(DateTimeOffset.UtcNow),
                    SatietyGameDay = p.SatietyGameDay,
                    PendingMarketGold = p.PendingMarketGold,
                    IsClaimed = PlayerAuthLogic.IsClaimed(p),
                    OwnerTokenMasked = PlayerAuthLogic.MaskToken(p.OwnerToken),
                    DiscordUserId = discordUserId,
                    DiscordAlias = discordAlias
                });
            }

            Farmer? master = Context.IsWorldReady ? Game1.MasterPlayer : null;
            Farmer? onlineHost = null;
            bool masterOnline = hostId != 0 && onlineFarmers.TryGetValue(hostId, out onlineHost);
            Farmer? hostSnapshot = onlineHost ?? master;
            response.NativeHost = HostPlayersResponseDto.BuildNativeHost(
                worldReady: Context.IsWorldReady && master != null,
                masterPlayerId: hostId,
                masterName: hostSnapshot?.Name,
                masterOnline: masterOnline,
                masterLocationName: hostSnapshot?.currentLocation?.NameOrUniqueName,
                masterTileX: hostSnapshot?.TilePoint.X ?? 0,
                masterTileY: hostSnapshot?.TilePoint.Y ?? 0,
                players: response.Players);

            return response;
        }

        private static HostProbationResponseDto BuildHostProbationDto()
        {
            var state = context!.WorldState;
            DateTimeOffset now = DateTimeOffset.UtcNow;

            int today = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : 0;
            var onlineById = Context.IsWorldReady
                ? Game1.getOnlineFarmers().ToDictionary(f => f.UniqueMultiplayerID)
                : new Dictionary<long, Farmer>();

            int used = ProbationAndBlacklistLogic.CountActiveAdmissionSlots(state);
            var response = new HostProbationResponseDto
            {
                MaxSlots = ProbationAndBlacklistLogic.MaxConcurrentAdmissionSlots,
                UsedSlots = used,
                AvailableSlots = Math.Max(0, ProbationAndBlacklistLogic.MaxConcurrentAdmissionSlots - used),
                CurrentGameDay = today
            };

            if (state.AuthorizedDevices != null)
            {
                foreach (AuthorizedDevice d in state.AuthorizedDevices.Values
                    .Where(d => d != null &&
                        (ProbationAndBlacklistLogic.IsAutonomousGateInvite(d.InvitedBy) ||
                         d.ProbationStage != ProbationStage.None))
                    .OrderBy(d => d.CreatedAtUtc))
                {
                    PlayerRecord? rec = null;
                    if (d.BoundPlayerId != 0)
                        state.Players.TryGetValue(d.BoundPlayerId, out rec);
                    rec ??= state.Players.Values.FirstOrDefault(p =>
                        string.Equals(p.OwnerToken, d.Fingerprint, StringComparison.OrdinalIgnoreCase));

                    long playerId = rec?.UniqueMultiplayerID ?? d.BoundPlayerId;
                    onlineById.TryGetValue(playerId, out Farmer? onlineFarmer);
                    bool isOnline = onlineFarmer != null;
                    bool hasResidence = playerId != 0 && state.FindResidenceOf(playerId) != null;

                    int goldToday = 0;
                    if (rec?.GoldLedger?.Days != null && rec.GoldLedger.Days.TryGetValue(today, out DailyGoldEntry? gold) && gold != null)
                    {
                        long totalGold = gold.ClientIndividual + gold.HostIndividual + gold.ClientShared + gold.HostShared;
                        goldToday = (int)Math.Clamp(totalGold, 0, int.MaxValue);
                    }

                    int xpToday = 0;
                    if (rec?.SkillExperience?.GameDay == today && rec.SkillExperience.Skills != null)
                    {
                        long sumXp = rec.SkillExperience.Skills.Values.Where(s => s != null).Sum(s => Math.Max(0L, s!.GrantedXpToday));
                        xpToday = (int)Math.Clamp(sumXp, 0, int.MaxValue);
                    }

                    long onlineSec = (rec?.Behavior?.TotalOnlineSeconds ?? 0) +
                        (isOnline && playerId != 0 ? ProbationTelemetryModule.GetLiveSessionSeconds(playerId, now) : 0);

                    string shortFp = d.Fingerprint.Length >= 12 ? d.Fingerprint[..12] : d.Fingerprint;
                    response.Devices.Add(new HostProbationDeviceDto
                    {
                        Fingerprint = d.Fingerprint,
                        ShortFingerprint = shortFp,
                        Alias = d.Alias,
                        DiscordUserId = d.DiscordUserId,
                        Status = d.Status.ToString(),
                        ProbationStage = d.ProbationStage.ToString(),
                        InvitedBy = d.InvitedBy,
                        ApprovedAtUtc = d.CreatedAtUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ"),
                        BoundPlayerId = playerId,
                        PlayerName = rec?.PlayerName ?? d.Alias,
                        IsOnline = isOnline,
                        LocationName = isOnline ? (onlineFarmer?.currentLocation?.NameOrUniqueName ?? string.Empty) : string.Empty,
                        HasResidence = hasResidence,
                        TotalOnlineSeconds = onlineSec,
                        ConnectCount = rec?.Behavior?.ConnectCount ?? 0,
                        VisitorDeniedCount = rec?.Behavior?.VisitorDeniedCount ?? 0,
                        LastVisitorDeniedSummary = rec?.Behavior?.LastVisitorDeniedSummary ?? string.Empty,
                        ChatMessageCount = rec?.Behavior?.ChatMessageCount ?? 0,
                        ChatFloodHits = rec?.Behavior?.ChatFloodHits ?? 0,
                        ChatTagInjectionHits = rec?.Behavior?.ChatTagInjectionHits ?? 0,
                        GoldEarnedToday = goldToday,
                        TotalXpToday = xpToday,
                        RolloversPassed = rec?.Behavior?.RolloversPassed ?? 0,
                        RolloversPenalized = rec?.Behavior?.RolloversPenalized ?? 0
                    });
                }
            }

            if (state.Blacklist != null)
            {
                foreach (BlacklistEntry b in state.Blacklist.OrderByDescending(x => x.BlacklistedAtUtc))
                {
                    if (b == null)
                        continue;

                    string shortFp = b.Fingerprint.Length >= 12 ? b.Fingerprint[..12] : b.Fingerprint;
                    response.Blacklist.Add(new HostBlacklistEntryDto
                    {
                        Fingerprint = b.Fingerprint,
                        ShortFingerprint = shortFp,
                        DiscordUserId = b.DiscordUserId,
                        Alias = b.Alias,
                        Reason = b.Reason,
                        BlacklistedBy = b.BlacklistedBy,
                        BlacklistedAtUtc = b.BlacklistedAtUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
                    });
                }
            }

            return response;
        }

        /// <summary>
        /// Saciedad actual del jugador tras el vaciado continuo, calculada sin modificar su registro: una consulta de lectura
        /// no debe alterar el estado ni depender de quién la haga. Usa la energía máxima real del granjero, conectado o no.
        /// </summary>
        private static int ProjectedSatietyPoints(PlayerRecord p, Farmer? farmer)
        {
            farmer ??= Game1.getOnlineFarmers().FirstOrDefault(f => f.UniqueMultiplayerID == p.UniqueMultiplayerID);
            if (farmer == null && Context.IsWorldReady)
            {
                if (Game1.MasterPlayer?.UniqueMultiplayerID == p.UniqueMultiplayerID)
                    farmer = Game1.MasterPlayer;
                else
                    Game1.netWorldState?.Value?.farmhandData?.TryGetValue(p.UniqueMultiplayerID, out farmer);
            }

            int maxStamina = farmer?.MaxStamina ?? 270;
            float satiety = p.ProjectedSatiety(DateTimeOffset.UtcNow, maxStamina, context!.Config.DailySatietyFraction, context.Config.SatietyDrainHours);
            return (int)Math.Round(satiety);
        }

        private static HostConcurrencyStatusDto BuildHostConcurrencyDto(int historyCount)
        {
            ConcurrencyWindowSnapshot window = ConcurrencyMetricsTracker.GetLatestOrCurrentSnapshot();
            long hostId = Game1.MasterPlayer?.UniqueMultiplayerID ?? 0L;
            int connectedClients = Context.IsWorldReady
                ? Game1.getOnlineFarmers().Count(f => f != null && f.UniqueMultiplayerID != hostId)
                : 0;

            string? festLoc = Context.IsWorldReady && !string.IsNullOrWhiteSpace(Game1.whereIsTodaysFest)
                ? Game1.whereIsTodaysFest
                : null;
            string? festId = festLoc != null && Context.IsWorldReady && Utility.isFestivalDay(Game1.dayOfMonth, Game1.season)
                ? $"festival_{Game1.currentSeason}{Game1.dayOfMonth}"
                : null;

            IReadOnlyDictionary<string, int> occupancyMap = Context.IsWorldReady
                ? FarmSlotModule.GetLiveOccupantsSnapshot()
                : window.LocationOccupancy;

            var locations = FarmSlotModule.LocationCapacity
                .GetOccupancySnapshot(occupancyMap, DateTimeOffset.UtcNow, festLoc, festId)
                .Select(info => new HostConcurrencyLocationDto
                {
                    LocationName = info.LocationName,
                    CurrentOccupants = info.CurrentOccupants,
                    ActiveReservations = info.ActiveReservations,
                    Capacity = info.Capacity
                })
                .ToList();

            var history = historyCount > 0
                ? new List<ConcurrencyWindowSnapshot>(ConcurrencyMetricsTracker.GetRecentWindowsSnapshot(historyCount))
                : new List<ConcurrencyWindowSnapshot>();

            return new HostConcurrencyStatusDto
            {
                ExtendedConcurrency = context!.Config.ExtendedConcurrency,
                EffectiveMaxConcurrentPlayers = context.Config.EffectiveMaxConcurrentPlayers,
                DefaultLocationCapacity = context.Config.DefaultLocationCapacity,
                LocationCapacityOverrides = new Dictionary<string, int>(context.Config.LocationCapacityOverrides ?? new(), StringComparer.OrdinalIgnoreCase),
                ConnectedClientsCount = connectedClients,
                FarmerDeltaBroadcastPeriod = context.Config.FarmerDeltaBroadcastPeriod,
                InstrumentationEnabled = ConcurrencyMetricsTracker.IsEnabled,
                Locations = locations,
                LatestWindow = window,
                History = history
            };
        }

        private static ServerStatusDto BuildLegacyStatusDto()
        {
            var state = context!.WorldState;
            int today = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : 0;
            var onlineIds = Context.IsWorldReady
                ? Game1.getOnlineFarmers().Select(f => f.UniqueMultiplayerID).ToHashSet()
                : new HashSet<long>();

            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
            var queueSnapshot = ClientSecurityModule.Admission.GetQueueSnapshot();
            var reservationSnapshot = ClientSecurityModule.Admission.GetReservationsSnapshot(nowUtc);

            var statusDto = new ServerStatusDto
            {
                ServerVersion = context.Manifest.Version.ToString(),
                RealTimeUtc = nowUtc.ToString("o"),
                GameTimeOfDay = Context.IsWorldReady ? Game1.timeOfDay : 600,
                TotalGameDays = today,
                Season = Context.IsWorldReady && Game1.currentSeason != null ? Game1.currentSeason : "spring",
                Year = Context.IsWorldReady ? Game1.year : 1,
                DayOfMonth = Context.IsWorldReady ? Game1.dayOfMonth : 1,
                IsNightHold = RealTimeClockModule.IsNightHold,
                DedicatedHost = Game1.HasDedicatedHost,
                OnlinePlayersCount = onlineIds.Count,
                MaxConcurrentPlayers = context.Config.EffectiveMaxConcurrentPlayers,
                ExtendedConcurrency = context.Config.ExtendedConcurrency,
                DefaultLocationCapacity = context.Config.DefaultLocationCapacity,
                LocationCapacityOverrides = new Dictionary<string, int>(context.Config.LocationCapacityOverrides ?? new(), StringComparer.OrdinalIgnoreCase),
                AdmissionQueueCapacity = context.Config.AdmissionQueueCapacity,
                AdmissionQueueCount = queueSnapshot.Count,
                ReservedSlotsCount = reservationSnapshot.Count,
                IdleKickCount = IdleKickModule.TotalIdleKicks,
                RegisteredPlayersCount = state.Players.Count,
                OccupiedDoorsCount = state.Doors.Count,
                TotalDoorsCount = FarmSlotModule.RegisteredDoors.Count,
                ActiveMarketListingsCount = state.MarketListings.Count(l => !l.IsSold)
            };

            foreach (var q in queueSnapshot)
            {
                string preview = q.IdentityKey.Length > 12 ? q.IdentityKey[..12] + "..." : q.IdentityKey;
                statusDto.AdmissionQueue.Add(new QueuedEntryDto
                {
                    Position = q.Position,
                    IdentityPreview = preview,
                    WaitSeconds = Math.Max(0, (int)(nowUtc - q.EnqueuedAtUtc).TotalSeconds)
                });
            }

            foreach (var r in reservationSnapshot)
            {
                string preview = r.IdentityKey.Length > 12 ? r.IdentityKey[..12] + "..." : r.IdentityKey;
                statusDto.ReservedSlots.Add(new ReservedSlotDto
                {
                    IdentityPreview = preview,
                    RemainingSeconds = Math.Max(0, (int)(r.ExpiresAtUtc - nowUtc).TotalSeconds)
                });
            }

            long hostId = Context.IsWorldReady && Game1.MasterPlayer != null ? Game1.MasterPlayer.UniqueMultiplayerID : 0;
            foreach (var p in state.Players.Values)
            {
                bool isOnline = onlineIds.Contains(p.UniqueMultiplayerID);
                bool isAgentHost = p.UniqueMultiplayerID == hostId && context!.Config.AgentHost;
                Farmer? farmer = isAgentHost && isOnline ? Game1.MasterPlayer : null;
                bool isInHome = isAgentHost && isOnline && farmer?.currentLocation is StardewValley.Locations.FarmHouse;
                statusDto.Players.Add(new PlayerStatusDto
                {
                    Id = p.UniqueMultiplayerID,
                    Name = p.PlayerName,
                    IsOnline = isOnline,
                    SleepState = SleepPolicy.GetState(p, today, isOnline, isAgentHost, isInHome).ToString(),
                    FarmSlotId = p.FarmSlotId ?? "—",
                    SatietyUsed = ProjectedSatietyPoints(p, null),
                    PendingMarketGold = p.PendingMarketGold
                });
            }

            foreach (var d in FarmSlotModule.RegisteredDoors)
            {
                bool occupied = state.Doors.TryGetValue(d.DoorId, out var ass);
                string ownerName = "";
                string tenantName = "";
                if (occupied && ass != null)
                {
                    if (state.Players.TryGetValue(ass.OwnerId, out var ownerRec))
                        ownerName = ownerRec.PlayerName;
                    if (ass.TenantId.HasValue && ass.TenantId.Value != 0 && state.Players.TryGetValue(ass.TenantId.Value, out var tenantRec))
                        tenantName = tenantRec.PlayerName;
                }

                statusDto.Doors.Add(new DoorStatusDto
                {
                    DoorId = d.DoorId,
                    Location = d.LocationName ?? "Town",
                    TileX = d.TownTileX,
                    TileY = d.TownTileY,
                    SlotId = d.DefaultSlotId,
                    IsOccupied = occupied,
                    OwnerName = ownerName,
                    TenantId = ass?.TenantId,
                    TenantName = tenantName,
                    PendingTenantRequests = ass?.PendingTenantRequests?.Count ?? 0,
                    FarmType = ass?.FarmType ?? "Standard",
                    Policy = ass?.Policy.ToString() ?? "—"
                });
            }

            return statusDto;
        }

        /// <summary>
        /// Ejecuta en el hilo del juego un comando de la lista de permitidos (<see cref="RemoteCommandCatalog"/>). Todo intento,
        /// aceptado o rechazado, queda en el registro de sucesos: es una acción administrativa a distancia.
        /// </summary>
        private HostCommandResultDto RunRemoteCommandOnMainThread(HostCommandRequestDto body)
        {
            var result = new HostCommandResultDto { Command = body.Command?.Trim() ?? string.Empty };
            List<string> args = (body.Args ?? new List<string>()).Select(a => a?.Trim() ?? string.Empty).ToList();

            string? rejection = RemoteCommandCatalog.Validate(result.Command, args, out RemoteCommandSpec? spec);
            if (spec != null)
                result.Risk = spec.Risk.ToString();
            if (rejection == null && !Context.IsWorldReady)
                rejection = "No hay una partida cargada: los comandos solo se ejecutan con el mundo listo.";

            if (rejection != null)
            {
                result.Ok = false;
                result.Message = rejection;
            }
            else
            {
                result.Ok = context!.TryRunRemote(spec!.Name, args.ToArray(), out IReadOnlyList<string> output, out string? error);
                result.Output = output.ToList();
                result.Message = result.Ok
                    ? $"{spec.Name} ejecutado.{(output.Count == 0 ? " No escribió nada en el registro (puede terminar en los siguientes ticks)." : string.Empty)}"
                    : error ?? "El comando falló.";
            }

            context?.Monitor.Log($"[RemoteCommand] {result.Command} {string.Join(" ", args)} -> {(result.Ok ? "ok" : "rechazado/falló: " + result.Message)}", LogLevel.Info);
            result.EventId = EventLog.Append(
                HostEventTypes.RemoteCommand,
                Game1.Date.TotalDays,
                Game1.timeOfDay,
                $"Comando remoto {result.Command} {string.Join(" ", args)}: {(result.Ok ? "ejecutado" : "no ejecutado")}",
                new Dictionary<string, object?> { ["command"] = result.Command, ["args"] = args, ["ok"] = result.Ok, ["risk"] = result.Risk }).Id;
            return result;
        }

        // ── /api/v1/host/map ─────────────────────────────────────────────────────────
        // Debe ejecutarse en el hilo del juego (accede a Game1 y xTile).

        private static HostMapDto BuildHostMapDto(string requestedLocation)
        {
            if (!Context.IsWorldReady)
            {
                return new HostMapDto
                {
                    LocationName = requestedLocation,
                    Width = 0, Height = 0,
                    AvailableMaps = new List<string>()
                };
            }

            // Incluir interiores y usar nombres únicos: varias cabañas comparten Name.
            var locations = new Dictionary<string, GameLocation>(StringComparer.OrdinalIgnoreCase);
            Utility.ForEachLocation(location =>
            {
                if (!string.IsNullOrWhiteSpace(location.NameOrUniqueName))
                    locations[location.NameOrUniqueName] = location;
                return true;
            }, includeInteriors: true, includeGenerated: false);
            var availableMaps = locations.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

            // Resolver solo ubicaciones existentes: una consulta GET no debe generar pisos de mina.
            if (!locations.TryGetValue(requestedLocation, out GameLocation? target))
                locations.TryGetValue("Town", out target);

            if (target == null)
            {
                return new HostMapDto
                {
                    LocationName = requestedLocation,
                    Width = 0, Height = 0,
                    AvailableMaps = availableMaps
                };
            }

            var map  = target.Map;
            var baseLayer = map?.Layers.FirstOrDefault();
            int w = baseLayer?.LayerWidth ?? 0;
            int h = baseLayer?.LayerHeight ?? 0;
            var tiles = new byte[w * h];

            if (map != null && w > 0 && h > 0)
            {
                // Capa de colisiones (Back = suelo, Buildings = objetos/muros, Front = decoración)
                var backLayer     = map.GetLayer("Back");
                var buildingLayer = map.GetLayer("Buildings");

                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        int idx = y * w + x;
                        var loc2 = target;

                        // Prioridad: colisiones reales > tile sheet
                        bool isPassable = loc2.isTilePassable(new Vector2(x, y))
                            && !loc2.isObjectAtTile(x, y);

                        var backTile = backLayer != null && x < backLayer.LayerWidth && y < backLayer.LayerHeight ? backLayer.Tiles[x, y] : null;
                        var bldTile = buildingLayer != null && x < buildingLayer.LayerWidth && y < buildingLayer.LayerHeight ? buildingLayer.Tiles[x, y] : null;

                        // Water
                        if (loc2.isWaterTile(x, y))
                        {
                            tiles[idx] = (byte)MapTileKind.Water;
                            continue;
                        }

                        // Building layer: muros, edificios
                        if (bldTile != null || target.getBuildingAt(new Vector2(x, y)) != null)
                        {
                            tiles[idx] = (byte)MapTileKind.Building;
                            continue;
                        }

                        // Back layer nula = fuera del mapa
                        if (backTile == null)
                        {
                            tiles[idx] = (byte)MapTileKind.Unknown;
                            continue;
                        }

                        // Propiedades del tile
                        string? tileType = null;
                        backTile.Properties.TryGetValue("Type", out var typeProp);
                        tileType = typeProp?.ToString();

                        if (string.Equals(tileType, "Water", System.StringComparison.OrdinalIgnoreCase))
                        {
                            tiles[idx] = (byte)MapTileKind.Water;
                            continue;
                        }

                        if (string.Equals(tileType, "Grass", System.StringComparison.OrdinalIgnoreCase)
                            || Core.World.TerrainTileClassifier.IsGrassTileIndex(backTile.TileIndex, tileType))
                        {
                            tiles[idx] = (byte)MapTileKind.Grass;
                            continue;
                        }

                        if (isPassable)
                        {
                            tiles[idx] = (byte)MapTileKind.Open;
                            continue;
                        }

                        tiles[idx] = (byte)MapTileKind.Blocked;
                    }
                }

                // Marcar warps
                if (target.warps != null)
                {
                    foreach (var warp in target.warps)
                    {
                        int wx = warp.X, wy = warp.Y;
                        if (wx >= 0 && wx < w && wy >= 0 && wy < h)
                            tiles[wy * w + wx] = (byte)MapTileKind.Warp;
                    }
                }

                // Marcar objetos del mundo: árboles
                foreach (var tree in target.terrainFeatures.Values)
                {
                    if (tree is not StardewValley.TerrainFeatures.Tree && tree is not StardewValley.TerrainFeatures.FruitTree)
                        continue;
                    var pos = tree.Tile;
                    int tx = (int)pos.X, ty = (int)pos.Y;
                    if (tx >= 0 && tx < w && ty >= 0 && ty < h)
                    {
                        byte cur = tiles[ty * w + tx];
                        if (cur == (byte)MapTileKind.Open || cur == (byte)MapTileKind.Grass)
                            tiles[ty * w + tx] = (byte)MapTileKind.Tree;
                    }
                }

                // Marcar NPCs
                foreach (var npc in target.characters)
                {
                    int nx = npc.TilePoint.X, ny = npc.TilePoint.Y;
                    if (nx >= 0 && nx < w && ny >= 0 && ny < h)
                        tiles[ny * w + nx] = (byte)MapTileKind.NPC;
                }
            }

            // Jugadores online en esta localización
            var players = new List<MapPlayerMarker>();
            long hostId = Game1.MasterPlayer?.UniqueMultiplayerID ?? 0;
            foreach (var farmer in Game1.getOnlineFarmers())
            {
                if (farmer?.currentLocation?.NameOrUniqueName != target.NameOrUniqueName) continue;
                int fx = farmer.TilePoint.X, fy = farmer.TilePoint.Y;
                players.Add(new MapPlayerMarker
                {
                    PlayerId = farmer.UniqueMultiplayerID,
                    Name     = farmer.Name,
                    TileX    = fx,
                    TileY    = fy,
                    IsHost   = farmer.UniqueMultiplayerID == hostId
                });
                // Marcamos el tile también
                if (fx >= 0 && fx < w && fy >= 0 && fy < h)
                    tiles[fy * w + fx] = (byte)MapTileKind.Player;
            }

            // Warps como objetos
            var warps = new List<MapWarpInfo>();
            if (target.warps != null)
            {
                foreach (var warp in target.warps)
                {
                    warps.Add(new MapWarpInfo
                    {
                        TileX     = warp.X,
                        TileY     = warp.Y,
                        TargetMap = warp.TargetName,
                        TargetX   = warp.TargetX,
                        TargetY   = warp.TargetY
                    });
                }
            }

            return new HostMapDto
            {
                LocationName  = target.NameOrUniqueName,
                Width         = w,
                Height        = h,
                Tiles         = tiles,
                Players       = players,
                Warps         = warps,
                AvailableMaps = availableMaps,
                Season        = Game1.currentSeason ?? "spring",
                GameDay       = Game1.Date?.TotalDays ?? 0
            };
        }

        private void HandleFestivalReschedule(HttpListenerRequest req, HttpListenerResponse res)
        {
            if (context == null) return;

            using var reader = new StreamReader(req.InputStream, req.ContentEncoding);
            string body = reader.ReadToEnd();
            using var doc = JsonDocument.Parse(body);
            string orig = doc.RootElement.TryGetProperty("originalDate", out JsonElement origEl) ? (origEl.GetString() ?? "") : "";
            string target = doc.RootElement.TryGetProperty("newDate", out JsonElement targetEl) ? (targetEl.GetString() ?? "") : "";

            if (string.IsNullOrWhiteSpace(orig) || string.IsNullOrWhiteSpace(target))
            {
                res.StatusCode = (int)HttpStatusCode.BadRequest;
                WriteJson(res, new { error = "Se requieren 'originalDate' y 'newDate'." });
                return;
            }

            ExecuteOnGameThread(() =>
            {
                context.WorldState.RescheduledFestivals[orig] = target;
                context.Monitor.Log($"[AdminApiModule] Festival reprogramado: {orig} -> {target}.", LogLevel.Info);
                return true;
            });

            WriteJson(res, new { success = true, message = $"Festival {orig} reprogramado a {target}." });
        }

        private static T? ReadJsonBody<T>(HttpListenerRequest req)
        {
            using var reader = new StreamReader(req.InputStream, req.ContentEncoding);
            string body = reader.ReadToEnd();
            if (string.IsNullOrWhiteSpace(body))
                return default;

            return JsonSerializer.Deserialize<T>(body, JsonOptions);
        }

        private static void WriteJson(HttpListenerResponse res, object data)
        {
            string json = JsonSerializer.Serialize(data, JsonOptions);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            res.ContentType = "application/json; charset=utf-8";
            res.ContentLength64 = bytes.Length;
            res.OutputStream.Write(bytes, 0, bytes.Length);
            res.OutputStream.Close();
        }
    }
}
