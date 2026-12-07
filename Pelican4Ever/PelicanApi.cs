using System;
using System.Collections.Generic;
using System.Linq;
using Pelican4Ever.Core.Admin;
using Pelican4Ever.Framework;
using Pelican4Ever.Modules;
using StardewModdingAPI;
using StardewValley;

namespace Pelican4Ever
{
    /// <summary>
    /// API de mod de Pelican 4Ever (<c>Helper.ModRegistry.GetApi&lt;IPelicanApi&gt;("Pelican4Ever.SVRTMP")</c>). El mod que la
    /// consuma declara su propia interfaz con los métodos que use; SMAPI hace el puente.
    ///
    /// Pensada para Stardew Voyager y PelicanChat: permite consultar renderizado, estado de activación,
    /// hora del servidor y publicar eventos de chat en <see cref="AdminApiModule.EventLog"/>.
    /// </summary>
    public sealed class PelicanApi
    {
        /// <summary>Indica si Pelican 4Ever está activo actualmente.</summary>
        public bool IsModEnabled() => ModContext.Current?.IsModEnabled ?? false;

        /// <summary>Devuelve la hora actual del servidor en formato HH:mm para sellos de chat.</summary>
        public string GetServerTimeFormatted()
        {
            if (!Context.IsWorldReady)
                return string.Empty;

            int tod = Game1.timeOfDay;
            int hours = (tod / 100) % 24;
            int mins = tod % 100;
            return $"{hours:D2}:{mins:D2}";
        }

        /// <summary>Publica un mensaje de chat saliente en el EventLog del host (consumido por Discord/Putre).</summary>
        public void PublishChatEvent(string channel, string senderName, string message)
        {
            if (!Context.IsMainPlayer || string.IsNullOrWhiteSpace(message))
                return;

            int today = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : 0;
            int time = Context.IsWorldReady ? Game1.timeOfDay : 600;
            string safeChannel = string.IsNullOrWhiteSpace(channel) ? "global" : channel.Trim().ToLowerInvariant();
            string safeSender = string.IsNullOrWhiteSpace(senderName) ? "Farmer" : senderName.Trim();

            AdminApiModule.EventLog.Append(
                HostEventTypes.ChatMessage,
                today,
                time,
                $"[{safeChannel}] {safeSender}: {message}",
                new Dictionary<string, object?>
                {
                    ["channel"] = safeChannel,
                    ["senderName"] = safeSender,
                    ["message"] = message
                });
        }

        /// <summary>Pide que el host dibuje durante <paramref name="minutes"/> minutos (1-120). Devuelve la caducidad (UTC) o null si no se concede.</summary>
        public DateTime? RequestRendering(string requester, int minutes)
        {
            if (minutes <= 0)
                return null;
            var status = HeadlessRenderModule.RequestRendering(requester, minutes);
            return status.Leases.FirstOrDefault(l => string.Equals(l.Requester, requester, StringComparison.OrdinalIgnoreCase))?.ExpiresAtUtc;
        }

        /// <summary>Retira el préstamo de dibujado de <paramref name="requester"/>.</summary>
        public void ReleaseRendering(string requester) => HeadlessRenderModule.RequestRendering(requester, 0);

        /// <summary>Si el host está dibujando ahora.</summary>
        public bool IsHostDrawing() => HeadlessRenderModule.GetStatus().Drawing;

        /// <summary>Indica si el reloj real de Pelican 4Ever está en tramo nocturno congelado (NightHold, 01:50–06:00).</summary>
        public bool IsNightHold() => RealTimeClockModule.IsNightHold;

        /// <summary>Indica si hay una secuencia de rollover diario en curso.</summary>
        public bool IsRolloverBusy() => DailyRolloverModule.IsBusy;

        /// <summary>
        /// Registra un callback síncrono invocado antes de <c>SaveGame.Save()</c> en checkpoints y rollovers
        /// donde SMAPI no dispara <c>GameLoop.Saving</c> (TASK-2601 / CP-604).
        /// </summary>
        public void RegisterPreSaveHook(Action callback) => PersistenceModule.PreSaveHooks.Register(callback);

        /// <summary>Retira un callback previamente registrado con <see cref="RegisterPreSaveHook"/>.</summary>
        public void UnregisterPreSaveHook(Action callback) => PersistenceModule.PreSaveHooks.Unregister(callback);

        /// <summary>
        /// Registra un callback síncrono invocado tras un salto manual de hora (<c>/time</c> / <c>p4e_time</c>)
        /// y antes de recolocar los horarios de aldeanos (<c>CatchUpVillagerSchedules</c>), para que mods externos
        /// apliquen un reinicio técnico off-role y liberen el control del NPC (TASK-2605 / CP-611).
        /// Recibe <c>(horaAnterior, horaNueva)</c> en formato HHmm de Stardew.
        /// </summary>
        public void RegisterTimeJumpHook(Action<int, int> callback) => RealTimeClockModule.TimeJumpHooks.Register(callback);

        /// <summary>Retira un callback previamente registrado con <see cref="RegisterTimeJumpHook"/>.</summary>
        public void UnregisterTimeJumpHook(Action<int, int> callback) => RealTimeClockModule.TimeJumpHooks.Unregister(callback);

        /// <summary>Versión de esquema del contrato de topología de mapas puente y warps (SV-980).</summary>
        public string GetBridgeMapTopologySchemaVersion() => BridgeMapTopologyContract.CurrentSchemaVersion;

        /// <summary>
        /// Devuelve en JSON el grafo versionado de mapas puente, gates, portales residenciales, anexos y salidas vanilla
        /// bloqueadas/interceptadas (<c>pelican-bridge-topology-v1</c>, SV-980), o cadena vacía si no está disponible.
        /// </summary>
        public string GetBridgeMapTopologyJson()
        {
            ModContext? ctx = ModContext.Current;
            if (ctx == null || !ctx.IsModEnabled || !Context.IsWorldReady)
                return string.Empty;

            var doors = FarmSlotModule.RegisteredDoors.Select(d => d.ToDoorSpec()).ToList();
            long? viewerId = Game1.player != null ? Game1.player.UniqueMultiplayerID : null;
            PelicanBridgeTopologySnapshotDto snapshot = BridgeMapTopologyBuilder.Build(
                ctx.Config.FarmSlotCount,
                doors,
                ctx.WorldState.Doors,
                ctx.WorldState.Annexes,
                viewerId);
            return BridgeMapTopologyBuilder.Serialize(snapshot);
        }
    }
}
