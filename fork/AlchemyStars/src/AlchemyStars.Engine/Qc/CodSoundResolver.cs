using System.Text;
using System.Text.RegularExpressions;

namespace AlchemyStars.Engine;

/// <summary>Gun-butt melee sounds registered for the weapon (sound.Add names); null members fall back to MW Base's MW_Melee.*.</summary>
public sealed record CodMeleeSet(string? Swing, string? Flesh, string? World);

/// <summary>Sounds the QC events need: alias -> Gmod sound paths (sound/ relative) and lines describing what is missing.</summary>
public sealed record CodSoundSet(IReadOnlyDictionary<string, string[]> Aliases, IReadOnlyList<string> Missing, string? SoundScript);

/// <summary>
/// Resolves CoD foley aliases from animation notetracks (wfoly_plr_sm_pmike_reload_01) to exported sound files.
/// Saluki writes alias tables to sndbanks/csv (name,secondary,file) next to sounds/; each alias row is one random variant.
/// Used files are copied to &lt;output&gt;/sound/weapons/&lt;weapon&gt;/ (resampled to 44.1 kHz: Source rejects 48 kHz wav)
/// and registered with sound.Add, so QC 5004 events and ARC9 EventTables play them by alias name.
/// </summary>
public static partial class CodSoundResolver
{
    private static readonly int[] SourceRates = [11025, 22050, 44100];

    /// <summary>Foley aliases fired by 5004 events in the given QC sequence bodies.</summary>
    public static IReadOnlyList<string> Aliases(IEnumerable<string> bodies) =>
        bodies.SelectMany(body => SoundEvent().Matches(body).Select(match => match.Groups[1].Value))
            .Where(name => !name.StartsWith("Viewmodel.", StringComparison.OrdinalIgnoreCase)
                && !name.StartsWith("MW_Melee.", StringComparison.OrdinalIgnoreCase)
                && !name.StartsWith("COD_Melee.", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();

    /// <param name="script">Sound script the sound.Add (or CW 2.5 addReloadSound) calls are appended to (shared with <see cref="CodFireSound"/>).</param>
    public static CodSoundSet Resolve(IReadOnlyList<string> aliases, string soundDirectory, string output, string weaponName, string script, bool cw25 = false)
    {
        var table = AliasTable(soundDirectory);
        var missing = new List<string>();
        if (table.Count == 0) missing.Add("(no sndbanks/csv alias table found next to the sounds folder)");
        var resolved = new SortedDictionary<string, string[]>(StringComparer.Ordinal);
        var levels = new Dictionary<string, int>();
        var target = Path.Combine(output, "sound", "weapons", weaponName);
        foreach (var alias in aliases)
        {
            var paths = new List<string>();
            if (table.TryGetValue(alias, out var files))
            {
                foreach (var file in files)
                {
                    var source = Find(soundDirectory, file);
                    if (source is null) { missing.Add($"{alias}  → {file}"); continue; }
                    var name = Path.GetFileName(file).Split('.')[0] + Path.GetExtension(source).ToLowerInvariant();
                    Directory.CreateDirectory(target);
                    Copy(source, Path.Combine(target, name));
                    paths.Add($"weapons/{weaponName}/{name}");
                    if (Level().Match(file) is { Success: true } level) levels[alias] = int.Parse(level.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            else if (FindDirect(soundDirectory, alias) is { Length: > 0 } directFiles)
            {
                foreach (var source in directFiles)
                {
                    var name = Path.GetFileNameWithoutExtension(source).Split('.')[0] + Path.GetExtension(source).ToLowerInvariant();
                    Directory.CreateDirectory(target);
                    Copy(source, Path.Combine(target, name));
                    paths.Add($"weapons/{weaponName}/{name}");
                }
            }
            else
            {
                missing.Add($"{alias}  (not in alias table)");
                continue;
            }
            if (paths.Count > 0) resolved[alias] = [.. paths];
        }
        if (resolved.Count == 0) return new(resolved, missing, null);
        var lua = new StringBuilder(cw25
            ? "\n-- Foley: CoD aliases played by SWEP.Sounds\n"
            : "\n-- Foley: CoD aliases the viewmodel's QC events / ARC9 EventTable play\n");
        foreach (var (alias, paths) in resolved)
        {
            if (cw25)
            {
                var soundExpr = paths.Length == 1
                    ? $"\"{paths[0]}\""
                    : "{\n" + string.Join(",\n", paths.Select(path => $"    \"{path}\"")) + "\n}";
                lua.AppendLine($"CustomizableWeaponry:addReloadSound(\"{alias}\", {soundExpr})");
                continue;
            }
            lua.AppendLine().AppendLine("sound.Add({");
            lua.AppendLine($"    name = \"{alias}\",");
            lua.AppendLine("    channel = CHAN_AUTO,");
            lua.AppendLine("    volume = 1,");
            lua.AppendLine($"    level = {levels.GetValueOrDefault(alias, 75)},");
            lua.AppendLine("    pitch = 100,");
            lua.AppendLine("    sound = {");
            lua.AppendLine(string.Join(",\n", paths.Select(path => $"        \"{path}\"")));
            lua.AppendLine("    }").AppendLine("})");
        }
        LuaFile.Append(script, lua.ToString());
        return new(resolved, missing, script);
    }

    /// <summary>
    /// CoD's gun-butt melee set from saluki's iw9/wpn/melee export (CoD melee clips carry no sound notetracks, and the
    /// weapon's own sndbank has none), shared by every generated weapon the way MW Base ships viper/shared/melee + MW_Melee.*:
    /// sound/cod/shared/melee/*.wav and COD_Melee.{Swing,Flesh,World}_{Small,Medium,Large} in mw_sounds_cod_melee.lua
    /// (same files and script from every weapon, so one copy once installed together). Swing = attack/plr, body hit =
    /// character/plr steel, wall hit = world/plr steel on cement. Returns this weapon's size: pistols Small, the rest Large.
    /// </summary>
    public static CodMeleeSet? Melee(string soundDirectory, string output, string codToken, bool arc9 = false)
    {
        // <game>/wpn/melee under the sounds folder (saluki), or the picked folder already being that melee folder.
        var folder = CodFolders.GamePrefixes.Select(game => Path.Combine(soundDirectory, game, "wpn", "melee"))
            .Prepend(soundDirectory).FirstOrDefault(dir => Directory.Exists(Path.Combine(dir, "attack")));
        if (folder is null) return null;
        var target = Path.Combine(output, "sound", "cod", "shared", "melee");
        var lua = new StringBuilder("-- Generated by Alchemy Stars: CoD gun-butt melee sounds shared by every generated weapon\n");
        string? Register(string alias, string sub, params string[] stems)
        {
            var dir = Path.Combine(folder, sub, "plr");
            var files = Directory.Exists(dir) ? stems.Select(stem => Directory.GetFiles(dir, stem + "_*.wav").Order(StringComparer.Ordinal).ToArray())
                .FirstOrDefault(found => found.Length > 0) : null;
            if (files is null) return null;
            Directory.CreateDirectory(target);
            var paths = files.Select(file =>
            {
                var name = Path.GetFileName(file).Split('.')[0] + ".wav";
                Copy(file, Path.Combine(target, name));
                return $"cod/shared/melee/{name}";
            }).ToArray();
            lua.AppendLine().AppendLine("sound.Add({").AppendLine($"    name = \"{alias}\",").AppendLine("    channel = CHAN_AUTO,")
                .AppendLine("    volume = 1,").AppendLine($"    level = {(Level().Match(Path.GetFileName(files[0])) is { Success: true } level ? level.Groups[1].Value : "75")},")
                .AppendLine("    pitch = 100,").AppendLine("    sound = {").AppendLine(string.Join(",\n", paths.Select(path => $"        \"{path}\""))).AppendLine("    }").AppendLine("})");
            return alias;
        }
        var sets = new Dictionary<string, CodMeleeSet>();
        foreach (var (size, name) in new[] { ("sml", "Small"), ("med", "Medium"), ("lrg", "Large") })
            sets[size] = new(Register($"COD_Melee.Swing_{name}", "attack", $"iw9_melee_attack_gun_{size}_plr", $"melee_attack_gun_{size}_plr"),
                Register($"COD_Melee.Flesh_{name}", "character", $"melee_character_gun_{size}_steel_plr", $"melee_character_gun_{size}_polymer_plr"),
                Register($"COD_Melee.World_{name}", "world", $"melee_world_gun_{size}_steel_cement_plr", $"melee_world_gun_{size}_polymer_cement_plr"));
        if (sets.Values.All(set => set is { Swing: null, Flesh: null, World: null })) return null;
        // ARC9 autoloads lua/arc9/shared, MW Base its sounds module folder.
        var script = arc9 ? Path.Combine(output, "lua", "arc9", "shared", "sh_arc9_cod_melee.lua")
            : Path.Combine(output, "lua", "weapons", "mg_base", "modules", "sounds", "mw_sounds_cod_melee.lua");
        Directory.CreateDirectory(Path.GetDirectoryName(script)!);
        LuaFile.Write(script, lua.ToString());
        // shortcut: Large for every long gun, Small for pistols; CoD's per-weapon choice is not in the dump.
        return sets[codToken.StartsWith("pi_", StringComparison.Ordinal) ? "sml" : "lrg"];
    }

    /// <summary>alias -> files (no extension, relative to sounds/) from every name,secondary,file CSV beside or inside the sounds folder.</summary>
    private static Dictionary<string, List<string>> AliasTable(string soundDirectory)
    {
        var table = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var roots = CodFolders.WithNeighbours(soundDirectory, "sndbanks");
        foreach (var csv in roots.SelectMany(root => Directory.EnumerateFiles(root, "*.csv", SearchOption.AllDirectories)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            using var reader = new StreamReader(csv);
            if (reader.ReadLine()?.Trim() != "name,secondary,file") continue;
            while (reader.ReadLine() is { } line)
            {
                var cells = line.Split(',');
                if (cells.Length < 3 || cells[2].Length == 0) continue;
                if (!table.TryGetValue(cells[0], out var files)) table[cells[0]] = files = [];
                if (!files.Contains(cells[2], StringComparer.OrdinalIgnoreCase)) files.Add(cells[2]);
            }
        }
        return table;
    }

    private static string? Find(string soundDirectory, string file)
    {
        var stem = Path.Combine(soundDirectory, file.Replace('\\', Path.DirectorySeparatorChar));
        return new[] { ".wav", ".ogg", ".mp3" }.Select(extension => stem + extension).FirstOrDefault(File.Exists);
    }

    private static string[] FindDirect(string soundDirectory, string alias)
    {
        if (!Directory.Exists(soundDirectory)) return [];
        foreach (var ext in new[] { ".wav", ".ogg", ".mp3" })
        {
            if (CodFolders.Find([soundDirectory], [alias], ext) is { } exact)
                return [exact];
        }

        var allWavs = Directory.GetFiles(soundDirectory, "*.wav", SearchOption.AllDirectories);
        if (allWavs.Length == 0) return [];

        var directHits = allWavs.Where(p =>
            {
                var s = Path.GetFileNameWithoutExtension(p);
                return s.Equals(alias, StringComparison.OrdinalIgnoreCase)
                    || s.StartsWith(alias + "_v", StringComparison.OrdinalIgnoreCase)
                    || s.StartsWith(alias + "_0", StringComparison.OrdinalIgnoreCase);
            })
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (directHits.Length > 0) return directHits;

        // RPR Evo (iw7_ripper_mp) shorthand Cast notetracks wp_e_<group><step> -> wpfoly_evo_<action>_v1.wav.
        if (alias.StartsWith("wp_e_", StringComparison.OrdinalIgnoreCase))
        {
            var evoAction = alias[5..].ToLowerInvariant() switch
            {
                "b1" => "empty_end",
                "b2" => "empty_clipout",
                "b3" => "empty_chamber",
                "b4" => "empty_clipin",
                "b5" => "empty_lift",
                "c1" => "empty_fast_end",
                "c2" => "empty_fast_clipout",
                "c3" => "empty_fast_chamber",
                "c4" => "empty_fast_clipin",
                "c5" => "empty_fast_lift",
                "d1" => "fast_clipout",
                "d2" => "fast_clipin",
                "d3" => "fast_end",
                "d4" => "fast_lift",
                "e1" => "first_pullout",
                "f1" => "reload_clipin",
                "f2" => "reload_clipout",
                "f3" => "reload_end",
                "f4" => "reload_lift",
                _ => ""
            };
            if (evoAction.Length > 0)
            {
                foreach (var pfx in new[] { "wpfoly_evo_", "vestgear_evo_" })
                {
                    var evoHits = allWavs.Where(p => Path.GetFileNameWithoutExtension(p).StartsWith(pfx + evoAction, StringComparison.OrdinalIgnoreCase))
                        .Order(StringComparer.OrdinalIgnoreCase).ToArray();
                    if (evoHits.Length > 0) return evoHits;
                }
            }
        }

        // General IW7 foley notetracks: weap_<w>_<action>[_plr[_fast]] or ps_-stripped <w>_<action>.
        var body = alias;
        if (body.StartsWith("weap_", StringComparison.OrdinalIgnoreCase)) body = body[5..];
        if (body.EndsWith("_plr_fast", StringComparison.OrdinalIgnoreCase)) body = body[..^9] + "_fast";
        else if (body.EndsWith("_plr", StringComparison.OrdinalIgnoreCase)) body = body[..^4];
        body = body.Replace("_lg_", "_", StringComparison.OrdinalIgnoreCase);

        if (body.Equals("raise_lmg", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var pfx in new[] { "wpfoly_", "vestgear_" })
            {
                var lmgHits = allWavs.Where(p =>
                    {
                        var n = Path.GetFileNameWithoutExtension(p);
                        return n.StartsWith(pfx, StringComparison.OrdinalIgnoreCase)
                            && (n.Contains("_first_raise", StringComparison.OrdinalIgnoreCase)
                                || n.Contains("_reload_lift", StringComparison.OrdinalIgnoreCase)
                                || n.Contains("_empty_lift", StringComparison.OrdinalIgnoreCase));
                    })
                    .Order(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
                if (lmgHits.Length > 0) return lmgHits;
            }
        }

        var sep = body.IndexOf('_');
        if (sep > 0)
        {
            var weapon = body[..sep];
            var action = body[(sep + 1)..];
            if (action.EndsWith("_l", StringComparison.OrdinalIgnoreCase) || action.EndsWith("_r", StringComparison.OrdinalIgnoreCase))
                action = action[..^2];

            var weaponCandidates = new List<string> { weapon };
            if (weapon.Equals("mag", StringComparison.OrdinalIgnoreCase)) weaponCandidates.Add("magnum");
            else if (weapon.Equals("kbcrb", StringComparison.OrdinalIgnoreCase)) { weaponCandidates.Add("kcrb"); weaponCandidates.Add("crb"); }
            else if (weapon.Equals("spas12", StringComparison.OrdinalIgnoreCase)) weaponCandidates.Add("spas");
            foreach (var wav in allWavs)
            {
                var fn = Path.GetFileNameWithoutExtension(wav);
                string? rest = fn.StartsWith("wpfoly_", StringComparison.OrdinalIgnoreCase) ? fn[7..]
                    : fn.StartsWith("vestgear_", StringComparison.OrdinalIgnoreCase) ? fn[9..] : null;
                if (rest is null) continue;
                var idx = rest.IndexOf('_');
                if (idx <= 0) continue;
                var stem = rest[..idx];
                if (!stem.Equals("acog", StringComparison.OrdinalIgnoreCase)
                    && !weaponCandidates.Contains(stem, StringComparer.OrdinalIgnoreCase))
                    weaponCandidates.Add(stem);
            }

            var actionList = new List<string>();
            void AddAct(string a)
            {
                if (string.IsNullOrWhiteSpace(a)) return;
                if (!actionList.Contains(a, StringComparer.OrdinalIgnoreCase)) actionList.Add(a);
                if (!a.StartsWith("reload_", StringComparison.OrdinalIgnoreCase))
                {
                    var r = "reload_" + a;
                    if (!actionList.Contains(r, StringComparer.OrdinalIgnoreCase)) actionList.Add(r);
                }
                else
                {
                    var bare = a[7..];
                    if (bare.Length > 0 && !actionList.Contains(bare, StringComparer.OrdinalIgnoreCase)) actionList.Add(bare);
                }
            }

            AddAct(action);
            if (action.Contains("ak_", StringComparison.OrdinalIgnoreCase))
                AddAct(action.Replace("ak_", "akimbo_", StringComparison.OrdinalIgnoreCase));
            if (action.EndsWith("_ak", StringComparison.OrdinalIgnoreCase))
            {
                AddAct("ak_" + action[..^3]);
                AddAct("akimbo_" + action[..^3]);
            }
            if (action.EndsWith("_reg", StringComparison.OrdinalIgnoreCase))
            {
                var core = action[..^4];
                if (core.StartsWith("reload_", StringComparison.OrdinalIgnoreCase)) core = core[7..];
                AddAct("reg_" + core);
                AddAct("reload_reg_" + core);
            }
            if (action.Contains("first_raise", StringComparison.OrdinalIgnoreCase))
            {
                AddAct(action.Replace("first_raise", "firstraise", StringComparison.OrdinalIgnoreCase));
                AddAct(action.Replace("first_raise", "first_riase", StringComparison.OrdinalIgnoreCase));
                AddAct("first_pullout");
            }
            if (action.Equals("rechamber", StringComparison.OrdinalIgnoreCase))
            {
                AddAct("reload_rechamber");
                AddAct("chamber_empty_fast");
                AddAct("chamber_empty");
                AddAct("chamber");
            }
            if (action.Length > 3 && action[^3] == '_' && char.IsDigit(action[^2]) && char.IsDigit(action[^1]))
                AddAct(action[..^3]);

            foreach (var w in weaponCandidates)
            {
                foreach (var prefix in new[] { $"wpfoly_{w}_", $"vestgear_{w}_" })
                {
                    foreach (var act in actionList)
                    {
                        var hits = allWavs.Where(p => Path.GetFileNameWithoutExtension(p).StartsWith(prefix + act, StringComparison.OrdinalIgnoreCase))
                            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
                        if (hits.Length > 0) return hits;
                    }
                }
            }
        }
        return [];
    }

    /// <summary>Copies a sound; 16-bit PCM wav at a rate Source cannot play is linearly resampled to 44.1 kHz.</summary>
    private static void Copy(string source, string destination)
    {
        var bytes = File.ReadAllBytes(source);
        if (!source.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || Resample(bytes) is not { } wav) { File.WriteAllBytes(destination, bytes); return; }
        File.WriteAllBytes(destination, wav);
    }

    /// <summary>Returns a 44.1 kHz copy of a 16-bit PCM wav, or null when the file is already playable or not plain PCM16.</summary>
    public static byte[]? Resample(byte[] wav)
    {
        if (wav.Length < 12 || Encoding.ASCII.GetString(wav, 0, 4) != "RIFF" || Encoding.ASCII.GetString(wav, 8, 4) != "WAVE") return null;
        int channels = 0, rate = 0, bits = 0, format = 0, dataOffset = -1, dataLength = 0;
        for (var offset = 12; offset + 8 <= wav.Length;)
        {
            var id = Encoding.ASCII.GetString(wav, offset, 4);
            var size = BitConverter.ToInt32(wav, offset + 4);
            if (id == "fmt ")
            {
                format = BitConverter.ToUInt16(wav, offset + 8); channels = BitConverter.ToUInt16(wav, offset + 10);
                rate = BitConverter.ToInt32(wav, offset + 12); bits = BitConverter.ToUInt16(wav, offset + 22);
            }
            else if (id == "data") { dataOffset = offset + 8; dataLength = Math.Min(size, wav.Length - dataOffset); }
            offset += 8 + size + (size & 1);
        }
        if (format != 1 || bits != 16 || channels == 0 || dataOffset < 0 || SourceRates.Contains(rate)) return null;
        var frames = dataLength / (2 * channels);
        var outFrames = (int)((long)frames * 44100 / rate);
        var samples = new short[outFrames * channels];
        for (var i = 0; i < outFrames; i++)
        {
            var position = i * (double)rate / 44100;
            var a = Math.Min((int)position, frames - 1);
            var b = Math.Min(a + 1, frames - 1);
            var t = position - a;
            for (var c = 0; c < channels; c++)
            {
                var sa = BitConverter.ToInt16(wav, dataOffset + (a * channels + c) * 2);
                var sb = BitConverter.ToInt16(wav, dataOffset + (b * channels + c) * 2);
                samples[i * channels + c] = (short)Math.Round(sa + (sb - sa) * t);
            }
        }
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write("RIFF"u8); writer.Write(36 + samples.Length * 2); writer.Write("WAVEfmt "u8);
            writer.Write(16); writer.Write((short)1); writer.Write((short)channels); writer.Write(44100);
            writer.Write(44100 * channels * 2); writer.Write((short)(channels * 2)); writer.Write((short)16);
            writer.Write("data"u8); writer.Write(samples.Length * 2);
            foreach (var sample in samples) writer.Write(sample);
        }
        return stream.ToArray();
    }

    [GeneratedRegex("event 5004 \\d+ \"([^\"]+)\"")] private static partial Regex SoundEvent();
    [GeneratedRegex("\\.[a-z]{3}\\.(\\d+)\\.\\d+\\.", RegexOptions.IgnoreCase)] private static partial Regex Level();
}
