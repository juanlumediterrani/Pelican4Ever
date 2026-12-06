using System;
using System.Collections.Generic;
using Pelican4Ever.Core.World;
using Xunit;

namespace Pelican4Ever.Tests
{
    /// <summary>
    /// Reasignación de portales a residencias (v0.5.8): la granja no se mueve, cambia el portal que lleva a ella.
    /// </summary>
    public class DoorSlotRemapLogicTests
    {
        private static Dictionary<string, string> Catalogo8() => new(StringComparer.OrdinalIgnoreCase)
        {
            ["Farm_Portal_01"] = "Pelican4Ever_Farm_01",
            ["Farm_Portal_02"] = "Pelican4Ever_Farm_02",
            ["Farm_Portal_03"] = "Pelican4Ever_Farm_03",
            ["Farm_Portal_04"] = "Pelican4Ever_Farm_04",
            ["Farm_Portal_05"] = "Pelican4Ever_Farm_05",
            ["Farm_Portal_06"] = "Pelican4Ever_Farm_06",
            ["Farm_Portal_07"] = "Pelican4Ever_Farm_07",
            ["Farm_Portal_08"] = "Pelican4Ever_Farm_08",
        };

        /// <summary>La tabla pedida el 2026-12-02: Dr4co y mTx al norte del puente 1, el norte de la Plaza libre.</summary>
        private static Dictionary<string, string> NortePlazaAlPuente1() => new(StringComparer.OrdinalIgnoreCase)
        {
            ["Farm_Portal_05"] = "Pelican4Ever_Farm_01",
            ["Farm_Portal_06"] = "Pelican4Ever_Farm_02",
            ["Farm_Portal_01"] = "Pelican4Ever_Farm_05",
            ["Farm_Portal_02"] = "Pelican4Ever_Farm_06",
        };

        private static ServerWorldState EstadoConTresVecinos() => new()
        {
            Doors = new Dictionary<string, DoorAssignment>(StringComparer.OrdinalIgnoreCase)
            {
                ["Farm_Portal_01"] = new DoorAssignment
                {
                    DoorId = "Farm_Portal_01", FarmSlotId = "Pelican4Ever_Farm_01", FarmType = "Combat", OwnerId = 1,
                    Policy = AccessPolicy.Friends, VisitorsCanEdit = true, Friends = new HashSet<long> { 2 },
                    TenantId = 4, PendingTenantRequests = new HashSet<long> { 5 },
                },
                ["Farm_Portal_02"] = new DoorAssignment
                {
                    DoorId = "Farm_Portal_02", FarmSlotId = "Pelican4Ever_Farm_02", FarmType = "Ranching", OwnerId = 2,
                    Policy = AccessPolicy.Public, VisitorsCanEdit = true,
                },
                ["Farm_Portal_03"] = new DoorAssignment
                {
                    DoorId = "Farm_Portal_03", FarmSlotId = "Pelican4Ever_Farm_03", FarmType = "Combat", OwnerId = 3,
                },
            },
        };

        [Fact]
        public void La_reasignacion_cambia_el_portal_y_no_la_residencia()
        {
            Dictionary<string, string> efectivo = DoorSlotRemapLogic.Apply(Catalogo8(), NortePlazaAlPuente1(), _ => true, out var errores);

            Assert.Empty(errores);
            Assert.Equal("Pelican4Ever_Farm_01", efectivo["Farm_Portal_05"]);
            Assert.Equal("Pelican4Ever_Farm_02", efectivo["Farm_Portal_06"]);
            Assert.Equal("Pelican4Ever_Farm_05", efectivo["Farm_Portal_01"]);
            Assert.Equal("Pelican4Ever_Farm_06", efectivo["Farm_Portal_02"]);
            Assert.Equal("Pelican4Ever_Farm_03", efectivo["Farm_Portal_03"]);
        }

        /// <summary>
        /// El fallo que esto previene: al cargar, <see cref="ServerWorldState.NormalizeDoorAssignments"/> libera todo
        /// reclamo cuya residencia no coincide con el catálogo. Sin trasladar antes el reclamo, Dr4co y mTx habrían
        /// perdido su casa en el primer arranque con la tabla nueva.
        /// </summary>
        [Fact]
        public void Los_reclamos_viajan_con_su_residencia_y_la_normalizacion_no_los_libera()
        {
            Dictionary<string, string> efectivo = DoorSlotRemapLogic.Apply(Catalogo8(), NortePlazaAlPuente1(), _ => true, out _);
            ServerWorldState estado = EstadoConTresVecinos();

            Dictionary<string, string> movidos = DoorSlotRemapLogic.RekeyClaims(estado, efectivo);
            List<string> liberados = estado.NormalizeDoorAssignments(efectivo);

            Assert.Empty(liberados);
            Assert.Equal("Farm_Portal_05", movidos["Farm_Portal_01"]);
            Assert.Equal("Farm_Portal_06", movidos["Farm_Portal_02"]);
            Assert.False(estado.Doors.ContainsKey("Farm_Portal_01"));
            Assert.False(estado.Doors.ContainsKey("Farm_Portal_02"));

            DoorAssignment dr4co = estado.Doors["Farm_Portal_05"];
            Assert.Equal("Farm_Portal_05", dr4co.DoorId);
            Assert.Equal("Pelican4Ever_Farm_01", dr4co.FarmSlotId);
            Assert.Equal(1, dr4co.OwnerId);
            Assert.Equal("Combat", dr4co.FarmType);
            Assert.Equal(AccessPolicy.Friends, dr4co.Policy);
            Assert.True(dr4co.VisitorsCanEdit);
            Assert.Contains(2L, dr4co.Friends);
            Assert.Equal(4L, dr4co.TenantId);

            Assert.Equal(2, estado.Doors["Farm_Portal_06"].OwnerId);
            Assert.Equal(3, estado.Doors["Farm_Portal_03"].OwnerId);
        }

        [Fact]
        public void Aplicar_dos_veces_no_mueve_nada_mas()
        {
            Dictionary<string, string> efectivo = DoorSlotRemapLogic.Apply(Catalogo8(), NortePlazaAlPuente1(), _ => true, out _);
            ServerWorldState estado = EstadoConTresVecinos();
            DoorSlotRemapLogic.RekeyClaims(estado, efectivo);

            Assert.Empty(DoorSlotRemapLogic.RekeyClaims(estado, efectivo));
        }

        [Fact]
        public void Quitar_la_tabla_devuelve_los_reclamos_a_su_portal_original()
        {
            Dictionary<string, string> efectivo = DoorSlotRemapLogic.Apply(Catalogo8(), NortePlazaAlPuente1(), _ => true, out _);
            ServerWorldState estado = EstadoConTresVecinos();
            DoorSlotRemapLogic.RekeyClaims(estado, efectivo);

            Dictionary<string, string> movidos = DoorSlotRemapLogic.RekeyClaims(estado, Catalogo8());

            Assert.Equal("Farm_Portal_01", movidos["Farm_Portal_05"]);
            Assert.Equal(1, estado.Doors["Farm_Portal_01"].OwnerId);
            Assert.Empty(estado.NormalizeDoorAssignments(Catalogo8()));
        }

        [Fact]
        public void Una_residencia_tras_dos_portales_invalida_la_tabla_entera()
        {
            var tabla = new Dictionary<string, string> { ["Farm_Portal_05"] = "Pelican4Ever_Farm_01" };

            Dictionary<string, string> efectivo = DoorSlotRemapLogic.Apply(Catalogo8(), tabla, _ => true, out var errores);

            Assert.Contains(errores, e => e.Contains("Pelican4Ever_Farm_01"));
            Assert.Equal(Catalogo8(), efectivo);
        }

        /// <summary>Con FarmSlotCount=4 no existe el puente 1: llevar allí una residencia la dejaría sin entrada.</summary>
        [Fact]
        public void Un_portal_que_no_existe_con_la_configuracion_actual_invalida_la_tabla()
        {
            Dictionary<string, string> efectivo = DoorSlotRemapLogic.Apply(
                Catalogo8(), NortePlazaAlPuente1(), puerta => puerta is "Farm_Portal_01" or "Farm_Portal_02" or "Farm_Portal_03" or "Farm_Portal_04",
                out var errores);

            Assert.NotEmpty(errores);
            Assert.Equal(Catalogo8(), efectivo);
        }

        [Fact]
        public void Portales_y_residencias_desconocidos_se_rechazan()
        {
            DoorSlotRemapLogic.Apply(Catalogo8(), new Dictionary<string, string> { ["Farm_Portal_99"] = "Pelican4Ever_Farm_01" }, _ => true, out var e1);
            DoorSlotRemapLogic.Apply(Catalogo8(), new Dictionary<string, string> { ["Farm_Portal_01"] = "Pelican4Ever_Farm_42" }, _ => true, out var e2);

            Assert.NotEmpty(e1);
            Assert.NotEmpty(e2);
        }

        [Fact]
        public void Sin_tabla_el_catalogo_queda_igual_y_la_firma_vacia()
        {
            Assert.Equal(Catalogo8(), DoorSlotRemapLogic.Apply(Catalogo8(), null, _ => true, out var errores));
            Assert.Empty(errores);
            Assert.Equal(string.Empty, DoorSlotRemapLogic.Signature(null));
            Assert.Equal(DoorSlotRemapLogic.Signature(NortePlazaAlPuente1()), DoorSlotRemapLogic.Signature(new Dictionary<string, string>(NortePlazaAlPuente1())));
        }
    }
}
