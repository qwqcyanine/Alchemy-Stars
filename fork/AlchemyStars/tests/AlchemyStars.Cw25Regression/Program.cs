using System.Text;
using AlchemyStars.Engine;
using MoonSharp.Interpreter;

namespace AlchemyStars.Cw25Regression;

internal static class Program
{
    private static int passed;
    private static int failed;

    private static int Main(string[] args)
    {
        var updateGolden = args.Contains("--update-golden", StringComparer.OrdinalIgnoreCase);
        var smokeDir = GetOption(args, "--smoke-dir");
        var dumpMatrixDir = GetOption(args, "--dump-matrix");
        var statsPath = GetOption(args, "--stats");

        var projectDir = ResolveProjectDir();
        var fixtureStatsPath = Path.Combine(projectDir, "fixtures", "iw7_weapons.fixture.json");
        var goldenRoot = Path.Combine(projectDir, "golden");

        if (dumpMatrixDir is not null)
        {
            var matrixStatsFile = statsPath ?? fixtureStatsPath;
            var matrixStats = Cod20Stats.Load(matrixStatsFile)
                ?? throw new InvalidOperationException($"Failed to load stats from {matrixStatsFile}");
            DumpMatrix(Path.GetFullPath(dumpMatrixDir), matrixStats);
            Console.WriteLine($"Dumped 48-weapon CW2.5 matrix to {Path.GetFullPath(dumpMatrixDir)}");
            return 0;
        }

        var stats = Cod20Stats.Load(fixtureStatsPath)
            ?? throw new InvalidOperationException($"Missing fixture stats at {fixtureStatsPath}");

        var tempRoot = Path.Combine(Path.GetTempPath(), "AlchemyStarsCw25Reg_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempRoot);

        try
        {
            string? firstAutorunPath = null;
            string? firstBaseSwepPath = null;
            foreach (var spec in Fixtures.GoldenSpecs)
            {
                var outDir = Path.Combine(tempRoot, spec.Slug);
                Directory.CreateDirectory(outDir);
                var weapon = Fixtures.BuildWeapon(spec, stats);
                var luaDir = Cw25Lua.Write(outDir, weapon);

                var sharedPath = Path.Combine(luaDir, "weapons", "cw_" + spec.Slug, "shared.lua");
                var baseSwepPath = Path.Combine(luaDir, "weapons", Cw25Runtime.BaseClassName, "shared.lua");
                var attsPath = Path.Combine(luaDir, "cw", "shared", "attachments", $"cw_{spec.Slug}_atts.lua");
                var autorunFiles = Directory.GetFiles(Path.Combine(luaDir, "autorun"), "*.lua").OrderBy(f => f, StringComparer.Ordinal).ToArray();

                Run($"lua syntax & declarative contract: {spec.Slug}", () =>
                {
                    Check(File.Exists(sharedPath), $"Missing {sharedPath}");
                    Check(File.Exists(baseSwepPath), $"Missing {baseSwepPath}");
                    Check(File.Exists(attsPath), $"Missing {attsPath}");
                    Check(autorunFiles.Length == 1, $"Expected 1 autorun file, found {autorunFiles.Length}");
                    ParseLuaFile(sharedPath);
                    ParseLuaFile(attsPath);
                    var sharedSrc = File.ReadAllText(sharedPath);
                    Check(sharedSrc.Contains("SWEP.Base = \"weapon_cw_cod_base\"", StringComparison.Ordinal), $"{spec.Slug}: missing weapon_cw_cod_base");
                    Check(sharedSrc.Contains("SWEP.CodFeatures = {", StringComparison.Ordinal), $"{spec.Slug}: missing SWEP.CodFeatures");
                    Check(!sharedSrc.Contains("function SWEP:", StringComparison.Ordinal), $"{spec.Slug}: must contain zero inline function SWEP: methods");
                    Check(!sharedSrc.Contains("timer.Simple", StringComparison.Ordinal), $"{spec.Slug}: must contain zero timer.Simple calls");
                });

                firstAutorunPath ??= autorunFiles.FirstOrDefault();
                firstBaseSwepPath ??= baseSwepPath;

                var goldenWeaponDir = Path.Combine(goldenRoot, spec.Slug);
                var goldenShared = Path.Combine(goldenWeaponDir, "shared.lua");
                var goldenAtts = Path.Combine(goldenWeaponDir, $"cw_{spec.Slug}_atts.lua");

                if (updateGolden)
                {
                    Directory.CreateDirectory(goldenWeaponDir);
                    File.WriteAllText(goldenShared, NormalizeLf(File.ReadAllText(sharedPath)), new UTF8Encoding(false));
                    File.WriteAllText(goldenAtts, NormalizeLf(File.ReadAllText(attsPath)), new UTF8Encoding(false));
                }
                else
                {
                    Run($"golden: {spec.Slug}", () =>
                    {
                        AssertGoldenEqual(goldenShared, sharedPath);
                        AssertGoldenEqual(goldenAtts, attsPath);
                    });
                }
            }

            if (firstAutorunPath is not null)
            {
                var autorunName = Path.GetFileName(firstAutorunPath);
                var goldenAutorunDir = Path.Combine(goldenRoot, "_autorun");
                var goldenAutorun = Path.Combine(goldenAutorunDir, autorunName);

                Run($"lua syntax: autorun ({autorunName})", () => ParseLuaFile(firstAutorunPath));

                if (updateGolden)
                {
                    if (Directory.Exists(goldenAutorunDir))
                        foreach (var old in Directory.GetFiles(goldenAutorunDir, "*.lua"))
                            File.Delete(old);
                    Directory.CreateDirectory(goldenAutorunDir);
                    File.WriteAllText(goldenAutorun, NormalizeLf(File.ReadAllText(firstAutorunPath)), new UTF8Encoding(false));
                }
                else
                {
                    Run($"golden: autorun ({autorunName})", () => AssertGoldenEqual(goldenAutorun, firstAutorunPath));
                }
            }

            if (firstBaseSwepPath is not null)
            {
                var goldenBaseDir = Path.Combine(goldenRoot, "_base");
                var goldenBase = Path.Combine(goldenBaseDir, "weapon_cw_cod_base.lua");
                Run("lua syntax: weapon_cw_cod_base", () => ParseLuaFile(firstBaseSwepPath));
                if (updateGolden)
                {
                    Directory.CreateDirectory(goldenBaseDir);
                    File.WriteAllText(goldenBase, NormalizeLf(File.ReadAllText(firstBaseSwepPath)), new UTF8Encoding(false));
                }
                else
                {
                    Run("golden: weapon_cw_cod_base", () => AssertGoldenEqual(goldenBase, firstBaseSwepPath));
                }
            }

            if (smokeDir is { Length: > 0 } sd && Directory.Exists(sd))
            {
                var luaFiles = Directory.GetFiles(sd, "*.lua", SearchOption.AllDirectories)
                    .OrderBy(f => f, StringComparer.Ordinal).ToArray();
                Run($"lua syntax: smoke-dir ({luaFiles.Length} files)", () =>
                {
                    Check(luaFiles.Length > 0, $"No .lua files found under {sd}");
                    foreach (var file in luaFiles)
                        ParseLuaFile(file);
                });
            }

            AdditionalChecks.RunAll(Run, Check, ParseLuaString, stats);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }

        if (updateGolden)
            Console.WriteLine($"Updated golden files under {goldenRoot}");

        Console.WriteLine($"CW2.5 Regression: {passed} passed, {failed} failed.");
        return failed == 0 ? 0 : 1;
    }

    private static void DumpMatrix(string outRoot, Cod20Stats stats)
    {
        if (Directory.Exists(outRoot))
            Directory.Delete(outRoot, recursive: true);
        Directory.CreateDirectory(outRoot);

        string? autorunCopied = null;
        foreach (var (weaponId, slug, display) in Fixtures.AllIw7Weapons)
        {
            var cod = stats.Find(weaponId) ?? stats.Find(slug);
            var spec = Fixtures.SpecForMatrixWeapon(weaponId, slug, display, cod);
            var weapon = Fixtures.BuildWeapon(spec, stats);

            var tmp = Path.Combine(outRoot, "_tmp_" + slug);
            var luaDir = Cw25Lua.Write(tmp, weapon);

            var dstDir = Path.Combine(outRoot, slug);
            Directory.CreateDirectory(dstDir);
            File.Copy(Path.Combine(luaDir, "weapons", "cw_" + slug, "shared.lua"), Path.Combine(dstDir, "shared.lua"), true);
            File.Copy(Path.Combine(luaDir, "cw", "shared", "attachments", $"cw_{slug}_atts.lua"), Path.Combine(dstDir, $"cw_{slug}_atts.lua"), true);

            if (autorunCopied is null)
            {
                var ar = Directory.GetFiles(Path.Combine(luaDir, "autorun"), "*.lua").First();
                var arDst = Path.Combine(outRoot, "_autorun");
                Directory.CreateDirectory(arDst);
                File.Copy(ar, Path.Combine(arDst, Path.GetFileName(ar)), true);
                autorunCopied = ar;
            }
            Directory.Delete(tmp, recursive: true);
        }
    }

    private static void ParseLuaFile(string path)
    {
        var code = File.ReadAllText(path);
        ParseLuaString(code, path);
    }

    private static void ParseLuaString(string code, string chunkName)
    {
        // Garry's Mod LuaJIT adds the `continue` loop statement (not in standard Lua 5.2).
        // Map standalone `continue` before `end` to `break` for AST syntax validation (never executed).
        var normalized = System.Text.RegularExpressions.Regex.Replace(
            code,
            @"(?<=\b(?:then|do|else)\s+)continue(?=\s+end\b)",
            "break");
        var script = new Script(CoreModules.None);
        try
        {
            script.LoadString(normalized, null, chunkName);
        }
        catch (SyntaxErrorException ex)
        {
            throw new InvalidOperationException($"Lua syntax error in {chunkName}: {ex.DecoratedMessage}", ex);
        }
    }

    private static void AssertGoldenEqual(string goldenPath, string actualPath)
    {
        Check(File.Exists(goldenPath), $"Missing golden file: {goldenPath} (run with --update-golden)");
        var expected = NormalizeLf(File.ReadAllText(goldenPath));
        var actual = NormalizeLf(File.ReadAllText(actualPath));
        if (string.Equals(expected, actual, StringComparison.Ordinal)) return;

        var expLines = expected.Split('\n');
        var actLines = actual.Split('\n');
        var max = Math.Max(expLines.Length, actLines.Length);
        for (var i = 0; i < max; i++)
        {
            var e = i < expLines.Length ? expLines[i] : "<EOF>";
            var a = i < actLines.Length ? actLines[i] : "<EOF>";
            if (!string.Equals(e, a, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Golden mismatch in {Path.GetFileName(goldenPath)} at line {i + 1}:\n  expected: {e}\n  actual:   {a}");
            }
        }
    }

    private static string NormalizeLf(string s) => s.Replace("\r\n", "\n").Replace("\r", "\n");

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            passed++;
            Console.WriteLine($"  [PASS] {name}");
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine($"  [FAIL] {name}\n         {ex.Message}");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string? GetOption(string[] args, string flag)
    {
        var idx = Array.FindIndex(args, a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
        return idx >= 0 && idx + 1 < args.Length ? args[idx + 1] : null;
    }

    private static string ResolveProjectDir()
    {
        var dir = AppContext.BaseDirectory;
        for (var d = new DirectoryInfo(dir); d is not null; d = d.Parent)
        {
            var candidate = Path.Combine(d.FullName, "AlchemyStars.Cw25Regression.csproj");
            if (File.Exists(candidate)) return d.FullName;
            var sub = Path.Combine(d.FullName, "fork", "AlchemyStars", "tests", "AlchemyStars.Cw25Regression", "AlchemyStars.Cw25Regression.csproj");
            if (File.Exists(sub)) return Path.GetDirectoryName(sub)!;
        }
        throw new DirectoryNotFoundException("Could not locate AlchemyStars.Cw25Regression project directory.");
    }
}
