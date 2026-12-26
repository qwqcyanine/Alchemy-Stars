using System.Numerics;
using System.Text;
using AlchemyStars.Engine;
using Cast.NET;
using Cast.NET.Nodes;
using MoonSharp.Interpreter;

namespace AlchemyStars.MwBaseRegression;

internal static class Program
{
    private static int passed;
    private static int failed;

    private static int Main()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "AlchemyStarsMwBaseReg_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempRoot);
        try
        {
            Run("assault rifle: defaults, mwb_shell_eject & Lua syntax", () =>
            {
                var outDir = Path.Combine(tempRoot, "ar_basic");
                var luaRoot = MwBaseLua.Write(outDir, new MwBaseWeapon(
                    Name: "ar_mike4",
                    ViewModel: "models/viper/mw/weapons/v_mike4.mdl",
                    WorldModel: "models/viper/mw/weapons/w_mike4.mdl",
                    AttachmentModels: "models/viper/mw/attachments/mike4/",
                    Groups: [],
                    Sequences: BaseSequences(),
                    GripLayers: ["grip_vert_offset", "grip_ang_offset"],
                    PrintName: "M4A1",
                    Mounts: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "tag_reflex", "tag_silencer", "tag_laser_attach", "tag_grip_attach" }));

                var swep = Path.Combine(luaRoot, "weapons", "mg_ar_mike4");
                var shared = ReadAndParse(Path.Combine(swep, "shared.lua"));
                ReadAndParse(Path.Combine(swep, "animations.lua"));
                var cust = ReadAndParse(Path.Combine(swep, "customization.lua"));

                Check(shared.Contains("[\"Ejection\"] = \"mwb_shell_eject\"", StringComparison.Ordinal), "Expected mwb_shell_eject");
                Check(shared.Contains("SWEP.Primary.Ammo = \"Ar2\"", StringComparison.Ordinal), "Expected AR2 ammo");
                Check(shared.Contains("[\"MuzzleFlash\"] = \"mwb_muzzle_ar_1\"", StringComparison.Ordinal), "Expected AR muzzle flash");
                Check(shared.Contains("SWEP.Shell = \"mwb_shelleject_556\"", StringComparison.Ordinal), "Expected 556 shell");
                Check(shared.Contains("Atmo_AR2.Outside", StringComparison.Ordinal), "Expected Atmo_AR2 reverb");
                Check(shared.Contains("SWEP.SubCategory = \"Assault Rifles\"", StringComparison.Ordinal), "Expected Assault Rifles subcategory");
                Check(cust.Contains("mw_utils.LoadInjectors(SWEP)", StringComparison.Ordinal), "Missing LoadInjectors");
                Check(!File.Exists(Path.Combine(swep, "akimbo.lua")), "Basic AR must not emit akimbo.lua");
            });

            Run("assault rifle: UBGL + Masterkey + GL_Reload_Fast + barrel exclusions", () =>
            {
                var outDir = Path.Combine(tempRoot, "ar_ubgl");
                var seqs = BaseSequences()
                    .Concat(new (string, int, int?)[]
                    {
                        ("gl_idle", 30, null), ("gl_to_gl", 13, null), ("gl_to_idle", 13, null),
                        ("gl_draw", 16, null), ("gl_holster", 16, null), ("gl_fire", 10, null),
                        ("gl_ads_up", 9, null), ("gl_ads_down", 9, null),
                        ("gl_reload", 78, 50), ("gl_reload_fast", 54, 34),
                        ("gl_inspect", 155, null), ("gl_melee", 18, null), ("gl_melee_hit", 9, null),
                        ("gl_sprint_in", 10, null), ("gl_sprint_out", 9, null),
                        ("mk01_idle", 30, null), ("mk01_to_mk01", 13, null), ("mk01_to_idle", 13, null),
                        ("mk01_draw", 16, null), ("mk01_holster", 18, null),
                        ("mk01_fire", 25, null), ("mk01_fire_ads", 25, null),
                        ("mk01_ads_up", 9, null), ("mk01_ads_down", 9, null),
                        ("mk01_reload_start", 28, null), ("mk01_reload_loop", 23, 13), ("mk01_reload_end", 20, null),
                    }).ToArray();

                var mounts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    { "tag_reflex", "tag_silencer", "tag_grip_attach", "tag_grenade_launcher", "tag_shtgn_attach" };
                var barrelMounts = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    ["barrel"] = new(StringComparer.OrdinalIgnoreCase) { "tag_silencer", "tag_grip_attach", "tag_grenade_launcher", "tag_shtgn_attach" },
                    ["barshort"] = new(StringComparer.OrdinalIgnoreCase) { "tag_silencer" },
                };

                var luaRoot = MwBaseLua.Write(outDir, new MwBaseWeapon(
                    Name: "ar_mike4_ub",
                    ViewModel: "models/viper/mw/weapons/v_mike4.mdl",
                    WorldModel: "models/viper/mw/weapons/w_mike4.mdl",
                    AttachmentModels: "models/viper/mw/attachments/mike4/",
                    Groups: [[("barrel", "tag_barrel_attach"), ("barshort", "tag_barrel_attach")]],
                    Sequences: seqs,
                    GripLayers: ["grip_vert_offset", "grip_gl_offset", "grip_mk01_offset"],
                    PrintName: "M4A1 UBGL",
                    Mounts: mounts,
                    BarrelMounts: barrelMounts,
                    UnderbarrelGlStyle: "mike203"));

                var swep = Path.Combine(luaRoot, "weapons", "mg_ar_mike4_ub");
                var shared = ReadAndParse(Path.Combine(swep, "shared.lua"));
                var anims = ReadAndParse(Path.Combine(swep, "animations.lua"));
                var cust = ReadAndParse(Path.Combine(swep, "customization.lua"));

                Check(shared.Contains("\"grip_gl_offset\"", StringComparison.Ordinal) && shared.Contains("\"grip_mk01_offset\"", StringComparison.Ordinal),
                    "Missing grip_gl_offset / grip_mk01_offset in GripPoseParameters");
                Check(anims.Contains("[\"Underbarrel_Idle\"]", StringComparison.Ordinal), "Missing Underbarrel_Idle");
                Check(anims.Contains("[\"GL_On\"]", StringComparison.Ordinal) && anims.Contains("\"gl_to_gl\"", StringComparison.Ordinal), "Missing GL_On -> gl_to_gl");
                Check(anims.Contains("[\"GL_Off\"]", StringComparison.Ordinal) && anims.Contains("NextSequence = \"Idle\"", StringComparison.Ordinal), "Missing GL_Off");
                Check(anims.Contains("[\"GL_Reload_Fast\"]", StringComparison.Ordinal), "Missing GL_Reload_Fast");
                Check(anims.Contains("[\"GL_Ads_In\"]", StringComparison.Ordinal) && anims.Contains("MW_ADS.Up", StringComparison.Ordinal), "Missing GL_Ads_In / MW_ADS.Up");
                Check(anims.Contains("[\"MK01_Reload_Start\"]", StringComparison.Ordinal) && anims.Contains("[\"MK01_Reload_Loop\"]", StringComparison.Ordinal) && anims.Contains("[\"MK01_Reload_End\"]", StringComparison.Ordinal),
                    "Missing MK01 segmented reload anims");

                var sohFile = Path.Combine(luaRoot, "weapons", "mg_base", "modules", "attachmentss", "ar_mike4_ub", "perks", "mg_ar_mike4_ub_perk_soh.lua");
                var soh = ReadAndParse(sohFile);
                Check(soh.Contains("weapon.Animations.GL_Reload = weapon.Animations.GL_Reload_Fast", StringComparison.Ordinal), "SOH missing GL_Reload_Fast swap");

                foreach (var ub in new[]
                {
                    "att_vm_ubgl_mike203", "att_vm_ubgl_mike203_incendiary", "att_vm_ubgl_mike203_smoke",
                    "att_vm_ubgl_mike203_flash", "att_vm_ubgl_mike203_concussive", "att_vm_ubgl_mike203_recon",
                    "att_vm_ubsh_masterkey01",
                })
                    Check(cust.Contains($"\"{ub}\"", StringComparison.Ordinal), $"Missing underbarrel attachment: {ub}");

                var barShortFile = Path.Combine(luaRoot, "weapons", "mg_base", "modules", "attachmentss", "ar_mike4_ub", "barrels", "mg_ar_mike4_ub_barshort.lua");
                var barShort = ReadAndParse(barShortFile);
                Check(barShort.Contains("\"Underbarrels\"", StringComparison.Ordinal), "Short barrel must exclude Underbarrels");
            });

            Run("pistol: AkimboConfig + att_perk_akimbo + pistol pool + tag_pistol_offset", () =>
            {
                var outDir = Path.Combine(tempRoot, "pi_glock");
                var akAnims = new Dictionary<string, (string SourceKey, string[] Sequences, int Frames, float Fps, int? MagFrame)>(StringComparer.Ordinal)
                {
                    ["Idle"] = ("Idle", ["idle"], 1, 30f, null),
                    ["Akimbo_Reload"] = ("Reload", ["reload"], 83, 30f, 59),
                    ["Fire"] = ("Fire", ["fire"], 26, 60f, null),
                };
                var luaRoot = MwBaseLua.Write(outDir, new MwBaseWeapon(
                    Name: "pi_golf21",
                    ViewModel: "models/viper/mw/weapons/v_glock.mdl",
                    WorldModel: "models/viper/mw/weapons/w_glock.mdl",
                    AttachmentModels: "models/viper/mw/attachments/glock/",
                    Groups: [],
                    Sequences: BaseSequences(),
                    GripLayers: [],
                    PrintName: "X16",
                    Mounts: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "tag_reflex", "tag_silencer", "tag_laser_attach", "tag_pistol_offset" },
                    Akimbo: new MwBaseAkimboSpec(
                        "models/viper/mw/weapons/v_golf21_akimbo_r.mdl",
                        "models/viper/mw/weapons/v_golf21_akimbo_l.mdl",
                        "models/viper/mw/weapons/w_glock_akimbo_l.mdl",
                        Animations: akAnims)));

                var swep = Path.Combine(luaRoot, "weapons", "mg_pi_golf21");
                var shared = ReadAndParse(Path.Combine(swep, "shared.lua"));
                var akimbo = ReadAndParse(Path.Combine(swep, "akimbo.lua"));
                var cust = ReadAndParse(Path.Combine(swep, "customization.lua"));

                Check(shared.Contains("SWEP.SubCategory = \"Pistols\"", StringComparison.Ordinal), "Expected Pistols subcategory");
                Check(shared.Contains("SWEP.Slot = 1", StringComparison.Ordinal), "Expected Slot = 1");
                Check(shared.Contains("SWEP.HoldType = \"Pistol\"", StringComparison.Ordinal), "Expected Pistol HoldType");
                Check(shared.Contains("[\"MuzzleFlash\"] = \"mwb_muzzle_pl_0\"", StringComparison.Ordinal), "Expected pistol muzzle flash");
                Check(shared.Contains("Bone = \"tag_pistol_offset\"", StringComparison.Ordinal), "Expected tag_pistol_offset worldmodel bone");
                Check(shared.Contains("include(\"akimbo.lua\")", StringComparison.Ordinal), "Missing include(\"akimbo.lua\")");

                Check(akimbo.Contains("SWEP.AkimboConfig = {", StringComparison.Ordinal), "Missing SWEP.AkimboConfig");
                Check(akimbo.Contains("AdditiveSequence = \"akimbo_additive_v3\"", StringComparison.Ordinal), "Missing additive sequence");
                Check(akimbo.Contains("w_glock_akimbo_l.mdl", StringComparison.Ordinal), "Missing left worldmodel");
                Check(akimbo.Contains("Akimbo_Reload = {\"Reload\", {\"reload\"}", StringComparison.Ordinal), "Missing Akimbo_Reload mapping");

                Check(cust.Contains("\"att_perk_akimbo\"", StringComparison.Ordinal), "Missing att_perk_akimbo");
                Check(cust.Contains("\"att_vm_minireddot01\"", StringComparison.Ordinal), "Expected pistol optic");
                Check(cust.Contains("\"att_vm_silencer01_pstl\"", StringComparison.Ordinal), "Expected pistol suppressor");
                Check(cust.Contains("\"att_vm_laser01_pstl\"", StringComparison.Ordinal), "Expected pistol laser");
                Check(!cust.Contains("\"att_vm_holo_west01\"", StringComparison.Ordinal), "Pistol must not receive rifle holo sight");
            });

            Run("akimbo guard: Reload_Loop disables Akimbo & att_perk_akimbo", () =>
            {
                var outDir = Path.Combine(tempRoot, "pi_reload_loop");
                var seqs = BaseSequences().Append(("reload_loop", 20, 12)).ToArray();
                var luaRoot = MwBaseLua.Write(outDir, new MwBaseWeapon(
                    Name: "pi_guard",
                    ViewModel: "models/v.mdl",
                    WorldModel: "models/w.mdl",
                    AttachmentModels: "models/att/",
                    Groups: [],
                    Sequences: seqs,
                    GripLayers: [],
                    Akimbo: new MwBaseAkimboSpec("models/r.mdl", "models/l.mdl")));

                var swep = Path.Combine(luaRoot, "weapons", "mg_pi_guard");
                var shared = ReadAndParse(Path.Combine(swep, "shared.lua"));
                var cust = ReadAndParse(Path.Combine(swep, "customization.lua"));
                Check(!File.Exists(Path.Combine(swep, "akimbo.lua")), "Must not emit akimbo.lua when Reload_Loop exists");
                Check(!shared.Contains("include(\"akimbo.lua\")", StringComparison.Ordinal), "Must not include akimbo.lua");
                Check(!cust.Contains("att_perk_akimbo", StringComparison.Ordinal), "Must not offer att_perk_akimbo");
            });

            Run("shotgun/sniper/smg defaults + segmented reload + TPIK config", () =>
            {
                var outDir = Path.Combine(tempRoot, "sh_tpik");
                var seqs = BaseSequences().Concat([("reload_start", 18, null), ("reload_loop", 20, 10), ("reload_end", 16, null)]).ToArray();
                var luaRoot = MwBaseLua.Write(outDir, new MwBaseWeapon(
                    Name: "sh_romeo",
                    ViewModel: "models/v.mdl",
                    WorldModel: "models/w.mdl",
                    AttachmentModels: "models/att/",
                    Groups: [],
                    Sequences: seqs,
                    GripLayers: [],
                    Tpik: new MwBaseTpikConfig(NoTpik: false, NoLeftHand: false, ForceLeftHand: true, PropDist: 22f)));

                var swep = Path.Combine(luaRoot, "weapons", "mg_sh_romeo");
                var shared = ReadAndParse(Path.Combine(swep, "shared.lua"));
                var anims = ReadAndParse(Path.Combine(swep, "animations.lua"));
                Check(shared.Contains("SWEP.HoldType = \"Shotgun\"", StringComparison.Ordinal), "Expected Shotgun holdtype");
                Check(shared.Contains("SWEP.Primary.Ammo = \"Buckshot\"", StringComparison.Ordinal), "Expected Buckshot ammo");
                Check(shared.Contains("SWEP.Shell = \"mwb_shelleject_12g\"", StringComparison.Ordinal), "Expected 12g shell");
                Check(shared.Contains("SWEP.TPIK = {", StringComparison.Ordinal) && shared.Contains("ForceLeftHand = true", StringComparison.Ordinal) && shared.Contains("PropDist = 22", StringComparison.Ordinal),
                    "Missing SWEP.TPIK fields");
                Check(anims.Contains("[\"Reload_Start\"]", StringComparison.Ordinal) && anims.Contains("[\"Reload_Loop\"]", StringComparison.Ordinal) && anims.Contains("[\"Reload_End\"]", StringComparison.Ordinal),
                    "Missing segmented reload animations");
                Check(MwBaseLua.SubCategoryOf("sn_alpha") == "Sniper Rifles", "sn_ -> Sniper Rifles");
                Check(MwBaseLua.SubCategoryOf("sm_mp5") == "Submachine Guns", "sm_ -> Submachine Guns");
                Check(MwBaseLua.SubCategoryOf("pi_glock") == "Pistols", "pi_ -> Pistols");
            });

            Run("QcProjectGenerator.SequenceName: GL & MK01 aliases", () =>
            {
                Check(QcProjectGenerator.SequenceName("gl_togrenade") == "gl_to_gl", "gl_togrenade -> gl_to_gl");
                Check(QcProjectGenerator.SequenceName("gl_fromgrenade") == "gl_to_idle", "gl_fromgrenade -> gl_to_idle");
                Check(QcProjectGenerator.SequenceName("gl_raise") == "gl_draw", "gl_raise -> gl_draw");
                Check(QcProjectGenerator.SequenceName("gl_drop") == "gl_holster", "gl_drop -> gl_holster");
                Check(QcProjectGenerator.SequenceName("gl_ads_up") == "gl_ads_up", "gl_ads_up preserved");
                Check(QcProjectGenerator.SequenceName("gl_ads_down") == "gl_ads_down", "gl_ads_down preserved");
                Check(QcProjectGenerator.SequenceName("gl_reload_fast") == "gl_reload_fast", "gl_reload_fast");
                Check(QcProjectGenerator.SequenceName("mk01_fire") == "mk01_fire", "mk01_fire");
                Check(QcProjectGenerator.SequenceName("mk01_reload_start") == "mk01_reload_start", "mk01_reload_start");
                Check(QcProjectGenerator.SequenceName("mk01_reload_loop") == "mk01_reload_loop", "mk01_reload_loop");
                Check(QcProjectGenerator.SequenceName("mk01_reload_end") == "mk01_reload_end", "mk01_reload_end");
            });

            Run("DetectMwBaseAkimbo: recognizes MW2023 akimbo_r_* and akimbo_l_* clips", () =>
            {
                var tyrDir = @"D:\Call_of_Duty_Tools\exports_mw3\tyr\animations";
                if (!Directory.Exists(tyrDir))
                {
                    Console.WriteLine("    (skipped live TYR anim check — folder absent)");
                    return;
                }
                var clips = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in Directory.GetFiles(tyrDir, "jup_vm_p14_pi_rsierra12_*.cast"))
                {
                    var stem = Path.GetFileNameWithoutExtension(file);
                    clips[stem["jup_vm_p14_pi_rsierra12_".Length..]] = file;
                }
                var spec = QcProjectGenerator.DetectMwBaseAkimbo("weapons/mw3/pi_rsierra12/", "pi_rsierra12", clips, ["idle", "fire"]);
                Check(spec is not null, "Expected DetectMwBaseAkimbo to return spec for MW2023 TYR clips");
                Check(spec!.RightViewModel == "models/weapons/mw3/pi_rsierra12/v_pi_rsierra12_akimbo_r.mdl", "Wrong RightViewModel");
                Check(spec.LeftViewModel == "models/weapons/mw3/pi_rsierra12/v_pi_rsierra12_akimbo_l.mdl", "Wrong LeftViewModel");
                Check(spec.LeftWorldModel == "models/weapons/mw3/pi_rsierra12/w_pi_rsierra12_akimbo_l.mdl", "Wrong LeftWorldModel");
                Check(spec.AdditiveSequence == "akimbo_additive_v3", "Wrong AdditiveSequence");
                Check(spec.Animations is not null && spec.Animations.ContainsKey("Idle") && spec.Animations.ContainsKey("Fire") && spec.Animations.ContainsKey("Akimbo_Reload"),
                    "Expected Idle, Fire, and Akimbo_Reload in akimbo spec");
                Check(spec.Animations!["Fire"].Sequences[0] == "fire", "Expected compiled sequence name 'fire'");
                Check(spec.Animations["Akimbo_Reload"].Sequences[0] == "reload", "Expected compiled sequence name 'reload'");
                Check(spec.Animations.ContainsKey("Akimbo_Reload_Empty") && spec.Animations["Akimbo_Reload_Empty"].Sequences[0] == "reload",
                    "Expected Akimbo_Reload_Empty fallback to 'reload'");
                Check(spec.Animations.ContainsKey("Akimbo_Reload_Fast") && spec.Animations.ContainsKey("Akimbo_Reload_Empty_Fast"),
                    "Expected Akimbo_Reload_Fast and Akimbo_Reload_Empty_Fast in akimbo spec");
            });

            Run("revolver: numbered reload aliasing, idle-first QC ordering & empty reload fallback", () =>
            {
                // Unconditional MwBaseLua fallback test when only reload + reload_fast exist
                var luaOut = Path.Combine(tempRoot, "rev_lua");
                var seqsNoEmpty = new (string, int, int?)[]
                {
                    ("idle", 1, null), ("draw", 20, null), ("holster", 12, null),
                    ("fire", 15, null), ("reload", 138, 90), ("reload_fast", 103, 66),
                };
                var luaRoot = MwBaseLua.Write(luaOut, new MwBaseWeapon(
                    Name: "pi_rev_test",
                    ViewModel: "models/v.mdl",
                    WorldModel: "models/w.mdl",
                    AttachmentModels: "models/att/",
                    Groups: [],
                    Sequences: seqsNoEmpty,
                    GripLayers: []));
                var animLua = ReadAndParse(Path.Combine(luaRoot, "weapons", "mg_pi_rev_test", "animations.lua"));
                Check(animLua.Contains("[\"Reload\"]", StringComparison.Ordinal), "Missing Reload");
                Check(animLua.Contains("[\"Reload_Empty\"]", StringComparison.Ordinal), "Missing Reload_Empty fallback");
                Check(animLua.Contains("[\"Reload_Fast\"]", StringComparison.Ordinal), "Missing Reload_Fast");
                Check(animLua.Contains("[\"Reload_Empty_Fast\"]", StringComparison.Ordinal), "Missing Reload_Empty_Fast fallback");

                // End-to-end QcProjectGenerator test with numbered revolver reloads (reload_1, reload_5, reload_5_fast)
                var tyrRoot = @"D:\Call_of_Duty_Tools\exports_mw3\tyr";
                var handsCast = Path.Combine(tyrRoot, "models", "viewhands_mp_base_iw8", "viewhands_mp_base_iw8_LOD0.cast");
                var recCast = Path.Combine(tyrRoot, "models", "vm_jup_jp14_pi_rsierra12_rec_000", "vm_jup_jp14_pi_rsierra12_rec_000_LOD0.cast");
                var animSrc = Path.Combine(tyrRoot, "vm_animations");
                if (!File.Exists(handsCast) || !File.Exists(recCast) || !Directory.Exists(animSrc))
                {
                    Console.WriteLine("    (skipped live TYR revolver QC check — assets absent)");
                    return;
                }
                var animTmp = Path.Combine(tempRoot, "rev_anims");
                Directory.CreateDirectory(animTmp);
                foreach (var clip in new[]
                {
                    "idle", "drop", "raise", "fire", "reload_1", "reload_5", "reload_5_fast",
                    "walk_loop", "jog_loop", "jog_offset_additive", "sprint_loop", "sprint_offset_additive",
                    "walk_to_sprint", "sprint_to_walk", "jog_to_walk",
                    "walk_to_super_sprint", "super_sprint_to_walk", "super_sprint_loop",
                    "akimbo_r_idle", "akimbo_r_reload", "akimbo_r_inspect",
                    "akimbo_l_idle", "akimbo_l_reload", "akimbo_l_inspect",
                })
                {
                    var src = Path.Combine(animSrc, $"jup_vm_p14_pi_rsierra12_{clip}.cast");
                    if (File.Exists(src)) File.Copy(src, Path.Combine(animTmp, Path.GetFileName(src)));
                }
                foreach (var addClip in new[] { "walk_loop", "jog_offset_additive", "walk_to_sprint", "walk_to_super_sprint", "super_sprint_to_walk" })
                    Check(QcProjectGenerator.IsAdditiveClip(Path.Combine(animTmp, $"jup_vm_p14_pi_rsierra12_{addClip}.cast")),
                        $"Expected IsAdditiveClip == true for {addClip}");
                foreach (var fullClip in new[] { "idle", "fire", "akimbo_r_idle" })
                    Check(!QcProjectGenerator.IsAdditiveClip(Path.Combine(animTmp, $"jup_vm_p14_pi_rsierra12_{fullClip}.cast")),
                        $"Expected IsAdditiveClip == false for {fullClip}");
                var qcOut = Path.Combine(tempRoot, "rev_qc");
                var res = QcProjectGenerator.Generate(new QcProjectRequest(
                    Parts: [new(handsCast, ModelPartKind.ViewHands), new(recCast, ModelPartKind.Weapon)],
                    AnimationDirectory: animTmp,
                    LocomotionDirectory: "",
                    OutputDirectory: qcOut,
                    ModelPath: "weapons/test/pi_rev",
                    MaterialsPath: "models/weapons/test/pi_rev/",
                    Target: QcTarget.MwBase,
                    ConvertMaterials: false,
                    MwLayout: QcMwLayout.Official,
                    PrintName: "RevTest"));
                var basicQc = File.ReadAllText(Path.Combine(qcOut, "animations_basic.qc"));
                int idlePos = basicQc.IndexOf("$sequence \"idle\"", StringComparison.Ordinal);
                int holsterPos = basicQc.IndexOf("$sequence \"holster\"", StringComparison.Ordinal);
                Check(idlePos >= 0 && holsterPos > idlePos, $"Expected $sequence \"idle\" before \"holster\" (idle={idlePos}, holster={holsterPos})");
                Check(basicQc.Contains("$sequence \"reload\"", StringComparison.Ordinal), "Missing $sequence \"reload\"");
                Check(basicQc.Contains("$sequence \"reload_fast\"", StringComparison.Ordinal), "Missing $sequence \"reload_fast\"");
                Check(!basicQc.Contains("event 6001", StringComparison.Ordinal), "Revolver single-wield fire must not emit event 6001 shell_eject");
                var swepDir = Path.Combine(res.LuaDirectory!, "weapons", "mg_pi_rev");
                var revShared = ReadAndParse(Path.Combine(swepDir, "shared.lua"));
                Check(!revShared.Contains("[\"Ejection\"]", StringComparison.Ordinal), "Revolver shared.lua must omit ParticleEffects.Ejection");
                var genAnims = ReadAndParse(Path.Combine(swepDir, "animations.lua"));
                var genAkimbo = ReadAndParse(Path.Combine(swepDir, "akimbo.lua"));
                foreach (var k in new[] { "[\"Reload\"]", "[\"Reload_Empty\"]", "[\"Reload_Fast\"]", "[\"Reload_Empty_Fast\"]" })
                    Check(genAnims.Contains(k, StringComparison.Ordinal), $"Missing {k} in generated animations.lua");
                Check(genAkimbo.Contains("Akimbo_Reload = {\"Reload\", {\"reload\"}", StringComparison.Ordinal), "Missing Akimbo_Reload in akimbo.lua");
                Check(genAkimbo.Contains("Akimbo_Reload_Empty = {\"Reload_Empty\", {\"reload\"}", StringComparison.Ordinal), "Missing Akimbo_Reload_Empty fallback in akimbo.lua");

                var akimboRQc = File.ReadAllText(Path.Combine(qcOut, "weapon_akimbo_r.qc"));
                var akimboLQc = File.ReadAllText(Path.Combine(qcOut, "weapon_akimbo_l.qc"));
                var akimboRAnims = File.ReadAllText(Path.Combine(qcOut, "animations_akimbo_r.qc"));
                var akimboLAnims = File.ReadAllText(Path.Combine(qcOut, "animations_akimbo_l.qc"));

                Check(akimboRQc.Contains("$include \"bones_chands.qci\"", StringComparison.Ordinal) && akimboRQc.Contains("$include \"bones_mwrig.qci\"", StringComparison.Ordinal),
                    "weapon_akimbo_r.qc must include standard official bones_chands.qci and bones_mwrig.qci");
                Check(!akimboRQc.Contains("bones_chands_akimbo_", StringComparison.Ordinal) && !akimboRQc.Contains("bones_mwrig_akimbo_", StringComparison.Ordinal),
                    "weapon_akimbo_r.qc must not reference custom side-filtered bone QCI files");
                Check(!akimboRQc.Contains("animations_delta.qc", StringComparison.Ordinal), "weapon_akimbo_r.qc must not include single-wield animations_delta.qc");

                Check(akimboLQc.Contains("$include \"bones_chands.qci\"", StringComparison.Ordinal) && akimboLQc.Contains("$include \"bones_mwrig.qci\"", StringComparison.Ordinal),
                    "weapon_akimbo_l.qc must include standard official bones_chands.qci and bones_mwrig.qci");
                Check(!akimboLQc.Contains("bones_chands_akimbo_", StringComparison.Ordinal) && !akimboLQc.Contains("bones_mwrig_akimbo_", StringComparison.Ordinal),
                    "weapon_akimbo_l.qc must not reference custom side-filtered bone QCI files");
                Check(!akimboLQc.Contains("animations_delta.qc", StringComparison.Ordinal), "weapon_akimbo_l.qc must not include single-wield animations_delta.qc");

                foreach (var forbiddenFile in new[] { "bones_chands_akimbo_r.qci", "bones_chands_akimbo_l.qci", "bones_mwrig_akimbo_r.qci", "bones_mwrig_akimbo_l.qci" })
                    Check(!File.Exists(Path.Combine(qcOut, forbiddenFile)), $"Forbidden custom file must not exist: {forbiddenFile}");

                Check(!akimboRAnims.Contains("macros/layers.qc", StringComparison.Ordinal) && !akimboRAnims.Contains("akimbo_additive_v3", StringComparison.Ordinal),
                    "animations_akimbo_r.qc must omit macros/layers.qc and akimbo_additive_v3 without akimbo sprint clips");
                Check(!akimboLAnims.Contains("macros/layers.qc", StringComparison.Ordinal) && !akimboLAnims.Contains("akimbo_additive_v3", StringComparison.Ordinal),
                    "animations_akimbo_l.qc must omit macros/layers.qc and akimbo_additive_v3 without akimbo sprint clips");

                // Single-wield additive locomotion SMD checks
                static (Dictionary<string, int> NameToIdx, Dictionary<int, int> Parents, Dictionary<int, Dictionary<int, float[]>> Frames) ParseSmd(string path)
                {
                    var nameToIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    var parents = new Dictionary<int, int>();
                    var frames = new Dictionary<int, Dictionary<int, float[]>>();
                    string? mode = null;
                    var curFrame = -1;
                    foreach (var line in File.ReadLines(path))
                    {
                        var s = line.Trim();
                        if (s == "nodes") { mode = "nodes"; continue; }
                        if (s == "skeleton") { mode = "skel"; continue; }
                        if (s == "end") { mode = null; continue; }
                        if (mode == "nodes")
                        {
                            var parts = s.Split('"');
                            var idx = int.Parse(parts[0].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                            nameToIdx[parts[1]] = idx;
                            parents[idx] = int.Parse(parts[2].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                        }
                        else if (mode == "skel")
                        {
                            if (s.StartsWith("time ", StringComparison.Ordinal))
                            {
                                curFrame = int.Parse(s[5..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                                frames[curFrame] = new Dictionary<int, float[]>();
                            }
                            else if (curFrame >= 0 && s.Length > 0)
                            {
                                var p = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                                var idx = int.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture);
                                frames[curFrame][idx] = p[1..7].Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                            }
                        }
                    }
                    return (nameToIdx, parents, frames);
                }

                var animsOut = Path.Combine(qcOut, "anims");
                var idleSmd = ParseSmd(Path.Combine(animsOut, "idle.smd"));
                var idleTw = idleSmd.Frames[0][idleSmd.NameToIdx["tag_weapon"]];
                foreach (var locoName in new[] { "walk_loop.smd", "jog_loop.smd", "jog_offset.smd", "sprint_loop.smd", "sprint_in.smd", "sprint_out.smd", "super_sprint_in.smd", "super_sprint_out.smd", "super_sprint_loop.smd" })
                {
                    var loco = ParseSmd(Path.Combine(animsOut, locoName));
                    var tvIdx = loco.NameToIdx["tag_view"];
                    var shLeIdx = loco.NameToIdx["j_shoulder_le"];
                    var wrLeIdx = loco.NameToIdx["j_wrist_le"];
                    foreach (var (fr, bonesMap) in loco.Frames)
                    {
                        var tv = bonesMap[tvIdx];
                        Check(MathF.Abs(tv[2]) < 1.0f, $"{locoName} t={fr}: tag_view.z={tv[2]} exceeds 1.0\"");
                        foreach (var (label, bIdx) in new[] { ("j_shoulder_le", shLeIdx), ("j_wrist_le", wrLeIdx) })
                        {
                            var tr = bonesMap[bIdx];
                            for (var axis = 3; axis < 6; axis++)
                                Check(MathF.Abs(tr[axis]) <= 3.5f, $"{locoName} t={fr}: {label} euler[{axis}]={tr[axis]} exceeds +-3.5 rad");
                        }
                    }
                    if (locoName == "jog_offset.smd")
                    {
                        var jogTw = loco.Frames[0][loco.NameToIdx["tag_weapon"]];
                        var dist = new Vector3(jogTw[0] - idleTw[0], jogTw[1] - idleTw[1], jogTw[2] - idleTw[2]).Length();
                        Check(dist < 2.0f, $"jog_offset.smd tag_weapon deviated {dist:0.00}\" from idle.smd (expected < 2.0\")");
                    }
                }

                // Akimbo unused right arm parked identically to idle.smd frame 0 across inspect.smd
                var akIdleL = ParseSmd(Path.Combine(animsOut, "akimbo_l", "idle.smd"));
                var akInspL = ParseSmd(Path.Combine(animsOut, "akimbo_l", "inspect.smd"));
                foreach (var boneName in new[] { "j_clavicle_ri", "j_shoulder_ri", "j_elbow_ri", "j_wrist_ri" })
                {
                    var idleRow = akIdleL.Frames[0][akIdleL.NameToIdx[boneName]];
                    foreach (var fr in new[] { 0, 30 })
                    {
                        var inspRow = akInspL.Frames[fr][akInspL.NameToIdx[boneName]];
                        for (var c = 0; c < 6; c++)
                            Check(MathF.Abs(inspRow[c] - idleRow[c]) < 1e-4f,
                                $"akimbo_l/inspect.smd t={fr} {boneName}[{c}]={inspRow[c]} != idle {idleRow[c]}");
                    }
                }
            });

            Run("barrel-mounted sights: BonemergeToCategory Barrels + Inspection + ShowOnWorldModel", () =>
            {
                var outDir = Path.Combine(tempRoot, "pi_barrel_sight");
                var luaRoot = MwBaseLua.Write(outDir, new MwBaseWeapon(
                    Name: "pi_bsight",
                    ViewModel: "models/v.mdl",
                    WorldModel: "models/w.mdl",
                    AttachmentModels: "models/att/",
                    Groups:
                    [
                        [("bar", "tag_barrel_attach"), ("bar_short", "tag_barrel_attach")],
                        [("mag", "tag_mag_attach")],
                    ],
                    Sequences: BaseSequences(),
                    GripLayers: [],
                    PrintName: "BSight",
                    Mounts: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "tag_reflex", "tag_pistol_offset" },
                    BarrelMounts: new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["bar"] = new(StringComparer.OrdinalIgnoreCase) { "tag_reflex" },
                        ["bar_short"] = new(StringComparer.OrdinalIgnoreCase) { "tag_reflex" },
                    },
                    HideOnWorldModel: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "mag" }));

                var swep = Path.Combine(luaRoot, "weapons", "mg_pi_bsight");
                var shared = ReadAndParse(Path.Combine(swep, "shared.lua"));
                var cust = ReadAndParse(Path.Combine(swep, "customization.lua"));

                Check(shared.Contains("Inspection = {", StringComparison.Ordinal), "Missing Inspection in ViewModelOffsets");
                Check(cust.Contains("\"mg_pi_bsight_minireddot01\"", StringComparison.Ordinal), "Expected barrel-child minireddot01 in customization.lua");
                Check(!cust.Contains("\"att_vm_minireddot01\"", StringComparison.Ordinal), "Must not emit bare att_vm_minireddot01 when mounted on barrels");

                var sightLua = ReadAndParse(Path.Combine(luaRoot, "weapons", "mg_base", "modules", "attachmentss", "pi_bsight", "sights", "mg_pi_bsight_minireddot01.lua"));
                Check(sightLua.Contains("ATTACHMENT.Base = \"att_vm_minireddot01\"", StringComparison.Ordinal), "Missing ATTACHMENT.Base on barrel sight");
                Check(sightLua.Contains("ATTACHMENT.BonemergeToCategory = {\"Barrels\"}", StringComparison.Ordinal), "Missing BonemergeToCategory Barrels on barrel sight");

                var magLua = ReadAndParse(Path.Combine(luaRoot, "weapons", "mg_base", "modules", "attachmentss", "pi_bsight", "mags", "mg_pi_bsight_mag.lua"));
                Check(magLua.Contains("ATTACHMENT.ShowOnWorldModel = false", StringComparison.Ordinal), "Missing ShowOnWorldModel = false on mag");
            });

            Run("QcAttachments.Siblings & DiscoverBundle: exclude blueprints and alternate receivers", () =>
            {
                var tyrDir = @"D:\Call_of_Duty_Tools\exports_mw3\tyr";
                if (Directory.Exists(tyrDir))
                {
                    var recCast = Path.Combine(tyrDir, "models", "vm_jup_jp14_pi_rsierra12_rec_000", "vm_jup_jp14_pi_rsierra12_rec_000_LOD0.cast");
                    var siblings = QcAttachments.Siblings(recCast);
                    Check(siblings.Count == 15, $"Expected 15 base TYR sibling attachments, got {siblings.Count}");
                    Check(siblings.All(s => !s.Contains("__", StringComparison.Ordinal)), "Siblings must exclude blueprint '__' parts");
                    Check(siblings.All(s => !Path.GetFileName(s).Contains("_rec_", StringComparison.OrdinalIgnoreCase)), "Siblings must exclude alternate receivers");

                    var bundle = QcAttachments.DiscoverBundle(tyrDir);
                    Check(bundle.Parts.Count == 17, $"Expected 17 discovered parts (1 hands + 1 rec + 15 attachments), got {bundle.Parts.Count}");
                    Check(bundle.Parts.Count(p => p.Kind == ModelPartKind.ViewHands) == 1, "Expected 1 ViewHands part");
                    Check(bundle.Parts.Count(p => p.Kind == ModelPartKind.Weapon) == 1, "Expected 1 Weapon part");
                    Check(bundle.Parts.Count(p => p.Kind == ModelPartKind.Attachment) == 15, "Expected 15 Attachment parts");
                }

                // Synthetic bundle directory test (always runs)
                var syn = Path.Combine(tempRoot, "syn_bundle");
                var mDir = Path.Combine(syn, "models");
                void Touch(string rel)
                {
                    var p = Path.Combine(syn, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                    File.WriteAllText(p, "cast");
                }
                Touch(@"models\viewhands_mp_base\viewhands_mp_base_LOD0.cast");
                Touch(@"models\vm_jup_jp14_pi_demo_rec_000\vm_jup_jp14_pi_demo_rec_000_LOD0.cast");
                Touch(@"models\vm_jup_jp14_pi_demo_rec_101__vm_jup_jp14_pi_demo_rec_000\vm_jup_jp14_pi_demo_rec_101__vm_jup_jp14_pi_demo_rec_000_LOD0.cast");
                Touch(@"models\vm_jup_jp14_pi_demo_rec_2019\vm_jup_jp14_pi_demo_rec_2019_LOD0.cast");
                Touch(@"models\vm_jup_jp14_pi_demo_bar_000\vm_jup_jp14_pi_demo_bar_000_LOD0.cast");
                Touch(@"models\vm_jup_jp14_pi_demo_bar_hvy_000\vm_jup_jp14_pi_demo_bar_hvy_000_LOD0.cast");
                Touch(@"models\vm_jup_jp14_pi_demo_bar_hvy_101__vm_jup_jp14_pi_demo_bar_hvy_000\vm_jup_jp14_pi_demo_bar_hvy_101__vm_jup_jp14_pi_demo_bar_hvy_000_LOD0.cast");
                Touch(@"animations\idle.cast");
                Directory.CreateDirectory(Path.Combine(syn, "icons", "icon_attachment"));
                Directory.CreateDirectory(Path.Combine(syn, "mw6_stats"));
                File.WriteAllText(Path.Combine(syn, "mw6_stats", "cod20_weapons.json"), """{"weapons":[],"magazines":[],"attachment_mods":{}}""");

                var synBundle = QcAttachments.DiscoverBundle(syn);
                Check(synBundle.Parts.Count == 4, $"Expected 4 synthetic parts (1 hands + 1 rec + 2 bars), got {synBundle.Parts.Count}");
                Check(synBundle.AnimationDirectory.EndsWith("animations", StringComparison.OrdinalIgnoreCase), "Expected animations dir discovered");
                Check(synBundle.StatsFile.EndsWith("mw6_stats", StringComparison.OrdinalIgnoreCase), "Expected mw6_stats dir discovered");
                Check(synBundle.IconDirectory.EndsWith("icons", StringComparison.OrdinalIgnoreCase), "Expected icons dir discovered");
            });

            Run("Cod20Stats MW3: ResolvePartName, PartMods, WeaponDisplayName & dev placeholder filter", () =>
            {
                static string HashKey(string k)
                {
                    ulong h = 0x47F5817A5EF961BAUL;
                    foreach (var b in System.Text.Encoding.UTF8.GetBytes(k.ToLowerInvariant()))
                        h = (h ^ b) * 0x100000001B3UL;
                    return $"#hash_{(h & 0x7FFFFFFFFFFFFFFFUL):x16}";
                }

                var statsDir = Path.Combine(tempRoot, "mw3_stats");
                Directory.CreateDirectory(statsDir);
                File.WriteAllText(Path.Combine(statsDir, "cod20_weapons.json"), """
                    {
                      "weapons": [
                        {
                          "name": "jup_jp14_pi_rsierra12_mp",
                          "display_name": "JUP_WEAPON/JUP_JP14_PI_RSIERRA12",
                          "damage": [120, 100, 80, 75],
                          "range_m": [8.89, 15.24, 42.67, 0],
                          "rpm": 260.87,
                          "ads_ms": 210,
                          "clip_size": 5,
                          "fire_type": "Single",
                          "burst_count": 0,
                          "weap_class": "pistol",
                          "hip_spread_max": 12.5,
                          "gun_kick": 80,
                          "recoil_v_stages": [100, 110, 120, 20, 20, 20, 110, 120, 130, 95, 95, 95],
                          "locdmg": { "head": 1.93, "r_leg_upper": 1.0 },
                          "attachments": ["jup_jp14_pi_rsierra12_bar_heavy", "jup_jp14_pi_rsierra12_bar_hvylong", "jup_jp14_pi_rsierra12_pgrip_ass"]
                        }
                      ],
                      "magazines": [],
                      "attachment_mods": {
                        "jup_jp14_pi_rsierra12_bar_heavy": { "range_scale": 1.14, "recoil_vertical_scale": 0.855 }
                      }
                    }
                    """);
                var locLines = new[]
                {
                    "{",
                    $"  \"{HashKey("jup_weapon/jup_jp14_pi_rsierra12")}\": \"TYR\",",
                    $"  \"{HashKey("jup_attachments/jup_jp14_pi_rsierra12_bar")}\": \"jup_jp14_pi_rsierra12_bar\",",
                    $"  \"{HashKey("jup_attachments/jup_jp14_bar_heavy")}\": \"Limitless v2 Heavy Barrel\",",
                    $"  \"{HashKey("jup_attachments/jup_jp14_bar_hvylong")}\": \"ZIU-16 Heavy Long Barrel\",",
                    $"  \"{HashKey("jup_attachments/jup_jp14_pgrip_aim")}\": \"Sigurd's Fist\",",
                    $"  \"{HashKey("jup_attachments/jup_jp14_pi_rsierra12_pgrip_ass")}\": \"Frigg's Embrace\",",
                    $"  \"{HashKey("jup_attachments/jup_jp14_stock_heavy")}\": \"IVANOV Support Brace\"",
                    "}",
                };
                File.WriteAllText(Path.Combine(statsDir, "localize.json"), string.Join('\n', locLines));

                var stats = Cod20Stats.Load(statsDir)!;
                var w = stats.Find("jup_jp14_pi_rsierra12")!;
                Check(stats.WeaponDisplayName(w) == "TYR", $"Expected TYR, got '{stats.WeaponDisplayName(w)}'");
                Check(stats.ResolvePartName(w, "bar", null) is null, "Dev placeholder 'jup_jp14_pi_rsierra12_bar' must be rejected");
                Check(stats.ResolvePartName(w, "bar_hvy", null) == "Limitless v2 Heavy Barrel", "bar_hvy alias failed");
                Check(stats.ResolvePartName(w, "bar_hvylong", null) == "ZIU-16 Heavy Long Barrel", "bar_hvylong failed");
                Check(stats.ResolvePartName(w, "pgrip_aim", null) == "Sigurd's Fist", "pgrip_aim failed");
                Check(stats.ResolvePartName(w, "pgrip_ass", null) == "Frigg's Embrace", "pgrip_ass failed");
                Check(stats.ResolvePartName(w, "stock_heavy", null) == "IVANOV Support Brace", "stock_heavy failed");

                var mods = stats.PartMods(w, "bar_hvy", null);
                Check(mods.TryGetValue("range_scale", out var rs) && MathF.Abs(rs - 1.14f) < 0.001f, "Expected bar_hvy -> bar_heavy range_scale=1.14");
            });

            Run("MwBaseLua: revolver CodStats, authentic names, icons & English fallback", () =>
            {
                var outWithStats = Path.Combine(tempRoot, "tyr_stats_lua");
                var cod = new Cod20Stats.Weapon(
                    "jup_jp14_pi_rsierra12_mp", [120, 100, 80, 75], [8.89f, 15.24f, 42.67f, 0f],
                    260.87f, 210, 12.5f, 80f, 80f, 1.93f, 1.0f,
                    ClipSize: 5, DisplayName: "TYR", FireType: "Single", WeapClass: "pistol");
                var luaRoot = MwBaseLua.Write(outWithStats, new MwBaseWeapon(
                    Name: "pi_rsierra12",
                    ViewModel: "models/weapons/mw3/pi_rsierra12/v_pi_rsierra12.mdl",
                    WorldModel: "models/weapons/mw3/pi_rsierra12/w_pi_rsierra12.mdl",
                    AttachmentModels: "models/weapons/mw3/pi_rsierra12/attachments/",
                    Groups:
                    [
                        [("bar", "tag_barrel_attach"), ("bar_hvy", "tag_barrel_attach"), ("bar_hvylong", "tag_barrel_attach")],
                        [("cylinder", "tag_rail_attach")],
                        [("trig", "tag_trigger_attach")],
                    ],
                    EmptyDefaults: [false, false, false],
                    Sequences: BaseSequences(),
                    GripLayers: [],
                    PrintName: "TYR",
                    Mounts: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "tag_pistol_offset" },
                    CodStats: cod,
                    CodPartMods: new Dictionary<string, IReadOnlyDictionary<string, float>>
                    {
                        ["bar_hvy"] = new Dictionary<string, float> { ["range_scale"] = 1.14f, ["recoil_vertical_scale"] = 0.855f },
                    },
                    CodPartNames: new Dictionary<string, string>
                    {
                        ["bar_hvy"] = "Limitless v2 Heavy Barrel",
                        ["bar_hvylong"] = "ZIU-16 Heavy Long Barrel",
                    },
                    PartIcons: new Dictionary<string, string>
                    {
                        ["bar_hvy"] = "models/weapons/mw3/pi_rsierra12/icons/bar_hvy",
                    }));

                var swep = Path.Combine(luaRoot, "weapons", "mg_pi_rsierra12");
                var shared = ReadAndParse(Path.Combine(swep, "shared.lua"));
                var cust = ReadAndParse(Path.Combine(swep, "customization.lua"));
                Check(shared.Contains("SWEP.HoldType = \"Revolver\"", StringComparison.Ordinal), "Expected Revolver HoldType");
                Check(shared.Contains("SWEP.Primary.Ammo = \"357\"", StringComparison.Ordinal), "Expected 357 Ammo");
                Check(shared.Contains("SWEP.Primary.ClipSize = 5", StringComparison.Ordinal), "Expected ClipSize = 5");
                Check(shared.Contains("SWEP.Primary.Automatic = false", StringComparison.Ordinal), "Expected Automatic = false");
                Check(shared.Contains("SWEP.CanChamberRound = false", StringComparison.Ordinal), "Expected CanChamberRound = false");
                Check(shared.Contains("SWEP.Primary.RPM = 260.87", StringComparison.Ordinal), "Expected RPM = 260.87");
                Check(shared.Contains("Damage = {120, 75}", StringComparison.Ordinal), "Expected Damage = {120, 75}");
                Check(shared.Contains("Name = \"Semi Auto\"", StringComparison.Ordinal) && !shared.Contains("Full Auto", StringComparison.Ordinal), "Expected Semi Auto only");
                Check(!cust.Contains("att_perk_mw_burst", StringComparison.Ordinal), "Single-shot weapon must omit att_perk_mw_burst");

                var attRoot = Path.Combine(luaRoot, "weapons", "mg_base", "modules", "attachmentss", "pi_rsierra12");
                var defBar = ReadAndParse(Path.Combine(attRoot, "barrels", "mg_pi_rsierra12_bar.lua"));
                Check(!defBar.Contains("ATTACHMENT.Name", StringComparison.Ordinal), "Factory default barrel should omit ATTACHMENT.Name");
                var hvyBar = ReadAndParse(Path.Combine(attRoot, "barrels", "mg_pi_rsierra12_bar_hvy.lua"));
                Check(hvyBar.Contains("ATTACHMENT.Name = \"Limitless v2 Heavy Barrel\"", StringComparison.Ordinal), "Expected localized barrel name");
                Check(hvyBar.Contains("ATTACHMENT.Icon = Material(\"models/weapons/mw3/pi_rsierra12/icons/bar_hvy\")", StringComparison.Ordinal), "Expected barrel icon");
                Check(hvyBar.Contains("weapon.Bullet.EffectiveRange = weapon.Bullet.EffectiveRange * 1.14", StringComparison.Ordinal), "Expected range stat");
                var cyl = ReadAndParse(Path.Combine(attRoot, "rails", "mg_pi_rsierra12_cylinder.lua"));
                Check(cyl.Contains("ATTACHMENT.Base = \"att_rail\"", StringComparison.Ordinal), "Expected att_rail for tag_rail_attach");
                var trig = ReadAndParse(Path.Combine(attRoot, "misc", "mg_pi_rsierra12_trig.lua"));
                Check(trig.Contains("ATTACHMENT.Base = \"att_miscellaneous\"", StringComparison.Ordinal), "Expected att_miscellaneous for tag_trigger_attach");

                // Fallback humanized English names without CodStats
                var outFallback = Path.Combine(tempRoot, "tyr_fallback_lua");
                var fbRoot = MwBaseLua.Write(outFallback, new MwBaseWeapon(
                    Name: "pi_fb",
                    ViewModel: "models/v.mdl",
                    WorldModel: "models/w.mdl",
                    AttachmentModels: "models/att/",
                    Groups:
                    [
                        [("bar", "tag_barrel_attach"), ("bar_hvy", "tag_barrel_attach"), ("bar_hvylong", "tag_barrel_attach")],
                        [("pgrip", "tag_pistolgrip_attach"), ("pgrip_aim", "tag_pistolgrip_attach"), ("pgrip_ass", "tag_pistolgrip_attach")],
                    ],
                    EmptyDefaults: [false, false],
                    Sequences: BaseSequences(),
                    GripLayers: []));
                var fbAtt = Path.Combine(fbRoot, "weapons", "mg_base", "modules", "attachmentss", "pi_fb");
                Check(ReadAndParse(Path.Combine(fbAtt, "barrels", "mg_pi_fb_bar_hvy.lua")).Contains("\"Heavy Barrel\"", StringComparison.Ordinal), "Expected Heavy Barrel fallback");
                Check(ReadAndParse(Path.Combine(fbAtt, "barrels", "mg_pi_fb_bar_hvylong.lua")).Contains("\"Heavy Long Barrel\"", StringComparison.Ordinal), "Expected Heavy Long Barrel fallback");
                Check(ReadAndParse(Path.Combine(fbAtt, "pistolgrips", "mg_pi_fb_pgrip_aim.lua")).Contains("\"Precision Grip\"", StringComparison.Ordinal), "Expected Precision Grip fallback");
                Check(ReadAndParse(Path.Combine(fbAtt, "pistolgrips", "mg_pi_fb_pgrip_ass.lua")).Contains("\"Assault Grip\"", StringComparison.Ordinal), "Expected Assault Grip fallback");
            });

            Run("revolver shell eject, EventLine tag strip, CastAnimNoteDumper & MW6 CodFireSound", () =>
            {
                // 1. IsRevolver helper
                Check(QcProjectGenerator.IsRevolver("vm_jup_jp14_pi_rsierra12_rec_000", []), "rsierra12 must be revolver");
                Check(!QcProjectGenerator.IsRevolver("vm_ar_mike4_rec_000", []), "mike4 must not be revolver");

                // 2. EventLine strips trailing ,bone_tag
                bool cp = false;
                var ev = QcProjectGenerator.EventLine("ps_wfoly_plr_pi_rsierra12_reload_01,j_wrist_ri", 12, "reload", ref cp);
                Check(ev == "{ event 5004 12 \"wfoly_plr_pi_rsierra12_reload_01\" }", $"Unexpected EventLine: {ev}");

                // 3. CastAnimNoteDumper round-trip
                var castPath = Path.Combine(tempRoot, "demo_reload.cast");
                var root = new CastNode(CastNodeIdentifier.Root);
                var anim = new AnimationNode();
                anim.AddValue("fr", 30.0f);
                anim.AddValue("lo", (byte)0);
                var t1 = new NotificationTrackNode();
                t1.Name = "wfoly_plr_demo_open";
                t1.KeyFrameBuffer = new CastArrayProperty<uint> { Values = [14, 2] };
                var t2 = new NotificationTrackNode();
                t2.Name = "reload checkpoint";
                t2.KeyFrameBuffer = new CastArrayProperty<uint> { Values = [8] };
                anim.Children.Add(t1);
                anim.Children.Add(t2);
                root.Children.Add(anim);
                CastWriter.Save(castPath, root);

                var txtPath = CastAnimNoteDumper.DumpFile(castPath);
                Check(File.Exists(txtPath), "Expected demo_reload_notes.txt");
                var txt = File.ReadAllText(txtPath);
                Check(txt.Contains("File: demo_reload.cast", StringComparison.Ordinal), "Missing File header");
                Check(txt.Contains("Framerate : 30 fps", StringComparison.Ordinal), "Missing Framerate header");
                Check(txt.Contains("Looping   : No", StringComparison.Ordinal), "Missing Looping header");
                Check(txt.Contains("[2     ] wfoly_plr_demo_open", StringComparison.Ordinal), "Missing sorted frame 2");
                Check(txt.Contains("[8     ] reload checkpoint", StringComparison.Ordinal), "Missing sorted frame 8");
                Check(txt.Contains("[14    ] wfoly_plr_demo_open", StringComparison.Ordinal), "Missing sorted frame 14");
                Check(txt.Contains("Total notifications: 3", StringComparison.Ordinal), "Missing Total notifications");
                var i2 = txt.IndexOf("[2     ]", StringComparison.Ordinal);
                var i8 = txt.IndexOf("[8     ]", StringComparison.Ordinal);
                var i14 = txt.IndexOf("[14    ]", StringComparison.Ordinal);
                Check(i2 < i8 && i8 < i14, "Notifications must be sorted by frame");

                // 4. CodFireSound MW6 filename + CSV alias fallback
                var sndRoot = Path.Combine(tempRoot, "mw6_snd");
                var sndOut = Path.Combine(tempRoot, "mw6_snd_out");
                var relShot = "jup/wpn/pi/rsierra12/update/wpn_pi_rsierra12_plr_shot_01.lnn.85.48000.all";
                var relMech = "jup/wpn/pi/rsierra12/update/wpn_pi_rsierra12_plr_mech_01.lnn.85.48000.all";
                var relMechAds = "jup/wpn/pi/rsierra12/update/ads/wpn_pi_rsierra12_plr_mech_01.lnn.85.48000.all";
                static void WriteToneWav(string path, int rate, float freq)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    int frames = rate / 10;
                    using var fs = File.Create(path);
                    using var bw = new BinaryWriter(fs, Encoding.ASCII);
                    bw.Write("RIFF"u8); bw.Write(36 + frames * 2); bw.Write("WAVEfmt "u8);
                    bw.Write(16); bw.Write((short)1); bw.Write((short)1); bw.Write(rate);
                    bw.Write(rate * 2); bw.Write((short)2); bw.Write((short)16);
                    bw.Write("data"u8); bw.Write(frames * 2);
                    for (int i = 0; i < frames; i++)
                        bw.Write((short)(Math.Sin(2 * Math.PI * freq * i / rate) * 16000));
                }
                WriteToneWav(Path.Combine(sndRoot, "sounds", relShot + ".wav"), 48000, 220f);
                WriteToneWav(Path.Combine(sndRoot, "sounds", relMech + ".wav"), 48000, 880f);
                WriteToneWav(Path.Combine(sndRoot, "sounds", relMechAds + ".wav"), 48000, 1100f);
                var csvPath = Path.Combine(sndRoot, "sndbanks", "csv", "weapon_jup_pi_rsierra12_plr.all.csv");
                Directory.CreateDirectory(Path.GetDirectoryName(csvPath)!);
                File.WriteAllText(csvPath, string.Join('\n',
                    "name,secondary,file",
                    $"wpn_pi_rsierra12_fire_plr_shot,wpn_pi_rsierra12_fire_plr_mech,{relShot}",
                    $"wpn_pi_rsierra12_fire_plr_mech,,{relMech}",
                    $"wpn_pi_rsierra12_fire_plr_mech,,{relMechAds}"));

                var scriptPath = Path.Combine(sndOut, "lua", "weapons", "mg_base", "modules", "sounds", "mw_sounds_pi_rsierra12.lua");
                Directory.CreateDirectory(Path.GetDirectoryName(scriptPath)!);
                var fire = CodFireSound.Build(Path.Combine(sndRoot, "sounds"), sndOut, "pi_rsierra12", "pi_rsierra12", scriptPath, tail: false);
                Check(fire.Fire == "pi_rsierra12.fire", $"Expected pi_rsierra12.fire, got {fire.Fire}");
                Check(fire.FireAds == "pi_rsierra12.fire_ads", $"Expected pi_rsierra12.fire_ads, got {fire.FireAds}");
                var outWav = Path.Combine(sndOut, "sound", "weapons", "pi_rsierra12", "fire_01.wav");
                Check(File.Exists(outWav), "Expected resampled fire_01.wav");
                Check(BitConverter.ToInt32(File.ReadAllBytes(outWav), 24) == 44100, "Mixed fire_01.wav must be 44100 Hz");
                var lua = ReadAndParse(scriptPath);
                Check(lua.Contains("name = \"pi_rsierra12.fire\"", StringComparison.Ordinal), "Missing fire sound.Add");
                Check(lua.Contains("name = \"pi_rsierra12.fire_ads\"", StringComparison.Ordinal), "Missing fire_ads sound.Add");
            });

            Run("akimbo locomotion: official pose layers, transitions, akimbo_additive_v3 & parked unused arm", () =>
            {
                var tyrRoot = @"D:\Call_of_Duty_Tools\exports_mw3\tyr";
                var handsCast = Path.Combine(tyrRoot, "models", "viewhands_mp_base_iw8", "viewhands_mp_base_iw8_LOD0.cast");
                var recCast = Path.Combine(tyrRoot, "models", "vm_jup_jp14_pi_rsierra12_rec_000", "vm_jup_jp14_pi_rsierra12_rec_000_LOD0.cast");
                var animSrc = Path.Combine(tyrRoot, "vm_animations");
                var locoSrc = Path.Combine(tyrRoot, "akimbo_locomotion");
                if (!File.Exists(handsCast) || !File.Exists(recCast) || !Directory.Exists(animSrc) || !Directory.Exists(locoSrc))
                {
                    Console.WriteLine("    (skipped live TYR akimbo locomotion check — assets absent)");
                    return;
                }

                var animTmp = Path.Combine(tempRoot, "akloco_anims");
                Directory.CreateDirectory(animTmp);
                foreach (var clip in new[]
                {
                    "idle", "drop", "raise", "fire", "reload_5",
                    "walk_loop", "jog_loop", "jog_offset_additive", "sprint_loop", "sprint_offset_additive",
                    "walk_to_sprint", "sprint_to_walk", "jog_to_walk",
                    "akimbo_r_idle", "akimbo_r_reload", "akimbo_r_inspect",
                    "akimbo_l_idle", "akimbo_l_reload", "akimbo_l_inspect",
                })
                {
                    var src = Path.Combine(animSrc, $"jup_vm_p14_pi_rsierra12_{clip}.cast");
                    if (File.Exists(src)) File.Copy(src, Path.Combine(animTmp, Path.GetFileName(src)));
                }

                var qcOut = Path.Combine(tempRoot, "akloco_qc");
                var res = QcProjectGenerator.Generate(new QcProjectRequest(
                    Parts: [new(handsCast, ModelPartKind.ViewHands), new(recCast, ModelPartKind.Weapon)],
                    AnimationDirectory: animTmp,
                    LocomotionDirectory: locoSrc,
                    OutputDirectory: qcOut,
                    ModelPath: "weapons/test/pi_akloco",
                    MaterialsPath: "models/weapons/test/pi_akloco/",
                    Target: QcTarget.MwBase,
                    ConvertMaterials: false,
                    MwLayout: QcMwLayout.Official,
                    PrintName: "AkLocoTest"));

                var akLua = ReadAndParse(Path.Combine(res.LuaDirectory!, "weapons", "mg_pi_akloco", "akimbo.lua"));
                foreach (var key in new[] { "Sprint_In", "Sprint_Loop", "Sprint_Out", "Super_Sprint_In", "Super_Sprint_Loop", "Super_Sprint_Out", "Akimbo_Sprint_From_Super", "Jog_Out" })
                    Check(akLua.Contains(key + " = ", StringComparison.Ordinal), $"Missing {key} in akimbo.lua");

                static (Dictionary<string, int> NameToIdx, Dictionary<int, Dictionary<int, float[]>> Frames) ReadSmd(string path)
                {
                    var nameToIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    var frames = new Dictionary<int, Dictionary<int, float[]>>();
                    string? mode = null;
                    int cur = -1;
                    foreach (var line in File.ReadLines(path))
                    {
                        var s = line.Trim();
                        if (s == "nodes") { mode = "n"; continue; }
                        if (s == "skeleton") { mode = "s"; continue; }
                        if (s == "end") { mode = null; continue; }
                        if (mode == "n")
                        {
                            var q = s.Split('"');
                            nameToIdx[q[1]] = int.Parse(q[0].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                        }
                        else if (mode == "s")
                        {
                            if (s.StartsWith("time ", StringComparison.Ordinal))
                                frames[cur = int.Parse(s[5..].Trim(), System.Globalization.CultureInfo.InvariantCulture)] = new();
                            else if (cur >= 0 && s.Length > 0)
                            {
                                var p = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                                frames[cur][int.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture)] =
                                    p[1..7].Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                            }
                        }
                    }
                    return (nameToIdx, frames);
                }

                foreach (var side in new[] { "r", "l" })
                {
                    var qcText = File.ReadAllText(Path.Combine(qcOut, $"animations_akimbo_{side}.qc"));
                    foreach (var seq in new[] { "walk_loop", "jog_loop", "jog_offset", "sprint_loop", "super_sprint_loop", "sprint_in", "sprint_out", "super_sprint_in", "super_sprint_out", "sprint_from_super", "jog_out", "akimbo_additive_v3" })
                        Check(qcText.Contains($"$sequence \"{seq}\"", StringComparison.Ordinal), $"animations_akimbo_{side}.qc missing $sequence \"{seq}\"");
                    foreach (var layer in new[] { "walk_loop", "jog_loop", "sprint_loop", "super_sprint_loop" })
                        Check(qcText.Contains($"\taddlayer \"{layer}\"", StringComparison.Ordinal), $"animations_akimbo_{side}.qc missing addlayer \"{layer}\"");

                    var sideDir = Path.Combine(qcOut, "anims", $"akimbo_{side}");
                    var idleSmd = ReadSmd(Path.Combine(sideDir, "idle.smd"));
                    var twIdx = idleSmd.NameToIdx["tag_weapon"];
                    var tvIdx = idleSmd.NameToIdx["tag_view"];
                    var unusedBones = side == "r"
                        ? new[] { "j_clavicle_le", "j_shoulder_le", "j_elbow_le", "j_wrist_le" }
                        : new[] { "j_clavicle_ri", "j_shoulder_ri", "j_elbow_ri", "j_wrist_ri" };
                    var activeArm = side == "r"
                        ? new[] { "j_shoulder_ri", "j_wrist_ri" }
                        : new[] { "j_shoulder_le", "j_wrist_le" };

                    foreach (var clipName in new[] { "walk_loop", "jog_loop", "sprint_in", "sprint_loop", "super_sprint_in" })
                    {
                        var smd = ReadSmd(Path.Combine(sideDir, $"{clipName}.smd"));
                        float maxTwMove = 0f;
                        var f0Tw = smd.Frames[0][twIdx];
                        foreach (var (fr, map) in smd.Frames)
                        {
                            var tv = map[tvIdx];
                            Check(MathF.Abs(tv[2]) < 1.0f, $"akimbo_{side}/{clipName}.smd t={fr}: tag_view.z={tv[2]} exceeds 1.0\"");
                            var tw = map[twIdx];
                            var move = new Vector3(tw[0] - f0Tw[0], tw[1] - f0Tw[1], tw[2] - f0Tw[2]).Length();
                            if (move > maxTwMove) maxTwMove = move;
                            foreach (var ab in activeArm)
                            {
                                var tr = map[smd.NameToIdx[ab]];
                                for (int axis = 3; axis < 6; axis++)
                                    Check(MathF.Abs(tr[axis]) <= 3.5f, $"akimbo_{side}/{clipName}.smd t={fr}: {ab} euler[{axis}]={tr[axis]} exceeds +-3.5 rad");
                            }
                            foreach (var ub in unusedBones)
                            {
                                var uIdx = smd.NameToIdx[ub];
                                var idleRow = idleSmd.Frames[0][uIdx];
                                var curRow = map[uIdx];
                                for (int c = 0; c < 6; c++)
                                    Check(MathF.Abs(curRow[c] - idleRow[c]) < 1e-4f,
                                        $"akimbo_{side}/{clipName}.smd t={fr}: unused {ub}[{c}]={curRow[c]} != idle {idleRow[c]}");
                            }
                        }
                        Check(maxTwMove > 0.05f, $"akimbo_{side}/{clipName}.smd tag_weapon barely moved ({maxTwMove:0.000}\")");
                    }
                }
            });

            Run("SMG Akimbo: stockno default, drum/Nrd variants, merged muzzle/grip slots & Bip01_L_Hand worldmodel", () =>
            {
                var outDir = Path.Combine(tempRoot, "smg_akimbo");
                var seqs = BaseSequences().Concat(new (string, int, int?)[]
                {
                    ("reload_20rd", 48, 28), ("reload_empty_20rd", 60, 36), ("reload_20rd_fast", 36, 21), ("reload_empty_20rd_fast", 46, 27),
                    ("reload_50rd", 58, 34), ("reload_empty_50rd", 72, 42), ("reload_50rd_fast", 42, 24), ("reload_empty_50rd_fast", 54, 32),
                    ("reload_drum", 76, 48), ("reload_empty_drum", 90, 56), ("reload_drum_fast", 56, 34), ("reload_empty_drum_fast", 68, 42),
                }).ToArray();

                var mags = QcAttachments.DefaultFirst(
                    new[] { "drum_100_9mm", "mag_20_9mm", "mag_25_9mm", "mag_32_9mm", "mag_40_9mm", "mag_50_9mm" },
                    t => t, out var magsEmpty);
                Check(!magsEmpty && mags[0] == "mag_32_9mm", $"Expected mag_32_9mm default, got empty={magsEmpty} first={mags[0]}");
                Check(QcAttachments.Capacity("drum_100_9mm") == 100, "Expected Capacity(drum_100_9mm) == 100");

                var stocks = QcAttachments.DefaultFirst(
                    new[] { "stock_brace", "stock_wire", "stockno" },
                    t => t, out var stocksEmpty);
                Check(!stocksEmpty && stocks[0] == "stockno", $"Expected stockno default, got empty={stocksEmpty} first={stocks[0]}");

                var luaRoot = MwBaseLua.Write(outDir, new MwBaseWeapon(
                    Name: "sm_uzulup",
                    ViewModel: "models/weapons/mw3/sm_uzulup/v_sm_uzulup.mdl",
                    WorldModel: "models/weapons/mw3/sm_uzulup/w_sm_uzulup.mdl",
                    AttachmentModels: "models/weapons/mw3/sm_uzulup/attachments/sm_uzulup/",
                    Groups:
                    [
                        [("bar", "tag_barrel_attach"), ("barsil", "tag_barrel_attach")],
                        mags.Select(t => (t, "tag_mag_attach")).ToArray(),
                        [("grip1", "tag_folding_grip"), ("grip2", "tag_folding_grip")],
                        [("silencer2", "tag_silencer")],
                        stocks.Select(t => (t, "tag_stock_attach")).ToArray(),
                    ],
                    Sequences: seqs,
                    GripLayers: [],
                    PrintName: "WSP Swarm",
                    EmptyDefaults: [false, magsEmpty, true, true, stocksEmpty],
                    Suppressed: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "barsil", "silencer2" },
                    Mounts: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                        { "tag_sling", "tag_reflex", "tag_silencer", "tag_laser_attach", "tag_grip_attach", "tag_folding_grip" },
                    BarrelMounts: new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["bar"] = new(StringComparer.OrdinalIgnoreCase) { "tag_silencer", "tag_flash" },
                        ["barsil"] = new(StringComparer.OrdinalIgnoreCase) { "tag_flash_silenced" },
                    },
                    Akimbo: new MwBaseAkimboSpec(
                        "models/weapons/mw3/sm_uzulup/v_sm_uzulup_akimbo_r.mdl",
                        "models/weapons/mw3/sm_uzulup/v_sm_uzulup_akimbo_l.mdl",
                        "models/weapons/mw3/sm_uzulup/w_sm_uzulup_akimbo_l.mdl")));

                var swep = Path.Combine(luaRoot, "weapons", "mg_sm_uzulup");
                var shared = ReadAndParse(Path.Combine(swep, "shared.lua"));
                var anims = ReadAndParse(Path.Combine(swep, "animations.lua"));
                var akimbo = ReadAndParse(Path.Combine(swep, "akimbo.lua"));
                var cust = ReadAndParse(Path.Combine(swep, "customization.lua"));

                Check(shared.Contains("SWEP.SubCategory = \"Submachine Guns\"", StringComparison.Ordinal), "Expected Submachine Guns");
                Check(cust.Contains("\"att_perk_akimbo\"", StringComparison.Ordinal), "Missing att_perk_akimbo");
                Check(cust.Contains("{\"mg_sm_uzulup_stockno\", \"mg_sm_uzulup_stock_brace\"", StringComparison.Ordinal), "stockno must be index 1 of Stocks");
                Check(cust.Contains("{\"att_muzzle\", \"mg_sm_uzulup_silencer2\",", StringComparison.Ordinal), "silencer2 must be merged right after att_muzzle");
                Check(cust.Contains("{\"att_grip\", \"mg_sm_uzulup_grip1\", \"mg_sm_uzulup_grip2\",", StringComparison.Ordinal), "grip1/grip2 must be merged right after att_grip");
                Check(!cust.Contains("mg_sm_uzulup_no_silencer", StringComparison.Ordinal) && !cust.Contains("mg_sm_uzulup_no_grip", StringComparison.Ordinal),
                    "Must not emit duplicate no_silencer/no_grip slots");
                Check(System.Text.RegularExpressions.Regex.Matches(cust, "\"att_muzzle\"").Count == 1, "Expected single Muzzles slot");
                Check(System.Text.RegularExpressions.Regex.Matches(cust, "\"att_grip\"").Count == 1, "Expected single Grips slot");

                Check(akimbo.Contains("Bone = \"tag_sling\"", StringComparison.Ordinal), "SMG Akimbo must use tag_sling");
                Check(akimbo.Contains("Pos = Vector(3, -6, -3.5)", StringComparison.Ordinal), "SMG Akimbo RightOffsets must match tag_sling default");

                foreach (var k in new[] { "[\"Reload_20rd\"]", "[\"Reload_Fast_20rd\"]", "[\"Reload_50rd\"]", "[\"Reload_Drum\"]", "[\"Reload_Empty_Fast_Drum\"]" })
                    Check(anims.Contains(k, StringComparison.Ordinal), $"Missing {k} in animations.lua");

                var attRoot = Path.Combine(luaRoot, "weapons", "mg_base", "modules", "attachmentss", "sm_uzulup");
                var drumLua = ReadAndParse(Path.Combine(attRoot, "mags", "mg_sm_uzulup_drum_100_9mm.lua"));
                Check(drumLua.Contains("weapon.Primary.ClipSize = 100", StringComparison.Ordinal), "drum_100_9mm must set ClipSize = 100");
                Check(drumLua.Contains("weapon.Animations.Reload = weapon.Animations.Reload_Drum", StringComparison.Ordinal), "drum_100_9mm must select Reload_Drum");
                var mag25Lua = ReadAndParse(Path.Combine(attRoot, "mags", "mg_sm_uzulup_mag_25_9mm.lua"));
                Check(mag25Lua.Contains("weapon.Animations.Reload = weapon.Animations.Reload_20rd", StringComparison.Ordinal), "mag_25_9mm must fall back to Reload_20rd");
                var mag40Lua = ReadAndParse(Path.Combine(attRoot, "mags", "mg_sm_uzulup_mag_40_9mm.lua"));
                Check(mag40Lua.Contains("weapon.Animations.Reload = weapon.Animations.Reload_50rd", StringComparison.Ordinal), "mag_40_9mm must fall back to Reload_50rd");
                var sohLua = ReadAndParse(Path.Combine(attRoot, "perks", "mg_sm_uzulup_perk_soh.lua"));
                Check(sohLua.Contains("weapon.Animations.Reload_20rd = weapon.Animations.Reload_Fast_20rd", StringComparison.Ordinal), "SOH missing Reload_20rd swap");
                Check(sohLua.Contains("weapon.Animations.Reload_Drum = weapon.Animations.Reload_Fast_Drum", StringComparison.Ordinal), "SOH missing Reload_Drum swap");
                var silLua = ReadAndParse(Path.Combine(attRoot, "muzzles", "mg_sm_uzulup_silencer2.lua"));
                Check(silLua.Contains("weapon:doSuppressorStats()", StringComparison.Ordinal), "silencer2 must call doSuppressorStats()");
                Check(silLua.Contains("ATTACHMENT.Name = \"Suppressor 2\"", StringComparison.Ordinal), "silencer2 fallback name should be Suppressor 2");
                var grip1Lua = ReadAndParse(Path.Combine(attRoot, "grips", "mg_sm_uzulup_grip1.lua"));
                Check(grip1Lua.Contains("ATTACHMENT.Name = \"Foregrip 1\"", StringComparison.Ordinal), "grip1 fallback name should be Foregrip 1");
                Check(grip1Lua.Contains("ATTACHMENT.Base = \"att_grip\"", StringComparison.Ordinal), "grip1 must inherit att_grip");

                // Verify live WSP Swarm left worldmodel QC carries ValveBiped.Bip01_L_Hand when exported bundle is present
                var wspRoot = @"D:\Call_of_Duty_Tools\exports_mw3\wsp_swarm";
                var handsCast = Path.Combine(wspRoot, "models", "viewhands_mp_base_iw8", "viewhands_mp_base_iw8_LOD0.cast");
                var recCast = Path.Combine(wspRoot, "models", "vm_jup_jp07_sm_uzulup_receiver_00", "vm_jup_jp07_sm_uzulup_receiver_00_LOD0.cast");
                var animSrc = Path.Combine(wspRoot, "animations");
                if (File.Exists(handsCast) && File.Exists(recCast) && Directory.Exists(animSrc))
                {
                    var miniAnims = Path.Combine(tempRoot, "wsp_mini_anims");
                    Directory.CreateDirectory(miniAnims);
                    foreach (var c in new[] { "idle", "raise", "drop", "fire", "reload", "akimbo_r_idle", "akimbo_l_idle", "akimbo_r_reload", "akimbo_l_reload" })
                    {
                        var src = Path.Combine(animSrc, $"jup_vm_p07_sm_uzulup_{c}.cast");
                        if (File.Exists(src)) File.Copy(src, Path.Combine(miniAnims, Path.GetFileName(src)));
                    }
                    var qcOut = Path.Combine(tempRoot, "wsp_mini_qc");
                    QcProjectGenerator.Generate(new QcProjectRequest(
                        Parts: [new(handsCast, ModelPartKind.ViewHands), new(recCast, ModelPartKind.Weapon)],
                        AnimationDirectory: miniAnims,
                        LocomotionDirectory: "",
                        OutputDirectory: qcOut,
                        ModelPath: "weapons/test/sm_uzulup",
                        MaterialsPath: "models/weapons/test/sm_uzulup/",
                        Target: QcTarget.MwBase,
                        MwLayout: QcMwLayout.Official,
                        ConvertMaterials: false));
                    var leftBonesQc = File.ReadAllText(Path.Combine(qcOut, "bones_weapon_worldmodel_akimbo_l.qc"));
                    Check(leftBonesQc.Contains("$definebone \"ValveBiped.Bip01_L_Hand\"", StringComparison.Ordinal), "Left worldmodel bones QC must define ValveBiped.Bip01_L_Hand");
                    Check(leftBonesQc.Contains("$bonemerge \"ValveBiped.Bip01_L_Hand\"", StringComparison.Ordinal), "Left worldmodel bones QC must bonemerge ValveBiped.Bip01_L_Hand");
                    var leftAttQc = File.ReadAllText(Path.Combine(qcOut, "attachments_worldmodel_akimbo_l.qc"));
                    Check(leftAttQc.Contains("ValveBiped.Bip01_L_Hand", StringComparison.Ordinal), "Left worldmodel attachments QC must reference ValveBiped.Bip01_L_Hand");
                    var leftMeshSmd = File.ReadAllText(Path.Combine(qcOut, "meshes", "w_receiver_akimbo_l.smd"));
                    Check(leftMeshSmd.Contains("\"ValveBiped.Bip01_L_Hand\"", StringComparison.Ordinal) && !leftMeshSmd.Contains("\"ValveBiped.Bip01_R_Hand\"", StringComparison.Ordinal),
                        "Left worldmodel SMD must bind to ValveBiped.Bip01_L_Hand, not Bip01_R_Hand");
                }
            });

            Run("SourceVcsCompiler: compiles ps_2_b HLSL to valid VCS v6 & disassembles cleanly", () =>
            {
                if (!OperatingSystem.IsWindows())
                {
                    Console.WriteLine("    (skipped Windows d3dcompiler_47.dll check)");
                    return;
                }
                const string sample = """
                    sampler BASETEXTURE : register(s0);
                    float4 C0 : register(c0);
                    struct PS_INPUT { float2 uv : TEXCOORD0; };
                    float4 main(PS_INPUT i) : COLOR { return tex2D(BASETEXTURE, i.uv) * C0; }
                    """;
                var vcs = SourceVcsCompiler.CompileToVcs(sample, "ps_2_b", "main", "smoke_test.hlsl");
                Check(SourceVcsCompiler.ValidateVcs(vcs, out var summary), $"VCS validation failed: {summary}");
                var disasm = SourceVcsCompiler.DisassembleVcs(vcs);
                Check(disasm.Contains("ps_2_x", StringComparison.OrdinalIgnoreCase) && disasm.Contains("texld", StringComparison.OrdinalIgnoreCase),
                    $"Unexpected disassembly:\n{disasm}");
            });

            Run("SourcePcf & BlueprintVfx: DMX v2/PCF v1 round-trip, MWBase clone/retint & 7-system sprite pack", () =>
            {
                var pcfOut = Path.Combine(tempRoot, "bp_vfx_test");
                var mwParticles = @"D:\GMPublisher_Addons\90_Decompiled_Gma\modern_wokefare_base\particles";
                var spec = BlueprintVfx.ResolveSpec("echo_endo", null, hasCustomInspect: true, displayNameHint: "Sweet Siren")!;
                var gen = BlueprintVfx.GenerateBlueprintPcf(pcfOut, "sm_uzulup", "v101", spec, Directory.Exists(mwParticles) ? mwParticles : null);

                var pcfPath = Path.Combine(pcfOut, gen.RelativePcfPath.Replace('/', Path.DirectorySeparatorChar));
                Check(File.Exists(pcfPath), "Missing generated PCF file");
                var raw = File.ReadAllBytes(pcfPath);
                var decoded = SourcePcf.Decode(raw);
                Check(decoded.EncodingVersion == 2 && decoded.FormatVersion == 1, "PCF must be DMX binary v2 / PCF v1");
                foreach (var sysName in gen.AllSystems)
                    Check(decoded.FindSystem(sysName) is not null, $"Missing particle system '{sysName}' in PCF");

                // Re-encode round-trip check
                var reencoded = SourcePcf.Encode(decoded, versionOverride: 2);
                var decoded2 = SourcePcf.Decode(reencoded);
                Check(decoded2.Systems.Count() == decoded.Systems.Count(), "Round-trip system count mismatch");

                // All 7 sprites must exist as VTF + VMT
                Check(gen.GeneratedSprites.Count == 7, $"Expected 7 generated sprites, got {gen.GeneratedSprites.Count}");
                foreach (var name in new[] { "bp_sprite_heart", "bp_sprite_star", "bp_sprite_note", "bp_sprite_glow", "bp_sprite_starburst", "bp_sprite_wisp", "bp_sprite_swirl" })
                    Check(gen.GeneratedSprites.Any(s => s.EndsWith("/" + name, StringComparison.Ordinal)), $"Missing sprite '{name}'");
                foreach (var s in gen.GeneratedSprites)
                {
                    var vtf = Path.Combine(pcfOut, "materials", s.Replace('/', Path.DirectorySeparatorChar) + ".vtf");
                    var vmt = Path.Combine(pcfOut, "materials", s.Replace('/', Path.DirectorySeparatorChar) + ".vmt");
                    Check(File.Exists(vtf) && new FileInfo(vtf).Length > 80, $"Missing/empty sprite VTF: {vtf}");
                    Check(File.Exists(vmt) && File.ReadAllText(vmt).Contains("\"SpriteCard\"", StringComparison.Ordinal), $"Invalid sprite VMT: {vmt}");
                }

                // Official MWBase template decode check
                var tracerPath = Path.Combine(mwParticles, "mgbase_tracer.pcf");
                if (File.Exists(tracerPath))
                {
                    var tpl = SourcePcf.Decode(File.ReadAllBytes(tracerPath));
                    Check(tpl.FindSystem("mgbase_tracer_small") is not null, "Failed to parse mgbase_tracer_small from official PCF");
                }
            });

            Run("special blueprint: v101 inspect_v*, VFX receiver, autorun & dual Akimbo/Single presets", () =>
            {
                var wspRoot = @"D:\Call_of_Duty_Tools\exports_mw3\wsp_swarm";
                var bpRoot = @"D:\Call_of_Duty_Tools\exports_mw3\wsp_swarm_bp_101";
                var handsCast = Path.Combine(wspRoot, "models", "viewhands_mp_base_iw8", "viewhands_mp_base_iw8_LOD0.cast");
                var recCast = Path.Combine(wspRoot, "models", "vm_jup_jp07_sm_uzulup_receiver_00", "vm_jup_jp07_sm_uzulup_receiver_00_LOD0.cast");
                var animSrc = Path.Combine(wspRoot, "animations");
                if (!File.Exists(handsCast) || !File.Exists(recCast) || !Directory.Exists(bpRoot) || !Directory.Exists(animSrc))
                {
                    Console.WriteLine("    (skipped live Sweet Siren blueprint check — assets absent)");
                    return;
                }
                var miniAnims = Path.Combine(tempRoot, "bp_mini_anims");
                Directory.CreateDirectory(miniAnims);
                foreach (var c in new[] { "idle", "raise", "drop", "fire", "reload", "akimbo_r_idle", "akimbo_l_idle", "akimbo_r_reload", "akimbo_l_reload", "akimbo_r_inspect_v101", "akimbo_l_inspect_v101", "akimbo_r_inspect_v101_xmaglrg", "akimbo_l_inspect_v101_xmaglrg" })
                {
                    var src = Path.Combine(animSrc, $"jup_vm_p07_sm_uzulup_{c}.cast");
                    if (File.Exists(src)) File.Copy(src, Path.Combine(miniAnims, Path.GetFileName(src)));
                }
                var parts = new List<ModelPartSpec>
                {
                    new(handsCast, ModelPartKind.ViewHands),
                    new(recCast, ModelPartKind.Weapon),
                    new(Path.Combine(wspRoot, "models", "vm_jup_jp07_sm_uzulup_bar_short_00", "vm_jup_jp07_sm_uzulup_bar_short_00_LOD0.cast"), ModelPartKind.Attachment),
                    new(Path.Combine(wspRoot, "models", "vm_jup_jp07_sm_uzulup_mag_50_9mm_00", "vm_jup_jp07_sm_uzulup_mag_50_9mm_00_LOD0.cast"), ModelPartKind.Attachment),
                    new(Path.Combine(wspRoot, "models", "vm_jup_jp07_sm_uzulup_stockno_00", "vm_jup_jp07_sm_uzulup_stockno_00_LOD0.cast"), ModelPartKind.Attachment),
                    new(Path.Combine(wspRoot, "models", "vm_jup_jp07_sm_uzulup_stock_brace_00", "vm_jup_jp07_sm_uzulup_stock_brace_00_LOD0.cast"), ModelPartKind.Attachment),
                    new(Path.Combine(wspRoot, "models", "vm_jup_jp07_sm_uzulup_pgrip_aim_00", "vm_jup_jp07_sm_uzulup_pgrip_aim_00_LOD0.cast"), ModelPartKind.Attachment),
                };
                var qcOut = Path.Combine(tempRoot, "bp_mini_qc");
                QcProjectGenerator.Generate(new QcProjectRequest(
                    Parts: parts,
                    AnimationDirectory: miniAnims,
                    LocomotionDirectory: "",
                    OutputDirectory: qcOut,
                    ModelPath: "weapons/test/sm_uzulup",
                    MaterialsPath: "models/weapons/test/sm_uzulup/",
                    Target: QcTarget.MwBase,
                    MwLayout: QcMwLayout.Official,
                    ConvertMaterials: false,
                    SoundDirectory: Path.Combine(wspRoot, "sounds"),
                    StatsFile: @"D:\Call_of_Duty_Tools\exports_mw3\mw6_stats",
                    BlueprintDirectory: bpRoot,
                    BlueprintVfxConfig: "echo_endo",
                    MwBaseParticlesDirectory: @"D:\GMPublisher_Addons\90_Decompiled_Gma\modern_wokefare_base\particles"));

                var akRQc = File.ReadAllText(Path.Combine(qcOut, "animations_akimbo_r.qc"));
                Check(akRQc.Contains("$sequence \"inspect_v101\"", StringComparison.Ordinal), "Missing inspect_v101 sequence");
                Check(akRQc.Contains("\"Inspect_Flash tag_sling\"", StringComparison.Ordinal), "Missing Inspect_Flash 9001 event");
                Check(akRQc.Contains("\"Inspect_Aura tag_weapon_focus\"", StringComparison.Ordinal), "Missing Inspect_Aura 9001 event");

                var bpOut = QcProjectGenerator.BlueprintOutput(qcOut);
                var sharedLua = ReadAndParse(Path.Combine(qcOut, "lua", "weapons", "mg_sm_uzulup", "shared.lua"));
                Check(sharedLua.Contains("hasBlueprintInspect", StringComparison.Ordinal), "shared.lua missing hasBlueprintInspect");
                Check(sharedLua.Contains("SWEP.BlueprintInspect = false", StringComparison.Ordinal), "shared.lua missing SWEP.BlueprintInspect = false");
                Check(sharedLua.Contains("self.Primary.ClipSize", StringComparison.Ordinal), "shared.lua missing self.Primary.ClipSize check");
                var recLua = ReadAndParse(Path.Combine(bpOut, "lua", "weapons", "mg_base", "modules", "attachmentss", "sm_uzulup", "receivers", "mg_sm_uzulup_receiver_101.lua"));
                foreach (var needle in new[] { "Sweet Siren", "TracerName", "MuzzleFlash_Suppressed", "Inspect_Flash", "Inspect_Aura", "BlueprintInspect = \"Inspect_v101\"", "BlueprintInspectLarge = \"Inspect_v101_XmagLrg\"", "BlueprintInspectHolo = \"sm_uzulup_v101\"", "BlueprintKillEffect", "function ATTACHMENT:OnImpact", "IsFirstTimePredicted() or game.SinglePlayer()", "function ATTACHMENT:PostProcess", "CUSTOMIZATION_COLOR_LEGENDARY" })
                    Check(recLua.Contains(needle, StringComparison.Ordinal), $"receiver_101.lua missing '{needle}'");

                var autorun = ReadAndParse(Path.Combine(bpOut, "lua", "autorun", "mw_particles_sm_uzulup_v101.lua"));
                Check(autorun.Contains("game.AddParticles(\"particles/mwb_bp_sm_uzulup_v101.pcf\")", StringComparison.Ordinal), "autorun missing game.AddParticles");
                Check(autorun.Contains("OnNPCKilled", StringComparison.Ordinal) && autorun.Contains("PlayerDeath", StringComparison.Ordinal), "autorun missing kill burst hooks");

                var holoLua = ReadAndParse(Path.Combine(bpOut, "lua", "autorun", "client", "mw_bp_inspect_holo_sm_uzulup_v101.lua"));
                foreach (var needle in new[] { "PostDrawTranslucentRenderables", "cam.Start3D2D", "cam.IgnoreZ", "mesh.Begin", "MATERIAL_QUADS", "MWB_BP_ImpactVfx_", "render.DrawBeam", "render.StartBeam", "DynamicLight", "EntityFireBullets", "sound.PlayFile", "holo_ready_fx", "holo_set_fx", "holo_go_fx", "holo_screen_01_fx", "holo_ribbon_fx", "holo_impact_ring_fx", "holo_impact_flame_fx", "holo_go_banner", "holo_wisp", "holo_finale_star", "song_meow_01.wav" })
                    Check(holoLua.Contains(needle, StringComparison.Ordinal), $"holo lua missing '{needle}'");
                var holoMatDir = Path.Combine(bpOut, "materials", "particles", "sm_uzulup_v101");
                foreach (var fx in new[] { "holo_frame_glow", "holo_flare_star", "holo_orbit_arc", "holo_beam", "holo_go", "holo_go_banner", "holo_ribbon", "holo_wisp", "holo_finale_star" })
                {
                    Check(File.Exists(Path.Combine(holoMatDir, fx + ".vmt")), $"Missing FX VMT: {fx}.vmt");
                    Check(File.Exists(Path.Combine(holoMatDir, fx + ".vtf")), $"Missing FX VTF: {fx}.vtf");
                }
                foreach (var shVmt in new[] { "holo_ready_fx", "holo_set_fx", "holo_go_fx", "holo_screen_01_fx", "holo_ribbon_fx", "holo_impact_ring_fx", "holo_impact_flame_fx" })
                {
                    var p = Path.Combine(holoMatDir, shVmt + ".vmt");
                    Check(File.Exists(p) && File.ReadAllText(p).Contains("\"screenspace_general\"", StringComparison.Ordinal), $"Missing/invalid shader VMT: {shVmt}.vmt");
                }
                var shaderDir = Path.Combine(bpOut, "shaders", "fxc");
                foreach (var sh in new[] { "mwb_bp_holo_circle_ps20b.vcs", "mwb_bp_holo_screen_ps20b.vcs", "mwb_bp_holo_ribbon_ps20b.vcs", "mwb_bp_impact_vfx_ps20b.vcs" })
                {
                    var p = Path.Combine(shaderDir, sh);
                    Check(File.Exists(p), $"Missing compiled shader: {p}");
                    Check(SourceVcsCompiler.ValidateVcs(File.ReadAllBytes(p), out var s), $"Invalid VCS {sh}: {s}");
                }
                var wispVmt = File.ReadAllText(Path.Combine(holoMatDir, "bp_sprite_wisp.vmt"));
                Check(!wispVmt.Contains("$additive", StringComparison.Ordinal), "bp_sprite_wisp.vmt must be non-additive for crisp cel-shaded contrast");

                var stockBraceLua = ReadAndParse(Path.Combine(qcOut, "lua", "weapons", "mg_base", "modules", "attachmentss", "sm_uzulup", "stock", "mg_sm_uzulup_stock_brace.lua"));
                Check(stockBraceLua.Contains("weapon.Akimbo = true", StringComparison.Ordinal), "stock_brace.lua missing weapon.Akimbo = true");
                Check(stockBraceLua.Contains("ExcludedCategories = {\"Grips\", \"Underbarrels\"}", StringComparison.Ordinal), "stock_brace.lua missing ExcludedCategories");

                var presetAk = ReadAndParse(Path.Combine(bpOut, "lua", "weapons", "mg_base", "modules", "presets", "sm_uzulup", "mg_sm_uzulup_bp_v101.lua"));
                Check(presetAk.Contains("PRESET.Name = \"Sweet Siren\"", StringComparison.Ordinal), "Akimbo preset wrong name");
                Check(presetAk.Contains("mg_sm_uzulup_stock_brace_101", StringComparison.Ordinal) && !presetAk.Contains("\"att_perk_akimbo\"", StringComparison.Ordinal), "Akimbo preset must include stock_brace_101 and omit att_perk_akimbo");

                var presetSingle = ReadAndParse(Path.Combine(bpOut, "lua", "weapons", "mg_base", "modules", "presets", "sm_uzulup", "mg_sm_uzulup_bp_v101_single.lua"));
                Check(presetSingle.Contains("PRESET.Name = \"Sweet Siren (Single)\"", StringComparison.Ordinal), "Single preset wrong name");
                Check(presetSingle.Contains("mg_sm_uzulup_receiver_101", StringComparison.Ordinal) && !presetSingle.Contains("stock_brace_101", StringComparison.Ordinal) && !presetSingle.Contains("\"att_perk_akimbo\"", StringComparison.Ordinal), "Single preset must include receiver_101 and omit stock_brace_101 & att_perk_akimbo");

                var bpMatOut = Path.Combine(tempRoot, "bp_mat_check");
                var bpCasts = Directory.GetFiles(bpRoot, "*_LOD0.cast", SearchOption.AllDirectories)
                    .Where(p => Path.GetFileNameWithoutExtension(p).StartsWith("vm_", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                var echoPal = BlueprintVfx.BuiltInThemes["echo_endo"].Palette;
                var echoTint = (
                    new Vector3(echoPal.Primary.R / 255f, echoPal.Primary.G / 255f, echoPal.Primary.B / 255f),
                    new Vector3(echoPal.Secondary.R / 255f, echoPal.Secondary.G / 255f, echoPal.Secondary.B / 255f));
                CodMaterialConverter.Convert(bpCasts, bpMatOut, "models/weapons/test/sm_uzulup", VmtEnvmapStyle.MwBase, 256, vfxTint: echoTint);

                var catVmt = File.ReadAllText(Path.Combine(bpMatOut, "mtl_jup_jp07_sm_uzulup_cat_101.vmt"));
                Check(catVmt.Contains("\"$no_draw\" \"1\"", StringComparison.Ordinal) && !catVmt.Contains("$alphatest", StringComparison.Ordinal),
                    "cat_101.vmt expected pure $no_draw 1 without $alphatest");
                foreach (var opaquePlasma in new[] { "mtl_jup_jp07_sm_uzulup_tube_int_101", "material_2142ee7186f4b9f6" })
                {
                    var vmt = File.ReadAllText(Path.Combine(bpMatOut, opaquePlasma + ".vmt"));
                    Check(vmt.Contains("\"VertexLitGeneric\"", StringComparison.Ordinal)
                        && vmt.Contains("\"$selfillum\" \"1\"", StringComparison.Ordinal)
                        && vmt.Contains("\"TextureScroll\"", StringComparison.Ordinal)
                        && !vmt.Contains("$additive", StringComparison.Ordinal)
                        && !vmt.Contains("$nocull", StringComparison.Ordinal),
                        $"{opaquePlasma}.vmt expected glossy self-illuminated VertexLitGeneric + TextureScroll without $additive/$nocull");
                }
                var smokeVmt = File.ReadAllText(Path.Combine(bpMatOut, "material_69bafa401edb9a6f.vmt"));
                Check(smokeVmt.Contains("\"UnlitGeneric\"", StringComparison.Ordinal)
                    && smokeVmt.Contains("\"$additive\" \"1\"", StringComparison.Ordinal)
                    && smokeVmt.Contains("\"TextureScroll\"", StringComparison.Ordinal)
                    && !smokeVmt.Contains("$nocull", StringComparison.Ordinal),
                    "material_69bafa401edb9a6f.vmt expected UnlitGeneric + $additive 1 + TextureScroll without $nocull");
                var transpVmt = File.ReadAllText(Path.Combine(bpMatOut, "mtl_jup_jp07_sm_uzulup_tube_transp_101.vmt"));
                Check(transpVmt.Contains("\"$translucent\" \"1\"", StringComparison.Ordinal)
                    && transpVmt.Contains("\"$phongboost\" \"8\"", StringComparison.Ordinal)
                    && !transpVmt.Contains("$nocull", StringComparison.Ordinal),
                    "tube_transp_101.vmt expected $translucent 1 / $phongboost 8 without $nocull");
                foreach (var emMtl in new[] { "mtl_jup_jp07_sm_uzulup_receiver_101", "mtl_jup_jp07_sm_uzulup_stock_brace_101" })
                {
                    var vmt = File.ReadAllText(Path.Combine(bpMatOut, emMtl + ".vmt"));
                    Check(vmt.Contains("\"$color2\" \"[0.32 0.32 0.32]\"", StringComparison.Ordinal), $"{emMtl}.vmt missing $color2 [0.32 0.32 0.32]");
                    Check(vmt.Contains("\"$phongboost\" \"2.4\"", StringComparison.Ordinal), $"{emMtl}.vmt missing $phongboost 2.4");
                    Check(vmt.Contains("\"$phongalbedoboost\" \"24\"", StringComparison.Ordinal), $"{emMtl}.vmt missing $phongalbedoboost 24");
                    Check(vmt.Contains("specularity_75", StringComparison.Ordinal), $"{emMtl}.vmt missing specularity_75");
                    Check(vmt.Contains("\"$detail\"", StringComparison.Ordinal) && vmt.Contains("_emissive", StringComparison.Ordinal),
                        $"{emMtl}.vmt missing $detail _emissive");
                    Check(vmt.Contains("\"$detailblendfactor\" \"2.4\"", StringComparison.Ordinal), $"{emMtl}.vmt missing $detailblendfactor 2.4");
                }
                var stockRgbVtf = File.ReadAllBytes(Path.Combine(bpMatOut, "mtl_jup_jp07_sm_uzulup_stock_brace_101_rgb.vtf"));
                Check(BitConverter.ToInt32(stockRgbVtf, 52) == 12, $"stock_brace_101_rgb.vtf expected BGRA8888 (12), got {BitConverter.ToInt32(stockRgbVtf, 52)}");
            });
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }

        Console.WriteLine($"\nMWBase Regression: {passed} passed, {failed} failed.");
        return failed == 0 ? 0 : 1;
    }

    private static (string Name, int Frames, int? MagFrame)[] BaseSequences() =>
    [
        ("idle", 60, null), ("draw", 20, null), ("draw_first", 35, null), ("holster", 14, null),
        ("fire", 10, null), ("fire_last", 10, null), ("ads_in", 9, null), ("ads_out", 9, null),
        ("reload", 55, 33), ("reload_empty", 70, 42), ("reload_fast", 40, 24), ("reload_empty_fast", 52, 30),
        ("sprint_in", 12, null), ("sprint_out", 12, null), ("inspect", 120, null),
    ];

    private static string ReadAndParse(string path)
    {
        Check(File.Exists(path), $"Missing file: {path}");
        var src = File.ReadAllText(path);
        var script = new Script(CoreModules.None);
        script.LoadString(src, null, Path.GetFileName(path));
        return src;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Run(string name, Action body)
    {
        try
        {
            body();
            passed++;
            Console.WriteLine($"  PASS  {name}");
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine($"  FAIL  {name}: {ex.Message}");
        }
    }
}
