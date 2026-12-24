using System.Globalization;
using System.Text;

namespace AlchemyStars.Engine;

/// <summary>
/// Versioned shared Garry's Mod autorun kernel (<c>lua/autorun/cw_cod_runtime_vNNN.lua</c>) and immutable
/// forwarding SWEP base (<c>lua/weapons/weapon_cw_cod_base/shared.lua</c>) for CW 2.5 Legacy CoD weapons.
/// </summary>
public static class Cw25Runtime
{
    /// <summary>Increment whenever <c>Qc/Cw25/Lua/cw_cod_runtime.lua</c> changes (enforced by regression test).</summary>
    public const int Version = 9;

    public const string BaseClassName = "weapon_cw_cod_base";
    public const string LegacyFileName = "cw_cod_iw7_common.lua";
    public const string UnversionedFileName = "cw_cod_runtime.lua";
    public const string LegacyIw7Prefix = "cw_cod_iw7_runtime_v";
    public const string FilePrefix = "cw_cod_runtime_v";
    private const string VersionPlaceholder = "--[[CW25_RUNTIME_VERSION]]9";

    public static string FileName => $"{FilePrefix}{Version:D3}.lua";

    internal static string RawTemplate { get; } = LoadResource("cw_cod_runtime.lua", requirePlaceholder: true);

    public static string BaseSwepShell { get; } = LoadResource("weapon_cw_cod_base.lua", requirePlaceholder: false);

    public static string Source { get; } = RawTemplate.Replace(
        VersionPlaceholder,
        Version.ToString(CultureInfo.InvariantCulture),
        StringComparison.Ordinal);

    /// <summary>
    /// Writes the immutable <c>weapon_cw_cod_base/shared.lua</c> forwarding shell and the versioned
    /// <c>autorun/cw_cod_runtime_vNNN.lua</c> kernel, removing legacy and lower-version runtime files.
    /// </summary>
    public static void WriteTo(string luaRoot)
    {
        var autorunDir = Path.Combine(luaRoot, "autorun");
        var baseSwepDir = Path.Combine(luaRoot, "weapons", BaseClassName);
        Directory.CreateDirectory(autorunDir);
        Directory.CreateDirectory(baseSwepDir);

        CleanOlderFiles(luaRoot);
        LuaFile.Write(Path.Combine(autorunDir, FileName), Source);
        LuaFile.Write(Path.Combine(baseSwepDir, "shared.lua"), BaseSwepShell);
    }

    /// <summary>
    /// Deletes legacy <c>cw_cod_iw7_common.lua</c>, pre-v3 <c>cw_cod_iw7_runtime_v*.lua</c>,
    /// and any <c>cw_cod_runtime_v*.lua</c> with version &lt; <see cref="Version"/>.
    /// </summary>
    public static void CleanOlderFiles(string luaRoot)
    {
        var autorunDir = Path.Combine(luaRoot, "autorun");
        if (!Directory.Exists(autorunDir)) return;

        var legacyPath = Path.Combine(autorunDir, LegacyFileName);
        if (File.Exists(legacyPath))
            File.Delete(legacyPath);

        var unversionedPath = Path.Combine(autorunDir, UnversionedFileName);
        if (File.Exists(unversionedPath))
            File.Delete(unversionedPath);

        foreach (var oldIw7 in Directory.GetFiles(autorunDir, LegacyIw7Prefix + "*.lua"))
        {
            var stem = Path.GetFileNameWithoutExtension(oldIw7);
            var verSpan = stem.AsSpan(LegacyIw7Prefix.Length);
            if (int.TryParse(verSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v < Version)
                File.Delete(oldIw7);
        }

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

    internal static string LoadResource(string logicalName, bool requirePlaceholder)
    {
        using var stream = typeof(Cw25Runtime).Assembly.GetManifestResourceStream(logicalName)
            ?? throw new InvalidOperationException($"Embedded resource '{logicalName}' is missing from AlchemyStars.Engine.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var raw = reader.ReadToEnd().ReplaceLineEndings("\n");
        if (requirePlaceholder && !raw.Contains(VersionPlaceholder, StringComparison.Ordinal))
            throw new InvalidOperationException($"Embedded '{logicalName}' is missing placeholder '{VersionPlaceholder}'.");
        return raw;
    }
}
