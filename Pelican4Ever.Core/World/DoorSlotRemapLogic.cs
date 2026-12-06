using System;
using System.Collections.Generic;
using System.Linq;

namespace Pelican4Ever.Core.World
{
    /// <summary>
    /// Reasignación de portales a residencias decidida por el servidor (<c>DoorSlotOverrides</c>, v0.5.8).
    /// <para>
    /// El catálogo <c>assets/doors.json</c> fija qué residencia hay detrás de cada portal (<c>DefaultSlotId</c>) y lo
    /// leen el host y todos los clientes. Para llevar una residencia a otro portal —p. ej. sacar las dos del norte
    /// de la Plaza al primer puente— había que publicar otro catálogo, y aun así el estado guardado seguía apuntando
    /// al portal viejo: al cargar, <see cref="ServerWorldState.NormalizeDoorAssignments"/> liberaba el reclamo porque
    /// su residencia ya no coincidía con la del catálogo, y el vecino perdía su casa.
    /// </para>
    /// <para>
    /// Aquí la granja no se mueve: <c>Pelican4Ever_Farm_NN</c> conserva su mapa, edificios, cultivos y anexos.
    /// Solo cambia el portal que lleva a ella, y el reclamo se traslada a ese portal antes de normalizar.
    /// </para>
    /// </summary>
    public static class DoorSlotRemapLogic
    {
        /// <summary>
        /// Aplica las reasignaciones al catálogo (<c>DoorId → DefaultSlotId</c>). Si alguna es inválida no se aplica
        /// ninguna: una tabla a medias dejaría dos portales hacia la misma casa o una casa sin portal.
        /// </summary>
        /// <param name="catalog">Catálogo original de <c>doors.json</c>.</param>
        /// <param name="overrides">Reasignaciones del servidor (<c>DoorId → SlotId</c>); vacío o nulo = sin cambios.</param>
        /// <param name="isDoorReachable">Si un portal existe con la configuración actual (ubicación de la plaza presente).</param>
        /// <param name="errors">Motivos por los que se rechazó la tabla; vacío si se aplicó o no había nada.</param>
        public static Dictionary<string, string> Apply(
            IReadOnlyDictionary<string, string> catalog,
            IReadOnlyDictionary<string, string>? overrides,
            Func<string, bool> isDoorReachable,
            out List<string> errors)
        {
            errors = new List<string>();
            var result = new Dictionary<string, string>(catalog, StringComparer.OrdinalIgnoreCase);
            if (overrides == null || overrides.Count == 0)
                return result;

            var catalogSlots = new HashSet<string>(catalog.Values, StringComparer.OrdinalIgnoreCase);
            foreach ((string doorId, string slotId) in overrides)
            {
                if (!catalog.ContainsKey(doorId))
                    errors.Add($"El portal '{doorId}' no existe en el catálogo.");
                else if (string.IsNullOrWhiteSpace(slotId) || !catalogSlots.Contains(slotId))
                    errors.Add($"La residencia '{slotId}' asignada a '{doorId}' no existe en el catálogo.");
                else if (!isDoorReachable(doorId))
                    errors.Add($"El portal '{doorId}' no existe con el FarmSlotCount actual: '{slotId}' quedaría sin entrada.");
                else
                    result[doorId] = slotId;
            }

            foreach (IGrouping<string, string> duplicated in result
                .GroupBy(kv => kv.Value, kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1))
            {
                errors.Add($"La residencia '{duplicated.Key}' quedaría detrás de varios portales: {string.Join(", ", duplicated.OrderBy(d => d, StringComparer.Ordinal))}.");
            }

            if (errors.Count > 0)
                return new Dictionary<string, string>(catalog, StringComparer.OrdinalIgnoreCase);
            return result;
        }

        /// <summary>
        /// Traslada cada reclamo al portal que ahora lleva a su residencia, conservando el registro completo
        /// (dueño, inquilino, solicitudes, política, amigos y tipo de granja). Debe ejecutarse antes de
        /// <see cref="ServerWorldState.NormalizeDoorAssignments"/>. Devuelve <c>portal viejo → portal nuevo</c>.
        /// </summary>
        public static Dictionary<string, string> RekeyClaims(
            ServerWorldState state,
            IReadOnlyDictionary<string, string> effectiveCatalog)
        {
            var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var doorBySlot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach ((string doorId, string slotId) in effectiveCatalog)
                doorBySlot.TryAdd(slotId, doorId);

            var rekeyed = new Dictionary<string, DoorAssignment>(StringComparer.OrdinalIgnoreCase);
            var pending = new List<KeyValuePair<string, DoorAssignment>>();

            // Primero los que ya están en su sitio: un reclamo bien colocado nunca cede su portal.
            foreach (KeyValuePair<string, DoorAssignment> entry in state.Doors)
            {
                if (effectiveCatalog.TryGetValue(entry.Key, out string? slot)
                    && string.Equals(slot, entry.Value.FarmSlotId, StringComparison.OrdinalIgnoreCase))
                    rekeyed[entry.Key] = entry.Value;
                else
                    pending.Add(entry);
            }

            foreach ((string oldDoorId, DoorAssignment assignment) in pending.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (doorBySlot.TryGetValue(assignment.FarmSlotId ?? string.Empty, out string? newDoorId)
                    && !rekeyed.ContainsKey(newDoorId))
                {
                    assignment.DoorId = newDoorId;
                    rekeyed[newDoorId] = assignment;
                    moved[oldDoorId] = newDoorId;
                }
                else if (!rekeyed.ContainsKey(oldDoorId))
                {
                    // Sin destino: se deja donde estaba y la normalización decide, como hasta ahora.
                    rekeyed[oldDoorId] = assignment;
                }
            }

            state.Doors = rekeyed;
            return moved;
        }

        /// <summary>Firma estable de la tabla, para saber si un cliente debe reconstruir su catálogo.</summary>
        public static string Signature(IReadOnlyDictionary<string, string>? overrides)
        {
            if (overrides == null || overrides.Count == 0)
                return string.Empty;
            return string.Join(";", overrides
                .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => $"{kv.Key}={kv.Value}"));
        }
    }
}
