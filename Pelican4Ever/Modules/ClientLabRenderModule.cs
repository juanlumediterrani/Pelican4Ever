using System;
using Pelican4Ever.Core.Admin;
using Pelican4Ever.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Menus;

namespace Pelican4Ever.Modules
{
    /// <summary>
    /// Supresión de dibujado exclusiva para clientes sintéticos en laboratorio (<c>TASK-3002</c> / <c>TASK-2602</c>),
    /// aislada de <see cref="HeadlessRenderModule"/> para preservar su clasificación <c>ModuleSide.Host</c> bajo ADR-0012.
    /// Solo actúa si es un farmhand conectado y <c>ClientLabHeadlessRendering</c> o <c>P4E_CLIENT_LAB_HEADLESS</c> están activos.
    /// </summary>
    public sealed class ClientLabRenderModule : IModule
    {
        private static ModContext? context;
        private static bool envClientLabHeadless;

        public string Name => "ClientLabRender";

        public ModuleSide Side => ModuleSide.Client;

        public void Register(ModContext ctx)
        {
            context = ctx;
            string? envRaw = Environment.GetEnvironmentVariable("P4E_CLIENT_LAB_HEADLESS");
            envClientLabHeadless = string.Equals(envRaw, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(envRaw, "true", StringComparison.OrdinalIgnoreCase);

            ctx.Helper.Events.GameLoop.UpdateTicked += OnUpdateTicked;
        }

        private static void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
        {
            if (context == null || Context.IsMainPlayer || !Context.IsWorldReady)
                return;

            bool clientLabEnabled = context.Config.ClientLabHeadlessRendering || envClientLabHeadless;
            if (!clientLabEnabled)
                return;

            HostRenderReason reason = HostRenderPolicy.DecideClientLab(
                clientLabHeadlessEnabled: true,
                worldReady: true,
                drawRequiredMenuOpen: HostRenderPolicy.RequiresDrawForMenu(
                    isSaveGameMenu: Game1.activeClickableMenu is SaveGameMenu,
                    isShippingMenu: Game1.activeClickableMenu is ShippingMenu),
                hasActiveLease: false);

            if (!HostRenderPolicy.ShouldDraw(reason))
                GameRunner.instance?.SuppressDraw();
        }
    }
}
