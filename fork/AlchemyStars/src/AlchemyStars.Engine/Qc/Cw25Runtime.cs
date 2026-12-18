using System.Globalization;
using System.Text;

namespace AlchemyStars.Engine;

/// <summary>
/// Versioned shared Garry's Mod autorun runtime for CW 2.5 Infinite Warfare weapons.
/// Emitted as <c>lua/autorun/cw_cod_iw7_runtime_vNNN.lua</c> with a load-time version guard so
/// mixed addons from different generator versions never clobber a newer runtime with an older one.
/// </summary>
public static class Cw25Runtime
{
    /// <summary>Increment whenever <c>Qc/Lua/cw_cod_iw7_runtime.lua</c> changes (enforced by regression test).</summary>
    public const int Version = 1;

    public const string LegacyFileName = "cw_cod_iw7_common.lua";
    public const string FilePrefix = "cw_cod_iw7_runtime_v";
    private const string VersionPlaceholder = "--[[CW25_RUNTIME_VERSION]]1";

    public static string FileName => $"{FilePrefix}{Version:D3}.lua";

    internal static string RawTemplate { get; } = LoadTemplate();

    public static string Source { get; } = RawTemplate.Replace(
        VersionPlaceholder,
        Version.ToString(CultureInfo.InvariantCulture),
        StringComparison.Ordinal);

    /// <summary>Writes the current versioned runtime into <c>&lt;luaRoot&gt;/autorun/</c> and removes legacy/older runtime files.</summary>
    public static void WriteTo(string luaRoot)
    {
        var autorunDir = Path.Combine(luaRoot, "autorun");
        Directory.CreateDirectory(autorunDir);
        CleanOlderFiles(luaRoot);
        LuaFile.Write(Path.Combine(autorunDir, FileName), Source);
    }

    /// <summary>Deletes legacy <c>cw_cod_iw7_common.lua</c> and any <c>cw_cod_iw7_runtime_v*.lua</c> with version &lt; <see cref="Version"/>.</summary>
    public static void CleanOlderFiles(string luaRoot)
    {
        var autorunDir = Path.Combine(luaRoot, "autorun");
        if (!Directory.Exists(autorunDir)) return;

        var legacyPath = Path.Combine(autorunDir, LegacyFileName);
        if (File.Exists(legacyPath))
            File.Delete(legacyPath);

        foreach (var file in Directory.GetFiles(autorunDir, FilePrefix + "*.lua"))
        {
            var stem = Path.GetFileNameWithoutExtension(file);
            var verSpan = stem.AsSpan(FilePrefix.Length);
            if (int.TryParse(verSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var foundVersion)
                && foundVersion < Version)
            {
                File.Delete(file);
            }
        }
    }

    private static string LoadTemplate()
    {
        using var stream = typeof(Cw25Runtime).Assembly.GetManifestResourceStream("cw_cod_iw7_runtime.lua")
            ?? throw new InvalidOperationException("Embedded resource 'cw_cod_iw7_runtime.lua' is missing from AlchemyStars.Engine.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var raw = reader.ReadToEnd().ReplaceLineEndings("\n");
        if (!raw.Contains(VersionPlaceholder, StringComparison.Ordinal))
            throw new InvalidOperationException($"Embedded 'cw_cod_iw7_runtime.lua' is missing placeholder '{VersionPlaceholder}'.");
        return raw;
    }
}
