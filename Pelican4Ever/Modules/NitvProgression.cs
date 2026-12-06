using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Pelican4Ever.Core.Admin;
using Pelican4Ever.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Delegates;
using StardewValley.GameData.Shops;
using StardewValley.Menus;
using StardewValley.Mods;

namespace Pelican4Ever.Modules
{
    /// <summary>
    /// Moves the Insectarium collection of Nature In The Valley from the shared insectarium
    /// location to each player's <c>modData</c>.
    /// </summary>
    /// <remarks>
    /// Works against the published NITV build: the donation readers and writers are found by
    /// scanning the assembly for the donation key prefix instead of relying on helper methods
    /// that only exist in locally patched builds.
    /// </remarks>
    internal static class NitvProgression
    {
        private const string DonationPrefix = "NatureInTheValley/Donated/";
        private const string BaseRewardMailPrefix = "InsecReward.";
        private const string BaseRewardPrefix = "Pelican4Ever/NITV/BaseReward/";
        private const string PackRewardPrefix = "Pelican4Ever/NITV/Reward/";
        private const string RewardMarker = "Pelican4Ever/NITV/PendingReward";

        // Locally patched NITV builds wrap the storage in these helpers. The helpers are patched like
        // any other reader, but callers that receive a specific player must pass that player through.
        private const string TryGetHelper = "TryGetInsectariumDonated";
        private const string IsHelper = "IsInsectariumDonated";

        // If any of these stops touching the donation storage, the storage changed and the
        // redirection would be partial, so nothing is patched.
        private static readonly string[] RequiredTargets =
        {
            "CreatureDonationMenu.CheckDonated",
            "CreatureDonationMenu.receiveLeftClick",
            "NatureInTheValleyEntry.getRewardsForPlayer",
            "NatureInTheValleyEntry.DonatedTotalGSQ",
            "NatureInTheValleyEntry.DonatedSpecificGSQ"
        };

        private static readonly MethodInfo LocationModData =
            AccessTools.PropertyGetter(typeof(GameLocation), nameof(GameLocation.modData));

        public static void Apply(ModContext context, Type entryType)
        {
            context.PatchRegistry.TryExecute(context.Monitor, "FarmSlot.NiTV.PlayerProgression",
                "FarmSlot", PatchCriticality.Experience, () =>
                {
                    IReadOnlyList<MethodBase> targets = ApplyPatches(context.Harmony, entryType);
                    context.Monitor.Log($"Colección individual de NITV: {targets.Count} métodos redirigidos "
                        + $"({string.Join(", ", targets.Select(Describe))}).", LogLevel.Trace);
                });
        }

        internal static IReadOnlyList<MethodBase> ApplyPatches(Harmony harmony, Type entryType)
        {
            List<MethodBase> donationTargets = FindDonationAccesses(entryType.Assembly);
            string[] missing = RequiredTargets.Except(donationTargets.Select(Describe)).ToArray();
            if (missing.Length > 0)
                throw new MissingMethodException(
                    $"NITV ya no guarda las donaciones del Insectario como se esperaba. Falta: {string.Join(", ", missing)}.");

            MethodBase? onRewardCollected = AccessTools.Method(entryType, "OnRewardCollected");
            MethodBase? getRewards = AccessTools.Method(entryType, "getRewardsForPlayer");
            if (onRewardCollected == null || getRewards == null)
                throw new MissingMethodException("No se encontraron las recompensas del Insectario de NITV.");

            var patches = new List<(MethodBase Target, string Patch, HarmonyPatchType Kind)>();
            patches.AddRange(donationTargets.Select(target => (target, nameof(UsePlayerDonations), HarmonyPatchType.Transpiler)));
            patches.Add((getRewards, nameof(UsePackRewardKeys), HarmonyPatchType.Transpiler));
            patches.Add((onRewardCollected, nameof(RecordPackReward), HarmonyPatchType.Prefix));

            // Mobile donation shop: only present in some NITV builds.
            Type? mobileMenu = entryType.Assembly.GetType("NatureInTheValley.MobileCreatureDonationMenu");
            ConstructorInfo? mobileConstructor = mobileMenu == null ? null : AccessTools.Constructor(mobileMenu, Type.EmptyTypes);
            if (mobileConstructor != null)
                patches.Add((mobileConstructor, nameof(UseLocalDonationStock), HarmonyPatchType.Postfix));

            // Partial redirection would split one collection across two stores, so it is all or nothing.
            var attempted = new List<(MethodBase Target, MethodInfo Patch)>();
            try
            {
                foreach (var (target, patchName, kind) in patches)
                {
                    var patch = AccessTools.Method(typeof(NitvProgression), patchName);
                    var method = new HarmonyMethod(patch);
                    attempted.Add((target, patch));
                    harmony.Patch(target, prefix: kind == HarmonyPatchType.Prefix ? method : null,
                        postfix: kind == HarmonyPatchType.Postfix ? method : null,
                        transpiler: kind == HarmonyPatchType.Transpiler ? method : null);
                }
            }
            catch
            {
                foreach (var (target, patch) in attempted.AsEnumerable().Reverse())
                    harmony.Unpatch(target, patch);
                throw;
            }

            return donationTargets;
        }

        /// <summary>
        /// Methods that read or write the donation entries in a location's <c>modData</c>, plus the
        /// callers of the local-build helpers that act for a specific player.
        /// </summary>
        private static List<MethodBase> FindDonationAccesses(Assembly assembly)
        {
            var targets = new List<MethodBase>();
            foreach (Type type in AccessTools.GetTypesFromAssembly(assembly))
            {
                IEnumerable<MethodBase> methods = AccessTools.GetDeclaredMethods(type).Cast<MethodBase>()
                    .Concat(AccessTools.GetDeclaredConstructors(type));
                foreach (MethodBase method in methods)
                {
                    if (method.IsAbstract || method.ContainsGenericParameters || method.GetMethodBody() == null)
                        continue;

                    List<CodeInstruction> codes = PatchProcessor.GetOriginalInstructions(method);
                    if ((UsesDonationKey(codes) && codes.Any(code => code.Calls(LocationModData)))
                        || (GetPlayerArgument(method) != null && codes.Any(IsHelperCall)))
                        targets.Add(method);
                }
            }
            return targets;
        }

        private static IEnumerable<CodeInstruction> UsePlayerDonations(
            IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var codes = instructions.ToList();
            ParameterInfo? player = GetPlayerArgument(original);
            bool isQuery = player?.ParameterType == typeof(GameStateQueryContext);
            int replaced = 0;

            if (UsesDonationKey(codes))
            {
                foreach (CodeInstruction getter in codes.Where(code => code.Calls(LocationModData)).ToList())
                {
                    if (!IsDonationAccess(codes, codes.IndexOf(getter)))
                        throw new InvalidOperationException($"Acceso no reconocido a modData en {Describe(original)}.");

                    if (player == null)
                        ReplaceCall(codes, getter, nameof(GetLocalDonationData));
                    else
                        ReplaceCall(codes, getter, isQuery ? nameof(GetQueryDonationData) : nameof(GetFarmerDonationData),
                            LoadArgument(original, player));
                    replaced++;
                }
            }

            if (player != null)
            {
                foreach (CodeInstruction call in codes.Where(IsHelperCall).ToList())
                {
                    string replacement = ((MethodInfo)call.operand).Name == TryGetHelper
                        ? (isQuery ? nameof(TryGetQueryDonation) : nameof(TryGetFarmerDonation))
                        : (isQuery ? nameof(IsQueryDonation) : nameof(IsFarmerDonation));
                    ReplaceCall(codes, call, replacement, LoadArgument(original, player));
                    replaced++;
                }
            }

            if (replaced == 0)
                throw new InvalidOperationException($"No se encontró el acceso a donaciones en {Describe(original)}.");
            return codes;
        }

        private static bool UsesDonationKey(List<CodeInstruction> codes) =>
            codes.Any(code => code.opcode == OpCodes.Ldstr && code.operand is string text && text.StartsWith(DonationPrefix));

        private static bool IsHelperCall(CodeInstruction code) =>
            code.operand is MethodInfo method
            && method.DeclaringType?.FullName == "NatureInTheValley.NatureInTheValleyEntry"
            && method.Name is TryGetHelper or IsHelper;

        /// <summary>
        /// A location's <c>modData</c> is redirected only when it is used with a donation key, or when it
        /// is only null-checked (local-build helpers do that before reading).
        /// </summary>
        private static bool IsDonationAccess(List<CodeInstruction> codes, int getter)
        {
            if (getter + 1 < codes.Count && codes[getter + 1].opcode.FlowControl == FlowControl.Cond_Branch)
                return true;

            for (int i = getter + 1; i < codes.Count && !codes[i].Calls(LocationModData); i++)
            {
                if (codes[i].opcode == OpCodes.Ldstr)
                    return codes[i].operand is string text && text.StartsWith(DonationPrefix);
            }
            return false;
        }

        /// <summary>The player a method acts for, when NITV passes one; otherwise the local player.</summary>
        private static ParameterInfo? GetPlayerArgument(MethodBase method)
        {
            ParameterInfo[] candidates = method.GetParameters()
                .Where(p => p.ParameterType == typeof(Farmer) || p.ParameterType == typeof(GameStateQueryContext))
                .ToArray();
            return candidates.Length == 1 ? candidates[0] : null;
        }

        private static CodeInstruction LoadArgument(MethodBase method, ParameterInfo parameter)
        {
            int index = parameter.Position + (method.IsStatic ? 0 : 1);
            return index switch
            {
                0 => new CodeInstruction(OpCodes.Ldarg_0),
                1 => new CodeInstruction(OpCodes.Ldarg_1),
                2 => new CodeInstruction(OpCodes.Ldarg_2),
                3 => new CodeInstruction(OpCodes.Ldarg_3),
                <= byte.MaxValue => new CodeInstruction(OpCodes.Ldarg_S, (byte)index),
                _ => new CodeInstruction(OpCodes.Ldarg, (short)index)
            };
        }

        private static string Describe(MethodBase method) => $"{method.DeclaringType?.Name}.{method.Name}";

        private static ModDataDictionary GetLocalDonationData(GameLocation? _) => Game1.player.modData;

        private static ModDataDictionary GetFarmerDonationData(GameLocation? _, Farmer? who) => (who ?? Game1.player).modData;

        private static ModDataDictionary GetQueryDonationData(GameLocation? _, GameStateQueryContext context) =>
            (context.Player ?? Game1.player).modData;

        private static bool TryGetFarmerDonation(string creature, out string? value, Farmer? who) =>
            (who ?? Game1.player).modData.TryGetValue(DonationPrefix + creature, out value);

        private static bool TryGetQueryDonation(string creature, out string? value, GameStateQueryContext context) =>
            TryGetFarmerDonation(creature, out value, context.Player);

        private static bool IsFarmerDonation(string creature, Farmer? who) =>
            (who ?? Game1.player).modData.ContainsKey(DonationPrefix + creature);

        private static bool IsQueryDonation(string creature, GameStateQueryContext context) =>
            IsFarmerDonation(creature, context.Player);

        private static IEnumerable<CodeInstruction> UsePackRewardKeys(IEnumerable<CodeInstruction> instructions)
        {
            var codes = instructions.ToList();

            // In NITV 1.3.4 the first mail check and ItemRegistry.Create belong to the pack-reward loop.
            // Use the dictionary entry's key so two milestones can reward the same item independently.
            int itemId = codes.FindIndex(code => code.operand is MethodInfo method
                && method.Name == "get_ItemId" && method.DeclaringType?.FullName == "NatureInTheValley.RewardModel");
            var hasMail = AccessTools.Method(typeof(Farmer), nameof(Farmer.hasOrWillReceiveMail), new[] { typeof(string) });
            int claimCheck = codes.FindIndex(code => code.Calls(hasMail));
            int createItem = codes.FindIndex(code => code.operand is MethodInfo method
                && method.DeclaringType == typeof(ItemRegistry) && method.Name == nameof(ItemRegistry.Create)
                && !method.IsGenericMethod);
            if (itemId < 2 || claimCheck != itemId + 2 || createItem <= claimCheck
                || (codes[itemId - 2].opcode != OpCodes.Ldloca_S && codes[itemId - 2].opcode != OpCodes.Ldloca)
                || codes[itemId - 1].operand is not MethodInfo getValue || getValue.Name != "get_Value")
                throw new InvalidOperationException("Cambió la lectura de recompensas de los packs de NITV.");

            var rewardEntry = codes[itemId - 2];
            var getKey = AccessTools.PropertyGetter(getValue.DeclaringType, "Key");
            var createCall = codes[createItem];
            ReplaceCall(codes, codes[claimCheck], nameof(HasPackReward),
                new CodeInstruction(rewardEntry.opcode, rewardEntry.operand), new CodeInstruction(OpCodes.Call, getKey));
            ReplaceCall(codes, createCall, nameof(CreatePackReward),
                new CodeInstruction(rewardEntry.opcode, rewardEntry.operand), new CodeInstruction(OpCodes.Call, getKey));
            return codes;
        }

        /// <summary>Turns <paramref name="call"/> into a call to <paramref name="replacement"/>, pushing extra arguments first.</summary>
        private static void ReplaceCall(List<CodeInstruction> codes, CodeInstruction call, string replacement,
            params CodeInstruction[] args)
        {
            if (args.Length > 0)
            {
                int index = codes.IndexOf(call);
                args[0].labels.AddRange(call.labels);
                args[0].blocks.AddRange(call.blocks);
                call.labels.Clear();
                call.blocks.Clear();
                codes.InsertRange(index, args);
            }
            call.opcode = OpCodes.Call;
            call.operand = AccessTools.Method(typeof(NitvProgression), replacement);
        }

        private static bool HasPackReward(Farmer who, string legacyMail, string key)
        {
            if (who.modData.ContainsKey(PackRewardPrefix + key))
                return true;

            // Old NITV builds recorded all rewards by item ID, without the originating milestone.
            string itemId = ItemRegistry.QualifyItemId(legacyMail[BaseRewardMailPrefix.Length..]);
            return !who.modData.ContainsKey(BaseRewardPrefix + itemId)
                && (who.hasOrWillReceiveMail(legacyMail) || who.hasOrWillReceiveMail(BaseRewardMailPrefix + itemId));
        }

        private static Item CreatePackReward(string itemId, int count, int quality, bool allowNull, string key)
        {
            Item reward = ItemRegistry.Create(itemId, count, quality, allowNull);
            reward.modData[RewardMarker] = key;
            return reward;
        }

        private static bool RecordPackReward(Item item, Farmer who)
        {
            if (item == null)
                return true;

            if (!item.modData.TryGetValue(RewardMarker, out string key))
            {
                if (!who.hasOrWillReceiveMail(BaseRewardMailPrefix + item.QualifiedItemId))
                    who.modData[BaseRewardPrefix + item.QualifiedItemId] = "true";
                return true;
            }

            who.modData[PackRewardPrefix + key] = "true";
            item.modData.Remove(RewardMarker);
            return false;
        }

        private static void UseLocalDonationStock(ShopMenu __instance)
        {
            foreach (ItemStockInformation stock in __instance.itemPriceAndStock.Values)
                stock.LimitedStockMode = LimitedStockMode.None;
        }
    }
}
