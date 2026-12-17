using System.Numerics;
using System.Text;

namespace AlchemyStars.Engine;

/// <summary>
/// Authoring &amp; binary DMX v2 / PCF v1 writer for Source Engine weapon muzzleflash particle systems,
/// compatible with Garry's Mod (<c>game.AddParticles</c>) and SourceParticleEditor.
/// </summary>
internal static class CodParticleGenerator
{
    internal const string PcfFileName = "cod_cw25_muzzle.pcf";
    internal const string MuzzleUnsuppressed = "cod_iw7_muzzle_ar";
    internal const string MuzzleSuppressed = "cod_iw7_muzzle_suppressed";
    internal const string MuzzleEnergy = "cod_iw7_muzzle_energy";
    internal const string MuzzleEnergySuppressed = "cod_iw7_muzzle_energy_suppressed";

    private static readonly int[] GuidByteOrder = [3, 2, 1, 0, 5, 4, 7, 6, 8, 9, 10, 11, 12, 13, 14, 15];

    internal static string GenerateCw25MuzzleParticles(string outputRoot, string? searchDirectory, List<string>? notes = null)
    {
        var materialsRoot = Path.Combine(outputRoot, "materials");
        var vfxMatDir = Path.Combine(materialsRoot, "effects", "cod_muzzle");

        string? FindVfxPng(params string[] names)
        {
            if (string.IsNullOrWhiteSpace(searchDirectory)) return null;
            var dir = Path.TrimEndingDirectorySeparator(searchDirectory.Trim());
            var roots = new List<string> { dir };
            if (Path.GetDirectoryName(dir) is { } p1)
            {
                roots.Add(p1);
                roots.Add(Path.Combine(p1, "iw7_vfx"));
                roots.Add(Path.Combine(p1, "iw7_vfx", "images"));
                roots.Add(Path.Combine(p1, "vfx"));
                roots.Add(Path.Combine(p1, "images"));
                if (Path.GetDirectoryName(p1) is { } p2)
                {
                    roots.Add(Path.Combine(p2, "iw7_vfx"));
                    roots.Add(Path.Combine(p2, "iw7_vfx", "images"));
                    roots.Add(Path.Combine(p2, "vfx"));
                }
            }
            foreach (var r in roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                foreach (var n in names)
                {
                    var candidate = Path.Combine(r, n + ".png");
                    if (File.Exists(candidate)) return candidate;
                }
            }
            return null;
        }

        string BuildSpriteSheetMat(string matStem, string? png, int cols, int rows, int maxSize, bool premultiply, float overbright, string fallbackBuiltIn, out int maxSeq)
        {
            if (png is null)
            {
                maxSeq = 0;
                return fallbackBuiltIn;
            }
            Directory.CreateDirectory(vfxMatDir);
            var vtfPath = Path.Combine(vfxMatDir, matStem + ".vtf");
            CodMaterialConverter.WriteSpriteSheetVtf(png, vtfPath, cols, rows, maxSize, premultiplyAlpha: premultiply);
            var relMat = $"effects/cod_muzzle/{matStem}";
            var obStr = overbright.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            File.WriteAllText(Path.Combine(vfxMatDir, matStem + ".vmt"),
                $"\"SpriteCard\"\n{{\n\t\"$basetexture\" \"{relMat}\"\n\t\"$additive\" \"1\"\n\t\"$vertexcolor\" \"1\"\n\t\"$vertexalpha\" \"1\"\n\t\"$overbrightfactor\" \"{obStr}\"\n}}\n");
            maxSeq = Math.Max(0, cols * rows - 1);
            return relMat + ".vmt";
        }

        var corePng = FindVfxPng("vfx_muzzle_flash_view_atlas_alt1");
        var bodyPng = FindVfxPng("vfx_pyro_muzzle_flash_view_body");
        var jetPng = FindVfxPng("vfx_pyro_muzzle_flash_side_body", "vfx_muzzle_flash_side_a_anim");
        var sparksPng = FindVfxPng("vfx_pyro_muzzle_flash_sparks_front_atlas");
        var glowPng = FindVfxPng("vfx_muzzle_flash_glow");

        var coreMat = BuildSpriteSheetMat("iw7_flash_core", corePng, 4, 2, 512, premultiply: true, 2.5f, "effects/muzzleflash1.vmt", out var coreSeqMax);
        var bodyMat = BuildSpriteSheetMat("iw7_flash_body", bodyPng, 2, 2, 512, premultiply: false, 2.0f, "effects/muzzleflash2.vmt", out var bodySeqMax);
        var jetMat = BuildSpriteSheetMat("iw7_flash_jet", jetPng, jetPng?.EndsWith("side_body.png", StringComparison.OrdinalIgnoreCase) == true ? 4 : 1, 1, 512, premultiply: false, 2.2f, "effects/muzzleflash3.vmt", out var jetSeqMax);
        var sparksMat = BuildSpriteSheetMat("iw7_sparks", sparksPng, 2, 2, 512, premultiply: false, 3.0f, "effects/spark.vmt", out var sparksSeqMax);
        var glowMat = BuildSpriteSheetMat("iw7_glow", glowPng, 1, 1, 128, premultiply: true, 1.8f, "sprites/light_glow02_add.vmt", out _);
        const string SmokeMat = "particle/particle_smokegrenade.vmt";
        const string EmberMat = "effects/spark.vmt";

        if (corePng is not null)
            notes?.Add("CW 2.5 muzzleflash VFX: converted IW7 sprite-sheet VTFs (Resource 0x10) + particles/" + PcfFileName);
        else
            notes?.Add("CW 2.5 muzzleflash VFX: generated particles/" + PcfFileName + " (Source built-in sprite fallback)");

        var builder = new PcfBuilder();

        // 1. Unsuppressed AR child systems
        var arJet = builder.AddSystem("cod_iw7_muzzle_ar_jet", jetMat, 24,
            emitters: [EmitInstant(3)],
            initializers:
            [
                SphereRandom(0.35f, new(130f, -26f, -26f), new(245f, 26f, 26f)),
                LifetimeRandom(0.028f, 0.048f),
                RadiusRandom(2.3f, 3.9f),
                TrailLengthRandom(0.025f, 0.045f),
                AlphaRandom(200, 255),
                ColorRandom([255, 210, 145, 255], [255, 245, 210, 255]),
                ..(jetSeqMax > 0 ? new[] { SequenceRandom(0, jetSeqMax) } : []),
            ],
            operators:
            [
                MovementBasic(Vector3.Zero, 0.15f),
                LockToControlPoint(1f, 0.85f),
                AlphaFadeAndDecay(0.08f, 0.38f),
            ],
            renderers: [RenderSpriteTrail(4.0f, 12.5f)]);

        var arBody = builder.AddSystem("cod_iw7_muzzle_ar_body", bodyMat, 16,
            emitters: [EmitInstant(2)],
            initializers:
            [
                SphereRandom(0.5f, new(22f, -8f, -8f), new(62f, 8f, 8f)),
                LifetimeRandom(0.038f, 0.068f),
                RadiusRandom(3.5f, 5.8f),
                RotationRandom(0f, 360f),
                AlphaRandom(190, 245),
                ColorRandom([255, 195, 130, 255], [255, 238, 190, 255]),
                ..(bodySeqMax > 0 ? new[] { SequenceRandom(0, bodySeqMax) } : []),
            ],
            operators:
            [
                MovementBasic(Vector3.Zero, 0.2f),
                LockToControlPoint(1f, 0.9f),
                RadiusScale(0.65f, 1.55f),
                AlphaFadeAndDecay(0.12f, 0.35f),
            ],
            renderers: [RenderAnimatedSprites()]);

        var arSparksSheet = builder.AddSystem("cod_iw7_muzzle_ar_sparks", sparksMat, 16,
            emitters: [EmitInstant(2)],
            initializers:
            [
                SphereRandom(0.4f, new(35f, -12f, -12f), new(80f, 12f, 12f)),
                LifetimeRandom(0.035f, 0.065f),
                RadiusRandom(4.2f, 6.8f),
                RotationRandom(0f, 360f),
                AlphaRandom(210, 255),
                ColorRandom([255, 200, 120, 255], [255, 245, 200, 255]),
                ..(sparksSeqMax > 0 ? new[] { SequenceRandom(0, sparksSeqMax) } : []),
            ],
            operators:
            [
                MovementBasic(Vector3.Zero, 0.1f),
                LockToControlPoint(1f, 0.7f),
                RadiusScale(0.7f, 1.4f),
                AlphaFadeAndDecay(0.05f, 0.4f),
            ],
            renderers: [RenderAnimatedSprites()]);

        var arEmbers = builder.AddSystem("cod_iw7_muzzle_ar_embers", EmberMat, 32,
            emitters: [EmitInstant(6)],
            initializers:
            [
                SphereRandom(0.45f, new(150f, -55f, -45f), new(330f, 55f, 55f)),
                LifetimeRandom(0.055f, 0.14f),
                RadiusRandom(0.35f, 0.85f),
                TrailLengthRandom(0.02f, 0.05f),
                AlphaRandom(180, 255),
                ColorRandom([255, 165, 65, 255], [255, 235, 165, 255]),
            ],
            operators:
            [
                MovementBasic(new(0f, 0f, -180f), 0.08f),
                AlphaFadeAndDecay(0.02f, 0.45f),
            ],
            renderers: [RenderSpriteTrail(1.4f, 6.5f)]);

        var arGlow = builder.AddSystem("cod_iw7_muzzle_ar_glow", glowMat, 8,
            emitters: [EmitInstant(1)],
            initializers:
            [
                SphereRandom(0.2f, new(8f, 0f, 0f), new(16f, 0f, 0f)),
                LifetimeRandom(0.028f, 0.045f),
                RadiusRandom(6.5f, 9.5f),
                AlphaRandom(65, 105),
                ColorRandom([255, 175, 75, 255], [255, 215, 125, 255]),
            ],
            operators:
            [
                MovementBasic(Vector3.Zero, 0f),
                LockToControlPoint(1f, 1f),
                AlphaFadeAndDecay(0.1f, 0.35f),
            ],
            renderers: [RenderAnimatedSprites()]);

        var arSmoke = builder.AddSystem("cod_iw7_muzzle_ar_smoke", SmokeMat, 32,
            emitters: [EmitInstant(3)],
            initializers:
            [
                SphereRandom(0.7f, new(38f, -9f, -5f), new(88f, 9f, 13f)),
                LifetimeRandom(0.32f, 0.65f),
                RadiusRandom(2.0f, 3.8f),
                RotationRandom(0f, 360f),
                AlphaRandom(20, 38),
                ColorRandom([160, 162, 168, 255], [202, 204, 210, 255]),
            ],
            operators:
            [
                MovementBasic(new(0f, 0f, 22f), 0.14f),
                RadiusScale(0.65f, 2.5f),
                AlphaFadeAndDecay(0.12f, 0.28f),
            ],
            renderers: [RenderAnimatedSprites()]);

        // Root unsuppressed AR system: Hot Core Flash
        builder.AddSystem(MuzzleUnsuppressed, coreMat, 16,
            emitters: [EmitInstant(2)],
            initializers:
            [
                SphereRandom(0.35f, new(16f, -2f, -2f), new(38f, 2f, 2f)),
                LifetimeRandom(0.03f, 0.05f),
                RadiusRandom(3.0f, 5.0f),
                RotationRandom(0f, 360f),
                AlphaRandom(225, 255),
                ColorRandom([255, 232, 188, 255], [255, 255, 238, 255]),
                ..(coreSeqMax > 0 ? new[] { SequenceRandom(0, coreSeqMax) } : []),
            ],
            operators:
            [
                MovementBasic(Vector3.Zero, 0.1f),
                LockToControlPoint(1f, 1f),
                RadiusScale(0.75f, 1.4f),
                AlphaFadeAndDecay(0.1f, 0.35f),
            ],
            renderers: [RenderAnimatedSprites()],
            children: [arJet, arBody, arSparksSheet, arEmbers, arGlow, arSmoke]);

        // 2. Suppressed muzzle system: Subsonic Baffle Gas Jet + Faint Internal Baffle Spark
        var suppFlash = builder.AddSystem("cod_iw7_muzzle_supp_flash", bodyMat, 8,
            emitters: [EmitInstant(1)],
            initializers:
            [
                SphereRandom(0.2f, new(15f, -2f, -2f), new(35f, 2f, 2f)),
                LifetimeRandom(0.018f, 0.03f),
                RadiusRandom(1.0f, 1.7f),
                RotationRandom(0f, 360f),
                AlphaRandom(45, 85),
                ColorRandom([255, 190, 120, 255], [255, 220, 165, 255]),
                ..(bodySeqMax > 0 ? new[] { SequenceRandom(0, bodySeqMax) } : []),
            ],
            operators:
            [
                MovementBasic(Vector3.Zero, 0.15f),
                LockToControlPoint(1f, 1f),
                AlphaFadeAndDecay(0.1f, 0.3f),
            ],
            renderers: [RenderAnimatedSprites()]);

        var suppSparks = builder.AddSystem("cod_iw7_muzzle_supp_sparks", EmberMat, 12,
            emitters: [EmitInstant(2)],
            initializers:
            [
                SphereRandom(0.25f, new(95f, -22f, -18f), new(190f, 22f, 22f)),
                LifetimeRandom(0.035f, 0.08f),
                RadiusRandom(0.22f, 0.48f),
                TrailLengthRandom(0.015f, 0.035f),
                AlphaRandom(110, 175),
                ColorRandom([255, 175, 85, 255], [255, 225, 155, 255]),
            ],
            operators:
            [
                MovementBasic(new(0f, 0f, -120f), 0.12f),
                AlphaFadeAndDecay(0.02f, 0.4f),
            ],
            renderers: [RenderSpriteTrail(0.9f, 3.8f)]);

        builder.AddSystem(MuzzleSuppressed, SmokeMat, 32,
            emitters: [EmitInstant(4)],
            initializers:
            [
                SphereRandom(0.45f, new(68f, -7f, -5f), new(142f, 7f, 9f)),
                LifetimeRandom(0.20f, 0.45f),
                RadiusRandom(1.5f, 2.9f),
                RotationRandom(0f, 360f),
                AlphaRandom(26, 48),
                ColorRandom([172, 175, 182, 255], [214, 216, 222, 255]),
            ],
            operators:
            [
                MovementBasic(new(0f, 0f, 18f), 0.18f),
                RadiusScale(0.5f, 2.3f),
                AlphaFadeAndDecay(0.08f, 0.25f),
            ],
            renderers: [RenderAnimatedSprites()],
            children: [suppFlash, suppSparks]);

        // 3. Energy weapons (IW7 Volk/Erad/Type-2/...): cyan plasma discharge, no smoke.
        var enJet = builder.AddSystem("cod_iw7_muzzle_energy_jet", jetMat, 24,
            emitters: [EmitInstant(3)],
            initializers:
            [
                SphereRandom(0.35f, new(130f, -22f, -22f), new(230f, 22f, 22f)),
                LifetimeRandom(0.03f, 0.05f),
                RadiusRandom(2.0f, 3.4f),
                TrailLengthRandom(0.025f, 0.045f),
                AlphaRandom(200, 255),
                ColorRandom([90, 200, 255, 255], [190, 240, 255, 255]),
                ..(jetSeqMax > 0 ? new[] { SequenceRandom(0, jetSeqMax) } : []),
            ],
            operators:
            [
                MovementBasic(Vector3.Zero, 0.15f),
                LockToControlPoint(1f, 0.85f),
                AlphaFadeAndDecay(0.08f, 0.38f),
            ],
            renderers: [RenderSpriteTrail(4.0f, 12.5f)]);

        var enSparks = builder.AddSystem("cod_iw7_muzzle_energy_sparks", EmberMat, 32,
            emitters: [EmitInstant(7)],
            initializers:
            [
                SphereRandom(0.45f, new(140f, -60f, -50f), new(320f, 60f, 60f)),
                LifetimeRandom(0.05f, 0.12f),
                RadiusRandom(0.3f, 0.7f),
                TrailLengthRandom(0.02f, 0.05f),
                AlphaRandom(180, 255),
                ColorRandom([70, 180, 255, 255], [170, 235, 255, 255]),
            ],
            operators:
            [
                MovementBasic(Vector3.Zero, 0.1f),
                AlphaFadeAndDecay(0.02f, 0.45f),
            ],
            renderers: [RenderSpriteTrail(1.4f, 6.5f)]);

        var enGlow = builder.AddSystem("cod_iw7_muzzle_energy_glow", glowMat, 8,
            emitters: [EmitInstant(1)],
            initializers:
            [
                SphereRandom(0.2f, new(8f, 0f, 0f), new(16f, 0f, 0f)),
                LifetimeRandom(0.035f, 0.06f),
                RadiusRandom(7.5f, 11f),
                AlphaRandom(90, 140),
                ColorRandom([60, 170, 255, 255], [140, 220, 255, 255]),
            ],
            operators:
            [
                MovementBasic(Vector3.Zero, 0f),
                LockToControlPoint(1f, 1f),
                AlphaFadeAndDecay(0.1f, 0.35f),
            ],
            renderers: [RenderAnimatedSprites()]);

        builder.AddSystem(MuzzleEnergy, coreMat, 16,
            emitters: [EmitInstant(2)],
            initializers:
            [
                SphereRandom(0.35f, new(16f, -2f, -2f), new(38f, 2f, 2f)),
                LifetimeRandom(0.03f, 0.05f),
                RadiusRandom(2.8f, 4.6f),
                RotationRandom(0f, 360f),
                AlphaRandom(225, 255),
                ColorRandom([150, 225, 255, 255], [225, 250, 255, 255]),
                ..(coreSeqMax > 0 ? new[] { SequenceRandom(0, coreSeqMax) } : []),
            ],
            operators:
            [
                MovementBasic(Vector3.Zero, 0.1f),
                LockToControlPoint(1f, 1f),
                RadiusScale(0.75f, 1.4f),
                AlphaFadeAndDecay(0.1f, 0.35f),
            ],
            renderers: [RenderAnimatedSprites()],
            children: [enJet, enSparks, enGlow]);

        builder.AddSystem(MuzzleEnergySuppressed, glowMat, 8,
            emitters: [EmitInstant(1)],
            initializers:
            [
                SphereRandom(0.2f, new(10f, 0f, 0f), new(20f, 0f, 0f)),
                LifetimeRandom(0.03f, 0.05f),
                RadiusRandom(3f, 4.5f),
                AlphaRandom(50, 80),
                ColorRandom([60, 170, 255, 255], [140, 220, 255, 255]),
            ],
            operators:
            [
                MovementBasic(Vector3.Zero, 0f),
                LockToControlPoint(1f, 1f),
                AlphaFadeAndDecay(0.1f, 0.35f),
            ],
            renderers: [RenderAnimatedSprites()]);

        var pcfPath = Path.Combine(outputRoot, "particles", PcfFileName);
        Directory.CreateDirectory(Path.GetDirectoryName(pcfPath)!);
        File.WriteAllBytes(pcfPath, builder.Build());
        return "particles/" + PcfFileName;
    }

    private static PcfOp EmitInstant(int count) => new("emit_instantaneously",
    [
        ("num_to_emit", PcfAttr.Int(count)),
        ("num_to_emit_minimum", PcfAttr.Int(count)),
        ("emission_start_time", PcfAttr.Float(0f)),
        ("maximum emission per frame", PcfAttr.Int(-1)),
        ("emission count scale control point", PcfAttr.Int(-1)),
    ]);

    private static PcfOp SphereRandom(float radius, Vector3 localVelMin, Vector3 localVelMax) => new("Position Within Sphere Random",
    [
        ("control_point_number", PcfAttr.Int(0)),
        ("distance_min", PcfAttr.Float(0f)),
        ("distance_max", PcfAttr.Float(radius)),
        ("distance_bias", PcfAttr.Vec3(new(1f, 1f, 1f))),
        ("speed_min", PcfAttr.Float(0f)),
        ("speed_max", PcfAttr.Float(0f)),
        ("speed_random_exponent", PcfAttr.Float(1f)),
        ("speed_in_local_coordinate_system_min", PcfAttr.Vec3(localVelMin)),
        ("speed_in_local_coordinate_system_max", PcfAttr.Vec3(localVelMax)),
    ]);

    private static PcfOp LifetimeRandom(float min, float max) => new("Lifetime Random",
    [
        ("lifetime_min", PcfAttr.Float(min)),
        ("lifetime_max", PcfAttr.Float(max)),
        ("lifetime_random_exponent", PcfAttr.Float(1f)),
    ]);

    private static PcfOp RadiusRandom(float min, float max) => new("Radius Random",
    [
        ("radius_min", PcfAttr.Float(min)),
        ("radius_max", PcfAttr.Float(max)),
        ("radius_random_exponent", PcfAttr.Float(1f)),
    ]);

    private static PcfOp RotationRandom(float min, float max) => new("Rotation Random",
    [
        ("rotation_initial", PcfAttr.Float(0f)),
        ("rotation_offset_min", PcfAttr.Float(min)),
        ("rotation_offset_max", PcfAttr.Float(max)),
        ("rotation_random_exponent", PcfAttr.Float(1f)),
    ]);

    private static PcfOp AlphaRandom(int min, int max) => new("Alpha Random",
    [
        ("alpha_min", PcfAttr.Int(min)),
        ("alpha_max", PcfAttr.Int(max)),
        ("alpha_random_exponent", PcfAttr.Float(1f)),
    ]);

    private static PcfOp ColorRandom(byte[] c1, byte[] c2) => new("Color Random",
    [
        ("color1", PcfAttr.Color(c1)),
        ("color2", PcfAttr.Color(c2)),
        ("tint_perc", PcfAttr.Float(0f)),
        ("tint clamp min", PcfAttr.Color([0, 0, 0, 0])),
        ("tint clamp max", PcfAttr.Color([255, 255, 255, 255])),
        ("tint update movement threshold", PcfAttr.Float(32f)),
    ]);

    private static PcfOp SequenceRandom(int min, int max) => new("Sequence Random",
    [
        ("sequence_min", PcfAttr.Int(min)),
        ("sequence_max", PcfAttr.Int(max)),
    ]);

    private static PcfOp TrailLengthRandom(float min, float max) => new("Trail Length Random",
    [
        ("length_min", PcfAttr.Float(min)),
        ("length_max", PcfAttr.Float(max)),
        ("length_random_exponent", PcfAttr.Float(1f)),
    ]);

    private static PcfOp MovementBasic(Vector3 gravity, float drag) => new("Movement Basic",
    [
        ("gravity", PcfAttr.Vec3(gravity)),
        ("drag", PcfAttr.Float(drag)),
        ("max constraint passes", PcfAttr.Int(3)),
    ]);

    private static PcfOp LockToControlPoint(float startLock, float endLock) => new("Movement Lock to Control Point",
    [
        ("control_point_number", PcfAttr.Int(0)),
        ("start_fadeout_min", PcfAttr.Float(startLock)),
        ("start_fadeout_max", PcfAttr.Float(startLock)),
        ("start_fadeout_exponent", PcfAttr.Float(1f)),
        ("end_fadeout_min", PcfAttr.Float(endLock)),
        ("end_fadeout_max", PcfAttr.Float(endLock)),
        ("end_fadeout_exponent", PcfAttr.Float(1f)),
    ]);

    private static PcfOp RadiusScale(float startScale, float endScale) => new("Radius Scale",
    [
        ("start_time", PcfAttr.Float(0f)),
        ("end_time", PcfAttr.Float(1f)),
        ("radius_start_scale", PcfAttr.Float(startScale)),
        ("radius_end_scale", PcfAttr.Float(endScale)),
        ("ease_in_and_out", PcfAttr.Bool(false)),
        ("scale_bias", PcfAttr.Float(0.5f)),
    ]);

    private static PcfOp AlphaFadeAndDecay(float fadeInEnd, float fadeOutStart) => new("Alpha Fade and Decay",
    [
        ("start_alpha", PcfAttr.Float(0f)),
        ("end_alpha", PcfAttr.Float(0f)),
        ("start_fade_in_time", PcfAttr.Float(0f)),
        ("end_fade_in_time", PcfAttr.Float(fadeInEnd)),
        ("start_fade_out_time", PcfAttr.Float(fadeOutStart)),
        ("end_fade_out_time", PcfAttr.Float(1f)),
    ]);

    private static PcfOp RenderAnimatedSprites() => new("render_animated_sprites",
    [
        ("animation rate", PcfAttr.Float(24f)),
        ("animation_fit_lifetime", PcfAttr.Bool(false)),
        ("orientation_type", PcfAttr.Int(0)),
        ("orientation control point", PcfAttr.Int(-1)),
        ("second sequence animation rate", PcfAttr.Float(0f)),
    ]);

    private static PcfOp RenderSpriteTrail(float minLen, float maxLen) => new("render_sprite_trail",
    [
        ("animation rate", PcfAttr.Float(24f)),
        ("length fade in time", PcfAttr.Float(0f)),
        ("max length", PcfAttr.Float(maxLen)),
        ("min length", PcfAttr.Float(minLen)),
    ]);

    private sealed record PcfOp(string FunctionName, (string Key, PcfAttr Value)[] Params);

    private readonly record struct PcfAttr(byte Code, object Value)
    {
        public static PcfAttr Element(int index) => new(1, index);
        public static PcfAttr Int(int v) => new(2, v);
        public static PcfAttr Float(float v) => new(3, v);
        public static PcfAttr Bool(bool v) => new(4, v);
        public static PcfAttr String(string v) => new(5, v);
        public static PcfAttr Color(byte[] rgba) => new(8, rgba);
        public static PcfAttr Vec3(Vector3 v) => new(10, v);
        public static PcfAttr ElementArray(int[] indices) => new(15, indices);
    }

    private sealed class DmxElem(string type, string name, Guid id)
    {
        public string Type { get; } = type;
        public string Name { get; } = name;
        public Guid Id { get; } = id;
        public List<(string Key, PcfAttr Value)> Attrs { get; } = [];
    }

    private sealed class PcfBuilder
    {
        private readonly List<DmxElem> _elements = [];
        private readonly List<int> _systemIndices = [];
        private int _seed = 1;

        public PcfBuilder()
        {
            // Element 0 is always the root DmeElement holding particleSystemDefinitions.
            _elements.Add(new DmxElem("DmeElement", "untitled", NextGuid()));
        }

        private Guid NextGuid()
        {
            var bytes = new byte[16];
            BitConverter.TryWriteBytes(bytes.AsSpan(0, 4), 0x49573750); // "IW7P"
            BitConverter.TryWriteBytes(bytes.AsSpan(4, 4), _seed++);
            BitConverter.TryWriteBytes(bytes.AsSpan(8, 8), 0x534F555243455043L);
            return new Guid(bytes);
        }

        private int AddOperator(PcfOp op)
        {
            var el = new DmxElem("DmeParticleOperator", op.FunctionName, NextGuid());
            el.Attrs.Add(("functionName", PcfAttr.String(op.FunctionName)));
            el.Attrs.Add(("operator start fadein", PcfAttr.Float(0f)));
            el.Attrs.Add(("operator end fadein", PcfAttr.Float(0f)));
            el.Attrs.Add(("operator start fadeout", PcfAttr.Float(0f)));
            el.Attrs.Add(("operator end fadeout", PcfAttr.Float(0f)));
            el.Attrs.Add(("operator fade oscillate", PcfAttr.Float(0f)));
            foreach (var (k, v) in op.Params) el.Attrs.Add((k, v));
            _elements.Add(el);
            return _elements.Count - 1;
        }

        private int AddChildRef(int targetSystemIndex, float delay = 0f)
        {
            var targetName = _elements[targetSystemIndex].Name;
            var el = new DmxElem("DmeParticleChild", targetName, NextGuid());
            el.Attrs.Add(("child", PcfAttr.Element(targetSystemIndex)));
            el.Attrs.Add(("delay", PcfAttr.Float(delay)));
            _elements.Add(el);
            return _elements.Count - 1;
        }

        public int AddSystem(
            string name,
            string material,
            int maxParticles,
            PcfOp[]? emitters = null,
            PcfOp[]? initializers = null,
            PcfOp[]? operators = null,
            PcfOp[]? forces = null,
            PcfOp[]? constraints = null,
            PcfOp[]? renderers = null,
            int[]? children = null)
        {
            var sys = new DmxElem("DmeParticleSystemDefinition", name, NextGuid());
            _elements.Add(sys);
            var sysIdx = _elements.Count - 1;
            _systemIndices.Add(sysIdx);

            int[] AddOps(PcfOp[]? list) => list is null ? [] : list.Select(AddOperator).ToArray();
            var childElems = children is null ? [] : children.Select(c => AddChildRef(c)).ToArray();

            sys.Attrs.Add(("material", PcfAttr.String(material)));
            sys.Attrs.Add(("max_particles", PcfAttr.Int(maxParticles)));
            sys.Attrs.Add(("initial_particles", PcfAttr.Int(0)));
            sys.Attrs.Add(("bounding_box_min", PcfAttr.Vec3(new(-64f, -64f, -64f))));
            sys.Attrs.Add(("bounding_box_max", PcfAttr.Vec3(new(128f, 64f, 64f))));
            sys.Attrs.Add(("cull_radius", PcfAttr.Float(0f)));
            sys.Attrs.Add(("cull_cost", PcfAttr.Float(1f)));
            sys.Attrs.Add(("cull_control_point", PcfAttr.Int(0)));
            sys.Attrs.Add(("cull_replacement_definition", PcfAttr.String("")));
            sys.Attrs.Add(("radius", PcfAttr.Float(3f)));
            sys.Attrs.Add(("color", PcfAttr.Color([255, 255, 255, 255])));
            sys.Attrs.Add(("rotation", PcfAttr.Float(0f)));
            sys.Attrs.Add(("rotation_speed", PcfAttr.Float(0f)));
            sys.Attrs.Add(("sequence_number", PcfAttr.Int(0)));
            sys.Attrs.Add(("sequence_number 1", PcfAttr.Int(0)));
            sys.Attrs.Add(("group id", PcfAttr.Int(0)));
            sys.Attrs.Add(("maximum time step", PcfAttr.Float(0.1f)));
            sys.Attrs.Add(("maximum sim tick rate", PcfAttr.Float(0f)));
            sys.Attrs.Add(("minimum sim tick rate", PcfAttr.Float(0f)));
            sys.Attrs.Add(("minimum rendered frames", PcfAttr.Int(0)));
            sys.Attrs.Add(("control point to disable rendering if it is the camera", PcfAttr.Int(-1)));
            sys.Attrs.Add(("maximum draw distance", PcfAttr.Float(100000f)));
            sys.Attrs.Add(("time to sleep when not drawn", PcfAttr.Float(8f)));
            sys.Attrs.Add(("sort particles", PcfAttr.Bool(true)));
            sys.Attrs.Add(("batch particle systems", PcfAttr.Bool(false)));
            sys.Attrs.Add(("view model effect", PcfAttr.Bool(false)));
            sys.Attrs.Add(("emitters", PcfAttr.ElementArray(AddOps(emitters))));
            sys.Attrs.Add(("initializers", PcfAttr.ElementArray(AddOps(initializers))));
            sys.Attrs.Add(("operators", PcfAttr.ElementArray(AddOps(operators))));
            sys.Attrs.Add(("forces", PcfAttr.ElementArray(AddOps(forces))));
            sys.Attrs.Add(("constraints", PcfAttr.ElementArray(AddOps(constraints))));
            sys.Attrs.Add(("renderers", PcfAttr.ElementArray(AddOps(renderers))));
            sys.Attrs.Add(("children", PcfAttr.ElementArray(childElems)));
            return sysIdx;
        }

        public byte[] Build()
        {
            _elements[0].Attrs.Clear();
            _elements[0].Attrs.Add(("particleSystemDefinitions", PcfAttr.ElementArray([.. _systemIndices])));

            // DMX binary 2 string dictionary (int16 count, int16 string indices for element types and attribute keys).
            var strings = new List<string>();
            var strMap = new Dictionary<string, short>(StringComparer.Ordinal);
            short Intern(string s)
            {
                if (strMap.TryGetValue(s, out var idx)) return idx;
                idx = checked((short)strings.Count);
                strings.Add(s);
                strMap[s] = idx;
                return idx;
            }
            foreach (var el in _elements)
            {
                Intern(el.Type);
                foreach (var (k, _) in el.Attrs) Intern(k);
            }

            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
            void WriteCString(string s)
            {
                w.Write(Encoding.UTF8.GetBytes(s));
                w.Write((byte)0);
            }
            void WriteGuid(Guid g)
            {
                // Format g as canonical hex string and write bytes in DMX's mixed-endian order (matching SourceParticleEditor guidOrder).
                var hex = g.ToString("N");
                Span<byte> raw = stackalloc byte[16];
                for (var i = 0; i < 16; i++)
                    raw[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
                foreach (var idx in GuidByteOrder)
                    w.Write(raw[idx]);
            }

            WriteCString("<!-- dmx encoding binary 2 format pcf 1 -->\n");
            w.Write((short)strings.Count);
            foreach (var s in strings) WriteCString(s);

            w.Write(_elements.Count);
            foreach (var el in _elements)
            {
                w.Write(strMap[el.Type]);
                WriteCString(el.Name);
                WriteGuid(el.Id);
            }

            foreach (var el in _elements)
            {
                w.Write(el.Attrs.Count);
                foreach (var (k, attr) in el.Attrs)
                {
                    w.Write(strMap[k]);
                    w.Write(attr.Code);
                    switch (attr.Code)
                    {
                        case 1:
                            w.Write((int)attr.Value);
                            break;
                        case 2:
                            w.Write((int)attr.Value);
                            break;
                        case 3:
                            w.Write((float)attr.Value);
                            break;
                        case 4:
                            w.Write((byte)((bool)attr.Value ? 1 : 0));
                            break;
                        case 5:
                            WriteCString((string)attr.Value);
                            break;
                        case 8:
                            var rgba = (byte[])attr.Value;
                            w.Write(rgba, 0, 4);
                            break;
                        case 10:
                            var v = (Vector3)attr.Value;
                            w.Write(v.X); w.Write(v.Y); w.Write(v.Z);
                            break;
                        case 15:
                            var arr = (int[])attr.Value;
                            w.Write(arr.Length);
                            foreach (var item in arr) w.Write(item);
                            break;
                        default:
                            throw new InvalidOperationException($"Unsupported PCF attribute code {attr.Code}");
                    }
                }
            }

            w.Flush();
            return ms.ToArray();
        }
    }
}
