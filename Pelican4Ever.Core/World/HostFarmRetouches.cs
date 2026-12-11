using System.Collections.Generic;
using System.Linq;

namespace Pelican4Ever.Core.World
{
    /// <summary>Casilla retocada a mano: capa, posición e índice en la hoja exterior de la granja.</summary>
    public readonly record struct HostFarmRetouch(string Layer, int X, int Y, int TileIndex);

    /// <summary>
    /// Últimos ajustes de casillas de la Granja Host hechos a mano en Tiled (2026-12-10) sobre el mapa generado.
    /// <c>FarmSlotModule.ComposeHostFarmMap</c> los aplica al final de la composición: el mapa se sigue generando
    /// en código y el TMX no se lee nunca.
    /// </summary>
    public static class HostFarmRetouches
    {
        /// <summary>
        /// Desfiladero del portal norte (x 16–20, y 1–8). Las seis primeras sustituyen los remates de sombra que
        /// <c>ClearDoorAreaOnMap</c> pone en x 19–20: el retoque se hizo sobre la versión anterior de ese camino.
        /// </summary>
        public static IReadOnlyList<HostFarmRetouch> NorthWest { get; } = new HostFarmRetouch[]
        {
            new("Back", 20, 1, 350),
            new("Back", 20, 2, 278),
            new("Back", 19, 3, 177),
            new("Back", 20, 4, 587),
            new("Back", 20, 5, 587),
            new("Back", 20, 6, 587),
            new("Back", 17, 3, 205),
            new("Back", 20, 3, 179),
            new("Back", 19, 4, 616),
            new("Back", 19, 5, 612),
            new("Back", 19, 6, 588),
            new("Back", 19, 7, 538),
            new("Back", 16, 8, 566),
            new("Back", 19, 8, 645),
            new("Back", 20, 8, 562),
        };

        /// <summary>
        /// Copa del árbol junto al portal noreste (x 61–62, y 0–2), retocada en Tiled el 2026-12-11
        /// (<c>Pelican4Ever_HostFarmESTAJODER.tmx</c>): la copa se desplaza una columna y se completa en x 62.
        /// </summary>
        public static IReadOnlyList<HostFarmRetouch> NorthEast { get; } = new HostFarmRetouch[]
        {
            new("Front", 61, 0, 45),
            new("Front", 62, 0, 46),
            new("Front", 61, 1, 70),
            new("Front", 62, 1, 71),
            new("Front", 61, 2, 95),
            new("Front", 62, 2, 96),
        };

        /// <summary>Remate del paso oeste hacia los puentes; solo se aplica si el paso existe.</summary>
        public static IReadOnlyList<HostFarmRetouch> WestPassage { get; } = new HostFarmRetouch[]
        {
            new("Back", 6, 25, 225),
            new("Back", 6, 26, 202),
            new("Back", 7, 26, 176),
            new("Back", 6, 28, 587),
            new("Buildings", 6, 26, 155),
            new("Buildings", 6, 28, 394),
            new("Front", 6, 28, 385),
        };

        /// <summary>Retoques que corresponden al mapa según haya o no paso oeste.</summary>
        public static IEnumerable<HostFarmRetouch> For(bool westPassageActive) =>
            westPassageActive ? Always.Concat(WestPassage) : Always;

        /// <summary>Retoques que se aplican siempre, haya o no paso oeste.</summary>
        public static IEnumerable<HostFarmRetouch> Always => NorthWest.Concat(NorthEast);

        /// <summary>Todos los retoques de la Granja Host.</summary>
        public static IEnumerable<HostFarmRetouch> All => Always.Concat(WestPassage);
    }
}
