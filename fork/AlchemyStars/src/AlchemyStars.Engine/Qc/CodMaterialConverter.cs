using System.Globalization;
using System.Numerics;
using System.Text;
using Cast.NET;
using Cast.NET.Nodes;
using SkiaSharp;
using static Alchemist.UI.CastNodeTraversal;

namespace AlchemyStars.Engine;

/// <summary>Which envmap/proxy the VMTs reference: MW Base (viper envmaps + MwEnvMapTint), ARC9 (arc9 envmap + Arc9EnvMapTint), CW 2.5 (bundled 9lbw specularity cubemaps), or plain env_cubemap.</summary>
public enum VmtEnvmapStyle { Cubemap, MwBase, Arc9, Cw25 }

/// <summary>
/// Converts Call of Duty (IW/MW engine) PBR materials referenced by CAST models into Source VertexLitGeneric phong
/// (default, 9lbw/mwb-materials v2.7.0 parity) or DX11 SurfaceGGX PBR materials:
/// - &lt;name&gt;_rgb (albedo, A = metal mask for $blendtintbybasealpha or opacity mask)
/// - &lt;name&gt;_n (normal, A = phong mask in VertexLitGeneric or 255 in SurfaceGGX)
/// - &lt;name&gt;_e (VertexLitGeneric: R exponent, G metalness tint, A rim mask; SurfaceGGX: R gloss with Toksvig vMF mip widening, G 1-metalness)
/// - &lt;name&gt;_emissive (optional $detail glow map when _e / _l has non-black pixels)
/// Supports packed_nog / packed_ng / _n&amp;_g~ NOGs, packed_cs / _c&amp;_s~ / _rgbm, explicit _m metalness,
/// standalone _s / _sg specular-glossiness (KHR_materials_pbrSpecularGlossiness), and IW7 _packed_a / _t opacity.
/// </summary>
public static class CodMaterialConverter
{
    private const int Bgra8888 = 12, Dxt5 = 15;
    private const uint EightBitAlpha = 0x2000, NormalFlag = 0x80;
    private const float AoAlbedoStrength = 0.30f;
    private const double DielectricSpecular = 0.04;

    private static readonly double[] SrgbToLinearLut = Enumerable.Range(0, 256)
        .Select(value => value / 255.0 <= 0.04045 ? value / 255.0 / 12.92 : Math.Pow((value / 255.0 + 0.055) / 1.055, 2.4))
        .ToArray();

    private static readonly string[] SpecularityTiers = ["00", "25", "50", "75", "100"];

    private enum AlphaMode { Opaque, Alphatest, Translucent, NoDraw }
    private enum VfxShaderKind { None, HoloScanline, ScrollingPlasma }

    private sealed record MaterialInputs(
        string? Color,
        string? Nog,
        string? Ao,
        string? Gloss,
        string? Metal,
        string? Specular,
        string? Emissive,
        string? Opacity,
        bool OpacityIsPackedAlpha,
        bool NoDraw,
        VfxShaderKind VfxKind = VfxShaderKind.None,
        string? Reveal = null,
        string? DynReveal = null,
        string? Clearcoat = null);

    /// <param name="include">Material names to convert; the rest are written by hand (lens glass, MW Base's own lenses).</param>
    /// <param name="surfaceGgx">When true, emits DX11 SurfaceGGX VMTs and Toksvig-filtered GGX masks instead of VertexLitGeneric Phong.</param>
    /// <param name="vfxTint">Optional primary/secondary linear [0..1] RGB tint for Mastercraft hologram/plasma shaders (defaults to Echo Endo pink/cyan).</param>
    /// <summary>Writes one VMT + VTFs per unique material into <paramref name="materialsDirectory"/>; returns log lines.</summary>
    public static IReadOnlyList<string> Convert(IEnumerable<string> castFiles, string materialsDirectory, string cdMaterials,
        VmtEnvmapStyle style, int maxSize, Func<string, bool>? include = null, bool surfaceGgx = false,
        (Vector3 Primary, Vector3 Secondary)? vfxTint = null)
    {
        Directory.CreateDirectory(materialsDirectory);
        var materials = new Dictionary<string, MaterialInputs>(StringComparer.OrdinalIgnoreCase);
        var log = new List<string>();

        foreach (var cast in castFiles.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var castDir = Path.GetDirectoryName(cast) ?? "";
            foreach (var material in CastReader.Load(cast).RootNodes.SelectMany(DescendantsAndSelf).OfType<MaterialNode>())
            {
                if (string.IsNullOrWhiteSpace(material.Name) || materials.ContainsKey(material.Name)) continue;
                if (include is not null && !include(material.Name)) continue;

                var inputs = ResolveMaterialInputs(material, castDir);
                if (inputs is null)
                {
                    log.Add($"skip {material.Name}: no colour map");
                    continue;
                }
                materials[material.Name] = inputs;
            }
        }

        if (style == VmtEnvmapStyle.Cw25 && !surfaceGgx && materials.Values.Any(m => !m.NoDraw))
            EnsureCw25SharedEnvmaps(materialsDirectory, cdMaterials);

        var lines = new System.Collections.Concurrent.ConcurrentBag<string>(log);
        Parallel.ForEach(materials, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, item =>
        {
            try { lines.Add(ConvertOne(item.Key, item.Value, materialsDirectory, cdMaterials, style, maxSize, surfaceGgx, vfxTint)); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            { lines.Add($"fail {item.Key}: {error.Message}"); }
        });
        return lines.OrderBy(line => line, StringComparer.Ordinal).ToArray();
    }

    private static MaterialInputs? ResolveMaterialInputs(MaterialNode material, string castDir)
    {
        var rawPaths = material.Children.OfType<FileNode>()
            .Select(file => Path.Combine(castDir, file.Path.Replace('\\', '/')))
            .ToList();

        var isExplicitNoDraw = material.Name.Equals("stencil_outline", StringComparison.OrdinalIgnoreCase)
            || material.Name.EndsWith("_scope_reticle", StringComparison.OrdinalIgnoreCase)
            || material.Name.EndsWith("_glass_ads", StringComparison.OrdinalIgnoreCase)
            || material.Name.EndsWith("_sightglass_ads", StringComparison.OrdinalIgnoreCase)
            || material.Name.EndsWith("_sightalpha_ads", StringComparison.OrdinalIgnoreCase)
            || material.Name.EndsWith("_sights_trans_ads", StringComparison.OrdinalIgnoreCase)
            || material.Name.EndsWith("_opticscreen_ads", StringComparison.OrdinalIgnoreCase)
            || (rawPaths.Count > 0 && rawPaths.All(p => Path.GetFileNameWithoutExtension(p).Equals("transparent_invisible", StringComparison.OrdinalIgnoreCase)));

        var candidates = rawPaths
            .Where(path => !IsIgnoredTexture(Path.GetFileName(path)) && File.Exists(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Also scan sibling _materials/<mat>/ (generated by saluki-cli / 9lbw workflow) for unpacked fallback inputs.
        var unpackedDir = Path.Combine(castDir, "_materials", SanitizeDirName(material.Name));
        if (Directory.Exists(unpackedDir))
        {
            foreach (var file in Directory.GetFiles(unpackedDir))
            {
                if (!IsIgnoredTexture(Path.GetFileName(file)) && !candidates.Contains(file, StringComparer.OrdinalIgnoreCase))
                    candidates.Add(file);
            }
        }

        var packedAlpha = candidates.FirstOrDefault(path => IsPackedAlphaName(Path.GetFileNameWithoutExtension(path)));
        var files = candidates.Where(path => !IsPackedAlphaName(Path.GetFileNameWithoutExtension(path))).ToArray();

        string? color = material.Albedo is FileNode albedo
            ? Path.Combine(castDir, albedo.Path.Replace('\\', '/'))
            : null;
        if (color is null || IsIgnoredTexture(Path.GetFileName(color)) || IsPackedAlphaName(Path.GetFileNameWithoutExtension(color)) || !File.Exists(color))
            color = null;

        color ??= files.FirstOrDefault(path => IsFusedCsName(Path.GetFileNameWithoutExtension(path))
            || IsAlbedoName(Path.GetFileNameWithoutExtension(path)));

        if (color is null)
        {
            return isExplicitNoDraw
                ? new MaterialInputs(null, null, null, null, null, null, null, null, false, true)
                : null;
        }

        var nog = files.FirstOrDefault(path => !string.Equals(path, color, StringComparison.OrdinalIgnoreCase)
            && !IsIdentityNormal(Path.GetFileNameWithoutExtension(path))
            && IsNog(Path.GetFileNameWithoutExtension(path)));
        nog ??= files.FirstOrDefault(path => !string.Equals(path, color, StringComparison.OrdinalIgnoreCase)
            && !IsIdentityNormal(Path.GetFileNameWithoutExtension(path))
            && LooksLikeNog(path));
        nog ??= files.FirstOrDefault(path => !string.Equals(path, color, StringComparison.OrdinalIgnoreCase)
            && !IsIdentityNormal(Path.GetFileNameWithoutExtension(path))
            && IsStandardNormalName(Path.GetFileNameWithoutExtension(path)));

        var ao = files.FirstOrDefault(path => !string.Equals(path, color, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(path, nog, StringComparison.OrdinalIgnoreCase)
            && IsAoName(Path.GetFileNameWithoutExtension(path)));

        var gloss = files.FirstOrDefault(path => !string.Equals(path, color, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(path, nog, StringComparison.OrdinalIgnoreCase)
            && IsGlossOrRoughName(Path.GetFileNameWithoutExtension(path)));

        var metal = files.FirstOrDefault(path => !string.Equals(path, color, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(path, nog, StringComparison.OrdinalIgnoreCase)
            && IsMetalName(Path.GetFileNameWithoutExtension(path)));

        var spec = files.FirstOrDefault(path => !string.Equals(path, color, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(path, nog, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(path, gloss, StringComparison.OrdinalIgnoreCase)
            && IsSpecName(Path.GetFileNameWithoutExtension(path)));

        var emissive = files.FirstOrDefault(path => !string.Equals(path, color, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(path, nog, StringComparison.OrdinalIgnoreCase)
            && IsEmissiveName(Path.GetFileNameWithoutExtension(path)));

        var clearcoat = files.FirstOrDefault(path => !string.Equals(path, color, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(path, nog, StringComparison.OrdinalIgnoreCase)
            && IsClearcoatName(Path.GetFileNameWithoutExtension(path)));

        string? opacity = null;
        bool opacityIsPackedA = false;
        if (IsGlassOrBlendName(material.Name))
        {
            opacity = files.FirstOrDefault(path => Path.GetFileNameWithoutExtension(path).EndsWith("_opacity", StringComparison.OrdinalIgnoreCase));
            if (opacity is null && packedAlpha is not null)
            {
                opacity = packedAlpha;
                opacityIsPackedA = true;
            }
        }
        else
        {
            opacity = files.FirstOrDefault(path => !string.Equals(path, color, StringComparison.OrdinalIgnoreCase)
                && IsAlphatestName(Path.GetFileNameWithoutExtension(path)));
        }

        var vfxKind = VfxShaderKind.None;
        string? reveal = null;
        string? dynReveal = null;
        if (nog is null && !IsGlassOrBlendName(material.Name))
        {
            var stems = candidates.Select(p => (Path: p, Stem: Path.GetFileNameWithoutExtension(p))).ToArray();
            var hasFlipbook = stems.Any(x => x.Stem.Contains("_flipbook", StringComparison.OrdinalIgnoreCase));
            var revealFiles = stems.Where(x => x.Stem.Contains("_reveal", StringComparison.OrdinalIgnoreCase)
                && !x.Stem.Contains("_dynreveal", StringComparison.OrdinalIgnoreCase)).ToArray();
            dynReveal = stems.FirstOrDefault(x => x.Stem.Contains("_dynreveal", StringComparison.OrdinalIgnoreCase)).Path;
            var hasScrollOrWobble = stems.Any(x =>
                x.Stem.Contains("_smoke_scroll", StringComparison.OrdinalIgnoreCase)
                || x.Stem.Contains("_smoke_v", StringComparison.OrdinalIgnoreCase)
                || x.Stem.Contains("_wobble", StringComparison.OrdinalIgnoreCase));

            if (hasFlipbook || (revealFiles.Length > 0 && dynReveal is not null))
            {
                vfxKind = VfxShaderKind.HoloScanline;
                reveal = revealFiles.Select(x => x.Path).FirstOrDefault(IsGrayscaleOrRgbImage) ?? revealFiles.FirstOrDefault().Path;
            }
            else if (hasScrollOrWobble)
            {
                vfxKind = VfxShaderKind.ScrollingPlasma;
            }
        }

        return new MaterialInputs(color, nog, ao, gloss, metal, spec, emissive, opacity, opacityIsPackedA, isExplicitNoDraw, vfxKind, reveal, dynReveal, clearcoat);
    }

    private static bool IsIdentityNormal(string stem) =>
        stem.StartsWith("identitynormalmap", StringComparison.OrdinalIgnoreCase);

    private static bool IsGrayscaleOrRgbImage(string path)
    {
        try
        {
            var img = Load(path);
            var step = Math.Max(1, img.W * img.H / 1024);
            for (var i = 0; i < img.W * img.H; i += step)
            {
                var o = i * 4;
                if (img.P[o + 1] > 10 || img.P[o + 2] > 10) return true;
            }
            return false;
        }
        catch { return false; }
    }

    private static string SanitizeDirName(string name)
    {
        var s = name.Replace('/', '_').Replace('\\', '_').Replace(':', '_').Trim();
        return string.IsNullOrEmpty(s) ? "material" : s;
    }

    private static bool IsIgnoredTexture(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.StartsWith('$')) return true;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        return stem.StartsWith("blank_", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("transparent_invisible", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("wavy_nml_sml", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPackedAlphaName(string stem) =>
        stem.EndsWith("_00000000_packed_a", StringComparison.OrdinalIgnoreCase)
        || stem.EndsWith("_packed_a", StringComparison.OrdinalIgnoreCase);

    private static bool IsFusedCsName(string stem) =>
        stem.Contains("_s~", StringComparison.OrdinalIgnoreCase)
        || stem.Contains("_c&", StringComparison.OrdinalIgnoreCase)
        || stem.Contains('&')
        || stem.EndsWith("_packed_cs", StringComparison.OrdinalIgnoreCase)
        || stem.EndsWith("_rgbm", StringComparison.OrdinalIgnoreCase);

    private static bool IsAlbedoName(string stem) =>
        stem.EndsWith("_c", StringComparison.OrdinalIgnoreCase)
        || stem.EndsWith("_rgb", StringComparison.OrdinalIgnoreCase)
        || stem.EndsWith("_col", StringComparison.OrdinalIgnoreCase)
        || stem.EndsWith("_color", StringComparison.OrdinalIgnoreCase)
        || stem.Contains("_albedo", StringComparison.OrdinalIgnoreCase);

    private static bool IsNog(string name) => name.Contains("_n&", StringComparison.OrdinalIgnoreCase)
        || name.Contains("_g~", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("_nog", StringComparison.OrdinalIgnoreCase)
        || name.Contains("packed_nog", StringComparison.OrdinalIgnoreCase)
        || name.Contains("packed_ng", StringComparison.OrdinalIgnoreCase);

    private static bool IsStandardNormalName(string name) => name.EndsWith("_n", StringComparison.OrdinalIgnoreCase)
        || name.Contains("_nml", StringComparison.OrdinalIgnoreCase)
        || name.Contains("_normal", StringComparison.OrdinalIgnoreCase);

    private static bool IsAoName(string name) => name.EndsWith("_o", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("_ao", StringComparison.OrdinalIgnoreCase)
        || name.Contains("_occlusion", StringComparison.OrdinalIgnoreCase);

    private static bool IsGlossOrRoughName(string name) => name.EndsWith("_g", StringComparison.OrdinalIgnoreCase)
        || name.Contains("_gloss", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("_r", StringComparison.OrdinalIgnoreCase)
        || name.Contains("_rough", StringComparison.OrdinalIgnoreCase);

    private static bool IsMetalName(string name) => name.EndsWith("_m", StringComparison.OrdinalIgnoreCase)
        || name.Contains("_metal", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("_alpha", StringComparison.OrdinalIgnoreCase);

    private static bool IsSpecName(string name) => name.EndsWith("_sg", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("_spec", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("_s", StringComparison.OrdinalIgnoreCase);

    private static bool IsEmissiveName(string name) => name.EndsWith("_e", StringComparison.OrdinalIgnoreCase)
        || name.Contains("_e~", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("_l", StringComparison.OrdinalIgnoreCase)
        || name.Contains("_l~", StringComparison.OrdinalIgnoreCase)
        || name.Contains("_emissive", StringComparison.OrdinalIgnoreCase);

    private static bool IsClearcoatName(string name) =>
        name.Contains("_sec_surface", StringComparison.OrdinalIgnoreCase);

    private static bool IsAlphatestName(string name) => name.EndsWith("_t", StringComparison.OrdinalIgnoreCase)
        || name.Contains("_t&", StringComparison.OrdinalIgnoreCase);

    private static bool IsGlassOrBlendName(string matName) =>
        matName.EndsWith("_trans", StringComparison.OrdinalIgnoreCase)
        || matName.Contains("_trans_", StringComparison.OrdinalIgnoreCase)
        || matName.Contains("_transp", StringComparison.OrdinalIgnoreCase)
        || matName.Contains("translucent", StringComparison.OrdinalIgnoreCase)
        || matName.EndsWith("_glass", StringComparison.OrdinalIgnoreCase)
        || matName.EndsWith("_lens", StringComparison.OrdinalIgnoreCase)
        // Built-in sight glass & optic screens of IW7 guns (weapon_rvn_sightglass, weapon_fhr40_sights_glass,
        // weapon_gaussgun_cmn_sightalpha, weapon_sonicshotgun_sights_trans, mtl_weapon_ripper_rare_scopescreen,
        // weapon_launcher_opticscreen, translucent mags/windows): must convert translucent instead of opaque.
        || matName.Contains("sightglass", StringComparison.OrdinalIgnoreCase)
        || matName.Contains("sightalpha", StringComparison.OrdinalIgnoreCase)
        || matName.Contains("scopescreen", StringComparison.OrdinalIgnoreCase)
        || matName.Contains("opticscreen", StringComparison.OrdinalIgnoreCase)
        || matName.Contains("bodyalpha", StringComparison.OrdinalIgnoreCase)
        || matName.EndsWith("_mag_alpha", StringComparison.OrdinalIgnoreCase)
        || matName.Contains("_mag_alpha_", StringComparison.OrdinalIgnoreCase)
        || matName.EndsWith("_alpha", StringComparison.OrdinalIgnoreCase)
        || matName.EndsWith("_glass_ads", StringComparison.OrdinalIgnoreCase)
        || matName.EndsWith("_trans_ads", StringComparison.OrdinalIgnoreCase)
        || matName.EndsWith("_sights_holo", StringComparison.OrdinalIgnoreCase);

    private static bool IsSightGlassName(string matName) =>
        (matName.Contains("sight", StringComparison.OrdinalIgnoreCase)
            || matName.Contains("scope", StringComparison.OrdinalIgnoreCase)
            || matName.Contains("optic", StringComparison.OrdinalIgnoreCase)
            || matName.Contains("erad_glass", StringComparison.OrdinalIgnoreCase)
            || matName.Contains("chargeshot_glass", StringComparison.OrdinalIgnoreCase)
            || matName.Contains("garand_glass", StringComparison.OrdinalIgnoreCase)
            || matName.Contains("thunderstorm_glass", StringComparison.OrdinalIgnoreCase)
            || matName.Contains("udm45_glass", StringComparison.OrdinalIgnoreCase)
            || matName.Contains("venomx_glass", StringComparison.OrdinalIgnoreCase))
        && IsGlassOrBlendName(matName);

    private static bool LooksLikeTangentNormal(Image image)
    {
        double z = 0;
        var step = Math.Max(1, image.W * image.H / 4096);
        var samples = 0;
        for (var i = 0; i < image.W * image.H; i += step, samples++)
            z += image.P[i * 4 + 2];
        return samples > 0 && z / samples > 200;
    }

    /// <summary>
    /// NOG packs gloss / normal U / AO / normal V: both normal channels average near 0.5 and the AO channel is mostly
    /// white, while colour maps are rarely balanced that way.
    /// </summary>
    private static bool LooksLikeNog(string path)
    {
        try
        {
            var image = Load(path);
            double u = 0, v = 0, ao = 0;
            var step = Math.Max(1, image.W * image.H / 4096);
            var samples = 0;
            for (var i = 0; i < image.W * image.H; i += step, samples++)
            {
                u += image.P[i * 4 + 1]; ao += image.P[i * 4 + 2]; v += image.P[i * 4 + 3];
            }
            u /= samples; v /= samples; ao /= samples;
            return Math.Abs(u - 128) < 24 && Math.Abs(v - 128) < 24 && ao > 180;
        }
        catch (InvalidDataException) { return false; }
    }

    /// <summary>One DXT5 VTF from a plain image (reticle PNGs), scaled to <paramref name="maxSize"/>.</summary>
    internal static void WriteImageVtf(string png, string vtf, int maxSize) =>
        WriteVtf(vtf, Fit(Load(png), maxSize), Dxt5, EightBitAlpha);

    /// <summary>Uncompressed single-mip BGRA8888 reticle VTF with NOMIP|NOLOD|CLAMPS|CLAMPT so 1px lines never mip-fade at 100u.</summary>
    internal static void WriteReticleVtf(string png, string vtf, int maxSize, bool padToSquare = false)
    {
        var image = Fit(Load(png), maxSize);
        if (padToSquare && image.W != image.H)
        {
            var side = Math.Max(image.W, image.H);
            var square = new Image(side, side);
            int left = (side - image.W) / 2, top = (side - image.H) / 2;
            for (var y = 0; y < image.H; y++)
                Array.Copy(image.P, y * image.W * 4, square.P, ((top + y) * side + left) * 4, image.W * 4);
            image = square;
        }
        WriteVtf(vtf, image, Bgra8888, EightBitAlpha | 0x0004u | 0x0008u | 0x0100u | 0x0200u, noMips: true);
    }

    /// <summary>Procedural 256x256 BGRA8888 fallback reticle so CW 2.5 never references missing external textures.</summary>
    internal static void WriteFallbackReticleVtf(string vtf, bool pipScope)
    {
        const int Size = 256;
        const float Half = (Size - 1) * 0.5f;
        var image = new Image(Size, Size);

        void Plot(int x, int y, float r, float g, float b, float a)
        {
            if ((uint)x >= Size || (uint)y >= Size || a <= 0f) return;
            var o = (y * Size + x) * 4;
            var oldA = image.P[o + 3] / 255f;
            if (a > oldA) image.Set(o, r, g, b, Math.Clamp(a, 0f, 1f));
        }

        if (pipScope)
        {
            for (var y = 0; y < Size; y++)
                for (var x = 0; x < Size; x++)
                {
                    float dx = x - Half, dy = y - Half;
                    var dist = MathF.Sqrt(dx * dx + dy * dy);
                    var centerDot = Math.Clamp(2.5f - dist, 0f, 1f);
                    if (centerDot > 0) { Plot(x, y, 0.95f, 0.25f, 0.15f, centerDot); continue; }

                    var ringAlpha = Math.Clamp(1.6f - MathF.Abs(dist - 16f), 0f, 1f);
                    if (ringAlpha > 0 && (MathF.Abs(dx) < 2f || MathF.Abs(dy) < 2f || dy < 0))
                        Plot(x, y, 0.9f, 0.22f, 0.14f, ringAlpha * 0.9f);

                    var onHoriz = MathF.Abs(dy) <= 1.2f && MathF.Abs(dx) >= 18f && MathF.Abs(dx) <= 116f;
                    var onVert = MathF.Abs(dx) <= 1.2f && MathF.Abs(dy) >= 18f && MathF.Abs(dy) <= 116f;
                    var tick = ((MathF.Abs(MathF.Abs(dx) - 36f) < 1f || MathF.Abs(MathF.Abs(dx) - 56f) < 1f || MathF.Abs(MathF.Abs(dx) - 76f) < 1f) && MathF.Abs(dy) <= 4.5f)
                        || ((MathF.Abs(MathF.Abs(dy) - 36f) < 1f || MathF.Abs(MathF.Abs(dy) - 56f) < 1f || MathF.Abs(MathF.Abs(dy) - 76f) < 1f) && MathF.Abs(dx) <= 4.5f);
                    if (onHoriz || onVert || tick) Plot(x, y, 0.08f, 0.08f, 0.08f, 0.92f);
                }
        }
        else
        {
            for (var y = 0; y < Size; y++)
                for (var x = 0; x < Size; x++)
                {
                    float dx = x - Half, dy = y - Half;
                    var dist = MathF.Sqrt(dx * dx + dy * dy);
                    var dot = Math.Clamp(5.5f - dist, 0f, 1f);
                    var ring = Math.Clamp(2.2f - MathF.Abs(dist - 24f), 0f, 1f) * 0.65f;
                    var a = Math.Max(dot, ring);
                    if (a > 0f) Plot(x, y, 1f, 1f, 1f, a);
                }
        }
        WriteVtf(vtf, image, Bgra8888, EightBitAlpha | 0x0004u | 0x0008u | 0x0100u | 0x0200u, noMips: true);
    }

    /// <summary>16x16 fully transparent single-mip BGRA8888 VTF (used to suppress circular eye-box masks on rectangular digital scopes).</summary>
    internal static void WriteTransparentVtf(string vtf) =>
        WriteVtf(vtf, new Image(16, 16), Bgra8888, EightBitAlpha | 0x0004u | 0x0008u | 0x0100u | 0x0200u, noMips: true);

    /// <summary>Writes an uncompressed BGRA8888 VTF from raw RGBA8 pixels (used for procedural particle sprites).</summary>
    internal static void WriteRgbaVtf(string vtf, int width, int height, byte[] rgba, bool clamp = true, bool noMips = false)
    {
        var img = new Image(width, height);
        Array.Copy(rgba, img.P, Math.Min(rgba.Length, img.P.Length));
        var flags = EightBitAlpha | (clamp ? 0x0004u | 0x0008u : 0u) | (noMips ? 0x0100u | 0x0200u : 0u);
        WriteVtf(vtf, img, Bgra8888, flags, noMips: noMips);
    }

    /// <summary>A UI icon fitted (halved until it fits) and centred on a transparent width x height canvas, like MW Base's VGUI icons.</summary>
    internal static void WriteIconVtf(string png, string vtf, int width, int height) => WriteVtf(vtf, IconCanvas(png, width, height), Dxt5, EightBitAlpha);

    /// <summary>The icon centred (and upscaled if smaller than half target width) on a transparent canvas as a PNG.</summary>
    internal static void WriteIconPng(string png, string output, int width, int height)
    {
        var canvas = IconCanvas(png, width, height, upscaleSmall: true);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        System.Runtime.InteropServices.Marshal.Copy(canvas.P, 0, bitmap.GetPixels(), canvas.P.Length);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.Create(output);
        data.SaveTo(file);
    }

    private static Image IconCanvas(string png, int width, int height, bool upscaleSmall = false)
    {
        var image = Load(png);
        while (image.W > width || image.H > height) image = Half(image);
        if (upscaleSmall && image.W > 0 && image.H > 0 && image.W <= width / 2 && image.H <= height / 2)
        {
            var scale = Math.Min((width * 92 / 100f) / image.W, (height * 92 / 100f) / image.H);
            if (scale > 1.25f)
                image = ResampleBilinear(image, Math.Min(width, (int)MathF.Round(image.W * scale)), Math.Min(height, (int)MathF.Round(image.H * scale)));
        }
        var canvas = new Image(width, height);
        int left = (width - image.W) / 2, top = (height - image.H) / 2;
        for (var y = 0; y < image.H; y++) Array.Copy(image.P, y * image.W * 4, canvas.P, ((top + y) * width + left) * 4, image.W * 4);
        return canvas;
    }

    private static Image ResampleBilinear(Image src, int width, int height)
    {
        if (src.W == width && src.H == height) return src;
        using var srcBmp = new SKBitmap(new SKImageInfo(src.W, src.H, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        System.Runtime.InteropServices.Marshal.Copy(src.P, 0, srcBmp.GetPixels(), src.P.Length);
        using var dstBmp = srcBmp.Resize(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        var dst = new Image(width, height);
        System.Runtime.InteropServices.Marshal.Copy(dstBmp.GetPixels(), dst.P, 0, dst.P.Length);
        return dst;
    }

    /// <summary>
    /// Writes a VTF v7.4 SpriteCard texture with an embedded Resource 0x10 sheet slicing a cols x rows sprite atlas
    /// into individual sequence frames (0..cols*rows-1), compatible with Source Engine and SourceParticleEditor.
    /// </summary>
    internal static void WriteSpriteSheetVtf(string png, string vtf, int cols, int rows, int maxSize = 512, bool premultiplyAlpha = false)
    {
        var image = Fit(Load(png), maxSize);
        if (premultiplyAlpha)
        {
            for (var i = 0; i < image.P.Length; i += 4)
            {
                var a = image.P[i + 3] / 255f;
                image.P[i] = (byte)Math.Clamp((int)MathF.Round(image.P[i] * a), 0, 255);
                image.P[i + 1] = (byte)Math.Clamp((int)MathF.Round(image.P[i + 1] * a), 0, 255);
                image.P[i + 2] = (byte)Math.Clamp((int)MathF.Round(image.P[i + 2] * a), 0, 255);
            }
        }

        cols = Math.Max(1, cols);
        rows = Math.Max(1, rows);
        var seqCount = cols * rows;
        using var sheetMs = new MemoryStream();
        using (var sw = new BinaryWriter(sheetMs, Encoding.UTF8, leaveOpen: true))
        {
            sw.Write(0); // sheet version 0 (1 UV rect per frame)
            sw.Write(seqCount);
            for (var r = 0; r < rows; r++)
            {
                for (var c = 0; c < cols; c++)
                {
                    var seqNum = r * cols + c;
                    sw.Write(seqNum);
                    sw.Write(1); // clamp
                    sw.Write(1); // 1 frame in this random variant sequence
                    sw.Write(1f); // totalTime
                    sw.Write(1f); // frame duration
                    sw.Write((float)c / cols);
                    sw.Write((float)r / rows);
                    sw.Write((float)(c + 1) / cols);
                    sw.Write((float)(r + 1) / rows);
                }
            }
        }
        var sheetBytes = sheetMs.ToArray();
        const uint HeaderSize = 96; // 80-byte VTF 7.3+ base header + 2 * 8-byte resource entries
        const uint SheetOffset = HeaderSize;
        var imageOffset = SheetOffset + 4u + (uint)sheetBytes.Length;
        var flags = EightBitAlpha | 0x0004u | 0x0008u | 0x0100u | 0x0200u;

        Directory.CreateDirectory(Path.GetDirectoryName(vtf)!);
        using var writer = new BinaryWriter(File.Create(vtf));
        writer.Write("VTF\0"u8);
        writer.Write(7u); writer.Write(4u); writer.Write(HeaderSize);
        writer.Write((ushort)image.W); writer.Write((ushort)image.H); writer.Write(flags);
        writer.Write((ushort)1); writer.Write((ushort)0); writer.Write(0u);
        writer.Write(0.5f); writer.Write(0.5f); writer.Write(0.5f); writer.Write(0u);
        writer.Write(1f); writer.Write(Bgra8888); writer.Write((byte)1);
        writer.Write(-1); writer.Write((byte)0); writer.Write((byte)0); writer.Write((ushort)1);
        writer.Write(new byte[3]); // padding 65..68
        writer.Write(2u); // numResources at offset 68
        writer.Write(new byte[8]); // padding 72..80
        // Resource 0: Sheet (0x10)
        writer.Write(0x00000010u);
        writer.Write(SheetOffset);
        // Resource 1: Image data (0x30)
        writer.Write(0x00000030u);
        writer.Write(imageOffset);
        // Sheet payload (length-prefixed)
        writer.Write((uint)sheetBytes.Length);
        writer.Write(sheetBytes);
        // Image payload
        writer.Write(Bgra(image));
    }

    /// <summary>
    /// A CoD menu reticle preview (jup_ui_reticle_*, the whole composed reticle) as a reticle VTF. Scope previews are painted
    /// over an opaque grey lens vignette: its per-radius median is taken out, bright marks keep their colour, dark marks become
    /// black with alpha, and the painted lens rim is cut. Transparent previews (red dots) stay as they are.
    /// </summary>
    internal static void WriteReticlePreviewVtf(string png, string vtf, int maxSize)
    {
        var image = Fit(Load(png), maxSize);
        var opaque = 0;
        for (var i = 3; i < image.P.Length; i += 4) if (image.P[i] > 250) opaque++;
        WriteVtf(vtf, opaque > image.W * image.H / 2 ? Unlens(image) : image, Dxt5, EightBitAlpha);
    }

    private static Image Unlens(Image source)
    {
        int w = source.W, h = source.H;
        float cx = (w - 1) / 2f, cy = (h - 1) / 2f, rim = Math.Min(w, h) / 2f * 0.93f;
        int Ring(int x, int y) => (int)MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
        var rings = Ring(0, 0) + 1;
        var samples = Enumerable.Range(0, rings * 3).Select(_ => new List<byte>()).ToArray();
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var o = (y * w + x) * 4;
                if (source.P[o + 3] > 250) for (var c = 0; c < 3; c++) samples[Ring(x, y) * 3 + c].Add(source.P[o + c]);
            }
        var background = samples.Select(list => { list.Sort(); return list.Count > 0 ? (float)list[list.Count / 2] : 0f; }).ToArray();
        var result = new Image(w, h);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var ring = Ring(x, y);
                if (ring >= rim) continue;
                var o = (y * w + x) * 4;
                float bright = 0, value = 0, back = 0;
                for (var c = 0; c < 3; c++)
                {
                    var bg = background[ring * 3 + c];
                    bright = Math.Max(bright, (source.P[o + c] - bg) / Math.Max(255 - bg, 1));
                    value = Math.Max(value, source.P[o + c]);
                    back = Math.Max(back, bg);
                }
                // The lens texture's own speckle reads as up to ~8% brighter / ~25% darker; marks are well past that.
                var dark = Math.Clamp((1 - value / Math.Max(back, 1) - 0.25f) / 0.75f, 0, 1);
                var mix = Math.Max(bright, 0.08f);
                bright = Math.Clamp((bright - 0.08f) / 0.92f, 0, 1);
                var coverage = Math.Max(bright, dark);
                var alpha = coverage * source.P[o + 3] / 255f;
                if (alpha <= 0) continue;
                if (bright >= dark)
                {
                    float Colour(int c) { var bg = background[ring * 3 + c]; return (bg + (source.P[o + c] - bg) / mix) / 255f; }
                    result.Set(o, Colour(0), Colour(1), Colour(2), alpha);
                }
                else result.Set(o, 0, 0, 0, alpha);
            }
        return result;
    }

    private static string ConvertOne(string name, MaterialInputs inputs, string directory, string cdMaterials, VmtEnvmapStyle style, int maxSize, bool surfaceGgx,
        (Vector3 Primary, Vector3 Secondary)? vfxTint)
    {
        var path = cdMaterials.Trim().Replace('\\', '/').TrimEnd('/') + "/" + name;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(directory, name + ".vmt"))!);

        if (inputs.VfxKind != VfxShaderKind.None)
        {
            var (primary, secondary) = vfxTint ?? (new Vector3(1.0f, 0.24f, 0.78f), new Vector3(0.15f, 0.92f, 1.0f));
            if (inputs.VfxKind == VfxShaderKind.HoloScanline)
            {
                var holoVmt = """
                    "VertexLitGeneric"
                    {
                        "$no_draw" "1"
                    }
                    """.Replace("\r\n", "\n") + "\n";
                File.WriteAllText(Path.Combine(directory, name + ".vmt"), holoVmt);
                return $"ok   {name} [HoloNoDraw]";
            }

            // ScrollingPlasma
            {
                var src = Fit(Load(inputs.Color!), maxSize);
                var isTubeInt = name.Contains("tube_int", StringComparison.OrdinalIgnoreCase);
                var isSmoke = !isTubeInt && Path.GetFileNameWithoutExtension(inputs.Color!).Contains("smoke", StringComparison.OrdinalIgnoreCase);
                var plasmaTint = isTubeInt || isSmoke
                    ? primary
                    : Vector3.Lerp(primary, new Vector3(0.55f, 0.20f, 1.0f), 0.55f);
                var rate = isTubeInt ? "0.38" : isSmoke ? "0.26" : "0.22";
                var angle = isTubeInt ? "0" : isSmoke ? "180" : "90";
                var outImg = new Image(src.W, src.H);
                for (var i = 0; i < src.W * src.H; i++)
                {
                    var o = i * 4;
                    var luma = (0.299f * src.P[o] + 0.587f * src.P[o + 1] + 0.114f * src.P[o + 2]) / 255f;
                    var t = Math.Clamp((luma - 0.22f) / 0.78f, 0f, 1f);
                    t *= t;
                    var col = isSmoke
                        ? Vector3.Clamp(plasmaTint * (0.45f + 0.55f * t) + Vector3.One * (0.25f * t * t), Vector3.Zero, Vector3.One)
                        : Vector3.Clamp(plasmaTint * (0.62f + 0.38f * t) + Vector3.One * (0.58f * t * t), Vector3.Zero, Vector3.One);
                    outImg.Set(o, col.X, col.Y, col.Z, 1f);
                }
                var plasmaFmt = outImg.W * outImg.H <= 512 * 512 ? Bgra8888 : Dxt5;
                WriteVtf(Path.Combine(directory, name + "_rgb.vtf"), outImg, plasmaFmt, EightBitAlpha);
                string plasmaVmt;
                if (isSmoke)
                {
                    plasmaVmt = $$"""
                        "UnlitGeneric"
                        {
                            "$basetexture" "{{path}}_rgb"
                            "$model" "1"
                            "$additive" "1"
                            "$alpha" "0.35"
                            "Proxies"
                            {
                                "TextureScroll"
                                {
                                    "texturescrollvar" "$basetexturetransform"
                                    "texturescrollrate" "{{rate}}"
                                    "texturescrollangle" "{{angle}}"
                                }
                            }
                        }
                        """.Replace("\r\n", "\n") + "\n";
                }
                else
                {
                    var selfIllumTint = isTubeInt ? "[1.18 0.82 1.08]" : "[0.95 0.62 1.25]";
                    plasmaVmt = $$"""
                        "VertexLitGeneric"
                        {
                            "$basetexture" "{{path}}_rgb"
                            "$selfillum" "1"
                            "$selfillumtint" "{{selfIllumTint}}"
                            "$phong" "1"
                            "$phongexponent" "42"
                            "$phongboost" "6"
                            "$phongfresnelranges" "[0.25 0.75 1.4]"
                            "$rimlight" "1"
                            "$rimlightexponent" "14"
                            "$rimlightboost" "2.8"
                            "$envmap" "viper/shared/envmaps/specularity_75"
                            "$envmaptint" "[0.55 0.28 0.48]"
                            "Proxies"
                            {
                                "TextureScroll"
                                {
                                    "texturescrollvar" "$basetexturetransform"
                                    "texturescrollrate" "{{rate}}"
                                    "texturescrollangle" "{{angle}}"
                                }
                            }
                        }
                        """.Replace("\r\n", "\n") + "\n";
                }
                File.WriteAllText(Path.Combine(directory, name + ".vmt"), plasmaVmt);
                return $"ok   {name} {outImg.W}x{outImg.H} [ScrollingPlasma]";
            }
        }

        if (inputs.NoDraw || inputs.Color is null)
        {
            var dummy = new Image(16, 16);
            WriteVtf(Path.Combine(directory, name + "_rgb.vtf"), dummy, Dxt5, EightBitAlpha);
            var noDrawVmt = $$"""
                "VertexLitGeneric"
                {
                    "$basetexture" "{{path}}_rgb"
                    "$alphatest" "1"
                    "$alphatestreference" "0.5"
                    "$no_draw" "1"
                    "$nodraw" "1"
                }
                """.Replace("\r\n", "\n") + "\n";
            File.WriteAllText(Path.Combine(directory, name + ".vmt"), noDrawVmt);
            return $"ok   {name} 16x16 (no_draw)";
        }

        var color = Fit(Load(inputs.Color), maxSize);
        var colorStem = Path.GetFileNameWithoutExtension(inputs.Color);
        var isPreUnpackedRgbm = colorStem.EndsWith("_rgbm", StringComparison.OrdinalIgnoreCase);
        var isFused = !isPreUnpackedRgbm && (colorStem.Contains("_s~", StringComparison.OrdinalIgnoreCase)
            || colorStem.Contains("_c&", StringComparison.OrdinalIgnoreCase)
            || colorStem.Contains('&')
            || colorStem.EndsWith("_packed_cs", StringComparison.OrdinalIgnoreCase)
            || HashedFused(inputs.Color, color));

        var allTransparent = true;
        for (var i = 3; i < color.P.Length; i += 4)
        {
            if (color.P[i] > 0) { allTransparent = false; break; }
        }

        var alphaMode = allTransparent ? AlphaMode.NoDraw
            : IsGlassOrBlendName(name) ? AlphaMode.Translucent
            : inputs.Opacity is not null ? AlphaMode.Alphatest
            : AlphaMode.Opaque;

        var nog = inputs.Nog is null ? null : Resample(Fit(Load(inputs.Nog), maxSize), color.W, color.H);
        var nogStem = inputs.Nog is null ? "" : Path.GetFileNameWithoutExtension(inputs.Nog);
        var isPackedNog = nog is not null && (IsNog(nogStem) || !LooksLikeTangentNormal(nog));
        var nogHasAo = isPackedNog && !nogStem.Contains("packed_ng", StringComparison.OrdinalIgnoreCase);

        var aoImg = inputs.Ao is null ? null : Resample(Fit(Load(inputs.Ao), maxSize), color.W, color.H);
        var glossImg = inputs.Gloss is null ? null : Resample(Fit(Load(inputs.Gloss), maxSize), color.W, color.H);
        var isRoughness = inputs.Gloss is not null && (Path.GetFileNameWithoutExtension(inputs.Gloss).EndsWith("_r", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileNameWithoutExtension(inputs.Gloss).Contains("_rough", StringComparison.OrdinalIgnoreCase));
        var metalImg = inputs.Metal is null ? null : Resample(Fit(Load(inputs.Metal), maxSize), color.W, color.H);
        var specImg = inputs.Specular is null ? null : Resample(Fit(Load(inputs.Specular), maxSize), color.W, color.H);
        var specIsSg = inputs.Specular is not null && Path.GetFileNameWithoutExtension(inputs.Specular).EndsWith("_sg", StringComparison.OrdinalIgnoreCase);
        var opacityImg = inputs.Opacity is null ? null : Resample(Fit(Load(inputs.Opacity), maxSize), color.W, color.H);
        var clearcoatImg = inputs.Clearcoat is null ? null : Resample(Fit(Load(inputs.Clearcoat), maxSize), color.W, color.H);

        Image? emissiveImg = null;
        if (inputs.Emissive is not null)
        {
            var rawE = Fit(Load(inputs.Emissive), maxSize);
            if (HasAnyNonBlackRgb(rawE.P))
            {
                for (var o = 3; o < rawE.P.Length; o += 4) rawE.P[o] = 255;
                emissiveImg = rawE;
            }
        }

        var count = color.W * color.H;
        var albedo = new Image(color.W, color.H);
        var normal = new Image(color.W, color.H);
        var exponent = new Image(color.W, color.H);
        float[]? ggxAlpha2 = surfaceGgx ? new float[count] : null;
        float[]? unitNormals = surfaceGgx ? new float[count * 3] : null;

        double glossSum = 0, tintR = 0, tintG = 0, tintB = 0;
        double metalTintR = 0, metalTintG = 0, metalTintB = 0;
        int metalCount = 0;
        var hasMetalness = isPreUnpackedRgbm || isFused || metalImg is not null || specImg is not null;
        var isTintedGlass = alphaMode == AlphaMode.Translucent && vfxTint is not null && opacityImg is null
            && name.Contains("_transp", StringComparison.OrdinalIgnoreCase);
        var isMastercraftChassis = vfxTint is not null && hasMetalness && !surfaceGgx && alphaMode == AlphaMode.Opaque;

        for (var i = 0; i < count; i++)
        {
            var o = i * 4;
            float r = color.P[o] / 255f, g = color.P[o + 1] / 255f, b = color.P[o + 2] / 255f;
            float metal = 0f;
            float gloss = glossImg is not null
                ? (isRoughness ? 1f - glossImg.P[o] / 255f : glossImg.P[o] / 255f)
                : 0.5f;

            if (isPreUnpackedRgbm)
                metal = color.P[o + 3] / 255f;
            else if (isFused)
                metal = Math.Clamp((color.P[o + 3] / 255f - 0.1f) / 0.9f, 0f, 1f);
            else if (metalImg is not null)
                metal = metalImg.P[o] / 255f;

            if (specImg is not null)
            {
                if (specIsSg && !isPackedNog && glossImg is null)
                    gloss = specImg.P[o + 3] / 255f;

                (r, g, b, metal) = ConvertSpecularPixelToMetalness(color.P[o], color.P[o + 1], color.P[o + 2],
                    specImg.P[o], specImg.P[o + 1], specImg.P[o + 2]);
            }

            float ao = 1f, nx = 0f, ny = 0f, nz = 1f;
            if (nog is not null)
            {
                if (isPackedNog)
                {
                    gloss = nog.P[o] / 255f;
                    ao = nogHasAo ? nog.P[o + 2] / 255f : (aoImg is not null ? aoImg.P[o] / 255f : 1f);
                    float u = nog.P[o + 1] / 255f * 2f - 1f, v = nog.P[o + 3] / 255f * 2f - 1f;
                    nx = (u + v) * 0.5f; ny = (u - v) * 0.5f; nz = 1f - MathF.Abs(nx) - MathF.Abs(ny);
                }
                else
                {
                    nx = nog.P[o] / 255f * 2f - 1f;
                    ny = nog.P[o + 1] / 255f * 2f - 1f;
                    nz = nog.P[o + 2] / 255f * 2f - 1f;
                    if (aoImg is not null) ao = aoImg.P[o] / 255f;
                }
                var length = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
                if (length > 0f) { nx /= length; ny /= length; nz /= length; }
            }
            else if (aoImg is not null)
            {
                ao = aoImg.P[o] / 255f;
            }

            if (clearcoatImg is not null && isMastercraftChassis)
            {
                var cc = clearcoatImg.P[o] / 255f;
                if (cc > 0.1f)
                    gloss = MathF.Max(gloss, 0.72f + 0.24f * cc);
            }

            // 9lbw v2.7 Default: 30% AO on albedo RGB, 100% AO on Phong & Rim masks.
            var aoAlbedo = 1f + (ao - 1f) * AoAlbedoStrength;
            var isSightGlass = alphaMode == AlphaMode.Translucent && IsSightGlassName(name);
            if (isTintedGlass)
            {
                var glassCol = Vector3.Lerp(new Vector3(0.95f, 0.72f, 0.88f), vfxTint!.Value.Primary, 0.50f);
                r = glassCol.X; g = glassCol.Y; b = glassCol.Z;
            }
            float rgbAlpha = alphaMode switch
            {
                AlphaMode.NoDraw => 0f,
                AlphaMode.Translucent => opacityImg is not null
                    ? (inputs.OpacityIsPackedAlpha ? opacityImg.P[o] / 255f : OpacityPixel(opacityImg, o))
                    : (isTintedGlass ? 0.14f : 0.22f),
                AlphaMode.Alphatest => opacityImg is not null ? OpacityPixel(opacityImg, o) : 1f,
                _ => surfaceGgx ? 1f : (hasMetalness ? metal : 0f),
            };
            if (isSightGlass && rgbAlpha > 0.25f) rgbAlpha = 0.25f;
            albedo.Set(o, Math.Min(r * aoAlbedo, 1f), Math.Min(g * aoAlbedo, 1f), Math.Min(b * aoAlbedo, 1f), rgbAlpha);

            if (surfaceGgx)
            {
                normal.Set(o, nx * 0.5f + 0.5f, ny * 0.5f + 0.5f, nz * 0.5f + 0.5f, 1f);
                exponent.Set(o, gloss, hasMetalness ? 1f - metal : 1f, 0f, 1f);
                var rough = 1f - gloss;
                ggxAlpha2![i] = rough * rough * rough * rough;
                unitNormals![i * 3] = nx; unitNormals[i * 3 + 1] = ny; unitNormals[i * 3 + 2] = nz;
            }
            else
            {
                normal.Set(o, nx * 0.5f + 0.5f, ny * 0.5f + 0.5f, nz * 0.5f + 0.5f, Math.Min(MathF.Pow(gloss, 2.5f) + 1f / 255f, 1f) * ao);
                exponent.Set(o, Math.Min(MathF.Pow(gloss, 4f) * (1f - 0.5f * metal) + 1f / 255f, 1f), metal, 0f, gloss * ao);
            }

            glossSum += Math.Max(gloss, 0.5f);
            if (metal > 0.35f) { metalTintR += r; metalTintG += g; metalTintB += b; metalCount++; }
            if (metal > 0.5f) { tintR += r * metal; tintG += g * metal; tintB += b * metal; }
            else { tintR += 0.1; tintG += 0.1; tintB += 0.1; }
        }

        var vfxFmt = vfxTint is not null && !surfaceGgx && color.W * color.H <= 512 * 512 ? Bgra8888 : Dxt5;
        WriteVtf(Path.Combine(directory, name + "_rgb.vtf"), albedo, vfxFmt, EightBitAlpha);
        WriteVtf(Path.Combine(directory, name + "_n.vtf"), normal, Bgra8888, EightBitAlpha | NormalFlag);
        var ggxProcessor = surfaceGgx && ggxAlpha2 is not null && unitNormals is not null
            ? CreateToksvigMipProcessor(color.W, color.H, ggxAlpha2, unitNormals)
            : null;
        WriteVtf(Path.Combine(directory, name + "_e.vtf"), exponent, vfxFmt, EightBitAlpha, ggxProcessor);

        var hasEmissive = emissiveImg is not null;
        if (emissiveImg is not null)
            WriteVtf(Path.Combine(directory, name + "_emissive.vtf"), emissiveImg, vfxFmt, EightBitAlpha);

        var gloss01 = glossSum / count;
        var tier = isMastercraftChassis && clearcoatImg is not null ? "75"
            : gloss01 >= 0.9 ? "100" : gloss01 >= 0.85 ? "75" : gloss01 >= 0.8 ? "50"
            : gloss01 >= (isMastercraftChassis ? 0.55 : 0.7) ? "25" : "00";
        var tint = isMastercraftChassis && metalCount > count / 10
            ? string.Create(CultureInfo.InvariantCulture, $"[{Math.Clamp((metalTintR / metalCount) * 1.25, 0.12, 0.95):0.###} {Math.Clamp((metalTintG / metalCount) * 1.25, 0.12, 0.95):0.###} {Math.Clamp((metalTintB / metalCount) * 1.25, 0.12, 0.95):0.###}]")
            : string.Create(CultureInfo.InvariantCulture, $"[{tintR / count:0.###} {tintG / count:0.###} {tintB / count:0.###}]");

        var envmap = style switch
        {
            VmtEnvmapStyle.MwBase => "viper/shared/envmaps/specularity_" + tier,
            VmtEnvmapStyle.Cw25 => "cw2/shared/envmaps/specularity_" + tier,
            VmtEnvmapStyle.Arc9 => "arc9/shared/envmaps/specularity_50",
            _ => "env_cubemap",
        };
        var detailBlock = hasEmissive
            ? $"\n    \"$detail\" \"{path}_emissive\"\n    \"$detailscale\" \"1\"\n    \"$detailblendmode\" \"5\"{(isMastercraftChassis ? "\n    \"$detailblendfactor\" \"2.4\"" : "")}\n"
            : "";

        string vmt;
        if (alphaMode == AlphaMode.NoDraw)
        {
            vmt = $$"""
                "VertexLitGeneric"
                {
                    "$basetexture" "{{path}}_rgb"
                    "$alphatest" "1"
                    "$alphatestreference" "0.5"
                    "$no_draw" "1"
                }
                """.Replace("\r\n", "\n") + "\n";
        }
        else if (surfaceGgx)
        {
            var opacityBlock = alphaMode switch
            {
                AlphaMode.Translucent => "\n    \"$translucent\" \"1\"\n    \"$nocull\" \"1\"",
                AlphaMode.Alphatest => "\n    \"$alphatest\" \"1\"\n    \"$alphatestreference\" \"0.35\"\n    \"$allowalphatocoverage\" \"1\"",
                _ => "",
            };
            var sb = new StringBuilder();
            sb.Append("\"SurfaceGGX\"\n{\n");
            sb.Append($"    \"$model\" \"1\"\n");
            sb.Append($"    \"$basetexture\" \"{path}_rgb\"\n");
            sb.Append($"    \"$bumpmap\" \"{path}_n\"\n");
            sb.Append($"    \"$phongexponenttexture\" \"{path}_e\"\n");
            sb.Append($"    \"$metal\" \"{(hasMetalness ? "1" : "0")}\"\n\n");
            sb.Append("    \"$envmap\" \"env_cubemap\"\n");
            if (opacityBlock.Length > 0) sb.Append(opacityBlock).Append('\n');
            if (detailBlock.Length > 0) sb.Append(detailBlock);
            sb.Append("}\n");
            vmt = sb.ToString();
        }
        else if (alphaMode == AlphaMode.Translucent)
        {
            var cullLine = isTintedGlass ? "" : "\n    \"$nocull\" \"1\"";
            var glassBoost = isTintedGlass ? "8" : "2";
            var glassFresnel = isTintedGlass ? "[0.15 0.7 1.35]" : "[0.5 0.75 1]";
            var glassEnvmap = isTintedGlass ? "viper/shared/envmaps/specularity_100" : envmap;
            var glassEnvTint = isTintedGlass ? "[0.65 0.35 0.58]" : "[0.15 0.15 0.15]";
            vmt = $$"""
                "VertexLitGeneric"
                {
                    "$basetexture" "{{path}}_rgb"
                    "$bumpmap" "{{path}}_n"
                    "$translucent" "1"{{cullLine}}
                    "$phong" "1"
                    "$phongboost" "{{glassBoost}}"
                    "$phongfresnelranges" "{{glassFresnel}}"
                    "$envmap" "{{glassEnvmap}}"
                    "$envmaptint" "{{glassEnvTint}}"{{detailBlock}}
                }
                """.Replace("\r\n", "\n") + "\n";
        }
        else
        {
            var maxEnv = isMastercraftChassis ? "2.0" : "1";
            var proxy = style switch
            {
                VmtEnvmapStyle.MwBase => $"\n    \"Proxies\"\n    {{\n        \"MwEnvMapTint\"\n        {{\n            \"min\" \"0\"\n            \"max\" \"{maxEnv}\"\n            \"envmap\" \"{envmap}\"\n            \"color\" \"{tint}\"\n        }}\n    }}\n",
                VmtEnvmapStyle.Arc9 => $"\n    \"Proxies\"\n    {{\n        \"Arc9EnvMapTint\"\n        {{\n            \"min\" \"0\"\n            \"max\" \"1\"\n            \"color\" \"{tint}\"\n        }}\n    }}\n",
                _ => "\n",
            };
            var color2Val = isMastercraftChassis ? "[0.32 0.32 0.32]" : "[0 0 0]";
            var phongBoostVal = isMastercraftChassis ? "2.4" : "1";
            var phongAlbedoBoostVal = isMastercraftChassis ? "24" : "10";
            var phongFresnelVal = isMastercraftChassis ? "[0.75 0.45 1.35]" : "[1 0.1 0]";
            var rimExpVal = isMastercraftChassis ? "28" : "100";
            var rimBoostVal = isMastercraftChassis ? "2.4" : "1";
            var color2Line = alphaMode == AlphaMode.Alphatest
                ? "    \"$blendtintbybasealpha\" \"0\"\n    \"$alphatest\" \"1\"\n    \"$alphatestreference\" \"0.35\"\n    \"$allowalphatocoverage\" \"1\""
                : $"    \"$color2\" \"{color2Val}\"\n    \"$blendtintbybasealpha\" \"1\"";
            vmt = $$"""
                "VertexLitGeneric"
                {
                    "$basetexture" "{{path}}_rgb"
                    "$bumpmap" "{{path}}_n"
                    "$phongexponenttexture" "{{path}}_e"

                {{color2Line}}

                    "$phong" "1"
                    "$phongboost" "{{phongBoostVal}}"
                    "$phongalbedotint" "1"
                    "$phongalbedoboost" "{{phongAlbedoBoostVal}}"
                    "$phongfresnelranges" "{{phongFresnelVal}}"

                    "$rimlight" "1"
                    "$rimlightexponent" "{{rimExpVal}}"
                    "$rimmask" "1"
                    "$rimlightboost" "{{rimBoostVal}}"

                    "$normalmapalphaenvmapmask" "1"
                    "$envmap" "{{envmap}}"
                    "$envmaptint" "{{tint}}"{{detailBlock}}
                """.Replace("\r\n", "\n") + proxy + "}\n";
        }

        File.WriteAllText(Path.Combine(directory, name + ".vmt"), vmt);
        return $"ok   {name} {color.W}x{color.H}{(surfaceGgx ? " [SurfaceGGX]" : "")}{(hasEmissive ? " +emissive" : "")}{(nog is null ? " (no NOG: flat normal)" : "")}";
    }

    private static (float R, float G, float B, float Metal) ConvertSpecularPixelToMetalness(
        byte diffR, byte diffG, byte diffB, byte specR, byte specG, byte specB)
    {
        double dr = SrgbToLinearLut[diffR], dg = SrgbToLinearLut[diffG], db = SrgbToLinearLut[diffB];
        double sr = SrgbToLinearLut[specR], sg = SrgbToLinearLut[specG], sb = SrgbToLinearLut[specB];
        double oneMinusSpec = 1.0 - Math.Max(sr, Math.Max(sg, sb));
        double diffuseBr = PerceivedBrightness(dr, dg, db);
        double specBr = PerceivedBrightness(sr, sg, sb);

        double m = 0.0;
        if (specBr >= DielectricSpecular)
        {
            double b = diffuseBr * oneMinusSpec / (1.0 - DielectricSpecular) + specBr - 2.0 * DielectricSpecular;
            double c = DielectricSpecular - specBr;
            double discriminant = Math.Max(b * b - 4.0 * DielectricSpecular * c, 0.0);
            m = Math.Clamp((-b + Math.Sqrt(discriminant)) / (2.0 * DielectricSpecular), 0.0, 1.0);
        }

        double fromDiffuse = oneMinusSpec / (1.0 - DielectricSpecular) / Math.Max(1.0 - m, 1e-6);
        double fromSpecular = 1.0 / Math.Max(m, 1e-6);
        double blend = m * m;
        double Base(double d, double s) => d * fromDiffuse * (1.0 - blend) + (s - DielectricSpecular * (1.0 - m)) * fromSpecular * blend;

        return (LinearToSrgb01(Base(dr, sr)), LinearToSrgb01(Base(dg, sg)), LinearToSrgb01(Base(db, sb)), (float)m);
    }

    private static float LinearToSrgb01(double value)
    {
        value = Math.Clamp(value, 0.0, 1.0);
        double encoded = value <= 0.0031308 ? value * 12.92 : 1.055 * Math.Pow(value, 1.0 / 2.4) - 0.055;
        return (float)Math.Clamp(encoded, 0.0, 1.0);
    }

    private static double PerceivedBrightness(double r, double g, double b) =>
        Math.Sqrt(0.299 * r * r + 0.587 * g * g + 0.114 * b * b);

    private static float OpacityPixel(Image img, int offset) =>
        (img.P[offset + 3] < 255 ? img.P[offset + 3] : img.P[offset]) / 255f;

    private static bool HasAnyNonBlackRgb(byte[] rgba)
    {
        for (var o = 0; o < rgba.Length; o += 4)
            if (rgba[o] > 0 || rgba[o + 1] > 0 || rgba[o + 2] > 0) return true;
        return false;
    }

    /// <summary>
    /// Toksvig / vMF normal-variance roughness widening per mip for SurfaceGGX (matching 9lbw SpecularAntiAliasing).
    /// </summary>
    private static Action<int, Image> CreateToksvigMipProcessor(int width, int height, float[] baseAlpha2, float[] baseNormals)
    {
        var alphaLevels = new List<float[]> { baseAlpha2 };
        var normalLevels = new List<float[]> { baseNormals };
        int pw = width, ph = height;
        while (pw > 1 || ph > 1)
        {
            int cw = Math.Max(1, pw / 2), ch = Math.Max(1, ph / 2);
            var prevA = alphaLevels[^1];
            var prevN = normalLevels[^1];
            var curA = new float[cw * ch];
            var curN = new float[cw * ch * 3];
            for (var y = 0; y < ch; y++)
                for (var x = 0; x < cw; x++)
                {
                    float sumA = 0, sumNx = 0, sumNy = 0, sumNz = 0;
                    var samples = 0;
                    for (var sy = y * 2; sy < Math.Min(y * 2 + 2, ph); sy++)
                        for (var sx = x * 2; sx < Math.Min(x * 2 + 2, pw); sx++)
                        {
                            var p = sy * pw + sx;
                            sumA += prevA[p];
                            sumNx += prevN[p * 3];
                            sumNy += prevN[p * 3 + 1];
                            sumNz += prevN[p * 3 + 2];
                            samples++;
                        }
                    var ci = y * cw + x;
                    curA[ci] = sumA / samples;
                    curN[ci * 3] = sumNx / samples;
                    curN[ci * 3 + 1] = sumNy / samples;
                    curN[ci * 3 + 2] = sumNz / samples;
                }
            alphaLevels.Add(curA);
            normalLevels.Add(curN);
            pw = cw; ph = ch;
        }

        return (level, mip) =>
        {
            if (level <= 0 || level >= alphaLevels.Count) return;
            var aLevel = alphaLevels[level];
            var nLevel = normalLevels[level];
            for (var i = 0; i < mip.W * mip.H; i++)
            {
                float alpha2 = aLevel[i];
                float nx = nLevel[i * 3], ny = nLevel[i * 3 + 1], nz = nLevel[i * 3 + 2];
                float len = Math.Clamp(MathF.Sqrt(nx * nx + ny * ny + nz * nz), 1e-4f, 1f);
                if (len < 0.9999f)
                    alpha2 += 2f * (1f - len * len) / (3f * len - len * len * len);
                float gloss = 1f - MathF.Pow(Math.Min(alpha2, 1f), 0.25f);
                mip.P[i * 4] = Byte(Math.Clamp(gloss, 0f, 1f));
            }
        };
    }

    public static void EnsureCw25SharedEnvmaps(string materialsDirectory, string cdMaterials)
    {
        var materialsRoot = ResolveMaterialsRoot(materialsDirectory, cdMaterials);
        var targetDir = Path.Combine(materialsRoot, "cw2", "shared", "envmaps");
        Directory.CreateDirectory(targetDir);

        var sourceDir = FindBundledEnvmapsDirectory();
        foreach (var tier in SpecularityTiers)
        {
            var fileName = $"specularity_{tier}.vtf";
            var dstPath = Path.Combine(targetDir, fileName);
            if (File.Exists(dstPath)) continue;

            var srcPath = sourceDir is null ? null : Path.Combine(sourceDir, fileName);
            if (srcPath is not null && File.Exists(srcPath))
                File.Copy(srcPath, dstPath, overwrite: true);
            else
                WriteFallbackCubemapVtf(dstPath);
        }
    }

    private static string ResolveMaterialsRoot(string materialsDirectory, string cdMaterials)
    {
        var dir = Path.GetFullPath(materialsDirectory);
        for (var cursor = dir; cursor is not null; cursor = Path.GetDirectoryName(cursor))
            if (string.Equals(Path.GetFileName(cursor), "materials", StringComparison.OrdinalIgnoreCase))
                return cursor;

        var segments = cdMaterials.Trim().Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Length;
        for (var i = 0; i < segments; i++)
            dir = Path.GetDirectoryName(dir) ?? dir;
        return dir;
    }

    private static string? FindBundledEnvmapsDirectory()
    {
        var direct = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "envmaps"),
            Path.Combine(AppContext.BaseDirectory, "Qc", "envmaps"),
            @"C:\Users\47592\Documents\GitHub\mwb-materials\mwb-materials\envmaps",
        };
        foreach (var candidate in direct)
            if (File.Exists(Path.Combine(candidate, "specularity_50.vtf"))) return candidate;

        foreach (var anchor in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var cur = anchor;
            for (var depth = 0; depth < 8 && !string.IsNullOrEmpty(cur); depth++)
            {
                var rels = new[]
                {
                    Path.Combine(cur, "fork", "AlchemyStars", "src", "AlchemyStars.Engine", "Qc", "envmaps"),
                    Path.Combine(cur, "src", "AlchemyStars.Engine", "Qc", "envmaps"),
                    Path.Combine(cur, "Qc", "envmaps"),
                };
                foreach (var rel in rels)
                    if (File.Exists(Path.Combine(rel, "specularity_50.vtf"))) return rel;
                cur = Path.GetDirectoryName(cur);
            }
        }
        return null;
    }

    private static void WriteFallbackCubemapVtf(string path)
    {
        // Minimal 16x16 BGRA8888 6-face EnvMap VTF 7.2 (no mips) when bundled files are unavailable.
        const int size = 16;
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("VTF\0"u8);
        writer.Write(7u); writer.Write(2u); writer.Write(80u);
        writer.Write((ushort)size); writer.Write((ushort)size); writer.Write(0x4000u); // ENVMAP
        writer.Write((ushort)1); writer.Write((ushort)0); writer.Write(0u);
        writer.Write(0.5f); writer.Write(0.5f); writer.Write(0.5f); writer.Write(0u);
        writer.Write(1f); writer.Write(Bgra8888); writer.Write((byte)1);
        writer.Write(-1); writer.Write((byte)0); writer.Write((byte)0); writer.Write((ushort)1);
        writer.Write(new byte[80 - 65]);
        var faceData = new byte[size * size * 4];
        for (var i = 0; i < faceData.Length; i += 4) { faceData[i] = 128; faceData[i + 1] = 128; faceData[i + 2] = 128; faceData[i + 3] = 255; }
        for (var face = 0; face < 6; face++) writer.Write(faceData);
    }

    /// <summary>
    /// Hashed exports (image_&lt;hash&gt;.png) lose the _c&amp;_s~ name, so fused colour/specular is told by its alpha:
    /// a metal mask has real insulator areas (ammo_unspent_9p: brass/copper 255, primer/paint 0), while a plain
    /// colour map stays opaque. Without this the cartridge renders as flat saturated diffuse.
    /// </summary>
    private static bool HashedFused(string path, Image color)
    {
        if (!Path.GetFileName(path).StartsWith("image_", StringComparison.OrdinalIgnoreCase)) return false;
        var low = 0;
        for (var i = 3; i < color.P.Length; i += 4) if (color.P[i] < 128) low++;
        return low > color.W * color.H / 100;
    }

    private sealed class Image(int width, int height)
    {
        public int W { get; } = width;
        public int H { get; } = height;
        public byte[] P { get; } = new byte[width * height * 4];

        public void Set(int offset, float r, float g, float b, float a)
        {
            P[offset] = Byte(r); P[offset + 1] = Byte(g); P[offset + 2] = Byte(b); P[offset + 3] = Byte(a);
        }
    }

    private static byte Byte(float value) => (byte)Math.Clamp((int)(value * 255 + 0.5f), 0, 255);

    /// <summary>Unpremultiplied RGBA8888 without colour-space conversion: every channel is data, not colour.</summary>
    private static Image Load(string path)
    {
        // A stream, not the path: SKCodec.Create(path) fails on paths at MAX_PATH (long saluki material folders).
        using var codec = SKCodec.Create(File.OpenRead(path)) ?? throw new InvalidDataException($"unsupported image: {Path.GetFileName(path)}");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var image = new Image(info.Width, info.Height);
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(image.P, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            var result = codec.GetPixels(info, handle.AddrOfPinnedObject());
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
                throw new InvalidDataException($"{Path.GetFileName(path)}: {result}");
        }
        finally { handle.Free(); }
        return image;
    }

    /// <summary>Box-halves until both sides fit <paramref name="maxSize"/>.</summary>
    private static Image Fit(Image image, int maxSize)
    {
        while (image.W > maxSize || image.H > maxSize) image = Half(image);
        return image;
    }

    private static Image Half(Image source)
    {
        var result = new Image(Math.Max(1, source.W / 2), Math.Max(1, source.H / 2));
        for (var y = 0; y < result.H; y++)
            for (var x = 0; x < result.W; x++)
                for (var c = 0; c < 4; c++)
                {
                    int x0 = Math.Min(x * 2, source.W - 1), x1 = Math.Min(x * 2 + 1, source.W - 1);
                    int y0 = Math.Min(y * 2, source.H - 1), y1 = Math.Min(y * 2 + 1, source.H - 1);
                    var sum = source.P[(y0 * source.W + x0) * 4 + c] + source.P[(y0 * source.W + x1) * 4 + c]
                        + source.P[(y1 * source.W + x0) * 4 + c] + source.P[(y1 * source.W + x1) * 4 + c];
                    result.P[(y * result.W + x) * 4 + c] = (byte)((sum + 2) / 4);
                }
        return result;
    }

    // ponytail: nearest-neighbour for NOG/colour size mismatch (rare in CoD exports); bilinear if it shows.
    private static Image Resample(Image source, int width, int height)
    {
        if (source.W == width && source.H == height) return source;
        var result = new Image(width, height);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                Array.Copy(source.P, ((y * source.H / height) * source.W + x * source.W / width) * 4, result.P, (y * width + x) * 4, 4);
        return result;
    }

    /// <summary>VTF 7.2, full mip chain (unless <paramref name="noMips"/>), no low-res thumbnail.</summary>
    private static void WriteVtf(string path, Image image, int format, uint flags, Action<int, Image>? mipPostProcess = null, bool noMips = false)
    {
        var mips = new List<Image> { image };
        while (!noMips && (mips[^1].W > 1 || mips[^1].H > 1))
        {
            var next = Half(mips[^1]);
            mipPostProcess?.Invoke(mips.Count, next);
            mips.Add(next);
        }
        Vector3 reflectivity = default;
        for (var i = 0; i < image.P.Length; i += 4)
            reflectivity += new Vector3(MathF.Pow(image.P[i] / 255f, 2.2f), MathF.Pow(image.P[i + 1] / 255f, 2.2f), MathF.Pow(image.P[i + 2] / 255f, 2.2f));
        reflectivity /= image.W * image.H;

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("VTF\0"u8);
        writer.Write(7u); writer.Write(2u); writer.Write(80u);
        writer.Write((ushort)image.W); writer.Write((ushort)image.H); writer.Write(flags);
        writer.Write((ushort)1); writer.Write((ushort)0); writer.Write(0u);
        writer.Write(reflectivity.X); writer.Write(reflectivity.Y); writer.Write(reflectivity.Z); writer.Write(0u);
        writer.Write(1f); writer.Write(format); writer.Write((byte)mips.Count);
        writer.Write(-1); writer.Write((byte)0); writer.Write((byte)0); writer.Write((ushort)1);
        writer.Write(new byte[80 - 65]);
        for (var level = mips.Count - 1; level >= 0; level--)
            writer.Write(format == Dxt5 ? Dxt5Encode(mips[level]) : Bgra(mips[level]));
    }

    private static byte[] Bgra(Image image)
    {
        var data = new byte[image.P.Length];
        for (var i = 0; i < data.Length; i += 4)
        {
            data[i] = image.P[i + 2]; data[i + 1] = image.P[i + 1]; data[i + 2] = image.P[i]; data[i + 3] = image.P[i + 3];
        }
        return data;
    }

    /// <summary>BC3: bounding-box endpoints, nearest palette index. Fast and good enough for phong/albedo data.</summary>
    private static byte[] Dxt5Encode(Image image) => Dxt5Encode(image.W, image.H, image.P);

    internal static byte[] Dxt5Encode(int width, int height, byte[] rgba)
    {
        int blocksX = Math.Max(1, (width + 3) / 4), blocksY = Math.Max(1, (height + 3) / 4);
        var output = new byte[blocksX * blocksY * 16];
        Span<byte> block = stackalloc byte[64];
        for (var by = 0; by < blocksY; by++)
            for (var bx = 0; bx < blocksX; bx++)
            {
                for (var p = 0; p < 16; p++)
                {
                    int x = Math.Min(bx * 4 + p % 4, width - 1), y = Math.Min(by * 4 + p / 4, height - 1);
                    rgba.AsSpan((y * width + x) * 4, 4).CopyTo(block[(p * 4)..]);
                }
                EncodeBlock(block, output.AsSpan((by * blocksX + bx) * 16, 16));
            }
        return output;
    }

    private static void EncodeBlock(ReadOnlySpan<byte> px, Span<byte> output)
    {
        // Alpha: 8-value mode (a0 > a1); equal endpoints fall through to index 0 everywhere.
        byte a0 = 0, a1 = 255;
        for (var p = 0; p < 16; p++) { a0 = Math.Max(a0, px[p * 4 + 3]); a1 = Math.Min(a1, px[p * 4 + 3]); }
        Span<int> alphas = stackalloc int[8];
        alphas[0] = a0; alphas[1] = a1;
        for (var i = 1; i < 7; i++) alphas[i + 1] = a0 > a1 ? ((7 - i) * a0 + i * a1) / 7 : a0;
        output[0] = a0; output[1] = a1;
        ulong alphaBits = 0;
        for (var p = 0; p < 16; p++) alphaBits |= (ulong)Nearest(alphas, px[p * 4 + 3]) << (3 * p);
        for (var i = 0; i < 6; i++) output[2 + i] = (byte)(alphaBits >> (8 * i));

        // Colour: farthest-pair actual pixel RGB endpoints (avoids fake off-axis bounding-box colours on sharp edges).
        int bestA = 0, bestB = 0, bestDistSq = -1;
        for (var i = 0; i < 16; i++)
            for (var j = i + 1; j < 16; j++)
            {
                int dr = px[i * 4] - px[j * 4], dg = px[i * 4 + 1] - px[j * 4 + 1], db = px[i * 4 + 2] - px[j * 4 + 2];
                int d2 = dr * dr + dg * dg + db * db;
                if (d2 > bestDistSq) { bestDistSq = d2; bestA = i; bestB = j; }
            }
        var c0 = To565(px[bestA * 4], px[bestA * 4 + 1], px[bestA * 4 + 2]);
        var c1 = To565(px[bestB * 4], px[bestB * 4 + 1], px[bestB * 4 + 2]);
        if (c0 < c1) (c0, c1) = (c1, c0);
        Span<int> palette = stackalloc int[12];
        From565(c0, palette[..3]); From565(c1, palette[3..6]);
        for (var c = 0; c < 3; c++)
        {
            palette[6 + c] = (2 * palette[c] + palette[3 + c]) / 3;
            palette[9 + c] = (palette[c] + 2 * palette[3 + c]) / 3;
        }
        uint colorBits = 0;
        if (c0 != c1)
            for (var p = 0; p < 16; p++)
            {
                int best = 0, bestDistance = int.MaxValue;
                for (var i = 0; i < 4; i++)
                {
                    int dr = px[p * 4] - palette[i * 3], dg = px[p * 4 + 1] - palette[i * 3 + 1], db = px[p * 4 + 2] - palette[i * 3 + 2];
                    var distance = dr * dr + dg * dg + db * db;
                    if (distance < bestDistance) { bestDistance = distance; best = i; }
                }
                colorBits |= (uint)best << (2 * p);
            }
        output[8] = (byte)c0; output[9] = (byte)(c0 >> 8); output[10] = (byte)c1; output[11] = (byte)(c1 >> 8);
        output[12] = (byte)colorBits; output[13] = (byte)(colorBits >> 8); output[14] = (byte)(colorBits >> 16); output[15] = (byte)(colorBits >> 24);
    }

    private static int Nearest(ReadOnlySpan<int> values, int value)
    {
        var best = 0;
        for (var i = 1; i < values.Length; i++) if (Math.Abs(values[i] - value) < Math.Abs(values[best] - value)) best = i;
        return best;
    }

    private static ushort To565(int r, int g, int b) => (ushort)(((r * 31 + 127) / 255 << 11) | ((g * 63 + 127) / 255 << 5) | ((b * 31 + 127) / 255));

    private static void From565(int c, Span<int> rgb)
    {
        rgb[0] = ((c >> 11) & 31) * 255 / 31; rgb[1] = ((c >> 5) & 63) * 255 / 63; rgb[2] = (c & 31) * 255 / 31;
    }
}
