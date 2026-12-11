using System.IO;
using Pelican4Ever.Core.Server;
using Xunit;

namespace Pelican4Ever.Tests;

public class HostEventSheetPathsTests
{
    [Fact]
    public void EmptyConfiguredSheet_UsesDataDirectoryDefault()
    {
        string path = HostEventSheetPaths.ResolveConfiguredSheet(string.Empty, "/mods/Pelican", "/mods");

        Assert.Equal(Path.Combine("/mods", "event-dispositions.default.json"), path);
    }

    [Fact]
    public void RelativeConfiguredSheet_ResolvesFromModDirectory()
    {
        string path = HostEventSheetPaths.ResolveConfiguredSheet("sheets/events.json", "/mods/Pelican", "/mods");

        Assert.Equal(Path.Combine("/mods/Pelican", "sheets/events.json"), path);
    }

    [Fact]
    public void AbsoluteConfiguredSheet_IsKept()
    {
        string path = HostEventSheetPaths.ResolveConfiguredSheet("/etc/p4e/events.json", "/mods/Pelican", "/mods");

        Assert.Equal("/etc/p4e/events.json", path);
    }

    [Fact]
    public void EmptyRuntimeSheet_UsesDataDirectoryRuntime()
    {
        string path = HostEventSheetPaths.ResolveRuntimeSheet(null, "/mods/Pelican", "/mods");

        Assert.Equal(Path.Combine("/mods", "event-dispositions.runtime.json"), path);
    }

    [Fact]
    public void RelativeRuntimeSheet_ResolvesFromModDirectory()
    {
        string path = HostEventSheetPaths.ResolveRuntimeSheet("run/runtime.json", "/mods/Pelican", "/mods");

        Assert.Equal(Path.Combine("/mods/Pelican", "run/runtime.json"), path);
    }
}
