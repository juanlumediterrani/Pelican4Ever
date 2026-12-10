using Pelican4Ever.Core.Config;
using Pelican4Ever.Core.Server;
using Xunit;

namespace Pelican4Ever.Tests;

public class HostModeTests
{
    [Theory]
    [InlineData("auto", false, false, HostMode.Human)]
    [InlineData("auto", true, false, HostMode.Headless)]
    [InlineData("auto", true, true, HostMode.Agent)]
    [InlineData("human", true, true, HostMode.Human)]
    [InlineData("agent", true, false, HostMode.Agent)]
    [InlineData("headless", true, true, HostMode.Headless)]
    public void Resolve_UsesExplicitModeOrLegacyMapping(string configured, bool hasSave, bool agentHost, HostMode expected)
    {
        Assert.Equal(expected, HostModeResolver.Resolve(configured, hasSave, agentHost));
    }

    [Theory]
    [InlineData("auto", true)]
    [InlineData("human", true)]
    [InlineData("agent", true)]
    [InlineData("headless", true)]
    [InlineData("AUTO", true)]
    [InlineData("raro", false)]
    public void TryParse_AcceptsOnlyTheDocumentedValues(string raw, bool expected)
    {
        Assert.Equal(expected, HostModeResolver.TryParse(raw, out _));
    }

    [Theory]
    [InlineData("agent", true)]
    [InlineData("headless", true)]
    [InlineData("human", false)]
    [InlineData("auto", false)]
    public void RequiresAutoHostSaveName_OnlyForUnattendedModes(string configured, bool expected)
    {
        Assert.Equal(expected, HostModeResolver.RequiresAutoHostSaveName(configured));
    }

    [Theory]
    [InlineData(null, false, false, HostMode.Human)]
    [InlineData("desconocido", true, false, HostMode.Headless)]
    [InlineData("  AGENT  ", true, false, HostMode.Agent)]
    public void Resolve_NullUnknownOrPaddedValues_FallBackPredictably(string? configured, bool hasSave, bool agentHost, HostMode expected)
    {
        Assert.Equal(expected, HostModeResolver.Resolve(configured, hasSave, agentHost));
    }

    [Fact]
    public void Describe_ReturnsTheConfigToken()
    {
        Assert.Equal("human", HostModeResolver.Describe(HostMode.Human));
        Assert.Equal("agent", HostModeResolver.Describe(HostMode.Agent));
        Assert.Equal("headless", HostModeResolver.Describe(HostMode.Headless));
    }

    [Fact]
    public void Config_ExplicitAgentWithoutAutoHost_IsRejected()
    {
        var config = new ServerConfig { HostMode = "agent" };

        Assert.Contains(config.Validate(), error => error.Contains(nameof(ServerConfig.HostMode)));
    }

    [Fact]
    public void Config_ExplicitHeadlessWithoutAutoHost_IsRejected()
    {
        var config = new ServerConfig { HostMode = "headless" };

        Assert.Contains(config.Validate(), error => error.Contains(nameof(ServerConfig.HostMode)));
    }

    [Fact]
    public void Config_InvalidHostMode_IsRejected()
    {
        var config = new ServerConfig { HostMode = "mixto", AutoHostSaveName = "Pelican4Ever_452974881" };

        Assert.Contains(config.Validate(), error => error.Contains(nameof(ServerConfig.HostMode)));
    }

    [Fact]
    public void Config_AgentWithAutoHost_IsAccepted()
    {
        var config = new ServerConfig
        {
            HostMode = "agent",
            AgentHost = true,
            AutoHostSaveName = "Pelican4Ever_452974881"
        };

        Assert.Empty(config.Validate());
    }

    [Fact]
    public void Config_HumanWithoutAutoHost_IsAccepted()
    {
        var config = new ServerConfig { HostMode = "human" };

        Assert.Empty(config.Validate());
    }
}
