using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;
using Pelican4Ever.Core.Admin;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Inventories;

namespace Pelican4Ever.Modules
{
    /// <summary>
    /// Guarda y repone los cajones de envío personales de los farmhands, que el juego no serializa
    /// (<c>Farmer.personalShippingBin</c> es <c>[XmlIgnore]</c>; solo el del anfitrión viaja en <c>SaveGame.shippingBin</c>).
    /// Sin esto, un reinicio o una restauración a mitad de día vacía sus cajones y lo enviado ese día no se cobra.
    /// <para>
    /// La copia viaja en los datos de la partida (<see cref="PersonalShippingBinSnapshot.SaveDataKey"/>) y se escribe en
    /// cada guardado del mod o nativo desde <see cref="PersistenceModule.FlushToSaveData"/>. Al cargar, se repone solo si
    /// es del mismo día de juego: el guardado nocturno se hace con los cajones ya cobrados y vacíos.
    /// </para>
    /// </summary>
    public sealed class ShippingBinPersistenceModule : Framework.IModule
    {
        private static Framework.ModContext? context;
        private static XmlSerializer? itemSerializer;

        public string Name => "ShippingBinPersistence";

        public Framework.ModuleSide Side => Framework.ModuleSide.Host;

        public void Register(Framework.ModContext ctx)
        {
            context = ctx;
            ctx.Helper.Events.GameLoop.SaveLoaded += OnSaveLoaded;
        }

        /// <summary>Cuenta las unidades que hay ahora mismo en los cajones de envío personales.</summary>
        public static int CountPendingUnits()
        {
            if (!Context.IsWorldReady || !Context.IsMainPlayer || !Game1.player.team.useSeparateWallets.Value)
                return 0;

            int units = 0;
            foreach (Farmer farmer in Game1.getAllFarmers())
            {
                if (farmer == null || farmer.isUnclaimedFarmhand)
                    continue;
                foreach (Item? item in farmer.personalShippingBin.Value ?? new Inventory())
                    units += item == null ? 0 : Math.Max(0, item.Stack);
            }

            return units;
        }

        /// <summary>
        /// Escribe la copia de los cajones en los datos de la partida para que el guardado en curso la incluya.
        /// Lo llama <see cref="PersistenceModule.FlushToSaveData"/> antes de cada guardado; no lanza excepciones.
        /// </summary>
        public static void PrepareForSave(Framework.ModContext ctx)
        {
            if (!Context.IsMainPlayer || Game1.player?.team == null)
                return;

            try
            {
                int gameDay = Game1.Date.TotalDays;
                PersonalShippingBinSnapshot snapshot;
                if (!Game1.player.team.useSeparateWallets.Value)
                {
                    // Con cartera compartida el juego usa Farm.shippingBin, que sí se guarda.
                    snapshot = new PersonalShippingBinSnapshot { GameDay = gameDay };
                }
                else
                {
                    var bins = new List<KeyValuePair<long, IEnumerable<StoredShippingBinItem>>>();
                    foreach (Farmer farmer in Game1.getAllFarmhands())
                    {
                        // El cajón del anfitrión lo guarda el juego (SaveGame.shippingBin); copiarlo lo duplicaría.
                        if (farmer == null || farmer.isUnclaimedFarmhand || farmer.IsMainPlayer)
                            continue;
                        IInventory? bin = farmer.personalShippingBin.Value;
                        if (bin == null || bin.Count == 0)
                            continue;
                        bins.Add(new KeyValuePair<long, IEnumerable<StoredShippingBinItem>>(
                            farmer.UniqueMultiplayerID,
                            bin.Where(i => i != null).Select(i => ToStored(ctx, i!)).ToList()));
                    }

                    snapshot = PersonalShippingBinLogic.Build(gameDay, bins);
                }

                ctx.Helper.Data.WriteSaveData(PersonalShippingBinSnapshot.SaveDataKey, snapshot);
                int units = PersonalShippingBinLogic.CountUnits(snapshot);
                if (units > 0)
                {
                    ctx.Monitor.Log(
                        $"[ShippingBin] Copia de cajones personales del día {gameDay}: {units} objeto(s) de {snapshot.Bins.Count} jugador(es).",
                        LogLevel.Trace);
                }
            }
            catch (Exception ex)
            {
                ctx.Monitor.Log($"[ShippingBin] No se pudo copiar los cajones de envío personales: {ex}", LogLevel.Error);
            }
        }

        private static void OnSaveLoaded(object? sender, SaveLoadedEventArgs e)
        {
            if (context == null || !Context.IsMainPlayer)
                return;

            try
            {
                Restore(context);
            }
            catch (Exception ex)
            {
                context.Monitor.Log($"[ShippingBin] No se pudieron reponer los cajones de envío personales: {ex}", LogLevel.Error);
            }
        }

        private static void Restore(Framework.ModContext ctx)
        {
            PersonalShippingBinSnapshot? snapshot =
                ctx.Helper.Data.ReadSaveData<PersonalShippingBinSnapshot>(PersonalShippingBinSnapshot.SaveDataKey);
            int today = Game1.Date.TotalDays;
            bool separate = Game1.player.team.useSeparateWallets.Value;
            if (!PersonalShippingBinLogic.ShouldRestore(snapshot, today, separate))
            {
                if (snapshot != null && snapshot.Bins.Count > 0 && snapshot.GameDay != today)
                {
                    ctx.Monitor.Log(
                        $"[ShippingBin] Copia de cajones del día {snapshot.GameDay} descartada: la partida cargada es del día {today}.",
                        LogLevel.Info);
                }
                return;
            }

            var farmers = Game1.getAllFarmers().Where(f => f != null).ToDictionary(f => f.UniqueMultiplayerID);
            int restoredUnits = 0;
            int restoredPlayers = 0;
            int fallbacks = 0;
            foreach (var pair in snapshot!.Bins)
            {
                if (!farmers.TryGetValue(pair.Key, out Farmer? farmer) || farmer.isUnclaimedFarmhand || farmer.IsMainPlayer)
                {
                    ctx.Monitor.Log($"[ShippingBin] El jugador {pair.Key} ya no existe; no se reponen sus {pair.Value.Count} montón(es).", LogLevel.Warn);
                    continue;
                }

                IInventory bin = farmer.personalShippingBin.Value;
                if (bin.Count > 0)
                {
                    // Al cargar el cajón siempre llega vacío; si no, otro mod lo ha rellenado y no se duplica.
                    ctx.Monitor.Log($"[ShippingBin] El cajón de {farmer.Name} ya tiene objetos al cargar; no se repone.", LogLevel.Warn);
                    continue;
                }

                foreach (StoredShippingBinItem stored in pair.Value)
                {
                    Item? item = FromStored(stored, out bool usedFallback);
                    if (item == null)
                    {
                        ctx.Monitor.Log($"[ShippingBin] No se pudo recrear {stored.DisplayName} ({stored.QualifiedItemId}) x{stored.Stack} de {farmer.Name}.", LogLevel.Error);
                        continue;
                    }

                    if (usedFallback)
                        fallbacks++;
                    bin.Add(item);
                    restoredUnits += item.Stack;
                }

                restoredPlayers++;
            }

            ctx.Monitor.Log(
                $"[ShippingBin] Cajones de envío personales repuestos: {restoredUnits} objeto(s) de {restoredPlayers} jugador(es) (día {today})"
                + (fallbacks > 0 ? $"; {fallbacks} recreado(s) solo por id, calidad y cantidad." : "."),
                LogLevel.Info);
        }

        private static StoredShippingBinItem ToStored(Framework.ModContext ctx, Item item)
        {
            var stored = new StoredShippingBinItem
            {
                QualifiedItemId = item.QualifiedItemId ?? string.Empty,
                Stack = item.Stack,
                Quality = item.Quality,
                DisplayName = item.DisplayName ?? item.Name ?? string.Empty
            };

            try
            {
                using var writer = new StringWriter();
                ItemSerializer.Serialize(writer, item);
                stored.ItemXml = writer.ToString();
            }
            catch (Exception ex)
            {
                ctx.Monitor.Log($"[ShippingBin] {stored.DisplayName} ({stored.QualifiedItemId}) no se pudo serializar; se guardará por id: {ex.GetBaseException().Message}", LogLevel.Trace);
            }

            return stored;
        }

        private static Item? FromStored(StoredShippingBinItem stored, out bool usedFallback)
        {
            usedFallback = false;
            if (!string.IsNullOrWhiteSpace(stored.ItemXml))
            {
                try
                {
                    using var reader = XmlReader.Create(new StringReader(stored.ItemXml!));
                    if (ItemSerializer.Deserialize(reader) is Item item)
                        return item;
                }
                catch (Exception)
                {
                    // Se recrea por id más abajo.
                }
            }

            if (string.IsNullOrWhiteSpace(stored.QualifiedItemId) || stored.Stack <= 0)
                return null;

            usedFallback = true;
            return ItemRegistry.Create(stored.QualifiedItemId, stored.Stack, stored.Quality, allowNull: true);
        }

        /// <summary>Serializador de <see cref="Item"/> con los tipos derivados que declara el juego (<c>XmlInclude</c>).</summary>
        private static XmlSerializer ItemSerializer => itemSerializer ??= new XmlSerializer(typeof(Item));
    }
}
