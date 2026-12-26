using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AlchemyStars.Engine;

/// <summary>
/// MW3 2023 (COD20) gameplay numbers from cod20_weapons.json (D:\cod_tool\cod20_dump, tools/export.py): weapon damage,
/// ranges, fire rate, ADS time, hip spread, recoil, and per-attachment modifier scales (only values != 1).
/// </summary>
public sealed partial class Cod20Stats
{
    [GeneratedRegex("^\\s*\"#hash_([0-9a-f]+)\": \"(.*)\",?\\s*$", RegexOptions.Multiline)] private static partial Regex LocalizeLine();
    /// <param name="Name">CoD weapon asset, e.g. jup_jp03_sm_pmike_mp.</param>
    /// <param name="Damage">Near to far, 4 values (0 = unused band).</param>
    /// <param name="RangeM">Damage band ends in meters (0 = unused).</param>
    /// <param name="RecoilVertical">Mean of the 12 vertical recoil stages (CoD units).</param>
    public sealed record Weapon(string Name, int[] Damage, float[] RangeM, float Rpm, int AdsMs, float HipSpreadMax,
        float GunKick, float RecoilVertical, float Head, float Leg,
        int ClipSize = 0, string DisplayName = "", string FireType = "", int BurstCount = 0,
        float PenetrateMult = 1f, int ShotCount = 1, float AdsSpread = 0f, float MoveSpeedScale = 1f,
        string WeapClass = "", float HipSpreadMin = 0f, string[]? AllowedViewModels = null, float AdsZoomFov = 0f,
        int PenetrateType = -1, string[]? Attachments = null, int MaxAmmo = 0)
    {
        /// <summary>Attachment keys of this weapon: jup_jp03_sm_pmike_mp -> jup_jp03_sm_pmike_, iw7_cheytac_mpr -> iw7_cheytac_.</summary>
        public string Prefix => Name.EndsWith("_mp", StringComparison.OrdinalIgnoreCase) ? Name[..^2]
            : (Name.EndsWith("_mpr", StringComparison.OrdinalIgnoreCase) || Name.EndsWith("_mpl", StringComparison.OrdinalIgnoreCase)) ? Name[..^3]
            : Name + "_";
    }

    // MW Base reference gun: official mg_mike4 (Cone.Hip 0.45, Recoil.Shake 1.1, Vertical {0.5, 0.75}) against
    // iw9_ar_mike4_mp (hip 7.5, gun kick 24, vertical 51.5). CoD spread/kick units have no MW Base equivalent, only ratios.
    private const float HipPerCod = 0.45f / 7.5f, ShakePerKick = 1.1f / 24f, VerticalPerCod = 0.5f / 51.5f;

    private readonly Dictionary<string, Weapon> weapons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, float>> mods = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Name, int Clip)> magazines = [];
    private readonly Dictionary<ulong, string> localize = [];
    private readonly Dictionary<string, string> plainLocalize = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> reticlePreviews = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> blueprintNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> blueprintKeys = new(StringComparer.OrdinalIgnoreCase);
    private string folder = "";

    /// <summary>
    /// Reads a weapon stats JSON (docs/QC_GENERATOR.md has the schema). The path may be the file itself or a folder: then
    /// cod20_weapons.json, else the first top-level *.json with a "weapons" array. Null when the path is empty or missing.
    /// </summary>
    public static Cod20Stats? Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = path.Trim();
        var file = Directory.Exists(path) ? StatsFile(path) : path;
        if (file is null || !File.Exists(file)) return null;
        using var json = JsonDocument.Parse(File.ReadAllBytes(file));
        var stats = new Cod20Stats { folder = Path.GetDirectoryName(file)! };
        var root = json.RootElement;
        var attViewModels = LoadAttachmentViewModels(stats.folder);
        foreach (var item in root.GetProperty("weapons").EnumerateArray())
        {
            if (item.GetProperty("rpm").ValueKind != JsonValueKind.Number) continue;
            static float F(JsonElement e, string key, float fallback = 0) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : fallback;
            static int I(JsonElement e, string key, int fallback = 0) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : fallback;
            static string S(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            var stages = item.TryGetProperty("recoil_v_stages", out var s) && s.ValueKind == JsonValueKind.Array
                ? s.EnumerateArray().Select(v => v.GetSingle()).ToArray() : [];
            var loc = item.TryGetProperty("locdmg", out var l) && l.ValueKind == JsonValueKind.Object ? l : default;
            float Loc(string key) => loc.ValueKind == JsonValueKind.Object ? F(loc, key, 1) : 1;
            static bool KeepViewModel(string vm) =>
                vm.Length > 0
                && !vm.StartsWith("cosmetic_", StringComparison.OrdinalIgnoreCase)
                && !vm.Contains("invis", StringComparison.OrdinalIgnoreCase);

            string[]? allowedViewModels = null;
            if (item.TryGetProperty("allowed_view_models", out var avm) && avm.ValueKind == JsonValueKind.Array)
            {
                allowedViewModels = avm.EnumerateArray()
                    .Where(v => v.ValueKind == JsonValueKind.String)
                    .Select(v => v.GetString()!)
                    .Where(KeepViewModel)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            else if (attViewModels.Count > 0 && item.TryGetProperty("attachments", out var attsArr) && attsArr.ValueKind == JsonValueKind.Array)
            {
                allowedViewModels = attsArr.EnumerateArray()
                    .Where(v => v.ValueKind == JsonValueKind.String)
                    .Select(v => v.GetString() ?? "")
                    .Where(an => an.Length > 0 && !an.StartsWith("cos_", StringComparison.OrdinalIgnoreCase))
                    .Select(an => attViewModels.GetValueOrDefault(an, ""))
                    .Where(KeepViewModel)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }

            var name = item.GetProperty("name").GetString()!;
            stats.weapons[name] = new(name,
                [.. item.GetProperty("damage").EnumerateArray().Select(v => v.GetInt32())],
                [.. item.GetProperty("range_m").EnumerateArray().Select(v => v.GetSingle())],
                F(item, "rpm"), (int)F(item, "ads_ms"), F(item, "hip_spread_max"), F(item, "gun_kick"),
                stages.Length > 0 ? stages.Average() : 0, Loc("head"), Loc("r_leg_upper"),
                ClipSize: I(item, "clip_size"),
                DisplayName: S(item, "display_name"),
                FireType: S(item, "fire_type"),
                BurstCount: I(item, "burst_count"),
                PenetrateMult: F(item, "penetrate_mult", 1f) is > 0 and var pm ? pm : 1f,
                ShotCount: Math.Max(1, I(item, "shot_count", 1)),
                AdsSpread: F(item, "ads_spread"),
                MoveSpeedScale: F(item, "move_speed_scale", 1f) is > 0 and var ms ? ms : 1f,
                WeapClass: S(item, "weap_class"),
                HipSpreadMin: F(item, "hip_spread_min"),
                AllowedViewModels: allowedViewModels,
                AdsZoomFov: F(item, "ads_zoom_fov"),
                PenetrateType: I(item, "penetrate_type", -1),
                Attachments: item.TryGetProperty("attachments", out var attList) && attList.ValueKind == JsonValueKind.Array
                    ? attList.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!)
                        .Where(a => !a.StartsWith("cos_", StringComparison.OrdinalIgnoreCase)).Distinct().ToArray()
                    : null,
                MaxAmmo: I(item, "max_ammo"));
        }
        foreach (var item in root.GetProperty("magazines").EnumerateArray())
            stats.magazines.Add((item.GetProperty("name").GetString()!, item.GetProperty("clip").GetInt32()));
        foreach (var item in root.GetProperty("attachment_mods").EnumerateObject())
            stats.mods[item.Name] = item.Value.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetSingle());
        if (root.TryGetProperty("attachment_reticles", out var reticles))
            foreach (var item in reticles.EnumerateObject())
                if (item.Value.GetProperty("preview").GetString() is { Length: > 0 } preview) stats.reticlePreviews[item.Name] = preview;
        if (root.TryGetProperty("blueprints", out var blueprints))
            foreach (var item in blueprints.EnumerateObject())
                if (item.Value.GetProperty("name").GetString() is { Length: > 0 } title)
                    foreach (var part in item.Value.GetProperty("parts").EnumerateArray())
                    {
                        var model = part.GetProperty("model").GetString()!;
                        stats.blueprintNames.TryAdd(model, title);
                        stats.blueprintKeys.TryAdd(model, item.Name);
                    }
        // The dump's English strings ({"#hash_<fnv>": text} or plain keys), for attachment display names.
        var strings = LocalizeFile(Path.GetDirectoryName(file)!);
        if (strings is not null)
        {
            var raw = File.ReadAllText(strings);
            // Not strict JSON (raw control characters in some strings): read it line by line like the dump's tools/loc.py.
            foreach (Match line in LocalizeLine().Matches(raw))
                if (ulong.TryParse(line.Groups[1].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hash))
                    stats.localize[hash] = Regex.Unescape(line.Groups[2].Value).Trim();
            foreach (Match line in PlainLocalizeLine().Matches(raw))
                stats.plainLocalize.TryAdd(line.Groups[1].Value, Regex.Unescape(line.Groups[2].Value).Trim());
        }
        return stats;
    }

    /// <summary>Display name of the blueprint a part model belongs to (vm_jup_jp03_sm_pmike_bar_long_2516 -> its V2516 name), or null.</summary>
    public string? BlueprintName(string model) => blueprintNames.GetValueOrDefault(model);

    /// <summary>Resolves a localized blueprint title from localize.json (e.g. jup_weapon/jup_jp07_sm_uzulup_v101 -> "Sweet Siren").</summary>
    public string? BlueprintTitle(string weaponId, string variantTag)
    {
        var v = variantTag.Trim().ToLowerInvariant();
        if (!v.StartsWith('v')) v = "v" + v;
        var clean = weaponId.Trim().ToLowerInvariant();
        if (clean.EndsWith("_mp", StringComparison.Ordinal)) clean = clean[..^3];
        foreach (var game in CodFolders.GamePrefixes)
        {
            if (Lookup($"{game}_weapon/{clean}_{v}") is { } hit && !IsDevPlaceholder(hit))
                return hit;
        }
        return Lookup($"weapon/{clean}_{v}") is { } bare && !IsDevPlaceholder(bare) ? bare : null;
    }

    /// <summary>Stable blueprint asset key; unlike display names, it distinguishes identically named blueprints.</summary>
    public string? BlueprintKey(string model) => blueprintKeys.GetValueOrDefault(model);

    /// <summary>The MP weapon of a CoD token (sm_pmike -> jup_jp03_sm_pmike_mp, iw7_nv4 -> iw7_m4_mp, iw7_cheytac -> iw7_cheytac_mpr).</summary>
    public Weapon? Find(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        token = token.Trim();
        var byEnd = weapons.Values
            .Where(w => w.Name.EndsWith($"_{token}_mp", StringComparison.OrdinalIgnoreCase))
            .OrderBy(w => w.Name.Length)
            .FirstOrDefault();
        if (byEnd is not null) return byEnd;
        if (weapons.TryGetValue(token, out var exact)) return exact;
        foreach (var suffix in new[] { "_mp", "_mpr", "_mpl" })
            if (weapons.TryGetValue(token + suffix, out var exactSuffix)) return exactSuffix;
        var bare = StripModeSuffix(StripGamePrefix(token));
        foreach (var suffix in new[] { "_mp", "_mpr", "_mpl" })
            if (weapons.TryGetValue($"iw7_{bare}{suffix}", out var iw7Exact)) return iw7Exact;
        return weapons.Values
            .Where(w => w.DisplayName.Equals(token, StringComparison.OrdinalIgnoreCase)
                || w.DisplayName.Equals(bare, StringComparison.OrdinalIgnoreCase)
                || w.Name.Equals($"iw7_{bare}_mp", StringComparison.OrdinalIgnoreCase))
            .OrderBy(w => w.Name.Length)
            .FirstOrDefault();
    }

    private static string StripModeSuffix(string token)
    {
        foreach (var suffix in new[] { "_mp", "_mpr", "_mpl", "_sp", "_cp" })
            if (token.Length > suffix.Length && token.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return token[..^suffix.Length];
        return token;
    }

    private static string StripGamePrefix(string token)
    {
        foreach (var prefix in new[] { "iw7_", "cod13_", "cw_" })
            if (token.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return token[prefix.Length..];
        return token;
    }

    /// <summary>
    /// Modifiers of one of the weapon's own parts. Barrels/stocks/grips use the CoD part name (bar_long) with model-to-attachment
    /// aliases (bar_hvy -> bar_heavy); magazines are matched by capacity.
    /// </summary>
    public IReadOnlyDictionary<string, float> PartMods(Weapon weapon, string token, int? capacity) => Mods(PartAttachment(weapon, token, capacity));

    /// <summary>The CoD attachment key of one of the weapon's own parts (see PartMods).</summary>
    public string PartAttachment(Weapon weapon, string token, int? capacity)
    {
        if (capacity is { } clip && magazines.FirstOrDefault(m => m.Clip == clip && m.Name.StartsWith(weapon.Prefix, StringComparison.OrdinalIgnoreCase)).Name is { } mag)
            return mag;

        var knownAtts = weapon.Attachments is { Length: > 0 } arr
            ? new HashSet<string>(arr, StringComparer.OrdinalIgnoreCase)
            : null;
        var famPrefix = FamilyPrefix(weapon.Name);
        foreach (var alias in ExpandTokenAliases(token))
        {
            var fullKey = weapon.Prefix + alias;
            if ((knownAtts?.Contains(fullKey) == true) || mods.ContainsKey(fullKey))
                return fullKey;
            if (famPrefix.Length > 0)
            {
                var famKey = famPrefix + alias;
                if ((knownAtts?.Contains(famKey) == true) || mods.ContainsKey(famKey))
                    return famKey;
            }
        }
        return weapon.Prefix + token;
    }

    /// <summary>Expands model-name abbreviations to their MW2/MW3 attachment-name equivalents (e.g. bar_hvy -> bar_heavy).</summary>
    public static IReadOnlyList<string> ExpandTokenAliases(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return [];
        var list = new List<string> { token };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { token };
        void Add(string s)
        {
            if (s.Length > 0 && seen.Add(s)) list.Add(s);
        }

        if (token.Contains("_hvy", StringComparison.OrdinalIgnoreCase))
            Add(Regex.Replace(token, "_hvy", "_heavy", RegexOptions.IgnoreCase));
        if (token.Contains("_heavy", StringComparison.OrdinalIgnoreCase))
            Add(Regex.Replace(token, "_heavy", "_hvy", RegexOptions.IgnoreCase));
        if (token.Contains("bar_hvylong", StringComparison.OrdinalIgnoreCase))
            Add(Regex.Replace(token, "bar_hvylong", "bar_heavylong", RegexOptions.IgnoreCase));
        if (token.Contains("_med", StringComparison.OrdinalIgnoreCase))
            Add(Regex.Replace(token, "_med", "_medium", RegexOptions.IgnoreCase));
        if (token.Contains("_lng", StringComparison.OrdinalIgnoreCase))
            Add(Regex.Replace(token, "_lng", "_long", RegexOptions.IgnoreCase));
        if (token.Contains("_sht", StringComparison.OrdinalIgnoreCase))
            Add(Regex.Replace(token, "_sht", "_short", RegexOptions.IgnoreCase));
        if (string.Equals(token, "trig", StringComparison.OrdinalIgnoreCase))
            Add("trigger");
        else if (token.StartsWith("trig_", StringComparison.OrdinalIgnoreCase))
            Add("trigger_" + token[5..]);
        else if (token.StartsWith("trigger_", StringComparison.OrdinalIgnoreCase))
            Add("trig_" + token[8..]);
        if (string.Equals(token, "cyl", StringComparison.OrdinalIgnoreCase))
            Add("cylinder");
        else if (token.StartsWith("cyl_", StringComparison.OrdinalIgnoreCase))
            Add("cylinder_" + token[4..]);
        else if (token.StartsWith("cylinder_", StringComparison.OrdinalIgnoreCase))
            Add("cyl_" + token[9..]);

        foreach (var (compact, expanded) in new[]
        {
            ("barshort", "bar_short"), ("barlong", "bar_long"), ("barhvy", "bar_heavy"), ("barlight", "bar_light"),
        })
        {
            if (token.Contains(compact, StringComparison.OrdinalIgnoreCase))
                Add(Regex.Replace(token, compact, expanded, RegexOptions.IgnoreCase));
            if (token.Contains(expanded, StringComparison.OrdinalIgnoreCase))
                Add(Regex.Replace(token, expanded, compact, RegexOptions.IgnoreCase));
        }

        return list;
    }

    /// <summary>Returns true when a localize value is a raw internal dev placeholder or unlocalized key.</summary>
    public static bool IsDevPlaceholder(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (text.Contains('/', StringComparison.Ordinal)) return true;
        if (!text.Any(char.IsWhiteSpace) && text.Contains('_', StringComparison.Ordinal))
        {
            foreach (var p in DevPrefixes)
                if (text.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static readonly string[] DevPrefixes =
        ["jup_", "iw9_", "iw8_", "iw7_", "t9_", "t10_", "s4_", "attachment_", "weapon_", "vm_"];

    private static string FamilyPrefix(string weaponName)
    {
        var parts = weaponName.Split('_', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 4 && CodFolders.Game(weaponName) is not null
            ? parts[0] + "_" + parts[1] + "_"
            : "";
    }

    private static string ShortCodenamePrefix(string weaponName)
    {
        var parts = weaponName.Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4 || CodFolders.Game(weaponName) is null) return "";
        var last = parts[^1];
        var codename = last is "mp" or "mpr" or "mpl" or "sp" or "cp" ? parts[^2] : last;
        return parts[0] + "_" + codename + "_";
    }

    /// <summary>
    /// English display name of a CoD attachment ("Thorn-90 Barrel"), from localize key JUP_ATTACHMENTS/&lt;NAME&gt; (MW3) or
    /// ATTACHMENTS/&lt;NAME&gt; (MW2019 parts: fourx01 -> "VLK 4.0 Optic"); null when unknown or a raw dev placeholder.
    /// Keys are FNV-1a 64 of the lowercased key with IW's offset basis (dump tools/loc.py), stored with or without the top bit.
    /// </summary>
    public string? Name(string attachment)
    {
        var hit = CodFolders.GamePrefixes.Select(game => Lookup($"{game}_attachments/{attachment}")).FirstOrDefault(n => n is not null)
            ?? Lookup("attachments/" + attachment);
        return hit is not null && !IsDevPlaceholder(hit) ? hit : null;
    }

    /// <summary>
    /// Resolves a weapon part's localized English display name (or description with suffix "_desc") across
    /// exact attachment key, weapon prefix, family prefix (e.g. jup_jp14_bar_heavy), short codename prefix,
    /// and model-to-attachment token aliases.
    /// </summary>
    public string? ResolvePartName(Weapon weapon, string token, int? capacity, string suffix = "")
    {
        if (Name(PartAttachment(weapon, token, capacity) + suffix) is { } direct)
            return direct;

        var famPrefix = FamilyPrefix(weapon.Name);
        var shortPrefix = ShortCodenamePrefix(weapon.Name);
        foreach (var alias in ExpandTokenAliases(token))
        {
            if (Name(weapon.Prefix + alias + suffix) is { } byWeapon) return byWeapon;
            if (famPrefix.Length > 0 && Name(famPrefix + alias + suffix) is { } byFamily) return byFamily;
            if (shortPrefix.Length > 0 && Name(shortPrefix + alias + suffix) is { } byShort) return byShort;
            if (Name(alias + suffix) is { } byBare) return byBare;
        }
        return null;
    }

    /// <summary>Resolves the localized English display name of a weapon (e.g. "TYR"), or null if unavailable.</summary>
    public string? WeaponDisplayName(Weapon weapon)
    {
        if (!string.IsNullOrWhiteSpace(weapon.DisplayName) && !IsDevPlaceholder(weapon.DisplayName))
            return weapon.DisplayName;
        if (weapon.DisplayName.Contains('/', StringComparison.Ordinal) && Lookup(weapon.DisplayName) is { } fromKey && !IsDevPlaceholder(fromKey))
            return fromKey;
        var baseKey = weapon.Prefix.TrimEnd('_');
        if (CodFolders.Game(weapon.Name) is { } game && Lookup($"{game}_weapon/{baseKey}") is { } byGame && !IsDevPlaceholder(byGame))
            return byGame;
        return Lookup($"weapon/{baseKey}") is { } plain && !IsDevPlaceholder(plain) ? plain : null;
    }

    /// <summary>CoD description of the weapon (JUP_WEAPON/JUP_JP03_SM_PMIKE_DESC), or null.</summary>
    public string? Description(Weapon weapon) =>
        (CodFolders.Game(weapon.Name) is { } game ? Lookup($"{game}_weapon/{weapon.Prefix}desc") : null) ?? Lookup($"weapon/{weapon.Prefix}desc");

    // shortcut: magazine-name ammo tokens only; unknown tokens give no caliber, add entries as weapons need them.
    private static readonly Dictionary<string, string> Calibers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["9mm"] = "9x19mm", ["9p"] = "9x19mm", ["45acp"] = ".45 ACP", ["556n"] = "5.56x45mm NATO", ["762n"] = "7.62x51mm NATO",
        ["762s"] = "7.62x39mm", ["762r"] = "7.62x54mmR", ["545"] = "5.45x39mm", ["12g"] = "12 Gauge", ["410g"] = ".410 Bore",
        ["450b"] = ".450 Bushmaster", ["338lmp"] = ".338 Lapua Magnum", ["50b"] = ".50 BMG", ["58"] = "5.8x42mm",
    };

    /// <summary>Caliber from the weapon's magazine names (jup_jp03_sm_pmike_mag_20_9mm -> 9x19mm), or null.</summary>
    public string? Caliber(Weapon weapon) => magazines.Where(m => m.Name.StartsWith(weapon.Prefix, StringComparison.OrdinalIgnoreCase))
        .Select(m => Calibers.GetValueOrDefault(m.Name[(m.Name.LastIndexOf('_') + 1)..])).FirstOrDefault(c => c is not null);

    /// <summary>
    /// Manufacturer from data/weapon/&lt;name&gt;.json ($attachment_manufacturer_gerhardwolf). The dump has no key to its display
    /// string, so it only matches an English string equal to the token ignoring case and punctuation ("Gerhard &amp; Wolff");
    /// null otherwise rather than a guess.
    /// </summary>
    public string? Manufacturer(Weapon weapon)
    {
        var file = Path.Combine(folder, "data", "weapon", weapon.Name + ".json");
        if (!File.Exists(file)) file = CodFolders.Find([folder], [weapon.Name], ".json") ?? "";
        if (!File.Exists(file) || ManufacturerRef().Match(File.ReadAllText(file)) is not { Success: true } match) return null;
        var token = match.Groups[1].Value.Replace("_", "", StringComparison.Ordinal);
        static string Plain(string text) => new([.. text.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit)]);
        return localize.Values.Where(v => v.Length < 40 && Plain(v) is var plain && plain.StartsWith(token, StringComparison.Ordinal) && plain.Length - token.Length <= 1)
            .OrderBy(v => v.Length).FirstOrDefault();
    }

    [GeneratedRegex("\\$(?:weapon|attachment)_manufacturer_([a-z0-9_]+)\"")] private static partial Regex ManufacturerRef();

    private string? Lookup(string key)
    {
        if (plainLocalize.TryGetValue(key, out var plain) && plain.Length > 0) return plain;
        var hash = 0x47F5817A5EF961BAUL;
        foreach (var c in Encoding.UTF8.GetBytes(key.ToLowerInvariant())) hash = (hash ^ c) * 0x100000001B3UL;
        return localize.TryGetValue(hash, out var name) || localize.TryGetValue(hash & 0x7FFFFFFFFFFFFFFFUL, out name)
            ? name.Length > 0 ? name : null : null;
    }

    [GeneratedRegex("^\\s*\"([^#\"\\\\][^\"\\\\]*)\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s*,?\\s*$", RegexOptions.Multiline)]
    private static partial Regex PlainLocalizeLine();

    /// <summary>
    /// Menu preview image of a sight's ADS reticle (jup_reflex02 -> jup_ui_reticle_reflex02), or null. Model tokens differ
    /// from attachment names by mount variants (_tall, _pstl, _le) and the MW2022 iw9_ prefix.
    /// </summary>
    public string? ReticlePreview(string token)
    {
        var bare = MountVariant().Replace(token, "");
        var plain = CodFolders.WithoutGame(bare);
        foreach (var name in new[] { token, bare, bare + "_tall" }.Concat(CodFolders.GamePrefixes.SelectMany(g => new[] { $"{g}_{token}", $"{g}_{plain}" })))
            if (reticlePreviews.TryGetValue(name, out var preview)) return preview;
        return null;
    }

    private static Dictionary<string, string> LoadAttachmentViewModels(string folder)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(folder, "iw7_attachments.json");
        if (!File.Exists(path)) return map;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var arr = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement
                : doc.RootElement.TryGetProperty("attachments", out var nested) && nested.ValueKind == JsonValueKind.Array ? nested
                : default;
            if (arr.ValueKind != JsonValueKind.Array) return map;
            foreach (var item in arr.EnumerateArray())
            {
                if (!item.TryGetProperty("name", out var nEl) || nEl.ValueKind != JsonValueKind.String) continue;
                if (!item.TryGetProperty("view_model", out var vmEl) || vmEl.ValueKind != JsonValueKind.String) continue;
                var name = nEl.GetString() ?? "";
                var vm = vmEl.GetString() ?? "";
                if (name.Length > 0 && vm.Length > 0) map[name] = vm;
            }
        }
        catch (JsonException) { }
        return map;
    }

    private static string? StatsFile(string folder) =>
        File.Exists(Path.Combine(folder, "cod20_weapons.json")) ? Path.Combine(folder, "cod20_weapons.json")
            : Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault(HasWeapons);

    private static bool HasWeapons(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            using var json = JsonDocument.Parse(stream);
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("weapons", out var w) && w.ValueKind == JsonValueKind.Array;
        }
        catch (JsonException) { return false; }
    }

    /// <summary>localize.json beside the stats file, in its dump/ folder, or anywhere below it.</summary>
    private static string? LocalizeFile(string folder) =>
        new[] { Path.Combine(folder, "localize.json"), Path.Combine(folder, "dump", "localize.json") }.FirstOrDefault(File.Exists)
            ?? CodFolders.Find([folder], ["localize"], ".json");

    [GeneratedRegex("_(le_tall|le|pstl|tall)$")] private static partial Regex MountVariant();

    /// <summary>Modifiers of a shared CoD attachment (jup_grip_vert_01); empty when CoD changes nothing.</summary>
    public IReadOnlyDictionary<string, float> Mods(string attachment) =>
        TryResolveMods(attachment, out var values) ? values : new Dictionary<string, float>();

    /// <summary>Whether CoD lists the attachment at all (a shared part without an entry keeps its hand-written stats).</summary>
    public bool Knows(string attachment) => TryResolveMods(attachment, out _);

    private bool TryResolveMods(string attachment, out Dictionary<string, float> values)
    {
        if (mods.TryGetValue(attachment, out values!)) return true;
        var norm = NormalizeIw7Attachment(attachment);
        if (norm.Length > 0 && mods.TryGetValue(norm, out values!)) return true;
        if (norm.Length > 0 && mods.TryGetValue(norm + "_camo", out values!)) return true;
        values = null!;
        return false;
    }

    private static string NormalizeIw7Attachment(string token)
    {
        var t = token.ToLowerInvariant();
        if (t.StartsWith("att_cod_", StringComparison.Ordinal)) t = t["att_cod_".Length..];
        if (t.EndsWith("_camo", StringComparison.Ordinal)) t = t[..^"_camo".Length];
        if (t.EndsWith("_base", StringComparison.Ordinal)) t = t[..^"_base".Length];
        if (t.EndsWith("_4", StringComparison.Ordinal)) t = t[..^"_4".Length];
        if (t.Contains("foregrip", StringComparison.Ordinal)) return "grip";
        if (t.Contains("silencer", StringComparison.Ordinal) || t.Contains("suppressor", StringComparison.Ordinal)) return "silencer";
        if (t.Contains("acog", StringComparison.Ordinal)) return "acog";
        if (t.Contains("elo", StringComparison.Ordinal)) return "elo";
        if (t.Contains("reflex", StringComparison.Ordinal)) return "reflex";
        return t;
    }

    /// <summary>
    /// MW Base ATTACHMENT:Stats lines for CoD modifier scales. Speeds are Fps (MW Base time = Length*30/Fps): ADS speed
    /// multiplies, sprint-to-fire is a time scale and divides. Move/sprint speed and bullet velocity have no MW Base stat.
    /// </summary>
    public static IEnumerable<string> StatLines(IReadOnlyDictionary<string, float> scales)
    {
        string N(float value) => value.ToString("0.####", CultureInfo.InvariantCulture);
        if (scales.TryGetValue("ads_speed_scale", out var ads))
        {
            yield return $"weapon.Animations.Ads_In.Fps = weapon.Animations.Ads_In.Fps * {N(ads)}";
            yield return $"weapon.Animations.Ads_Out.Fps = weapon.Animations.Ads_Out.Fps * {N(ads)}";
        }
        if (scales.TryGetValue("sprint_to_fire_scale", out var stf))
            yield return $"weapon.Animations.Sprint_Out.Fps = weapon.Animations.Sprint_Out.Fps / {N(stf)}";
        foreach (var (key, field) in new[] { ("recoil_vertical_scale", "Vertical"), ("recoil_horizontal_scale", "Horizontal") })
            if (scales.TryGetValue(key, out var recoil))
                for (var index = 1; index <= 2; index++)
                    yield return $"weapon.Recoil.{field}[{index}] = weapon.Recoil.{field}[{index}] * {N(recoil)}";
        if (scales.TryGetValue("gun_kick_scale", out var kick)) yield return $"weapon.Recoil.Shake = weapon.Recoil.Shake * {N(kick)}";
        if (scales.TryGetValue("hip_spread_max_scale", out var hip)) yield return $"weapon.Cone.Hip = weapon.Cone.Hip * {N(hip)}";
        if (scales.TryGetValue("range_scale", out var range))
        {
            yield return $"weapon.Bullet.DropOffStartRange = weapon.Bullet.DropOffStartRange * {N(range)}";
            yield return $"weapon.Bullet.EffectiveRange = weapon.Bullet.EffectiveRange * {N(range)}";
        }
        if (scales.TryGetValue("fire_time_scale", out var fireTime) && fireTime > 0.1f)
            yield return $"weapon.Primary.RPM = weapon.Primary.RPM / {N(fireTime)}";
    }

    /// <summary>MW Base base stats of a weapon (shared.lua values), see the reference-gun note for spread and recoil.</summary>
    public static (int Near, int Far, float DropOff, float Effective, float Rpm, float Hip, float VerticalMin, float VerticalMax,
        float Shake, float Headshot, float Limb) Base(Weapon weapon)
    {
        var bands = weapon.Damage.Where(d => d > 0).ToArray();
        var ends = weapon.RangeM.Where(r => r > 0).ToArray();
        var dropOff = ends.Length > 0 ? ends[0] : 0;
        // MW Base lerps over EffectiveRange after DropOffStartRange and divides by it: keep at least 1 m.
        var effective = Math.Max(1, ends.Length > 0 ? ends[^1] - dropOff : 1);
        var vertical = weapon.RecoilVertical * VerticalPerCod;
        // MW Base: head = dmg * 0.5 * (HeadshotMultiplier * 2), legs = dmg * 4 * 0.75 * LimbMultiplier; then GMod's default
        // Scale*Damage doubles the head and quarters limbs. So in game head = 2 * HeadshotMultiplier, legs = 0.75 * LimbMultiplier.
        return (bands.Length > 0 ? bands[0] : 0, bands.Length > 0 ? bands[^1] : 0, dropOff, effective, weapon.Rpm,
            weapon.HipSpreadMax * HipPerCod, vertical, vertical * 1.5f, weapon.GunKick * ShakePerKick,
            weapon.Head / 2, weapon.Leg / 0.75f);
    }
}
