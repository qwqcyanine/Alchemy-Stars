using System.Security.Cryptography;
using System.Text;
using AlchemyStars.Engine;
using MoonSharp.Interpreter;

namespace AlchemyStars.Cw25Regression;

internal static class AdditionalChecks
{
    // Bump both whenever Qc/Lua/cw_cod_iw7_runtime.lua is modified!
    private const int ExpectedRuntimeVersion = 1;
    private const string ExpectedRuntimeSha256 = "e22b121ce7e9ed188d0c89720e0f6d2e7136ea676b889320d646cb7661a6910f";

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
                var older = Path.Combine(autorun, "cw_cod_iw7_runtime_v000.lua");
                var newer = Path.Combine(autorun, "cw_cod_iw7_runtime_v999.lua");
                File.WriteAllText(legacy, "-- legacy");
                File.WriteAllText(older, "-- older");
                File.WriteAllText(newer, "-- newer");

                Cw25Runtime.WriteTo(tmpLua);

                check(!File.Exists(legacy), "Legacy cw_cod_iw7_common.lua should have been deleted");
                check(!File.Exists(older), "Older cw_cod_iw7_runtime_v000.lua should have been deleted");
                check(File.Exists(Path.Combine(autorun, Cw25Runtime.FileName)), $"Current {Cw25Runtime.FileName} should exist");
                check(File.Exists(newer), "Newer cw_cod_iw7_runtime_v999.lua must not be deleted");
            }
            finally
            {
                try { Directory.Delete(tmpLua, recursive: true); } catch { }
            }
        });
    }
}
