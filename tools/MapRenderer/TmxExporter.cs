using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using Pelican4Ever.Core.World;
using Pelican4Ever.Framework;
using Pelican4Ever.Models;
using Pelican4Ever.Modules;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using TMXTile;
using xTile;
using xTile.Layers;
using xTile.ObjectModel;
using xTile.Tiles;

namespace MapRenderer;

/// <summary>
/// Subcomando <c>exporttmx</c> (TASK-2801, <c>docs/mapas-tmx-paralelos.md</c>): exporta a TMX editable en Tiled
/// cada mapa que el mod genera o modifica en memoria, usando el mismo código de composición que el juego y
/// validando cada fichero por ida y vuelta con el lector TMX de SMAPI (<c>TMXTile</c>).
/// </summary>
public static class TmxExporter
{
    private const string ManifestFileName = "manifest.json";
    private const string GeneratedSuffix = ".generado.tmx";

    public static int Run(string[] args)
    {
        string repoRoot = FindRepoRoot();
        string outDir = Path.GetFullPath(Path.Combine(repoRoot, "maps", "tmx"));
        int slots = HostPlazaLayout.MaxFarmSlotCount;
        bool force = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--out" when i + 1 < args.Length:
                    outDir = Path.GetFullPath(args[++i]);
                    break;
                case "--slots" when i + 1 < args.Length:
                    slots = int.Parse(args[++i]);
                    break;
                case "--force":
                    force = true;
                    break;
                default:
                    Console.Error.WriteLine($"Argumento no reconocido: {args[i]}");
                    Console.Error.WriteLine("Uso: exporttmx [--out <dir>] [--slots <n>] [--force]");
                    return 2;
            }
        }

        string contentDir = ResolveContentDir(repoRoot);
        Console.WriteLine($"Content: {contentDir}");
        Console.WriteLine($"Salida:  {outDir}");
        Console.WriteLine($"Perfil:  FarmSlotCount = {slots}");
        Directory.CreateDirectory(outDir);

        var content = new XnbContent(contentDir);
        List<DoorModel> doors = LoadDoors(repoRoot);
        Console.WriteLine($"Puertas válidas en doors.json: {doors.Count}");

        // Cada entrada es un mapa del juego. Los que comparten dibujo se exportan una sola vez (ver DesignKey);
        // DesignStem da nombre al fichero del grupo cuando no basta el del primer mapa (variantes de puente).
        var maps = new List<(string FileStem, Func<Map> Build, string? DesignStem)>
        {
            ("Pelican4Ever_HostFarm", () => FarmSlotModule.ComposeHostFarmMap(content.LoadMap("Maps/Farm"), content.LoadMap("Maps/Town"), doors, slots), null),
        };

        if (slots > HostPlazaLayout.BaseFarmSlotCount)
        {
            maps.Add(("Town_Pelican4Ever", () =>
            {
                Map town = content.LoadMap("Maps/Town");
                MapCloneHelper.CarveTownEastGates(town);
                return town;
            }, null));
        }

        foreach (PlazaLocation loc in HostPlazaLayout.Chain(slots).Where(l => HostPlazaLayout.TryParseBridgeNumber(l.Name, out _)))
        {
            PlazaLocation bridge = loc;
            string variant = bridge.West == null ? "OesteSellado" : bridge.East == null ? "EsteSellado" : "Abierto";
            maps.Add((bridge.Name, () => FarmSlotModule.ComposeBridgeMap(content.LoadMap("Maps/BusStop"), content.LoadMap("Maps/Town"), bridge, doors), $"{HostPlazaLayout.BridgePrefix}{variant}"));
        }

        foreach (AnnexTemplate template in AnnexTemplateCatalog.Templates.Values)
        {
            foreach (AnnexSide side in new[] { AnnexSide.North, AnnexSide.East, AnnexSide.South })
            {
                AnnexTemplate t = template;
                AnnexSide s = side;
                string stem = t.GetMapAssetForSide(s).Split('/').Last();
                maps.Add((stem, () => MapCloneHelper.CreateAnnexMap(content.LoadMap(t.SourceVanillaMap), t, s, asset => content.LoadMap(asset)), null));
            }
        }

        var format = new TMXFormat(16, 16, 4, 4);
        Dictionary<string, string> manifestFiles = LoadManifestFiles(outDir);
        var tileSheetAssets = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var knownLimitations = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        int failures = 0;
        int written = 0;
        int protectedCount = 0;

        // Agrupar por dibujo: los mapas del juego que solo difieren en warps, nombre o la acción de vagoneta
        // (que el generador pone en cada instancia) comparten un único TMX editable.
        var designs = new List<(string Stem, Map Map, List<string> Members)>();
        var designByKey = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach ((string mapName, Func<Map> build, string? designStem) in maps)
        {
            try
            {
                Map built = build();
                string key = DesignKey(built);
                if (designByKey.TryGetValue(key, out int index))
                {
                    designs[index].Members.Add(mapName);
                    continue;
                }

                string stem = designStem ?? mapName;
                if (designs.Any(d => d.Stem == stem))
                    stem = $"{stem}_{designs.Count(d => d.Stem.StartsWith(stem, StringComparison.Ordinal)) + 1}";
                designByKey[key] = designs.Count;
                designs.Add((stem, built, new List<string> { mapName }));
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine($"[FALLO] {mapName}: {ex}");
            }
        }

        Console.WriteLine($"{maps.Count} mapas del juego -> {designs.Count} dibujos distintos.");
        var producedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var designMembers = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);

        foreach ((string stem, Map map, List<string> members) in designs)
        {
            producedFiles.Add(stem + ".tmx");
            designMembers[stem + ".tmx"] = members;
            try
            {
                map.Id = stem;

                foreach (TileSheet sheet in map.TileSheets)
                {
                    string assetName = sheet.ImageSource.Replace('\\', '/');
                    if (assetName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                        assetName = assetName[..^4];
                    string fileStem = assetName.Split('/').Last();
                    tileSheetAssets.TryAdd(fileStem, assetName.Contains('/') ? assetName : "Maps/" + assetName);
                    sheet.ImageSource = fileStem + ".png";
                }

                string tempPath = Path.Combine(outDir, $".{stem}.tmp.tmx");
                TMXMap tmx = format.Store(map);
                NormalizeBoolProperties(tmx);
                new TMXParser().Export(tmx, tempPath, DataEncodingType.CSV);

                Map reloaded = format.Load(tempPath);
                List<string> diffs = MapComparer.Compare(map, reloaded, out List<string> animationWarnings);
                if (diffs.Count > 0)
                {
                    failures++;
                    Console.WriteLine($"[FALLO] {stem}: {diffs.Count} diferencias en la ida y vuelta TMX");
                    foreach (string d in diffs.Take(15))
                        Console.WriteLine("    " + d);
                    File.Delete(tempPath);
                    continue;
                }

                if (animationWarnings.Count > 0)
                {
                    knownLimitations[stem + ".tmx"] = animationWarnings;
                    Console.WriteLine($"[AVISO] {stem}: {animationWarnings.Count} casillas estáticas que Tiled mostrará animadas (limitación TMX, ver manifest.json)");
                }

                string newSha = Sha256(tempPath);
                string target = Path.Combine(outDir, stem + ".tmx");
                string generatedCopy = Path.Combine(outDir, stem + GeneratedSuffix);
                bool userEdited = File.Exists(target)
                    && !force
                    && Sha256(target) is string currentSha
                    && currentSha != newSha
                    && (!manifestFiles.TryGetValue(stem + ".tmx", out string? recorded) || recorded != currentSha);

                if (userEdited)
                {
                    File.Move(tempPath, generatedCopy, overwrite: true);
                    protectedCount++;
                    Console.WriteLine($"[RETOCADO] {stem}.tmx tiene cambios manuales: no se sobrescribe; versión nueva en {stem}{GeneratedSuffix}");
                }
                else
                {
                    File.Move(tempPath, target, overwrite: true);
                    if (File.Exists(generatedCopy))
                        File.Delete(generatedCopy);
                    written++;
                    string usedBy = members.Count == 1 && members[0] == stem ? string.Empty : $" <- {string.Join(", ", members)}";
                    Console.WriteLine($"[OK] {stem}.tmx ({map.Layers[0].LayerWidth}×{map.Layers[0].LayerHeight}, {map.Layers.Count} capas, {map.TileSheets.Count} tilesets){usedBy}");
                }

                manifestFiles[stem + ".tmx"] = newSha;
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine($"[FALLO] {stem}: {ex}");
            }
        }

        foreach ((string fileStem, string assetName) in tileSheetAssets)
        {
            string pngPath = Path.Combine(outDir, fileStem + ".png");
            try
            {
                if (string.Equals(assetName, FarmSlotModule.SteppingStonesAssetKey, StringComparison.OrdinalIgnoreCase))
                    File.Copy(Path.Combine(repoRoot, "Pelican4Ever", "assets", "stepping_stones.png"), pngPath, overwrite: true);
                else
                    content.ExportTexturePng(assetName, pngPath);
                Console.WriteLine($"[PNG] {fileStem}.png <- {assetName}");
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine($"[FALLO] tileset {fileStem} ({assetName}): {ex.Message}");
            }
        }

        // Retirar los TMX de exportaciones anteriores que ya no corresponden a ningún dibujo,
        // salvo que estén retocados a mano (su hash no coincide con el registrado).
        foreach (string old in manifestFiles.Keys.Where(f => !producedFiles.Contains(f)).ToList())
        {
            string oldPath = Path.Combine(outDir, old);
            if (!File.Exists(oldPath))
            {
                manifestFiles.Remove(old);
            }
            else if (Sha256(oldPath) == manifestFiles[old])
            {
                File.Delete(oldPath);
                manifestFiles.Remove(old);
                Console.WriteLine($"[RETIRADO] {old} (ya no es un dibujo propio)");
            }
            else
            {
                Console.WriteLine($"[AVISO] {old} ya no corresponde a ningún dibujo, pero está retocado a mano: se conserva.");
            }
        }

        WriteManifest(outDir, slots, manifestFiles, knownLimitations, designMembers);
        Console.WriteLine($"Hecho: {designs.Count} dibujos, {written} TMX escritos, {protectedCount} retocados protegidos, {tileSheetAssets.Count} tilesets, {failures} fallos.");
        return failures == 0 ? 0 : 1;
    }

    /// <summary>
    /// TMXTile escribe los booleanos con <c>bool.ToString()</c> (<c>True</c>) pero al leer solo acepta <c>true</c>,
    /// con lo que propiedades como <c>Buildable</c> volverían como <c>false</c>. Se normalizan al formato de Tiled.
    /// </summary>
    private static void NormalizeBoolProperties(TMXMap tmx)
    {
        IEnumerable<TMXProperty> all = (tmx.Properties ?? Array.Empty<TMXProperty>())
            .Concat(tmx.Tilesets.SelectMany(ts => (ts.Properties ?? Array.Empty<TMXProperty>())
                .Concat(ts.Tiles.SelectMany(t => t.Properties ?? Array.Empty<TMXProperty>()))))
            .Concat(tmx.Layers.SelectMany(l => l.Properties ?? Array.Empty<TMXProperty>()))
            .Concat(tmx.Objectgroups.SelectMany(g => g.Objects.SelectMany(o => o.Properties ?? Array.Empty<TMXProperty>())));

        foreach (TMXProperty property in all)
        {
            if (property.Type == "bool")
                property.StringValue = property.StringValue.ToLowerInvariant();
        }
    }

    /// <summary>
    /// Huella del dibujo de un mapa: tilesets, capas y casillas con sus propiedades. Excluye lo que el generador
    /// pone por instancia y no se dibuja: <c>Warp</c>, nombre/descripción y el destino de <c>MinecartTransport</c>.
    /// </summary>
    private static string DesignKey(Map map)
    {
        var sb = new System.Text.StringBuilder();
        foreach (KeyValuePair<string, PropertyValue> kv in map.Properties.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (kv.Key is not ("Warp" or "@Description"))
                sb.Append("M|").Append(kv.Key).Append('=').Append(kv.Value.ToString()).Append('\n');
        }

        foreach (TileSheet sheet in map.TileSheets)
            sb.Append("S|").Append(sheet.Id).Append('|').Append(sheet.ImageSource).Append('|').Append(sheet.SheetSize).Append('\n');

        foreach (Layer layer in map.Layers)
        {
            sb.Append("L|").Append(layer.Id).Append('|').Append(layer.LayerSize).Append('|').Append(layer.Visible).Append('\n');
            for (int y = 0; y < layer.LayerHeight; y++)
            {
                for (int x = 0; x < layer.LayerWidth; x++)
                {
                    Tile? tile = layer.Tiles[x, y];
                    if (tile == null)
                    {
                        sb.Append('.');
                        continue;
                    }

                    sb.Append(tile is AnimatedTile anim
                        ? $"A{anim.TileSheet.Id}:{string.Join("/", anim.TileFrames.Select(f => f.TileIndex))}@{anim.FrameInterval}"
                        : $"T{tile.TileSheet.Id}:{tile.TileIndex}:{tile.BlendMode}");
                    foreach (KeyValuePair<string, PropertyValue> kv in tile.Properties.OrderBy(p => p.Key, StringComparer.Ordinal))
                    {
                        string value = kv.Value.ToString();
                        if (kv.Key == "Action" && value.StartsWith("MinecartTransport", StringComparison.Ordinal))
                            value = "MinecartTransport";
                        sb.Append('{').Append(kv.Key).Append('=').Append(value).Append('}');
                    }

                    sb.Append(',');
                }
            }
        }

        return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static string FindRepoRoot()
    {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (DirectoryInfo? dir = new(start); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Pelican4Ever.sln")))
                    return dir.FullName;
            }
        }

        throw new InvalidOperationException("No se encontró la raíz del repositorio (Pelican4Ever.sln).");
    }

    private static string ResolveContentDir(string repoRoot)
    {
        string? env = Environment.GetEnvironmentVariable("STARDEW_CONTENT_DIR");
        if (!string.IsNullOrWhiteSpace(env))
            return env;

        string localProps = Path.Combine(repoRoot, "local.props");
        if (File.Exists(localProps))
        {
            string? gamePath = XDocument.Load(localProps).Descendants().FirstOrDefault(e => e.Name.LocalName == "GamePath")?.Value;
            if (!string.IsNullOrWhiteSpace(gamePath))
                return Path.Combine(gamePath, "Content");
        }

        throw new InvalidOperationException("Define STARDEW_CONTENT_DIR o GamePath en local.props.");
    }

    private static List<DoorModel> LoadDoors(string repoRoot)
    {
        string path = Path.Combine(repoRoot, "Pelican4Ever", "assets", "doors.json");
        var raw = JsonSerializer.Deserialize<List<DoorModel>>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
        return FarmSlotModule.FilterValidDoors(raw, (doorId, err) => Console.WriteLine($"[AVISO] Puerta '{doorId}' descartada: {err}"));
    }

    private static Dictionary<string, string> LoadManifestFiles(string outDir)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string path = Path.Combine(outDir, ManifestFileName);
        if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path))?["files"] is JsonObject obj)
        {
            foreach ((string name, JsonNode? value) in obj)
            {
                if (value?.GetValue<string>() is string sha)
                    files[name] = sha;
            }
        }

        return files;
    }

    private static void WriteManifest(string outDir, int slots, Dictionary<string, string> files, SortedDictionary<string, List<string>> knownLimitations, SortedDictionary<string, List<string>> designMembers)
    {
        var designsObj = new JsonObject();
        foreach ((string name, List<string> members) in designMembers)
            designsObj[name] = new JsonArray(members.Select(m => (JsonNode?)JsonValue.Create(m)).ToArray());

        var limitsObj = new JsonObject();
        foreach ((string name, List<string> cells) in knownLimitations)
            limitsObj[name] = new JsonArray(cells.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray());

        var filesObj = new JsonObject();
        foreach ((string name, string sha) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
            filesObj[name] = sha;

        var manifest = new JsonObject
        {
            ["spec"] = "docs/mapas-tmx-paralelos.md",
            ["generator"] = "tools/MapRenderer exporttmx",
            ["farmSlotCount"] = slots,
            ["note"] = "SHA-256 del último TMX generado por mapa; un .tmx con otro hash se considera retocado a mano y no se sobrescribe sin --force.",
            ["files"] = filesObj,
            ["designs"] = designsObj,
            ["staticTilesAnimatedByTiled"] = limitsObj,
        };
        File.WriteAllText(Path.Combine(outDir, ManifestFileName), manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }

    private static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}

/// <summary>Compara dos mapas xTile casilla a casilla para la validación de ida y vuelta (<c>TMX-05</c>).</summary>
internal static class MapComparer
{
    /// <summary>
    /// Devuelve las diferencias reales y, aparte, las casillas afectadas por la limitación de Tiled
    /// (la animación pertenece al tile del tileset, no a la casilla): un índice estático que el mismo mapa
    /// usa animado en otra casilla vuelve animado al releer el TMX.
    /// </summary>
    public static List<string> Compare(Map expected, Map actual, out List<string> tiledAnimationWarnings)
    {
        var diffs = new List<string>();
        tiledAnimationWarnings = new List<string>();
        CompareProps("mapa", expected.Properties, actual.Properties, diffs);
        if (expected.Description != actual.Description)
            diffs.Add($"descripción '{expected.Description}' != '{actual.Description}'");

        var actualSheets = actual.TileSheets.ToDictionary(s => s.Id, StringComparer.Ordinal);
        foreach (TileSheet sheet in expected.TileSheets)
        {
            if (!actualSheets.TryGetValue(sheet.Id, out TileSheet? other))
            {
                diffs.Add($"tileset '{sheet.Id}' ausente");
                continue;
            }

            if (sheet.SheetSize != other.SheetSize)
                diffs.Add($"tileset '{sheet.Id}': tamaño {sheet.SheetSize} != {other.SheetSize}");
            if (!string.Equals(sheet.ImageSource, other.ImageSource, StringComparison.Ordinal))
                diffs.Add($"tileset '{sheet.Id}': imagen '{sheet.ImageSource}' != '{other.ImageSource}'");
            CompareProps($"tileset '{sheet.Id}'", sheet.Properties, other.Properties, diffs);
        }

        if (expected.TileSheets.Count != actual.TileSheets.Count)
            diffs.Add($"número de tilesets {expected.TileSheets.Count} != {actual.TileSheets.Count}");

        var expectedLayers = expected.Layers.Select(l => l.Id).ToList();
        var actualLayers = actual.Layers.Select(l => l.Id).ToList();
        if (!expectedLayers.SequenceEqual(actualLayers))
            diffs.Add($"capas [{string.Join(",", expectedLayers)}] != [{string.Join(",", actualLayers)}]");

        foreach (Layer layer in expected.Layers)
        {
            Layer? other = actual.GetLayer(layer.Id);
            if (other == null)
                continue;
            if (layer.LayerSize != other.LayerSize)
            {
                diffs.Add($"capa {layer.Id}: tamaño {layer.LayerSize} != {other.LayerSize}");
                continue;
            }
            if (layer.Visible != other.Visible)
                diffs.Add($"capa {layer.Id}: visible {layer.Visible} != {other.Visible}");
            CompareProps($"capa {layer.Id}", layer.Properties, other.Properties, diffs);

            for (int x = 0; x < layer.LayerWidth; x++)
            {
                for (int y = 0; y < layer.LayerHeight; y++)
                {
                    Tile? a = layer.Tiles[x, y];
                    Tile? b = other.Tiles[x, y];
                    if (a is StaticTile && b is AnimatedTile anim
                        && anim.TileSheet.Id == a.TileSheet.Id
                        && anim.TileFrames[0].TileIndex == a.TileIndex
                        && a.BlendMode == b.BlendMode
                        && PropsEqual(a.Properties, b.Properties))
                    {
                        tiledAnimationWarnings.Add($"{layer.Id} ({x},{y}): {Describe(a)} -> {Describe(b)}");
                        continue;
                    }

                    string? diff = CompareTile(a, b);
                    if (diff != null)
                        diffs.Add($"{layer.Id} ({x},{y}): {diff}");
                }
            }
        }

        return diffs;
    }

    private static string? CompareTile(Tile? a, Tile? b)
    {
        if (a == null && b == null)
            return null;
        if (a == null || b == null)
            return $"{Describe(a)} != {Describe(b)}";

        string da = Describe(a);
        string db = Describe(b);
        if (da != db)
            return $"{da} != {db}";

        var props = new List<string>();
        CompareProps("casilla", a.Properties, b.Properties, props);
        return props.Count > 0 ? string.Join("; ", props) : null;
    }

    private static string Describe(Tile? tile) => tile switch
    {
        null => "vacía",
        AnimatedTile anim => $"anim[{anim.TileSheet.Id}:{string.Join("/", anim.TileFrames.Select(f => f.TileIndex))}@{anim.FrameInterval}ms]",
        _ => $"{tile.TileSheet.Id}:{tile.TileIndex}{(tile.BlendMode != BlendMode.Alpha ? $" blend={tile.BlendMode}" : "")}",
    };

    /// <summary>
    /// Metadatos que el lector TMX de SMAPI añade al cargar con su valor por defecto (no son datos del mapa).
    /// <c>@FirstGid</c>/<c>@LastGid</c> se ignoran siempre; <c>@Description</c> se compara aparte.
    /// </summary>
    private static readonly Dictionary<string, string?> LoaderMetadataDefaults = new(StringComparer.Ordinal)
    {
        ["@FirstGid"] = null,
        ["@LastGid"] = null,
        ["@Description"] = null,
        ["@OffsetX"] = "0",
        ["@OffsetY"] = "0",
        ["@Opacity"] = "1",
        ["@Rotation"] = "0",
        ["@Flip"] = "0",
    };

    private static bool PropsEqual(IPropertyCollection a, IPropertyCollection b)
    {
        var scratch = new List<string>();
        CompareProps(string.Empty, a, b, scratch);
        return scratch.Count == 0;
    }

    private static string? Normalized(IPropertyCollection props, string key)
    {
        if (props.TryGetValue(key, out PropertyValue? value))
            return value.ToString();
        return LoaderMetadataDefaults.TryGetValue(key, out string? def) ? def : null;
    }

    private static void CompareProps(string where, IPropertyCollection a, IPropertyCollection b, List<string> diffs)
    {
        foreach (string key in a.Keys.Union(b.Keys))
        {
            if (LoaderMetadataDefaults.TryGetValue(key, out string? def) && def == null)
                continue;

            string? va = Normalized(a, key);
            string? vb = Normalized(b, key);
            if (va == vb)
                continue;
            if (va == null)
                diffs.Add($"{where}: propiedad extra {key}='{vb}'");
            else if (vb == null)
                diffs.Add($"{where}: falta propiedad {key}");
            else
                diffs.Add($"{where}: {key} '{va}' != '{vb}'");
        }
    }
}

/// <summary>
/// Lector de <c>Content/*.xnb</c> sin dispositivo gráfico: mapas con el lector xTile del juego y texturas
/// decodificadas a RGBA para exportarlas a PNG (<c>TMX-02</c>, <c>TMX-04</c>).
/// </summary>
internal sealed class XnbContent
{
    private static readonly string[] TextureReaderKeys =
    {
        "Microsoft.Xna.Framework.Content.Texture2DReader",
        "Microsoft.Xna.Framework.Content.Texture2DReader, Microsoft.Xna.Framework.Graphics, Version=4.0.0.0, Culture=neutral, PublicKeyToken=842cf8be1de50553",
    };

    private static bool readersRegistered;
    private readonly UncachedContentManager manager;

    public XnbContent(string contentDir)
    {
        if (!readersRegistered)
        {
            foreach (string key in TextureReaderKeys)
                ContentTypeReaderManager.AddTypeCreator(key, () => new RawTextureReader());
            readersRegistered = true;
        }

        manager = new UncachedContentManager(new HeadlessServices(), contentDir);
    }

    /// <summary>Carga una copia nueva del mapa (sin caché: los generadores pueden mutar el mapa recibido).</summary>
    public Map LoadMap(string assetName) => manager.LoadFresh<Map>(assetName);

    public void ExportTexturePng(string assetName, string pngPath)
    {
        RawTexture texture = manager.LoadFresh<RawTexture>(assetName);
        byte[] rgba = texture.Data;
        for (int i = 0; i < rgba.Length; i += 4)
        {
            byte alpha = rgba[i + 3];
            if (alpha is > 0 and < 255)
            {
                rgba[i] = (byte)Math.Min(255, rgba[i] * 255 / alpha);
                rgba[i + 1] = (byte)Math.Min(255, rgba[i + 1] * 255 / alpha);
                rgba[i + 2] = (byte)Math.Min(255, rgba[i + 2] * 255 / alpha);
            }
        }

        using Image<Rgba32> image = Image.LoadPixelData<Rgba32>(rgba, texture.Width, texture.Height);
        image.SaveAsPng(pngPath);
    }

    private sealed class UncachedContentManager : ContentManager
    {
        public UncachedContentManager(IServiceProvider services, string rootDirectory)
            : base(services, rootDirectory)
        {
        }

        public T LoadFresh<T>(string assetName) => ReadAsset<T>(assetName, null);
    }

    private sealed class HeadlessServices : IServiceProvider, IGraphicsDeviceService
    {
        public GraphicsDevice GraphicsDevice => null!;

        public event EventHandler<EventArgs>? DeviceCreated { add { } remove { } }
        public event EventHandler<EventArgs>? DeviceDisposing { add { } remove { } }
        public event EventHandler<EventArgs>? DeviceReset { add { } remove { } }
        public event EventHandler<EventArgs>? DeviceResetting { add { } remove { } }

        public object? GetService(Type serviceType) => serviceType == typeof(IGraphicsDeviceService) ? this : null;
    }
}

internal sealed class RawTexture
{
    public int Width { get; init; }
    public int Height { get; init; }
    public byte[] Data { get; init; } = Array.Empty<byte>();
}

/// <summary>Lee el primer nivel de una <c>Texture2D</c> XNB en formato <c>SurfaceFormat.Color</c> (RGBA premultiplicado).</summary>
internal sealed class RawTextureReader : ContentTypeReader<RawTexture>
{
    protected override RawTexture Read(ContentReader input, RawTexture existingInstance)
    {
        int surfaceFormat = input.ReadInt32();
        int width = input.ReadInt32();
        int height = input.ReadInt32();
        int levels = input.ReadInt32();
        if (surfaceFormat != 0)
            throw new NotSupportedException($"Formato de superficie {surfaceFormat} no soportado (solo Color).");

        byte[] data = input.ReadBytes(input.ReadInt32());
        for (int level = 1; level < levels; level++)
            input.ReadBytes(input.ReadInt32());

        return new RawTexture { Width = width, Height = height, Data = data };
    }
}
