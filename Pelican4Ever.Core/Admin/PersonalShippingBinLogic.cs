using System;
using System.Collections.Generic;
using System.Linq;

namespace Pelican4Ever.Core.Admin
{
    /// <summary>
    /// Un objeto de un cajón de envío personal guardado aparte de la partida.
    /// </summary>
    public sealed class StoredShippingBinItem
    {
        /// <summary>Id cualificado del objeto (<c>(O)24</c>); sirve para recrearlo si falla <see cref="ItemXml"/>.</summary>
        public string QualifiedItemId { get; set; } = string.Empty;

        /// <summary>Cantidad del montón.</summary>
        public int Stack { get; set; } = 1;

        /// <summary>Calidad (0 normal, 1 plata, 2 oro, 4 iridio).</summary>
        public int Quality { get; set; }

        /// <summary>Nombre visible al guardar, solo para registros.</summary>
        public string DisplayName { get; set; } = string.Empty;

        /// <summary>
        /// Objeto serializado con el <c>XmlSerializer</c> del juego: conserva sabor, precio y demás campos.
        /// Nulo si no se pudo serializar; entonces se recrea con <see cref="QualifiedItemId"/>, <see cref="Stack"/> y <see cref="Quality"/>.
        /// </summary>
        public string? ItemXml { get; set; }
    }

    /// <summary>
    /// Copia de los cajones de envío personales que el juego no guarda.
    /// Con carteras separadas, Stardew Valley mete cada envío en <c>Farmer.personalShippingBin</c>, un campo
    /// <c>[XmlIgnore]</c>: vanilla solo guarda de noche, con los cajones ya cobrados y vacíos. Pelican 4Ever recarga
    /// a mitad de día (checkpoint y reinicio), así que sin esta copia lo enviado ese día se pierde sin cobrarse.
    /// </summary>
    public sealed class PersonalShippingBinSnapshot
    {
        /// <summary>Clave en los datos de la partida (<c>Helper.Data.WriteSaveData</c>).</summary>
        public const string SaveDataKey = "Pelican4Ever.PersonalShippingBins";

        /// <summary>Día de juego (<c>Game1.Date.TotalDays</c>) al que pertenecen los cajones, o -1 si no hay copia.</summary>
        public int GameDay { get; set; } = -1;

        /// <summary>Objetos por jugador (clave: <c>UniqueMultiplayerID</c>); solo jugadores con el cajón no vacío.</summary>
        public Dictionary<long, List<StoredShippingBinItem>> Bins { get; set; } = new();
    }

    /// <summary>Decisiones puras sobre la copia de los cajones de envío personales.</summary>
    public static class PersonalShippingBinLogic
    {
        /// <summary>
        /// Construye la copia del día <paramref name="gameDay"/> descartando cajones vacíos y montones sin cantidad.
        /// </summary>
        public static PersonalShippingBinSnapshot Build(
            int gameDay,
            IEnumerable<KeyValuePair<long, IEnumerable<StoredShippingBinItem>>> binsByPlayer)
        {
            if (binsByPlayer == null)
                throw new ArgumentNullException(nameof(binsByPlayer));

            var snapshot = new PersonalShippingBinSnapshot { GameDay = gameDay };
            foreach (var pair in binsByPlayer)
            {
                List<StoredShippingBinItem> items = (pair.Value ?? Enumerable.Empty<StoredShippingBinItem>())
                    .Where(i => i != null && i.Stack > 0 && (!string.IsNullOrWhiteSpace(i.QualifiedItemId) || !string.IsNullOrWhiteSpace(i.ItemXml)))
                    .ToList();
                if (items.Count > 0)
                    snapshot.Bins[pair.Key] = items;
            }

            return snapshot;
        }

        /// <summary>
        /// Indica si la copia debe devolverse a los cajones al cargar la partida del día <paramref name="loadedGameDay"/>.
        /// Solo con carteras separadas (si no, el cajón compartido ya se guarda) y solo si la copia es de ese mismo día:
        /// una copia de otro día ya se cobró o no corresponde a esta partida.
        /// </summary>
        public static bool ShouldRestore(PersonalShippingBinSnapshot? snapshot, int loadedGameDay, bool useSeparateWallets) =>
            useSeparateWallets
            && snapshot != null
            && snapshot.GameDay >= 0
            && snapshot.GameDay == loadedGameDay
            && snapshot.Bins.Any(b => b.Value != null && b.Value.Count > 0);

        /// <summary>Total de unidades guardadas (suma de montones).</summary>
        public static int CountUnits(PersonalShippingBinSnapshot? snapshot) =>
            snapshot == null
                ? 0
                : snapshot.Bins.Values.Where(v => v != null).SelectMany(v => v).Sum(i => Math.Max(0, i.Stack));
    }
}
