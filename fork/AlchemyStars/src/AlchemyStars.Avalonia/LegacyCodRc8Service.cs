using System.Diagnostics;
using System.Text;
using AlchemyStars.Engine;

namespace AlchemyStars.Avalonia;

/// <summary>
/// Turnkey builder for the standalone multiplayer COD13 (IW7) RC-8 Remote Mech addon.
/// Reuses cached saluki-cli raw exports in exports_iw7\iw7_rc8_src\raw (or re-extracts with --force-extract),
/// builds 3P/1P/DropPod/Panel SMDs + VMTs/VTFs + icons + 44100 Hz PCM WAVs + Lua data tables,
/// compiles MDLs via studiomdl.exe, and deploys directly to garrysmod\addons\iw7_rc8.
/// </summary>
internal static class LegacyCodRc8Service
{
    public static int BuildRc8Addon(
        bool compile = true,
        bool forceExtract = false,
        string? addonsRootOverride = null,
        Action<string>? log = null)
    {
        log ??= Console.WriteLine;
        var env = LegacyCodTurnkeyService.DetectEnvironment();
        var addonsRoot = string.IsNullOrWhiteSpace(addonsRootOverride) ? env.GmodAddonsDir : addonsRootOverride;
        var garrysmodDir = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(addonsRoot)) ?? addonsRoot;

        var srcRoot = Path.Combine(env.ExportsIw7Dir, "iw7_rc8_src");
        var rawDir = Path.Combine(srcRoot, "raw");
        var workDir = Path.Combine(srcRoot, "build");
        var addonDir = Path.Combine(addonsRoot, "iw7_rc8");

        string M(string name) => Path.Combine(rawDir, "models", name, $"{name}_LOD0.cast");
        string A(string name) => Path.Combine(rawDir, "animations", $"{name}.cast");

        var bodyStd = M("mp_robot_c8");
        var vmCast = M("vm_robot_c8_base_mp");
        var shTop = M("weapon_c8_shield_top_mp");
        var shBot = M("weapon_c8_shield_bottom_mp");
        var cannonWm = M("weapon_lmgturret_wm_camo");
        var cannonVm = M("weapon_lmgturret_vm_camo");

        if (forceExtract || !File.Exists(bodyStd) || !File.Exists(vmCast) || !File.Exists(shTop)
            || !File.Exists(cannonWm) || !File.Exists(cannonVm))
        {
            if (!env.HasSalukiCli)
                throw new FileNotFoundException($"saluki-cli not found at '{env.SalukiCliExe}'.");
            ExtractRc8Assets(env.SalukiCliExe, env.Iw7GameDir, rawDir, log);
        }
        else
        {
            log($"Using cached IW7 RC-8 raw exports in {rawDir}");
        }

        var bodySeqs = new List<Rc8BodySeqSpec>
        {
            new("idle", A("mp_c8_idle"), Loop: true),
            new("idle_ads", A("mp_c8_idle_ads"), Loop: true),
            new("walk_f", A("mp_c8_walk_8"), Loop: true, MeasureStrideSpeed: true),
            new("walk_b", A("mp_c8_walk_2"), Loop: true, MeasureStrideSpeed: true),
            new("walk_l", A("mp_c8_walk_4"), Loop: true, MeasureStrideSpeed: true),
            new("walk_r", A("mp_c8_walk_6"), Loop: true, MeasureStrideSpeed: true),
            new("run_f", A("mp_c8_run_8"), Loop: true, MeasureStrideSpeed: true),
            new("run_b", A("mp_c8_run_2"), Loop: true, MeasureStrideSpeed: true),
            new("run_l", A("mp_c8_run_4"), Loop: true, MeasureStrideSpeed: true),
            new("run_r", A("mp_c8_run_6"), Loop: true, MeasureStrideSpeed: true),
            new("jump", A("mp_c8_jump"), Loop: false),
            new("air", A("mp_c8_air"), Loop: true),
            new("land_idle", A("mp_c8_land_idle"), Loop: false),
            new("spawn_air", A("mp_c8_spawn_air"), Loop: true),
            new("spawn_land", A("mp_c8_spawn_land"), Loop: false),
            new("spawn_land_idle", A("mp_c8_spawn_land_idle"), Loop: true),
            new("spawn_land_to_idle", A("mp_c8_spawn_land_to_idle"), Loop: false),
            new("idle_to_shutdown", A("mp_c8_idle_to_shutdown"), Loop: false),
            new("shutdown", A("mp_c8_shutdown"), Loop: true, SingleFrame: true),
            new("shutdown_to_idle", A("mp_c8_shutdown_to_idle"), Loop: false),
            new("fire", A("mp_c8_fire"), Loop: false, AdditiveOverIdle: true),
            new("melee_up", A("mp_c8_melee_shield_up"), Loop: false, AdditiveOverIdle: true),
            new("melee_dn", A("mp_c8_melee_shield_dn"), Loop: false, AdditiveOverIdle: true),
            new("flinch_a", A("mp_c8_flinch_head_front_a"), Loop: false, AdditiveOverIdle: true),
        };

        var aimPaths = new Dictionary<int, string>();
        foreach (var slot in new[] { 1, 2, 3, 4, 6, 7, 8, 9 })
            aimPaths[slot] = A($"mp_c8_idle_aim_{slot}");

        var viewSeqs = new List<Rc8ViewSeqSpec>
        {
            new("idle", A("vm_c8_idle"), Loop: true),
            new("fire", A("vm_c8_fire"), Loop: false),
            new("melee", A("vm_c8_melee"), Loop: false),
            new("raise", A("vm_c8_raise"), Loop: false),
            new("drop", A("vm_c8_drop"), Loop: false),
            new("shield_idle", A("vm_c8_shield_idle"), Loop: true),
            new("shield_up", A("vm_c8_shield_up"), Loop: false),
            new("shield_down", A("vm_c8_shield_down"), Loop: false),
            new("shield_melee", A("vm_c8_shield_melee"), Loop: false),
        };

        var smp = Path.Combine(rawDir, "sounds_mp");
        var score = Path.Combine(rawDir, "sounds_core");
        var sounds = new List<Rc8SoundEntry>
        {
            new("cannon_fire", Path.Combine(smp, "weapons", "chargeshot", "weap_chargeshot_fire_plr.wav"), "cannon_fire_01.wav"),
            new("cannon_fire", Path.Combine(smp, "weapons", "chargeshot", "weap_chargeshot_fire_npc.wav"), "cannon_fire_02.wav"),
            new("cannon_charge", Path.Combine(score, "robots", "c8", "c8_weap_charge_up.wav"), "cannon_charge.wav"),
            new("laser_on", Path.Combine(score, "mp", "rc8_laser_on.wav"), "laser_on.wav"),
            new("laser_loop", Path.Combine(score, "mp", "rc8_laser_lp.wav"), "laser_loop.wav", TrimSilence: false, LoopCue: true),
            new("startup", Path.Combine(score, "mp", "rc8_startup.wav"), "startup.wav"),
            new("reboot", Path.Combine(score, "mp", "rc8_reboot.wav"), "reboot.wav"),
            new("shutdown", Path.Combine(score, "mp", "rc8_shutdown.wav"), "shutdown.wav"),
            new("weapon_raise", Path.Combine(score, "mp", "rc8_weapon_raise.wav"), "weapon_raise.wav"),
            new("land_boom", Path.Combine(score, "mp", "rc8_land_boom.wav"), "land_boom.wav"),
            new("land_crunch", Path.Combine(score, "mp", "rc8_land_crunch.wav"), "land_crunch.wav"),
            new("destruct_warning", Path.Combine(score, "explosions", "c8_destruct_warning.wav"), "destruct_warning.wav"),
            new("destruct_riser", Path.Combine(score, "explosions", "c8_destruct_riser.wav"), "destruct_riser.wav"),
            new("destruct_powerdown", Path.Combine(score, "explosions", "c8_destruct_powerdown.wav"), "destruct_powerdown.wav"),
            new("shield_plant_vo", Path.Combine(score, "robots", "c8", "vox_c8_shieldplant.wav"), "vox_shieldplant.wav"),
            new("engage_vo", Path.Combine(score, "robots", "c8", "vox_c8_threat_detected.wav"), "vox_threat.wav"),
        };

        for (var i = 1; i <= 3; i++)
        {
            sounds.Add(new("melee_swing", Path.Combine(smp, "foley", $"c6_punch_swing_0{i}.wav"), $"melee_swing_0{i}.wav"));
            sounds.Add(new("melee_hit", Path.Combine(smp, "foley", $"c6_punch_impact_0{i}.wav"), $"melee_hit_0{i}.wav"));
            sounds.Add(new("step_land", Path.Combine(score, "foley", "foot", $"c8_step_land_concrete_dry_0{i}.wav"), $"step_land_0{i}.wav"));
        }
        for (var i = 1; i <= 4; i++)
        {
            sounds.Add(new("explode", Path.Combine(score, "explosions", $"c8_explode_blast_0{i}.wav"), $"explode_0{i}.wav"));
            sounds.Add(new("step_walk", Path.Combine(score, "foley", "foot", $"c8_step_walk_concrete_dry_0{i}.wav"), $"step_walk_0{i}.wav"));
            sounds.Add(new("step_metal", Path.Combine(score, "foley", "foot", $"c8_step_walk_metal_solid_0{i}.wav"), $"step_metal_0{i}.wav"));
            sounds.Add(new("servo_walk", Path.Combine(score, "foley", "foot", $"c8_walk_servo_layer_0{i}.wav"), $"servo_walk_0{i}.wav"));
            sounds.Add(new("servo_run", Path.Combine(score, "foley", "foot", $"c8_run_servo_layer_0{i}.wav"), $"servo_run_0{i}.wav"));
        }
        for (var i = 1; i <= 5; i++)
            sounds.Add(new("shield_impact", Path.Combine(smp, "proto", "retract_shield", $"retract_shield_bullet_impt_0{i}.wav"), $"shield_impt_0{i}.wav"));
        for (var i = 1; i <= 3; i++)
            sounds.Add(new("engage_vo", Path.Combine(score, "robots", "c8", $"mp_c8_engage_vo_{i}.wav"), $"engage_vo_0{i}.wav"));

        var req = new Iw7Rc8PackRequest(
            AddonId: "iw7_rc8",
            AddonTitle: "COD:IW RC-8 Remote Mech",
            ModelFolder: "iw7_rc8",
            BodyStandardCastPath: bodyStd,
            ShieldTopCastPath: shTop,
            ShieldBottomCastPath: shBot,
            ViewModelCastPath: vmCast,
            CannonWmCastPath: cannonWm,
            CannonVmCastPath: cannonVm,
            DropPodCastPath: null,
            DropPodPanelCastPaths: [],
            IdleAnimCastPath: A("mp_c8_idle"),
            BodySequences: bodySeqs,
            AimMatrixAnimPaths: aimPaths,
            ViewSequences: viewSeqs,
            Sounds: sounds,
            SpawnIconPngPath: Path.Combine(rawDir, "images", "em_icon_iw_killstreak_rc81.png"),
            KillIconPngPath: Path.Combine(rawDir, "images", "icon_obit_scorestreak_rc8.png"),
            WorkDir: workDir,
            AddonOutputDir: addonDir,
            HudImagesDir: Path.Combine(rawDir, "images"));

        var res = Rc8PackBuilder.Build(req, log);
        log($"Built assets: {res.BodySeqCount} 3P seq, {res.ViewSeqCount} 1P seq, {res.MaterialCount} mats, {res.SoundCount} WAVs.");

        if (compile)
        {
            if (!env.HasStudioMdl)
                throw new FileNotFoundException($"studiomdl.exe not found at '{env.StudioMdlExe}'.");

            foreach (var qc in res.QcPaths)
            {
                log($"Compiling {Path.GetFileName(qc)}...");
                RunProcess(env.StudioMdlExe, $"-game \"{garrysmodDir}\" -nop4 \"{qc}\"", log);
            }

            var srcModels = Path.Combine(garrysmodDir, "models", "iw7_rc8");
            var dstModels = Path.Combine(addonDir, "models", "iw7_rc8");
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

    private static void ExtractRc8Assets(string salukiCli, string gameDir, string rawDir, Action<string> log)
    {
        Directory.CreateDirectory(rawDir);
        var mpBank = Path.Combine(gameDir, "common_mp.sabl");
        var coreBank = Path.Combine(gameDir, "common_core_mp.sabl");

        var sb = new StringBuilder();
        sb.AppendLine($"$cli = \"{salukiCli}\"");
        sb.AppendLine("& $cli load-ff common_core_mp common_mp mp_weapon_view_iw7_mauler_tr mp_weapon_world_iw7_mauler_tr ui_core_mp ui_mp");
        sb.AppendLine("if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }");
        foreach (var m in new[]
        {
            "mp_robot_c8",
            "vm_robot_c8_base_mp", "weapon_c8_shield_top_mp", "weapon_c8_shield_bottom_mp",
            "weapon_lmgturret_vm_camo", "weapon_lmgturret_wm_camo",
        })
            sb.AppendLine($"& $cli export-model \"{m}\" -o \"{rawDir}\" --limit 1");
        sb.AppendLine($"& $cli export-anim \"vm_c8_*\" -o \"{rawDir}\" --limit 30");
        sb.AppendLine($"& $cli export-anim \"mp_c8_*\" -o \"{rawDir}\" --limit 150");
        sb.AppendLine($"& $cli export-image \"icon_obit_scorestreak_rc8\" -o \"{rawDir}\" --limit 2");
        sb.AppendLine($"& $cli export-image \"em_icon_iw_killstreak_rc81\" -o \"{rawDir}\" --limit 2");
        foreach (var img in new[]
        {
            "hud_robot_hack_*", "hud_glitch_robot", "hud_icon_c8_destruct",
            "hud_scorestreak_edge_darken", "hud_pixel_grid_glitch",
            "hud_ability_frame_outer_circle", "hud_ability_frame_spin", "hud_rt_circle_spin",
        })
            sb.AppendLine($"& $cli export-image \"{img}\" -o \"{rawDir}\" --limit 20");
        foreach (var pat in new[] { "*droppod*", "*chargeshot*", "*c8mauler*", "*jackal_minigun*", "*c6_punch*", "*retract_shield_bullet_impt*" })
            sb.AppendLine($"& $cli export-sound \"{pat}\" -o \"{Path.Combine(rawDir, "sounds_mp")}\" --bank \"{mpBank}\" --limit 80");
        foreach (var pat in new[] { "*rc8_*", "*c8_explode*", "*c8_destruct*", "*c8_step_walk_concrete_dry*", "*c8_step_walk_metal_solid*", "*c8_step_land_concrete_dry*", "*c8_walk_servo*", "*c8_run_servo*", "*vox_c8_*", "*mp_c8_engage_vo*", "*c8_weap_charge_up*" })
            sb.AppendLine($"& $cli export-sound \"{pat}\" -o \"{Path.Combine(rawDir, "sounds_core")}\" --bank \"{coreBank}\" --limit 80");

        log("Extracting IW7 RC-8 assets via saluki-cli...");
        var tmpPs1 = Path.Combine(Path.GetTempPath(), $"alchemy_iw7_rc8_{Guid.NewGuid():N}.ps1");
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
