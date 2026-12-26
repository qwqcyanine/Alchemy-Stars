using System.Text.Json;
using System.Text.RegularExpressions;

namespace AlchemyStars.Engine;

/// <summary>Auto-discovered weapon bundle assets ready to pass into <see cref="QcProjectRequest"/>.</summary>
public sealed record DiscoveredWeaponBundle(
    IReadOnlyList<ModelPartSpec> Parts,
    string AnimationDirectory,
    string StatsFile,
    string IconDirectory,
    string WeaponId,
    string PrintName,
    string SoundDirectory = "",
    string LocomotionDirectory = "");

/// <summary>
/// Attachment slot rules derived from CoD part names only (no guessed gameplay numbers):
/// default part per slot, magazine capacity, the smag/xmag animation variant and same-weapon part discovery.
/// </summary>
public static partial class QcAttachments
{
    /// <summary>mag_20_9p → 20; null when the token carries no capacity.</summary>
    public static int? Capacity(string token) =>
        MagCapacity().Match(token) is { Success: true } match ? int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;

    /// <summary>Slot name shared by a group's tokens: bar / bar_long / barsil → bar.</summary>
    public static string SlotName(IEnumerable<string> tokens) => tokens.MinBy(token => token.Length)!.Split('_')[0];

    /// <summary>
    /// Puts the default part first. The default is the token equal to the slot name (bar, stock); for magazines
    /// without one, the median capacity (20/30/50 → 30). Otherwise nothing is the default (CoD grip tapes):
    /// the parts keep their order and <paramref name="emptyDefault"/> is set, so the slot starts empty.
    /// </summary>
    public static T[] DefaultFirst<T>(T[] parts, Func<T, string> token, out bool emptyDefault)
    {
        emptyDefault = false;
        if (parts.Length == 1) return parts; // a lone part is what the user wants on the gun
        var name = SlotName(parts.Select(token));
        if (Array.FindIndex(parts, part => token(part) == name) is var exact and >= 0)
            return [parts[exact], .. parts.Where((_, index) => index != exact)];
        if (Array.FindIndex(parts, part => string.Equals(token(part), name + "no", StringComparison.OrdinalIgnoreCase)) is var noDefault and >= 0)
            return [parts[noDefault], .. parts.Where((_, index) => index != noDefault)];
        if (parts.All(part => Capacity(token(part)) is not null))
        {
            var byCapacity = parts.OrderBy(part => Capacity(token(part))).ToArray();
            var median = (byCapacity.Length - 1) / 2;
            return [byCapacity[median], .. byCapacity.Where((_, index) => index != median)];
        }
        emptyDefault = true;
        return parts;
    }

    /// <summary>CoD reload/inspect variant for a magazine relative to the default one: smaller → smag, larger → xmag.</summary>
    public static string? MagVariant(int? capacity, int? defaultCapacity) =>
        capacity is { } rounds && defaultCapacity is { } standard && rounds != standard ? (rounds < standard ? "smag" : "xmag") : null;

    /// <summary>The variant a sequence or foley alias belongs to: reload_empty_smag / wfoly_..._inspect_xmag_03 → xmag; "" for the default.</summary>
    public static string VariantOf(string name) => Variant().Match(name) is { Success: true } match ? match.Groups[1].Value : "";

    /// <summary>
    /// Other parts of the receiver's weapon next to it: vm_jup_jp03_sm_pmike_rec_000_LOD0.cast → every
    /// vm_jup_jp03_sm_pmike_*_LOD0.cast in sibling folders (Saluki/Greyhound export one folder per part) or the same folder.
    /// Excludes blueprint alias parts (containing "__") and alternate receiver variants (*_rec_*).
    /// </summary>
    public static IReadOnlyList<string> Siblings(string weaponFile)
    {
        var stem = LodSuffix().Replace(Path.GetFileNameWithoutExtension(weaponFile), "");
        var family = stem.LastIndexOf('_', Math.Max(0, PartIndex().Replace(stem, "").Length - 1)) is var cut and > 0
            ? stem[..(cut + 1)] : "";
        var folder = Path.GetDirectoryName(Path.GetFullPath(weaponFile));
        // A family must still name the weapon (vm_jup_jp03_sm_pmike_), not just a prefix every export shares.
        if (family.Count(character => character == '_') < 3 || folder is null) return [];
        // Same folder, plus one folder per part next to it (models/<part>/<part>_LOD0.cast); never a recursive drive scan.
        var folders = Path.GetDirectoryName(folder) is { } parent ? Directory.EnumerateDirectories(parent).Prepend(folder) : [folder];
        return folders.SelectMany(path => Directory.EnumerateFiles(path, family + "*_LOD0.cast"))
            .Where(path => !string.Equals(Path.GetFullPath(path), Path.GetFullPath(weaponFile), StringComparison.OrdinalIgnoreCase))
            .Where(path =>
            {
                var fileStem = LodSuffix().Replace(Path.GetFileNameWithoutExtension(path), "");
                return !fileStem.Contains("__", StringComparison.Ordinal) && !ReceiverVariant().IsMatch(fileStem);
            })
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// Auto-discovers viewhands, receiver, all non-blueprint attachments, animations, stats directory, icon directory,
    /// and display name from a weapon_bundle.json file, weapon export folder, or receiver CAST file.
    /// </summary>
    public static DiscoveredWeaponBundle DiscoverBundle(string bundleOrDirOrReceiver, string? viewHandsOverride = null)
    {
        if (string.IsNullOrWhiteSpace(bundleOrDirOrReceiver))
            throw new ArgumentException("Bundle path or directory cannot be empty.", nameof(bundleOrDirOrReceiver));

        var full = Path.GetFullPath(bundleOrDirOrReceiver.Trim());
        string? bundleJson = null;
        string rootDir;
        string? receiverPath = null;
        string? handsPath = !string.IsNullOrWhiteSpace(viewHandsOverride) && File.Exists(viewHandsOverride)
            ? Path.GetFullPath(viewHandsOverride) : null;
        string animDir = "";
        string locoDir = "";
        string soundsDir = "";
        string statsDir = "";
        string iconsDir = "";
        string weaponId = "";
        var attachmentPaths = new List<string>();

        if (File.Exists(full) && string.Equals(Path.GetFileName(full), "weapon_bundle.json", StringComparison.OrdinalIgnoreCase))
        {
            bundleJson = full;
            rootDir = Path.GetDirectoryName(full)!;
        }
        else if (Directory.Exists(full) && File.Exists(Path.Combine(full, "weapon_bundle.json")))
        {
            bundleJson = Path.Combine(full, "weapon_bundle.json");
            rootDir = full;
        }
        else if (File.Exists(full))
        {
            receiverPath = full;
            var fileDir = Path.GetDirectoryName(full)!;
            var maybeModels = Path.GetDirectoryName(fileDir);
            rootDir = maybeModels is not null && string.Equals(Path.GetFileName(maybeModels), "models", StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(maybeModels) ?? fileDir
                : string.Equals(Path.GetFileName(fileDir), "models", StringComparison.OrdinalIgnoreCase)
                    ? Path.GetDirectoryName(fileDir) ?? fileDir
                    : fileDir;
        }
        else if (Directory.Exists(full))
        {
            rootDir = full;
        }
        else
        {
            throw new FileNotFoundException($"Weapon bundle, directory, or receiver not found: {full}");
        }

        if (bundleJson is not null)
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(bundleJson));
            var root = doc.RootElement;
            if (root.TryGetProperty("weapon_id", out var widEl) && widEl.ValueKind == JsonValueKind.String)
                weaponId = widEl.GetString() ?? "";
            if (handsPath is null && root.TryGetProperty("hands_cast", out var hcEl) && hcEl.ValueKind == JsonValueKind.String)
            {
                var hc = hcEl.GetString();
                if (!string.IsNullOrWhiteSpace(hc) && File.Exists(hc)) handsPath = Path.GetFullPath(hc);
            }
            if (root.TryGetProperty("animations_dir", out var adEl) && adEl.ValueKind == JsonValueKind.String)
            {
                var ad = adEl.GetString();
                if (!string.IsNullOrWhiteSpace(ad) && Directory.Exists(ad)) animDir = Path.GetFullPath(ad);
            }
            if (root.TryGetProperty("locomotion_dir", out var ldEl) && ldEl.ValueKind == JsonValueKind.String)
            {
                var ld = ldEl.GetString();
                if (!string.IsNullOrWhiteSpace(ld) && HasCastsDir(ld)) locoDir = Path.GetFullPath(ld);
            }
            if (root.TryGetProperty("sounds_dir", out var sndEl) && sndEl.ValueKind == JsonValueKind.String)
            {
                var snd = sndEl.GetString();
                if (!string.IsNullOrWhiteSpace(snd) && HasSoundsDir(snd)) soundsDir = Path.GetFullPath(snd);
            }
            if (root.TryGetProperty("stats_dir", out var sdEl) && sdEl.ValueKind == JsonValueKind.String)
            {
                var sd = sdEl.GetString();
                if (!string.IsNullOrWhiteSpace(sd) && HasStatsJson(sd)) statsDir = Path.GetFullPath(sd);
            }
            if (root.TryGetProperty("icons_dir", out var idEl) && idEl.ValueKind == JsonValueKind.String)
            {
                var id = idEl.GetString();
                if (!string.IsNullOrWhiteSpace(id) && HasIconsDir(id)) iconsDir = Path.GetFullPath(id);
            }

            if (root.TryGetProperty("models", out var modelsEl) && modelsEl.ValueKind == JsonValueKind.Array)
            {
                var entries = new List<(string Name, string Cast)>();
                foreach (var item in modelsEl.EnumerateArray())
                {
                    var name = item.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() ?? "" : "";
                    var cast = item.TryGetProperty("cast", out var cEl) && cEl.ValueKind == JsonValueKind.String ? cEl.GetString() ?? "" : "";
                    if (name.Contains("__", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(cast) || !File.Exists(cast))
                        continue;
                    if (name.Length == 0)
                        name = LodSuffix().Replace(Path.GetFileNameWithoutExtension(cast), "");
                    entries.Add((name, Path.GetFullPath(cast)));
                }

                var rec = entries.FirstOrDefault(e => ReceiverVariant().IsMatch(e.Name));
                if (rec.Cast is null && entries.Count > 0) rec = entries[0];
                if (rec.Cast is not null)
                {
                    receiverPath = rec.Cast;
                    foreach (var (_, cast) in entries)
                    {
                        if (string.Equals(cast, receiverPath, StringComparison.OrdinalIgnoreCase)) continue;
                        var stem = LodSuffix().Replace(Path.GetFileNameWithoutExtension(cast), "");
                        if (ReceiverVariant().IsMatch(stem)) continue;
                        attachmentPaths.Add(cast);
                    }
                }
            }
        }
        else
        {
            var modelsDir = Directory.Exists(Path.Combine(rootDir, "models")) ? Path.Combine(rootDir, "models") : rootDir;
            if (handsPath is null)
            {
                handsPath = Directory.EnumerateFiles(modelsDir, "viewhands*_LOD0.cast", SearchOption.AllDirectories)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
            }
            if (receiverPath is null)
            {
                receiverPath = Directory.EnumerateFiles(modelsDir, "*_LOD0.cast", SearchOption.AllDirectories)
                    .Where(p =>
                    {
                        var stem = LodSuffix().Replace(Path.GetFileNameWithoutExtension(p), "");
                        return !stem.Contains("__", StringComparison.Ordinal) && ReceiverVariant().IsMatch(stem);
                    })
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
            }
            if (receiverPath is not null)
                attachmentPaths.AddRange(Siblings(receiverPath));
        }

        if (handsPath is null)
            throw new FileNotFoundException($"Could not locate viewhands *_LOD0.cast under '{rootDir}'.");
        if (receiverPath is null)
            throw new FileNotFoundException($"Could not locate receiver *_LOD0.cast under '{rootDir}'.");

        if (weaponId.Length == 0)
        {
            var stem = LodSuffix().Replace(Path.GetFileNameWithoutExtension(receiverPath), "");
            var stripped = ReceiverVariant().Replace(stem, "");
            weaponId = stripped.StartsWith("vm_", StringComparison.OrdinalIgnoreCase) ? stripped[3..] : stripped;
        }

        // Prefer sibling vm_animations when present and non-empty
        var vmAnims = Path.Combine(rootDir, "vm_animations");
        if (Directory.Exists(vmAnims) && Directory.EnumerateFiles(vmAnims, "*.cast").Any())
            animDir = vmAnims;
        else if (animDir.Length == 0 && Directory.Exists(Path.Combine(rootDir, "animations")))
            animDir = Path.Combine(rootDir, "animations");

        if (locoDir.Length == 0) locoDir = FindNearbyLocomotionDir(rootDir);
        if (soundsDir.Length == 0) soundsDir = FindNearbySoundsDir(rootDir);
        if (statsDir.Length == 0) statsDir = FindNearbyStatsDir(rootDir);
        if (iconsDir.Length == 0) iconsDir = FindNearbyIconsDir(rootDir);

        var parts = new List<ModelPartSpec>(2 + attachmentPaths.Count)
        {
            new(handsPath, ModelPartKind.ViewHands),
            new(receiverPath, ModelPartKind.Weapon),
        };
        foreach (var att in attachmentPaths.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            parts.Add(new(att, ModelPartKind.Attachment, ""));

        var printName = "";
        if (statsDir.Length > 0 && Cod20Stats.Load(statsDir) is { } stats)
        {
            var codWeapon = stats.Find(weaponId);
            if (codWeapon is not null)
                printName = stats.WeaponDisplayName(codWeapon) ?? "";
        }

        return new DiscoveredWeaponBundle(parts, animDir, statsDir, iconsDir, weaponId, printName, soundsDir, locoDir);
    }

    /// <summary>Finds a nearby akimbo_locomotion or locomotion folder containing *.cast clips.</summary>
    public static string FindNearbyLocomotionDir(string startDir)
    {
        var dir = Path.GetFullPath(startDir);
        var parent = Path.GetDirectoryName(dir);
        var candidates = new List<string>
        {
            Path.Combine(dir, "akimbo_locomotion"),
            Path.Combine(dir, "locomotion"),
        };
        if (parent is not null)
        {
            candidates.Add(Path.Combine(parent, "akimbo_locomotion"));
            candidates.Add(Path.Combine(parent, "locomotion"));
        }
        return candidates.FirstOrDefault(HasCastsDir) ?? "";
    }

    /// <summary>Finds a nearby exported sounds folder (containing WAVs or adjacent sndbanks/csv).</summary>
    public static string FindNearbySoundsDir(string startDir)
    {
        var dir = Path.GetFullPath(startDir);
        var parent = Path.GetDirectoryName(dir);
        var candidates = new List<string> { Path.Combine(dir, "sounds") };
        if (parent is not null)
        {
            candidates.Add(Path.Combine(parent, "sounds"));
            candidates.Add(Path.Combine(parent, "shared", "sounds"));
        }
        return candidates.FirstOrDefault(HasSoundsDir) ?? "";
    }

    /// <summary>Finds a nearby stats folder containing cod20_weapons.json or iw7_weapons.json.</summary>
    public static string FindNearbyStatsDir(string startDir)
    {
        var dir = Path.GetFullPath(startDir);
        var parent = Path.GetDirectoryName(dir);
        var candidates = new List<string>
        {
            Path.Combine(dir, "mw6_stats"),
            Path.Combine(dir, "stats"),
            Path.Combine(dir, "iw7_stats_full"),
        };
        if (parent is not null)
        {
            candidates.Add(Path.Combine(parent, "mw6_stats"));
            candidates.Add(Path.Combine(parent, "shared", "mw6_stats"));
            candidates.Add(Path.Combine(parent, "stats"));
            candidates.Add(Path.Combine(parent, "iw7_stats_full"));
            candidates.Add(Path.Combine(parent, "shared", "iw7_stats_full"));
        }
        return candidates.FirstOrDefault(HasStatsJson) ?? "";
    }

    /// <summary>Finds a nearby icon directory containing icon_attachment or icon_weapon subfolders.</summary>
    public static string FindNearbyIconsDir(string startDir)
    {
        var dir = Path.GetFullPath(startDir);
        var parent = Path.GetDirectoryName(dir);
        var candidates = new List<string> { Path.Combine(dir, "icons") };
        if (parent is not null)
        {
            candidates.Add(Path.Combine(parent, "icons"));
            candidates.Add(Path.Combine(parent, "shared", "icons"));
        }
        return candidates.FirstOrDefault(HasIconsDir) ?? "";
    }

    private static bool HasCastsDir(string dir) =>
        Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*.cast").Any();

    private static bool HasSoundsDir(string dir) =>
        Directory.Exists(dir) && (Directory.EnumerateFiles(dir, "*.wav", SearchOption.AllDirectories).Any()
            || CodFolders.WithNeighbours(dir, "sndbanks").Any(b => Directory.EnumerateFiles(b, "*.csv", SearchOption.AllDirectories).Any()));

    private static bool HasStatsJson(string dir) =>
        Directory.Exists(dir) && (File.Exists(Path.Combine(dir, "cod20_weapons.json")) || File.Exists(Path.Combine(dir, "iw7_weapons.json")));

    private static bool HasIconsDir(string dir) =>
        Directory.Exists(dir) && (Directory.Exists(Path.Combine(dir, "icon_attachment")) || Directory.Exists(Path.Combine(dir, "icon_weapon")));

    [GeneratedRegex(@"^(?:mag|xmag|smag|drum)_(\d+)(?:_|$)", RegexOptions.IgnoreCase)] private static partial Regex MagCapacity();
    [GeneratedRegex(@"_(smag|xmag)(?:_|$)")] private static partial Regex Variant();
    [GeneratedRegex("_LOD\\d+$", RegexOptions.IgnoreCase)] private static partial Regex LodSuffix();
    [GeneratedRegex("_\\d+$")] private static partial Regex PartIndex();
    [GeneratedRegex(@"_(?:rec|receiver)(?:_\d+)?$", RegexOptions.IgnoreCase)] private static partial Regex ReceiverVariant();
}
