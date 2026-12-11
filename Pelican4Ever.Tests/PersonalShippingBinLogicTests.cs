using System.Collections.Generic;
using Pelican4Ever.Core.Admin;
using Xunit;

namespace Pelican4Ever.Tests;

public class PersonalShippingBinLogicTests
{
    private static StoredShippingBinItem Item(string id, int stack, int quality = 0) =>
        new() { QualifiedItemId = id, Stack = stack, Quality = quality, DisplayName = id };

    private static KeyValuePair<long, IEnumerable<StoredShippingBinItem>> Bin(long player, params StoredShippingBinItem[] items) =>
        new(player, items);

    [Fact]
    public void Build_KeepsOnlyNonEmptyBinsAndPositiveStacks()
    {
        PersonalShippingBinSnapshot snapshot = PersonalShippingBinLogic.Build(31, new[]
        {
            Bin(1, Item("(O)24", 5), Item("(O)188", 0)),
            Bin(2),
            Bin(3, Item("", 2)),
        });

        Assert.Equal(31, snapshot.GameDay);
        Assert.Single(snapshot.Bins);
        Assert.Single(snapshot.Bins[1]);
        Assert.Equal(5, PersonalShippingBinLogic.CountUnits(snapshot));
    }

    [Fact]
    public void ShouldRestore_OnlySameDayWithSeparateWallets()
    {
        PersonalShippingBinSnapshot snapshot = PersonalShippingBinLogic.Build(31, new[] { Bin(1, Item("(O)24", 5)) });

        Assert.True(PersonalShippingBinLogic.ShouldRestore(snapshot, 31, useSeparateWallets: true));
        // El guardado nocturno es del día siguiente y se hace con los cajones ya cobrados: nunca se repone otro día.
        Assert.False(PersonalShippingBinLogic.ShouldRestore(snapshot, 32, useSeparateWallets: true));
        // Con cartera compartida el juego guarda Farm.shippingBin por sí mismo.
        Assert.False(PersonalShippingBinLogic.ShouldRestore(snapshot, 31, useSeparateWallets: false));
        Assert.False(PersonalShippingBinLogic.ShouldRestore(null, 31, useSeparateWallets: true));
        Assert.False(PersonalShippingBinLogic.ShouldRestore(PersonalShippingBinLogic.Build(31, new[] { Bin(1) }), 31, true));
    }

    [Fact]
    public void ProgressAtRisk_ReportsPendingShippingBinUnits()
    {
        ProgressAtRiskDto risk = AgentHostLogic.EvaluateProgressAtRisk(31, 1300, 1, 1, pendingShippingBinUnits: 12);

        Assert.Equal(12, risk.PendingShippingBinUnits);
        Assert.Contains("Cajones de envío personales: 12 objeto(s)", risk.Summary);

        ProgressAtRiskDto none = AgentHostLogic.EvaluateProgressAtRisk(31, 1300, 1, 1);
        Assert.Equal(0, none.PendingShippingBinUnits);
        Assert.DoesNotContain("Cajones de envío", none.Summary);
    }

    [Fact]
    public void SafeRestartStatus_CopiesPendingShippingBinUnits()
    {
        var coordinator = new SafeRestartCoordinator();
        coordinator.Schedule("prueba", immediate: true, warningMinutes: 0, currentGameDay: 31, currentGameTime: 1300,
            onlinePlayersCount: 1, unrestedActivePlayersCount: 1, pendingShippingBinUnits: 7);

        Assert.Equal(7, coordinator.GetStatus().ProgressAtRisk.PendingShippingBinUnits);
    }
}
