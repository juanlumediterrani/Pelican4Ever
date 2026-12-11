namespace Pelican4Ever.Core.Server
{
    /// <summary>
    /// Quién responde por el anfitrión ante un evento bloqueante (ADR-0017).
    /// </summary>
    public enum HostMode
    {
        /// <summary>Hay una persona mirando la pantalla: el guardia nunca decide por ella.</summary>
        Human = 0,
        /// <summary>Un agente autónomo opera el host: acciones nativas acotadas y espera protegida.</summary>
        Agent = 1,
        /// <summary>Servidor dedicado sin observador: decide la hoja de disposiciones preconfigurada.</summary>
        Headless = 2
    }

    /// <summary>Resolución y validación del modo de anfitrión declarado en <c>config.json</c>.</summary>
    public static class HostModeResolver
    {
        public const string Auto = "auto";
        public const string Human = "human";
        public const string Agent = "agent";
        public const string Headless = "headless";

        public static bool TryParse(string? raw, out string normalized)
        {
            normalized = (raw ?? Auto).Trim().ToLowerInvariant();
            return normalized is Auto or Human or Agent or Headless;
        }

        /// <summary>
        /// Resuelve el modo efectivo. <c>auto</c> conserva el comportamiento histórico:
        /// sin partida auto-cargada es humano; con ella, agente si <paramref name="agentHost"/> y headless si no.
        /// </summary>
        public static HostMode Resolve(string? configuredMode, bool hasAutoHostSaveName, bool agentHost)
        {
            string mode = (configuredMode ?? Auto).Trim().ToLowerInvariant();
            return mode switch
            {
                Human => HostMode.Human,
                Agent => HostMode.Agent,
                Headless => HostMode.Headless,
                _ => !hasAutoHostSaveName
                    ? HostMode.Human
                    : agentHost
                        ? HostMode.Agent
                        : HostMode.Headless
            };
        }

        public static string Describe(HostMode mode) => mode switch
        {
            HostMode.Human => Human,
            HostMode.Agent => Agent,
            HostMode.Headless => Headless,
            _ => Auto
        };

        /// <summary>Indica si el valor configurado exige una partida auto-cargada.</summary>
        public static bool RequiresAutoHostSaveName(string? configuredMode)
        {
            string mode = (configuredMode ?? Auto).Trim().ToLowerInvariant();
            return mode is Agent or Headless;
        }
    }
}
