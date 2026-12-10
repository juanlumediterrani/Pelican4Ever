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
            foreach (HostFarmRetouch r in HostFarmRetouches.NorthWest.Concat(HostFarmRetouches.WestPassage))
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
            var all = HostFarmRetouches.NorthWest.Concat(HostFarmRetouches.WestPassage).ToList();
            Assert.Equal(all.Count, all.Select(r => (r.Layer, r.X, r.Y)).Distinct().Count());
        }

        [Fact]
        public void WestPassageRetouches_OnlyApplyWhenThePassageExists()
        {
            Assert.Equal(HostFarmRetouches.NorthWest.Count, HostFarmRetouches.For(westPassageActive: false).Count());
            Assert.Equal(
                HostFarmRetouches.NorthWest.Count + HostFarmRetouches.WestPassage.Count,
                HostFarmRetouches.For(westPassageActive: true).Count());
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
