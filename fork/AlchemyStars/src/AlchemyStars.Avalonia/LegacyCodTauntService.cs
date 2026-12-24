using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using AlchemyStars.Engine;

namespace AlchemyStars.Avalonia;

/// <summary>
/// Turnkey IW7 -> GMod split taunt pack builder:
/// - 1P GCAL addon (iw7_taunts_1p_gcal)
/// - 3P DynaBase + ActMod addon (iw7_taunts_3p_actmod)
/// Extracts assets via saluki-cli, retargets in pure C# (TauntRetargeter), compiles via studiomdl.exe, and deploys to GMod addons.
/// </summary>
internal static class LegacyCodTauntService
{
    private const string DefaultCArmsSmd = @"D:\Source_Tools\手臂模板\anims\idle.smd";
    private const string DefaultValveBipedMdl = @"D:\gmpublisher_addons\90_Decompiled_Gma\wos_dynabase_dynamic_animation_manager\models\m_anm.mdl";

    public static int BuildIw7TauntPacks(
        string mode,
        bool compile = true,
        bool forceExtract = false,
        string author = "",
        string? addonsRootOverride = null,
        Action<string>? log = null)
    {
        log ??= Console.WriteLine;
        var env = LegacyCodTurnkeyService.DetectEnvironment();
        var addonsRoot = string.IsNullOrWhiteSpace(addonsRootOverride) ? env.GmodAddonsDir : addonsRootOverride;
        var garrysmodDir = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(addonsRoot)) ?? addonsRoot;

        var build1p = mode is "1p" or "both" or "all";
        var build3p = mode is "3p" or "both" or "all";
        if (!build1p && !build3p)
            throw new ArgumentException($"Unsupported taunt build mode '{mode}'. Use 1p, 3p, or both.");

        var cacheDir = Path.Combine(env.ExportsIw7Dir, "taunt_pack_cache");
        var cache1p = Path.Combine(cacheDir, "1p");
        var cache3p = Path.Combine(cacheDir, "3p");

        var model1pPath = Path.Combine(cache1p, "models", "viewmodel_base_viewhands_iw7", "viewmodel_base_viewhands_iw7_LOD0.cast");
        var model3pPath = Path.Combine(cache3p, "models", "mp_body_heavy_1_1", "mp_body_heavy_1_1_LOD0.cast");
        var anims1pDir = Path.Combine(cache1p, "animations");
        var anims3pDir = Path.Combine(cache3p, "animations");

        var needExtract1p = build1p && (forceExtract || !File.Exists(model1pPath) || !Directory.Exists(anims1pDir) || Directory.GetFiles(anims1pDir, "*.cast").Length < 10);
        var needExtract3p = build3p && (forceExtract || !File.Exists(model3pPath) || !Directory.Exists(anims3pDir) || Directory.GetFiles(anims3pDir, "*.cast").Length < 10);

        if (needExtract1p || needExtract3p)
        {
            if (!env.HasSalukiCli)
                throw new FileNotFoundException($"saluki-cli not found at '{env.SalukiCliExe}'.");
            ExtractIw7TauntAssets(env.SalukiCliExe, cache1p, cache3p, needExtract1p, needExtract3p, log);
        }
        else
        {
            log($"Using cached IW7 taunt exports in {cacheDir}");
        }

        var localize = LoadLocalizeMap(env.ExportsIw7Dir);
        var tauntNames = LoadTauntDisplayNames(env.ExportsIw7Dir, localize);

        if (build1p)
        {
            var cArmsSmd = ResolveCArmsSmd();
            var entries1p = Collect1pEntries(anims1pDir);
            log($"Found {entries1p.Count} IW7 1P gestures in {anims1pDir}");

            var addonDir1p = Path.Combine(addonsRoot, "iw7_taunts_1p_gcal");
            var workDir1p = Path.Combine(cacheDir, "compiled_1p");
            var res1p = TauntPackBuilder.Build1pGcalPack(new Taunt1pPackRequest(
                PackId: "iw7_taunts_1p",
                PackTitle: "IW7 1P Gestures (GCAL)",
                Author: string.IsNullOrWhiteSpace(author) ? "Alchemy Stars" : author,
                SourceViewHandsCastPath: model1pPath,
                TargetCArmsSmdPath: cArmsSmd,
                WorkDir: workDir1p,
                AddonOutputDir: addonDir1p,
                Entries: entries1p), log);

            if (compile)
                CompileAndDeployQcs(env.StudioMdlExe, garrysmodDir, res1p.QcPaths, Path.Combine(garrysmodDir, "models", "iw7_taunts_1p"), Path.Combine(addonDir1p, "models", "iw7_taunts_1p"), log);
        }

        if (build3p)
        {
            var valveBipedMdl = ResolveValveBipedMdl();
            var entries3p = Collect3pEntries(anims3pDir, tauntNames);
            log($"Found {entries3p.Count} IW7 3P taunts in {anims3pDir}");

            var addonDir3p = Path.Combine(addonsRoot, "iw7_taunts_3p_actmod");
            var workDir3p = Path.Combine(cacheDir, "compiled_3p");
            var res3p = TauntPackBuilder.Build3pActModPack(new Taunt3pPackRequest(
                PackId: "iw7_taunts_3p",
                PackTitle: "IW7 3P Taunts (ActMod)",
                CategoryTitle: "IW7 Taunts",
                Author: string.IsNullOrWhiteSpace(author) ? "Alchemy Stars" : author,
                SourceBodyCastPath: model3pPath,
                TargetValveBipedMdlPath: valveBipedMdl,
                WorkDir: workDir3p,
                AddonOutputDir: addonDir3p,
                Entries: entries3p), log);

            if (compile)
                CompileAndDeployQcs(env.StudioMdlExe, garrysmodDir, res3p.QcPaths, Path.Combine(garrysmodDir, "models", "iw7_taunts_3p"), Path.Combine(addonDir3p, "models", "iw7_taunts_3p"), log);
        }

        log("IW7 taunt pack build completed!");
        return 0;
    }

    private static void ExtractIw7TauntAssets(
        string salukiCli,
        string out1p,
        string out3p,
        bool extract1p,
        bool extract3p,
        Action<string> log)
    {
        Directory.CreateDirectory(out1p);
        Directory.CreateDirectory(out3p);

        var sb = new StringBuilder();
        sb.AppendLine($"$cli = \"{salukiCli}\"");
        sb.AppendLine("& $cli load-ff common_core_mp mp_frontend");
        sb.AppendLine("if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }");
        if (extract1p)
        {
            sb.AppendLine($"& $cli export-model \"viewmodel_base_viewhands_iw7\" -o \"{out1p}\" --no-images --no-unpack --limit 1");
            sb.AppendLine($"& $cli export-anim \"vm_gesture_*\" -o \"{out1p}\" --limit 500");
        }
        if (extract3p)
        {
            sb.AppendLine($"& $cli export-model \"mp_body_heavy_1_1\" -o \"{out3p}\" --no-images --no-unpack --limit 1");
            sb.AppendLine($"& $cli export-anim \"iw7_mp_taunt_*\" -o \"{out3p}\" --limit 500");
        }

        log("Extracting IW7 1P gestures and 3P taunts via saluki-cli (common_core_mp + mp_frontend)...");
        var tempPs1 = Path.Combine(Path.GetTempPath(), $"alchemy_iw7_taunts_{Guid.NewGuid():N}.ps1");
        try
        {
            File.WriteAllText(tempPs1, sb.ToString(), new UTF8Encoding(false));
            RunProcess("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{tempPs1}\"", log);
        }
        finally
        {
            try { File.Delete(tempPs1); } catch { }
        }
    }

    private static List<TauntEntrySpec> Collect1pEntries(string anims1pDir)
    {
        var entries = new List<TauntEntrySpec>();
        if (!Directory.Exists(anims1pDir)) return entries;

        foreach (var file in Directory.GetFiles(anims1pDir, "vm_gesture_*.cast").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var stem = Path.GetFileNameWithoutExtension(file);
            var lower = stem.ToLowerInvariant();

            // Skip movement/slide/akimbo/right-hand companion clips (keep clean 1P left-hand gestures)
            if (lower.Contains("_slide") || lower.Contains("_akimbo") || lower.Contains("ground_pound")
                || lower.EndsWith("_rhand") || lower.EndsWith("_lhand") || lower.EndsWith("_in") || lower.EndsWith("_out")
                || lower.Contains("_loop") || lower.Contains("default_"))
                continue;

            var shortId = stem["vm_gesture_".Length..];
            var cleanId = TauntPackBuilder.SanitizeId("iw7_" + shortId);
            var display = FormatHumanTitle(shortId);
            entries.Add(new TauntEntrySpec(cleanId, $"IW7 {display}", file, HandMode: "left"));
        }

        return entries;
    }

    private static List<TauntEntrySpec> Collect3pEntries(string anims3pDir, Dictionary<string, string> tauntNames)
    {
        var entries = new List<TauntEntrySpec>();
        if (!Directory.Exists(anims3pDir)) return entries;

        foreach (var file in Directory.GetFiles(anims3pDir, "iw7_mp_taunt_*.cast").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var stem = Path.GetFileNameWithoutExtension(file);
            var lower = stem.ToLowerInvariant();

            // Skip synaptic robot-only rig variants and intro/outro sub-fragments
            if (lower.Contains("synaptic") || lower.Contains("_c6"))
                continue;

            var shortId = stem["iw7_mp_taunt_".Length..];
            var cleanId = TauntPackBuilder.SanitizeId("iw7_taunt_" + shortId);
            var display = tauntNames.TryGetValue(lower, out var locName) && !string.IsNullOrWhiteSpace(locName)
                ? $"IW7 {locName}"
                : $"IW7 {FormatHumanTitle(shortId)}";

            entries.Add(new TauntEntrySpec(cleanId, display, file, HandMode: "both", Repeat: false));
        }

        return entries;
    }

    private static void CompileAndDeployQcs(
        string studioMdlExe,
        string garrysmodDir,
        IReadOnlyList<string> qcPaths,
        string compiledModelsSubdir,
        string addonModelsSubdir,
        Action<string> log)
    {
        if (!File.Exists(studioMdlExe))
            throw new FileNotFoundException($"studiomdl.exe not found at '{studioMdlExe}'.");

        foreach (var qc in qcPaths)
        {
            log($"Compiling {Path.GetFileName(qc)}...");
            RunProcess(studioMdlExe, $"-game \"{garrysmodDir}\" -nop4 \"{qc}\"", log);
        }

        if (Directory.Exists(compiledModelsSubdir))
        {
            Directory.CreateDirectory(addonModelsSubdir);
            foreach (var f in Directory.GetFiles(compiledModelsSubdir))
            {
                var dst = Path.Combine(addonModelsSubdir, Path.GetFileName(f));
                File.Copy(f, dst, overwrite: true);
                File.Delete(f);
            }
            try { Directory.Delete(compiledModelsSubdir, recursive: false); } catch { }
        }
    }

    private static void RunProcess(string exe, string args, Action<string> log)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {exe}");
        var stderrTask = proc.StandardError.ReadToEndAsync();
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = stderrTask.GetAwaiter().GetResult();
        proc.WaitForExit();
        if (proc.ExitCode != 0)
        {
            if (!string.IsNullOrWhiteSpace(stdout)) log(stdout);
            if (!string.IsNullOrWhiteSpace(stderr)) log(stderr);
            throw new InvalidOperationException($"{Path.GetFileName(exe)} exited with code {proc.ExitCode}.");
        }
    }

    private static Dictionary<string, string> LoadLocalizeMap(string exportsIw7Dir)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(exportsIw7Dir, "iw7_stats", "localize.json");
        if (!File.Exists(path)) return map;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String)
                        map[prop.Name] = prop.Value.GetString() ?? "";
                }
            }
        }
        catch { }
        return map;
    }

    private static Dictionary<string, string> LoadTauntDisplayNames(string exportsIw7Dir, Dictionary<string, string> localize)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var csv = Path.Combine(exportsIw7Dir, "iw7_csv", "mp", "cac", "taunts.csv");
        if (!File.Exists(csv)) return map;
        foreach (var line in File.ReadLines(csv))
        {
            var cols = line.Split(',');
            if (cols.Length < 10) continue;
            var locKey = cols[2].Trim();
            var animName = cols[8].Trim();
            if (string.IsNullOrEmpty(animName)) continue;
            if (!string.IsNullOrEmpty(locKey) && localize.TryGetValue(locKey, out var localized) && !string.IsNullOrWhiteSpace(localized))
                map[animName] = localized.Trim();
            else if (locKey.StartsWith("LUA_MENU_MP_TAUNT_", StringComparison.OrdinalIgnoreCase))
                map[animName] = FormatHumanTitle(locKey["LUA_MENU_MP_TAUNT_".Length..]);
        }
        return map;
    }

    private static string FormatHumanTitle(string raw)
    {
        var cleaned = raw.Replace("_mp", "", StringComparison.OrdinalIgnoreCase).Trim('_');
        var parts = cleaned.Split('_', StringSplitOptions.RemoveEmptyEntries);
        var ti = CultureInfo.InvariantCulture.TextInfo;
        return string.Join(' ', parts.Select(p => ti.ToTitleCase(p.ToLowerInvariant())));
    }

    private static string ResolveCArmsSmd()
    {
        if (File.Exists(DefaultCArmsSmd)) return DefaultCArmsSmd;
        throw new FileNotFoundException($"c_arms reference SMD not found at '{DefaultCArmsSmd}'.");
    }

    private static string ResolveValveBipedMdl()
    {
        if (File.Exists(DefaultValveBipedMdl)) return DefaultValveBipedMdl;
        throw new FileNotFoundException($"Official ValveBiped m_anm.mdl not found at '{DefaultValveBipedMdl}'.");
    }
}
