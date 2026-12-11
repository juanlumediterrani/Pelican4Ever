using System.Linq;
using Pelican4Ever.Core.World;
using Xunit;

namespace Pelican4Ever.Tests
{
    public class HostFarmRetouchesTests
    {
        private static readonly string[] AllowedLayers = { "Back", "Buildings", "Front" };

        [Fact]
        public void Retouches_StayInsideHostFarmMapAndUseKnownLayers()
        {
            foreach (HostFarmRetouch r in HostFarmRetouches.All)
            {
                Assert.InRange(r.X, 0, 79);
                Assert.InRange(r.Y, 0, 64);
                Assert.Contains(r.Layer, AllowedLayers);
                Assert.True(r.TileIndex >= 0);
            }
        }

        [Fact]
        public void Retouches_DoNotRepeatTheSameTile()
        {
            var all = HostFarmRetouches.All.ToList();
            Assert.Equal(all.Count, all.Select(r => (r.Layer, r.X, r.Y)).Distinct().Count());
        }

        [Fact]
        public void WestPassageRetouches_OnlyApplyWhenThePassageExists()
        {
            int always = HostFarmRetouches.NorthWest.Count + HostFarmRetouches.NorthEast.Count;
            Assert.Equal(always, HostFarmRetouches.For(westPassageActive: false).Count());
            Assert.Equal(always + HostFarmRetouches.WestPassage.Count, HostFarmRetouches.For(westPassageActive: true).Count());
        }

        [Fact]
        public void NorthEastRetouches_StayAroundTheNorthEastPortal()
        {
            // Portal 02 (Norte Este) en (62, 1): el árbol retocado lo flanquea en x 61–62, y 0–2
            Assert.All(HostFarmRetouches.NorthEast, r =>
            {
                Assert.Equal("Front", r.Layer);
                Assert.InRange(r.X, 61, 62);
                Assert.InRange(r.Y, 0, 2);
            });
        }

        [Fact]
        public void WestPassageRetouches_MatchTheWestPassageRows()
        {
            // El paso oeste de la Granja Host ocupa las filas 26–27 cuando hay puentes (16 residencias o más)
            PlazaPassage? west = HostPlazaLayout.Find(HostPlazaLayout.HostFarm, 16)?.West;
            Assert.NotNull(west);
            Assert.Null(HostPlazaLayout.Find(HostPlazaLayout.HostFarm, 4)?.West);
            Assert.All(HostFarmRetouches.WestPassage, r => Assert.InRange(r.Y, west!.FirstRow - 1, west.FirstRow + west.RowCount));
        }
    }
}
