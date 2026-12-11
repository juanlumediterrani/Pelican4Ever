using System.IO;

namespace Pelican4Ever.Core.Server
{
    /// <summary>
    /// Resolución determinista de las rutas de la hoja de disposiciones (ADR-0017): las rutas
    /// relativas se interpretan desde la carpeta del mod, nunca desde el directorio de proceso.
    /// </summary>
    public static class HostEventSheetPaths
    {
        public const string DefaultSheetFileName = "event-dispositions.default.json";
        public const string RuntimeSheetFileName = "event-dispositions.runtime.json";

        public static string ResolveConfiguredSheet(string? configured, string modDirectory, string dataDirectory)
            => string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(dataDirectory, DefaultSheetFileName)
                : ResolveRelative(configured, modDirectory);

        public static string ResolveRuntimeSheet(string? configured, string modDirectory, string dataDirectory)
            => string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(dataDirectory, RuntimeSheetFileName)
                : ResolveRelative(configured, modDirectory);

        private static string ResolveRelative(string path, string modDirectory)
            => Path.IsPathRooted(path) ? path : Path.Combine(modDirectory, path);
    }
}
