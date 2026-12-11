using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Pelican4Ever.Core.Admin;
using Pelican4Ever.Core.Players;
using Pelican4Ever.Core.World;
using Pelican4Ever.Framework;
using Pelican4Ever.Models;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Events;
using StardewValley.Extensions;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Monsters;
using StardewValley.Network;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;

namespace Pelican4Ever.Modules
{
    /// <summary>
    /// Comandos de prueba de residencias para el host (TASK-607): fundar con un tipo, teletransportar a sus entradas,
    /// inspeccionar, forzar apariciones, rayos y clima, y fijar niveles de habilidad. Solo funcionan con
    /// <c>EnableTestCommands</c> activado; cada uso queda en la consola y en el registro de sucesos.
    /// </summary>
    /// <remarks>
    /// Como en <see cref="DebugGiveModule"/>, cada cliente es dueño de su <see cref="Farmer"/>: el teletransporte y el
    /// nivel de un jugador conectado se envían a su cliente, que solo acepta órdenes del host.
    /// </remarks>
    public sealed class FarmTestCommandsModule : IModule
    {
        private const string MsgWarp = "FarmTest.Warp";
        private const string MsgSkill = "FarmTest.Skill";
        private const string MsgResult = "FarmTest.Result";

        private static FarmTestCommandsModule? instance;
        private ModContext context = null!;
        private ChatBox? replyChat;

        public string Name => "FarmTestCommands";

        public ModuleSide Side => ModuleSide.Both;

        private static readonly (string Name, string Help, Action<FarmTestCommandsModule, string[]> Handler)[] Commands =
        {
            ("p4e_farm_found", "Funda o refunda una residencia: p4e_farm_found <hueco> <tipo> [jugador]. Tipos: Standard, Fishing, Foraging, Mining, Combat, FourCorners, Ranching, Beach. Regenera el mapa: borra lo que hubiera en el hueco.", (m, a) => m.OnFound(a)),
            ("p4e_farm_tp", "Teletransporta a una residencia o anexo: p4e_farm_tp <hueco|hueco/Lado|host> [jugador] [house|north|south|east|cave]", (m, a) => m.OnTeleport(a)),
            ("p4e_farm_inspect", "Informe de una residencia, anexo o la granja principal: p4e_farm_inspect <hueco|hueco/Lado|host>", (m, a) => m.OnInspect(a)),
            ("p4e_farm_spawn", "Fuerza apariciones: p4e_farm_spawn <hueco|hueco/Lado|host> <forage|ores|crate|monsters> [n=1]", (m, a) => m.OnSpawn(a)),
            ("p4e_lightning", "Hace caer n rayos seguros (sin tope diario): p4e_lightning <hueco|hueco/Lado|host> [n=1]", (m, a) => m.OnLightning(a)),
            ("p4e_weather", "Fija el clima del valle: p4e_weather <sun|rain|storm> [today|tomorrow]", (m, a) => m.OnWeather(a)),
            ("p4e_skill", "Fija un nivel de habilidad: p4e_skill <jugador> <farming|fishing|foraging|mining|combat|luck> <0-10>", (m, a) => m.OnSkill(a)),
            ("p4e_farm_populate", "Puebla N residencias (16|32|64) con dueño, gallinero, cultivos y 2 anexos cada una para laboratorio.", (m, a) => m.OnPopulate(a)),
            ("p4e_force_farm_event", "Fuerza el evento de granja del próximo rollover: p4e_force_farm_event <0..5>. 0 cápsula, 1 meteorito, 2 ataque animal, 3 búho, 4 terremoto, 5 vendaval.", (m, a) => m.OnForceFarmEvent(a)),
            ("p4e_list_events", "Lista ids de evento de una ubicación: p4e_list_events <ubicacion> [texto]", (m, a) => m.OnListEvents(a)),
            ("p4e_play_event", "Inicia un evento vanilla por id saltando precondiciones y eventsSeen: p4e_play_event <eventId>", (m, a) => m.OnPlayEvent(a)),
            ("p4e_animal_probe", "Diagnostica la selección del ataque animal: edificios, puerta, vivos, animales y tirada del día.", (m, a) => m.OnAnimalProbe(a)),
            ("p4e_main_coop", "Construye un gallinero en la granja principal con gallinas y, opcionalmente, ids de más para el ataque animal: p4e_main_coop [exceso 0..50] [trim]", (m, a) => m.OnMainCoop(a)),
        };

        public void Register(ModContext ctx)
        {
            context = ctx;
            instance = this;
            foreach (var command in Commands)
                ctx.AddCommand(command.Name, command.Help, (_, args) => Run(command.Name, args, command.Handler));

            // Solo con EnableTestCommands: hace determinista el evento forzado por farmEventOverride.
            ctx.Patch(
                "Utility.pickFarmEvent",
                Name,
                PatchCriticality.Experience,
                AccessTools.Method(typeof(Utility), nameof(Utility.pickFarmEvent)),
                prefix: new HarmonyMethod(typeof(FarmTestCommandsModule), nameof(Prefix_Utility_pickFarmEvent)));

            ctx.Helper.Events.GameLoop.SaveLoaded += (_, _) => RegisterChatCommands();
            ctx.Helper.Events.GameLoop.OneSecondUpdateTicked += OnOneSecondUpdateTicked;
            ctx.Helper.Events.Multiplayer.ModMessageReceived += OnModMessageReceived;
        }

        private static bool Prefix_Utility_pickFarmEvent(ref FarmEvent __result)
        {
            FarmTestCommandsModule? module = instance;
            if (module?.context == null || !module.context.Config.EnableTestCommands || Game1.farmEventOverride == null)
                return true;

            __result = Game1.farmEventOverride;
            Game1.farmEventOverride = null;
            module.Say("[FarmTest] farmEventOverride aplicado directamente por el parche de laboratorio.", LogLevel.Trace);
            return false;
        }

        private void OnOneSecondUpdateTicked(object? sender, OneSecondUpdateTickedEventArgs e)
        {
            if (!Context.IsMainPlayer || !Context.IsWorldReady || !context.Config.EnableTestCommands || string.IsNullOrEmpty(Constants.CurrentSavePath))
                return;

            string cmdFile = Path.Combine(Constants.CurrentSavePath, "p4e_test_cmd.txt");
            if (!File.Exists(cmdFile))
                return;

            string[] lines;
            try
            {
                lines = File.ReadAllLines(cmdFile);
                File.Delete(cmdFile);
            }
            catch (Exception ex)
            {
                context.Monitor.Log($"[FarmTest] No se pudo leer {cmdFile}: {ex.Message}", LogLevel.Warn);
                return;
            }

            foreach (string rawLine in lines)
            {
                string[] parts = rawLine.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0)
                    continue;

                var match = Commands.FirstOrDefault(c => string.Equals(c.Name, parts[0], StringComparison.OrdinalIgnoreCase));
                if (match.Handler != null)
                {
                    Run(match.Name, parts.Skip(1).ToArray(), match.Handler);
                }
                else
                {
                    Say($"Comando desconocido en p4e_test_cmd.txt: {parts[0]}", LogLevel.Warn);
                }
            }
        }

        // ---------- Registro y salida ----------

        private void RegisterChatCommands()
        {
            try
            {
                foreach (var command in Commands)
                {
                    if (!ChatCommands.Exists(command.Name))
                    {
                        var c = command;
                        ChatCommands.Register(c.Name, (cmd, chat) => RunFromChat(chat, c.Name, cmd.Skip(1).ToArray(), c.Handler), _ => c.Help, null, mainOnly: true, multiplayerOnly: false, cheatsOnly: false);
                    }
                }
            }
            catch (Exception ex)
            {
                context.Monitor.Log($"[FarmTest] Error registrando comandos de chat: {ex.Message}", LogLevel.Warn);
            }
        }

        private void RunFromChat(ChatBox chat, string name, string[] args, Action<FarmTestCommandsModule, string[]> handler)
        {
            replyChat = chat;
            try { Run(name, args, handler); }
            finally { replyChat = null; }
        }

        private void Run(string name, string[] args, Action<FarmTestCommandsModule, string[]> handler)
        {
            if (!Context.IsWorldReady)
            {
                Say("Partida no cargada.", LogLevel.Warn);
                return;
            }
            if (!Context.IsMainPlayer)
            {
                Say("Este comando solo puede ejecutarse en el Host.", LogLevel.Warn);
                return;
            }
            if (!context.Config.EnableTestCommands)
            {
                Say($"{name} está desactivado. Pon \"EnableTestCommands\": true en config.json (solo en partidas de prueba) y reinicia.", LogLevel.Warn);
                return;
            }

            try
            {
                handler(this, args);
            }
            catch (Exception ex)
            {
                Say($"[FarmTest] Error en {name}: {ex.Message}", LogLevel.Error);
                context.Monitor.Log(ex.ToString(), LogLevel.Trace);
            }
        }

        private void OnForceFarmEvent(string[] args)
        {
            if (args.Length == 0 || !int.TryParse(args[0], out int behavior) || behavior is < 0 or > 5)
            {
                Say("Uso: p4e_force_farm_event <0..5> (0 cápsula, 1 meteorito, 2 ataque animal, 3 búho, 4 terremoto, 5 vendaval).", LogLevel.Warn);
                return;
            }

            Game1.farmEventOverride = new SoundInTheNightEvent(behavior);
            Done("p4e_force_farm_event", $"Próximo rollover: SoundInTheNightEvent({behavior}) forzado por farmEventOverride.");
        }

        /// <summary>Lista los ids de evento de una ubicación, opcionalmente filtrando por texto del guion.</summary>
        private void OnListEvents(string[] args)
        {
            if (args.Length < 1)
            {
                Say("Uso: p4e_list_events <ubicacion> [texto]", LogLevel.Warn);
                return;
            }

            string locationName = args[0];
            string? filter = args.Length > 1 ? string.Join(" ", args.Skip(1)) : null;
            Dictionary<string, string> events;
            try
            {
                events = Game1.content.Load<Dictionary<string, string>>("Data/Events/" + locationName);
            }
            catch (Exception ex)
            {
                Say($"No se pudo leer Data/Events/{locationName}: {ex.Message}", LogLevel.Error);
                return;
            }

            bool byId = filter != null && filter.All(char.IsDigit);
            List<string> matches = events
                .Where(pair => filter == null
                    || (byId
                        ? pair.Key.Split('/')[0] == filter
                        : pair.Value.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                .GroupBy(pair => pair.Key.Split('/')[0])
                .Select(group =>
                {
                    string key = group.First().Key.Split('/')[0];
                    if (filter == null)
                        return key;
                    string script = group.First().Value.Replace('\n', ' ').Replace('\r', ' ');
                    return $"{key}[{(script.Length > 160 ? script[..160] : script)}]";
                })
                .Take(40)
                .ToList();
            Done(
                "p4e_list_events",
                $"{locationName}{(filter != null ? $" ['{filter}']" : string.Empty)}: {matches.Count}: {string.Join(", ", matches)}");
        }

        /// <summary>Inicia un evento vanilla concreto por id, saltándose precondiciones y la lista de vistos.</summary>
        private void OnPlayEvent(string[] args)
        {
            if (args.Length < 1)
            {
                Say("Uso: p4e_play_event <eventId>", LogLevel.Warn);
                return;
            }

            string eventId = args[0];
            if (!Game1.PlayEvent(eventId, checkPreconditions: false, checkSeen: false))
            {
                Say($"El evento {eventId} no pudo iniciarse (¿no existe en ninguna ubicación?).", LogLevel.Warn);
                return;
            }

            Done("p4e_play_event", $"Evento {eventId} iniciado sin precondiciones.");
        }

        private void OnAnimalProbe(string[] args)
        {
            Farm farm = Game1.getFarm();
            Random random = Utility.CreateRandom(Game1.uniqueIDForThisGame, Game1.stats.DaysPlayed);
            bool discard = random.NextBool();
            int buildings = farm.buildings.Count;
            var parts = new List<string>
            {
                $"dia={Game1.stats.DaysPlayed} edificios={buildings} descarte={discard}"
            };

            foreach (Building building in farm.buildings)
            {
                if (building.GetIndoors() is not AnimalHouse house)
                    continue;

                bool door = building.animalDoorOpen.Value;
                bool overflow = house.animalsThatLiveHere.Count > house.animals.Length;
                string roll = "-";
                if (!door && overflow)
                    roll = random.NextDouble().ToString("0.###");

                parts.Add(
                    $"{building.buildingType.Value}: puerta={door} vivos={house.animalsThatLiveHere.Count} animales={house.animals.Length} exceso={overflow} tirada={roll} umbral={(buildings > 0 ? 1.0 / buildings : 0.0):0.###}");
            }

            var targets = new List<int>();
            for (int offset = 0; offset <= 365 && targets.Count < 3; offset++)
            {
                int day = (int)Game1.stats.DaysPlayed + offset;
                Random scan = Utility.CreateRandom(Game1.uniqueIDForThisGame, day);
                if (scan.NextBool())
                    continue;

                foreach (Building building in farm.buildings)
                {
                    if (building.GetIndoors() is AnimalHouse scanHouse
                        && !building.animalDoorOpen.Value
                        && scanHouse.animalsThatLiveHere.Count > scanHouse.animals.Length
                        && scan.NextDouble() < 1.0 / buildings)
                    {
                        targets.Add(day);
                        break;
                    }
                }
            }

            parts.Add("objetivos=" + string.Join(",", targets));
            Done("p4e_animal_probe", string.Join(" | ", parts));
        }

        /// <summary>
        /// Prepara el caso de ataque animal: gallinero en la granja principal con animales y,
        /// si se pide, ids vivos de más para que <c>animalsThatLiveHere.Count &gt; animals.Length</c>.
        /// </summary>
        private void OnMainCoop(string[] args)
        {
            int overflow = 0;
            bool trim = args.Any(arg => string.Equals(arg, "trim", StringComparison.OrdinalIgnoreCase));
            string? countArg = args.FirstOrDefault(arg => int.TryParse(arg, out _));
            if (countArg != null && (!int.TryParse(countArg, out overflow) || overflow is < 0 or > 50))
            {
                Say("Uso: p4e_main_coop [exceso 0..50] [trim]", LogLevel.Warn);
                return;
            }

            Farm farm = Game1.getFarm();
            Building? coop = farm.buildings.FirstOrDefault(b => b.buildingType.Value == "Coop");
            if (coop == null)
            {
                coop = new Building("Coop", new Vector2(65f, 30f));
                coop.parentLocationName.Value = farm.NameOrUniqueName;
                farm.buildings.Add(coop);
                coop.FinishConstruction(onGameStart: true);
                coop.LoadFromBuildingData(coop.GetData(), forUpgrade: false, forConstruction: true);
                coop.load();
                coop.updateInteriorWarps();
            }

            if (coop.GetIndoors() is not AnimalHouse house)
            {
                Say("El gallinero no expone AnimalHouse.", LogLevel.Error);
                return;
            }

            coop.animalDoorOpen.Value = false;

            int trimmed = 0;
            if (trim)
            {
                List<Building> removable = farm.buildings
                    .Where(b => !ReferenceEquals(b, coop) && b.buildingType.Value != "Farmhouse")
                    .ToList();
                foreach (Building building in removable)
                    farm.buildings.Remove(building);
                trimmed = removable.Count;
            }

            if (house.animals.Length == 0)
            {
                house.adoptAnimal(new FarmAnimal("White Chicken", Game1.Multiplayer.getNewID(), Game1.MasterPlayer.UniqueMultiplayerID) { Name = "LabCluckA" });
                house.adoptAnimal(new FarmAnimal("Brown Chicken", Game1.Multiplayer.getNewID(), Game1.MasterPlayer.UniqueMultiplayerID) { Name = "LabPeckB" });
            }

            for (int i = 0; i < overflow; i++)
                house.animalsThatLiveHere.Add(Game1.Multiplayer.getNewID());

            Done(
                "p4e_main_coop",
                $"Gallinero en ({coop.tileX},{coop.tileY}): {house.animalsThatLiveHere.Count} ids vivos, {house.animals.Length} animales; exceso {overflow}; edificios retirados {trimmed}, quedan {farm.buildings.Count}.");
        }

        private void Say(string message, LogLevel level)
        {
            context.Monitor.Log(message, level);
            replyChat?.addInfoMessage(message);
        }

        /// <summary>Respuesta de un comando que cambia el mundo: además de mostrarla, queda en el registro de sucesos.</summary>
        private void Done(string command, string summary)
        {
            Say(summary, LogLevel.Info);
            AdminApiModule.EventLog.Append(HostEventTypes.TestCommand, Game1.Date.TotalDays, Game1.timeOfDay, summary,
                new Dictionary<string, object?> { ["command"] = command });
        }

        // ---------- Comandos ----------

        private void OnFound(string[] args)
        {
            if (args.Length < 2 || !FarmTestCommandLogic.TryParseTarget(args[0], out FarmTestTarget target) || target.IsHostFarm || target.AnnexSide != null)
            {
                Say("Uso: p4e_farm_found <hueco> <tipo> [jugador]  (hueco p. ej. 03)", LogLevel.Warn);
                return;
            }
            if (!FarmTestCommandLogic.TryParseFarmType(args[1], out string farmType))
            {
                Say($"Tipo desconocido '{args[1]}'. Tipos: {string.Join(", ", FarmTemplateCatalog.Templates.Keys)}.", LogLevel.Warn);
                return;
            }

            Farmer? player = ResolvePlayer(args.Skip(2).ToArray());
            if (player == null)
                return;

            Done("p4e_farm_found", FarmSlotModule.AdminFoundResidence(target.ResidenceSlotId!, farmType, player.UniqueMultiplayerID));
        }

        private static readonly string[] PopulateFarmTypes =
        {
            "Standard", "Fishing", "Foraging", "Mining", "Combat", "FourCorners", "Ranching", "Beach"
        };

        private void OnPopulate(string[] args)
        {
            if (args.Length < 1 || !int.TryParse(args[0], out int targetCount) || targetCount is not (16 or 32 or 64))
            {
                Say("Uso: p4e_farm_populate <16|32|64>", LogLevel.Warn);
                return;
            }

            if (context.Config.FarmSlotCount < targetCount)
            {
                context.Config.FarmSlotCount = targetCount;
            }
            FarmSlotModule.RefreshSlotLocationData();

            int populated = 0;
            for (int i = 1; i <= targetCount; i++)
            {
                if (PopulateResidenceSlot(i))
                    populated++;
            }

            FarmSlotModule.RefreshSlotLocationData();
            FarmSlotModule.EnsureAllPlazaPortals();
            FarmSlotModule.BroadcastDoorsSync();
            Done("p4e_farm_populate", $"Pobladas {populated}/{targetCount} residencias (con gallinero, cultivos y 2 anexos).");
        }

        private bool PopulateResidenceSlot(int index)
        {
            string doorId = $"Farm_Portal_{index:D2}";
            string slotId = $"Pelican4Ever_Farm_{index:D2}";
            DoorModel? door = FarmSlotModule.RegisteredDoors.FirstOrDefault(d => string.Equals(d.DoorId, doorId, StringComparison.OrdinalIgnoreCase));
            if (door == null)
                return false;

            if (!context.WorldState.Doors.TryGetValue(doorId, out DoorAssignment? assignment) || assignment == null)
            {
                long ownerId = -9000000000000000000L - index;
                string farmType = PopulateFarmTypes[(index - 1) % PopulateFarmTypes.Length];
                PlayerRecord record = context.WorldState.GetOrCreatePlayer(ownerId, $"LabVecino_{index:D2}");
                record.FarmSlotId = slotId;

                assignment = new DoorAssignment
                {
                    DoorId = doorId,
                    FarmSlotId = slotId,
                    FarmType = farmType,
                    OwnerId = ownerId,
                    Policy = AccessPolicy.Public
                };
                context.WorldState.Doors[doorId] = assignment;
            }

            Farm? farm = FarmSlotModule.EnsureFarmSlotExists(slotId);
            if (farm == null)
                return false;

            FarmSlotModule.ApplyFarmTemplate(farm, assignment.FarmType, regenerate: false, assignment.OwnerId);
            FarmTypeModule.ApplyMapProperties(farm, assignment.FarmType);
            FarmSlotModule.EnsureFarmSlotBuildings(farm, assignment);
            farm.PublishOwnership(assignment.OwnerId, assignment.Policy, assignment.TenantId);

            if (!farm.buildings.Any(b => b.buildingType.Value == "Coop"))
            {
                var coop = new Building("Coop", new Vector2(54f, 9f));
                coop.parentLocationName.Value = farm.NameOrUniqueName;
                farm.buildings.Add(coop);
                coop.FinishConstruction(onGameStart: true);
                coop.LoadFromBuildingData(coop.GetData(), forUpgrade: false, forConstruction: true);
                coop.load();
                coop.updateInteriorWarps();

                if (coop.GetIndoors() is AnimalHouse animalHouse)
                {
                    animalHouse.adoptAnimal(new FarmAnimal("White Chicken", Game1.Multiplayer.getNewID(), assignment.OwnerId) { Name = $"Cluck{index:D2}A" });
                    animalHouse.adoptAnimal(new FarmAnimal("Brown Chicken", Game1.Multiplayer.getNewID(), assignment.OwnerId) { Name = $"Peck{index:D2}B" });
                }
            }

            for (int x = 40; x <= 49; x++)
            {
                for (int y = 12; y <= 13; y++)
                {
                    Vector2 tile = new(x, y);
                    if (farm.terrainFeatures.TryGetValue(tile, out TerrainFeature? existing) && existing is HoeDirt existingDirt && existingDirt.crop != null)
                        continue;

                    farm.objects.Remove(tile);
                    var dirt = new HoeDirt(0, farm);
                    dirt.crop = new Crop("472", x, y, farm);
                    farm.terrainFeatures[tile] = dirt;
                }
            }

            foreach (AnnexSide side in ResidenceExits.FreeSides(door.Edge).Take(2))
            {
                string annexId = ServerWorldState.BuildAnnexId(slotId, side);
                if (!context.WorldState.Annexes.TryGetValue(annexId, out AnnexAssignment? annex) || annex == null)
                {
                    annex = new AnnexAssignment
                    {
                        AnnexId = annexId,
                        ResidenceSlotId = slotId,
                        Side = side,
                        TemplateId = assignment.FarmType,
                        OwnerId = assignment.OwnerId,
                        AcquiredAtUtc = DateTimeOffset.UtcNow,
                        MapVersion = AnnexAssignment.CurrentMapVersion
                    };
                    context.WorldState.Annexes[annexId] = annex;
                }
                FarmSlotModule.EnsureAnnexLocation(annex, regenerate: false);
            }

            return true;
        }

        private void OnTeleport(string[] args)
        {
            if (args.Length < 1 || !FarmTestCommandLogic.TryParseTarget(args[0], out FarmTestTarget target))
            {
                Say("Uso: p4e_farm_tp <hueco|hueco/Lado|host> [jugador] [house|north|south|east|cave]", LogLevel.Warn);
                return;
            }

            var rest = args.Skip(1).ToList();
            FarmTestEntry entry = FarmTestEntry.House;
            if (rest.Count > 0 && FarmTestCommandLogic.TryParseEntry(rest[^1], out FarmTestEntry parsedEntry))
            {
                entry = parsedEntry;
                rest.RemoveAt(rest.Count - 1);
            }

            Farmer? player = ResolvePlayer(rest.ToArray());
            if (player == null)
                return;

            if (!TryGetArrival(target, entry, out string location, out Point tile, out int facing, out string? error))
            {
                Say(error!, LogLevel.Warn);
                return;
            }

            var payload = new WarpPayload { Location = location, X = tile.X, Y = tile.Y, Facing = facing };
            if (IsRemoteOnline(player))
            {
                Send(player, MsgWarp, payload);
                Say($"Orden de teletransporte enviada a {player.Name}: {location} ({tile.X}, {tile.Y}).", LogLevel.Info);
                return;
            }
            if (!player.IsLocalPlayer)
            {
                Say($"{player.Name} no está conectado.", LogLevel.Warn);
                return;
            }

            using (FarmSlotModule.BeginForcedEntryOrigin(LocationEntryOrigin.AdminTeleport))
            {
                Game1.warpFarmer(location, tile.X, tile.Y, facing);
            }
            Say($"{player.Name} -> {location} ({tile.X}, {tile.Y}).", LogLevel.Info);
        }

        private void OnInspect(string[] args)
        {
            if (args.Length < 1 || !FarmTestCommandLogic.TryParseTarget(args[0], out FarmTestTarget target))
            {
                Say("Uso: p4e_farm_inspect <hueco|hueco/Lado|host>", LogLevel.Warn);
                return;
            }
            if (!TryGetFarm(target, out Farm? farm, out string? error))
            {
                Say(error!, LogLevel.Warn);
                return;
            }

            foreach (string line in Inspect(target, farm!))
                Say(line, LogLevel.Info);
        }

        private void OnSpawn(string[] args)
        {
            if (args.Length < 2
                || !FarmTestCommandLogic.TryParseTarget(args[0], out FarmTestTarget target)
                || !FarmTestCommandLogic.TryParseSpawn(args[1], out FarmTestSpawn kind)
                || !FarmTestCommandLogic.TryParseCount(args.ElementAtOrDefault(2), 1, 1, 50, out int count))
            {
                Say("Uso: p4e_farm_spawn <hueco|hueco/Lado|host> <forage|ores|crate|monsters> [n=1, máx. 50]", LogLevel.Warn);
                return;
            }
            if (!TryGetFarm(target, out Farm? farm, out string? error))
            {
                Say(error!, LogLevel.Warn);
                return;
            }

            int objectsBefore = farm!.objects.Length;
            int monstersBefore = farm.characters.Count(c => c is Monster);
            string note = string.Empty;

            switch (kind)
            {
                case FarmTestSpawn.Forage:
                    // Forraje de Data/Locations; el de playa y bosque del tipo de granja sale en Farm.DayUpdate (p4e_rollover_now)
                    for (int i = 0; i < count; i++)
                        farm.spawnObjects();
                    note = " El forraje propio de playa y bosque lo genera el cambio de día (p4e_rollover_now).";
                    break;

                case FarmTestSpawn.Ores:
                    if (!farm.ShouldSpawnMountainOres() && !target.IsHostFarm)
                        note = " Esta ubicación no tiene zona de cantera.";
                    for (int i = 0; i < count; i++)
                        farm.doDailyMountainFarmUpdate();
                    break;

                case FarmTestSpawn.Crate:
                    int placed = SpawnSupplyCrates(farm, count);
                    note = placed < count ? $" Solo había sitio para {placed} (necesita casillas BeachSpawn libres)." : string.Empty;
                    break;

                case FarmTestSpawn.Monsters:
                    for (int i = 0; i < count; i++)
                        farm.spawnGroundMonsterOffScreen();
                    break;
            }

            int newObjects = farm.objects.Length - objectsBefore;
            int newMonsters = farm.characters.Count(c => c is Monster) - monstersBefore;
            Done("p4e_farm_spawn", $"{farm.NameOrUniqueName}: {kind} x{count} -> {newObjects} objetos y {newMonsters} monstruos nuevos.{note}");
        }

        private void OnLightning(string[] args)
        {
            if (args.Length < 1
                || !FarmTestCommandLogic.TryParseTarget(args[0], out FarmTestTarget target)
                || !FarmTestCommandLogic.TryParseCount(args.ElementAtOrDefault(1), 1, 1, 20, out int count))
            {
                Say("Uso: p4e_lightning <hueco|hueco/Lado|host> [n=1, máx. 20]", LogLevel.Warn);
                return;
            }
            if (!TryGetFarm(target, out Farm? farm, out string? error))
            {
                Say(error!, LogLevel.Warn);
                return;
            }

            int chargedBefore = CountChargedRods(farm!);
            for (int i = 0; i < count; i++)
                WorldLifeModule.PerformLightningStrike(farm!, Game1.timeOfDay, guaranteed: true);

            int rods = farm!.objects.Values.Count(o => o.QualifiedItemId == "(BC)9");
            Done("p4e_lightning", $"{farm.NameOrUniqueName}: {count} rayos. Pararrayos cargados {chargedBefore} -> {CountChargedRods(farm)} de {rods}.");
        }

        private void OnWeather(string[] args)
        {
            if (args.Length < 1 || !FarmTestCommandLogic.TryParseWeather(args[0], out FarmTestWeather weather))
            {
                Say("Uso: p4e_weather <sun|rain|storm> [today|tomorrow]", LogLevel.Warn);
                return;
            }

            string when = args.ElementAtOrDefault(1)?.ToLowerInvariant() ?? "today";
            if (when != "today" && when != "tomorrow")
            {
                Say("El segundo argumento debe ser today o tomorrow.", LogLevel.Warn);
                return;
            }

            string weatherId = FarmTestCommandLogic.VanillaWeatherId(weather);
            LocationWeather valley = Game1.netWorldState.Value.GetWeatherForLocation("Default");
            if (when == "tomorrow")
            {
                valley.WeatherForTomorrow = weatherId;
                Game1.weatherForTomorrow = weatherId;
            }
            else
            {
                bool raining = weather != FarmTestWeather.Sun;
                bool lightning = weather == FarmTestWeather.Storm;
                valley.Weather = weatherId;
                valley.IsRaining = raining;
                valley.IsLightning = lightning;
                valley.IsDebrisWeather = false;
                valley.IsSnowing = false;
                valley.IsGreenRain = false;
                Game1.isRaining = raining;
                Game1.isLightning = lightning;
                Game1.isDebrisWeather = false;
                Game1.isSnowing = false;
                Game1.isGreenRain = false;
            }

            Done("p4e_weather", $"Clima del valle ({(when == "today" ? "hoy" : "mañana")}): {weatherId}.");
        }

        private void OnSkill(string[] args)
        {
            if (args.Length < 3
                || !FarmTestCommandLogic.TryParseSkill(args[^2], out int skill)
                || !int.TryParse(args[^1], out int level) || level < 0 || level > 10)
            {
                Say("Uso: p4e_skill <jugador> <farming|fishing|foraging|mining|combat|luck> <0-10>", LogLevel.Warn);
                return;
            }

            Farmer? player = ResolvePlayer(args.Take(args.Length - 2).ToArray());
            if (player == null)
                return;

            var payload = new SkillPayload { Skill = skill, Level = level };
            if (IsRemoteOnline(player))
            {
                Send(player, MsgSkill, payload);
                Say($"Orden enviada al cliente de {player.Name}; esperando confirmación...", LogLevel.Info);
                return;
            }

            Done("p4e_skill", ApplySkill(player, skill, level));
        }

        // ---------- Mensajes ----------

        private void Send(Farmer player, string type, object payload)
        {
            context.Helper.Multiplayer.SendMessage(payload, type, new[] { context.Manifest.UniqueID }, new[] { player.UniqueMultiplayerID });
        }

        private void OnModMessageReceived(object? sender, ModMessageReceivedEventArgs e)
        {
            if (e.FromModID != context.Manifest.UniqueID)
                return;

            bool fromHost = !Context.IsMainPlayer && e.FromPlayerID == Game1.MasterPlayer.UniqueMultiplayerID;
            switch (e.Type)
            {
                case MsgWarp when fromHost:
                {
                    WarpPayload p = e.ReadAs<WarpPayload>();
                    using (FarmSlotModule.BeginForcedEntryOrigin(LocationEntryOrigin.AdminTeleport))
                    {
                        Game1.warpFarmer(p.Location, p.X, p.Y, p.Facing);
                    }
                    Reply($"{Game1.player.Name} -> {p.Location} ({p.X}, {p.Y}).");
                    break;
                }

                case MsgSkill when fromHost:
                {
                    SkillPayload p = e.ReadAs<SkillPayload>();
                    string result;
                    try { result = ApplySkill(Game1.player, p.Skill, p.Level); }
                    catch (Exception ex) { result = $"Error en el cliente de {Game1.player.Name}: {ex.Message}"; }
                    Game1.addHUDMessage(new HUDMessage(result, HUDMessage.newQuest_type));
                    Reply(result);
                    break;
                }

                case MsgResult when Context.IsMainPlayer:
                {
                    string message = e.ReadAs<ResultPayload>().Message;
                    context.Monitor.Log($"[FarmTest] {message}", LogLevel.Info);
                    Game1.chatBox?.addInfoMessage(message);
                    AdminApiModule.EventLog.Append(HostEventTypes.TestCommand, Game1.Date.TotalDays, Game1.timeOfDay, message,
                        new Dictionary<string, object?> { ["from"] = e.FromPlayerID });
                    break;
                }
            }
        }

        private void Reply(string message)
        {
            context.Monitor.Log($"[FarmTest] {message}", LogLevel.Info);
            context.Helper.Multiplayer.SendMessage(new ResultPayload { Message = message }, MsgResult,
                new[] { context.Manifest.UniqueID }, new[] { Game1.MasterPlayer.UniqueMultiplayerID });
        }

        // ---------- Aplicación ----------

        private static string ApplySkill(Farmer player, int skill, int level)
        {
            switch (skill)
            {
                case 0: player.farmingLevel.Value = level; break;
                case 1: player.fishingLevel.Value = level; break;
                case 2: player.foragingLevel.Value = level; break;
                case 3: player.miningLevel.Value = level; break;
                case 4: player.combatLevel.Value = level; break;
                default: player.luckLevel.Value = level; break;
            }
            player.experiencePoints[skill] = FarmTestCommandLogic.ExperienceForLevel(level);
            return $"{player.Name}: {FarmTestCommandLogic.SkillNames[skill]} = {level} ({player.experiencePoints[skill]} XP; sin profesiones nuevas).";
        }

        /// <summary>Cajas de suministros como las crea Farm.DayUpdate en la playa: (O)922-924 con fragilidad 2 sobre casillas BeachSpawn.</summary>
        private static int SpawnSupplyCrates(Farm farm, int count)
        {
            var back = farm.map?.GetLayer("Back");
            if (back == null)
                return 0;

            var tiles = new List<Vector2>();
            for (int x = 0; x < back.LayerWidth; x++)
            {
                for (int y = 0; y < back.LayerHeight; y++)
                {
                    var tile = new Vector2(x, y);
                    if (farm.doesTileHavePropertyNoNull(x, y, "BeachSpawn", "Back") != "" && farm.CanItemBePlacedHere(tile))
                        tiles.Add(tile);
                }
            }

            int placed = 0;
            while (placed < count && tiles.Count > 0)
            {
                int index = Game1.random.Next(tiles.Count);
                Vector2 tile = tiles[index];
                tiles.RemoveAt(index);
                farm.objects.Add(tile, new StardewValley.Object(Game1.random.Next(922, 925).ToString(), 1) { Fragility = 2, MinutesUntilReady = 3 });
                placed++;
            }
            return placed;
        }

        private static int CountChargedRods(Farm farm) =>
            farm.objects.Values.Count(o => o.QualifiedItemId == "(BC)9" && o.heldObject.Value != null);

        private IEnumerable<string> Inspect(FarmTestTarget target, Farm farm)
        {
            string name = farm.NameOrUniqueName;
            DoorAssignment? door = context.WorldState.Doors.Values.FirstOrDefault(d => d.FarmSlotId == name);
            AnnexAssignment? annex = context.WorldState.FindAnnexById(name);
            string type = target.IsHostFarm ? $"granja principal (whichFarm {Game1.whichFarm})" : door?.FarmType ?? annex?.TemplateId ?? "sin reclamar";
            long? ownerId = door?.OwnerId ?? annex?.OwnerId;
            Farmer? owner = ownerId is > 0 ? Game1.GetPlayer(ownerId.Value) : null;

            yield return $"=== {name} ({type}) ===";
            yield return $"Mapa: {farm.mapPath.Value} ({farm.map?.Layers[0].LayerWidth}×{farm.map?.Layers[0].LayerHeight}).";
            yield return owner != null
                ? $"Dueño: {owner.Name} ({owner.UniqueMultiplayerID}), Combate {owner.CombatLevel}, Minería {owner.MiningLevel}."
                : $"Dueño: {(ownerId is > 0 ? ownerId.ToString() : "ninguno")}.";

            string[] props = { "SpawnBeachFarmForage", "SpawnForestFarmForage", "SpawnMountainFarmOreRect", "FarmFishLocationOverride", "FarmHouseStarterGift" };
            yield return "Propiedades: " + string.Join(", ", props.Select(p => $"{p}={farm.getMapProperty(p) ?? "-"}"));

            LocationWeather weather = farm.GetWeather();
            yield return $"Clima: {weather.Weather} (lluvia {weather.IsRaining}, tormenta {weather.IsLightning}); mañana {weather.WeatherForTomorrow}.";

            var objects = farm.objects.Values.ToList();
            int crates = objects.Count(o => o.QualifiedItemId is "(O)922" or "(O)923" or "(O)924");
            int forage = objects.Count(o => o.IsSpawnedObject);
            string[] nodeIds = { "(O)668", "(O)670", "(O)75", "(O)76", "(O)77", "(O)751", "(O)290", "(O)764", "(O)765", "(O)590" };
            var nodes = objects.Where(o => nodeIds.Contains(o.QualifiedItemId)).GroupBy(o => o.Name).Select(g => $"{g.Key} {g.Count()}");
            int rods = objects.Count(o => o.QualifiedItemId == "(BC)9");
            yield return $"Objetos: {objects.Count}; cajas {crates}; forraje {forage}; pararrayos {rods} ({CountChargedRods(farm)} con pila).";
            yield return "Cantera: " + (nodes.Any() ? string.Join(", ", nodes) : "sin nodos");

            var monsters = farm.characters.OfType<Monster>().GroupBy(m => m.Name).Select(g => $"{g.Key} {g.Count()}").ToList();
            yield return "Monstruos: " + (monsters.Count > 0 ? string.Join(", ", monsters) : "ninguno");
            yield return $"Grandes recursos (tocones, troncos, rocas, cultivos gigantes): {farm.resourceClumps.Count}.";

            if (farm.GetMainFarmHouse()?.GetIndoors() is GameLocation house)
            {
                if (house is DecoratableLocation deco)
                {
                    string wallpaper = deco.appliedWallpaper.Values.FirstOrDefault() ?? "-";
                    string floor = deco.appliedFloor.Values.FirstOrDefault() ?? "-";
                    yield return $"Casa {house.NameOrUniqueName}: papel {wallpaper}, suelo {floor}.";
                }

                Chest? gift = house.objects.Values.OfType<Chest>().FirstOrDefault(c => c.giftbox.Value && c.giftboxIsStarterGift.Value);
                yield return gift != null
                    ? "Regalo de bienvenida: " + string.Join(", ", gift.Items.Where(i => i != null).Select(i => $"{i!.QualifiedItemId} x{i.Stack}"))
                    : "Regalo de bienvenida: ya abierto o inexistente.";
            }
        }

        // ---------- Utilidades ----------

        private bool TryGetFarm(FarmTestTarget target, out Farm? farm, out string? error)
        {
            error = null;
            farm = null;
            if (target.IsHostFarm)
            {
                farm = Game1.getFarm();
            }
            else if (target.AnnexSide != null)
            {
                AnnexAssignment? annex = context.WorldState.FindAnnexById(target.LocationName);
                if (annex == null)
                {
                    error = $"{target.LocationName} no está comprado.";
                    return false;
                }
                farm = FarmSlotModule.EnsureAnnexLocation(annex, regenerate: false);
            }
            else
            {
                // Solo residencias fundadas: EnsureFarmSlotExists crearía una granja vacía para cualquier hueco
                if (!FarmSlotModule.IsResidenceFounded(target.ResidenceSlotId!))
                {
                    error = $"{target.LocationName} no está fundada; usa p4e_farm_found.";
                    return false;
                }
                farm = FarmSlotModule.EnsureFarmSlotExists(target.ResidenceSlotId!);
            }

            if (farm == null)
            {
                error ??= $"No existe la ubicación {target.LocationName}.";
                return false;
            }
            return true;
        }

        private bool TryGetArrival(FarmTestTarget target, FarmTestEntry entry, out string location, out Point tile, out int facing, out string? error)
        {
            location = target.LocationName;
            tile = Point.Zero;
            facing = 2;
            error = null;

            if (!TryGetFarm(target, out Farm? farm, out error))
                return false;

            if (target.IsHostFarm)
            {
                Point entryPoint = farm!.GetMainFarmHouseEntry();
                tile = new Point(entryPoint.X, entryPoint.Y + 1);
                return true;
            }

            if (target.AnnexSide != null)
            {
                // Una casilla hacia dentro desde el warp que vuelve a la residencia
                Warp? back = farm!.warps.FirstOrDefault(w => w.TargetName == target.ResidenceSlotId) ?? farm.warps.FirstOrDefault();
                int width = farm.map.Layers[0].LayerWidth;
                int height = farm.map.Layers[0].LayerHeight;
                tile = back != null
                    ? new Point(Math.Clamp(back.X, 2, width - 3), Math.Clamp(back.Y, 2, height - 3))
                    : new Point(width / 2, height / 2);
                return true;
            }

            DoorAssignment? assignment = context.WorldState.Doors.Values.FirstOrDefault(d => d.FarmSlotId == target.ResidenceSlotId);
            FarmTemplate template = FarmTemplateCatalog.GetTemplate(assignment?.FarmType);
            switch (entry)
            {
                case FarmTestEntry.North:
                    tile = new Point(template.NorthArrivalTileX, template.NorthArrivalTileY);
                    facing = 2;
                    break;
                case FarmTestEntry.South:
                    tile = new Point(template.SouthArrivalTileX, template.SouthArrivalTileY);
                    facing = 0;
                    break;
                case FarmTestEntry.East:
                    tile = new Point(template.EastArrivalTileX, template.EastArrivalTileY);
                    facing = 3;
                    break;
                case FarmTestEntry.Cave:
                    location = $"{target.ResidenceSlotId}_Cave";
                    if (Game1.getLocationFromName(location) == null)
                    {
                        error = $"La residencia no tiene cueva ({location}).";
                        return false;
                    }
                    tile = new Point(8, 11);
                    facing = 0;
                    break;
                default:
                    DoorModel? door = FarmSlotModule.RegisteredDoors.FirstOrDefault(d => d.DefaultSlotId == target.ResidenceSlotId);
                    if (door != null)
                    {
                        FarmSlotModule.GetResidenceArrivalCoordinates(door, assignment?.FarmType, out int x, out int y, out facing);
                        tile = new Point(x, y);
                    }
                    else
                    {
                        tile = new Point(template.CabinTileX, template.CabinTileY + 1);
                    }
                    break;
            }
            return true;
        }

        private static bool IsRemoteOnline(Farmer target) =>
            !target.IsLocalPlayer && Game1.getOnlineFarmers().Any(f => f.UniqueMultiplayerID == target.UniqueMultiplayerID);

        /// <summary>Sin argumentos devuelve el host; con argumentos busca por id o nombre (conectados primero).</summary>
        private Farmer? ResolvePlayer(string[] args)
        {
            if (args.Length == 0)
                return Game1.player;

            string text = string.Join(" ", args).Trim();
            List<Farmer> all = Game1.getOnlineFarmers()
                .Concat(Game1.getAllFarmers())
                .GroupBy(f => f.UniqueMultiplayerID)
                .Select(g => g.First())
                .ToList();

            Farmer? found = null;
            if (long.TryParse(text, out long id))
                found = all.FirstOrDefault(f => f.UniqueMultiplayerID == id);
            found ??= all.FirstOrDefault(f => string.Equals(f.Name, text, StringComparison.OrdinalIgnoreCase));
            found ??= all.FirstOrDefault(f => f.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase));

            if (found == null)
                Say($"Jugador no encontrado: '{text}'. Disponibles: {string.Join(", ", all.Select(f => $"{f.Name} ({f.UniqueMultiplayerID})"))}", LogLevel.Error);
            return found;
        }

        public sealed class WarpPayload
        {
            public string Location { get; set; } = string.Empty;
            public int X { get; set; }
            public int Y { get; set; }
            public int Facing { get; set; } = 2;
        }

        public sealed class SkillPayload
        {
            public int Skill { get; set; }
            public int Level { get; set; }
        }

        public sealed class ResultPayload
        {
            public string Message { get; set; } = string.Empty;
        }
    }
}
