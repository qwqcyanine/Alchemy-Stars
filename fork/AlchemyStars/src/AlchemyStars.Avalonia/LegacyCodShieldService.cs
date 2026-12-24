using System.Diagnostics;
using System.Text;
using AlchemyStars.Engine;

namespace AlchemyStars.Avalonia;

/// <summary>
/// Turnkey builder for standalone COD13 (IW7) shield addons (starting with Bull Charge / super_chargemode).
/// Reuses cached saluki-cli raw exports in exports_iw7\iw7_bullcharge_src\raw (or re-extracts with --force-extract),
/// builds 1P/WM/3P SMDs + VMTs/VTFs + icons + 44100 Hz PCM WAVs + Lua data tables, compiles MDLs via studiomdl.exe,
/// and deploys directly to garrysmod\addons\iw7_bullcharge_wos.
/// </summary>
internal static class LegacyCodShieldService
{
    private const string MaleValveBipedMdl = @"D:\gmpublisher_addons\90_Decompiled_Gma\wos_dynabase_dynamic_animation_manager\models\m_anm.mdl";
    private const string FemaleValveBipedMdl = @"D:\gmpublisher_addons\90_Decompiled_Gma\wos_dynabase_dynamic_animation_manager\models\f_anm.mdl";

    public static int BuildShieldAddon(
        string shieldId,
        bool compile = true,
        bool forceExtract = false,
        string? addonsRootOverride = null,
        Action<string>? log = null)
    {
        log ??= Console.WriteLine;
        if (!shieldId.Equals("iw7_bullcharge", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Unsupported shield id '{shieldId}'. Supported: iw7_bullcharge.");

        var env = LegacyCodTurnkeyService.DetectEnvironment();
        var addonsRoot = string.IsNullOrWhiteSpace(addonsRootOverride) ? env.GmodAddonsDir : addonsRootOverride;
        var garrysmodDir = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(addonsRoot)) ?? addonsRoot;

        var srcRoot = Path.Combine(env.ExportsIw7Dir, "iw7_bullcharge_src");
        var rawDir = Path.Combine(srcRoot, "raw");
        var workDir = Path.Combine(srcRoot, "build");
        var addonDir = Path.Combine(addonsRoot, "iw7_bullcharge_wos");

        var viewShieldCast = Path.Combine(rawDir, "models", "weapon_retract_shield_vm_mp", "weapon_retract_shield_vm_mp_LOD0.cast");
        var worldShieldCast = Path.Combine(rawDir, "models", "weapon_retract_shield_wm", "weapon_retract_shield_wm_LOD0.cast");
        var vhCast = Path.Combine(env.ExportsIw7Dir, "taunt_pack_cache", "1p", "models", "viewmodel_base_viewhands_iw7", "viewmodel_base_viewhands_iw7_LOD0.cast");
        var bodyCast = Path.Combine(env.ExportsIw7Dir, "taunt_pack_cache", "3p", "models", "mp_body_heavy_1_1", "mp_body_heavy_1_1_LOD0.cast");
        if (!File.Exists(vhCast)) vhCast = Path.Combine(rawDir, "models", "viewmodel_base_viewhands_iw7", "viewmodel_base_viewhands_iw7_LOD0.cast");
        if (!File.Exists(bodyCast)) bodyCast = Path.Combine(rawDir, "models", "mp_body_heavy_1_1", "mp_body_heavy_1_1_LOD0.cast");

        if (forceExtract || !File.Exists(viewShieldCast) || !File.Exists(worldShieldCast) || !File.Exists(vhCast) || !File.Exists(bodyCast))
        {
            if (!env.HasSalukiCli)
                throw new FileNotFoundException($"saluki-cli not found at '{env.SalukiCliExe}'.");
            ExtractBullChargeAssets(env.SalukiCliExe, env.Iw7GameDir, rawDir, !File.Exists(vhCast), !File.Exists(bodyCast), log);
            if (!File.Exists(vhCast)) vhCast = Path.Combine(rawDir, "models", "viewmodel_base_viewhands_iw7", "viewmodel_base_viewhands_iw7_LOD0.cast");
            if (!File.Exists(bodyCast)) bodyCast = Path.Combine(rawDir, "models", "mp_body_heavy_1_1", "mp_body_heavy_1_1_LOD0.cast");
        }
        else
        {
            log($"Using cached IW7 Bull Charge raw exports in {rawDir}");
        }

        if (!File.Exists(MaleValveBipedMdl) || !File.Exists(FemaleValveBipedMdl))
            throw new FileNotFoundException("wOS DynaBase m_anm.mdl or f_anm.mdl not found.");

        var animDir = Path.Combine(rawDir, "animations");
        string A(string name) => Path.Combine(animDir, name + ".cast");

        var viewSeqs = new List<Shield1pSequenceSpec>
        {
            new("idle", A("vm_shields_idle_ges"), A("vm_shields_idle_ges_rhand"), A("vm_shields_idle_shield"), Loop: true),
            new("draw", A("vm_shields_up_ges"), A("vm_shields_up_ges_rhand"), A("vm_shields_up_shield"), Loop: false),
            new("holster", A("vm_shields_down_ges"), A("vm_shields_down_ges_rhand"), A("vm_shields_down_shield"), Loop: false),
            new("bash", A("vm_shields_melee_ges"), A("vm_shields_melee_ges_rhand"), A("vm_shields_idle_shield"), Loop: false),
            new("charge_in", A("vm_shields_open_in_ges"), A("vm_shields_open_in_ges_rhand"), A("vm_shields_idle_shield"), Loop: false),
            new("charge_loop", A("vm_shields_open_loop_ges"), A("vm_shields_open_loop_ges_rhand"), A("vm_shields_idle_shield"), Loop: true),
            new("charge_out", A("vm_shields_open_out_ges"), A("vm_shields_open_out_ges_rhand"), A("vm_shields_idle_shield"), Loop: false),
        };

        var bodySeqs = new List<Shield3pSequenceSpec>
        {
            // Full-body grounded standing idle (frame 0 of stand_2_crouch verified upright at Z=142.9 cm, ankles Z=8.3 cm)
            new("iw7_bc_idle", A("mp_shield_stand_2_crouch"), Loop: true, SingleFrame: true, FrameIndex: 0),
            new("iw7_bc_draw", A("mp_shield_stand_wpnswp_gn2shld"), Loop: false, UpperBodyCopy: true),
            new("iw7_bc_holster", A("mp_shield_stand_wpnswp_shld2gn"), Loop: false, UpperBodyCopy: true),
            new("iw7_bc_melee", A("mp_shield_melee"), Loop: false, UpperBodyCopy: true),
            new("iw7_bc_walk_f", A("mp_shield_walk_f"), Loop: true, MeasureStrideSpeed: true),
            new("iw7_bc_walk_b", A("mp_shield_walk_b"), Loop: true, MeasureStrideSpeed: true),
            new("iw7_bc_walk_l", A("mp_shield_walk_l"), Loop: true, MeasureStrideSpeed: true),
            new("iw7_bc_walk_r", A("mp_shield_walk_r"), Loop: true, MeasureStrideSpeed: true),
            new("iw7_bc_run_f", A("mp_shield_run_f"), Loop: true, MeasureStrideSpeed: true),
            new("iw7_bc_run_b", A("mp_shield_run_b"), Loop: true, MeasureStrideSpeed: true),
            new("iw7_bc_run_l", A("mp_shield_run_l"), Loop: true, MeasureStrideSpeed: true),
            new("iw7_bc_run_r", A("mp_shield_run_r"), Loop: true, MeasureStrideSpeed: true),
            // Bull Charge sprint & fall hold the shield on the LEFT forearm (tag_weapon_left verified +Y -> +X!)
            new("iw7_bc_sprint", A("mp_shield_sprint"), Loop: true, UseLeftHand: true, MeasureStrideSpeed: true),
            new("iw7_bc_jump_start", A("mp_shield_standjump_takeoff"), Loop: false),
            new("iw7_bc_jump_loop", A("mp_shield_fall"), Loop: true, UseLeftHand: true),
            // Native crouch animations
            new("iw7_bc_crouch_idle", A("mp_shield_crouch_idle"), Loop: true),
            new("iw7_bc_crouch_walk_f", A("mp_shield_crouch_walk_f"), Loop: true, MeasureStrideSpeed: true),
            new("iw7_bc_crouch_walk_b", A("mp_shield_crouch_walk_b"), Loop: true, MeasureStrideSpeed: true),
            new("iw7_bc_crouch_walk_l", A("mp_shield_crouch_walk_l"), Loop: true, MeasureStrideSpeed: true),
            new("iw7_bc_crouch_walk_r", A("mp_shield_crouch_walk_r"), Loop: true, MeasureStrideSpeed: true),
            new("iw7_bc_crouch_draw", A("mp_shield_crouch_wpnswp_gn2shld"), Loop: false, UpperBodyCopy: true),
            new("iw7_bc_crouch_holster", A("mp_shield_crouch_wpnswp_shld2gn"), Loop: false, UpperBodyCopy: true),
            new("iw7_bc_crouch_melee", A("mp_shield_crouch_melee"), Loop: false, UpperBodyCopy: true),
        };

        var smp = Path.Combine(rawDir, "sounds_mp");
        var score = Path.Combine(rawDir, "sounds_core");
        var sounds = new List<ShieldSoundEntry>
        {
            new("open", Path.Combine(smp, "proto", "retract_shield", "retract_shield_open.wav"), "open.wav"),
            new("close", Path.Combine(smp, "proto", "retract_shield", "retract_shield_close.wav"), "close.wav"),
            new("raise_layer", Path.Combine(smp, "proto", "retract_shield", "retract_shield_raise_layer.wav"), "raise_layer.wav"),
            new("charge_blast", Path.Combine(smp, "proto", "retract_shield", "retract_shield_blast.wav"), "charge_blast.wav"),
            new("charge_hum", Path.Combine(smp, "proto", "retract_shield", "retract_shield_hum_lp.wav"), "charge_hum_lp.wav", TrimSilence: false),
            new("overload_alarm", Path.Combine(smp, "proto", "retract_shield", "retract_shield_energy_alarm_lp.wav"), "overload_alarm_lp.wav", TrimSilence: false),
            new("overload_restore", Path.Combine(score, "proto", "retract_shield", "retract_shield_plant.wav"), "overload_restore.wav"),
        };
        for (var i = 1; i <= 4; i++)
        {
            sounds.Add(new("swing", Path.Combine(score, "proto", "retract_shield", $"retract_shield_swing_0{i}.wav"), $"swing_0{i}.wav"));
            sounds.Add(new("melee_hit", Path.Combine(smp, "proto", "retract_shield", $"retract_shield_melee_0{i}.wav"), $"melee_0{i}.wav"));
            sounds.Add(new("elec_arc", Path.Combine(smp, "proto", "retract_shield", $"retract_shield_elec_arc_0{i}.wav"), $"elec_arc_0{i}.wav"));
        }
        for (var i = 1; i <= 5; i++)
        {
            sounds.Add(new("bullet_impact", Path.Combine(smp, "proto", "retract_shield", $"retract_shield_bullet_impt_0{i}.wav"), $"bullet_impt_0{i}.wav"));
            sounds.Add(new("spark", Path.Combine(smp, "proto", "retract_shield", $"retract_shield_spark_0{i}.wav"), $"spark_0{i}.wav"));
            sounds.Add(new("riot_impact", Path.Combine(score, "impacts", $"impact_riotshield_0{i}.wav"), $"impact_riot_0{i}.wav"));
        }
        for (var i = 1; i <= 3; i++)
            sounds.Add(new("grenade_bounce", Path.Combine(smp, "weapons", "grenade", $"grenade_bounce_riotshield_0{i}.wav"), $"grenade_bounce_0{i}.wav"));

        var req = new Iw7ShieldPackRequest(
            ShieldId: "iw7_bullcharge",
            AddonTitle: "COD:IW Bull Charge Shield [wOS]",
            ModelFolder: "iw7_bullcharge",
            ViewHandsCastPath: vhCast,
            ViewShieldCastPath: viewShieldCast,
            WorldShieldCastPath: worldShieldCast,
            BodyCastPath: bodyCast,
            MaleValveBipedMdlPath: MaleValveBipedMdl,
            FemaleValveBipedMdlPath: FemaleValveBipedMdl,
            UnfoldAnimCastPath: A("vm_shields_up_shield"),
            ViewSequences: viewSeqs,
            BodySequences: bodySeqs,
            Sounds: sounds,
            KillIconPngPath: Path.Combine(rawDir, "images", "icon_obit_super_bull_charge.png"),
            WorkDir: workDir,
            AddonOutputDir: addonDir);

        var res = ShieldPackBuilder.Build(req, log);
        log($"Built assets: {res.ViewSequenceCount} 1P seq, {res.BodySequenceCount} 3P seq, {res.MaterialCount} mats, {res.SoundCount} WAVs.");

        if (compile)
        {
            if (!env.HasStudioMdl)
                throw new FileNotFoundException($"studiomdl.exe not found at '{env.StudioMdlExe}'.");

            foreach (var qc in res.QcPaths)
            {
                log($"Compiling {Path.GetFileName(qc)}...");
                RunProcess(env.StudioMdlExe, $"-game \"{garrysmodDir}\" -nop4 \"{qc}\"", log);
            }

            var srcModels = Path.Combine(garrysmodDir, "models", "iw7_bullcharge");
            var dstModels = Path.Combine(addonDir, "models", "iw7_bullcharge");
            if (Directory.Exists(srcModels))
            {
                Directory.CreateDirectory(dstModels);
                foreach (var file in Directory.GetFiles(srcModels))
                {
                    File.Copy(file, Path.Combine(dstModels, Path.GetFileName(file)), overwrite: true);
                    File.Delete(file);
                }
                try { Directory.Delete(srcModels, recursive: false); } catch { }
            }
            log($"Deployed compiled models -> {dstModels}");
        }

        return 0;
    }

    private static void ExtractBullChargeAssets(string salukiCli, string gameDir, string rawDir, bool needVh, bool needBody, Action<string> log)
    {
        Directory.CreateDirectory(rawDir);
        var mpBank = Path.Combine(gameDir, "common_mp.sabl");
        var coreBank = Path.Combine(gameDir, "common_core_mp.sabl");
        var ff = needBody ? "common_core_mp common_mp mp_frontend" : "common_core_mp common_mp";

        var sb = new StringBuilder();
        sb.AppendLine($"$cli = \"{salukiCli}\"");
        sb.AppendLine($"& $cli load-ff {ff}");
        sb.AppendLine("if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }");
        sb.AppendLine($"& $cli export-model \"weapon_retract_shield_vm_mp\" -o \"{rawDir}\" --limit 1");
        sb.AppendLine($"& $cli export-model \"weapon_retract_shield_wm\" -o \"{rawDir}\" --limit 1");
        if (needVh) sb.AppendLine($"& $cli export-model \"viewmodel_base_viewhands_iw7\" -o \"{rawDir}\" --no-images --no-unpack --limit 1");
        if (needBody) sb.AppendLine($"& $cli export-model \"mp_body_heavy_1_1\" -o \"{rawDir}\" --no-images --no-unpack --limit 1");
        sb.AppendLine($"& $cli export-anim \"vm_shields_*\" -o \"{rawDir}\" --limit 100");
        sb.AppendLine($"& $cli export-anim \"mp_shield_*\" -o \"{rawDir}\" --limit 300");
        sb.AppendLine($"& $cli export-image \"icon_obit_super_bull_charge\" -o \"{rawDir}\" --limit 2");
        sb.AppendLine($"& $cli export-sound \"*retract_shield*\" -o \"{Path.Combine(rawDir, "sounds_mp")}\" --bank \"{mpBank}\" --limit 200");
        sb.AppendLine($"& $cli export-sound \"*grenade_bounce_riotshield*\" -o \"{Path.Combine(rawDir, "sounds_mp")}\" --bank \"{mpBank}\" --limit 20");
        sb.AppendLine($"& $cli export-sound \"*impact_riotshield*\" -o \"{Path.Combine(rawDir, "sounds_core")}\" --bank \"{coreBank}\" --limit 20");
        sb.AppendLine($"& $cli export-sound \"*retract_shield*\" -o \"{Path.Combine(rawDir, "sounds_core")}\" --bank \"{coreBank}\" --limit 50");

        log("Extracting IW7 Bull Charge assets via saluki-cli...");
        var tmpPs1 = Path.Combine(Path.GetTempPath(), $"alchemy_iw7_shield_{Guid.NewGuid():N}.ps1");
        try
        {
            File.WriteAllText(tmpPs1, sb.ToString(), new UTF8Encoding(false));
            RunProcess("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{tmpPs1}\"", log);
        }
        finally
        {
            try { File.Delete(tmpPs1); } catch { }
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
}
