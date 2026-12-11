using System;
using Pelican4Ever.Core.Admin;
using Pelican4Ever.Core.World;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;

namespace Pelican4Ever.Modules
{
    /// <summary>Carga, migra y guarda <see cref="ServerWorldState"/> junto a la partida maestra (solo host).</summary>
    public sealed class PersistenceModule : Framework.IModule
    {
        private Framework.ModContext context = null!;

        /// <summary>El estado de la partida en curso ya se leyó durante la carga (etapa <c>SaveParsed</c>).</summary>
        private static bool stateLoadedForCurrentSave;

        public static PreSaveHookRegistry PreSaveHooks { get; } = new();

        public string Name => "Persistence";

        public Framework.ModuleSide Side => Framework.ModuleSide.Host;

        public void Register(Framework.ModContext context)
        {
            this.context = context;
            context.Helper.Events.Specialized.LoadStageChanged += OnLoadStageChanged;
            context.Helper.Events.GameLoop.SaveLoaded += OnSaveLoaded;
            context.Helper.Events.GameLoop.Saving += OnSaving;
            context.Helper.Events.GameLoop.Saved += OnSaved;
            context.Helper.Events.GameLoop.ReturnedToTitle += (_, _) =>
            {
                context.WorldState = new ServerWorldState();
                stateLoadedForCurrentSave = false;
                Framework.PlayerStateFileWriter.ClearLoadId();
            };
        }

        /// <summary>
        /// El juego crea las ubicaciones de <c>Data/Locations</c> (<c>CreateOnLoad</c>) antes de <c>SaveLoaded</c>.
        /// Leer el estado en cuanto se analiza el guardado permite que cada residencia y anexo nazca ya con el
        /// mapa de su tipo, y que los objetos guardados caigan sobre ese mapa.
        /// </summary>
        private void OnLoadStageChanged(object? sender, LoadStageChangedEventArgs e)
        {
            if (e.NewStage == StardewModdingAPI.Enums.LoadStage.SaveParsed)
                LoadWorldStateFromSave(context);
        }

        /// <summary>
        /// Carga y migra <see cref="ServerWorldState"/> del guardado que se está cargando. Solo una vez por carga:
        /// las llamadas siguientes (por ejemplo, desde <c>SaveLoaded</c>) no lo reemplazan.
        /// </summary>
        public static void LoadWorldStateFromSave(Framework.ModContext ctx)
        {
            if (stateLoadedForCurrentSave || Game1.IsClient || (SaveGame.loaded == null && !Context.IsWorldReady))
                return;

            ServerWorldState state = ctx.Helper.Data.ReadSaveData<ServerWorldState>(ServerWorldState.SaveDataKey) ?? new ServerWorldState();
            if (state.Migrate())
                ctx.Monitor.Log($"ServerWorldState migrado al esquema v{state.SchemaVersion}.", LogLevel.Info);

            ctx.WorldState = state;
            stateLoadedForCurrentSave = true;
            ctx.Monitor.Log($"ServerWorldState cargado: {state.Players.Count} jugadores, {state.Doors.Count} puertas asignadas, {state.RescheduledFestivals.Count} festivales reprogramados.", LogLevel.Info);
        }

        private void OnSaveLoaded(object? sender, SaveLoadedEventArgs e)
        {
            if (!Context.IsMainPlayer)
                return;

            LoadWorldStateFromSave(context);

            Framework.PlayerStateFileWriter.ResetLoadId();
            Framework.PlayerStateFileWriter.TryWriteSnapshot(context, "SaveLoaded");
        }

        private void OnSaving(object? sender, SavingEventArgs e)
        {
            if (!Context.IsMainPlayer)
                return;

            FlushToSaveData(context, "Saving");
        }

        private void OnSaved(object? sender, SavedEventArgs e)
        {
            if (!Context.IsMainPlayer)
                return;

            Framework.PlayerStateFileWriter.TryWriteSnapshot(context, "Saved");
        }

        /// <summary>
        /// Vuelca <see cref="ServerWorldState"/> a los datos de la partida para que el siguiente guardado lo incluya.
        /// Hay que llamarlo antes de cada <c>SaveGame.Save()</c> que lance el mod: no consta que SMAPI dispare
        /// <c>GameLoop.Saving</c> en un guardado que no pasa por el menú de guardado nativo (TASK-1602, gap G1).
        /// </summary>
        /// <param name="context">Contexto del mod.</param>
        /// <param name="reason">Quién pide el volcado; solo para el log.</param>
        /// <returns><c>false</c> si no se pudo escribir; el guardado seguiría con el último estado volcado.</returns>
        public static bool FlushToSaveData(Framework.ModContext context, string reason)
        {
            if (!Context.IsMainPlayer)
                return false;

            try
            {
                if (!string.Equals(reason, "Saving", StringComparison.Ordinal))
                {
                    PreSaveHooks.InvokeAll(ex =>
                        context.Monitor.Log($"Error en hook pre-guardado ({reason}): {ex.Message}", LogLevel.Warn));
                }

                if (Game1.player != null && context.WorldState.Players.TryGetValue(Game1.player.UniqueMultiplayerID, out var hostRecord))
                {
                    hostRecord.LastSeenUtc = DateTimeOffset.UtcNow;
                    if (hostRecord.OfflineStaminaAnchorUtc == DateTimeOffset.MinValue)
                    {
                        hostRecord.OfflineStaminaAnchorUtc = DateTimeOffset.UtcNow;
                    }
                    if (hostRecord.OfflineHealthAnchorUtc == DateTimeOffset.MinValue)
                    {
                        hostRecord.OfflineHealthAnchorUtc = DateTimeOffset.UtcNow;
                    }
                }

                EconomyModule.PrepareFoodBuffsForSave(context);
                ShippingBinPersistenceModule.PrepareForSave(context);
                context.Helper.Data.WriteSaveData(ServerWorldState.SaveDataKey, context.WorldState);
                Framework.PlayerStateFileWriter.TryWriteSnapshot(context, reason);
                context.Monitor.Log($"ServerWorldState guardado en la partida maestra ({reason}).", LogLevel.Trace);
                return true;
            }
            catch (Exception ex)
            {
                context.Monitor.Log($"No se pudo volcar ServerWorldState antes del guardado ({reason}); se guardará el último estado volcado: {ex}", LogLevel.Error);
                return false;
            }
        }
    }
}
