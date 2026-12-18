using System.Security.Cryptography;
using System.Text;
using AlchemyStars.Engine;
using MoonSharp.Interpreter;

namespace AlchemyStars.Cw25Regression;

internal static class AdditionalChecks
{
    // Bump both whenever Qc/Lua/cw_cod_iw7_runtime.lua is modified!
    private const int ExpectedRuntimeVersion = 2;
    private const string ExpectedRuntimeSha256 = "808cb6820bdc1b2a90fc0b06beacd3a46acd912275b98f3bc2f258ff5ecafa04";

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
                $"cw_cod_iw7_runtime.lua changed (sha256={hash}, Version={Cw25Runtime.Version}); " +
                $"increment Cw25Runtime.Version and update ExpectedRuntimeVersion/ExpectedRuntimeSha256 in AdditionalChecks.cs.");
        });

        run("runtime pure Lua AST: parses without GLua workarounds", () =>
        {
            var script = new Script(CoreModules.None);
            script.LoadString(Cw25Runtime.Source, null, Cw25Runtime.FileName);
        });

        run("runtime cleanup: deletes legacy and older versions while keeping newer", () =>
        {
            var tmpLua = Path.Combine(Path.GetTempPath(), "Cw25RuntimeClean_" + Guid.NewGuid().ToString("N")[..8]);
            var autorun = Path.Combine(tmpLua, "autorun");
            Directory.CreateDirectory(autorun);
            try
            {
                var legacy = Path.Combine(autorun, Cw25Runtime.LegacyFileName);
                var older = Path.Combine(autorun, "cw_cod_iw7_runtime_v001.lua");
                var newer = Path.Combine(autorun, "cw_cod_iw7_runtime_v999.lua");
                File.WriteAllText(legacy, "-- legacy");
                File.WriteAllText(older, "-- older");
                File.WriteAllText(newer, "-- newer");

                Cw25Runtime.WriteTo(tmpLua);

                check(!File.Exists(legacy), "Legacy cw_cod_iw7_common.lua should have been deleted");
                check(!File.Exists(older), "Older cw_cod_iw7_runtime_v001.lua should have been deleted");
                check(File.Exists(Path.Combine(autorun, Cw25Runtime.FileName)), $"Current {Cw25Runtime.FileName} should exist");
                check(File.Exists(newer), "Newer cw_cod_iw7_runtime_v999.lua must not be deleted");
            }
            finally
            {
                try { Directory.Delete(tmpLua, recursive: true); } catch { }
            }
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
