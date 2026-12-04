using System;

namespace Pelican4Ever.Core.World
{
    public record FurnitureTargetCoordinate(string ItemKey, int TargetX, int TargetY, int Rotation = 0);

    /// <summary>
    /// Lógica de distribución espacial armónica y espaciosa para el interior de las residencias (FarmHouse 12x12).
    /// Evita que el mobiliario quede apelotonado contra la pared superior (Y=4).
    /// </summary>
    public static class ResidenceInteriorLogic
    {
        // Posiciones mejoradas, espaciosas y alineadas con la Farmhouse vanilla
        public static readonly FurnitureTargetCoordinate BedPlacement = new("Bed", 9, 8, 0);
        public static readonly FurnitureTargetCoordinate TenantBedPlacement = new("TenantBed", 7, 8, 0);
        public const int HostAgentSafeWakeX = 5;
        public const int HostAgentSafeWakeY = 9;
        public const int FarmHouseDoorInteriorX = 3;
        public const int FarmHouseDoorInteriorY = 11;
        public const int FarmHouseExitWarpY = 12;

        /// <summary>Indica si una casilla cae dentro de la huella estándar 2×3 de una cama.</summary>
        public static bool IsInBedFootprint(int tileX, int tileY, int bedX, int bedY, int width = 2, int height = 3)
        {
            return tileX >= bedX && tileX < bedX + width && tileY >= bedY && tileY < bedY + height;
        }

        /// <summary>
        /// Determina la casilla interior segura para despertar o mantener al anfitrión agente en <c>FarmHouse</c>
        /// sin pisar la cama ni la salida.
        /// </summary>
        public static (int X, int Y) ResolveHostAgentWakeTile(
            bool currentlyInFarmHouse,
            int currentX,
            int currentY,
            bool currentTileSafe)
        {
            if (currentlyInFarmHouse
                && currentTileSafe
                && !IsInBedFootprint(currentX, currentY, BedPlacement.TargetX, BedPlacement.TargetY)
                && !(currentX == FarmHouseDoorInteriorX && currentY >= FarmHouseDoorInteriorY))
            {
                return (currentX, currentY);
            }

            return (HostAgentSafeWakeX, HostAgentSafeWakeY);
        }
        public static readonly FurnitureTargetCoordinate DiningTablePlacement = new("Table", 5, 6, 0);
        public static readonly FurnitureTargetCoordinate DiningChairPlacement = new("Chair", 4, 6, 1);
        public static readonly FurnitureTargetCoordinate TvPlacement = new("TV", 1, 4, 0);
        public static readonly FurnitureTargetCoordinate FireplacePlacement = new("Fireplace", 8, 4, 0);
        public static readonly FurnitureTargetCoordinate RugPlacement = new("Rug", 6, 8, 0);
        public static readonly FurnitureTargetCoordinate WindowPlacement = new("Window", 3, 1, 0);
        public static readonly FurnitureTargetCoordinate TreePaintingPlacement = new("Tree", 5, 1, 0);
        public static readonly FurnitureTargetCoordinate PlantPlacement = new("Plant", 1, 10, 0);
        public static readonly FurnitureTargetCoordinate StarterChestPlacement = new("StarterChest", 2, 9, 0);

        /// <summary>
        /// Comprueba si un mueble está en una posición inicial comprimida, bugueada o errónea
        /// (como la TV girada lateralmente, la mesa apretada al norte o la cama/planta encajadas en la esquina superior izquierda).
        /// </summary>
        public static bool IsMisplacedStarterFurniture(string? itemName, int tileX, int tileY, int rotation = 0)
        {
            if (string.IsNullOrWhiteSpace(itemName)) return false;

            // Mesa de comedor comprimida en (5, 4) o contra pared norte (Y <= 4)
            if (itemName.Contains("Table", StringComparison.OrdinalIgnoreCase) && tileX == 5 && tileY <= 4)
                return true;

            // Silla de comedor comprimida en (4, 4) o contra pared norte (Y <= 4)
            if (itemName.Contains("Chair", StringComparison.OrdinalIgnoreCase) && tileX == 4 && tileY <= 4)
                return true;

            // TV rotado lateralmente (rotation != 0) o ubicado en (1, 5) del glitch anterior o metido en la pared (Y <= 3)
            if (itemName.Contains("TV", StringComparison.OrdinalIgnoreCase) && (rotation != 0 || (tileX == 1 && tileY == 5) || tileY <= 3))
                return true;

            // Cama encajada en el rincón superior izquierdo / vacío (X <= 2, Y <= 3)
            if (itemName.Contains("Bed", StringComparison.OrdinalIgnoreCase) && tileX <= 2 && tileY <= 3)
                return true;

            // Planta encajada sobre el cabecero de la cama (X <= 2, Y <= 3)
            if (itemName.Contains("Plant", StringComparison.OrdinalIgnoreCase) && tileX <= 2 && tileY <= 3)
                return true;

            return false;
        }

        /// <summary>
        /// Comprueba si un mueble está en la posición por defecto apretada contra la pared norte (Y &lt;= 4).
        /// </summary>
        public static bool IsCrampedNorthWallPlacement(string? itemName, int tileX, int tileY)
        {
            return IsMisplacedStarterFurniture(itemName, tileX, tileY, 0);
        }

        /// <summary>
        /// Comprueba que el pasillo principal desde la puerta sur (X=3, Y=11) hasta el centro de la sala
        /// esté 100% despejado y libre de colisiones.
        /// </summary>
        public static bool IsWalkwayTile(int tileX, int tileY)
        {
            // Pasillo directo desde la puerta (3, 11) hacia arriba (3, 7..11)
            return tileX == 3 && tileY >= 7 && tileY <= 11;
        }

        /// <summary>Marca en el <c>modData</c> de <c>_Home</c>: el mobiliario de inicio ya se ordenó (ADR-0014 §3).</summary>
        public const string StarterArrangedModDataKey = "Pelican4Ever.StarterFurnitureArranged";

        /// <summary>Marca en el <c>modData</c> de <c>_Home</c>: id del inquilino para el que ya se puso su cama.</summary>
        public const string TenantBedForModDataKey = "Pelican4Ever.TenantBedFor";

        /// <summary>
        /// El mobiliario de inicio se ordena una sola vez por residencia, en el host y con la casa sin mejorar.
        /// Repetirlo al entrar deshacía las colocaciones de los residentes (TASK-2901).
        /// </summary>
        public static bool ShouldArrangeStarterInterior(bool isHost, int upgradeLevel, string? arrangedMarker) =>
            isHost && upgradeLevel <= 0 && string.IsNullOrEmpty(arrangedMarker);

        /// <summary>
        /// La cama del inquilino se coloca una vez por inquilino. Si un residente la recoge para moverla,
        /// no se vuelve a crear otra (evita duplicarla).
        /// </summary>
        public static (bool AddBed, bool WriteMarker) DecideTenantBed(bool isHost, long? tenantId, string? tenantBedMarker, int bedCount)
        {
            if (!isHost || !tenantId.HasValue || tenantId.Value == 0)
                return (false, false);
            if (string.Equals(tenantBedMarker, tenantId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal))
                return (false, false);
            return (bedCount < 2, true);
        }
    }
}
