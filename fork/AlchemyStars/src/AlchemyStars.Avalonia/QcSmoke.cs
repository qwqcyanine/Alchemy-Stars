namespace AlchemyStars.Avalonia;

/// <summary>--qc-smoke &lt;models-dir&gt; &lt;anims-dir&gt; &lt;locomotion-dir|-&gt; &lt;output-dir&gt;: classifies every LOD0 CAST under models-dir and generates a QC project.</summary>
internal static class QcSmoke
{
    public static int Run(string[] args)
    {
        try
        {
            Check();
            if (args.Length == 3 && args[0] == "--project") return RunProject(args[1], args[2]);
            if (args.Length < 4) throw new ArgumentException("usage: --qc-smoke <models> <anims> <locomotion|-> <output> [mwbase|arc9|cw25], or --qc-smoke --project <aprj> <output>");
            var printName = CheckUi(args[0], args[1], args[3]);
            IReadOnlyList<ModelPartSpec> parts = Directory.GetFiles(args[0], "*_LOD0.cast", SearchOption.AllDirectories)
                .Where(path => !QcAmmoFiller.IsAmmo(path))
                .Select(path => new ModelPartSpec(path, ModelPartClassifier.Classify(path).Kind))
                .OrderBy(part => part.Kind).ThenBy(part => part.FilePath, StringComparer.OrdinalIgnoreCase).ToArray();
            var ammoStaging = Path.Combine(Path.GetTempPath(), "AlchemyStarsQcAmmo", Guid.NewGuid().ToString("N"));
            if (args.SkipWhile(arg => arg != "--ammo").Skip(1).FirstOrDefault() is { } ammo)
            {
                var (filled, log) = QcAmmoFiller.FillAsync(new ModelMergerService(), parts, ammo, ammoStaging).GetAwaiter().GetResult();
                foreach (var line in log) Console.WriteLine("ammo: " + line);
                if (!log.Any(line => line.StartsWith("ok", StringComparison.Ordinal))) throw new InvalidOperationException("no magazine was filled");
                parts = filled;
            }
            IReadOnlyDictionary<string, string>? blueprintFilled = null;
            if (args.SkipWhile(arg => arg != "--ammo").Skip(1).FirstOrDefault() is { } blueprintAmmo
                && args.SkipWhile(arg => arg != "--blueprints").Skip(1).FirstOrDefault() is { } blueprintFolder)
            {
                var (filled, log) = QcAmmoFiller.FillBlueprintsAsync(new ModelMergerService(), blueprintFolder, blueprintAmmo,
                    Path.Combine(ammoStaging, "blueprints")).GetAwaiter().GetResult();
                foreach (var line in log) Console.WriteLine("blueprint ammo: " + line);
                blueprintFilled = filled;
            }
            var target = args.Length > 4 && !args[4].StartsWith("--", StringComparison.Ordinal) ? Enum.Parse<QcTarget>(args[4], true) : QcTarget.MwBase;
            var result = QcProjectGenerator.Generate(new(parts, args[1], args[2] == "-" ? "" : args[2], args[3], ModelPath: args.SkipWhile(arg => arg != "--model").Skip(1).FirstOrDefault() ?? "", Target: target, Scale: new(),
                ConvertMaterials: args.Contains("--materials"), IncludeHands: args.Contains("--hands"), PrintName: printName,
                SoundDirectory: args.SkipWhile(arg => arg != "--sounds").Skip(1).FirstOrDefault() ?? "",
                MwLayout: args.Contains("--single") ? QcMwLayout.SingleFile : QcMwLayout.Official,
                GripDirectory: args.SkipWhile(arg => arg != "--grips").Skip(1).FirstOrDefault() ?? "",
                StatsFile: args.SkipWhile(arg => arg != "--stats").Skip(1).FirstOrDefault() ?? "",
                IconDirectory: args.SkipWhile(arg => arg != "--icons").Skip(1).FirstOrDefault() ?? "",
                BlueprintDirectory: args.SkipWhile(arg => arg != "--blueprints").Skip(1).FirstOrDefault() ?? "", BlueprintFilled: blueprintFilled,
                SurfaceGgx: args.Contains("--surfaceggx")));
            foreach (var line in result.MaterialLog ?? []) Console.WriteLine("material: " + line);
            Console.WriteLine(result.ViewModelQc);
            Console.WriteLine(result.WorldModelQc);
            Console.WriteLine("sequences: " + string.Join(' ', result.Sequences));
            Console.WriteLine("layers: " + string.Join(' ', result.Layers));
            Console.WriteLine("missing: " + string.Join(' ', result.MissingLayers));
            foreach (var note in result.Notes ?? []) Console.WriteLine("note: " + note);
            foreach (var qc in result.AttachmentQcs ?? []) Console.WriteLine("attachment: " + qc);
            if (result.LuaDirectory is not null) Console.WriteLine("lua: " + result.LuaDirectory);
            if (result.Sounds is { } sounds)
            {
                Console.WriteLine($"sounds: {sounds.Aliases.Count} resolved, {sounds.Missing.Count} missing, script {sounds.SoundScript}");
                foreach (var line in sounds.Missing) Console.WriteLine("missing sound: " + line);
            }
            // COD20 stats replace the placeholder RPM once the receiver is matched.
            if (args.Contains("--stats") && result.LuaDirectory is { } luaRoot
                && Directory.GetFiles(luaRoot, "*.lua", SearchOption.AllDirectories).Any(file => File.ReadAllText(file) is var text
                    && (text.Contains("SWEP.Primary.RPM = 800\n") || text.Contains("SWEP.RPM = 800\n"))))
                throw new InvalidOperationException("COD20 stats were not applied to the SWEP lua");
            // A CoD attachment pack next to the output goes straight into the weapon's slots.
            if (result.Notes?.Any(note => note.StartsWith("CoD attachment pack", StringComparison.Ordinal) && !note.Contains("none", StringComparison.Ordinal)) == true
                && result.LuaDirectory is { } packRoot
                // MW Base lists att_cod_ classes in customization.lua; ARC9 adds cod_tag_ slot categories; CW 2.5 adds att_cod_ in shared.lua.
                && !Directory.GetFiles(packRoot, "customization.lua", SearchOption.AllDirectories).Any(file => File.ReadAllText(file).Contains("att_cod_", StringComparison.Ordinal))
                && !Directory.GetFiles(Path.Combine(packRoot, "weapons"), "arc9_*.lua").Any(file => File.ReadAllText(file).Contains("\"cod_tag_", StringComparison.Ordinal))
                && !Directory.GetFiles(Path.Combine(packRoot, "weapons"), "shared.lua", SearchOption.AllDirectories).Any(file => File.ReadAllText(file).Contains("att_cod_", StringComparison.Ordinal)))
                throw new InvalidOperationException("CoD attachment pack parts missing from the weapon's slots");
            return result.Sequences.Contains("idle") ? 0 : 1;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    /// <summary>Exercises the same saved inputs and ammunition-fill path as the QC page, without overwriting its output.</summary>
    private static int RunProject(string project, string output)
    {
        output = Path.GetFullPath(output);
        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
            throw new IOException("Project smoke requires a new or empty output directory: " + output);
        var directory = Path.Combine(Path.GetTempPath(), "AlchemyStarsQcProject", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var vm = new MainWindowViewModel(new AnimationExportEngine(), new WorkspaceProjectStore(),
                new ApplicationPreferencesStore(Path.Combine(directory, "settings.json")), new NullPicker());
            vm.LoadProject(project);
            vm.QcOutputFolder = output;
            vm.GenerateQcAsync().GetAwaiter().GetResult();
            if (string.IsNullOrWhiteSpace(vm.QcLog))
                throw new InvalidOperationException("QC project generation failed: " + vm.FooterStatus);
            Console.WriteLine(vm.QcLog);
            return 0;
        }
        finally { Directory.Delete(directory, true); }
    }

    /// <summary>Drag-drop routing and project save/load round-trip of the QC page inputs.</summary>
    private static string CheckUi(string models, string animations, string output)
    {
        void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException("QC UI: " + message); }
        var casts = Directory.GetFiles(models, "*_LOD0.cast", SearchOption.AllDirectories).Where(path => !QcAmmoFiller.IsAmmo(path)).ToArray();
        var hands = casts.Single(path => ModelPartClassifier.Classify(path).Kind == ModelPartKind.ViewHands);
        var directory = Path.Combine(Path.GetTempPath(), "AlchemyStarsQcUi", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new WorkspaceProjectStore();
            var preferences = new ApplicationPreferencesStore(Path.Combine(directory, "settings.json"));
            using var vm = new MainWindowViewModel(new AnimationExportEngine(), store, preferences, new NullPicker());
            vm.DropQcPaths(casts, null);
            Require(vm.QcHandsFile == hands && File.Exists(vm.QcWeaponFile), "auto-detect missed hands or receiver");
            Require(vm.QcAttachments.Count == casts.Length - 2, $"expected {casts.Length - 2} attachments, got {vm.QcAttachments.Count}");
            // Dropping only the receiver finds the same weapon's other exported parts next to it.
            using (var single = new MainWindowViewModel(new AnimationExportEngine(), store, preferences, new NullPicker()))
            {
                single.DropQcPaths([vm.QcWeaponFile], "weapon");
                Require(single.QcAttachments.Count == casts.Length - 2, $"sibling discovery found {single.QcAttachments.Count} of {casts.Length - 2} parts");
            }
            if (casts.Any(path => path.Contains("_mag_", StringComparison.OrdinalIgnoreCase)))
                Console.WriteLine("ammo guess: " + (vm.QcAmmoFile.Length > 0 ? vm.QcAmmoFile : "(none)"));
            vm.FillQcPrintNameAsync().GetAwaiter().GetResult();
            var printName = vm.QcPrintName;
            Console.WriteLine($"print name: {Path.GetFileName(vm.QcWeaponFile)} -> '{printName}'");
            vm.QcPrintName = "Custom Name";
            vm.FillQcPrintNameAsync().GetAwaiter().GetResult();
            Require(vm.QcPrintName == "Custom Name", "auto-fill overwrote a typed display name");
            var clip = Directory.GetFiles(animations, "*.cast")[0];
            vm.DropQcPaths([clip], null);
            Require(vm.QcAnimationsFolder == Path.GetDirectoryName(clip), "animation clip did not set the animations folder");
            vm.DropQcPaths([clip], "loco");
            Require(vm.QcLocomotionFolder == Path.GetDirectoryName(clip), "field drop did not fill locomotion");
            Directory.CreateDirectory(output);
            vm.DropQcPaths([output], "output");
            vm.DropQcPaths([output], "sounds");
            Require(vm.QcSoundsFolder == output, "folder drop did not fill sounds");
            Require(vm.QcOutputFolder == output, "folder drop did not fill output");
            vm.QcTargetIndex = 1;
            vm.QcModelName = "weapons/test/gun";
            var project = Path.Combine(directory, "qc.alchemyproj");
            Require(vm.Workspace.Qc.HandsFile.Length == 0, "Workspace.Qc must only sync on save");
            vm.SaveQcToWorkspace();
            store.Save(vm.Workspace, project);
            vm.NewProject();
            Require(vm.QcHandsFile.Length == 0 && vm.QcAttachments.Count == 0, "new project kept QC inputs");
            vm.LoadProject(project);
            Require(vm.QcHandsFile == hands && vm.QcAttachments.Count == casts.Length - 2 && vm.QcOutputFolder == output
                && vm.QcTargetIndex == 1 && vm.QcModelName == "weapons/test/gun" && vm.QcPrintName == "Custom Name" && vm.QcSoundsFolder == output, "project round-trip lost QC inputs");
            return printName;
        }
        finally { Directory.Delete(directory, true); }
    }

    private sealed class NullPicker : IWorkspaceFilePicker
    {
        public Task<IReadOnlyList<string>> PickFilesAsync(FilePickerPurpose purpose, bool allowMultiple) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<string?> PickProjectDestinationAsync(string? currentPath) => Task.FromResult<string?>(null);
        public Task<string?> PickFolderAsync(string? currentPath) => Task.FromResult<string?>(null);
        public Task<bool> OpenUriAsync(Uri uri) => Task.FromResult(false);
    }

    private static void Check()
    {
        void Is(string? actual, string? expected) { if (actual != expected) throw new InvalidOperationException($"QC mapping: '{actual}' != '{expected}'"); }
        Is(QcProjectGenerator.SequenceName("raise_first"), "draw_first");
        Is(QcProjectGenerator.SequenceName("drop"), "holster");
        Is(QcProjectGenerator.SequenceName("selectsemi_on"), "semi_on");
        Is(QcProjectGenerator.SequenceName("ads_up"), "ads_in");
        Is(QcProjectGenerator.SequenceName("ads_down_settle"), null);
        Is(QcProjectGenerator.SequenceName("branched_empty_reload_01"), null);
        Is(QcProjectGenerator.SequenceName("pose_l"), null);
        var seen = false;
        Is(QcProjectGenerator.EventLine("ps_wfoly_plr_x_reload_01", 3, "reload", ref seen), "{ event 5004 3 \"wfoly_plr_x_reload_01\" }");
        Is(QcProjectGenerator.EventLine("ik_out_start_left_hand", 0, "reload", ref seen), "{ event 9011 0 \"0\" }");
        Is(QcProjectGenerator.EventLine("ik_in_start_right_hand", 9, "reload", ref seen), "{ event 9021 9 \"1\" }");
        Is(QcProjectGenerator.EventLine("reload checkpoint", 30, "reload", ref seen), "{ event 9031 30 \"ResetBullets\" }");
        Is(QcProjectGenerator.EventLine("reload checkpoint", 40, "reload", ref seen), null);
        // Attachment slots: default part from the names, capacity, smag/xmag variant.
        string Order(params string[] tokens) => string.Join(",", QcAttachments.DefaultFirst(tokens, token => token, out var empty)) + (empty ? "|empty" : "");
        Is(Order("barsil", "bar", "bar_hvylong", "bar_long"), "bar,barsil,bar_hvylong,bar_long");
        Is(Order("mag_20_9p", "mag_30_9p", "mag_50_9p"), "mag_30_9p,mag_20_9p,mag_50_9p");
        Is(Order("stockno", "stock", "stock_ass"), "stock,stockno,stock_ass");
        Is(Order("pgrip_aim", "pgrip_ass", "pgrip_tac"), "pgrip_aim,pgrip_ass,pgrip_tac|empty");
        Is(Order("pgrip_aim"), "pgrip_aim");
        Is(QcAttachments.Capacity("mag_50_9p")?.ToString(), "50");
        Is(QcAttachments.Capacity("magazine")?.ToString(), null);
        Is(CodFireSound.Token("vm_jup_jp03_sm_pmike_rec_000_LOD0.cast"), "sm_pmike");
        Is(CodFireSound.Token("vm_ar_akilo47_receiver"), "ar_akilo47");
        Is(QcAttachments.MagVariant(20, 30), "smag");
        Is(QcAttachments.MagVariant(50, 30), "xmag");
        Is(QcAttachments.MagVariant(30, 30), null);
        Is(QcAttachments.VariantOf("wfoly_plr_sm_pmike_inspect_xmag_03"), "xmag");
        Is(QcAttachments.VariantOf("reload_empty_fast_smag"), "smag");
        Is(QcAttachments.VariantOf("wfoly_plr_sm_pmike_inspect_03"), "");
        // 48 kHz PCM16 (Source rejects it) is resampled to 44.1 kHz; 44.1 kHz input is left alone.
        static byte[] Wav(int rate, int frames)
        {
            using var stream = new MemoryStream();
            using var w = new BinaryWriter(stream);
            w.Write("RIFF"u8); w.Write(36 + frames * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(frames * 2);
            for (var i = 0; i < frames; i++) w.Write((short)i);
            w.Flush();
            return stream.ToArray();
        }
        var resampled = CodSoundResolver.Resample(Wav(48000, 4800));
        Is(resampled is null ? null : $"{BitConverter.ToInt32(resampled, 24)} {BitConverter.ToInt32(resampled, 40)}", "44100 8820");
        Is(CodSoundResolver.Resample(Wav(44100, 10)) is null ? "kept" : "resampled", "kept");
        Is(string.Join(' ', CodSoundResolver.Aliases(["{ event 5004 3 \"wfoly_plr_x_01\" }\n{ event 5004 4 \"Viewmodel.Small\" }", "{ event 5004 9 \"wfoly_plr_x_01\" }"])), "wfoly_plr_x_01");
        Is(QcProjectGenerator.Token("vm_jup_jp03_sm_pmike_mag_30_9p_000", "vm_jup_jp03_sm_pmike_rec_000"), "mag_30_9p");
        Is(QcProjectGenerator.Token("vm_jup_jp03_sm_pmike_rec_000", "vm_jup_jp03_sm_pmike_rec_000"), "rec");
        Is(CodFireSound.Token("vm_iw7_ar_m4_rec_000_LOD0.cast"), "ar_m4");
        Is(CodFireSound.Token("viewmodel_iw7_m4_rec_000_LOD0.cast"), "iw7_m4");
        Is(CodFolders.WithoutGame("iw7_reflex01"), "reflex01");

        // Verify SolveCwSightFromPoses round-trips CW 2.5's rotate-then-translate transform.
        var expectedPos = new System.Numerics.Vector3(-2.21f, -4.3f, 0.143f);
        var expectedAngDeg = new System.Numerics.Vector3(0.605f, 1.25f, -0.217f);
        var rad = expectedAngDeg * (MathF.PI / 180f);
        var qTest = System.Numerics.Quaternion.Normalize(
            System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitY, -rad.X)
            * System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitZ, rad.Y)
            * System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitX, rad.Z));
        var tTest = System.Numerics.Vector3.Transform(new System.Numerics.Vector3(expectedPos.Y, -expectedPos.X, expectedPos.Z), qTest);
        var hip = (new System.Numerics.Vector3(10, 2, -1), System.Numerics.Quaternion.Identity);
        var ads = (System.Numerics.Vector3.Transform(hip.Item1, qTest) + tTest, qTest);
        var (solvedPos, solvedAng) = QcProjectGenerator.SolveCwSightFromPoses(hip, ads);
        if (System.Numerics.Vector3.Distance(solvedPos, expectedPos) > 1e-3f || System.Numerics.Vector3.Distance(solvedAng, expectedAngDeg) > 1e-3f)
            throw new InvalidOperationException($"SolveCwSight round-trip mismatch: pos {solvedPos} vs {expectedPos}, ang {solvedAng} vs {expectedAngDeg}");
    }

    public static int RunCw25Synthetic(string outputDir)
    {
        try
        {
            Check();
            var root = Path.GetFullPath(outputDir);
            if (Directory.Exists(root)) Directory.Delete(root, true);
            var srcDir = Path.Combine(root, "_src");
            var modelsDir = Path.Combine(srcDir, "models");
            var animsDir = Path.Combine(srcDir, "anims");
            var attsSrcDir = Path.Combine(srcDir, "pack_src");
            var packOutDir = Path.Combine(root, "cw25_pack");
            var weaponOutDir = Path.Combine(root, "cw25_weapon");
            Directory.CreateDirectory(modelsDir);
            Directory.CreateDirectory(animsDir);
            Directory.CreateDirectory(attsSrcDir);

            // 1. Hands + weapon + parts
            var hands = Path.Combine(modelsDir, "vm_hands_LOD0.cast");
            WriteSyntheticHands(hands);
            var rec = Path.Combine(modelsDir, "vm_iw7_ar_nv4_rec_000_LOD0.cast");
            WriteSyntheticReceiver(rec);
            var barShort = Path.Combine(modelsDir, "vm_iw7_ar_nv4_bar_000_LOD0.cast");
            WriteSyntheticPart(barShort, "tag_barrel_attach", 4f, ("tag_silencer", 8f, 0f, 0f));
            var barLong = Path.Combine(modelsDir, "vm_iw7_ar_nv4_bar_long_000_LOD0.cast");
            WriteSyntheticPart(barLong, "tag_barrel_attach", 6f, ("tag_silencer", 12f, 0f, 0f));
            var mag30 = Path.Combine(modelsDir, "vm_iw7_ar_nv4_mag_30_556_000_LOD0.cast");
            WriteSyntheticPart(mag30, "tag_mag_attach", 2f, ("j_mag1", 0f, 0f, -3f));
            var mag45 = Path.Combine(modelsDir, "vm_iw7_ar_nv4_mag_45_556_000_LOD0.cast");
            WriteSyntheticPart(mag45, "tag_mag_attach", 3f, ("j_mag1", 0f, 0f, -4f));

            // 2. Animations
            WriteSyntheticAnim(Path.Combine(animsDir, "vm_iw7_ar_nv4_idle.cast"), 10, false, null);
            WriteSyntheticAnim(Path.Combine(animsDir, "vm_iw7_ar_nv4_fire.cast"), 6, false, null);
            WriteSyntheticAnim(Path.Combine(animsDir, "vm_iw7_ar_nv4_fire_last.cast"), 6, false, null);
            WriteSyntheticAnim(Path.Combine(animsDir, "vm_iw7_ar_nv4_reload.cast"), 45, false, ("wfoly_plr_ar_nv4_reload_magout", 10));
            WriteSyntheticAnim(Path.Combine(animsDir, "vm_iw7_ar_nv4_reload_empty.cast"), 60, false, ("wfoly_plr_ar_nv4_reload_empty_bolt", 40));
            WriteSyntheticAnim(Path.Combine(animsDir, "vm_iw7_ar_nv4_raise.cast"), 18, false, ("wfoly_plr_ar_nv4_raise", 1));
            WriteSyntheticAnim(Path.Combine(animsDir, "vm_iw7_ar_nv4_drop.cast"), 12, false, null);
            WriteSyntheticAnim(Path.Combine(animsDir, "vm_iw7_ar_nv4_ads_up.cast"), 8, true, null);
            WriteSyntheticAnim(Path.Combine(animsDir, "vm_iw7_ar_nv4_pose_l_gripvert.cast"), 2, false, null, gripPose: true);

            // 3. CoD Attachment Pack (1x reflex, 4x RT scope, silencer, grip)
            var reflexCast = Path.Combine(attsSrcDir, "vm_iw7_reflex01_000_LOD0.cast");
            WriteSyntheticSight(reflexCast, "tag_reflex", optic: false);
            var scopeCast = Path.Combine(attsSrcDir, "vm_iw7_fourx01_000_LOD0.cast");
            WriteSyntheticSight(scopeCast, "tag_scope", optic: true);
            var silencerCast = Path.Combine(attsSrcDir, "vm_iw7_silencer01_000_LOD0.cast");
            WriteSyntheticPart(silencerCast, "tag_silencer", 3f, ("tag_flash_silenced", 3f, 0f, 0f));
            var gripCast = Path.Combine(attsSrcDir, "vm_iw7_grip_vert_01_000_LOD0.cast");
            WriteSyntheticPart(gripCast, "tag_grip_attach", 2f, ("tag_ik_loc_le_foregrip", 0f, 0f, -2f));

            var packResult = QcProjectGenerator.GenerateAttachmentPack(new(
                [reflexCast, scopeCast, silencerCast, gripCast], "", packOutDir, Target: QcTarget.Cw25));
            var weaponResult = QcProjectGenerator.Generate(new(
                [
                    new(hands, ModelPartKind.ViewHands),
                    new(rec, ModelPartKind.Weapon),
                    new(barShort, ModelPartKind.Attachment),
                    new(barLong, ModelPartKind.Attachment),
                    new(mag30, ModelPartKind.Attachment),
                    new(mag45, ModelPartKind.Attachment),
                ],
                animsDir, "", weaponOutDir, Target: QcTarget.Cw25, PrintName: "NV4 Test"));

            static void Req(bool cond, string msg) { if (!cond) throw new InvalidOperationException("cw25-smoke: " + msg); }
            var sharedLua = File.ReadAllText(Path.Combine(weaponOutDir, "lua", "weapons", "cw_iw7_ar_nv4", "shared.lua"));
            var soundsLua = File.ReadAllText(Path.Combine(weaponOutDir, "lua", "weapons", "cw_iw7_ar_nv4", "sh_sounds.lua"));
            var bgLua = File.ReadAllText(Path.Combine(weaponOutDir, "lua", "cw", "shared", "attachments", "cw_iw7_ar_nv4_atts.lua"));
            var reflexLua = File.ReadAllText(Path.Combine(packOutDir, "lua", "cw", "shared", "attachments", "att_cod_iw7_reflex01.lua"));
            var scopeLua = File.ReadAllText(Path.Combine(packOutDir, "lua", "cw", "shared", "attachments", "att_cod_iw7_fourx01.lua"));
            var scopeQc = File.ReadAllText(Path.Combine(packOutDir, "att_cod_iw7_fourx01.qc"));
            var viewQc = File.ReadAllText(weaponResult.ViewModelQc);
            var worldQc = File.ReadAllText(weaponResult.WorldModelQc);

            var baseShellPath = Path.Combine(weaponOutDir, "lua", "weapons", "weapon_cw_cod_base", "shared.lua");
            Req(File.Exists(baseShellPath) && File.ReadAllText(baseShellPath).Contains("SWEP.Base = \"cw_base\"", StringComparison.Ordinal), "missing weapon_cw_cod_base shell");
            Req(sharedLua.Contains("SWEP.Base = \"weapon_cw_cod_base\"", StringComparison.Ordinal), "missing weapon_cw_cod_base parent");
            Req(sharedLua.Contains("SWEP.CodFeatures = {", StringComparison.Ordinal) && !sharedLua.Contains("function SWEP:", StringComparison.Ordinal), "weapon shared.lua must be declarative");
            Req(sharedLua.Contains("SWEP.UseHands = true", StringComparison.Ordinal), "missing UseHands");
            Req(sharedLua.Contains("SWEP.WMUseVMAttachments = true", StringComparison.Ordinal), "missing WMUseVMAttachments");
            Req(!sharedLua.Contains("SWEP.WMAng = Vector(0, 0, 0)", StringComparison.Ordinal), "CW 2.5 WMAng must not be zeroed upside-down");
            Req(sharedLua.Contains("SWEP.SnapToIdlePostReload = false", StringComparison.Ordinal), "CW 2.5 must not snap to idle mid-reload at ReloadTime");
            Req(sharedLua.Contains("SWEP.MuzzleAttachmentName = \"muzzle\"", StringComparison.Ordinal) && sharedLua.Contains("cod_cw25_muzzle.pcf", StringComparison.Ordinal), "CW 2.5 missing muzzle attachment name or PCF");
            Req(File.Exists(Path.Combine(weaponOutDir, "particles", "cod_cw25_muzzle.pcf")), "CW 2.5 missing generated cod_cw25_muzzle.pcf");
            Req(worldQc.Contains("$origin 0 0 0 -90", StringComparison.Ordinal) && worldQc.Contains("anims/w_idle.smd", StringComparison.Ordinal), "CW 2.5 worldQc missing $origin -90 or w_idle.smd");
            Req(sharedLua.Contains("SWEP.SightBGs = {main = 3, regular = 0, none = 1}", StringComparison.Ordinal), "missing SightBGs");
            Req(sharedLua.Contains("att_cod_iw7_reflex01", StringComparison.Ordinal), "missing pack sight in shared.lua");
            Req(sharedLua.Contains("SWEP.CodIw7Reflex01Pos", StringComparison.Ordinal), "missing solved optic pos");
            Req(sharedLua.Contains("SWEP.Primary.Ammo = \"5.56x45MM\"", StringComparison.Ordinal), "wrong ammo type for 5.56 magazine");
            Req(sharedLua.Contains("SWEP.AttachmentPosDependency", StringComparison.Ordinal), "missing AttachmentPosDependency");
            Req(sharedLua.Contains("SWEP.Sounds", StringComparison.Ordinal), "missing SWEP.Sounds");
            Req(bgLua.Contains("bg_iw7_ar_nv4_mag_45_556", StringComparison.Ordinal), "missing bg mag attachment");
            Req(reflexLua.Contains("att.stencilAperture", StringComparison.Ordinal) && reflexLua.Contains("drawSimpleReticle", StringComparison.Ordinal), "missing 1x stencil reticle");
            Req((reflexLua.Contains("cod_attachments/reticles/", StringComparison.Ordinal) || reflexLua.Contains("cw2/reticles/", StringComparison.Ordinal))
                && !reflexLua.Contains("viper/mw/reticles/", StringComparison.Ordinal), "CW 2.5 reflex fallback should use valid CW reticle");
            Req(scopeLua.Contains("CustomizableWeaponry.pipScopeLenses", StringComparison.Ordinal) && scopeLua.Contains("renderTelescopicsRT", StringComparison.Ordinal), "missing PiP scope RT");
            Req((scopeLua.Contains("cod_attachments/reticles/", StringComparison.Ordinal) || scopeLua.Contains("cw2/reticles/", StringComparison.Ordinal))
                && !scopeLua.Contains("viper/mw/reticles/", StringComparison.Ordinal)
                && !scopeLua.Contains("reticle_chevron_clean", StringComparison.Ordinal), "CW 2.5 scope fallback should generate valid reticle instead of missing reticle_chevron_clean");
            Req(scopeQc.Contains("$cdmaterials \"cw2/attachments/lens/\"", StringComparison.Ordinal), "missing CW 2.5 lens cdmaterials");
            Req(!File.Exists(Path.Combine(packOutDir, "att_cod_iw7_fourx01_hide.qc")), "CW 2.5 must not emit MW Base _hide.qc");
            var animsBasicQc = File.ReadAllText(Path.Combine(weaponOutDir, "animations_basic.qc"));
            Req(!viewQc.Contains("$poseparameter", StringComparison.Ordinal), "CW 2.5 must not emit Source $poseparameter delta layers");
            Req(animsBasicQc.Contains("$sequence \"idle_grip\"", StringComparison.Ordinal) && animsBasicQc.Contains("$sequence \"reload_grip\"", StringComparison.Ordinal), "CW 2.5 missing full-sequence baked *_grip sequences");
            Req(!viewQc.Contains("aim_offset", StringComparison.Ordinal) && !viewQc.Contains("sprint_loop", StringComparison.Ordinal), "CW 2.5 QC must omit MWB/ARC9 locomotion layers");
            Req(soundsLua.Length > 0, "empty sh_sounds.lua");

            // 4. Verify CW 2.5 VertexLitGeneric (9lbw specularity cubemaps + emissive) and SurfaceGGX modes.
            var matCastDir = Path.Combine(root, "mat_test");
            var matImgDir = Path.Combine(matCastDir, "_images");
            Directory.CreateDirectory(matImgDir);
            WriteSolidPng(Path.Combine(matImgDir, "test_packed_cs.png"), 120, 120, 120, 200);
            WriteSolidPng(Path.Combine(matImgDir, "test_packed_nog.png"), 210, 128, 220, 128);
            WriteSolidPng(Path.Combine(matImgDir, "test_e.png"), 255, 40, 20, 255);
            var matCast = Path.Combine(matCastDir, "test_mat_LOD0.cast");
            WriteSyntheticMaterialCast(matCast, "test_sight_mat", "_images/test_packed_cs.png", "_images/test_packed_nog.png", "_images/test_e.png");
            var cwMatOut = Path.Combine(root, "mat_cw25_out", "materials", "models", "test");
            var cwLog = CodMaterialConverter.Convert([matCast], cwMatOut, "models/test/", VmtEnvmapStyle.Cw25, 2048, surfaceGgx: false);
            var cwVmt = File.ReadAllText(Path.Combine(cwMatOut, "test_sight_mat.vmt"));
            Req(cwLog.Any(l => l.Contains("+emissive", StringComparison.Ordinal)), "missing +emissive conversion log");
            Req(cwVmt.Contains("\"VertexLitGeneric\"", StringComparison.Ordinal), "CW 2.5 default must use VertexLitGeneric");
            Req(cwVmt.Contains("\"$envmap\" \"cw2/shared/envmaps/specularity_", StringComparison.Ordinal), "CW 2.5 VMT missing bundled specularity envmap");
            Req(cwVmt.Contains("\"$detail\" \"models/test/test_sight_mat_emissive\"", StringComparison.Ordinal), "CW 2.5 VMT missing emissive $detail");
            Req(File.Exists(Path.Combine(cwMatOut, "test_sight_mat_emissive.vtf")), "missing test_sight_mat_emissive.vtf");
            Req(File.Exists(Path.Combine(root, "mat_cw25_out", "materials", "cw2", "shared", "envmaps", "specularity_50.vtf")), "missing bundled specularity_50.vtf");

            var ggxMatOut = Path.Combine(root, "mat_ggx_out", "materials", "models", "test");
            _ = CodMaterialConverter.Convert([matCast], ggxMatOut, "models/test/", VmtEnvmapStyle.Cw25, 2048, surfaceGgx: true);
            var ggxVmt = File.ReadAllText(Path.Combine(ggxMatOut, "test_sight_mat.vmt"));
            Req(ggxVmt.Contains("\"SurfaceGGX\"", StringComparison.Ordinal) && ggxVmt.Contains("\"$model\" \"1\"", StringComparison.Ordinal), "SurfaceGGX VMT invalid");
            Req(ggxVmt.Contains("\"$detail\" \"models/test/test_sight_mat_emissive\"", StringComparison.Ordinal), "SurfaceGGX VMT missing emissive $detail");

            Console.WriteLine($"PASS cw25-smoke: weapon={weaponResult.ViewModelQc}, packQcs={packResult.Qcs.Count}, packLuas={packResult.LuaFiles.Count}");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void WriteSyntheticHands(string path)
    {
        var root = new Cast.NET.CastNode(Cast.NET.CastNodeIdentifier.Root) { Hash = 1 };
        var meta = new Cast.NET.CastNode(Cast.NET.CastNodeIdentifier.Metadata) { Hash = 2, Parent = root };
        meta.AddString("up", "z");
        var model = new Cast.NET.Nodes.ModelNode { Hash = 3, Parent = root };
        var skel = new Cast.NET.Nodes.SkeletonNode { Hash = 4, Parent = model };
        var bones = new (string Name, int Parent, System.Numerics.Vector3 P)[]
        {
            ("tag_origin", -1, System.Numerics.Vector3.Zero),
            ("tag_view", 0, System.Numerics.Vector3.Zero),
            ("tag_camera", 1, System.Numerics.Vector3.Zero),
            ("tag_weapon", 1, new(15f, -3f, -5f)),
            ("j_shoulder_le", 1, new(2f, 10f, -10f)),
            ("j_elbow_le", 4, new(12f, 5f, -5f)),
            ("j_wrist_le", 5, new(12f, -4f, 4f)),
            ("j_shoulder_ri", 1, new(2f, -10f, -10f)),
            ("j_elbow_ri", 7, new(12f, -5f, -5f)),
            ("j_wrist_ri", 8, new(12f, 4f, 4f)),
        };
        ulong h = 10;
        for (var i = 0; i < bones.Length; i++)
        {
            var b = new Cast.NET.Nodes.BoneNode { Hash = h++, Parent = skel };
            b.AddString("n", bones[i].Name);
            b.AddValue("p", bones[i].Parent < 0 ? uint.MaxValue : (uint)bones[i].Parent);
            b.AddValue("lp", bones[i].P);
            b.AddValue("lr", new System.Numerics.Vector4(0, 0, 0, 1));
        }
        var mat = new Cast.NET.Nodes.MaterialNode { Hash = 50, Parent = model };
        mat.AddString("n", "hands_mat");
        mat.AddString("t", "pbr");
        AddBoxMesh(model, 51, 50, 0, new(0, 0, 0), 1f, 1f, 1f);
        Cast.NET.CastWriter.Save(path, root);
    }

    private static void WriteSyntheticReceiver(string path)
    {
        var root = new Cast.NET.CastNode(Cast.NET.CastNodeIdentifier.Root) { Hash = 1 };
        var meta = new Cast.NET.CastNode(Cast.NET.CastNodeIdentifier.Metadata) { Hash = 2, Parent = root };
        meta.AddString("up", "z");
        var model = new Cast.NET.Nodes.ModelNode { Hash = 3, Parent = root };
        var skel = new Cast.NET.Nodes.SkeletonNode { Hash = 4, Parent = model };
        var bones = new (string Name, int Parent, System.Numerics.Vector3 P)[]
        {
            ("tag_weapon", -1, System.Numerics.Vector3.Zero),
            ("tag_weapon_left", 0, new(12f, 0f, -1f)),
            ("tag_ik_loc_le", 0, new(12f, 2f, -1f)),
            ("tag_ik_loc_ri", 0, new(-2f, 0f, -2f)),
            ("tag_sight_on", 0, new(0f, 0f, 3f)),
            ("tag_sight_on2", 0, new(12f, 0f, 3f)),
            ("tag_reflex", 0, new(2f, 0f, 3f)),
            ("tag_scope", 0, new(1f, 0f, 3f)),
            ("tag_barrel_attach", 0, new(6f, 0f, 1f)),
            ("tag_mag_attach", 0, new(4f, 0f, -2f)),
            ("tag_grip_attach", 0, new(12f, 0f, -1f)),
            ("tag_flash", 0, new(18f, 0f, 1f)),
            ("tag_brass", 0, new(3f, -1f, 1f)),
        };
        ulong h = 10;
        for (var i = 0; i < bones.Length; i++)
        {
            var b = new Cast.NET.Nodes.BoneNode { Hash = h++, Parent = skel };
            b.AddString("n", bones[i].Name);
            b.AddValue("p", bones[i].Parent < 0 ? uint.MaxValue : (uint)bones[i].Parent);
            b.AddValue("lp", bones[i].P);
            b.AddValue("lr", new System.Numerics.Vector4(0, 0, 0, 1));
        }
        var mat = new Cast.NET.Nodes.MaterialNode { Hash = 60, Parent = model };
        mat.AddString("n", "rec_mat");
        mat.AddString("t", "pbr");
        AddBoxMesh(model, 61, 60, 0, new(4f, 0, 0), 8f, 1f, 2f);
        AddBoxMesh(model, 62, 60, 4, new(0f, 0, 3f), 1f, 0.5f, 0.5f);
        Cast.NET.CastWriter.Save(path, root);
    }

    private static void WriteSyntheticPart(string path, string rootBone, float lenX, params (string Name, float X, float Y, float Z)[] children)
    {
        var root = new Cast.NET.CastNode(Cast.NET.CastNodeIdentifier.Root) { Hash = 1 };
        var meta = new Cast.NET.CastNode(Cast.NET.CastNodeIdentifier.Metadata) { Hash = 2, Parent = root };
        meta.AddString("up", "z");
        var model = new Cast.NET.Nodes.ModelNode { Hash = 3, Parent = root };
        var skel = new Cast.NET.Nodes.SkeletonNode { Hash = 4, Parent = model };
        var rb = new Cast.NET.Nodes.BoneNode { Hash = 10, Parent = skel };
        rb.AddString("n", rootBone);
        rb.AddValue("p", uint.MaxValue);
        rb.AddValue("lp", System.Numerics.Vector3.Zero);
        rb.AddValue("lr", new System.Numerics.Vector4(0, 0, 0, 1));
        ulong h = 11;
        foreach (var (name, x, y, z) in children)
        {
            var cb = new Cast.NET.Nodes.BoneNode { Hash = h++, Parent = skel };
            cb.AddString("n", name);
            cb.AddValue("p", 0u);
            cb.AddValue("lp", new System.Numerics.Vector3(x, y, z));
            cb.AddValue("lr", new System.Numerics.Vector4(0, 0, 0, 1));
        }
        var mat = new Cast.NET.Nodes.MaterialNode { Hash = 50, Parent = model };
        mat.AddString("n", "part_mat");
        mat.AddString("t", "pbr");
        AddBoxMesh(model, 51, 50, 0, new(lenX * 0.5f, 0, 0), lenX, 1f, 1f);
        Cast.NET.CastWriter.Save(path, root);
    }

    private static void WriteSyntheticSight(string path, string rootBone, bool optic)
    {
        var root = new Cast.NET.CastNode(Cast.NET.CastNodeIdentifier.Root) { Hash = 1 };
        var meta = new Cast.NET.CastNode(Cast.NET.CastNodeIdentifier.Metadata) { Hash = 2, Parent = root };
        meta.AddString("up", "z");
        var model = new Cast.NET.Nodes.ModelNode { Hash = 3, Parent = root };
        var skel = new Cast.NET.Nodes.SkeletonNode { Hash = 4, Parent = model };
        var bones = new (string Name, int Parent, System.Numerics.Vector3 P)[]
        {
            (rootBone, -1, System.Numerics.Vector3.Zero),
            ("tag_reticle_attach", 0, new(0f, 0f, 1.5f)),
            ("tag_lense", 0, new(0f, 0f, 1.5f)),
            ("tag_lense_hide", 0, new(-1.5f, 0f, 1.5f)),
        };
        ulong h = 10;
        for (var i = 0; i < bones.Length; i++)
        {
            var b = new Cast.NET.Nodes.BoneNode { Hash = h++, Parent = skel };
            b.AddString("n", bones[i].Name);
            b.AddValue("p", bones[i].Parent < 0 ? uint.MaxValue : (uint)bones[i].Parent);
            b.AddValue("lp", bones[i].P);
            b.AddValue("lr", new System.Numerics.Vector4(0, 0, 0, 1));
        }
        var bodyMat = new Cast.NET.Nodes.MaterialNode { Hash = 50, Parent = model };
        bodyMat.AddString("n", "sight_body"); bodyMat.AddString("t", "pbr");
        AddBoxMesh(model, 51, 50, 0, new(0, 0, 0.5f), 2f, 1f, 0.5f);
        var lensMat = new Cast.NET.Nodes.MaterialNode { Hash = 52, Parent = model };
        lensMat.AddString("n", "att_lens_glass"); lensMat.AddString("t", "pbr");
        AddBoxMesh(model, 53, 52, 2, new(0, 0, 1.5f), 0.2f, 1.2f, 1.2f);
        if (optic)
        {
            var rtMat = new Cast.NET.Nodes.MaterialNode { Hash = 54, Parent = model };
            rtMat.AddString("n", "ads_scope_lens_1"); rtMat.AddString("t", "pbr");
            AddBoxMesh(model, 55, 54, 3, new(-1.5f, 0, 1.5f), 0.2f, 1.4f, 1.4f);
        }
        Cast.NET.CastWriter.Save(path, root);
    }

    private static void WriteSyntheticAnim(string path, int frames, bool adsPose, (string Note, uint Frame)? note, bool gripPose = false)
    {
        var root = new Cast.NET.CastNode(Cast.NET.CastNodeIdentifier.Root) { Hash = 1 };
        var meta = new Cast.NET.CastNode(Cast.NET.CastNodeIdentifier.Metadata) { Hash = 2, Parent = root };
        meta.AddString("up", "z");
        var anim = new Cast.NET.Nodes.AnimationNode { Hash = 3, Parent = root };
        anim.AddValue("fr", 30f);
        ulong h = 10;
        var keyFrames = Enumerable.Range(0, frames).Select(i => (uint)i).ToList();
        void AddCurve(string bone, string prop, System.Collections.Generic.List<float> vals)
        {
            _ = new Cast.NET.Nodes.CurveNode
            {
                Hash = h++, Parent = anim, NodeName = bone, KeyPropertyName = prop, Mode = "absolute",
                KeyFrameBuffer = new Cast.NET.CastArrayProperty<uint>(keyFrames),
                KeyValueBuffer = new Cast.NET.CastArrayProperty<float>(vals),
            };
        }
        if (adsPose)
        {
            AddCurve("tag_weapon", "tx", Enumerable.Range(0, frames).Select(i => 15f - 2f * i / Math.Max(1, frames - 1)).ToList());
            AddCurve("tag_weapon", "ty", Enumerable.Range(0, frames).Select(i => -3f + 3f * i / Math.Max(1, frames - 1)).ToList());
            AddCurve("tag_weapon", "tz", Enumerable.Range(0, frames).Select(i => -5f + 2f * i / Math.Max(1, frames - 1)).ToList());
        }
        else if (gripPose)
        {
            AddCurve("tag_ik_loc_le", "tx", Enumerable.Repeat(12f, frames).ToList());
            AddCurve("tag_ik_loc_le", "ty", Enumerable.Repeat(1f, frames).ToList());
            AddCurve("tag_ik_loc_le", "tz", Enumerable.Repeat(-2f, frames).ToList());
        }
        else
        {
            AddCurve("j_wrist_ri", "tx", Enumerable.Repeat(12f, frames).ToList());
            AddCurve("j_wrist_ri", "ty", Enumerable.Repeat(4f, frames).ToList());
            AddCurve("j_wrist_ri", "tz", Enumerable.Repeat(4f, frames).ToList());
        }
        if (note is { } n)
        {
            var track = new Cast.NET.Nodes.NotificationTrackNode { Hash = h++, Parent = anim };
            track.AddString("n", n.Note);
            track.Properties["kb"] = new Cast.NET.CastArrayProperty<uint>([n.Frame]);
        }
        Cast.NET.CastWriter.Save(path, root);
    }

    private static void AddBoxMesh(Cast.NET.Nodes.ModelNode model, ulong meshHash, ulong matHash, byte boneIndex, System.Numerics.Vector3 center, float sx, float sy, float sz)
    {
        var hx = sx * 0.5f; var hy = sy * 0.5f; var hz = sz * 0.5f;
        var mesh = new Cast.NET.Nodes.MeshNode { Hash = meshHash, Parent = model };
        mesh.AddValue("m", matHash);
        mesh.AddString("n", $"mesh_{meshHash}");
        mesh.Properties["vp"] = new Cast.NET.CastArrayProperty<System.Numerics.Vector3>([
            center + new System.Numerics.Vector3(-hx, -hy, -hz),
            center + new System.Numerics.Vector3(hx, -hy, -hz),
            center + new System.Numerics.Vector3(hx, hy, -hz),
            center + new System.Numerics.Vector3(-hx, hy, hz),
        ]);
        mesh.Properties["vn"] = new Cast.NET.CastArrayProperty<System.Numerics.Vector3>(Enumerable.Repeat(System.Numerics.Vector3.UnitZ, 4).ToList());
        mesh.Properties["u0"] = new Cast.NET.CastArrayProperty<System.Numerics.Vector2>(Enumerable.Repeat(System.Numerics.Vector2.Zero, 4).ToList());
        mesh.Properties["f"] = new Cast.NET.CastArrayProperty<byte>([0, 1, 2, 0, 2, 3]);
        mesh.Properties["wb"] = new Cast.NET.CastArrayProperty<byte>([boneIndex, boneIndex, boneIndex, boneIndex]);
        mesh.Properties["wv"] = new Cast.NET.CastArrayProperty<float>([1, 1, 1, 1]);
        mesh.AddValue("mi", (byte)1);
    }

    private static void WriteSolidPng(string path, byte r, byte g, byte b, byte a)
    {
        using var bitmap = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(16, 16, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul));
        var bytes = new byte[16 * 16 * 4];
        for (var i = 0; i < bytes.Length; i += 4)
        {
            bytes[i] = r; bytes[i + 1] = g; bytes[i + 2] = b; bytes[i + 3] = a;
        }
        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, bitmap.GetPixels(), bytes.Length);
        using var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        using var fs = File.Create(path);
        data.SaveTo(fs);
    }

    private static void WriteSyntheticMaterialCast(string path, string matName, string albedoRel, string nogRel, string emissiveRel)
    {
        var root = new Cast.NET.CastNode(Cast.NET.CastNodeIdentifier.Root) { Hash = 1 };
        var meta = new Cast.NET.CastNode(Cast.NET.CastNodeIdentifier.Metadata) { Hash = 2, Parent = root };
        meta.AddString("up", "z");
        var model = new Cast.NET.Nodes.ModelNode { Hash = 3, Parent = root };
        var skel = new Cast.NET.Nodes.SkeletonNode { Hash = 4, Parent = model };
        var b = new Cast.NET.Nodes.BoneNode { Hash = 5, Parent = skel };
        b.AddString("n", "tag_origin");
        b.AddValue("p", uint.MaxValue);
        b.AddValue("lp", System.Numerics.Vector3.Zero);
        b.AddValue("lr", new System.Numerics.Vector4(0, 0, 0, 1));
        var mat = new Cast.NET.Nodes.MaterialNode { Hash = 50, Parent = model };
        mat.AddString("n", matName);
        mat.AddString("t", "pbr");
        var fAlb = new Cast.NET.Nodes.FileNode { Hash = 51, Parent = mat }; fAlb.AddString("p", albedoRel);
        var fNog = new Cast.NET.Nodes.FileNode { Hash = 52, Parent = mat }; fNog.AddString("p", nogRel);
        var fEmi = new Cast.NET.Nodes.FileNode { Hash = 53, Parent = mat }; fEmi.AddString("p", emissiveRel);
        mat.AddValue("albedo", 51ul);
        AddBoxMesh(model, 60, 50, 0, System.Numerics.Vector3.Zero, 1f, 1f, 1f);
        Cast.NET.CastWriter.Save(path, root);
    }

    internal static int RunLegacyTurnkeySmoke(
        string weaponArg,
        string? customAddonDir = null,
        bool compile = true,
        bool forceReExtract = false,
        string author = "",
        bool splitByCategory = true,
        string packPrefix = "cw25_iw7")
    {
        var env = LegacyCodTurnkeyService.DetectEnvironment();
        var targetAddon = string.IsNullOrWhiteSpace(customAddonDir)
            ? Path.Combine(Path.GetTempPath(), "cw25_turnkey_smoke", Guid.NewGuid().ToString("N"))
            : Path.GetFullPath(customAddonDir);
        var useTemp = string.IsNullOrWhiteSpace(customAddonDir);
        Directory.CreateDirectory(targetAddon);
        try
        {
            var catalog = LegacyCodTurnkeyService.LoadCatalog(env, targetAddon, splitByCategory: splitByCategory, packPrefix: packPrefix);
            IReadOnlyList<LegacyCodWeaponEntry> targets;
            if (weaponArg.Equals("all-cached", StringComparison.OrdinalIgnoreCase))
            {
                targets = catalog.Where(w => w.IsCached).ToArray();
            }
            else
            {
                var ids = weaponArg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                targets = ids.Select(id => catalog.FirstOrDefault(w => w.WeaponId.Equals(id, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"Weapon '{id}' not found in IW7 catalog.")).ToArray();
            }

            LegacyCodTurnkeyService.BuildSelectedWeaponsAsync(
                targets,
                env,
                targetAddon,
                "CW 2.5 - Infinite Warfare",
                autoCompileToGmod: compile,
                forceReExtract: forceReExtract,
                surfaceGgx: false,
                materialMaxSize: 1024,
                log: line => Console.WriteLine(line),
                deployWithoutCompile: !compile && !useTemp,
                author: author,
                splitByCategory: splitByCategory,
                packPrefix: packPrefix).GetAwaiter().GetResult();

            if (!compile)
            {
                Console.WriteLine($"LEGACY GENERATE DONE ({targets.Count} weapons, not compiled)");
                return 0;
            }
            static void Req(bool cond, string msg) { if (!cond) throw new InvalidOperationException("legacy-turnkey-smoke: " + msg); }
            var gmodBaseModels = @"D:\SteamLibrary\steamapps\common\GarrysMod\garrysmod\models\weapons";
            var (addonsRoot, prefix) = LegacyCodTurnkeyService.ResolveAddonsRootAndPrefix(targetAddon, packPrefix, env);
            var sharedAddon = splitByCategory ? LegacyCodTurnkeyService.GetSharedPackDir(addonsRoot, prefix) : targetAddon;
            foreach (var target in targets)
            {
                var slug = target.Slug;
                var weaponAddon = splitByCategory ? LegacyCodTurnkeyService.GetCategoryPackDir(addonsRoot, prefix, target.SubCategory) : targetAddon;
                Req(File.Exists(Path.Combine(weaponAddon, "models", "weapons", $"v_{slug}.mdl")), $"missing compiled v_{slug}.mdl");
                Req(File.Exists(Path.Combine(weaponAddon, "models", "weapons", $"w_{slug}.mdl")), $"missing compiled w_{slug}.mdl");
                var sharedLua = File.ReadAllText(Path.Combine(weaponAddon, "lua", "weapons", $"cw_{slug}", "shared.lua"));
                var soundsLua = File.ReadAllText(Path.Combine(weaponAddon, "lua", "weapons", $"cw_{slug}", "sh_sounds.lua"));
                Req(sharedLua.Contains("SWEP.Base = \"weapon_cw_cod_base\"", StringComparison.Ordinal), $"{slug}: shared.lua missing weapon_cw_cod_base");
                Req(!sharedLua.Contains("function SWEP:", StringComparison.Ordinal), $"{slug}: shared.lua must not contain inline SWEP methods");
                Req(soundsLua.Length > 0, $"{slug}: empty sh_sounds.lua");
                var srcSoundsDir = Path.Combine(env.ExportsIw7Dir, "auto_cache", target.WeaponId, "sounds");
                var hasSourceFireWav = Directory.Exists(srcSoundsDir)
                    && Directory.GetFiles(srcSoundsDir, "*fire*.wav", SearchOption.AllDirectories).Length > 0;
                if (hasSourceFireWav || Directory.Exists(Path.Combine(env.ExportsIw7Dir, "nv4_sounds")) && slug == "iw7_nv4")
                {
                    Req(soundsLua.Contains("addFireSound", StringComparison.Ordinal), $"{slug}: sh_sounds.lua missing addFireSound");
                    Req(Directory.Exists(Path.Combine(weaponAddon, "sound", "weapons", slug))
                        && Directory.GetFiles(Path.Combine(weaponAddon, "sound", "weapons", slug), "*.wav").Length > 0, $"{slug}: missing weapon .wav files");
                }
                if (splitByCategory)
                {
                    Req(File.Exists(Path.Combine(weaponAddon, "addon.json")), $"{slug}: missing addon.json in {weaponAddon}");
                    Req(!Directory.Exists(Path.Combine(weaponAddon, "models", "cod_attachments")), $"{slug}: leaked cod_attachments models into category pack");
                    Req(!Directory.Exists(Path.Combine(weaponAddon, "materials", "cod_attachments")), $"{slug}: leaked cod_attachments materials into category pack");
                    Req(!Directory.Exists(Path.Combine(weaponAddon, "particles")), $"{slug}: leaked particles/ into category pack");
                    Req(!Directory.Exists(Path.Combine(weaponAddon, "materials", "effects")), $"{slug}: leaked materials/effects/ into category pack");
                    Req(!Directory.Exists(Path.Combine(weaponAddon, "materials", "cw2")), $"{slug}: leaked materials/cw2/ into category pack");
                    Req(File.Exists(Path.Combine(weaponAddon, "lua", "weapons", "weapon_cw_cod_base", "shared.lua")), $"{slug}: missing weapon_cw_cod_base/shared.lua");
                    Req(File.Exists(Path.Combine(weaponAddon, "lua", "autorun", Cw25Runtime.FileName)), $"{slug}: missing {Cw25Runtime.FileName}");
                }
                Req(!File.Exists(Path.Combine(gmodBaseModels, $"v_{slug}.mdl")), $"{slug}: stray model leaked into garrysmod/models");
            }
            if (splitByCategory)
                Req(File.Exists(Path.Combine(sharedAddon, "addon.json")), "missing shared addon.json");
            Req(File.Exists(Path.Combine(sharedAddon, "lua", "weapons", "weapon_cw_cod_base", "shared.lua")), "missing deployed weapon_cw_cod_base/shared.lua");
            Req(File.Exists(Path.Combine(sharedAddon, "lua", "autorun", Cw25Runtime.FileName)), $"missing deployed {Cw25Runtime.FileName}");
            Req(Directory.GetFiles(Path.Combine(sharedAddon, "models", "cod_attachments"), "att_cod_*.mdl").Length > 0, "missing compiled att_cod_*.mdl");
            Req(File.Exists(Path.Combine(sharedAddon, "particles", "cod_cw25_muzzle.pcf")), "missing cod_cw25_muzzle.pcf");

            Console.WriteLine($"LEGACY TURNKEY SMOKE PASS ({targets.Count} weapons, split={splitByCategory})");
            return 0;
        }
        finally
        {
            if (useTemp)
            {
                try { if (Directory.Exists(targetAddon)) Directory.Delete(targetAddon, recursive: true); }
                catch { }
            }
        }
    }
}
