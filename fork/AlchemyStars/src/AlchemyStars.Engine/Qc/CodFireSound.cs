using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AlchemyStars.Engine;

/// <summary>Mixed player fire sounds: alias -> sound/ relative wav paths, plus what could not be built.</summary>
/// <param name="Tail">Outdoor report tail (fire_plr_atmo_ext), a separate layer so ARC9 can fade it out indoors.</param>
public sealed record CodFireSet(string? Fire, string? FireAds, string? Suppressed, string? SuppressedAds, string? Tail, IReadOnlyList<string> Log);

/// <summary>
/// CoD fires a shot as a chain of aliases (wpn_&lt;w&gt;_fire_plr_transient -> _shot -> _mech -> _lfe; _mech_ads while aimed;
/// sup_plr_shot when suppressed). Source plays one wav per shot, so each variant is pre-mixed here, the way
/// GunMix (github.com/ez4cywa/gunmix, MIT) bakes its single-shot export: layers balanced by their first-250 ms RMS
/// relative to the shot (mech -10 dB, transient -10 dB), then the whole mix peak-normalised.
/// _lfe is left out: it is the subwoofer send (pure &lt;150 Hz), and summed into the main mix it only adds boom.
/// The layer gains are a mixing suggestion, not CoD's runtime values (the alias tables carry no gain data).
/// </summary>
public static partial class CodFireSound
{
    private const int Rate = 48000;
    private const double MechRelDb = -10, TransientRelDb = -10, TailRelDb = -10, PeakDbfs = -1;

    /// <param name="codToken">CoD weapon token (sm_pmike), from <see cref="Token"/>.</param>
    /// <param name="script">Sound script the sound.Add (or CW 2.5 addFireSound) calls are appended to (shared with <see cref="CodSoundResolver"/>).</param>
    public static CodFireSet Build(string soundDirectory, string output, string weaponName, string codToken, string script, bool tail = true, bool cw25 = false)
    {
        var log = new List<string>();
        // The alias tables (sndbanks/csv) list exact files; scanning the whole sounds tree would be slow and ambiguous.
        var entries = BankFiles(soundDirectory, codToken);
        var files = entries.Select(e => e.File).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var shots = Layer(files, "fire_plr_shot");
        var mech = Layer(files, "fire_plr_mech");
        var mechAds = Layer(files, "fire_plr_mech_ads");
        var transient = Layer(files, "fire_plr_transient");
        var suppressed = Layer(files, "sup_plr_shot");
        var tails = tail ? Layer(files, "fire_plr_atmo_ext") : [];
        if (shots.Length == 0)
        {
            shots = Mw6Layer(entries, "fire_plr_shot", codToken);
            mech = mech.Length > 0 ? mech : Mw6Layer(entries, "fire_plr_mech", codToken);
            mechAds = mechAds.Length > 0 ? mechAds : Mw6Layer(entries, "fire_plr_mech_ads", codToken);
            transient = transient.Length > 0 ? transient : Mw6Layer(entries, "fire_plr_transient", codToken);
            suppressed = suppressed.Length > 0 ? suppressed : Mw6Layer(entries, "sup_plr_shot", codToken);
            tails = tail && tails.Length == 0 ? Mw6Layer(entries, "fire_plr_atmo_ext", codToken) : tails;
        }
        if (shots.Length == 0 && Directory.Exists(soundDirectory))
            (shots, mech, transient, suppressed) = DirectIw7Layers(soundDirectory, codToken, weaponName);
        if (shots.Length == 0) return new(null, null, null, null, null, [$"no wpn_{codToken}_fire_plr_shot in the sndbanks/csv alias tables: fire sound stays Weapon_SMG1.Single"]);
        log.Add($"fire layers: shot {shots.Length}, mech {mech.Length}, mech_ads {mechAds.Length}, transient {transient.Length}, sup_shot {suppressed.Length}, atmo_ext {tails.Length}");

        var isMiniLmg = weaponName.Contains("minilmg", StringComparison.OrdinalIgnoreCase)
            || codToken.Contains("minilmg", StringComparison.OrdinalIgnoreCase);
        var lfePath = isMiniLmg && Directory.Exists(soundDirectory)
            ? Directory.EnumerateFiles(soundDirectory, "jackal_minigun_fire_lfe.wav", SearchOption.AllDirectories).FirstOrDefault()
            : null;
        var mechRelDb = isMiniLmg ? -4.0 : MechRelDb;
        var transientRelDb = isMiniLmg ? -2.5 : TransientRelDb;

        var target = Path.Combine(output, "sound", "weapons", weaponName);
        Directory.CreateDirectory(target);
        double fireRms = 0;
        string? Write(string name, string[] main, string[] mechanism, string[] head, string? extraLfe = null)
        {
            if (main.Length == 0) return null;
            var paths = new List<string>();
            for (var index = 0; index < main.Length; index++)
            {
                // Variant i takes mech i (CoD rolls each alias independently; pairing keeps every file used).
                var layers = new List<(string File, double RelDb, int MaxMs, int FadeStartMs)> { (main[index], 0, 0, 0) };
                if (mechanism.Length > 0) layers.Add((mechanism[index % mechanism.Length], mechRelDb, 0, 0));
                if (head.Length > 0) layers.Add((head[index % head.Length], transientRelDb, 0, 0));
                if (extraLfe is not null) layers.Add((extraLfe, -5.5, 220, 25));
                var file = $"{name}_{index + 1:00}.wav";
                var (mix, mixRate) = Mix(layers, softClipPunch: isMiniLmg && extraLfe is not null);
                if (fireRms == 0) fireRms = EarlyRms(mix, mixRate);
                File.WriteAllBytes(Path.Combine(target, file), Wav(mixRate == 44100 ? mix : Resample(mix, mixRate)));
                paths.Add($"weapons/{weaponName}/{file}");
            }
            return paths.Count == 0 ? null : $"{weaponName}.{name}";
        }
        var set = new CodFireSet(
            Write("fire", shots, mech, transient, lfePath),
            Write("fire_ads", shots, mechAds.Length > 0 ? mechAds : mech, transient, lfePath),
            // The transient is the unsuppressed muzzle crack, so the suppressed shots skip it.
            Write("fire_sup", suppressed, mech, []),
            Write("fire_sup_ads", suppressed, mechAds.Length > 0 ? mechAds : mech, []),
            WriteTail(target, weaponName, tails, fireRms * Math.Pow(10, TailRelDb / 20)),
            log);
        if (set.Suppressed is null) log.Add("no wpn_*_sup_plr_shot_NN.wav: suppressed barrels keep the normal fire sound");
        WriteScript(script, weaponName, set, target, cw25, isMiniLmg);
        return set;
    }

    /// <summary>CoD weapon token in a part name: vm_jup_jp03_sm_pmike_rec_000 -> sm_pmike (class prefix + codename), or iw7_m4 for IW7.</summary>
    public static string? Token(string partName)
    {
        var stem = Path.GetFileNameWithoutExtension(partName);
        if (WeaponToken().Match(stem) is { Success: true } match)
            return match.Groups[1].Value.ToLowerInvariant();
        if (Iw7WeaponToken().Match(stem) is { Success: true } iw7)
            return (iw7.Groups[1].Success ? iw7.Groups[1].Value : iw7.Groups[2].Value).ToLowerInvariant();
        return null;
    }

    /// <summary>Existing wav files + CSV alias names the token's alias tables reference (weapon_jup_sm_pmike_plr.all.csv, ..._plr_sup.all.csv).</summary>
    private static (string Alias, string File)[] BankFiles(string soundDirectory, string token)
    {
        var stem = $"wpn_{token}_";
        // Same CSV roots as CodSoundResolver: the sounds folder itself, its sndbanks child, or its sndbanks sibling.
        return CodFolders.WithNeighbours(soundDirectory, "sndbanks")
            .SelectMany(banks => Directory.EnumerateFiles(banks, $"*{token}*.csv", SearchOption.AllDirectories)).Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(File.ReadLines)
            .Select(line => line.Split(','))
            .Where(cells => cells.Length >= 3 && cells[2].Length > 0)
            .Select(cells => (Alias: cells[0].Trim(), Rel: cells[2].Trim()))
            .Where(item => Path.GetFileName(item.Rel.Replace('\\', '/')).StartsWith(stem, StringComparison.OrdinalIgnoreCase)
                || item.Alias.StartsWith(stem, StringComparison.OrdinalIgnoreCase))
            .Select(item => (item.Alias, File: Path.Combine(soundDirectory, item.Rel.Replace('\\', Path.DirectorySeparatorChar)) + ".wav"))
            .Where(item => File.Exists(item.File))
            .DistinctBy(item => (item.Alias.ToLowerInvariant(), item.File.ToLowerInvariant()))
            .ToArray();
    }

    /// <summary>Files of one layer, sorted by variant number: wpn_sm_pmike_fire_plr_mech_03 ∈ "fire_plr_mech", not ∈ "fire_plr_mech_ads".</summary>
    private static string[] Layer(IEnumerable<string> files, string layer) =>
        files.Where(file => LayerName().Match(Path.GetFileName(file)) is { Success: true } match && match.Groups[1].Value == layer)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>MW6 fallback for filenames that omit "fire_" (e.g. wpn_pi_rsierra12_plr_shot_01.lnn.85.48000.all.wav) and CSV alias fallback.</summary>
    private static string[] Mw6Layer(IReadOnlyList<(string Alias, string File)> entries, string layer, string token)
    {
        static bool IsAdsPath(string path) =>
            path.Replace('\\', '/').Contains("/ads/", StringComparison.OrdinalIgnoreCase);

        var matched = new List<string>();
        foreach (var (_, file) in entries)
        {
            var fn = Path.GetFileName(file);
            var m = Mw6LayerName().Match(fn);
            if (!m.Success) continue;
            var raw = m.Groups[1].Value.ToLowerInvariant();
            var isAds = IsAdsPath(file);
            var mapped = raw switch
            {
                "shot" => isAds ? "" : "fire_plr_shot",
                "mech" => isAds ? "fire_plr_mech_ads" : "fire_plr_mech",
                "mech_ads" => "fire_plr_mech_ads",
                "transient" => "fire_plr_transient",
                "atmo_ext" => "fire_plr_atmo_ext",
                _ => "",
            };
            if (mapped == layer) matched.Add(file);
        }

        if (matched.Count == 0 && layer == "fire_plr_shot")
        {
            foreach (var (_, file) in entries)
            {
                var m = Mw6LayerName().Match(Path.GetFileName(file));
                if (m.Success && m.Groups[1].Value.Equals("shot", StringComparison.OrdinalIgnoreCase))
                    matched.Add(file);
            }
        }

        if (matched.Count == 0)
        {
            var wantAlias = $"wpn_{token}_{layer}";
            foreach (var (alias, file) in entries)
            {
                if (!alias.Equals(wantAlias, StringComparison.OrdinalIgnoreCase)) continue;
                var isAds = IsAdsPath(file);
                if (layer == "fire_plr_shot" && isAds) continue;
                if (layer == "fire_plr_mech" && isAds) continue;
                if (layer == "fire_plr_mech_ads" && !isAds) continue;
                matched.Add(file);
            }
        }

        return matched.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static void WriteScript(string script, string weaponName, CodFireSet set, string target, bool cw25, bool heavyMinigun = false)
    {
        var lua = new StringBuilder("\n-- Fire: pre-mixed player shots (shot + mech + transient)\n");
        foreach (var alias in new[] { set.Fire, set.FireAds, set.Suppressed, set.SuppressedAds, set.Tail }.OfType<string>())
        {
            var stem = alias[(weaponName.Length + 1)..];
            var paths = Directory.EnumerateFiles(target, stem + "_??.wav").Order(StringComparer.Ordinal)
                .Select(path => $"weapons/{weaponName}/{Path.GetFileName(path)}").ToArray();
            if (cw25)
            {
                var suppressed = alias == set.Suppressed || alias == set.SuppressedAds;
                var level = suppressed ? 90 : (heavyMinigun ? 125 : 115);
                var pitchLo = !suppressed && heavyMinigun ? 93 : 95;
                var pitchHi = !suppressed && heavyMinigun ? 101 : 105;
                var soundExpr = paths.Length == 1
                    ? $"\"{paths[0]}\""
                    : "{\n" + string.Join(",\n", paths.Select(path => $"\t\"{path}\"")) + "\n}";
                lua.AppendLine($"CustomizableWeaponry:addFireSound(\"{alias}\", {soundExpr}, 1, {level}, CHAN_WEAPON, {pitchLo}, {pitchHi})");
                continue;
            }
            // MW Base official fire aliases: CHAN_WEAPON + 1, level 140, slight pitch spread (mw_sounds_ar_akilo47.lua).
            lua.AppendLine().AppendLine("sound.Add({");
            lua.AppendLine($"    name = \"{alias}\",");
            // The tail plays right after the shot; sharing its channel cut the shot off. 136 = ARC9.CHAN_DISTANT (it rides on DistantShootSound).
            lua.AppendLine(alias == set.Tail ? "    channel = 136," : "    channel = CHAN_WEAPON + 1,");
            lua.AppendLine("    volume = 1,");
            lua.AppendLine("    level = 140,");
            lua.AppendLine("    pitch = {95, 105},");
            lua.AppendLine("    sound = {");
            lua.AppendLine(string.Join(",\n", paths.Select(path => $"        \"{path}\"")));
            lua.AppendLine("    }").AppendLine("})");
        }
        LuaFile.Append(script, lua.ToString());
    }

    /// <summary>
    /// Tail variants scaled to <paramref name="targetRms"/> (early RMS, set from the first fire mix) and capped at the peak
    /// ceiling. Every export is peak-normalised, so the level is a mixing choice like the other layer gains.
    /// </summary>
    private static string? WriteTail(string target, string weaponName, string[] files, double targetRms)
    {
        if (files.Length == 0 || targetRms <= 0) return null;
        for (var index = 0; index < files.Length; index++)
        {
            var (samples, rate) = ReadStereo(files[index]);
            var rms = EarlyRms(samples, rate);
            var peak = samples.Max(MathF.Abs);
            if (rms <= 0 || peak <= 0) continue;
            var gain = (float)Math.Min(targetRms / rms, Math.Pow(10, PeakDbfs / 20) / peak);
            for (var i = 0; i < samples.Length; i++) samples[i] *= gain;
            File.WriteAllBytes(Path.Combine(target, $"fire_tail_{index + 1:00}.wav"), Wav(rate == 44100 ? samples : Resample(samples, rate)));
        }
        return $"{weaponName}.fire_tail";
    }

    private static (string[] Shots, string[] Mech, string[] Lyr, string[] Suppressed) DirectIw7Layers(
        string soundDirectory, string codToken, string weaponName)
    {
        var candidates = new List<string>();
        void AddToken(string t)
        {
            if (string.IsNullOrWhiteSpace(t)) return;
            void AddOne(string s)
            {
                if (string.IsNullOrWhiteSpace(s)) return;
                candidates.Add(s);
                candidates.Add(s.Replace("_", ""));
                if (s.EndsWith("c", StringComparison.OrdinalIgnoreCase) && s.Length > 3)
                    candidates.Add(s[..^1]);
            }
            AddOne(t);
            if (t.StartsWith("kb_", StringComparison.OrdinalIgnoreCase)) AddOne(t[3..]);
            else if (t.StartsWith("kb", StringComparison.OrdinalIgnoreCase) && t.Length > 4) AddOne(t[2..]);
            if (t.StartsWith("iw7_", StringComparison.OrdinalIgnoreCase)) AddOne(t[4..]);
        }
        AddToken(codToken);
        AddToken(weaponName);

        var wavs = Directory.GetFiles(soundDirectory, "*.wav", SearchOption.AllDirectories);
        static bool HasAny(string name, params string[] parts) =>
            parts.Any(part => name.Contains(part, StringComparison.OrdinalIgnoreCase));
        static bool StartsWithAny(string name, params string[] prefixes) =>
            prefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

        (string[] Shots, string[] Mech, string[] Lyr, string[] Suppressed) MatchToken(string w, bool allowNpc)
        {
            bool DisallowShot(string n) => HasAny(n, "_mech", "_lyr", "_chg", "_transient", "_lfe", "_meddist", "_fardist", "_dist", "_tail", "_atmo", "_sup")
                || (!allowNpc && n.Contains("_npc", StringComparison.OrdinalIgnoreCase));
            bool DisallowLayer(string n) => HasAny(n, "_lfe", "_meddist", "_fardist")
                || (!allowNpc && n.Contains("_npc", StringComparison.OrdinalIgnoreCase));

            var shots = wavs.Where(p => Path.GetFileNameWithoutExtension(p) is var n
                    && StartsWithAny(n, $"weap_{w}_fire", $"weap_{w}_plr_fire", $"wpn_{w}_fire", $"wpn_{w}_plr_fire", $"{w}_fire", $"{w}_plr_fire")
                    && !DisallowShot(n))
                .Order(StringComparer.OrdinalIgnoreCase).ToArray();
            if (shots.Length == 0)
            {
                shots = wavs.Where(p => Path.GetFileNameWithoutExtension(p) is var n
                        && StartsWithAny(n, $"weap_{w}_slst", $"{w}_slst")
                        && !DisallowShot(n))
                    .Order(StringComparer.OrdinalIgnoreCase).ToArray();
            }
            if (shots.Length == 0)
            {
                shots = wavs.Where(p => Path.GetFileNameWithoutExtension(p) is var n
                        && StartsWithAny(n, $"weap_{w}_slmn", $"{w}_slmn")
                        && !DisallowShot(n))
                    .Order(StringComparer.OrdinalIgnoreCase).ToArray();
            }
            if (shots.Length == 0) return ([], [], [], []);

            var mech = wavs.Where(p => Path.GetFileNameWithoutExtension(p) is var n
                    && StartsWithAny(n,
                        $"weap_{w}_mech", $"weap_{w}_plr_mech", $"weap_{w}_fire_plr_mech", $"weap_{w}_plr_fire_mech", $"weap_{w}_fire_mech", $"weap_{w}_fire_npc_mech",
                        $"wpn_{w}_mech", $"wpn_{w}_fire_plr_mech", $"wpn_{w}_fire_mech",
                        $"{w}_mech", $"{w}_plr_mech", $"{w}_fire_plr_mech", $"{w}_plr_fire_mech", $"{w}_fire_mech", $"{w}_fire_npc_mech")
                    && !DisallowLayer(n))
                .Order(StringComparer.OrdinalIgnoreCase).ToArray();

            var lyr = wavs.Where(p => Path.GetFileNameWithoutExtension(p) is var n
                    && StartsWithAny(n,
                        $"weap_{w}_lyr", $"weap_{w}_plr_fire_lyr", $"weap_{w}_fire_plr_lyr", $"weap_{w}_fire_lyr",
                        $"weap_{w}_fire_plr_chg", $"weap_{w}_fire_plr_transient", $"weap_{w}_fire_chg",
                        $"wpn_{w}_lyr", $"wpn_{w}_plr_fire_lyr", $"wpn_{w}_fire_plr_transient",
                        $"{w}_lyr", $"{w}_plr_fire_lyr", $"{w}_fire_plr_lyr", $"{w}_fire_lyr",
                        $"{w}_fire_plr_chg", $"{w}_fire_plr_transient", $"{w}_fire_chg")
                    && !DisallowLayer(n))
                .Order(StringComparer.OrdinalIgnoreCase).ToArray();

            var sup = wavs.Where(p => Path.GetFileNameWithoutExtension(p) is var n
                    && StartsWithAny(n,
                        $"weap_{w}sup_fire", $"weap_{w}_sup_plr_fire", $"weap_{w}_plr_sup_fire", $"weap_{w}_sup_fire",
                        $"wpn_{w}sup_fire", $"wpn_{w}_sup_plr_fire", $"wpn_{w}_sup_fire",
                        $"{w}sup_fire", $"{w}_sup_plr_fire", $"{w}_plr_sup_fire", $"{w}_sup_fire")
                    && !HasAny(n, "_mech", "_chg", "_lfe", "_meddist", "_fardist")
                    && (allowNpc || !n.Contains("_npc", StringComparison.OrdinalIgnoreCase)))
                .Order(StringComparer.OrdinalIgnoreCase).ToArray();

            return (shots, mech, lyr, sup);
        }

        foreach (var allowNpc in new[] { false, true })
        {
            foreach (var w in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var matched = MatchToken(w, allowNpc);
                if (matched.Shots.Length > 0) return matched;
            }

            // Fallback for aliased weapons whose isolated sound folder uses a different stem (e.g. e_ak47 -> ake, sdfar -> r3k).
            var detectedTokens = wavs
                .Select(p => Path.GetFileNameWithoutExtension(p))
                .Where(n => !HasAny(n, "_mech", "_lyr", "_chg", "_transient", "_lfe", "_meddist", "_fardist", "_dist", "_tail", "_atmo", "_sup")
                    && (allowNpc || !n.Contains("_npc", StringComparison.OrdinalIgnoreCase)))
                .Select(n => Iw7FireStemToken().Match(n))
                .Where(m => m.Success)
                .Select(m => m.Groups[1].Value)
                .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count())
                .Select(g => g.Key)
                .ToArray();
            foreach (var detected in detectedTokens)
            {
                var matched = MatchToken(detected, allowNpc);
                if (matched.Shots.Length > 0) return matched;
            }
        }

        // Sibling IW7 cache fallback when Saluki's per-weapon sound bank omitted shared fire WAVs (gauss, revolver, tacburst).
        var cacheRoot = Directory.GetParent(soundDirectory)?.Parent;
        if (cacheRoot is { Exists: true })
        {
            var donor = weaponName.ToLowerInvariant() switch
            {
                var n when n.Contains("revolver") => ("iw7_mag_mp", "44mag"),
                var n when n.Contains("gauss") => ("iw7_m8_mp", "m8"),
                var n when n.Contains("tacburst") => ("iw7_crdb_mp", "crdb"),
                _ => ("", "")
            };
            if (donor.Item1.Length > 0)
            {
                var donorDir = Path.Combine(cacheRoot.FullName, donor.Item1, "sounds");
                if (Directory.Exists(donorDir))
                    return DirectIw7Layers(donorDir, donor.Item2, donor.Item2);
            }
        }
        return ([], [], [], []);
    }

    /// <summary>
    /// Sum of the layers at the primary layer's sample rate, each scaled to RelDb below the first layer's early RMS.
    /// Optional MaxMs/FadeStartMs trims long sustained beds (e.g. minigun LFE) into a punchy one-shot envelope.
    /// </summary>
    private static (float[] Samples, int SampleRate) Mix(IReadOnlyList<(string File, double RelDb, int MaxMs, int FadeStartMs)> layers, bool softClipPunch = false)
    {
        var primary = ReadStereo(layers[0].File);
        var mixRate = primary.Rate;
        var buffers = layers.Select((layer, idx) =>
        {
            var data = idx == 0 ? primary : ReadStereo(layer.File);
            var samples = data.Samples;
            var rate = data.Rate;
            if (rate != mixRate && rate == Rate && mixRate == 44100)
            {
                samples = Resample(samples, rate);
                rate = 44100;
            }
            if (layer.MaxMs > 0)
            {
                var maxLen = Math.Min(samples.Length, rate * layer.MaxMs / 1000 * 2);
                var fadeStart = Math.Clamp(rate * layer.FadeStartMs / 1000 * 2, 0, maxLen);
                var trimmed = new float[maxLen];
                Array.Copy(samples, trimmed, maxLen);
                var fadeSpan = Math.Max(2, maxLen - fadeStart);
                for (var i = fadeStart; i < maxLen; i += 2)
                {
                    var env = 1f - (float)(i - fadeStart) / fadeSpan;
                    trimmed[i] *= env;
                    if (i + 1 < maxLen) trimmed[i + 1] *= env;
                }
                samples = trimmed;
            }
            return (Data: (Samples: samples, Rate: rate), layer.RelDb);
        }).ToArray();

        var reference = EarlyRms(buffers[0].Data.Samples, mixRate);
        var mix = new float[buffers.Max(buffer => buffer.Data.Samples.Length)];
        foreach (var (data, relDb) in buffers)
        {
            var samples = data.Samples;
            var rms = EarlyRms(samples, data.Rate);
            var gain = relDb == 0 || rms <= 0 ? 1 : reference * Math.Pow(10, relDb / 20) / rms;
            for (var i = 0; i < samples.Length && i < mix.Length; i++) mix[i] += (float)(samples[i] * gain);
        }
        var peak = buffers[0].Data.Samples.Max(MathF.Abs);
        if (peak <= 0) return (mix, mixRate);
        var ceiling = (float)Math.Pow(10, PeakDbfs / 20);
        if (softClipPunch)
        {
            var drive = 1.45f * ceiling / MathF.Max(peak, 0.01f);
            var normTanh = MathF.Tanh(1.45f);
            for (var i = 0; i < mix.Length; i++)
                mix[i] = ceiling * (MathF.Tanh(mix[i] * drive) / normTanh);
            return (mix, mixRate);
        }
        var scale = ceiling / peak;
        // Linked-stereo limiter: instant attack, 40 ms release.
        var release = (float)Math.Exp(-1 / (mixRate * 0.040));
        var reduction = 1f;
        for (var i = 0; i + 1 < mix.Length; i += 2)
        {
            var level = Math.Max(Math.Abs(mix[i]), Math.Abs(mix[i + 1])) * scale;
            var needed = level > ceiling ? ceiling / level : 1f;
            reduction = needed < reduction ? needed : needed + (reduction - needed) * release;
            mix[i] *= scale * reduction;
            mix[i + 1] *= scale * reduction;
        }
        return (mix, mixRate);
    }

    /// <summary>RMS of the first 250 ms (GunMix's loudness reference for layer balance).</summary>
    private static double EarlyRms(float[] stereo, int sampleRate)
    {
        var count = Math.Min(stereo.Length, sampleRate / 4 * 2);
        if (count == 0) return 0;
        double sum = 0;
        for (var i = 0; i < count; i++) sum += stereo[i] * stereo[i];
        return Math.Sqrt(sum / count);
    }

    /// <summary>16-bit PCM wav as interleaved stereo floats (44.1 kHz or 48 kHz; mono is duplicated).</summary>
    private static (float[] Samples, int Rate) ReadStereo(string path)
    {
        var wav = File.ReadAllBytes(path);
        int channels = 0, rate = 0, bits = 0, dataOffset = -1, dataLength = 0;
        for (var offset = 12; offset + 8 <= wav.Length;)
        {
            var id = Encoding.ASCII.GetString(wav, offset, 4);
            var size = BitConverter.ToInt32(wav, offset + 4);
            if (id == "fmt ") { channels = BitConverter.ToUInt16(wav, offset + 10); rate = BitConverter.ToInt32(wav, offset + 12); bits = BitConverter.ToUInt16(wav, offset + 22); }
            else if (id == "data") { dataOffset = offset + 8; dataLength = Math.Min(size, wav.Length - dataOffset); }
            offset += 8 + size + (size & 1);
        }
        if (bits != 16 || (rate != Rate && rate != 44100) || channels is not (1 or 2) || dataOffset < 0)
            throw new InvalidDataException($"Fire layer must be 16-bit 44.1/48 kHz mono/stereo PCM: {path}");
        var frames = dataLength / (2 * channels);
        var stereo = new float[frames * 2];
        for (var frame = 0; frame < frames; frame++)
        {
            var left = BitConverter.ToInt16(wav, dataOffset + frame * channels * 2) / 32768f;
            var right = channels == 2 ? BitConverter.ToInt16(wav, dataOffset + frame * 4 + 2) / 32768f : left;
            stereo[frame * 2] = left;
            stereo[frame * 2 + 1] = right;
        }
        return (stereo, rate);
    }

    /// <summary>
    /// 48 kHz -> 44.1 kHz resample of interleaved stereo (Source rejects 48 kHz wav). Hann-windowed sinc, 32 taps,
    /// cutoff 0.9 x the 48 kHz Nyquist; linear interpolation cut 2-5 dB off everything above 10 kHz and dulled the shot.
    /// </summary>
    private static float[] Resample(float[] stereo, int inputRate = Rate)
    {
        const int Taps = 16;
        const double Cutoff = 0.9;
        var frames = stereo.Length / 2;
        var outFrames = (int)((long)frames * 44100 / inputRate);
        var result = new float[outFrames * 2];
        for (var i = 0; i < outFrames; i++)
        {
            var position = i * (double)inputRate / 44100;
            var center = (int)position;
            double left = 0, right = 0;
            for (var k = Math.Max(center - Taps + 1, 0); k <= Math.Min(center + Taps, frames - 1); k++)
            {
                var t = position - k;
                var x = Math.PI * Cutoff * t;
                var weight = Cutoff * (x == 0 ? 1 : Math.Sin(x) / x) * (0.5 + 0.5 * Math.Cos(Math.PI * t / Taps));
                left += stereo[k * 2] * weight;
                right += stereo[k * 2 + 1] * weight;
            }
            result[i * 2] = (float)left;
            result[i * 2 + 1] = (float)right;
        }
        return result;
    }

    private static byte[] Wav(float[] stereo)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write("RIFF"u8); writer.Write(36 + stereo.Length * 2); writer.Write("WAVEfmt "u8);
            writer.Write(16); writer.Write((short)1); writer.Write((short)2); writer.Write(44100);
            writer.Write(44100 * 4); writer.Write((short)4); writer.Write((short)16);
            writer.Write("data"u8); writer.Write(stereo.Length * 2);
            foreach (var sample in stereo) writer.Write((short)Math.Clamp(MathF.Round(sample * 32767), -32768, 32767));
        }
        return stream.ToArray();
    }

    /// <summary>wpn_sm_pmike_fire_plr_mech_ads_03.lnn.85.48000.all.wav -> "fire_plr_mech_ads".</summary>
    [GeneratedRegex(@"^wpn_[a-z0-9]+_[a-z0-9]+_((?:fire|sup)_plr_[a-z_]+?)(?:_\d+)?\.", RegexOptions.IgnoreCase)]
    private static partial Regex LayerName();

    /// <summary>MW6 filename without "fire_": wpn_pi_rsierra12_plr_shot_01.lnn.85.48000.all.wav -> "shot".</summary>
    [GeneratedRegex(@"^wpn_[a-z0-9]+_[a-z0-9]+_plr_(shot|mech_ads|mech|transient|atmo_ext)(?:_\d+)?\.", RegexOptions.IgnoreCase)]
    private static partial Regex Mw6LayerName();

    [GeneratedRegex(@"(?:^|_)((?:ar|sm|sh|lm|sn|dm|pi|la|me|br|mr)_[a-z0-9]+)(?:_|$)", RegexOptions.IgnoreCase)]
    private static partial Regex WeaponToken();

    [GeneratedRegex(@"^(?:viewmodel_|[vw]m_)?(iw7_[a-z0-9]+?)(?:_rec|_base|_\d+|_LOD\d+)*$|^weapon_([a-z0-9_]+?)_(?:vm|wm|camo)(?:_fallback|_camo|_\d+|_LOD\d+)*$", RegexOptions.IgnoreCase)]
    private static partial Regex Iw7WeaponToken();

    [GeneratedRegex(@"^(?:weap_|wpn_)?([a-z0-9_]+?)_(?:(?:plr_)?fire|slst|slmn)(?:_|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Iw7FireStemToken();
}
