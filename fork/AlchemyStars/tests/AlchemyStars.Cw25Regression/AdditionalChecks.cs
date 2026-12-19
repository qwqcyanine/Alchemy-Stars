using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using AlchemyStars.Engine;
using MoonSharp.Interpreter;
using RedFox.Graphics3D;

namespace AlchemyStars.Cw25Regression;

internal static class AdditionalChecks
{
    // Bump both whenever Qc/Cw25/Lua/cw_cod_runtime.lua is modified!
    private const int ExpectedRuntimeVersion = 4;
    private const string ExpectedRuntimeSha256 = "be5171a5231952d3c32bf5fdc5ddeac1906df407bd28146c09e81eeb4a0fe550";

    public static void RunAll(
        Action<string, Action> run,
        Action<bool, string> check,
        Action<string, string> parseLua,
        Cod20Stats stats)
    {
        run("fixture stats: all 9 golden weapons resolve", () =>
        {
            foreach (var spec in Fixtures.GoldenSpecs)
            {
                var found = stats.Find(spec.StatsToken);
                check(found is not null, $"Stats token {spec.StatsToken} did not resolve in fixture JSON");
            }
        });

        run("runtime version guard: SHA-256 matches Cw25Runtime.Version", () =>
        {
            var raw = Cw25Runtime.RawTemplate.Replace("\r\n", "\n").Replace("\r", "\n");
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
            check(Cw25Runtime.Version == ExpectedRuntimeVersion && hash == ExpectedRuntimeSha256,
                $"cw_cod_runtime.lua changed (sha256={hash}, Version={Cw25Runtime.Version}); " +
                $"increment Cw25Runtime.Version and update ExpectedRuntimeVersion/ExpectedRuntimeSha256 in AdditionalChecks.cs.");
        });

        run("runtime pure Lua AST & prediction safety: zero timer.Simple, zero self.BaseClass, and valid Lua 5.2 AST", () =>
        {
            var script = new Script(CoreModules.None);
            script.LoadString(Cw25Runtime.Source, null, Cw25Runtime.FileName);
            script.LoadString(Cw25Runtime.BaseSwepShell, null, "weapon_cw_cod_base.lua");
            check(!Cw25Runtime.Source.Contains("timer.Simple(", StringComparison.Ordinal),
                "cw_cod_runtime.lua must use CurTime() state machines instead of timer.Simple");
            check(!Cw25Runtime.Source.Contains("self.BaseClass", StringComparison.Ordinal),
                "cw_cod_runtime.lua must not invoke self.BaseClass (causes infinite tail-call recursion under 2-level SWEP inheritance)");
            check(Cw25Runtime.BaseSwepShell.Contains("SWEP.Base = \"cw_base\"", StringComparison.Ordinal),
                "weapon_cw_cod_base shell must inherit from cw_base");
        });

        run("runtime gmod 2-level TableInherit: zero infinite recursion across all 15 overridden methods", () =>
        {
            var script = new Script(CoreModules.Basic | CoreModules.Table | CoreModules.TableIterators | CoreModules.String | CoreModules.Math);
            script.DoString("""
                AddCSLuaFile = function() end
                CLIENT = true
                SERVER = true
                CW_IDLE = 0
                CW_AIMING = 1
                CW_CUSTOMIZE = 2
                CW_HOLSTER_START = 3
                CW_HOLSTER_END = 4
                IN_USE = 32
                IN_ATTACK2 = 2048
                DMG_BULLET = 2
                TRACER_LINE_AND_WHIZ = 4
                HITGROUP_HEAD = 1
                game = { AddAmmoType = function() end, SinglePlayer = function() return false end }
                language = { Add = function() end }
                Material = function() return {} end
                hook = { Add = function() end, Run = function() end }
                effects = { Register = function() end }
                scripted_ents = { Register = function() end }
                engine = { TickInterval = function() return 0.015 end }
                CurTime = function() return 10 end
                UnPredictedCurTime = function() return 10 end
                RealTime = function() return 10 end
                IsValid = function(x) return x ~= nil and x ~= false end
                IsEntity = function() return false end
                istable = function(x) return type(x) == "table" end
                isstring = function(x) return type(x) == "string" end
                Vector = function(x, y, z) return { x = x or 0, y = y or 0, z = z or 0 } end
                Color = function(r, g, b, a) return { r = r, g = g, b = b, a = a } end
                bit = { band = function() return 0 end, bor = function() return 0 end }
                math.Clamp = function(v, lo, hi) if v < lo then return lo elseif v > hi then return hi else return v end end
                Lerp = function(t, a, b) return a + (b - a) * t end
                table.Copy = function(t)
                    local out = {}
                    for k, v in pairs(t) do
                        if type(v) == "table" then out[k] = table.Copy(v) else out[k] = v end
                    end
                    return out
                end
                table.Merge = function(dest, src)
                    for k, v in pairs(src) do
                        if type(v) == "table" and type(dest[k]) == "table" then
                            table.Merge(dest[k], v)
                        else
                            dest[k] = v
                        end
                    end
                    return dest
                end

                local BaseClassTable = {}
                baseclass = {
                    Get = function(name)
                        if SWEP then SWEP.Base = name end
                        BaseClassTable[name] = BaseClassTable[name] or {}
                        return BaseClassTable[name]
                    end,
                    Set = function(name, tab)
                        if not BaseClassTable[name] then
                            BaseClassTable[name] = tab
                        else
                            table.Merge(BaseClassTable[name], tab)
                        end
                        BaseClassTable[name].ThisClass = name
                    end
                }

                local WeaponList = {}
                local function TableInherit(t, base)
                    for k, v in pairs(base) do
                        if t[k] == nil then
                            t[k] = v
                        elseif k ~= "BaseClass" and istable(t[k]) and istable(v) then
                            TableInherit(t[k], v)
                        end
                    end
                    t.BaseClass = base
                    return t
                end
                weapons = {
                    GetStored = function(name) return WeaponList[name] end,
                    Register = function(t, name)
                        t.ClassName = name
                        WeaponList[name] = t
                    end,
                    Get = function(name)
                        local stored = WeaponList[name]
                        if not stored then return nil end
                        local ret = {}
                        for k, v in pairs(stored) do
                            ret[k] = istable(v) and table.Copy(v) or v
                        end
                        ret.Base = ret.Base or "weapon_base"
                        if ret.Base ~= name then
                            local base = weapons.Get(ret.Base)
                            if base then ret = TableInherit(ret, base) end
                        end
                        return ret
                    end,
                    OnLoaded = function()
                        for k in pairs(WeaponList) do
                            baseclass.Set(k, weapons.Get(k))
                        end
                    end
                }

                CALLS = {}
                local methods = {
                    "CalculateEffectiveRange", "CreateMuzzle", "Deploy", "PrimaryAttack", "SecondaryAttack",
                    "Reload", "beginReload", "finishReload", "FireBullet", "enableM203", "disableM203",
                    "fireM203", "reloadM203", "isReloadingM203", "IndividualThink"
                }
                local cwBase = {
                    Initialize = function() end
                }
                for _, m in ipairs(methods) do
                    CALLS[m] = 0
                    cwBase[m] = function(self)
                        CALLS[m] = CALLS[m] + 1
                        if m == "Deploy" then return true end
                        if m == "isReloadingM203" then return false end
                    end
                end
                weapons.Register(cwBase, "cw_base")
                """);

            // Load runtime v4 & base shell with global SWEP == nil during runtime load (matches real GMod autorun order)
            script.DoString(Cw25Runtime.Source, null, Cw25Runtime.FileName);
            script.DoString("""
                SWEP = {}
                """);
            script.DoString(Cw25Runtime.BaseSwepShell, null, "weapon_cw_cod_base.lua");
            script.DoString("""
                weapons.Register(SWEP, "weapon_cw_cod_base")
                SWEP = nil

                local leaf = {
                    Base = "weapon_cw_cod_base",
                    Primary = { ClipSize = 30, Ammo = "AR2" },
                    Animations = { idle = "idle" },
                    CodFeatures = { baseAnims = { idle = "idle" } },
                    GetOwner = function() return nil end,
                    Clip1 = function() return 30 end,
                    isReloading = function() return false end,
                }
                weapons.Register(leaf, "cw_iw7_test")
                weapons.OnLoaded()

                local wep = weapons.Get("cw_iw7_test")
                assert(wep.BaseClass and wep.BaseClass.ClassName == "weapon_cw_cod_base",
                    "Expected 2-level TableInherit where leaf.BaseClass == weapon_cw_cod_base")
                assert(baseclass.Get("cw_base").ThisClass == "cw_base",
                    "Expected cw_base registered in baseclass table")

                wep:CalculateEffectiveRange()
                wep:CreateMuzzle()
                wep:Deploy()
                wep:PrimaryAttack()
                wep:SecondaryAttack()
                wep:Reload()
                wep:beginReload()
                wep:finishReload()
                wep:FireBullet(30, 0.01, 0, 1)
                wep:enableM203()
                wep:disableM203(true)
                wep:fireM203(true)
                wep:reloadM203()
                wep:isReloadingM203()
                wep:IndividualThink()
                """);

            var calls = script.Globals.Get("CALLS").Table;
            string[] allMethods =
            [
                "CalculateEffectiveRange", "CreateMuzzle", "Deploy", "PrimaryAttack", "SecondaryAttack",
                "Reload", "beginReload", "finishReload", "FireBullet", "enableM203", "disableM203",
                "fireM203", "reloadM203", "isReloadingM203", "IndividualThink"
            ];
            foreach (var m in allMethods)
            {
                var count = (int)calls.Get(m).Number;
                check(count == 1, $"Expected cw_base.{m} to be called exactly once, got {count}");
            }
        });

        run("runtime cleanup: deletes legacy, pre-v3 iw7 runtime, and older versions while keeping newer", () =>
        {
            var tmpLua = Path.Combine(Path.GetTempPath(), "Cw25RuntimeClean_" + Guid.NewGuid().ToString("N")[..8]);
            var autorun = Path.Combine(tmpLua, "autorun");
            Directory.CreateDirectory(autorun);
            try
            {
                var legacy = Path.Combine(autorun, Cw25Runtime.LegacyFileName);
                var oldIw7 = Path.Combine(autorun, "cw_cod_iw7_runtime_v002.lua");
                var older = Path.Combine(autorun, "cw_cod_runtime_v001.lua");
                var newer = Path.Combine(autorun, "cw_cod_runtime_v999.lua");
                File.WriteAllText(legacy, "-- legacy");
                File.WriteAllText(oldIw7, "-- old v2");
                File.WriteAllText(older, "-- older v1");
                File.WriteAllText(newer, "-- newer v999");

                Cw25Runtime.WriteTo(tmpLua);

                check(!File.Exists(legacy), "Legacy cw_cod_iw7_common.lua should have been deleted");
                check(!File.Exists(oldIw7), "Pre-v3 cw_cod_iw7_runtime_v002.lua should have been deleted");
                check(!File.Exists(older), "Older cw_cod_runtime_v001.lua should have been deleted");
                check(File.Exists(Path.Combine(autorun, Cw25Runtime.FileName)), $"Current {Cw25Runtime.FileName} should exist");
                check(File.Exists(Path.Combine(tmpLua, "weapons", Cw25Runtime.BaseClassName, "shared.lua")), "weapon_cw_cod_base/shared.lua should exist");
                check(File.Exists(newer), "Newer cw_cod_runtime_v999.lua must not be deleted");
            }
            finally
            {
                try { Directory.Delete(tmpLua, recursive: true); } catch { }
            }
        });

        run("stats lookup: _mpr and _mpl suffixes resolve cleanly from _mp or bare weapon slug", () =>
        {
            var tmpStatsDir = Path.Combine(Path.GetTempPath(), "iw7_mpr_test_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tmpStatsDir);
            var tmpStatsFile = Path.Combine(tmpStatsDir, "iw7_weapons.json");
            try
            {
                File.WriteAllText(tmpStatsFile, """
                    {
                      "weapons": [
                        {
                          "name": "iw7_cheytac_mpr",
                          "display_name": "Widowmaker",
                          "weap_class": "sniper",
                          "fire_type": "burst",
                          "burst_count": 2,
                          "clip_size": 12,
                          "rpm": 400,
                          "damage": [95, 85],
                          "range_m": [50]
                        },
                        {
                          "name": "iw7_ump45_mpl",
                          "display_name": "HVR",
                          "weap_class": "smg",
                          "fire_type": "fullauto",
                          "clip_size": 26,
                          "rpm": 750,
                          "damage": [100, 34, 22],
                          "range_m": [15, 30]
                        }
                      ],
                      "magazines": [],
                      "attachment_mods": {}
                    }
                    """);
                var mprStats = Cod20Stats.Load(tmpStatsFile)!;
                var widow = mprStats.Find("iw7_cheytac_mp") ?? mprStats.Find("iw7_cheytac");
                check(widow is not null && widow.BurstCount == 2 && widow.ClipSize == 12,
                    "Widowmaker (iw7_cheytac_mpr) must resolve when queried as iw7_cheytac_mp or iw7_cheytac");
                check(widow!.Prefix == "iw7_cheytac_", $"Expected prefix 'iw7_cheytac_', got '{widow.Prefix}'");

                var hvr = mprStats.Find("iw7_ump45_mp");
                check(hvr is not null && hvr.ClipSize == 26,
                    "HVR (iw7_ump45_mpl) must resolve when queried as iw7_ump45_mp");
                check(hvr!.Prefix == "iw7_ump45_", $"Expected prefix 'iw7_ump45_', got '{hvr.Prefix}'");
            }
            finally
            {
                try { Directory.Delete(tmpStatsDir, recursive: true); } catch { }
            }
        });

        run("special-IK solver: right-hand un-notetracked excursion, loop off-grip, and broken notetrack repairs", () =>
        {
            // 1) KBAR-32 (ar57_reload_empty): un-notetracked right hand leaves grip mid-reload and returns at end.
            var n1 = 60;
            var exc1 = new float[n1];
            for (var i = 0; i < n1; i++)
                exc1[i] = (i >= 12 && i <= 44) ? 14f : 0.3f;
            var w1 = Cw25IkSolver.BuildHandWeights([], exc1, n1, allowFkAutoRelease: true, minReleaseFrames: 5, minReturnFrames: 9);
            check(w1[0] > 0.98f && w1[^1] > 0.98f, $"ar57 right hand should hold grip at boundaries (w0={w1[0]}, wEnd={w1[^1]})");
            check(w1[28] < 0.02f, $"ar57 right hand must auto-release to 0 mid-reload (wMid={w1[28]})");

            // 2) S-Ravage (spas12_reload_loop): starts AND ends off-grip (18+ cm excursion, notes=[]). Must stay 0.0 throughout!
            var n2 = 18;
            var exc2 = Enumerable.Repeat(18.7f, n2).ToArray();
            var w2 = Cw25IkSolver.BuildHandWeights([], exc2, n2, allowFkAutoRelease: true, minReleaseFrames: 5, minReturnFrames: 9);
            check(w2.All(v => v < 0.01f), $"spas12 reload_loop off-grip hand must stay at 0.0 throughout (max={w2.Max()})");

            // 3a) Kendall 44 (g18_reload right hand): bogus typoed ik_in at frame 47 on a hand that never leaves grip (<0.6 cm).
            var n3 = 60;
            var excStationary = Enumerable.Repeat(0.4f, n3).ToArray();
            var bogusKeys = new List<AnimationKeyFrame<float, float>> { new(47, 0f), new(51, 1f) };
            var w3a = Cw25IkSolver.BuildHandWeights(bogusKeys, excStationary, n3, allowFkAutoRelease: true, minReleaseFrames: 5, minReturnFrames: 9);
            check(w3a.Min() > 0.98f, $"Bogus ik_in on stationary hand must be ignored (min={w3a.Min()})");

            // 3b) DMR-1 (m1_reload right hand): only trailing ik_in authored, hand starts on grip (f0..12), leaves f13..45, returns f48..59.
            var excM1 = new float[n3];
            for (var i = 0; i < n3; i++)
                excM1[i] = (i >= 14 && i <= 45) ? 12f : 0.4f;
            var trailingOnlyKeys = new List<AnimationKeyFrame<float, float>> { new(47, 0f), new(52, 1f) };
            var w3b = Cw25IkSolver.BuildHandWeights(trailingOnlyKeys, excM1, n3, allowFkAutoRelease: true, minReleaseFrames: 5, minReturnFrames: 9);
            check(w3b[0] > 0.98f && w3b[5] > 0.9f, $"Missing leading ik_out must keep frame 0 on grip (w0={w3b[0]}, w5={w3b[5]})");
            check(w3b[28] < 0.02f && w3b[^1] > 0.98f, $"Missing leading ik_out must drop mid-reload and return at end (wMid={w3b[28]}, wEnd={w3b[^1]})");

            // 4) FHR-40 (fhr40_reload_empty): ik_out drops to 0 without trailing ik_in_end, but hand returns to grip at end.
            var excFhr = new float[n3];
            for (var i = 0; i < n3; i++)
                excFhr[i] = (i >= 10 && i <= 42) ? 16f : 0.35f;
            var openOutKeys = new List<AnimationKeyFrame<float, float>> { new(6, 1f), new(10, 0f) };
            var w4a = Cw25IkSolver.BuildHandWeights(openOutKeys, excFhr, n3, allowFkAutoRelease: true, minReleaseFrames: 5, minReturnFrames: 11);
            check(w4a[0] > 0.98f && w4a[25] < 0.02f && w4a[^1] > 0.98f,
                $"Missing trailing ik_in_end must smoothly return to 1.0 when FK returns to grip (w0={w4a[0]}, w25={w4a[25]}, wEnd={w4a[^1]})");

            // Contrast with shotgun reload_start where hand intentionally stays off-grip at final frame: must end at 0.0!
            var excStart = new float[20];
            for (var i = 0; i < 20; i++)
                excStart[i] = i < 5 ? 0.3f : 18f;
            var startKeys = new List<AnimationKeyFrame<float, float>> { new(3, 1f), new(7, 0f) };
            var w4b = Cw25IkSolver.BuildHandWeights(startKeys, excStart, 20, allowFkAutoRelease: true, minReleaseFrames: 5, minReturnFrames: 9);
            check(w4b[0] > 0.98f && w4b[^1] < 0.02f, $"Shotgun reload_start must remain released at final frame (w0={w4b[0]}, wEnd={w4b[^1]})");
        });

        run("akimbo filter & dual-mode / charge planning: authentic IW7 transformations and identical-pair akimbo", () =>
        {
            check(QcProjectGenerator.IsSingleHandAkimboClip("idle_l") && QcProjectGenerator.IsSingleHandAkimboClip("fire_rhand")
                && QcProjectGenerator.IsSingleHandAkimboClip("akimbo_switch_l") && QcProjectGenerator.IsSingleHandAkimboClip("reload_fast_akimbo_r"),
                "Single-hand akimbo clips must be filtered from main VM");
            check(!QcProjectGenerator.IsSingleHandAkimboClip("fire_ar") && !QcProjectGenerator.IsSingleHandAkimboClip("reload_shotty")
                && !QcProjectGenerator.IsSingleHandAkimboClip("switch_to_akimbo"),
                "Main VM alt-mode clips must not be misclassified as single-hand akimbo clips");

            // RPR Evo (RipperAr) + G-Rail (AdsCharge) + M.2187 (AkimboAttachment) + Type-2 (AkimboSplit live mode)
            var baseSeqs = new Dictionary<string, (int Frames, int? MagFrame, string Body)>(StringComparer.Ordinal)
            {
                ["idle"] = (60, null, ""),
                ["fire"] = (10, null, ""),
                ["reload"] = (60, 38, ""),
                ["draw"] = (20, null, ""),
                ["holster"] = (18, null, ""),
                ["mode_to_alt"] = (20, null, ""),
                ["mode_from_alt"] = (20, null, ""),
                ["idle_ar"] = (60, null, ""),
                ["fire_ar"] = (12, null, ""),
            };
            var ripperPlan = Cw25Planner.Plan(new Cw25Weapon("iw7_ripper", "models/v.mdl", "models/w.mdl", true, [], baseSeqs,
                AltSight: (new Vector3(-2.1f, -3f, 0.9f), Vector3.Zero)), null);
            check(ripperPlan.AltMode is { Kind: "ripper_ar" } && ripperPlan.AltMode.AltSight is not null, "RPR Evo must plan ripper_ar AltMode");

            var gaussPlan = Cw25Planner.Plan(new Cw25Weapon("iw7_gauss", "models/v.mdl", "models/w.mdl", true, [], baseSeqs), null);
            check(gaussPlan.AdsCharge is { MaxDamageMult: > 2.0f }, "G-Rail must plan AdsCharge");

            var akSpec = new Cw25AkimboSpec("models/v_ak.mdl", "shoot", "ak.qc", 1.8f, 2.3f, 0.6f,
                IsIdenticalPair: true, HasSwitchAnim: true, SwitchDuration: 0.65f,
                Sequences: new Dictionary<string, (int, int?, string)> { ["akimbo_idle"] = (60, null, ""), ["akimbo_rechamber_l"] = (22, null, ""), ["akimbo_rechamber_r"] = (22, null, "") });
            var m2187Plan = Cw25Planner.Plan(new Cw25Weapon("iw7_mod2187", "models/v.mdl", "models/w.mdl", true, [], baseSeqs, Akimbo: akSpec), null);
            check(m2187Plan.EmitAkimboSlotAttachment, "M.2187 must emit C-menu Akimbo attachment");

            var type2Plan = Cw25Planner.Plan(new Cw25Weapon("iw7_fmg", "models/v.mdl", "models/w.mdl", true, [], baseSeqs, Akimbo: akSpec), null);
            check(type2Plan.AltMode is { Kind: "akimbo_split" } && !type2Plan.EmitAkimboSlotAttachment,
                "Type-2 must use live [E + RMB] akimbo_split AltMode instead of redundant C-menu Conversion attachment");
        });

        run("profile table: all 48 canonical IW7 weapons resolve", () =>
        {
            check(Iw7WeaponProfiles.All.Count == 48, $"Expected 48 profiles, found {Iw7WeaponProfiles.All.Count}");
            foreach (var (weaponId, slug, _) in Fixtures.AllIw7Weapons)
            {
                var byId = Iw7WeaponProfiles.Resolve(weaponId, null);
                var bySlug = Iw7WeaponProfiles.Resolve(null, slug);
                var bySwep = Iw7WeaponProfiles.Resolve(null, "cw_" + slug);
                check(byId is not null, $"Failed to resolve profile by weaponId '{weaponId}'");
                check(bySlug is not null && bySlug.Id == byId!.Id, $"Slug '{slug}' did not resolve same profile as '{weaponId}'");
                check(bySwep is not null && bySwep.Id == byId!.Id, $"SWEP class 'cw_{slug}' did not resolve same profile");
            }
            check(Iw7WeaponProfiles.NormalizeId("iw7_ump45_mpr") == "ump45", "Expected _mpr suffix stripped");
            check(Iw7WeaponProfiles.NormalizeId("iw7_cheytac_mpl") == "cheytac", "Expected _mpl suffix stripped");
        });

        run("profile table: exact ID matching prevents substring collisions", () =>
        {
            check(Iw7WeaponProfiles.NormalizeId("iw7_m1c_mp") == "m1c", "iw7_m1c_mp must normalize to m1c, not m1");
            check(Iw7WeaponProfiles.Resolve("iw7_m1c_mp", "iw7_m1c")!.Bones == Iw7BoneRules.None, "m1c must not inherit m1 EnBlocClip bone rule");
            check(Iw7WeaponProfiles.Resolve("iw7_m1_mp", "iw7_m1")!.Bones == Iw7BoneRules.EnBlocClip, "m1 must carry EnBlocClip bone rule");
            check(Iw7WeaponProfiles.NormalizeId("iw7_spasc_mp") == "spasc", "iw7_spasc_mp must normalize to spasc");
            check(Iw7WeaponProfiles.NormalizeId("iw7_cheytacc_mp") == "cheytacc", "iw7_cheytacc_mp must normalize to cheytacc");
            check(Iw7WeaponProfiles.Resolve(null, "my_kbs_custom") is null, "Non-IW7 custom name must not match kbs profile");
            check(Iw7WeaponProfiles.Resolve(null, "iw7_m1_test") is null, "Unknown iw7_m1_test must not match m1 profile");
            check(Iw7WeaponProfiles.Resolve(null, "custom_rvn_rifle") is null, "Non-IW7 name with rvn substring must not match rvn profile");
        });

        run("energy rule: unified Cw25Traits.IsEnergyWeapon agrees across stats and profiles", () =>
        {
            var sdfar = stats.Find("iw7_sdfar_mp")!;
            check(Cw25Traits.IsEnergyWeapon(sdfar, Iw7WeaponProfiles.Resolve(sdfar.Name, "iw7_sdfar")), "R3K (iw7_sdfar) must be energy");
            foreach (var ballisticToken in new[] { "iw7_m4_mp", "iw7_arclassic_mp", "iw7_ba50cal_mp", "iw7_spasc_mp", "iw7_mod2187_mp", "iw7_m1_mp", "iw7_fhr_mp", "iw7_lockon_mp" })
            {
                var w = stats.Find(ballisticToken)!;
                check(!Cw25Traits.IsEnergyWeapon(w, Iw7WeaponProfiles.Resolve(w.Name, ballisticToken)), $"{ballisticToken} must be ballistic");
            }
            var strippedDcm8 = sdfar with { Name = "iw7_sdfshotty_mp", PenetrateType = 0, AllowedViewModels = null, Attachments = ["reflex"] };
            check(Cw25Traits.IsEnergyWeapon(strippedDcm8, Iw7WeaponProfiles.Resolve("iw7_sdfshotty_mp", "iw7_sdfshotty")),
                "DCM-8 (iw7_sdfshotty) profile must resolve as energy even without AllowedViewModels");
            check(Cw25Traits.IsEnergyWeapon(null, Iw7WeaponProfiles.Resolve(null, "iw7_sonic")),
                "Banshee (iw7_sonic) profile must resolve as energy even without stats");
        });
    }
}
