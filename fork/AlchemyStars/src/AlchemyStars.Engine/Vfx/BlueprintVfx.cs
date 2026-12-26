using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AlchemyStars.Engine;

public sealed record BlueprintVfxTheme(
    string Id,
    string DisplayName,
    BlueprintColorPalette Palette,
    string SpriteMotif,
    bool EnableKillBurst = true);

public sealed record BlueprintVfxSpec(
    string ThemeId,
    string DisplayName,
    BlueprintColorPalette Palette,
    string SpriteMotif,
    bool EnableKillBurst = true,
    string? MuzzleTemplatePcf = null,
    string? MuzzleTemplateSystem = null,
    string? MuzzleSupTemplatePcf = null,
    string? MuzzleSupTemplateSystem = null,
    string? TracerTemplatePcf = null,
    string? TracerTemplateSystem = null,
    string? ImpactTemplatePcf = null,
    string? ImpactTemplateSystem = null);

public sealed record GeneratedBlueprintVfx(
    string RelativePcfPath,
    string MuzzleSystem,
    string MuzzleSupSystem,
    string TracerSystem,
    string ImpactSystem,
    string InspectFlashSystem,
    string InspectAuraSystem,
    string KillSystem,
    IReadOnlyList<string> GeneratedSprites)
{
    public IReadOnlyList<string> AllSystems =>
        [MuzzleSystem, MuzzleSupSystem, TracerSystem, ImpactSystem, InspectFlashSystem, InspectAuraSystem, KillSystem];
}

public sealed record GeneratedInspectHolo(
    string HoloId,
    string ReadyMaterial,
    string SetMaterial,
    string? GoMaterial,
    IReadOnlyList<string> ScreenMaterials,
    string FrameGlowMaterial,
    string FlareStarMaterial,
    string OrbitArcMaterial,
    string BeamMaterial,
    string GoBannerMaterial,
    string RibbonMaterial,
    string WispMaterial,
    string FinaleStarMaterial,
    IReadOnlyList<string> CompiledShaders,
    string ReadyShaderMaterial,
    string SetShaderMaterial,
    string GoShaderMaterial,
    IReadOnlyList<string> ScreenShaderMaterials,
    string RibbonShaderMaterial,
    string ImpactRingShaderMaterial,
    string ImpactFlameShaderMaterial,
    IReadOnlyList<string> SongSounds,
    IReadOnlyList<string> Phase1Sounds,
    IReadOnlyList<string> Phase2Sounds,
    IReadOnlyList<string> Phase3Sounds);

/// <summary>
/// Declarative Blueprint VFX themes, procedural particle sprite VTF/VMT generator, and 7-system PCF builder
/// (muzzle, suppressed muzzle, tracer, impact, inspect flash, inspect aura, kill/dismemberment burst).
/// </summary>
public static partial class BlueprintVfx
{
    private const int SpriteSize = 256;

    public static readonly IReadOnlyDictionary<string, BlueprintVfxTheme> BuiltInThemes =
        new Dictionary<string, BlueprintVfxTheme>(StringComparer.OrdinalIgnoreCase)
        {
            ["echo_endo"] = new("echo_endo", "Echo Endo", new(new(255, 79, 216), new(56, 243, 255), new(255, 31, 143)), "kawaii"),
            ["electric"] = new("electric", "Electric", new(new(64, 210, 255), new(210, 245, 255), new(40, 110, 255)), "spark"),
            ["plasma"] = new("plasma", "Plasma", new(new(140, 90, 255), new(70, 235, 255), new(255, 80, 220)), "spark"),
            ["fire"] = new("fire", "Incendiary", new(new(255, 130, 32), new(255, 225, 110), new(255, 50, 20)), "spark"),
            ["toxic"] = new("toxic", "Toxic", new(new(85, 255, 75), new(185, 255, 95), new(20, 190, 90)), "spark"),
            ["gold"] = new("gold", "BlackCell Gold", new(new(255, 205, 65), new(255, 242, 175), new(235, 145, 20)), "spark"),
        };

    /// <summary>
    /// Resolves a <see cref="BlueprintVfxSpec"/> from a theme ID (e.g. "echo_endo"), an explicit JSON file path,
    /// or a <c>blueprint_vfx.json</c> file located inside <paramref name="blueprintDir"/>. Returns null if none apply.
    /// </summary>
    public static BlueprintVfxSpec? ResolveSpec(string? configOrTheme, string? blueprintDir, bool hasCustomInspect, string? displayNameHint = null)
    {
        var candidate = configOrTheme?.Trim() ?? "";
        if (candidate.Length == 0 && !string.IsNullOrWhiteSpace(blueprintDir))
        {
            var autoJson = Path.Combine(blueprintDir, "blueprint_vfx.json");
            if (File.Exists(autoJson)) candidate = autoJson;
        }

        if (candidate.Length > 0 && File.Exists(candidate))
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(candidate));
            var root = doc.RootElement;
            static string? GetStr(JsonElement e, string key) =>
                e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            static bool? GetBool(JsonElement e, string key) =>
                e.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
            static Rgba ParseRgb(JsonElement e, string key, Rgba fallback)
            {
                if (!e.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() < 3)
                    return fallback;
                byte ByteAt(int i, byte def) => i < arr.GetArrayLength() && arr[i].ValueKind == JsonValueKind.Number
                    ? (byte)Math.Clamp(arr[i].GetInt32(), 0, 255) : def;
                return new Rgba(ByteAt(0, fallback.R), ByteAt(1, fallback.G), ByteAt(2, fallback.B), ByteAt(3, 255));
            }

            var themeId = GetStr(root, "theme") ?? GetStr(root, "Theme") ?? "echo_endo";
            var baseTheme = BuiltInThemes.GetValueOrDefault(themeId) ?? BuiltInThemes["echo_endo"];
            return new BlueprintVfxSpec(
                baseTheme.Id,
                GetStr(root, "displayName") ?? GetStr(root, "DisplayName") ?? baseTheme.DisplayName,
                new(
                    ParseRgb(root, "primary", ParseRgb(root, "Primary", baseTheme.Palette.Primary)),
                    ParseRgb(root, "secondary", ParseRgb(root, "Secondary", baseTheme.Palette.Secondary)),
                    ParseRgb(root, "accent", ParseRgb(root, "Accent", baseTheme.Palette.Accent))),
                GetStr(root, "spriteMotif") ?? GetStr(root, "SpriteMotif") ?? baseTheme.SpriteMotif,
                GetBool(root, "enableKillBurst") ?? GetBool(root, "EnableKillBurst") ?? baseTheme.EnableKillBurst);
        }

        if (candidate.Length > 0 && BuiltInThemes.TryGetValue(candidate, out var theme))
            return new BlueprintVfxSpec(theme.Id, theme.DisplayName, theme.Palette, theme.SpriteMotif, theme.EnableKillBurst);

        if (hasCustomInspect || (displayNameHint?.Contains("Siren", StringComparison.OrdinalIgnoreCase) == true)
            || (displayNameHint?.Contains("Endo", StringComparison.OrdinalIgnoreCase) == true)
            || (displayNameHint?.Contains("Echo", StringComparison.OrdinalIgnoreCase) == true))
        {
            var def = BuiltInThemes["echo_endo"];
            return new BlueprintVfxSpec(def.Id, def.DisplayName, def.Palette, def.SpriteMotif, def.EnableKillBurst);
        }

        return null;
    }

    /// <summary>
    /// Generates custom additive SpriteCard VTF/VMT sprites and the 7-system DMX Binary v2 / PCF v1 file
    /// under <paramref name="outputAddonRoot"/>. Clones official MWBase templates when <paramref name="mwBaseParticlesDir"/>
    /// contains them and layers custom blueprint sprites on top.
    /// </summary>
    public static GeneratedBlueprintVfx GenerateBlueprintPcf(
        string outputAddonRoot,
        string weaponId,
        string variantTag,
        BlueprintVfxSpec spec,
        string? mwBaseParticlesDir = null,
        string? blueprintDir = null)
    {
        var ns = MwBaseLua.Identifier($"{weaponId}_{variantTag}");
        var pfx = $"mwb_bp_{ns}";
        var relPcf = $"particles/{pfx}.pcf";
        var pcfPath = Path.Combine(outputAddonRoot, "particles", $"{pfx}.pcf");
        Directory.CreateDirectory(Path.GetDirectoryName(pcfPath)!);

        var spriteRelDir = $"particles/{ns}";
        var spriteAbsDir = Path.Combine(outputAddonRoot, "materials", "particles", ns);
        Directory.CreateDirectory(spriteAbsDir);

        var generatedSprites = new List<string>();
        string WriteSprite(string name, Func<byte[]> pixelsFactory, bool additive = true)
        {
            var vtfPath = Path.Combine(spriteAbsDir, name + ".vtf");
            var vmtPath = Path.Combine(spriteAbsDir, name + ".vmt");
            var userPng = string.IsNullOrWhiteSpace(blueprintDir) ? null : Path.Combine(blueprintDir, "vfx_sprites", name + ".png");
            if (userPng is not null && File.Exists(userPng))
                CodMaterialConverter.WriteImageVtf(userPng, vtfPath, SpriteSize);
            else
                CodMaterialConverter.WriteRgbaVtf(vtfPath, SpriteSize, SpriteSize, pixelsFactory(), clamp: true, noMips: false);
            var vmtRel = $"{spriteRelDir}/{name}";
            var addLine = additive ? "\t\"$additive\" \"1\"\n" : "";
            File.WriteAllText(vmtPath,
                $"\"SpriteCard\"\n{{\n\t\"$basetexture\" \"{vmtRel}\"\n{addLine}\t\"$vertexcolor\" \"1\"\n\t\"$vertexalpha\" \"1\"\n\t\"$translucent\" \"1\"\n}}\n");
            generatedSprites.Add(vmtRel);
            return vmtRel + ".vmt";
        }

        var heartMat = WriteSprite("bp_sprite_heart", RenderHeartSprite);
        var starMat = WriteSprite("bp_sprite_star", RenderStarSprite);
        var noteMat = WriteSprite("bp_sprite_note", RenderMusicNoteSprite);
        var glowMat = WriteSprite("bp_sprite_glow", RenderGlowSprite);
        var starburstMat = WriteSprite("bp_sprite_starburst", RenderStarburstSprite);
        // Non-additive cel-shaded hot-magenta wisps stay bright and high-contrast even on sunlit concrete
        var wispMat = WriteSprite("bp_sprite_wisp", RenderWispSprite, additive: false);
        var swirlMat = WriteSprite("bp_sprite_swirl", RenderSwirlSprite);

        var isKawaii = spec.SpriteMotif.Equals("kawaii", StringComparison.OrdinalIgnoreCase);
        var pal = spec.Palette;
        var doc = new SourcePcf.DmxDocument { EncodingVersion = 2, FormatVersion = 1 };
        doc.EnsureRoot();

        SourcePcf.DmxDocument? LoadTemplate(string fileName)
        {
            if (string.IsNullOrWhiteSpace(mwBaseParticlesDir)) return null;
            var path = Path.Combine(mwBaseParticlesDir, fileName);
            if (!File.Exists(path)) return null;
            try { return SourcePcf.Decode(File.ReadAllBytes(path)); }
            catch { return null; }
        }

        var fxTpl = LoadTemplate("matin_mwb_fx.pcf");
        var supTpl = LoadTemplate("matin_mwb_suppressor_fx.pcf");
        var tracerTpl = LoadTemplate("mgbase_tracer.pcf");
        var impactTpl = LoadTemplate("matin_mwb_dragon_breath_impact_fx.pcf");

        // 1. Muzzle flash
        var muzzleName = $"{pfx}_muzzle";
        SourcePcf.DmxElement? muzzle;
        if (isKawaii)
        {
            // Razor-sharp anime golden-orange/white-hot starburst matching MW3 Sweet Siren 4:27 (no smoky dust clouds)
            muzzle = SourcePcf.CreateSystem(doc, muzzleName, starburstMat, 16, viewModelEffect: true);
            SourcePcf.EmitInstant(doc, muzzle, 3);
            SourcePcf.InitLifetime(doc, muzzle, 0.045f, 0.085f);
            SourcePcf.InitRadius(doc, muzzle, 8.0f, 13.5f);
            SourcePcf.InitColorRandom(doc, muzzle, new(255, 255, 255), new(255, 245, 215));
            SourcePcf.InitRotationRandom(doc, muzzle, 360f);
            SourcePcf.OpRadiusScale(doc, muzzle, 0.72f, 1.18f);
            SourcePcf.OpColorFade(doc, muzzle, new(255, 145, 45), 0.45f, 1f);
            SourcePcf.OpAlphaFadeAndDecay(doc, muzzle, 0.04f, 0.42f);
            SourcePcf.RenderSprites(doc, muzzle, additive: true);

            var muzzleGlow = SourcePcf.CreateSystem(doc, $"{pfx}_muzzle_glow", glowMat, 8, viewModelEffect: true);
            SourcePcf.EmitInstant(doc, muzzleGlow, 2);
            SourcePcf.InitLifetime(doc, muzzleGlow, 0.04f, 0.075f);
            SourcePcf.InitRadius(doc, muzzleGlow, 8.5f, 13.0f);
            SourcePcf.InitColorRandom(doc, muzzleGlow, new(255, 248, 200), new(255, 145, 35));
            SourcePcf.OpRadiusScale(doc, muzzleGlow, 0.95f, 0.30f);
            SourcePcf.OpAlphaFadeAndDecay(doc, muzzleGlow, 0.04f, 0.35f);
            SourcePcf.RenderSprites(doc, muzzleGlow, additive: true);
            SourcePcf.AddChild(doc, muzzle, muzzleGlow);

            var muzzleSpark = BuildSparkChild(doc, $"{pfx}_muzzle_stars", starMat, 7, 0.07f, 0.17f, 1.4f, 3.0f, 65f, 175f, new(255, 252, 220), new(255, 150, 40), viewModelEffect: true);
            SourcePcf.AddChild(doc, muzzle, muzzleSpark);
        }
        else
        {
            muzzle = fxTpl is not null
                ? SourcePcf.CloneAndRetintSystem(fxTpl, doc, spec.MuzzleTemplateSystem ?? "mwb_muzzle_smg_0", muzzleName, pal, $"{pfx}_mz")
                : null;
            if (muzzle is null)
            {
                muzzle = SourcePcf.CreateSystem(doc, muzzleName, glowMat, 24, viewModelEffect: true);
                SourcePcf.EmitInstant(doc, muzzle, 8);
                SourcePcf.InitLifetime(doc, muzzle, 0.05f, 0.12f);
                SourcePcf.InitRadius(doc, muzzle, 3.5f, 8.5f);
                SourcePcf.InitColorRandom(doc, muzzle, pal.Primary, pal.Secondary);
                SourcePcf.InitPositionSphere(doc, muzzle, 1.5f, 30f, 110f);
                SourcePcf.OpRadiusScale(doc, muzzle, 1.2f, 0.25f);
                SourcePcf.OpAlphaFadeAndDecay(doc, muzzle, 0.05f, 0.35f);
                SourcePcf.RenderSprites(doc, muzzle, additive: true);
            }
            var muzzleSpark = BuildSparkChild(doc, $"{pfx}_muzzle_stars", starMat, 10, 0.08f, 0.2f, 1.2f, 2.8f, 65f, 170f, pal.Secondary, pal.Primary, viewModelEffect: true);
            SourcePcf.AddChild(doc, muzzle, muzzleSpark);
        }

        // 2. Suppressed muzzle flash
        var muzzleSupName = $"{pfx}_muzzle_sup";
        var supPalette = isKawaii
            ? new BlueprintColorPalette(new(255, 165, 65), new(255, 115, 210), new(255, 242, 195))
            : pal;
        var muzzleSup = supTpl is not null
            ? SourcePcf.CloneAndRetintSystem(supTpl, doc, spec.MuzzleSupTemplateSystem ?? "mwb_suppressor_0", muzzleSupName, supPalette, $"{pfx}_ms")
            : null;
        if (muzzleSup is null)
        {
            muzzleSup = SourcePcf.CreateSystem(doc, muzzleSupName, glowMat, 16, viewModelEffect: true);
            SourcePcf.EmitInstant(doc, muzzleSup, 5);
            SourcePcf.InitLifetime(doc, muzzleSup, 0.06f, 0.14f);
            SourcePcf.InitRadius(doc, muzzleSup, 2.0f, 4.5f);
            SourcePcf.InitColorRandom(doc, muzzleSup, supPalette.Secondary, supPalette.Accent);
            SourcePcf.InitPositionSphere(doc, muzzleSup, 1.0f, 15f, 55f);
            SourcePcf.OpRadiusScale(doc, muzzleSup, 0.8f, 1.6f);
            SourcePcf.OpAlphaFadeAndDecay(doc, muzzleSup, 0.08f, 0.4f);
            SourcePcf.RenderSprites(doc, muzzleSup, additive: true);
        }
        if (isKawaii)
        {
            var supStars = BuildSparkChild(doc, $"{pfx}_muzzle_sup_stars", starMat, 4, 0.06f, 0.14f, 0.7f, 1.5f, 35f, 95f, new(255, 242, 195), new(255, 130, 195), viewModelEffect: true);
            SourcePcf.AddChild(doc, muzzleSup, supStars);
        }

        // 3. Tracer (authentic MW3 white-gold -> hot-pink/coral streak for kawaii, ZERO cyan)
        var tracerName = $"{pfx}_tracer";
        var tracerPalette = isKawaii
            ? new BlueprintColorPalette(new(255, 245, 205), new(255, 95, 180), new(255, 165, 70))
            : pal;
        var tracer = tracerTpl is not null
            ? SourcePcf.CloneAndRetintSystem(tracerTpl, doc, spec.TracerTemplateSystem ?? "mgbase_tracer_small", tracerName, tracerPalette, $"{pfx}_tr")
            : null;
        if (tracer is null)
        {
            tracer = SourcePcf.CreateSystem(doc, tracerName, glowMat, 32);
            SourcePcf.EmitInstant(doc, tracer, 18);
            SourcePcf.InitSequentialPath(doc, tracer, 18, 0, 1);
            SourcePcf.InitLifetime(doc, tracer, 0.08f, 0.14f);
            SourcePcf.InitRadius(doc, tracer, 1.4f, 2.6f);
            SourcePcf.InitColorRandom(doc, tracer, tracerPalette.Primary, tracerPalette.Secondary);
            SourcePcf.InitTrailLength(doc, tracer, 0.08f, 0.14f);
            SourcePcf.OpAlphaFadeAndDecay(doc, tracer, 0.02f, 0.35f);
            SourcePcf.RenderSpriteTrail(doc, tracer, 4f, 42f);
        }

        // 4. Impact spark burst
        var impactName = $"{pfx}_impact";
        SourcePcf.DmxElement? impact;
        if (isKawaii)
        {
            // Authentic 4:27 3-layer anime hit VFX: spinning pink swirl ring + rising non-additive magenta flame wisps + bouncing golden starbursts + flash core
            impact = SourcePcf.CreateSystem(doc, impactName, swirlMat, 16);
            SourcePcf.EmitInstant(doc, impact, 2);
            SourcePcf.InitLifetime(doc, impact, 0.22f, 0.38f);
            SourcePcf.InitRadius(doc, impact, 12.0f, 18.0f);
            SourcePcf.InitColorRandom(doc, impact, new(255, 255, 255), new(255, 175, 240));
            SourcePcf.InitRotationRandom(doc, impact, 360f);
            SourcePcf.OpRotationSpin(doc, impact, 240f, 420f);
            SourcePcf.OpRadiusScale(doc, impact, 0.35f, 1.25f);
            SourcePcf.OpAlphaFadeAndDecay(doc, impact, 0.05f, 0.45f);
            SourcePcf.RenderSprites(doc, impact, additive: true);

            var impactFlame = SourcePcf.CreateSystem(doc, $"{pfx}_impact_flame", wispMat, 24);
            SourcePcf.EmitInstant(doc, impactFlame, 6);
            SourcePcf.InitLifetime(doc, impactFlame, 0.24f, 0.44f);
            SourcePcf.InitRadius(doc, impactFlame, 8.5f, 14.5f);
            SourcePcf.InitColorRandom(doc, impactFlame, new(255, 255, 255), new(255, 165, 250));
            SourcePcf.InitPositionSphere(doc, impactFlame, 2.0f, 8f, 22f);
            SourcePcf.InitVelocityRandom(doc, impactFlame, [-12f, -12f, 35f], [12f, 12f, 95f]);
            SourcePcf.InitRotationRandom(doc, impactFlame, 45f);
            SourcePcf.OpMovementBasic(doc, impactFlame, gravityZ: 25f, drag: 0.12f);
            SourcePcf.OpRotationSpin(doc, impactFlame, 15f, 55f);
            SourcePcf.OpRadiusScale(doc, impactFlame, 0.55f, 1.15f);
            SourcePcf.OpColorFade(doc, impactFlame, new(255, 35, 210), 0.4f, 1f);
            SourcePcf.OpAlphaFadeAndDecay(doc, impactFlame, 0.06f, 0.45f);
            SourcePcf.RenderSprites(doc, impactFlame, additive: false);

            var impactStars = SourcePcf.CreateSystem(doc, $"{pfx}_impact_stars", starburstMat, 24);
            SourcePcf.EmitInstant(doc, impactStars, 6);
            SourcePcf.InitLifetime(doc, impactStars, 0.18f, 0.42f);
            SourcePcf.InitRadius(doc, impactStars, 3.2f, 6.5f);
            SourcePcf.InitColorRandom(doc, impactStars, new(255, 255, 255), new(255, 235, 190));
            SourcePcf.InitPositionSphere(doc, impactStars, 2.5f, 55f, 155f);
            SourcePcf.InitVelocityRandom(doc, impactStars, [-45f, -45f, 25f], [45f, 45f, 115f]);
            SourcePcf.InitRotationRandom(doc, impactStars, 360f);
            SourcePcf.OpMovementBasic(doc, impactStars, gravityZ: -250f, drag: 0.06f);
            SourcePcf.OpRotationSpin(doc, impactStars, 80f, 220f);
            SourcePcf.OpRadiusScale(doc, impactStars, 1.0f, 0.25f);
            SourcePcf.OpAlphaFadeAndDecay(doc, impactStars, 0.03f, 0.50f);
            SourcePcf.RenderSprites(doc, impactStars, additive: true);

            var impactCore = SourcePcf.CreateSystem(doc, $"{pfx}_impact_core", glowMat, 8);
            SourcePcf.EmitInstant(doc, impactCore, 1);
            SourcePcf.InitLifetime(doc, impactCore, 0.08f, 0.14f);
            SourcePcf.InitRadius(doc, impactCore, 5.5f, 8.0f);
            SourcePcf.InitColorRandom(doc, impactCore, new(255, 240, 255), new(255, 115, 215));
            SourcePcf.OpRadiusScale(doc, impactCore, 1.1f, 0.2f);
            SourcePcf.OpAlphaFadeAndDecay(doc, impactCore, 0.04f, 0.35f);
            SourcePcf.RenderSprites(doc, impactCore, additive: true);

            SourcePcf.AddChild(doc, impact, impactFlame);
            SourcePcf.AddChild(doc, impact, impactStars);
            SourcePcf.AddChild(doc, impact, impactCore);
        }
        else
        {
            impact = impactTpl is not null
                ? SourcePcf.CloneAndRetintSystem(impactTpl, doc, spec.ImpactTemplateSystem ?? "mwb_db_im_spark", impactName, pal, $"{pfx}_im")
                : null;
            if (impact is null)
            {
                impact = SourcePcf.CreateSystem(doc, impactName, starMat, 48);
                SourcePcf.EmitInstant(doc, impact, 14);
                SourcePcf.InitLifetime(doc, impact, 0.18f, 0.42f);
                SourcePcf.InitRadius(doc, impact, 1.4f, 3.2f);
                SourcePcf.InitColorRandom(doc, impact, pal.Primary, pal.Secondary);
                SourcePcf.InitPositionSphere(doc, impact, 3f, 45f, 155f);
                SourcePcf.InitVelocityRandom(doc, impact, [-35f, -35f, 20f], [35f, 35f, 110f]);
                SourcePcf.OpMovementBasic(doc, impact, gravityZ: -210f, drag: 0.08f);
                SourcePcf.OpRotationSpin(doc, impact, 40f, 180f);
                SourcePcf.OpRadiusScale(doc, impact, 1.1f, 0.15f);
                SourcePcf.OpAlphaFadeAndDecay(doc, impact, 0.03f, 0.45f);
                SourcePcf.RenderSprites(doc, impact, additive: true);
            }
        }

        // 5. Inspect Flash (synced to vfx_mtx_s1_inspect_anime_gun_flash — crisp small golden sparkles, NO giant pink bloom)
        var inspectFlashName = $"{pfx}_inspect_flash";
        SourcePcf.DmxElement inspectFlash;
        if (isKawaii)
        {
            inspectFlash = SourcePcf.CreateSystem(doc, inspectFlashName, starMat, 20, viewModelEffect: true);
            SourcePcf.EmitInstant(doc, inspectFlash, 7);
            SourcePcf.InitLifetime(doc, inspectFlash, 0.20f, 0.42f);
            SourcePcf.InitRadius(doc, inspectFlash, 1.1f, 2.6f);
            SourcePcf.InitColorRandom(doc, inspectFlash, new(255, 250, 215), new(255, 155, 45));
            SourcePcf.InitPositionSphere(doc, inspectFlash, 2.5f, 10f, 38f);
            SourcePcf.OpMovementBasic(doc, inspectFlash, gravityZ: 5f, drag: 0.10f);
            SourcePcf.OpRotationSpin(doc, inspectFlash, 25f, 95f);
            SourcePcf.OpRadiusScale(doc, inspectFlash, 0.45f, 1.15f);
            SourcePcf.OpAlphaFadeAndDecay(doc, inspectFlash, 0.08f, 0.45f);
            SourcePcf.RenderSprites(doc, inspectFlash, additive: true);
        }
        else
        {
            inspectFlash = SourcePcf.CreateSystem(doc, inspectFlashName, starMat, 40, viewModelEffect: true);
            SourcePcf.EmitInstant(doc, inspectFlash, 16);
            SourcePcf.InitLifetime(doc, inspectFlash, 0.28f, 0.55f);
            SourcePcf.InitRadius(doc, inspectFlash, 2.5f, 6.2f);
            SourcePcf.InitColorRandom(doc, inspectFlash, pal.Secondary, pal.Primary);
            SourcePcf.InitPositionSphere(doc, inspectFlash, 4f, 18f, 68f);
            SourcePcf.OpMovementBasic(doc, inspectFlash, gravityZ: 0f, drag: 0.08f);
            SourcePcf.OpRotationSpin(doc, inspectFlash, 30f, 120f);
            SourcePcf.OpRadiusScale(doc, inspectFlash, 0.4f, 1.35f);
            SourcePcf.OpColorFade(doc, inspectFlash, pal.Accent, 0.35f, 1f);
            SourcePcf.OpAlphaFadeAndDecay(doc, inspectFlash, 0.08f, 0.45f);
            SourcePcf.RenderSprites(doc, inspectFlash, additive: true);
            var inspectBloom = BuildSparkChild(doc, $"{pfx}_inspect_bloom", glowMat, 4, 0.2f, 0.38f, 8f, 14f, 0f, 8f, pal.Primary, pal.Secondary, viewModelEffect: true);
            SourcePcf.AddChild(doc, inspectFlash, inspectBloom);
        }

        // 6. Inspect Aura (synced to char_ready / char_set / char_go — sleek golden-white/coral stars + magenta wisps, NO hearts/notes)
        var inspectAuraName = $"{pfx}_inspect_aura";
        SourcePcf.DmxElement inspectAura;
        if (isKawaii)
        {
            inspectAura = SourcePcf.CreateSystem(doc, inspectAuraName, starMat, 24, viewModelEffect: true);
            SourcePcf.EmitInstant(doc, inspectAura, 7);
            SourcePcf.InitLifetime(doc, inspectAura, 0.35f, 0.72f);
            SourcePcf.InitRadius(doc, inspectAura, 1.0f, 2.3f);
            SourcePcf.InitColorRandom(doc, inspectAura, new(255, 248, 215), new(255, 85, 130));
            SourcePcf.InitPositionRing(doc, inspectAura, 3.8f, 1.5f);
            SourcePcf.InitVelocityRandom(doc, inspectAura, [-8f, -8f, 10f], [8f, 8f, 28f]);
            SourcePcf.OpMovementBasic(doc, inspectAura, gravityZ: 6f, drag: 0.12f);
            SourcePcf.OpRotationSpin(doc, inspectAura, 20f, 75f);
            SourcePcf.OpRadiusScale(doc, inspectAura, 0.4f, 1.1f);
            SourcePcf.OpAlphaFadeAndDecay(doc, inspectAura, 0.12f, 0.50f);
            SourcePcf.RenderSprites(doc, inspectAura, additive: true);

            var inspectWisps = SourcePcf.CreateSystem(doc, $"{pfx}_inspect_wisps", wispMat, 16, viewModelEffect: true);
            SourcePcf.EmitInstant(doc, inspectWisps, 5);
            SourcePcf.InitLifetime(doc, inspectWisps, 0.35f, 0.68f);
            SourcePcf.InitRadius(doc, inspectWisps, 1.4f, 2.8f);
            SourcePcf.InitColorRandom(doc, inspectWisps, new(255, 255, 255), new(255, 180, 250));
            SourcePcf.InitPositionRing(doc, inspectWisps, 3.2f, 1.2f);
            SourcePcf.InitVelocityRandom(doc, inspectWisps, [-10f, -10f, 12f], [10f, 10f, 30f]);
            SourcePcf.OpMovementBasic(doc, inspectWisps, gravityZ: 12f, drag: 0.12f);
            SourcePcf.OpRotationSpin(doc, inspectWisps, 25f, 85f);
            SourcePcf.OpRadiusScale(doc, inspectWisps, 0.45f, 1.05f);
            SourcePcf.OpAlphaFadeAndDecay(doc, inspectWisps, 0.12f, 0.48f);
            SourcePcf.RenderSprites(doc, inspectWisps, additive: false);
            SourcePcf.AddChild(doc, inspectAura, inspectWisps);
        }
        else
        {
            inspectAura = SourcePcf.CreateSystem(doc, inspectAuraName, starMat, 48, viewModelEffect: true);
            SourcePcf.EmitInstant(doc, inspectAura, 12);
            SourcePcf.InitLifetime(doc, inspectAura, 0.65f, 1.25f);
            SourcePcf.InitRadius(doc, inspectAura, 1.8f, 3.8f);
            SourcePcf.InitColorRandom(doc, inspectAura, pal.Primary, pal.Accent);
            SourcePcf.InitPositionRing(doc, inspectAura, 6f, 2.5f);
            SourcePcf.InitVelocityRandom(doc, inspectAura, [-10f, -10f, 12f], [10f, 10f, 32f]);
            SourcePcf.OpMovementBasic(doc, inspectAura, gravityZ: 0f, drag: 0.08f);
            SourcePcf.OpTwistAndPull(doc, inspectAura, twist: 90f, pull: 18f);
            SourcePcf.OpRotationSpin(doc, inspectAura, 15f, 65f);
            SourcePcf.OpRadiusScale(doc, inspectAura, 0.5f, 1.1f);
            SourcePcf.OpAlphaFadeAndDecay(doc, inspectAura, 0.14f, 0.55f);
            SourcePcf.RenderSprites(doc, inspectAura, additive: true);
        }

        // 7. Kill / Dismemberment Burst (Kawaii Endo Dismemberment + golden-white starburst shock & magenta wisps)
        var killName = $"{pfx}_kill";
        var kill = SourcePcf.CreateSystem(doc, killName, heartMat, 96);
        SourcePcf.EmitInstant(doc, kill, 28);
        SourcePcf.InitLifetime(doc, kill, 0.65f, 1.45f);
        SourcePcf.InitRadius(doc, kill, 3.5f, 7.5f);
        SourcePcf.InitColorRandom(doc, kill, pal.Primary, pal.Accent);
        SourcePcf.InitPositionSphere(doc, kill, 14f, 55f, 165f);
        SourcePcf.InitVelocityRandom(doc, kill, [-45f, -45f, 45f], [45f, 45f, 160f]);
        SourcePcf.OpMovementBasic(doc, kill, gravityZ: -85f, drag: 0.14f);
        SourcePcf.OpRotationSpin(doc, kill, 25f, 95f);
        SourcePcf.OpRadiusScale(doc, kill, 0.6f, 1.25f);
        SourcePcf.OpColorFade(doc, kill, pal.Secondary, 0.4f, 1f);
        SourcePcf.OpAlphaFadeAndDecay(doc, kill, 0.06f, 0.55f);
        SourcePcf.RenderSprites(doc, kill, additive: true);

        var killNotes = BuildSparkChild(doc, $"{pfx}_kill_notes", noteMat, 18, 0.75f, 1.55f, 4.0f, 7.2f, 45f, 145f, pal.Secondary, pal.Primary, gravityZ: 28f);
        var killStars = BuildSparkChild(doc, $"{pfx}_kill_stars", starMat, 36, 0.4f, 0.95f, 2.5f, 6.0f, 75f, 240f, new(255, 245, 205), new(255, 165, 65), gravityZ: -120f);
        var killWisps = BuildSparkChild(doc, $"{pfx}_kill_wisps", wispMat, 12, 0.45f, 0.9f, 5.0f, 9.5f, 30f, 110f, new(255, 255, 255), new(255, 55, 220), gravityZ: 35f);
        var killFlash = SourcePcf.CreateSystem(doc, $"{pfx}_kill_shock", starburstMat, 4);
        SourcePcf.EmitInstant(doc, killFlash, 2);
        SourcePcf.InitLifetime(doc, killFlash, 0.25f, 0.42f);
        SourcePcf.InitRadius(doc, killFlash, 14f, 24f);
        SourcePcf.InitColorRandom(doc, killFlash, new(255, 255, 255), new(255, 225, 150));
        SourcePcf.InitRotationRandom(doc, killFlash, 360f);
        SourcePcf.OpRadiusScale(doc, killFlash, 0.45f, 3.6f);
        SourcePcf.OpAlphaFadeAndDecay(doc, killFlash, 0.04f, 0.30f);
        SourcePcf.RenderSprites(doc, killFlash, additive: true);

        SourcePcf.AddChild(doc, kill, killNotes, 0.03f);
        SourcePcf.AddChild(doc, kill, killStars);
        SourcePcf.AddChild(doc, kill, killWisps);
        SourcePcf.AddChild(doc, kill, killFlash);

        File.WriteAllBytes(pcfPath, SourcePcf.Encode(doc, versionOverride: 2));
        return new GeneratedBlueprintVfx(relPcf, muzzleName, muzzleSupName, tracerName, impactName, inspectFlashName, inspectAuraName, killName, generatedSprites);
    }

    /// <summary>
    /// Converts extracted inspect hologram PNGs (<c>inspect_holo/</c>) into crisp uncompressed BGRA8888 VTFs + UnlitGeneric
    /// VMTs and resamples authentic inspect song/foley/voice WAV stems to 44.1 kHz PCM16 under <c>sound/</c>.
    /// </summary>
    public static GeneratedInspectHolo? GenerateInspectHoloAssets(
        string outputAddonRoot,
        string weaponName,
        string variantTag,
        string? blueprintDir,
        string? soundDir,
        List<string> notes)
    {
        if (string.IsNullOrWhiteSpace(blueprintDir)) return null;
        var holoDir = Path.Combine(blueprintDir, "inspect_holo");
        var readyPng = Path.Combine(holoDir, "holo_ready.png");
        var setPng = Path.Combine(holoDir, "holo_set.png");
        if (!File.Exists(readyPng) || !File.Exists(setPng)) return null;
        var screenPngs = Directory.Exists(holoDir)
            ? Directory.GetFiles(holoDir, "holo_screen_*.png").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray()
            : [];
        if (screenPngs.Length == 0) return null;

        var weaponId = MwBaseLua.Identifier(weaponName);
        var ns = MwBaseLua.Identifier($"{weaponId}_{variantTag}");
        var matRelDir = $"particles/{ns}";
        var matAbsDir = Path.Combine(outputAddonRoot, "materials", "particles", ns);
        Directory.CreateDirectory(matAbsDir);

        string WriteHoloMat(string srcPng, string baseName, int maxSize)
        {
            var rel = $"{matRelDir}/{baseName}";
            CodMaterialConverter.WriteReticleVtf(srcPng, Path.Combine(matAbsDir, baseName + ".vtf"), maxSize);
            File.WriteAllText(Path.Combine(matAbsDir, baseName + ".vmt"),
                $"\"UnlitGeneric\"\n{{\n\t\"$basetexture\" \"{rel}\"\n\t\"$translucent\" \"1\"\n\t\"$nocull\" \"1\"\n\t\"$vertexcolor\" \"1\"\n\t\"$vertexalpha\" \"1\"\n\t\"$nolod\" \"1\"\n}}\n");
            return rel;
        }

        string WriteProceduralHoloMat(string baseName, int width, int height, byte[] rgba, bool additive)
        {
            var rel = $"{matRelDir}/{baseName}";
            CodMaterialConverter.WriteRgbaVtf(Path.Combine(matAbsDir, baseName + ".vtf"), width, height, rgba, clamp: true, noMips: true);
            var addLine = additive ? "\t\"$additive\" \"1\"\n" : "";
            File.WriteAllText(Path.Combine(matAbsDir, baseName + ".vmt"),
                $"\"UnlitGeneric\"\n{{\n\t\"$basetexture\" \"{rel}\"\n\t\"$translucent\" \"1\"\n{addLine}\t\"$nocull\" \"1\"\n\t\"$vertexcolor\" \"1\"\n\t\"$vertexalpha\" \"1\"\n\t\"$nolod\" \"1\"\n}}\n");
            return rel;
        }

        var readyMat = WriteHoloMat(readyPng, "holo_ready", 512);
        var setMat = WriteHoloMat(setPng, "holo_set", 512);
        var goPng = Path.Combine(holoDir, "holo_go.png");
        string? goMat = File.Exists(goPng) ? WriteHoloMat(goPng, "holo_go", 512) : null;
        var screenMats = new List<string>(screenPngs.Length);
        foreach (var png in screenPngs)
            screenMats.Add(WriteHoloMat(png, Path.GetFileNameWithoutExtension(png).ToLowerInvariant(), 1024));

        var frameGlowMat = WriteProceduralHoloMat("holo_frame_glow", 512, 256, RenderHoloFrameGlow(512, 256), additive: false);
        var flareStarMat = WriteProceduralHoloMat("holo_flare_star", 256, 256, RenderHoloFlareStar(256), additive: true);
        var orbitArcMat = WriteProceduralHoloMat("holo_orbit_arc", 256, 256, RenderHoloOrbitArc(256), additive: true);
        var beamMat = WriteProceduralHoloMat("holo_beam", 64, 256, RenderHoloBeam(64, 256), additive: true);
        var goBannerMat = WriteProceduralHoloMat("holo_go_banner", 512, 256, RenderHoloGoBanner(512, 256), additive: false);
        var ribbonMat = WriteProceduralHoloMat("holo_ribbon", 64, 256, RenderHoloRibbon(64, 256), additive: true);
        var wispMat = WriteProceduralHoloMat("holo_wisp", 128, 128, RenderHoloWisp(128), additive: false);
        var finaleStarMat = WriteProceduralHoloMat("holo_finale_star", 256, 256, RenderHoloFinaleStar(256), additive: true);

        // Compile 4 custom GMod screenspace_general HLSL pixel shaders (.vcs v6) into shaders/fxc/
        var shaderAbsDir = Path.Combine(outputAddonRoot, "shaders", "fxc");
        Directory.CreateDirectory(shaderAbsDir);
        var compiledShaders = new List<string>();

        string CompileShader(string shaderName, string hlsl)
        {
            var vcs = SourceVcsCompiler.CompileToVcs(hlsl, profile: "ps_2_b", entryPoint: "main", sourceName: shaderName + ".hlsl");
            if (!SourceVcsCompiler.ValidateVcs(vcs, out var summary))
                throw new InvalidDataException($"Compiled VCS validation failed for {shaderName}: {summary}");
            File.WriteAllBytes(Path.Combine(shaderAbsDir, shaderName + ".vcs"), vcs);
            compiledShaders.Add($"shaders/fxc/{shaderName}.vcs");
            return shaderName;
        }

        string WriteShaderVmt(string baseName, string pixShader, string? baseTexture, bool additive, bool ignoreZ, bool depthTest, float c0y = 0f, float c1x = 0f)
        {
            var rel = $"{matRelDir}/{baseName}";
            var sb = new System.Text.StringBuilder();
            sb.Append("\"screenspace_general\"\n{\n");
            sb.Append($"\t\"$pixshader\" \"{pixShader}\"\n");
            if (baseTexture is not null)
                sb.Append($"\t\"$basetexture\" \"{baseTexture}\"\n");
            if (additive)
                sb.Append("\t\"$additive\" \"1\"\n");
            else
                sb.Append("\t\"$alpha_blend_color_overlay\" \"1\"\n");
            sb.Append("\t\"$vertextransform\" \"1\"\n");
            sb.Append("\t\"$cull\" \"0\"\n");
            sb.Append($"\t\"$ignorez\" \"{(ignoreZ ? "1" : "0")}\"\n");
            sb.Append($"\t\"$depthtest\" \"{(depthTest ? "1" : "0")}\"\n");
            sb.Append("\t\"$writedepth\" \"0\"\n");
            sb.Append("\t\"$c0_x\" \"0\"\n");
            sb.Append($"\t\"$c0_y\" \"{c0y.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}\"\n");
            sb.Append("\t\"$c0_z\" \"0\"\n");
            sb.Append("\t\"$c0_w\" \"0\"\n");
            sb.Append($"\t\"$c1_x\" \"{c1x.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}\"\n");
            sb.Append("}\n");
            File.WriteAllText(Path.Combine(matAbsDir, baseName + ".vmt"), sb.ToString());
            return rel;
        }

        var circleShader = CompileShader("mwb_bp_holo_circle_ps20b", HlslHoloCircle);
        var screenShader = CompileShader("mwb_bp_holo_screen_ps20b", HlslHoloScreen);
        var ribbonShader = CompileShader("mwb_bp_holo_ribbon_ps20b", HlslHoloRibbon);
        var impactShader = CompileShader("mwb_bp_impact_vfx_ps20b", HlslImpactVfx);

        var readyShaderMat = WriteShaderVmt("holo_ready_fx", circleShader, readyMat, additive: false, ignoreZ: true, depthTest: false, c1x: 0.68f);
        var setShaderMat = WriteShaderVmt("holo_set_fx", circleShader, setMat, additive: false, ignoreZ: true, depthTest: false, c1x: 0.68f);
        var goShaderMat = WriteShaderVmt("holo_go_fx", circleShader, goMat ?? setMat, additive: false, ignoreZ: true, depthTest: false, c1x: goMat is not null ? 0.80f : 0.68f);
        var screenShaderMats = new List<string>(screenMats.Count);
        foreach (var sm in screenMats)
            screenShaderMats.Add(WriteShaderVmt(Path.GetFileName(sm) + "_fx", screenShader, sm, additive: false, ignoreZ: true, depthTest: false));
        var ribbonShaderMat = WriteShaderVmt("holo_ribbon_fx", ribbonShader, null, additive: true, ignoreZ: true, depthTest: false);
        var impactRingShaderMat = WriteShaderVmt("holo_impact_ring_fx", impactShader, null, additive: false, ignoreZ: false, depthTest: true, c0y: 0f);
        var impactFlameShaderMat = WriteShaderVmt("holo_impact_flame_fx", impactShader, null, additive: false, ignoreZ: false, depthTest: true, c0y: 1f);

        // Optional authentic inspect song/foley/voice WAV stems (48 kHz -> 44.1 kHz PCM16).
        string? srcSoundDir = Path.Combine(blueprintDir, "inspect_sounds");
        if (!Directory.Exists(srcSoundDir))
        {
            var animeDir = string.IsNullOrWhiteSpace(soundDir) ? null
                : Path.Combine(soundDir, "jup", "wpn", "wpn_attachment", "b1012_anime");
            srcSoundDir = animeDir is not null && Directory.Exists(animeDir) ? animeDir : null;
        }

        var songs = new List<string>();
        var phase1 = new List<string>();
        var phase2 = new List<string>();
        var phase3 = new List<string>();

        if (srcSoundDir is not null)
        {
            var dstRelDir = $"weapons/mw3/{weaponId}/bp_{variantTag}";
            var dstAbsDir = Path.Combine(outputAddonRoot, "sound", "weapons", "mw3", weaponId, $"bp_{variantTag}");
            Directory.CreateDirectory(dstAbsDir);
            var wavs = Directory.GetFiles(srcSoundDir, "*.wav")
                .Where(p =>
                {
                    var fn = Path.GetFileName(p);
                    return fn.Contains("_anime_song_", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("_anime_inspect_", StringComparison.OrdinalIgnoreCase);
                })
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (var wav in wavs)
            {
                var stem = Path.GetFileNameWithoutExtension(wav);
                var cleanStem = SoundVariantSuffix().Replace(stem, "");
                var cleanFile = cleanStem + ".wav";
                var bytes = File.ReadAllBytes(wav);
                var resampled = CodSoundResolver.Resample(bytes) ?? bytes;
                File.WriteAllBytes(Path.Combine(dstAbsDir, cleanFile), resampled);
                var relPath = $"{dstRelDir}/{cleanFile}";
                if (cleanFile.Contains("song_", StringComparison.OrdinalIgnoreCase)) songs.Add(relPath);
                else if (cleanFile.EndsWith("_01.wav", StringComparison.OrdinalIgnoreCase)) phase1.Add(relPath);
                else if (cleanFile.EndsWith("_02.wav", StringComparison.OrdinalIgnoreCase)) phase2.Add(relPath);
                else if (cleanFile.EndsWith("_03.wav", StringComparison.OrdinalIgnoreCase)) phase3.Add(relPath);
            }
        }

        notes.Add($"blueprint holo {variantTag}: {(goMat is null ? 2 : 3) + screenMats.Count + 8} sprites, {compiledShaders.Count} vcs shaders, {songs.Count + phase1.Count + phase2.Count + phase3.Count} sounds (songs={songs.Count}, p1={phase1.Count}, p2={phase2.Count}, p3={phase3.Count})");
        return new GeneratedInspectHolo(ns, readyMat, setMat, goMat, screenMats, frameGlowMat, flareStarMat, orbitArcMat, beamMat, goBannerMat, ribbonMat, wispMat, finaleStarMat, compiledShaders, readyShaderMat, setShaderMat, goShaderMat, screenShaderMats, ribbonShaderMat, impactRingShaderMat, impactFlameShaderMat, songs, phase1, phase2, phase3);
    }

    private static byte[] RenderHoloFrameGlow(int width, int height)
    {
        var px = new byte[width * height * 4];
        float hx = (width - 1) * 0.5f, hy = (height - 1) * 0.5f;
        const float ix = 0.70f, iy = 0.64f;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                float u = MathF.Abs((x - hx) / hx);
                float v = MathF.Abs((y - hy) / hy);
                float dx = MathF.Max(u - ix, 0f);
                float dy = MathF.Max(v - iy, 0f);
                float outDist = MathF.Sqrt(dx * dx + dy * dy);
                float r, g, b, a;
                if (outDist > 0f)
                {
                    float edge = MathF.Exp(-MathF.Pow(outDist / 0.025f, 2f));
                    float outer = Math.Clamp(1f - outDist / 0.34f, 0f, 1f);
                    outer = MathF.Pow(outer, 1.55f);
                    float edgeMix = Math.Clamp(outDist / 0.14f, 0f, 1f);
                    float auraMix = Math.Clamp(outDist / 0.32f, 0f, 1f);
                    float ar = 218f + (255f - 218f) * auraMix;
                    float ag = 75f + (85f - 75f) * auraMix;
                    float ab = 255f + (205f - 255f) * auraMix;
                    r = 255f + (ar - 255f) * edgeMix;
                    g = 210f + (ag - 210f) * edgeMix;
                    b = 255f + (ab - 255f) * edgeMix;
                    a = Math.Clamp(edge * 0.96f + outer * 0.72f, 0f, 1f);
                    float edgeFade = Math.Clamp((0.99f - MathF.Max(u, v)) / 0.06f, 0f, 1f);
                    a *= edgeFade;
                }
                else
                {
                    float inDist = MathF.Min(ix - u, iy - v);
                    float inGlow = MathF.Exp(-MathF.Pow(inDist / 0.028f, 2f)) * 0.78f;
                    r = 255f; g = 210f; b = 255f;
                    a = Math.Clamp(inGlow, 0f, 1f);
                }
                var o = (y * width + x) * 4;
                px[o] = (byte)Math.Clamp((int)MathF.Round(r), 0, 255);
                px[o + 1] = (byte)Math.Clamp((int)MathF.Round(g), 0, 255);
                px[o + 2] = (byte)Math.Clamp((int)MathF.Round(b), 0, 255);
                px[o + 3] = (byte)Math.Clamp((int)MathF.Round(a * 255f), 0, 255);
            }
        return px;
    }

    private static byte[] RenderHoloFlareStar(int size)
    {
        var px = new byte[size * size * 4];
        float half = (size - 1) * 0.5f;
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                float nx = MathF.Abs((x - half) / half);
                float ny = MathF.Abs((y - half) / half);
                float r = MathF.Sqrt(nx * nx + ny * ny);
                float armX = MathF.Exp(-ny * 24f) * MathF.Pow(MathF.Max(0f, 1f - nx), 1.2f);
                float armY = MathF.Exp(-nx * 24f) * MathF.Pow(MathF.Max(0f, 1f - ny), 1.2f);
                float du = MathF.Abs(nx - ny) * 0.70710678f;
                float dv = (nx + ny) * 0.70710678f;
                float diag = MathF.Exp(-du * 22f) * MathF.Pow(MathF.Max(0f, 1f - dv * 2.1f), 1.6f) * 0.45f;
                float core = MathF.Exp(-r * r * 28f) + MathF.Exp(-r * r * 6.5f) * 0.32f;
                float a = Math.Clamp(MathF.Max(core, MathF.Max(armX, MathF.Max(armY, diag))), 0f, 1f);
                SetWhite(px, y * size + x, a);
            }
        return px;
    }

    private static byte[] RenderHoloOrbitArc(int size)
    {
        var px = new byte[size * size * 4];
        float half = (size - 1) * 0.5f;
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                float dx = (x - half) / half;
                float dy = (y - half) / half;
                float r = MathF.Sqrt(dx * dx + dy * dy);
                float ang = MathF.Atan2(dy, dx);
                float radial = MathF.Exp(-MathF.Pow((r - 0.87f) / 0.022f, 2f));
                float a = 0f;
                static float ArcWeight(float angle, float centerDeg, float halfSpanDeg)
                {
                    float diff = angle * (180f / MathF.PI) - centerDeg;
                    while (diff > 180f) diff -= 360f;
                    while (diff < -180f) diff += 360f;
                    float t = MathF.Abs(diff) / halfSpanDeg;
                    return t >= 1f ? 0f : MathF.Sin((1f - t) * MathF.PI * 0.5f);
                }
                float w1 = ArcWeight(ang, -165f, 32.5f);
                float w2 = ArcWeight(ang, 12f, 22.5f);
                float arc = MathF.Max(w1, w2);
                a = Math.Clamp(radial * arc, 0f, 1f);
                float core = MathF.Exp(-MathF.Pow((r - 0.87f) / 0.009f, 2f));
                var o = (y * size + x) * 4;
                px[o] = 255;
                px[o + 1] = (byte)Math.Clamp((int)MathF.Round(110f + (232f - 110f) * core), 0, 255);
                px[o + 2] = (byte)Math.Clamp((int)MathF.Round(230f + (255f - 230f) * core), 0, 255);
                px[o + 3] = (byte)Math.Clamp((int)MathF.Round(a * 255f), 0, 255);
            }
        return px;
    }

    private static byte[] RenderHoloBeam(int width, int height)
    {
        var px = new byte[width * height * 4];
        float hx = (width - 1) * 0.5f;
        float denomY = Math.Max(1f, height - 1f);
        for (var y = 0; y < height; y++)
        {
            float ny = Math.Clamp(y / denomY, 0f, 1f);
            float taperY = MathF.Pow(MathF.Sin(ny * MathF.PI), 0.35f);
            for (var x = 0; x < width; x++)
            {
                float nx = MathF.Abs((x - hx) / hx);
                float coreX = MathF.Exp(-nx * nx * 28f);
                float glowX = MathF.Pow(Math.Max(0f, 1f - nx), 1.8f);
                float a = Math.Clamp((coreX * 0.95f + glowX * 0.55f) * taperY, 0f, 1f);
                var o = (y * width + x) * 4;
                px[o] = 255;
                px[o + 1] = (byte)Math.Clamp((int)MathF.Round(75f + (235f - 75f) * coreX), 0, 255);
                px[o + 2] = (byte)Math.Clamp((int)MathF.Round(215f + (255f - 215f) * coreX), 0, 255);
                px[o + 3] = (byte)Math.Clamp((int)MathF.Round(a * 255f), 0, 255);
            }
        }
        return px;
    }

    [GeneratedRegex(@"\.(lnn|snn)\.\d+\.\d+\.all$", RegexOptions.IgnoreCase)]
    private static partial Regex SoundVariantSuffix();

    private static SourcePcf.DmxElement BuildSparkChild(
        SourcePcf.DmxDocument doc,
        string name,
        string material,
        int count,
        float lifeMin,
        float lifeMax,
        float radMin,
        float radMax,
        float speedMin,
        float speedMax,
        Rgba c1,
        Rgba c2,
        float gravityZ = 0f,
        bool viewModelEffect = false)
    {
        var sys = SourcePcf.CreateSystem(doc, name, material, Math.Max(8, count * 2), viewModelEffect);
        SourcePcf.EmitInstant(doc, sys, count);
        SourcePcf.InitLifetime(doc, sys, lifeMin, lifeMax);
        SourcePcf.InitRadius(doc, sys, radMin, radMax);
        SourcePcf.InitColorRandom(doc, sys, c1, c2);
        SourcePcf.InitPositionSphere(doc, sys, 3f, speedMin, speedMax);
        SourcePcf.InitRotationRandom(doc, sys);
        SourcePcf.OpMovementBasic(doc, sys, gravityZ, drag: 0.08f);
        SourcePcf.OpRotationSpin(doc, sys, 35f, 130f);
        SourcePcf.OpRadiusScale(doc, sys, 1.0f, 0.2f);
        SourcePcf.OpAlphaFadeAndDecay(doc, sys, 0.05f, 0.45f);
        SourcePcf.RenderSprites(doc, sys, additive: true);
        return sys;
    }

    // --- Procedural 256x256 Additive RGBA Sprites (white-on-transparent so vertexcolor tints cleanly) ---

    private static byte[] RenderGlowSprite()
    {
        var px = new byte[SpriteSize * SpriteSize * 4];
        const float Half = (SpriteSize - 1) * 0.5f;
        for (var y = 0; y < SpriteSize; y++)
            for (var x = 0; x < SpriteSize; x++)
            {
                float nx = (x - Half) / Half, ny = (y - Half) / Half;
                var r = MathF.Sqrt(nx * nx + ny * ny);
                var core = MathF.Exp(-r * r * 9f);
                var halo = Math.Clamp(1f - r, 0f, 1f);
                var a = Math.Clamp(core * 0.85f + halo * halo * 0.45f, 0f, 1f);
                SetWhite(px, y * SpriteSize + x, a);
            }
        return px;
    }

    private static byte[] RenderStarSprite()
    {
        var px = new byte[SpriteSize * SpriteSize * 4];
        const float Half = (SpriteSize - 1) * 0.5f;
        for (var y = 0; y < SpriteSize; y++)
            for (var x = 0; x < SpriteSize; x++)
            {
                float nx = MathF.Abs((x - Half) / Half), ny = MathF.Abs((y - Half) / Half);
                var r = MathF.Sqrt(nx * nx + ny * ny);
                // Razor-crisp 4-point anime diamond star + tight center flare
                var armX = MathF.Exp(-ny * 26f) * MathF.Pow(MathF.Max(0f, 1f - nx * 1.04f), 1.35f);
                var armY = MathF.Exp(-nx * 26f) * MathF.Pow(MathF.Max(0f, 1f - ny * 1.04f), 1.35f);
                var core = MathF.Exp(-r * r * 24f) + MathF.Exp(-r * r * 8f) * 0.25f;
                var a = Math.Clamp(MathF.Max(core, MathF.Max(armX, armY)), 0f, 1f);
                SetWhite(px, y * SpriteSize + x, a);
            }
        return px;
    }

    private static byte[] RenderStarburstSprite()
    {
        // Two-tone cel-shaded anime starburst matching MW3 Sweet Siren 4:27 muzzle flash (razor-sharp pointed spikes, zero seam)
        var px = new byte[SpriteSize * SpriteSize * 4];
        const float Half = (SpriteSize - 1) * 0.5f;
        for (var y = 0; y < SpriteSize; y++)
            for (var x = 0; x < SpriteSize; x++)
            {
                float dx = (x - Half) / Half;
                float dy = (y - Half) / Half;
                float r = MathF.Sqrt(dx * dx + dy * dy);
                float nx = MathF.Abs(dx);
                float ny = MathF.Abs(dy);

                // Primary sharp concave 4-point starburst (needle-sharp tips along axes)
                float mainStar = MathF.Pow(nx + 0.0001f, 0.44f) + MathF.Pow(ny + 0.0001f, 0.44f);
                // Secondary rotated 45° smaller sharp spikes
                float rx = MathF.Abs((dx - dy) * 0.70710678f);
                float ry = MathF.Abs((dx + dy) * 0.70710678f);
                float diagStar = (MathF.Pow(rx + 0.0001f, 0.48f) + MathF.Pow(ry + 0.0001f, 0.48f)) * 1.48f;
                float starD = MathF.Min(mainStar, diagStar);

                float outerMask = Math.Clamp((0.92f - starD) * 16f, 0f, 1f);
                // Overlap rimGlow slightly inside 0.92 so there is zero dark discontinuity seam
                float rimGlow = MathF.Exp(-MathF.Pow(MathF.Max(0f, starD - 0.80f) / 0.16f, 2f)) * 0.72f;
                float innerCore = Math.Clamp((0.66f - starD) * 12f, 0f, 1f);
                float hotCenter = MathF.Exp(-r * r * 14f);

                float alpha = Math.Clamp(MathF.Max(outerMask, rimGlow), 0f, 1f);
                alpha *= Math.Clamp((0.99f - MathF.Max(nx, ny)) * 18f, 0f, 1f);
                float coreMix = Math.Clamp(MathF.Max(innerCore, hotCenter), 0f, 1f);

                // Outer golden-orange (#FF7A1E) smoothly transitioning into blazing white core (#FFFFFF)
                float rr = 255f;
                float gg = 132f + (255f - 132f) * MathF.Pow(coreMix, 0.75f);
                float bb = 34f + (255f - 34f) * MathF.Pow(coreMix, 1.05f);
                var o = (y * SpriteSize + x) * 4;
                px[o] = (byte)Math.Clamp((int)MathF.Round(rr), 0, 255);
                px[o + 1] = (byte)Math.Clamp((int)MathF.Round(gg), 0, 255);
                px[o + 2] = (byte)Math.Clamp((int)MathF.Round(bb), 0, 255);
                px[o + 3] = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
            }
        return px;
    }

    private static byte[] RenderWispSprite() => RenderWispPixels(SpriteSize, additiveGlow: true);

    private static byte[] RenderHoloWisp(int size) => RenderWispPixels(size, additiveGlow: false);

    private static byte[] RenderWispPixels(int size, bool additiveGlow)
    {
        // Stylized curved S-wave cel-shaded hot-magenta anime flame/energy wisp matching 4:27 impact & 4:38 GO!
        var px = new byte[size * size * 4];
        float half = (size - 1) * 0.5f;
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                float u = (x - half) / half;
                float v = (y - half) / half;

                float minD = 99f;
                float bestT = 0f;
                // Primary sweeping crescent flame curling gracefully from bottom-right up and left
                const int Samples = 48;
                for (var i = 0; i <= Samples; i++)
                {
                    float t = i / (float)Samples;
                    float sx = 0.42f * (1f - t) * (1f - t) + 0.52f * (1f - t) * t - 0.36f * t * t;
                    float sy = 0.68f - 1.40f * t + 0.14f * MathF.Sin(t * MathF.PI * 2f);
                    float width = 0.19f * MathF.Pow(MathF.Sin(t * MathF.PI), 0.78f) * (1.15f - 0.45f * t);
                    float d = MathF.Sqrt((u - sx) * (u - sx) + (v - sy) * (v - sy)) - width;
                    if (d < minD) { minD = d; bestT = t; }
                }
                // Secondary sweeping detached inner flame curl tucked along lower-left
                for (var i = 0; i <= 28; i++)
                {
                    float t = i / 28f;
                    float sx = -0.08f * (1f - t) - 0.55f * t + 0.24f * MathF.Sin(t * MathF.PI);
                    float sy = 0.48f - 0.78f * t;
                    float width = 0.10f * MathF.Sin(t * MathF.PI);
                    float d = MathF.Sqrt((u - sx) * (u - sx) + (v - sy) * (v - sy)) - width;
                    if (d < minD) { minD = d; bestT = 0.25f + 0.65f * t; }
                }

                float fill = Math.Clamp((0.02f - minD) * 44f, 0f, 1f);
                float glow = MathF.Exp(-MathF.Pow(MathF.Max(0f, minD + 0.01f) / (additiveGlow ? 0.11f : 0.065f), 2f)) * (additiveGlow ? 0.62f : 0.36f);
                float innerStreak = Math.Clamp((-0.052f - minD) * 28f, 0f, 1f) * MathF.Pow(MathF.Sin(bestT * MathF.PI), 0.6f);

                float alpha = Math.Clamp(MathF.Max(fill, glow), 0f, 1f);
                float rr = 255f;
                float gg = 46f + 190f * MathF.Max(innerStreak, fill < 0.2f ? 0.08f : 0f);
                float bb = 224f + 31f * innerStreak;
                if (!additiveGlow && fill < 0.8f && fill > 0.15f)
                {
                    rr = 228f; gg = 26f; bb = 212f;
                }

                var o = (y * size + x) * 4;
                px[o] = (byte)Math.Clamp((int)MathF.Round(rr), 0, 255);
                px[o + 1] = (byte)Math.Clamp((int)MathF.Round(gg), 0, 255);
                px[o + 2] = (byte)Math.Clamp((int)MathF.Round(bb), 0, 255);
                px[o + 3] = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
            }
        return px;
    }

    private static byte[] RenderSwirlSprite()
    {
        // Crisp concentric broken anime vortex/swirl ring matching MW3 4:27 bullet impact surface ring
        var px = new byte[SpriteSize * SpriteSize * 4];
        const float Half = (SpriteSize - 1) * 0.5f;
        for (var y = 0; y < SpriteSize; y++)
            for (var x = 0; x < SpriteSize; x++)
            {
                float dx = (x - Half) / Half;
                float dy = (y - Half) / Half;
                float r = MathF.Sqrt(dx * dx + dy * dy);
                float ang = MathF.Atan2(dy, dx);

                float ring = 0f;
                float core = 0f;
                for (var arm = 0; arm < 2; arm++)
                {
                    float baseAng = arm * MathF.PI;
                    // Spiral arc radius sweeps smoothly from 0.34 -> 0.86 over ~230 degrees
                    for (var wrap = -1; wrap <= 1; wrap++)
                    {
                        float dAng = ang - baseAng + wrap * (MathF.PI * 2f);
                        if (dAng < 0f || dAng > 3.9f) continue;
                        float t = dAng / 3.9f;
                        float targetR = 0.32f + 0.54f * MathF.Pow(t, 0.82f);
                        float width = 0.018f + 0.055f * MathF.Sin(t * MathF.PI);
                        float dr = MathF.Abs(r - targetR);
                        float w = Math.Clamp((width - dr) / (width * 0.45f), 0f, 1f);
                        float glow = MathF.Exp(-MathF.Pow(dr / (width * 1.45f), 2f)) * 0.55f * MathF.Sin(t * MathF.PI);
                        ring = MathF.Max(ring, MathF.Max(w, glow));
                        core = MathF.Max(core, MathF.Exp(-MathF.Pow(dr / MathF.Max(0.008f, width * 0.45f), 2f)) * MathF.Sin(t * MathF.PI));
                    }
                }
                // Crisp subtle inner impact ring
                float innerDr = MathF.Abs(r - 0.24f);
                float innerRing = MathF.Exp(-MathF.Pow(innerDr / 0.025f, 2f)) * 0.85f;
                float alpha = Math.Clamp(MathF.Max(ring, innerRing), 0f, 1f);
                float hot = Math.Clamp(MathF.Max(core, innerRing * 0.85f), 0f, 1f);

                var o = (y * SpriteSize + x) * 4;
                px[o] = 255;
                px[o + 1] = (byte)Math.Clamp((int)MathF.Round(72f + (255f - 72f) * hot), 0, 255);
                px[o + 2] = (byte)Math.Clamp((int)MathF.Round(204f + (255f - 204f) * hot), 0, 255);
                px[o + 3] = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
            }
        return px;
    }

    private static byte[] RenderHoloRibbon(int width, int height)
    {
        // Blazing white-gold core fading to luminous orange-amber (#FF8820) for 4:35 / 4:36 curling ribbons
        var px = new byte[width * height * 4];
        float hx = (width - 1) * 0.5f;
        float denomY = Math.Max(1f, height - 1f);
        for (var y = 0; y < height; y++)
        {
            float ny = Math.Clamp(y / denomY, 0f, 1f);
            float taperY = MathF.Pow(MathF.Sin(ny * MathF.PI), 0.30f);
            for (var x = 0; x < width; x++)
            {
                float nx = MathF.Abs((x - hx) / hx);
                float coreX = MathF.Exp(-nx * nx * 16f);
                float midX = MathF.Exp(-nx * nx * 5.2f);
                float glowX = MathF.Pow(MathF.Max(0f, 1f - nx), 1.6f);
                float a = Math.Clamp((coreX * 0.98f + glowX * 0.58f) * taperY, 0f, 1f);
                float r = 255f;
                float g = 132f + (252f - 132f) * midX;
                float b = 28f + (235f - 28f) * MathF.Pow(coreX, 0.8f);
                var o = (y * width + x) * 4;
                px[o] = (byte)Math.Clamp((int)MathF.Round(r), 0, 255);
                px[o + 1] = (byte)Math.Clamp((int)MathF.Round(g), 0, 255);
                px[o + 2] = (byte)Math.Clamp((int)MathF.Round(b), 0, 255);
                px[o + 3] = (byte)Math.Clamp((int)MathF.Round(a * 255f), 0, 255);
            }
        }
        return px;
    }

    private static byte[] RenderHoloFinaleStar(int size)
    {
        // Massive concave warm-gold/white 4-point starburst matching MW3 4:44 finale
        var px = new byte[size * size * 4];
        float half = (size - 1) * 0.5f;
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                float nx = MathF.Abs((x - half) / half);
                float ny = MathF.Abs((y - half) / half);
                float r = MathF.Sqrt(nx * nx + ny * ny);
                // Smooth concave astroid-like 4-point star: x^0.55 + y^0.55 <= s
                float dStar = MathF.Pow(nx + 0.0001f, 0.54f) + MathF.Pow(ny + 0.0001f, 0.54f);
                float body = Math.Clamp((0.92f - dStar) * 16f, 0f, 1f);
                float rim = MathF.Exp(-MathF.Pow(MathF.Max(0f, dStar - 0.84f) / 0.16f, 2f)) * 0.72f;
                float innerWhite = Math.Clamp((0.72f - dStar) * 9f, 0f, 1f);
                float centerGlow = MathF.Exp(-r * r * 12f);

                float alpha = Math.Clamp(MathF.Max(body, rim), 0f, 1f);
                alpha *= Math.Clamp((0.99f - MathF.Max(nx, ny)) * 18f, 0f, 1f);
                float whiteMix = Math.Clamp(MathF.Max(innerWhite, centerGlow), 0f, 1f);

                float rr = 255f;
                float gg = 152f + (255f - 152f) * MathF.Pow(whiteMix, 0.72f);
                float bb = 58f + (255f - 58f) * MathF.Pow(whiteMix, 1.05f);
                var o = (y * size + x) * 4;
                px[o] = (byte)Math.Clamp((int)MathF.Round(rr), 0, 255);
                px[o + 1] = (byte)Math.Clamp((int)MathF.Round(gg), 0, 255);
                px[o + 2] = (byte)Math.Clamp((int)MathF.Round(bb), 0, 255);
                px[o + 3] = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
            }
        return px;
    }

    private static byte[] RenderHoloGoBanner(int width, int height)
    {
        // Analytic SDF arched "G O !" lettering matching MW3 4:38 (periwinkle fill #B8C8FF, thick purple-magenta outline #B838E8)
        static float SdSegment(float px0, float py0, float ax, float ay, float bx, float by)
        {
            float abx = bx - ax, aby = by - ay;
            float denom = abx * abx + aby * aby;
            float t = denom > 1e-6f ? Math.Clamp(((px0 - ax) * abx + (py0 - ay) * aby) / denom, 0f, 1f) : 0f;
            float dx = px0 - (ax + abx * t), dy = py0 - (ay + aby * t);
            return MathF.Sqrt(dx * dx + dy * dy);
        }

        static float SdBox(float px0, float py0, float bx, float by)
        {
            float dx = MathF.Abs(px0) - bx;
            float dy = MathF.Abs(py0) - by;
            float outD = MathF.Sqrt(MathF.Max(dx, 0f) * MathF.Max(dx, 0f) + MathF.Max(dy, 0f) * MathF.Max(dy, 0f));
            return outD + MathF.Min(MathF.Max(dx, dy), 0f);
        }

        // Bold rounded ring/arc centered at (0,0), outer radius R, stroke thickness 2*stroke
        static float SdRingArc(float px0, float py0, float radius, float stroke, float startDeg, float endDeg)
        {
            float ang = MathF.Atan2(py0, px0) * (180f / MathF.PI); // [-180, 180], +Y down
            float mid = (startDeg + endDeg) * 0.5f;
            float halfSpan = (endDeg - startDeg) * 0.5f;
            float diff = ang - mid;
            while (diff > 180f) diff -= 360f;
            while (diff < -180f) diff += 360f;
            if (MathF.Abs(diff) <= halfSpan)
            {
                float r = MathF.Sqrt(px0 * px0 + py0 * py0);
                return MathF.Abs(r - radius) - stroke;
            }
            float a1 = startDeg * (MathF.PI / 180f);
            float a2 = endDeg * (MathF.PI / 180f);
            float d1 = MathF.Sqrt((px0 - MathF.Cos(a1) * radius) * (px0 - MathF.Cos(a1) * radius) + (py0 - MathF.Sin(a1) * radius) * (py0 - MathF.Sin(a1) * radius)) - stroke;
            float d2 = MathF.Sqrt((px0 - MathF.Cos(a2) * radius) * (px0 - MathF.Cos(a2) * radius) + (py0 - MathF.Sin(a2) * radius) * (py0 - MathF.Sin(a2) * radius)) - stroke;
            return MathF.Min(d1, d2);
        }

        static (float X, float Y) Rotate(float x, float y, float deg)
        {
            float rad = deg * (MathF.PI / 180f);
            float c = MathF.Cos(rad), s = MathF.Sin(rad);
            return (x * c + y * s, -x * s + y * c);
        }

        static float SdLetterG(float lx, float ly)
        {
            // Wide bold rounded 'G' with clean crisp open counter matching MW3 4:38
            float ex = lx / 1.05f;
            float dArc = SdRingArc(ex, ly, 49f, 12.5f, 4f, 326f);
            float dBar = SdBox(lx - 28f, ly - 5f, 24f, 9.5f) - 2f;
            float dStem = SdBox(lx - 46f, ly - 19f, 9.5f, 17f) - 2f;
            return MathF.Min(dArc, MathF.Min(dBar, dStem));
        }

        static float SdLetterO(float lx, float ly)
        {
            // Slightly wide bold donut 'O' with wide clean center hole
            float ex = lx / 1.06f;
            float r = MathF.Sqrt(ex * ex + ly * ly);
            return MathF.Abs(r - 49f) - 13f;
        }

        static float SdExclam(float lx, float ly)
        {
            // Bold tapered '!' bar + big round dot below
            float dBar = SdSegment(lx, ly, 0f, -54f, 0f, 12f) - (11f + 5.5f * Math.Clamp((-ly + 12f) / 66f, 0f, 1f));
            float dDot = MathF.Sqrt(lx * lx + (ly - 49f) * (ly - 49f)) - 13.5f;
            return MathF.Min(dBar, dDot);
        }

        var px = new byte[width * height * 4];
        float cx = (width - 1) * 0.5f;
        float cy = (height - 1) * 0.52f;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                float px0 = x - cx;
                float py0 = y - cy;

                var (gx, gy) = Rotate(px0 + 162f, py0 - 20f, -14f);
                var (ox, oy) = Rotate(px0 - 2f, py0 + 10f, 0f);
                var (ex, ey) = Rotate(px0 - 148f, py0 - 18f, 14f);

                float d = MathF.Min(SdLetterG(gx, gy), MathF.Min(SdLetterO(ox, oy), SdExclam(ex, ey)));

                // Outer lavender halo -> thick vibrant purple-magenta outline (#B838E8) -> crisp white inner rim -> pastel periwinkle fill (#B8C8FF)
                float fill = Math.Clamp((0f - d) * 0.55f + 0.5f, 0f, 1f);
                float whiteRim = Math.Clamp((3.5f - MathF.Abs(d - 1.5f)) * 0.5f, 0f, 1f);
                float outline = Math.Clamp((13.5f - d) * 0.55f + 0.5f, 0f, 1f);
                float halo = d > 13.5f ? MathF.Exp(-MathF.Pow((d - 13.5f) / 14f, 2f)) * 0.55f : 0f;

                float alpha = Math.Clamp(MathF.Max(outline, halo), 0f, 1f);

                // Base outline #B838E8
                float r = 184f, g = 56f, b = 232f;
                // Halo softer pink-lavender
                if (outline < 0.05f)
                {
                    r = 228f; g = 115f; b = 255f;
                }
                // Inner crisp lavender-white edge highlight
                r = r + (252f - r) * whiteRim * 0.85f;
                g = g + (238f - g) * whiteRim * 0.85f;
                b = b + (255f - b) * whiteRim * 0.85f;
                // Soft pastel periwinkle gradient fill (#B8C8FF top -> #C8D4FF bottom)
                float grad = Math.Clamp((py0 + 70f) / 140f, 0f, 1f);
                float fr = 178f + 22f * grad;
                float fg = 198f + 16f * grad;
                float fb = 255f;
                r = r + (fr - r) * fill;
                g = g + (fg - g) * fill;
                b = b + (fb - b) * fill;

                var o = (y * width + x) * 4;
                px[o] = (byte)Math.Clamp((int)MathF.Round(r), 0, 255);
                px[o + 1] = (byte)Math.Clamp((int)MathF.Round(g), 0, 255);
                px[o + 2] = (byte)Math.Clamp((int)MathF.Round(b), 0, 255);
                px[o + 3] = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
            }
        return px;
    }

    private static byte[] RenderHeartSprite()
    {
        var px = new byte[SpriteSize * SpriteSize * 4];
        const float Half = (SpriteSize - 1) * 0.5f;
        for (var y = 0; y < SpriteSize; y++)
            for (var x = 0; x < SpriteSize; x++)
            {
                float u = (x - Half) / (Half * 0.72f);
                float v = -(y - Half) / (Half * 0.72f) + 0.14f;
                // Classic implicit heart curve: (u^2 + v^2 - 1)^3 - u^2 v^3 <= 0
                float u2 = u * u, v2 = v * v;
                float t = u2 + v2 - 1f;
                float f = t * t * t - u2 * v2 * v;
                float fill = Math.Clamp(1f - f * 3.8f, 0f, 1f);
                float glow = f > 0f ? MathF.Exp(-f * 4.5f) * 0.45f : 0f;
                SetWhite(px, y * SpriteSize + x, Math.Clamp(MathF.Max(fill, glow), 0f, 1f));
            }
        return px;
    }

    private static byte[] RenderMusicNoteSprite()
    {
        var px = new byte[SpriteSize * SpriteSize * 4];
        const float Half = (SpriteSize - 1) * 0.5f;
        static float SegDist(float px0, float py0, float ax, float ay, float bx, float by)
        {
            float abx = bx - ax, aby = by - ay;
            float t = Math.Clamp(((px0 - ax) * abx + (py0 - ay) * aby) / (abx * abx + aby * aby), 0f, 1f);
            float dx = px0 - (ax + abx * t), dy = py0 - (ay + aby * t);
            return MathF.Sqrt(dx * dx + dy * dy);
        }

        for (var y = 0; y < SpriteSize; y++)
            for (var x = 0; x < SpriteSize; x++)
            {
                float u = (x - Half) / Half, v = (y - Half) / Half;
                // Tilted oval note head
                float hu = (u + 0.18f) * 0.85f + (v - 0.36f) * 0.42f;
                float hv = -(u + 0.18f) * 0.42f + (v - 0.36f) * 0.85f;
                float head = MathF.Sqrt(hu * hu / (0.24f * 0.24f) + hv * hv / (0.17f * 0.17f)) - 1f;
                float dHead = head * 0.18f;
                // Vertical stem
                float dStem = SegDist(u, v, 0.01f, 0.34f, 0.01f, -0.58f) - 0.055f;
                // Curved flag
                float dFlag1 = SegDist(u, v, 0.01f, -0.58f, 0.36f, -0.34f) - 0.055f;
                float dFlag2 = SegDist(u, v, 0.36f, -0.34f, 0.32f, -0.04f) - 0.042f;
                float d = MathF.Min(MathF.Min(dHead, dStem), MathF.Min(dFlag1, dFlag2));
                float body = Math.Clamp(1f - MathF.Max(d, 0f) * 28f, 0f, 1f);
                float halo = d > 0f ? MathF.Exp(-d * 11f) * 0.45f : 0f;
                SetWhite(px, y * SpriteSize + x, Math.Clamp(MathF.Max(body, halo), 0f, 1f));
            }
        return px;
    }

    private static void SetWhite(byte[] px, int idx, float alpha)
    {
        var a = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
        var o = idx * 4;
        px[o] = 255;
        px[o + 1] = 255;
        px[o + 2] = 255;
        px[o + 3] = a;
    }

    // --- Custom Garry's Mod screenspace_general HLSL Pixel Shaders (ps_2_b -> VCS v6) ---
    // Note: screenspace_general unconditionally enforces AlphaFunc(GREATER, 0.0) and hardware sRGB read/write.
    // Procedural colors are authored in linear space and glowing pixels keep alpha >= 0.004.

    private const string HlslHoloCircle = """
        sampler BASETEXTURE : register(s0);
        float4 C0 : register(c0); // (time, alpha, flipFlash, modeFlags: <0 mirrorX, abs>1.5 gold GO!)
        float4 C1 : register(c1); // (discScale, 0, 0, 0)

        struct PS_INPUT {
            float2 uv : TEXCOORD0;
        };

        float4 main(PS_INPUT i) : COLOR {
            float t = C0.x;
            float alpha = saturate(C0.y);
            float flipFlash = saturate(C0.z);
            float mode = C0.w;
            float isGo = step(1.5, abs(mode));
            float discFrac = max(C1.x, 0.05) < 0.06 ? 0.68 : C1.x;

            float2 d = i.uv - 0.5;
            float r = length(d);
            float ang = atan2(d.y, d.x);

            // Perfectly round radial HDR halo fading cleanly to 0 before r=0.485 (ZERO square box)
            float edgeFade = saturate((0.485 - r) / 0.075);
            float3 glowCol = lerp(float3(0.82, 0.09, 1.0), float3(1.0, 0.48, 0.14), isGo);
            float outerGlow = exp(-pow(max(r - 0.25, 0.0) / 0.125, 2.0)) * 0.62 * edgeFade;
            float ringRim = exp(-pow((r - 0.295) / 0.018, 2.0)) * 0.72;
            float3 bgRgb = glowCol * (outerGlow + ringRim);
            float bgA = (outerGlow + ringRim) > 0.003 ? 0.004 : 0.0;

            // Sample portrait scaled cleanly into center with optional horizontal mirror for left GO!
            float2 suv = d / discFrac + 0.5;
            suv.x = (mode < 0.0) ? (1.0 - suv.x) : suv.x;
            float inBounds = step(0.0, suv.x) * step(suv.x, 1.0) * step(0.0, suv.y) * step(suv.y, 1.0);
            float4 tex = tex2D(BASETEXTURE, saturate(suv)) * inBounds;

            // Subtle holographic sheen sweep inside portrait
            float sheen = exp(-pow(((suv.x + suv.y * 0.45) - frac(t * 0.55) * 1.9 + 0.35) / 0.14, 2.0)) * 0.16;
            float3 pRgb = tex.rgb + float3(0.95, 0.72, 1.0) * sheen * tex.a;

            // Premultiplied over composition (portrait over round halo)
            float3 rgb = pRgb * tex.a + bgRgb * (1.0 - tex.a);
            float outA = max(tex.a, bgA);

            // Dual animated rotating orbital speed-arcs outside the ring (r ~ 0.365)
            float arcAngle = ang + t * 1.45;
            float a1 = abs(atan2(sin(arcAngle), cos(arcAngle)));
            float a2 = abs(atan2(sin(arcAngle + 3.14159265), cos(arcAngle + 3.14159265)));
            float arcMask1 = saturate((0.88 - a1) / 0.22);
            float arcMask2 = saturate((0.62 - a2) / 0.22);
            float arcArc = max(arcMask1, arcMask2);
            float arcRadial = exp(-pow((r - 0.365) / 0.011, 2.0));
            float arcCore = exp(-pow((r - 0.365) / 0.004, 2.0));
            float3 arcTint = lerp(float3(1.1, 0.32, 1.0), float3(1.4, 0.72, 0.22), isGo);
            float3 arcRgb = (arcTint * arcRadial + float3(1.6, 1.5, 1.7) * arcCore) * arcArc * 0.92;

            // Flip / GO! radial burst flash
            float flash = flipFlash * exp(-r * r * 18.0) * 1.65;
            float3 flashRgb = float3(1.5, 1.15, 0.95) * flash;

            rgb = (rgb + arcRgb + flashRgb) * alpha;
            float lum = max(rgb.r, max(rgb.g, rgb.b));
            outA = max(outA * alpha, (lum > 0.002 && alpha > 0.002) ? 0.004 * alpha : 0.0);
            if (lum <= 0.002) outA = 0.0;
            return float4(rgb, outA);
        }
        """;

    private const string HlslHoloScreen = """
        sampler BASETEXTURE : register(s0);
        float4 C0 : register(c0); // (time, glitchAmt, collapseFlash, alpha)

        struct PS_INPUT {
            float2 uv : TEXCOORD0;
        };

        float4 main(PS_INPUT i) : COLOR {
            float t = C0.x;
            float glitchAmt = saturate(C0.y);
            float collapseFlash = saturate(C0.z);
            float alpha = saturate(C0.w);

            float2 halfExt = float2(0.34, 0.32);
            float2 d = abs(i.uv - 0.5);
            float2 q = max(d - halfExt, 0.0);
            float outDist = length(q);
            float maxEdge = max(d.x, d.y);
            float edgeFade = saturate((0.49 - maxEdge) / 0.06);

            // Smooth wide rectangular SDF violet-magenta bloom (ZERO seam)
            float innerGlow = exp(-pow(outDist / 0.085, 2.0)) * 0.62;
            float outerRim = exp(-pow(outDist / 0.018, 2.0)) * 0.95;
            float3 glowRgb = (float3(0.68, 0.08, 1.0) * innerGlow + float3(1.25, 0.42, 1.15) * outerRim) * edgeFade;

            // Inner screen coordinates strictly mapped to [0..1]
            float2 suv = (i.uv - (0.5 - halfExt)) / (halfExt * 2.0);
            float inScreen = step(0.0, suv.x) * step(suv.x, 1.0) * step(0.0, suv.y) * step(suv.y, 1.0);

            // GPU 22-band horizontal glitch with chromatic R/C split strictly clamped inside screen border
            float band = floor(saturate(suv.y) * 22.0);
            float seed = floor(t * 24.0);
            float shift = sin(seed * 12.9898 + band * 78.233) * 0.055 * glitchAmt;
            float chroma = (0.014 + abs(shift) * 0.5) * glitchAmt;

            float2 uvC = float2(saturate(suv.x + shift), saturate(suv.y));
            float2 uvR = float2(saturate(suv.x + shift - chroma), saturate(suv.y));
            float2 uvB = float2(saturate(suv.x + shift + chroma), saturate(suv.y));
            float4 midTex = tex2D(BASETEXTURE, uvC);
            float rChan = tex2D(BASETEXTURE, uvR).r;
            float bChan = tex2D(BASETEXTURE, uvB).b;
            float3 sRgb = lerp(midTex.rgb, float3(rChan, midTex.g, bChan), saturate(glitchAmt * 1.4));

            // Faint CRT scanlines + diagonal glossy holographic sheen sweep
            float scan = 1.0 - 0.055 * (0.5 + 0.5 * sin(suv.y * 230.0));
            float sheenPos = frac(t * 0.42) * 1.9 - 0.35;
            float sheen = exp(-pow(((suv.x + suv.y * 0.30) - sheenPos) / 0.12, 2.0)) * 0.14;
            sRgb = sRgb * scan + float3(0.95, 0.72, 1.0) * sheen;

            // Crisp glowing white-lavender 2px inner frame border
            float bdDist = min(min(suv.x, 1.0 - suv.x), min(suv.y, 1.0 - suv.y));
            float borderLine = exp(-pow(max(bdDist, 0.0) / 0.012, 2.0)) * inScreen;
            sRgb += float3(1.4, 0.95, 1.55) * borderLine * 0.85;

            // Collapse center flare
            float cFlash = collapseFlash * exp(-dot(suv - 0.5, suv - 0.5) * 14.0) * 1.8;
            float3 rgb = lerp(glowRgb, sRgb, inScreen) + float3(1.6, 1.25, 0.85) * cFlash * inScreen;
            rgb *= alpha;

            float lum = max(rgb.r, max(rgb.g, rgb.b));
            float outA = max(inScreen * alpha, (lum > 0.002 && alpha > 0.002) ? 0.004 * alpha : 0.0);
            if (lum <= 0.002) outA = 0.0;
            return float4(rgb, outA);
        }
        """;

    private const string HlslHoloRibbon = """
        float4 C0 : register(c0); // (time, alpha, intensity, seed)

        struct PS_INPUT {
            float2 uv : TEXCOORD0;
        };

        float4 main(PS_INPUT i) : COLOR {
            float t = C0.x;
            float alpha = saturate(C0.y);
            float intensity = max(C0.z, 0.001);
            float seed = C0.w;

            // render.AddBeam maps length along V (uv.y) and cross-section across U (uv.x)
            float dx = abs(i.uv.x - 0.5) * 2.0;
            float along = saturate(i.uv.y);

            float taper = pow(max(sin(along * 3.14159265), 0.0001), 0.34) * saturate((1.0 - dx) / 0.22);
            float wave = 0.86 + 0.26 * sin(along * 18.0 - t * 14.0 + seed * 6.28318);

            float core = exp(-dx * dx * 28.0) * taper;
            float bloom = exp(-dx * dx * 4.2) * taper * wave;
            float tailFlare = exp(-along * along * 75.0) * exp(-dx * dx * 4.5) * 1.15;

            float3 rgb = (float3(3.0, 2.5, 1.5) * (core + tailFlare) + float3(2.4, 0.55, 0.04) * bloom) * alpha * intensity;
            float lum = max(rgb.r, max(rgb.g, rgb.b));
            return float4(rgb, lum > 0.002 ? 1.0 : 0.0);
        }
        """;

    private const string HlslImpactVfx = """
        float4 C0 : register(c0); // (age01, mode: <0.5 swirl ring | >=0.5 rising cel flame, alpha, seed)

        struct PS_INPUT {
            float2 uv : TEXCOORD0;
        };

        float4 main(PS_INPUT i) : COLOR {
            float age = saturate(C0.x);
            float mode = C0.y;
            float alpha = saturate(C0.z);
            float seed = C0.w;

            if (mode < 0.5) {
                // Mode 0: surface-flat high-contrast spinning pink/white anime vortex ring
                float2 d = i.uv - 0.5;
                float r = length(d);
                float ang = atan2(d.y, d.x) - age * 9.5 - seed * 6.28318;

                float a0 = fmod(ang + 62.83185, 6.2831853);
                float t0 = a0 / 4.2;
                float in0 = step(0.0, t0) * step(t0, 1.0);
                float tr0 = (0.14 + 0.30 * saturate(t0)) * (0.45 + 0.62 * age);
                float w0 = 0.014 + 0.028 * sin(saturate(t0) * 3.14159265);
                float dr0 = abs(r - tr0);
                float fill0 = saturate((w0 - dr0) / max(w0 * 0.45, 0.001)) * in0;
                float core0 = exp(-pow(dr0 / max(w0 * 0.38, 0.001), 2.0)) * in0 * sin(saturate(t0) * 3.14159265);
                float glow0 = exp(-pow(dr0 / 0.060, 2.0)) * in0 * sin(saturate(t0) * 3.14159265) * 0.55;

                float a1 = fmod(ang + 3.14159265 + 62.83185, 6.2831853);
                float t1 = a1 / 4.2;
                float in1 = step(0.0, t1) * step(t1, 1.0);
                float tr1 = (0.14 + 0.30 * saturate(t1)) * (0.45 + 0.62 * age);
                float w1 = 0.014 + 0.028 * sin(saturate(t1) * 3.14159265);
                float dr1 = abs(r - tr1);
                float fill1 = saturate((w1 - dr1) / max(w1 * 0.45, 0.001)) * in1;
                float core1 = exp(-pow(dr1 / max(w1 * 0.38, 0.001), 2.0)) * in1 * sin(saturate(t1) * 3.14159265);
                float glow1 = exp(-pow(dr1 / 0.060, 2.0)) * in1 * sin(saturate(t1) * 3.14159265) * 0.55;

                float shockR = 0.08 + 0.14 * age;
                float shockDr = abs(r - shockR);
                float shock = saturate((0.022 - shockDr) / 0.010);

                float edgeFade = saturate((0.48 - r) / 0.06);
                float body = max(max(fill0, fill1), shock) * edgeFade;
                float crest = max(max(core0, core1), shock * 0.72) * edgeFade;
                float halo = max(glow0, glow1) * edgeFade;

                float3 bodyCol = float3(1.15, 0.03, 0.72);
                float3 crestCol = float3(2.4, 1.9, 2.3);
                float3 rgb = (bodyCol * max(body, halo * 0.65) + crestCol * crest * 0.85) * alpha;
                float outA = max(body * 0.96, halo > 0.004 ? 0.004 : 0.0) * alpha;
                if (max(rgb.r, max(rgb.g, rgb.b)) <= 0.002) outA = 0.0;
                return float4(rgb, outA);
            } else {
                // Mode 1: upright rising cel-shaded hot-magenta anime flame plume
                float u = (i.uv.x - 0.5) * 2.0;
                float v = 1.0 - i.uv.y; // 0 = base on impact surface, 1 = tip

                float wob = sin(v * 9.0 - age * 14.0 + seed * 5.0) * 0.14 * v
                          + sin(v * 17.0 - age * 21.0 + seed * 3.0) * 0.06 * v;
                float hNorm = saturate(v / 0.90);
                float inH = step(0.0, v) * step(v, 0.90);
                float halfW = 0.38 * pow(max(sin(hNorm * 3.14159265), 0.0001), 0.72) * (1.0 - 0.35 * v);
                float dFlame = abs(u - wob) - halfW;

                // Two lively rising side licks / detached flame sparks
                float2 pL = float2(u - (-0.36 + 0.08 * sin(age * 16.0 + seed)), v - (0.38 + 0.25 * age));
                float dL = length(float2(pL.x * 2.2, pL.y)) - 0.11 * (1.0 - age * 0.4);
                float2 pR = float2(u - (0.32 - 0.08 * cos(age * 14.0 + seed)), v - (0.50 + 0.22 * age));
                float dR = length(float2(pR.x * 2.4, pR.y)) - 0.09 * (1.0 - age * 0.4);

                float d = min(inH > 0.5 ? dFlame : 1.0, min(dL, dR));
                float body = saturate((0.02 - d) / 0.035);
                float inner = saturate((-0.09 - d) / 0.065) * (1.0 - v * 0.55);
                float glow = exp(-pow(max(d + 0.02, 0.0) / 0.14, 2.0)) * 0.65;

                float3 bodyCol = float3(1.10, 0.02, 0.75);
                float3 coreCol = float3(1.85, 0.95, 1.95);
                float3 rgb = (bodyCol * max(body, glow * 0.75) + coreCol * inner * 0.90) * alpha;
                float outA = max(body * 0.96, glow > 0.004 ? 0.004 : 0.0) * alpha;
                if (max(rgb.r, max(rgb.g, rgb.b)) <= 0.002) outA = 0.0;
                return float4(rgb, outA);
            }
        }
        """;
}
