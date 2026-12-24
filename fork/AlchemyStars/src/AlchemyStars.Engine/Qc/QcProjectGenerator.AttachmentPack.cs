using System.Text;
using System.Text.RegularExpressions;
using Alchemist.UI;
using Cast.NET;
using Cast.NET.Nodes;
using RedFox.Graphics3D.Skeletal;
using static Alchemist.UI.CastNodeTraversal;

namespace AlchemyStars.Engine;

/// <param name="Casts">Extracted CoD attachment CASTs; a stem outside ^(att_)?vm_ is skipped (a worldmodel cannot bonemerge).</param>
/// <param name="ReticleDirectory">saluki reticle PNGs; a reticle without a PNG references the MW Base material instead.</param>
/// <param name="StatsFile">Optional cod20_weapons.json: muzzles and grips CoD lists get its modifiers instead of the generic MW Base ones.</param>
/// <param name="IconDirectory">Optional saluki images/icon_attachment: each part's CoD UI icon becomes its ATTACHMENT.Icon.</param>
public sealed record MwAttachmentPackRequest(IReadOnlyList<string> Casts, string ReticleDirectory, string OutputDirectory, int MaterialMaxSize = 2048,
    string StatsFile = "", string IconDirectory = "", IReadOnlyDictionary<string, (string Class, string Token)>? Overrides = null,
    QcTarget Target = QcTarget.MwBase, bool SurfaceGgx = false);

/// <param name="Qcs">QC projects written; an optic also writes its _hide QC.</param>
/// <param name="LuaFiles">One Lua per part for the selected base; its first line names the bone it mounts on.</param>
public sealed record MwAttachmentPackResult(IReadOnlyList<string> Qcs, IReadOnlyList<string> LuaFiles, IReadOnlyList<string> Log);

public static partial class QcProjectGenerator
{
    private const string AttachmentPackModels = "cod_attachments/";
    private const string AttachmentPackMaterials = "cod_attachments";

    /// <summary>
    /// CoD attachment pockets: a stem minus its export prefix, the BOM's _LOD suffix and a trailing _v0 / _000.
    /// </summary>
    private static string AttachmentToken(string stem) =>
        AttachmentTokenSuffix().Replace(
            Iw7AttachmentSuffix().Replace(
                Iw7AttachmentPrefix().Replace(
                    ViewModelAttachmentPrefix().Replace(LodSuffix().Replace(stem, ""), ""),
                    ""),
                ""),
            "");

    /// <summary>att_cod_&lt;token&gt;: model, QC, lua and material names of one converted CoD attachment.</summary>
    public static string AttachmentPackClass(string castPath) =>
        "att_cod_" + MwBaseLua.Identifier(AttachmentToken(Path.GetFileNameWithoutExtension(castPath)));

    /// <summary>Only viewmodel parts convert: the same attachment's worldmodel bonemerges nowhere.</summary>
    public static bool IsAttachmentPackCast(string castPath)
    {
        var stem = LodSuffix().Replace(Path.GetFileNameWithoutExtension(castPath), "");
        if (stem.Contains("_wm", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("wm_", StringComparison.OrdinalIgnoreCase))
            return false;
        return ViewModelAttachmentPrefix().IsMatch(stem) || Iw7ViewModelSuffix().IsMatch(stem);
    }

    /// <summary>
    /// Compiles every CoD attachment as its own MW Base model — one bodygroup plus an idle, bonemerged onto the viewmodel by
    /// bone name — with converted materials and one ATTACHMENT lua that weapons generated beside the pack list in their slots. Optic
    /// sights also get a _hide model (the lens shape MW Base stencils around) and a "lens" bodygroup.
    /// </summary>
    public static MwAttachmentPackResult GenerateAttachmentPack(MwAttachmentPackRequest request) => GenerateAttachmentPack(request, modelsOnly: false);

    // Blueprint variants reuse model conversion, not the pack's standalone MW Base / ARC9 registrations.
    private static MwAttachmentPackResult GenerateAttachmentPack(MwAttachmentPackRequest request, bool modelsOnly)
    {
        if (request.Target is not (QcTarget.MwBase or QcTarget.Arc9 or QcTarget.Cw25)) throw new ArgumentOutOfRangeException(nameof(request.Target));
        CodFolders.Reset();
        if (!modelsOnly) ReticleNativeSide.Clear();
        // Trimmed: a folder picker's trailing separator would break the stale-injector cleanup paths.
        var output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.OutputDirectory));
        var stats = Cod20Stats.Load(request.StatsFile);
        var materials = Path.Combine(output, "materials", AttachmentPackMaterials);
        Directory.CreateDirectory(Path.Combine(output, "meshes"));
        var staging = Path.Combine(Path.GetTempPath(), "AlchemyStarsAttPack", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var qcs = new List<string>();
        var luas = new List<string>();
        var log = new List<string>();
        var staged = new List<string>();
        var glass = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lenses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reticles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var cast in request.Casts.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
            {
                var stem = LodSuffix().Replace(Path.GetFileNameWithoutExtension(cast), "");
                if (!IsAttachmentPackCast(cast)) { log.Add($"skip {stem}: not a viewmodel attachment"); continue; }
                // Blueprint variants (WriteBlueprints) compile under their own class but decide sight/muzzle layout by their base part.
                var (className, token) = request.Overrides?.GetValueOrDefault(cast) is { Class: not null } given
                    ? given : (AttachmentPackClass(cast), AttachmentPackClass(cast)["att_cod_".Length..]);
                var stagedCast = Stage(cast, Path.Combine(staging, className + ".cast"));
                var mount = RootBone(stagedCast);
                if (AttachmentCategory(mount) is not { } category)
                {
                    log.Add($"skip {className}: {mount} is not a sight, muzzle or grip mount");
                    continue;
                }
                staged.Add(stagedCast);
                var plan = Plan([new ModelPartSpec(stagedCast, ModelPartKind.Attachment)]);
                var merged = Path.Combine(staging, className + ".merged.cast");
                MayaCastPackage.SaveModel(merged, plan, AnimationConverter.TranslatorFactory);
                var (parts, meshMaterials) = AttachmentMeshes(merged);
                var names = plan.Skeleton.Bones.Select(bone => bone.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
                HashSet<int> Keep(params AttachmentMesh[] kinds) =>
                    [.. parts.Select((part, index) => (part, index)).Where(item => kinds.Contains(item.part)).Select(item => item.index)];

                var body = Keep(AttachmentMesh.Body);
                var lens = Keep(AttachmentMesh.Lens);
                var hide = Keep(AttachmentMesh.Hide);
                var all = Keep(AttachmentMesh.Body, AttachmentMesh.Lens, AttachmentMesh.Hide);
                var mesh = $"meshes/{className}.smd";
                var bodygroups = "";
                var attachmentLines = new List<string>();
                string lua = "";
                string arc9 = "";
                string cw25 = "";
                var extraCdMaterials = Array.Empty<string>();
                if (category == "sights")
                {
                    if (names.Contains("tag_reticle_attach")) attachmentLines.Add(AttachmentLine("reticle", "tag_reticle_attach"));
                    else log.Add($"-- {className}: no tag_reticle_attach, the sight shows no reticle");
                    if (names.Contains("tag_reticle_attach2")) attachmentLines.Add(AttachmentLine("reticle2", "tag_reticle_attach2"));
                    var sight = AttachmentSight(token);
                    var optic = sight.Base != "att_sight_1x";
                    if (optic && hide.Count == 0 && (request.Target != QcTarget.Cw25 || lens.Count == 0))
                    {
                        log.Add($"-- {className}: no lens-hide mesh, packaged as a 1x sight");
                        sight = ("att_sight_1x", sight.Reticle, sight.Size, null);
                        optic = false;
                    }
                    if (request.Target == QcTarget.Cw25 && optic)
                    {
                        // CW 2.5 binds SWEP.TSGlass = Material("cw2/attachments/lens/rt") directly onto the scope's ocular lens mesh,
                        // and projects the reticle & circular eye-box shadow mask centered in [0..1] UV space.
                        var rtMeshes = SelectCw25PipMeshes(merged, hide, lens, meshMaterials);
                        var rtMaterials = rtMeshes.Select(index => meshMaterials[index]).Where(name => name.Length > 0)
                            .Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(name => name, _ => "rt", StringComparer.OrdinalIgnoreCase);
                        var cwCast = Stage(cast, Path.Combine(staging, className + "_cw.cast"), rtMaterials);
                        var cwPlan = Plan([new ModelPartSpec(cwCast, ModelPartKind.Attachment)]);
                        var cwMerged = Path.Combine(staging, className + "_cw.merged.cast");
                        MayaCastPackage.SaveModel(cwMerged, cwPlan, AnimationConverter.TranslatorFactory);
                        var keepCw = Keep(AttachmentMesh.Body).Concat(rtMeshes).ToHashSet();
                        // VMH's magnifier (j_flip_magnifier) is folded -90° in bind pose; project its RT UVs in its upright 2x pose.
                        Func<System.Numerics.Vector3, System.Numerics.Vector3>? vmhUpright = null;
                        if (cwPlan.Skeleton.Bones.FirstOrDefault(b => string.Equals(b.Name, "j_flip_magnifier", StringComparison.OrdinalIgnoreCase)) is { } flipBone)
                        {
                            var pivot = flipBone.BaseLocalTranslation * Inches;
                            var unflip = System.Numerics.Quaternion.Conjugate(flipBone.BaseLocalRotation);
                            vmhUpright = pos => pivot + System.Numerics.Vector3.Transform(pos - pivot, unflip);
                        }
                        var rtPip = ExtractPipScopeLens(cwMerged, rtMeshes, vmhUpright);
                        Func<string, System.Numerics.Vector3, System.Numerics.Vector2>? rtUv = rtPip is { } rp
                            && MathF.Max(MathF.Abs(rp.UAxis.Y), MathF.Abs(rp.VAxis.Z)) is > 1e-4f and var radius
                            ? (_, pos) =>
                            {
                                var p = vmhUpright is not null ? vmhUpright(pos) : pos;
                                return new System.Numerics.Vector2(
                                    0.5f + (rp.Center.Y - p.Y) / (2f * radius),
                                    0.5f + (p.Z - rp.Center.Z) / (2f * radius));
                            }
                            : null;
                        SmdModelExporter.Save(Path.Combine(output, mesh), cwMerged, cwPlan.Skeleton, Inches, keepMeshes: keepCw, uvOverride: rtUv);
                        bodygroups = Bodygroup("optic", Studio(mesh));
                        extraCdMaterials = ["cw2/attachments/lens/"];
                    }
                    else
                    {
                        // A red dot keeps its lens in the optic bodygroup; an optic moves it to the "lens" bodygroup att_optic swaps.
                        SmdModelExporter.Save(Path.Combine(output, mesh), merged, plan.Skeleton, Inches,
                            keepMeshes: optic ? body : Keep(AttachmentMesh.Body, AttachmentMesh.Lens));
                        bodygroups = Bodygroup("optic", Studio(mesh));
                    }
                    if (optic && request.Target != QcTarget.Cw25)
                    {
                        var lensMesh = $"meshes/{className}_lens.smd";
                        SmdModelExporter.Save(Path.Combine(output, lensMesh), merged, plan.Skeleton, Inches, keepMeshes: lens);
                        bodygroups += Bodygroup("lens", "blank", Studio(lensMesh));
                        lenses.Add(className);
                        // The hide model is stencilled out around the reticle, so its surface is the render-target lens material.
                        var hideMaterials = hide.Select(index => meshMaterials[index]).Where(name => name.Length > 0)
                            .Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(name => name, _ => className + "_lens", StringComparer.OrdinalIgnoreCase);
                        var hideCast = Stage(cast, Path.Combine(staging, className + "_hide.cast"), hideMaterials);
                        var hidePlan = Plan([new ModelPartSpec(hideCast, ModelPartKind.Attachment)]);
                        var hideMerged = Path.Combine(staging, className + "_hide.merged.cast");
                        MayaCastPackage.SaveModel(hideMerged, hidePlan, AnimationConverter.TranslatorFactory);
                        var hideMesh = $"meshes/{className}_hide.smd";
                        SmdModelExporter.Save(Path.Combine(output, hideMesh), hideMerged, hidePlan.Skeleton, Inches, keepMeshes: hide);
                        var hideQc = Path.Combine(output, className + "_hide.qc");
                        File.WriteAllText(hideQc, AttachmentQc(className + "_hide", Bodygroup("hide", Studio(hideMesh)), hidePlan.Skeleton, [], hideMesh, hide: true));
                        qcs.Add(hideQc);
                    }
                    var thermal = token.Contains("therm", StringComparison.Ordinal);
                    // MW Base's hybrid reticle needs the second lens tag; without it the CoD part is a plain optic.
                    var hybridReticle = sight.Base == "att_hybrid_3x" && names.Contains("tag_reticle_attach2")
                        ? ReticleMaterial(request, materials, reticles, "reticle_hybrid_default", log) : "";
                    var reticle = PreviewReticle(request, materials, reticles, stats?.ReticlePreview(token), log)
                        ?? ReticleMaterial(request, materials, reticles, sight.Reticle, log);
                    lua = SightLua(mount, className, AttachmentName(token, stats), sight, optic ? 2 : 1, thermal,
                        reticle, hybridReticle, optic && HideDepth(merged, hide) < 0.25f);
                    // studiomdl numbers materials by first use: the optic bodygroup's, then the lens bodygroup's.
                    var modelMaterials = body.Order().Concat(optic ? lens.Order() : []).Select(index => meshMaterials[index])
                        .Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    // ads_scope_lens* is the visible front glass (checked in game); reticle_ui_stencil sits behind it.
                    var rtIndex = optic ? modelMaterials.FindIndex(name => ScopeLensMaterial().IsMatch(name)) : -1;
                    if (optic && rtIndex < 0)
                        rtIndex = modelMaterials.FindIndex(name => !name.Contains("reticle_ui_stencil", StringComparison.OrdinalIgnoreCase)
                            && lens.Any(index => meshMaterials[index] == name));
                    var eyeLocal = BarrelTags(plan.Skeleton).GetValueOrDefault("tag_reticle_attach").P;
                    arc9 = Arc9SightLua(sight.Base, sight.Size, reticle, eyeLocal, rtIndex, thermal, RtReticleScale(merged));
                    if (request.Target == QcTarget.Cw25)
                    {
                        var lensSet = lens.Count > 0 ? lens : hide;
                        var rtSet = SelectCw25PipMeshes(merged, hide, lens, meshMaterials);
                        var isVmh = plan.Skeleton.Bones.Any(b => string.Equals(b.Name, "j_flip_magnifier", StringComparison.OrdinalIgnoreCase));
                        Func<System.Numerics.Vector3, System.Numerics.Vector3>? vmhUpright2 = null;
                        if (isVmh && plan.Skeleton.Bones.FirstOrDefault(b => string.Equals(b.Name, "j_flip_magnifier", StringComparison.OrdinalIgnoreCase)) is { } fb2)
                        {
                            var pv2 = fb2.BaseLocalTranslation * Inches;
                            var uf2 = System.Numerics.Quaternion.Conjugate(fb2.BaseLocalRotation);
                            vmhUpright2 = pos => pv2 + System.Numerics.Vector3.Transform(pos - pv2, uf2);
                        }
                        // For VMH (1x/2x flip magnifier), extract the 1x stencil aperture from its upright front stencil_outline window.
                        IReadOnlyList<System.Numerics.Vector3> aperture;
                        if (isVmh)
                        {
                            var stencilSet = Enumerable.Range(0, meshMaterials.Length)
                                .Where(i => meshMaterials[i].Equals("stencil_outline", StringComparison.OrdinalIgnoreCase))
                                .ToHashSet();
                            aperture = ExtractLensAperture(merged, stencilSet.Count > 0 ? stencilSet : lensSet);
                        }
                        else
                        {
                            aperture = optic ? [] : ExtractLensAperture(merged, lensSet);
                        }
                        var pip = optic ? ExtractPipScopeLens(merged, rtSet, vmhUpright2) : null;
                        var vmh1xReticle = isVmh ? ReticleMaterial(request, materials, reticles, "reticle_reflex_default2", log) : null;
                        (System.Numerics.Vector3 Pos, float RollDeg, string Reticle, IReadOnlyList<System.Numerics.Vector3> Aperture)? backup = null;
                        var tags = BarrelTags(plan.Skeleton);
                        if (!isVmh && tags.TryGetValue("tag_reticle_attach2", out var ret2) && MathF.Abs(ret2.P.Y) > 0.3f)
                        {
                            float rollDeg = 45f * MathF.Sign(-ret2.P.Y);
                            if (plan.Skeleton.Bones.FirstOrDefault(b => string.Equals(b.Name, "j_front_sight", StringComparison.OrdinalIgnoreCase)) is { } fs)
                            {
                                var e = SmdAnimationExporter.ToEulerXyz(fs.BaseLocalRotation) * (180f / MathF.PI);
                                if (MathF.Abs(e.X) > 10f) rollDeg = e.X;
                            }
                            var cantedRet = ReticleMaterial(request, materials, reticles, "reticle_canted_bluedot", log);
                            var cantedAperture = ExtractLensAperture(merged, lensSet, nearPoint: ret2.P, maxDist: 1.25f);
                            backup = (ret2.P, rollDeg, cantedRet, cantedAperture);
                        }
                        cw25 = Cw25SightLua(mount, className, token, Cw25AttachmentName(token, category, stats), sight.Base, reticle, eyeLocal, aperture, pip, backup, vmh1xReticle);
                    }
                }
                else
                {
                    SmdModelExporter.Save(Path.Combine(output, mesh), merged, plan.Skeleton, Inches, keepMeshes: all);
                    bodygroups = Bodygroup(category == "muzzles" ? "muzzle" : "grip", Studio(mesh));
                    if (category == "muzzles")
                    {
                        // CoD lights the flash on a tag of its own; a muzzle without one still needs the attachment for the flash.
                        var flash = new[] { "tag_flash_silenced", "tag_flash_muzzle" }.FirstOrDefault(names.Contains);
                        if (flash is null) log.Add($"-- {className}: no flash bone, the muzzle attachment sits on {mount}");
                        attachmentLines.Add(AttachmentLine("muzzle", flash ?? mount));
                    }
                    lua = category == "muzzles" ? MuzzleLua(mount, className, token, stats) : GripLua(mount, className, token, stats);
                    arc9 = category != "muzzles" ? ""
                        : "ATT.MuzzleDevice = true\n" + (token.Contains("silencer", StringComparison.Ordinal) ? "ATT.Silencer = true\nATT.MuzzleParticleOverride = \"muzzleflash_suppressed\"\n" : "");
                    if (request.Target == QcTarget.Cw25)
                        cw25 = Cw25AttachmentLua(mount, className, token, category, Cw25AttachmentName(token, category, stats),
                            stats is not null && stats.Knows(token) ? stats.Mods(token) : null);
                }
                // Body and lens materials the converter skips are CoD lens glass: MW Base shades them like attachment_reflex_02_glass.
                foreach (var material in parts.Select((part, index) => (part, index))
                    .Where(item => item.part is AttachmentMesh.Body or AttachmentMesh.Lens or AttachmentMesh.Hide).Select(item => meshMaterials[item.index]))
                    if (material.Length > 0 && !ConvertedMaterial(material) && (request.Target == QcTarget.Cw25 || !MwBaseAttachmentMaterial(material)))
                        glass.Add(material);

                var qc = Path.Combine(output, className + ".qc");
                File.WriteAllText(qc, AttachmentQc(className, bodygroups, plan.Skeleton, attachmentLines, mesh, extraCdMaterials: extraCdMaterials));
                qcs.Add(qc);
                if (modelsOnly) continue;

                var icon = AttachmentIcon(request.IconDirectory, cast, Path.Combine(output, "materials"), $"{AttachmentPackMaterials}/icons/{className}");
                if (icon is not null)
                    lua = IconLine().Replace(lua, $"$0ATTACHMENT.Icon = Material(\"{icon}\")\n", 1);
                else if (request.IconDirectory.Trim().Length > 0) log.Add($"-- {className}: no icon PNG");
                var luaFile = request.Target switch
                {
                    QcTarget.MwBase => Path.Combine(output, "lua", "weapons", "mg_base", "modules", "attachmentss", "cod", category, className + ".lua"),
                    QcTarget.Arc9 => Path.Combine(output, "lua", "arc9", "common", "attachments", className + ".lua"),
                    _ => Path.Combine(output, "lua", "cw", "shared", "attachments", className + ".lua"),
                };
                Directory.CreateDirectory(Path.GetDirectoryName(luaFile)!);
                LuaFile.Write(luaFile, request.Target switch
                {
                    QcTarget.MwBase => lua,
                    QcTarget.Arc9 => Arc9AttachmentLua(mount, className, AttachmentName(token, stats), icon, arc9,
                        stats is not null && stats.Knows(token) ? stats.Mods(token) : null, stats?.Name(token + "_desc")),
                    _ => InsertCw25Icon(cw25, icon),
                });
                luas.Add(luaFile);
            }
            var envStyle = request.Target switch
            {
                QcTarget.Arc9 => VmtEnvmapStyle.Arc9,
                QcTarget.Cw25 => VmtEnvmapStyle.Cw25,
                _ => VmtEnvmapStyle.MwBase,
            };
            log.AddRange(CodMaterialConverter.Convert(staged, materials, AttachmentPackMaterials + "/", envStyle,
                request.MaterialMaxSize, ConvertedMaterial, surfaceGgx: request.SurfaceGgx));
            var glassVmt = request.Target == QcTarget.Cw25 ? Cw25ClearLensVmt : GlassVmt;
            foreach (var material in glass) File.WriteAllText(Path.Combine(materials, material + ".vmt"), glassVmt);
            if (!modelsOnly && request.Target == QcTarget.Arc9) File.WriteAllText(Path.Combine(materials, "arc9_lens_clear.vmt"), Arc9ClearLensVmt);
            if (!modelsOnly && request.Target == QcTarget.MwBase)
                foreach (var lensMaterial in lenses) File.WriteAllText(Path.Combine(materials, lensMaterial + "_lens.vmt"), ScopeLensVmt);
            // Weapons generated next to the pack list its parts in their own customization.lua (AttachmentPackParts).
            if (!modelsOnly && request.Target == QcTarget.Cw25)
            {
                File.WriteAllText(Path.Combine(materials, "stencil_outline.vmt"), Cw25InvisibleStencilVmt);
                var reticleHelper = Path.Combine(output, "lua", "autorun", "cw_cod_reticle_scale.lua");
                Directory.CreateDirectory(Path.GetDirectoryName(reticleHelper)!);
                LuaFile.Write(reticleHelper, Cw25ReticleScaleLua);
                File.WriteAllText(Path.Combine(materials, "digital_lens_idle.vmt"), Cw25DigitalLensIdleVmt);
                var blankMaskVtf = Path.Combine(materials, "reticles", "blank_shadow_mask.vtf");
                Directory.CreateDirectory(Path.GetDirectoryName(blankMaskVtf)!);
                CodMaterialConverter.WriteTransparentVtf(blankMaskVtf);
                File.WriteAllText(Path.ChangeExtension(blankMaskVtf, ".vmt"), Cw25BlankShadowMaskVmt);
                Cw25Runtime.WriteTo(Path.Combine(output, "lua"));
            }
            if (!modelsOnly)
            {
                RemoveOtherAttachmentBase(output, request.Target);
                RemoveOldInjectors(output);
                log.Add($"target: {request.Target}");
                log.Add("weapons: regenerate weapons next to this pack to add its parts to their slots");
            }
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return new(qcs, luas, log);
    }

    // Legacy / switched packs: match our file layout, mount header and model before removing unselected bases.
    private static void RemoveOtherAttachmentBase(string output, QcTarget target)
    {
        var specs = new (QcTarget Base, string RootRel, string FolderRel, Func<string, string, bool> Match)[]
        {
            (QcTarget.MwBase, "lua/weapons", "lua/weapons/mg_base/modules/attachmentss/cod",
                (text, model) => text.Contains($"ATTACHMENT.Model = Model(\"{model}\")", StringComparison.Ordinal)),
            (QcTarget.Arc9, "lua/arc9", "lua/arc9/common/attachments",
                (text, model) => text.Contains($"ATT.Model = \"{model}\"", StringComparison.Ordinal)),
            (QcTarget.Cw25, "lua/cw", "lua/cw/shared/attachments",
                (text, _) => text.Contains("CustomizableWeaponry:registerAttachment(", StringComparison.Ordinal)),
        };
        foreach (var (baseTarget, rootRel, folderRel, match) in specs)
        {
            if (baseTarget == target) continue;
            var root = Path.Combine(output, rootRel.Replace('/', Path.DirectorySeparatorChar));
            var folder = Path.Combine(output, folderRel.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(folder))
                foreach (var file in Directory.GetFiles(folder, "att_cod_*.lua", SearchOption.AllDirectories))
                {
                    var text = File.ReadAllText(file);
                    var model = $"models/{AttachmentPackModels}{Path.GetFileNameWithoutExtension(file)}.mdl";
                    if (text.StartsWith("-- mount: ", StringComparison.Ordinal) && match(text, model)) File.Delete(file);
                }
            if (Directory.Exists(root))
            {
                foreach (var directory in Directory.GetDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(path => path.Length))
                    if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
                if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
            }
        }
        var lens = Path.Combine(output, "materials", AttachmentPackMaterials, "arc9_lens_clear.vmt");
        if (target != QcTarget.Arc9 && File.Exists(lens) && File.ReadAllText(lens) == Arc9ClearLensVmt) File.Delete(lens);
    }

    private enum AttachmentMesh { Body, Lens, Hide, Drop }

    /// <summary>Bone -> MW Base category folder. Anything else (bipod, grenade launcher…) has no MW Base equivalent.</summary>
    private static string? AttachmentCategory(string root) => root.ToLowerInvariant() switch
    {
        "tag_silencer" => "muzzles",
        "tag_grip_attach" or "tag_folding_grip" => "grips",
        "tag_reflex" or "tag_elo" or "tag_holo" or "tag_hybrid" or "tag_acog_2" or "tag_scope" or "tag_thermal" or "tag_phase" or "tag_smart" => "sights",
        _ => null,
    };

    /// <summary>
    /// CoD splits a sight into the housing, the lens MW Base draws the reticle on (weighted to tag_lense / tag_glass_hip2) and the lens shape it
    /// stencils out (tag_lense_hide / tag_glass_ads2). Reflections are CoD's screen-space mirrors and have no Source equivalent.
    /// </summary>
    private static (AttachmentMesh[] Parts, string[] Materials) AttachmentMeshes(string merged)
    {
        var model = CastReader.Load(merged).RootNodes.SelectMany(DescendantsAndSelf).OfType<ModelNode>().Single();
        var bones = (model.Skeleton?.Bones ?? []).Select(bone => bone.Name ?? "").ToArray();
        var parts = new AttachmentMesh[model.Meshes.Length];
        var materials = new string[model.Meshes.Length];
        for (var index = 0; index < model.Meshes.Length; index++)
        {
            var mesh = model.Meshes[index];
            materials[index] = mesh.Material?.Name ?? "";
            if (materials[index].Contains("reflection", StringComparison.OrdinalIgnoreCase)) { parts[index] = AttachmentMesh.Drop; continue; }
            var weighted = WeightedBoneNames(mesh, bones);
            parts[index] = weighted.Contains("tag_lense_hide") || weighted.Contains("tag_glass_ads2") || weighted.Contains("tag_glass_ads") ? AttachmentMesh.Hide
                : weighted.Contains("tag_lense") || weighted.Contains("tag_glass_hip2") || weighted.Contains("tag_glass_hip") || weighted.Contains("tag_scope_stencil") ? AttachmentMesh.Lens
                : AttachmentMesh.Body;
        }
        return (parts, materials);
    }

    private static HashSet<int> SelectCw25PipMeshes(string merged, HashSet<int> hide, HashSet<int> lens, string[] meshMaterials)
    {
        var selected = (hide.Count > 0 ? hide : lens).ToHashSet();
        if (selected.Count <= 1) return selected;

        var nonStencil = selected.Where(i => !meshMaterials[i].Equals("stencil_outline", StringComparison.OrdinalIgnoreCase)).ToHashSet();
        if (nonStencil.Count > 0) selected = nonStencil;
        if (selected.Count <= 1) return selected;

        var model = CastReader.Load(merged).RootNodes.SelectMany(DescendantsAndSelf).OfType<ModelNode>().Single();
        var bones = (model.Skeleton?.Bones ?? []).Select(bone => bone.Name ?? "").ToArray();
        var primary = selected.Where(i =>
        {
            var w = WeightedBoneNames(model.Meshes[i], bones);
            return !w.Contains("j_reddot") && !w.Contains("j_front_sight");
        }).ToHashSet();
        return primary.Count > 0 ? primary : selected;
    }

    /// <summary>Front-to-back extent (CAST units, along x) of the lens-hide meshes: a scope tube, or ~0 for a flat glass.</summary>
    private static float HideDepth(string merged, HashSet<int> hide)
    {
        var model = CastReader.Load(merged).RootNodes.SelectMany(DescendantsAndSelf).OfType<ModelNode>().Single();
        var xs = hide.SelectMany(index => model.Meshes[index].VertexPositionBuffer.Values.Select(position => position.X)).ToArray();
        return xs.Length == 0 ? 0 : xs.Max() - xs.Min();
    }

    /// <summary>
    /// RTScopeReticleScale that makes ARC9's reticle quad cover the CoD reticle_ui_stencil (the glass the reticle is printed on).
    /// ARC9 draws the quad (side 8*scale*ScopeScreenRatio 0.5) 1.5 units past the model's min-x bound, seen from the sight eye
    /// 6 units back; the stencil is h tall at its own x. Equal on-screen size gives scale = h * D * 1.5 / (48 * 0.75 * tan 27°).
    /// </summary>
    // shortcut: fov constant (0.75*tan 27°) fitted to ARC9's 90° RT camera at 16:9; falls back to 0.3 if a sight has no stencil.
    private static float RtReticleScale(string merged)
    {
        var model = CastReader.Load(merged).RootNodes.SelectMany(DescendantsAndSelf).OfType<ModelNode>().Single();
        var stencil = model.Meshes.Where(mesh => mesh.Material?.Name?.Contains("reticle_ui_stencil", StringComparison.OrdinalIgnoreCase) == true)
            .SelectMany(mesh => mesh.VertexPositionBuffer.Values).ToArray();
        if (stencil.Length == 0) return 0.3f;
        var minX = model.Meshes.SelectMany(mesh => mesh.VertexPositionBuffer.Values).Min(position => position.X) * Inches;
        var height = (stencil.Max(p => p.Z) - stencil.Min(p => p.Z)) * Inches;
        var distance = 6 + 1.5f + minX - stencil.Average(p => p.X) * Inches;
        return MathF.Round(height * distance * 1.5f / (48 * 0.75f * MathF.Tan(27 * MathF.PI / 180)), 3);
    }

    private static HashSet<string> WeightedBoneNames(MeshNode mesh, string[] bones)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var indices = mesh.VertexWeightBoneBuffer switch
        {
            CastArrayProperty<byte> values => values.Values.Select(value => (int)value).ToArray(),
            CastArrayProperty<ushort> values => values.Values.Select(value => (int)value).ToArray(),
            CastArrayProperty<uint> values => values.Values.Select(value => checked((int)value)).ToArray(),
            _ => [],
        };
        var weights = mesh.VertexWeightValueBuffer?.Values;
        for (var index = 0; index < indices.Length; index++)
            if ((weights is null || index < weights.Count && weights[index] > 0) && (uint)indices[index] < (uint)bones.Length)
                names.Add(bones[indices[index]]);
        return names;
    }

    private static string Bodygroup(string name, params string[] entries) =>
        $"$bodygroup \"{name}\"\n{{\n" + string.Concat(entries.Select(entry => $"\t{entry}\n")) + "}\n";

    private static string Studio(string mesh) => $"studio \"{mesh}\"";

    private static string AttachmentLine(string name, string bone) => $"$attachment \"{name}\" \"{bone}\" 0 0 0 rotate 0 0 0";

    private static string AttachmentQc(string className, string bodygroups, Skeleton skeleton, IReadOnlyList<string> attachments, string mesh,
        bool hide = false, IEnumerable<string>? extraCdMaterials = null)
    {
        var text = new StringBuilder("// CoD attachment: compiled standalone, bonemerged onto the viewmodel by bone name\n\n");
        text.Append($"$modelname \"{AttachmentPackModels}{className}.mdl\"\n\n// Meshes\n\n").Append(bodygroups);
        text.Append("\n$surfaceprop \"weapon\"\n\n$contents \"solid\"\n\n$illumposition 0 0 0\n\n$mostlyopaque\n\n// Materials\n\n")
            .Append($"$cdmaterials \"{AttachmentPackModels}\"\n")
            // MW Base ships reticle_ui_stencil, stencil_outline and ads_scope_lens_1 there; they are not converted.
            .Append("$cdmaterials \"viper/mw/attachments/\"\n");
        foreach (var dir in extraCdMaterials ?? []) text.Append($"$cdmaterials \"{dir}\"\n");
        text.Append("\n// Weapon Bones\n\n").Append(DefineBones(skeleton, null));
        // Unweighted tags (tag_lense, tag_reticle_attach…) must survive, or MW Base reads an unset matrix for them.
        text.Append("\n// Bonemerge targets\n\n").Append(Bonemerges(skeleton.Bones.Select(bone => bone.Name!).Order(StringComparer.Ordinal)));
        if (attachments.Count > 0) text.Append("\n// Attachments\n\n").Append(string.Concat(attachments.Select(line => line + "\n")));
        // Unmerged copies need an identity root: att_optic draws the _hide model at the optic's bone 0, and ARC9's muzzle proxy
        // (flash source) sits at the slot. "rotate -90" cancels studiomdl's default +90° sequence yaw; bonemerged parts ignore it.
        text.Append($"\n// Sequences\n\n$sequence \"idle\" \"{mesh}\" fps 30 rotate -90\n");
        return text.ToString();
    }

    // MW Base magnification per CoD token. att_sight_1x is a red dot (reticle only); att_optic_* adds the lens bodygroup
    // and the _hide model. Hybrids without tag_reticle_attach2 stay plain optics.
    private static (string Base, string Reticle, int Size, int? Parallax) AttachmentSight(string token)
    {
        if (token.Contains("vr_rifle_scope", StringComparison.OrdinalIgnoreCase)) return ("att_sight_1x", "reticle_elo_default", 900, null);
        if (token.Contains("phase", StringComparison.OrdinalIgnoreCase) || token.Contains("pellet", StringComparison.OrdinalIgnoreCase)) return ("att_sight_1x", "reticle_reflex_default2", 900, null);
        if (token.Contains("therm", StringComparison.OrdinalIgnoreCase)) return ("att_optic_4x", "hud_reticle_thermal", 700, 650);
        if (token.Contains("vmh", StringComparison.OrdinalIgnoreCase) || token.Contains("hybrid", StringComparison.OrdinalIgnoreCase)) return ("att_hybrid_3x", "hud_reticle_acog_d", 600, 600);
        if (token.Contains("shotgun_sniper", StringComparison.OrdinalIgnoreCase) || token.Contains("longshot", StringComparison.OrdinalIgnoreCase)) return ("att_optic_4x", "hud_reticle_proteus", 700, 600);
        if (token.Contains("m200", StringComparison.OrdinalIgnoreCase) || token.Contains("cheytac", StringComparison.OrdinalIgnoreCase)) return ("att_optic_10x", "hud_reticle_sniper_intervention", 750, 600);
        if (token.Contains("kbs", StringComparison.OrdinalIgnoreCase)) return ("att_optic_10x", "hud_reticle_kbs_sniper_common", 750, 600);
        if (token.Contains("m8", StringComparison.OrdinalIgnoreCase) && token.Contains("scope", StringComparison.OrdinalIgnoreCase)) return ("att_optic_4x", "hud_reticle_m8_sniper", 700, 600);
        if (token.Contains("dbl50", StringComparison.OrdinalIgnoreCase) || token.Contains("ba50", StringComparison.OrdinalIgnoreCase)) return ("att_optic_10x", "hud_reticle_snpr_ba50cal", 750, 600);
        if (token.Contains("udm45", StringComparison.OrdinalIgnoreCase) && token.Contains("scope", StringComparison.OrdinalIgnoreCase)) return ("att_optic_4x", "hud_reticle_udm45epic", 700, 600);
        if (token.Contains("m1", StringComparison.OrdinalIgnoreCase) && token.Contains("scope", StringComparison.OrdinalIgnoreCase)) return ("att_optic_4x", "hud_reticle_sniper_intervention", 700, 600);
        if (SniperSightTokens.Any(word => token.Contains(word, StringComparison.OrdinalIgnoreCase))) return ("att_optic_10x", "hud_reticle_sniper_intervention", 750, 600);
        if (token.Contains("fourx", StringComparison.OrdinalIgnoreCase) || token.Contains("acog", StringComparison.OrdinalIgnoreCase) || token.Contains("scope", StringComparison.OrdinalIgnoreCase)) return ("att_optic_4x", "reticle_acog_default2", 700, 700);
        if (token.Contains("twofivex", StringComparison.OrdinalIgnoreCase)) return ("att_optic_2x", "reticle_holo_default", 1000, 800);
        if (token.Contains("holo", StringComparison.OrdinalIgnoreCase)) return ("att_sight_1x", "reticle_holo_default2", 400, null);
        if (token.Contains("elo", StringComparison.OrdinalIgnoreCase)) return ("att_sight_1x", "reticle_elo_default", 900, null);
        return ("att_sight_1x", "reticle_reflex_default2", 950, null);
    }

    // FLIR block copied from ARC9-COD2019 mw19_defaultscopes.lua (its thermal scope).
    // shortcut: therm reticle scale 0.3 was tuned in game on twofivextherm01 only.
    private const string Arc9Flir = """
        ATT.RTScopeFLIR = true
        ATT.RTScopeFLIRSolid = false
        ATT.RTScopeFLIRCCCold = {
            ["$pp_colour_addr"] = 0, ["$pp_colour_addg"] = 0, ["$pp_colour_addb"] = 0,
            ["$pp_colour_brightness"] = 0.1, ["$pp_colour_contrast"] = 0.7, ["$pp_colour_colour"] = 0.1,
            ["$pp_colour_mulr"] = 0, ["$pp_colour_mulg"] = 0, ["$pp_colour_mulb"] = 0
        }
        ATT.RTScopeFLIRCCHot = {
            ["$pp_colour_addr"] = 1, ["$pp_colour_addg"] = 1, ["$pp_colour_addb"] = 1,
            ["$pp_colour_brightness"] = -0.59, ["$pp_colour_contrast"] = 1, ["$pp_colour_colour"] = 0,
            ["$pp_colour_mulr"] = 0, ["$pp_colour_mulg"] = 0, ["$pp_colour_mulb"] = 0
        }
        """;

    private static readonly string[] SniperSightTokens = ["scope_vz", "scope_rf", "scopenvg", "scopetherm", "xl"];

    private static string SightLua(string mount, string className, string display, (string Base, string Reticle, int Size, int? Parallax) sight,
        int index, bool thermal, string reticle, string hybridReticle, bool flatLens = false)
    {
        var text = new StringBuilder($"-- mount: {mount}\n-- shortcut: reticle/magnification picked from the CoD file name, edit per sight\n");
        text.Append($"ATTACHMENT.Base = \"{sight.Base}\"\nATTACHMENT.Name = \"{display}\"\n");
        text.Append($"ATTACHMENT.Model = Model(\"models/{AttachmentPackModels}{className}.mdl\")\n");
        text.Append($"ATTACHMENT.Bodygroups = {{\n    [\"tag_sight\"] = {index},\n    [\"tag_rail\"] = 1,\n    [\"sight\"] = {index}\n}}\n");
        text.Append($"ATTACHMENT.AttachmentBodygroups = {{\n    [\"tag_sight\"] = {index},\n    [\"tag_rail\"] = 1,\n    [\"sight\"] = {index}\n}}\n");
        if (sight.Parallax is { } parallax)
            text.Append($"ATTACHMENT.Optic = {{\n    LensHideMaterial = Material(\"{AttachmentPackMaterials}/{className}_lens\"),\n"
                + $"    HideModel = Model(\"models/{AttachmentPackModels}{className}_hide.mdl\"),\n"
                + $"    LensBodygroup = \"lens\",\n    FOV = 7,\n    ParallaxSize = {parallax},\n    Thermal = {(thermal ? "true" : "false")}"
                + (thermal ? ",\n    ThermalBackgroundColor = Color(50, 100, 75, 223),\n    ThermalBodiesColor = Color(250, 250, 0, 150)" : "")
                + "\n}\n");
        text.Append($"ATTACHMENT.Reticle = {{\n    Material = Material(\"{reticle}\"),\n    Size = {sight.Size},\n"
            + "    Color = Color(255, 255, 255, 255),\n    Attachment = \"reticle\"\n}\n");
        // att_optic's parallax ring imitates a scope tube; a flat projected glass (lens-hide 0 deep) has none, so the ring
        // only blacks out the edge of the window.
        if (flatLens) text.Append("\nfunction ATTACHMENT:DrawParallax() end\n");
        if (hybridReticle.Length > 0)
            text.Append($"ATTACHMENT.ReticleHybrid = {{\n    Material = Material(\"{hybridReticle}\"),\n    Size = 110,\n"
                + "    Color = Color(255, 255, 255, 255),\n    Attachment = \"reticle2\"\n}\n");
        return text.ToString();
    }

    /// <summary>ARC9 attachment of a pack part: the att_cod_*.mdl bonemerged onto the weapon's mount tag (both share the CoD bone names).</summary>
    private static string Arc9AttachmentLua(string mount, string className, string display, string? icon, string extra,
        IReadOnlyDictionary<string, float>? mods, string? description) =>
        $"-- mount: {mount}\n" +
        $"ATT.PrintName = \"{display}\"\n" +
        $"ATT.CompactName = \"{display}\"\n" +
        (icon is null ? "" : $"ATT.Icon = Material(\"{icon}\")\n") +
        $"ATT.Description = \"{MwBaseLua.LuaString(description ?? "")}\"\n" +
        "ATT.AutoStats = true\n" +
        "ATT.Free = true\n" +
        "ATT.MenuCategory = \"ARC9 - COD20\"\n" +
        $"ATT.Category = \"cod_{mount}\"\n" +
        $"ATT.Model = \"models/{AttachmentPackModels}{className}.mdl\"\n" +
        "ATT.BoneMerge = true\n" +
        extra + Arc9Lua.StatLines(mods);

    /// <summary>
    /// ARC9 sight of a pack part. The eye lines up with tag_reticle_attach (mount space, inches: X forward, Y left, Z up);
    /// GenerateAutoSight subtracts Pos along the tag's right/forward/up, hence (Y, distance, -Z).
    /// Red dots draw a holosight; optics (rtIndex >= 0) paint the scope render target on that model material, like COD2019.
    /// </summary>
    private static string Arc9SightLua(string baseClass, int size, string reticle, System.Numerics.Vector3 eye, int rtIndex, bool thermal, float reticleScale)
    {
        static string N(float value) => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        var magnification = baseClass switch { "att_optic_2x" => 2, "att_hybrid_3x" => 3, "att_optic_4x" => 4, "att_optic_10x" => 10, _ => 1.15f };
        // shortcut: eye distance 6 is a guess; HoloSightSize = 0.4 x MW Base reticle size was tuned in game on reflex03 only.
        var sights = $$"""

            ATT.Sights = {
                {
                    Pos = Vector({{N(eye.Y)}}, 6, {{N(-eye.Z)}}),
                    Ang = Angle(0, 0, 0),
                    Magnification = 1.15,
                    ViewModelFOV = 54,
                },
            }

            """;
        var scope = rtIndex < 0
            ? $$"""
                ATT.HoloSight = true
                ATT.HoloSightReticle = Material("{{reticle}}")
                ATT.HoloSightSize = {{(int)Math.Round(size * 0.4)}}
                ATT.HoloSightColorable = false

                """
            : $$"""
                ATT.RTScope = true
                ATT.RTScopeSubmatIndex = {{rtIndex}}
                ATT.RTScopeMagnification = {{N(magnification)}}
                ATT.RTScopeReticle = Material("{{reticle}}", "mips smooth")
                ATT.RTScopeReticleScale = {{N(reticleScale)}}
                ATT.RTScopeColorable = false
                ATT.ScopeScreenRatio = 0.5{{(thermal ? "\n" + Arc9Flir : "")}}

                -- The "lens" bodygroup (blank by default for MW Base's att_optic) carries the scope glass.
                ATT.ModelBodygroups = "01"

                """;
        // The other lens surfaces use MW Base materials (env_cubemap glass) that ARC9 cannot shade: draw them clear.
        return sights + scope + $$"""
            ATT.DrawFunc = function(swep, model, wm)
                if model.CodLensClear then return end

                model.CodLensClear = true

                for index, material in ipairs(model:GetMaterials()) do
                    local isLens = string.find(material, "lens", 1, true)
                        or string.find(material, "glas", 1, true)
                        or string.find(material, "reticle_ui_stencil", 1, true)

                    if isLens{{(rtIndex < 0 ? "" : $" and index - 1 ~= {rtIndex}")}} then
                        model:SetSubMaterial(index - 1, "{{AttachmentPackMaterials}}/arc9_lens_clear")
                    end
                end
            end

            """;
    }

    /// <summary>COD20 stat lines of a shared part (jup_grip_vert_01), or null when the data has no entry for it.</summary>
    private static string? CodStatLines(Cod20Stats? cod, string token) =>
        cod is not null && cod.Knows(token) ? string.Join('\n', Cod20Stats.StatLines(cod.Mods(token)).Select(line => "    " + line)) : null;

    private static string MuzzleLua(string mount, string className, string token, Cod20Stats? cod)
    {
        var (baseClass, stats) = MuzzleStats(token);
        // Suppressors still need doSuppressorStats for the sound/flash swap.
        if (CodStatLines(cod, token) is { } codLines)
            stats = string.Join('\n', new[] { codLines, baseClass == "att_suppressor" ? "    weapon:doSuppressorStats()" : "" }.Where(line => line.Length > 0));
        var text = new StringBuilder($"-- mount: {mount}\nATTACHMENT.Base = \"{baseClass}\"\nATTACHMENT.Name = \"{AttachmentName(token, cod)}\"\n");
        text.Append($"ATTACHMENT.Model = Model(\"models/{AttachmentPackModels}{className}.mdl\")\n");
        // Like the official muzzle devices: attach to whichever barrel is fitted, flash follows the muzzle attachment.
        text.Append("ATTACHMENT.BonemergeToCategory = {\"Barrels\"}\n").Append(MuzzleBodygroups);
        if (stats.Length == 0) return text.ToString();
        return text.Append(StatsPrefix).Append(stats).Append("\nend\n").ToString();
    }

    private static string GripLua(string mount, string className, string token, Cod20Stats? cod)
    {
        var text = new StringBuilder($"-- mount: {mount}\nATTACHMENT.Base = \"att_grip\"\nATTACHMENT.Name = \"{AttachmentName(token, cod)}\"\n");
        text.Append($"ATTACHMENT.Model = Model(\"models/{AttachmentPackModels}{className}.mdl\")\n");
        var angled = token.Contains("angled", StringComparison.Ordinal);
        var stats = CodStatLines(cod, token) is { } codLines
            ? codLines + (angled ? "" : "\n    weapon.HoldType = \"RifleWithVerticalGrip\"")
            : angled ? AngledGripStats : VerticalGripStats;
        text.Append(StatsPrefix).Append(stats).Append("\nend\n");
        return text.ToString();
    }

    // Stats numbers are copied from the official MW Base parts (muzzles/*, grips/*), picked by the CoD device name.
    private static (string Base, string Stats) MuzzleStats(string token)
    {
        if (token.Contains("silencer", StringComparison.Ordinal)) return ("att_suppressor", SilencerStats);
        if (token.Contains("comp", StringComparison.Ordinal)) return ("att_muzzle", CompensatorStats);
        if (token.Contains("brake", StringComparison.Ordinal)) return ("att_muzzle", BrakeStats);
        if (token.Contains("breacher", StringComparison.Ordinal)) return ("att_muzzle", BreacherStats);
        if (token.Contains("flash", StringComparison.Ordinal)) return ("att_muzzle", FlashHiderStats);
        return ("att_muzzle", "");
    }

    private static string Cw25AttachmentName(string token, string category, Cod20Stats? cod)
    {
        if (cod?.Name(token) is { Length: > 0 } localized)
            return localized.Replace("\\", "\\\\").Replace("\"", "\\\"");

        var t = token.ToLowerInvariant();
        if (t.StartsWith("reflex", StringComparison.Ordinal)) return "Reflex Sight";
        if (t.Contains("elo", StringComparison.Ordinal)) return "ELO Sight";
        if (t.Contains("acog", StringComparison.Ordinal)) return "Scout Optic";
        if (t.Contains("vmh", StringComparison.Ordinal)) return "VMC Optic";
        if (t.Contains("thermal", StringComparison.Ordinal)) return "Thermal Sight";
        if (t.Contains("phase", StringComparison.Ordinal)) return "Trojan Sight";
        if (t.Contains("pellet", StringComparison.Ordinal)) return "Smart Shot";
        if (t.Contains("vr_rifle_scope", StringComparison.Ordinal)) return "X-Eon Sight";
        if (t.Contains("m1_legendary_scope", StringComparison.Ordinal)) return "M1 Scope";
        if (t.Contains("scope", StringComparison.Ordinal)) return "Marksman Scope";
        if (category == "muzzles" && (t.Contains("suppressor", StringComparison.Ordinal) || t.Contains("silencer", StringComparison.Ordinal)))
            return "Suppressor";
        if (category == "grips" && t.Contains("grip", StringComparison.Ordinal))
            return "Foregrip";
        return AttachmentName(token, cod);
    }

    /// <summary>CoD's display name ("Caucasus Reflex Sight") when the COD20 strings know it, else the token's words (JUP REFLEX02).</summary>
    private static string AttachmentName(string token, Cod20Stats? cod = null) =>
        cod?.Name(token)?.Replace("\\", "\\\\").Replace("\"", "\\\"")
        ?? string.Join(' ', token.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(word => word.ToUpperInvariant()));

    /// <summary>
    /// MW Base ships these under viper/mw/attachments, so they are neither converted nor copied: reticle_ui_stencil and
    /// ads_scope_lens_1 are the lens the optic renders through, stencil_outline its shadow.
    /// </summary>
    private static bool MwBaseAttachmentMaterial(string name) =>
        name.Equals("reticle_ui_stencil", StringComparison.OrdinalIgnoreCase)
        || name.Equals("stencil_outline", StringComparison.OrdinalIgnoreCase)
        || name.Equals("ads_scope_lens_1", StringComparison.OrdinalIgnoreCase);

    /// <summary>Materials the PBR converter turns into phong VTFs; CoD lens/glass/internal-reticle meshes get clear no-draw glass VMT instead.</summary>
    private static bool ConvertedMaterial(string name) =>
        !MwBaseAttachmentMaterial(name)
        && !name.Contains("lens", StringComparison.OrdinalIgnoreCase)
        && !name.Contains("glass", StringComparison.OrdinalIgnoreCase)
        && !name.Contains("reticle", StringComparison.OrdinalIgnoreCase);

    /// <summary>MW Base reticle materials that exist as VMTs under viper/mw/reticles.</summary>
    private static readonly HashSet<string> MwBaseReticles = new(StringComparer.OrdinalIgnoreCase)
    {
        "reticle_acog_default", "reticle_acog_default2", "reticle_holo_default", "reticle_holo_default2",
        "reticle_reflex_default2", "reticle_thermal_default", "reticle_vzscope_default",
    };

    /// <summary>
    /// CoD UI icon of an attachment CAST — jup_icon_attachment_&lt;token&gt;_000 (MW3) or icon_attachment_&lt;token&gt;_v0 (MW2019),
    /// token also tried without jup_ and _tall/_pstl — written as an MW Base icon VMT+VTF. Null when the folder has none.
    /// </summary>
    /// <summary>
    /// The weapon's CoD icon (saluki images/icon_weapon/icon_weapon_&lt;weapon&gt;_mp.png, beside the attachment icon folder) as
    /// MW Base's two VGUI icons: vgui/entities/mg_&lt;weapon&gt; (spawn menu, 512 square) and vgui/spawnicons/icon_cac_mg_&lt;weapon&gt;
    /// (weapon selection, 1024x512). False when there is no icon folder or PNG.
    /// </summary>
    private static bool WeaponIcon(string iconDirectory, string weaponName, string codName, string materialsRoot, List<string> notes, bool arc9 = false)
    {
        if (iconDirectory.Trim().Length == 0) return false;
        var folder = Path.TrimEndingDirectorySeparator(iconDirectory.Trim());
        var png = CodFolders.Find(CodFolders.WithNeighbours(folder, "icon_weapon"),
            new[] { weaponName, codName }.SelectMany(name => new[] { $"icon_weapon_{name}_mp", $"icon_weapon_{name}" }), ".png");
        notes.Add(png is null ? $"weapon icon: no icon_weapon_{codName}_mp.png in {folder} or its sibling icon_weapon" : "weapon icon: " + Path.GetFileName(png));
        if (png is null) return false;
        if (arc9)
        {
            // ARC9 draws Material("entities/<class>.png") square for both the spawn menu and weapon selection.
            var entity = Path.Combine(materialsRoot, "entities", "arc9_" + MwBaseLua.Identifier(weaponName) + ".png");
            Directory.CreateDirectory(Path.GetDirectoryName(entity)!);
            CodMaterialConverter.WriteIconPng(png, entity, 512, 512);
            return true;
        }
        var swep = "mg_" + MwBaseLua.Identifier(weaponName);
        foreach (var (material, width, height) in new[] { ($"vgui/entities/{swep}", 512, 512), ($"vgui/spawnicons/icon_cac_{swep}", 1024, 512) })
        {
            var vtf = Path.Combine(materialsRoot, material.Replace('/', Path.DirectorySeparatorChar) + ".vtf");
            Directory.CreateDirectory(Path.GetDirectoryName(vtf)!);
            CodMaterialConverter.WriteIconVtf(png, vtf, width, height);
            File.WriteAllText(Path.ChangeExtension(vtf, ".vmt"),
                $"\"UnlitGeneric\"\n{{\n\t\"$basetexture\" \"{material}\"\n\t\"$nolod\" 1\n\t\"$vertexalpha\" 1\n\t\"$vertexcolor\" 1\n\t\"$translucent\" \"1\"\n}}\n");
        }
        return true;
    }

    internal static string? AttachmentIcon(string iconDirectory, string castPath, string materialsRoot, string materialPath)
    {
        if (iconDirectory.Trim().Length == 0) return null;
        var stem = Path.GetFileNameWithoutExtension(castPath);
        var token = AttachmentToken(stem).ToLowerInvariant();
        var exact = ViewModelAttachmentPrefix().Replace(LodSuffix().Replace(stem, ""), "").ToLowerInvariant();
        var candidates = new[] { exact, token, MountVariantSuffix().Replace(token, "") }
            .Distinct(StringComparer.Ordinal).SelectMany(name => CodFolders.WithoutGame(name) is var bare && bare != name ? new[] { bare, name } : [name])
            .SelectMany(name => new[] { "_000", "_v0", "" }.SelectMany(suffix => CodFolders.GamePrefixes.Select(game => $"{game}_icon_attachment_{name}{suffix}")
                .Append($"icon_attachment_{name}{suffix}")))
            .Concat(Iw7SlotIconCandidates(token))
            .Distinct(StringComparer.Ordinal);
        var png = CodFolders.Find(CodFolders.WithNeighbours(iconDirectory, "icon_attachment").Concat(CodFolders.WithNeighbours(iconDirectory, "images")),
            candidates, ".png");
        if (png is null) return null;
        return WriteUiIconMaterial(png, materialsRoot, materialPath);
    }

    private static IEnumerable<string> Iw7SlotIconCandidates(string token)
    {
        if (token.Contains("acog", StringComparison.OrdinalIgnoreCase)) yield return "attachment_icon_slot_acog";
        if (token.Contains("elo", StringComparison.OrdinalIgnoreCase)) yield return "attachment_icon_slot_elosight";
        if (token.Contains("reflex", StringComparison.OrdinalIgnoreCase)) yield return "attachment_icon_slot_reflex";
        if (token.Contains("hybrid", StringComparison.OrdinalIgnoreCase) || token.Contains("vmh", StringComparison.OrdinalIgnoreCase)) yield return "attachment_icon_slot_vmh";
        if (token.Contains("therm", StringComparison.OrdinalIgnoreCase)) yield return "attachment_icon_slot_thermal";
        if (token.Contains("phase", StringComparison.OrdinalIgnoreCase) || token.Contains("trojan", StringComparison.OrdinalIgnoreCase)) yield return "attachment_icon_slot_trojan";
        if (token.Contains("variable", StringComparison.OrdinalIgnoreCase) || token.Contains("vzscope", StringComparison.OrdinalIgnoreCase)) yield return "attachment_icon_slot_variablescope";
        if (token.Contains("track", StringComparison.OrdinalIgnoreCase)) yield return "attachment_icon_slot_tracklechip";
        if (token.Contains("grip", StringComparison.OrdinalIgnoreCase)) yield return "attachment_icon_slot_foregrip";
        if (token.Contains("suppressor", StringComparison.OrdinalIgnoreCase) || token.Contains("silencer", StringComparison.OrdinalIgnoreCase))
        {
            yield return "attachment_icon_slot_supressor";
            yield return "attachment_icon_slot_supressore";
        }
    }

    internal static string WriteUiIconMaterial(string png, string materialsRoot, string materialPath)
    {
        var vtf = Path.Combine(materialsRoot, materialPath.Replace('/', Path.DirectorySeparatorChar) + ".vtf");
        Directory.CreateDirectory(Path.GetDirectoryName(vtf)!);
        CodMaterialConverter.WriteReticleVtf(png, vtf, 256);
        File.WriteAllText(Path.ChangeExtension(vtf, ".vmt"),
            $"\"UnlitGeneric\"\n{{\n\t\"$basetexture\" \"{materialPath}\"\n\t\"$nolod\" 1\n\t\"$nomip\" 1\n\t\"$vertexalpha\" 1\n\t\"$vertexcolor\" 1\n\t\"$translucent\" 1\n}}\n");
        return materialPath;
    }

    internal static (string? SelectIcon, Dictionary<string, string> SlotIcons) Cw25Icons(
        string iconDirectory, string weaponName, string codName, string? codStatsName, string materialsRoot, string weaponMaterialsPrefix, List<string> notes)
    {
        var slotIcons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (iconDirectory.Trim().Length == 0) return (null, slotIcons);
        var folder = Path.TrimEndingDirectorySeparator(iconDirectory.Trim());
        var roots = CodFolders.WithNeighbours(folder, "icon_weapon")
            .Concat(CodFolders.WithNeighbours(folder, "icon_attachment"))
            .Concat(CodFolders.WithNeighbours(folder, "images"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        // Derive short weapon tokens (e.g. iw7_m4_mp -> m4, iw7_nv4 -> nv4) for render_weapon_slot_* and hud_icon_weapon_*.
        var tokens = new List<string> { weaponName, codName };
        if (!string.IsNullOrWhiteSpace(codStatsName))
        {
            var s = codStatsName.Trim();
            tokens.Add(s);
            var stripped = Regex.Replace(s, "^(iw7|iw8|iw9|jup|t8|t9)_|_mp$", "", RegexOptions.IgnoreCase);
            if (stripped.Length > 0) tokens.Add(stripped);
        }
        foreach (var t in tokens.ToArray())
        {
            var bare = CodFolders.WithoutGame(t);
            if (bare != t) tokens.Add(bare);
        }
        var uniqueTokens = tokens.Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        var renderCandidates = uniqueTokens.SelectMany(n => new[]
        {
            $"render_weapon_slot_{n}_mp", $"render_weapon_slot_{n}", $"icon_weapon_{n}_mp", $"icon_weapon_{n}", $"hud_icon_weapon_{n}"
        }).Distinct(StringComparer.OrdinalIgnoreCase);
        var hudCandidates = uniqueTokens.SelectMany(n => new[]
        {
            $"hud_icon_weapon_{n}", $"render_weapon_slot_{n}_mp", $"icon_weapon_{n}_mp", $"icon_weapon_{n}"
        }).Distinct(StringComparer.OrdinalIgnoreCase);

        var renderPng = CodFolders.Find(roots, renderCandidates, ".png");
        var hudPng = CodFolders.Find(roots, hudCandidates, ".png") ?? renderPng;
        var cwId = "cw_" + MwBaseLua.Identifier(weaponName);
        string? selectIconMat = null;

        if (renderPng is not null)
        {
            var entityPng = Path.Combine(materialsRoot, "entities", cwId + ".png");
            CodMaterialConverter.WriteIconPng(renderPng, entityPng, 512, 512);
            notes.Add("CW 2.5 spawnmenu icon: " + Path.GetFileName(renderPng));
        }
        if (hudPng is not null)
        {
            selectIconMat = $"vgui/weaponicons/{cwId}";
            var hudVtf = Path.Combine(materialsRoot, selectIconMat.Replace('/', Path.DirectorySeparatorChar) + ".vtf");
            Directory.CreateDirectory(Path.GetDirectoryName(hudVtf)!);
            CodMaterialConverter.WriteIconVtf(hudPng, hudVtf, 256, 128);
            File.WriteAllText(Path.ChangeExtension(hudVtf, ".vmt"),
                $"\"UnlitGeneric\"\n{{\n\t\"$basetexture\" \"{selectIconMat}\"\n\t\"$nolod\" 1\n\t\"$vertexalpha\" 1\n\t\"$vertexcolor\" 1\n\t\"$translucent\" 1\n}}\n");
            notes.Add("CW 2.5 HUD/killicon: " + Path.GetFileName(hudPng));
        }

        var prefix = weaponMaterialsPrefix.TrimEnd('/') + "/icons";
        (string Key, string[] Files)[] builtInSlots =
        [
            ("rail_cover", ["attachment_icon_slot_advanced", "attachment_icon_slot_stock"]),
            ("laser", ["attachment_icon_slot_lasersight"]),
            ("fmj", ["attachment_icon_slot_armorpiercing"]),
            ("hollowpoint", ["attachment_icon_slot_highcaliber"]),
            ("highcal", ["attachment_icon_slot_highcaliber"]),
            ("reflect", ["attachment_icon_slot_ricochet"]),
            ("dexterity", ["icon_perk_slot_dexterity"]),
            ("quickdraw", ["attachment_icon_slot_quickdraw", "icon_perks_quickdraw"]),
            ("extmag", ["attachment_icon_slot_extendedmags"]),
            ("fusion", ["attachment_icon_slot_recharge", "attachment_icon_slot_extendedmags"]),
            ("rifled", ["attachment_icon_slot_riflebarrel"]),
            ("particleamp", ["attachment_icon_slot_particleboost", "attachment_icon_slot_riflebarrel"]),
            ("stock", ["attachment_icon_slot_stock"]),
            ("rof", ["attachment_icon_slot_overload", "attachment_icon_slot_automaticfire"]),
            ("grip", ["attachment_icon_slot_foregrip"]),
            ("cpu", ["attachment_icon_slot_ballisticcpu"]),
            ("autofire", ["attachment_icon_slot_automaticfire"]),
            ("overclock", ["icon_perk_slot_overclock", "attachment_icon_slot_overload"]),
            ("marksman", ["icon_perk_slot_marksman"]),
            ("akimbo", ["attachment_icon_slot_akimbo"]),
        ];
        foreach (var (key, files) in builtInSlots)
        {
            if (CodFolders.Find(roots, files, ".png") is { } slotPng)
                slotIcons[key] = WriteUiIconMaterial(slotPng, materialsRoot, $"{prefix}/{key}");
        }
        return (selectIconMat, slotIcons);
    }

    /// <summary>
    /// The sight's own CoD reticle: its menu preview PNG (cod20_weapons.json attachment_reticles), looked up in the reticle
    /// folder, then saluki's sibling images/reticle_composed (crisp, built from the LUI widgets by
    /// cod20_dump/tools/lj/compose_reticles.py), then images/reticle_preview. Null when the data or the PNG is missing.
    /// </summary>
    private static string? PreviewReticle(MwAttachmentPackRequest request, string materials, Dictionary<string, string> written, string? preview, List<string> log)
    {
        if (preview is null || request.ReticleDirectory.Trim().Length == 0) return null;
        if (written.TryGetValue(preview, out var known)) return known;
        // Composed reticles first (crisp), then saluki's previews, then anything else under the picked folder.
        var folder = request.ReticleDirectory;
        var png = CodFolders.Find(CodFolders.WithNeighbours(folder, "reticle_composed").Skip(1)
            .Concat(CodFolders.WithNeighbours(folder, "reticle_preview").Skip(1)).Append(folder.Trim()), [preview], ".png");
        if (png is null)
        {
            log.Add($"-- reticle {preview}: no preview PNG, falling back to a generic reticle");
            return null;
        }
        var vtf = Path.Combine(materials, "reticles", preview + ".vtf");
        Directory.CreateDirectory(Path.GetDirectoryName(vtf)!);
        CodMaterialConverter.WriteReticlePreviewVtf(png, vtf, request.MaterialMaxSize);
        // Not additive: scope marks are black.
        File.WriteAllText(Path.ChangeExtension(vtf, ".vmt"),
            $"\"UnlitGeneric\"\n{{\n\t\"$basetexture\"\t\"{AttachmentPackMaterials}/reticles/{preview}\"\n\t\"$translucent\"\t\"1\"\n\t\"$ignorez\"\t\"1\"\n}}\n");
        return written[preview] = $"{AttachmentPackMaterials}/reticles/{preview}";
    }

    /// <summary>
    /// Square side (px) of each reticle texture as IW7 authored it. IW7 draws scope reticles as LUI widgets at their texture's
    /// own size on a 1280x720 canvas, so this is their on-screen size at 720p; the CW 2.5 RT scales them against the lens
    /// on screen (CodIW7Reticle.Side) instead of stretching every reticle across the whole lens.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> ReticleNativeSide = new(StringComparer.OrdinalIgnoreCase);

    private static (int W, int H)? PngSize(string png)
    {
        try
        {
            using var stream = File.OpenRead(png);
            var header = new byte[24];
            if (stream.Read(header, 0, 24) < 24 || header[1] != (byte)'P' || header[2] != (byte)'N' || header[3] != (byte)'G') return null;
            static int Be(byte[] b, int o) => (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];
            return (Be(header, 16), Be(header, 20));
        }
        catch (IOException) { return null; }
    }

    /// <summary>A reticle PNG from the saluki export when there is one, else a generated/MW Base reticle material for that name.</summary>
    private static string ReticleMaterial(MwAttachmentPackRequest request, string materials, Dictionary<string, string> written, string name, List<string> log)
    {
        if (written.TryGetValue(name, out var known)) return known;
        var retDir = Path.TrimEndingDirectorySeparator(request.ReticleDirectory.Trim());
        var png = "";
        if (retDir.Length > 0)
        {
            var rawSibling = Path.GetDirectoryName(retDir) is { Length: > 0 } parent
                ? Path.Combine(parent, "iw7_reticle_raw", "images")
                : "";
            var searchRoots = CodFolders.WithNeighbours(retDir, "reticle")
                .Concat(CodFolders.WithNeighbours(retDir, "reticles"))
                .Concat(rawSibling.Length > 0 && Directory.Exists(rawSibling) ? new[] { rawSibling } : [])
                .Distinct(StringComparer.OrdinalIgnoreCase);
            var candidates = new List<string> { name };
            if (name.Equals("hud_outlined_dot_reticle", StringComparison.OrdinalIgnoreCase))
                candidates.Add("reticle_elo_default");
            else if (name.StartsWith("hud_reticle_", StringComparison.OrdinalIgnoreCase))
                candidates.Add("reticle_acog_default2");
            png = CodFolders.Find(searchRoots, candidates, ".png") ?? "";
        }

        var isPipScopeReticle = request.Target == QcTarget.Cw25
            && (name.Contains("acog", StringComparison.OrdinalIgnoreCase)
                || name.Contains("scope", StringComparison.OrdinalIgnoreCase)
                || name.Contains("thermal", StringComparison.OrdinalIgnoreCase)
                || name.Contains("sniper", StringComparison.OrdinalIgnoreCase)
                || name.Contains("snpr", StringComparison.OrdinalIgnoreCase)
                || name.Contains("m8", StringComparison.OrdinalIgnoreCase)
                || name.Contains("udm", StringComparison.OrdinalIgnoreCase)
                || name.Contains("proteus", StringComparison.OrdinalIgnoreCase));

        string path;
        if (png.Length > 0 && File.Exists(png))
        {
            var vtf = Path.Combine(materials, "reticles", name + ".vtf");
            Directory.CreateDirectory(Path.GetDirectoryName(vtf)!);
            CodMaterialConverter.WriteReticleVtf(png, vtf, request.MaterialMaxSize, padToSquare: isPipScopeReticle);
            if (PngSize(png) is { } dims) ReticleNativeSide[$"{AttachmentPackMaterials}/reticles/{name}"] = Math.Max(dims.W, dims.H);
            var additiveLine = isPipScopeReticle ? "" : "\t\"$additive\"\t\"1\"\n";
            File.WriteAllText(Path.ChangeExtension(vtf, ".vmt"),
                $"\"UnlitGeneric\"\n{{\n\t\"$basetexture\"\t\"{AttachmentPackMaterials}/reticles/{name}\"\n\t\"$translucent\"\t\"1\"\n{additiveLine}\t\"$vertexcolor\"\t\"1\"\n\t\"$vertexalpha\"\t\"1\"\n\t\"$nolod\"\t\"1\"\n\t\"$nomip\"\t\"1\"\n\t\"$ignorez\"\t\"1\"\n}}\n");
            path = $"{AttachmentPackMaterials}/reticles/{name}";
        }
        else if (request.Target == QcTarget.Cw25)
        {
            var vtf = Path.Combine(materials, "reticles", name + ".vtf");
            Directory.CreateDirectory(Path.GetDirectoryName(vtf)!);
            CodMaterialConverter.WriteFallbackReticleVtf(vtf, isPipScopeReticle);
            var additiveLine = isPipScopeReticle ? "" : "\t\"$additive\"\t\"1\"\n";
            File.WriteAllText(Path.ChangeExtension(vtf, ".vmt"),
                $"\"UnlitGeneric\"\n{{\n\t\"$basetexture\"\t\"{AttachmentPackMaterials}/reticles/{name}\"\n\t\"$translucent\"\t\"1\"\n{additiveLine}\t\"$vertexcolor\"\t\"1\"\n\t\"$vertexalpha\"\t\"1\"\n\t\"$nolod\"\t\"1\"\n\t\"$nomip\"\t\"1\"\n\t\"$ignorez\"\t\"1\"\n}}\n");
            path = $"{AttachmentPackMaterials}/reticles/{name}";
            log.Add($"-- reticle {name}: no PNG in the reticle folder, generated procedural fallback {path}");
        }
        else
        {
            path = MwBaseReticles.Contains(name) ? $"viper/mw/reticles/{name}" : "viper/shared/reticles/aimpoint_reticle";
            log.Add($"-- reticle {name}: no PNG in the reticle folder, using {path}");
        }
        written[name] = path;
        return path;
    }

    /// <summary>
    /// Copy of the CAST the engine can compile: the material name loses CoD's "m\" folder, the scope lens keeps one name MW Base
    /// ships, and texture paths are made absolute so the copy can live in the staging folder.
    /// </summary>
    private static string Stage(string cast, string destination, IReadOnlyDictionary<string, string>? rename = null)
    {
        var package = CastReader.Load(cast);
        var folder = Path.GetDirectoryName(Path.GetFullPath(cast))!;
        var nodes = package.RootNodes.SelectMany(DescendantsAndSelf).ToArray();
        foreach (var material in nodes.OfType<MaterialNode>().Where(material => !string.IsNullOrWhiteSpace(material.Name)))
        {
            var name = material.Name.Split('\\', '/')[^1];
            if (ScopeLensMaterial().IsMatch(name) && !name.Contains("reflection", StringComparison.OrdinalIgnoreCase)) name = "ads_scope_lens_1";
            material.AddString("n", rename?.GetValueOrDefault(name) ?? name);
        }
        foreach (var file in nodes.OfType<FileNode>().Where(file => file.Path.Length > 0 && !Path.IsPathRooted(file.Path)))
            file.AddString("p", Path.GetFullPath(Path.Combine(folder, file.Path.Replace('\\', Path.DirectorySeparatorChar))));
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        CastWriter.Save(destination, package);
        return destination;
    }

    private const string StatsPrefix = "local BaseClass = GetAttachmentBaseClass(ATTACHMENT.Base)\nfunction ATTACHMENT:Stats(weapon)\n    BaseClass.Stats(self, weapon)\n";

    private const string MuzzleBodygroups =
        "ATTACHMENT.AttachmentBodygroups = {\n    [\"tag_tip\"] = 1,\n    [\"muzzle\"] = 1,\n    [\"tip\"] = 1\n}\n"
        + "ATTACHMENT.Bodygroups = {\n    [\"tag_tip\"] = 1,\n    [\"muzzle\"] = 1,\n    [\"tip\"] = 1\n}\n";

    private const string SilencerStats = """
            weapon.Animations.Ads_In.Fps = weapon.Animations.Ads_In.Fps * 0.95
            weapon.Animations.Ads_Out.Fps = weapon.Animations.Ads_Out.Fps * 0.95
            weapon.Animations.Holster.Fps = weapon.Animations.Holster.Fps * 0.94
            weapon.Animations.Draw.Fps = weapon.Animations.Draw.Fps * 0.94
            weapon.Bullet.EffectiveRange = weapon.Bullet.EffectiveRange * 1.07
            weapon.Bullet.DropOffStartRange = weapon.Bullet.DropOffStartRange * 1.07
            weapon:doSuppressorStats()
        """;

    private const string CompensatorStats = """
            weapon.Cone.Ads = weapon.Cone.Ads * 0.9
            weapon.Cone.Hip = weapon.Cone.Hip * 0.9
            if weapon.Cone.TacStance then
                weapon.Cone.TacStance = weapon.Cone.TacStance * 0.9
            end
            weapon.ParticleEffects.MuzzleFlash = "mwb_compensator_2"
        """;

    private const string BrakeStats = """
            weapon.Recoil.Horizontal[1] = weapon.Recoil.Horizontal[1] * 0.98
            weapon.Recoil.Horizontal[2] = weapon.Recoil.Horizontal[2] * 0.98
            weapon.Recoil.Vertical[1] = weapon.Recoil.Vertical[1] * 0.98
            weapon.Recoil.Vertical[2] = weapon.Recoil.Vertical[2] * 0.98
            weapon.ParticleEffects.MuzzleFlash = "mwb_muzzlebrake_2"
        """;

    private const string BreacherStats = """
            weapon.Animations.Melee_Hit.Damage = weapon.Animations.Melee_Hit.Damage * 1.25
        """;

    private const string FlashHiderStats = """
            weapon.ParticleEffects.MuzzleFlash = "mwb_flashhider_3"
        """;

    private const string AngledGripStats = """
            weapon.Animations.Ads_In.Fps = weapon.Animations.Ads_In.Fps * 1.08
            weapon.Animations.Ads_Out.Fps = weapon.Animations.Ads_Out.Fps * 1.08
            weapon.Animations.Holster.Fps = weapon.Animations.Holster.Fps * 1.08
            weapon.Animations.Draw.Fps = weapon.Animations.Draw.Fps * 1.08
            weapon.Recoil.Horizontal[1] = self:ChangeRecoil(weapon.Recoil.Horizontal[1], 1.02)
            weapon.Recoil.Horizontal[2] = self:ChangeRecoil(weapon.Recoil.Horizontal[2], 1.02)
            weapon.Recoil.Vertical[1] = self:ChangeRecoil(weapon.Recoil.Vertical[1], 1.02)
            weapon.Recoil.Vertical[2] = self:ChangeRecoil(weapon.Recoil.Vertical[2], 1.02)
            weapon.Zoom.IdleSway = weapon.Zoom.IdleSway * 0.8
        """;

    private const string VerticalGripStats = """
            weapon.Recoil.Vertical[1] = self:ChangeRecoil(weapon.Recoil.Vertical[1], 0.95)
            weapon.Recoil.Vertical[2] = self:ChangeRecoil(weapon.Recoil.Vertical[2], 0.95)
            weapon.Zoom.IdleSway = weapon.Zoom.IdleSway * 0.9
            weapon.HoldType = "RifleWithVerticalGrip"
        """;

    // Copy of MW Base attachment_reflex_02_glass: the sight glass reads the gun's envmap and is shaded like an optic window.
    private const string GlassVmt = """
        VertexLitGeneric
        {
        	"$basetexture"			 	"viper/shared/optics/kobra_lense"
        	"$bumpmap" 				"viper/shared/optics/kobra_lense_nm"
        	"$translucent"				"1"
        	"$additive"				"1"

        	"$phong"					"1"
        	"$phongfresnelranges"			 "[0.76 0.921 1.25]"
        	"$phongboost"				"1"
        	"$phongexponent"				"24"

        	"$envmap" 				"env_cubemap"
        	"$basemapalphaenvmapmask"		"1"
        	"$envmapfresnel"				"-1"

        	"Proxies"
        	{
        		"MwEnvMapTint"
        		{
        			"min" "0"
        			"max" ".25"
        		}
        		"MwSight" {}
        	}
        }
        """;

    // att_optic sets this texture to a render target at runtime, so it is unlit and untinted.
    private const string ScopeLensVmt = """
        "UnlitGeneric"
        {
        	"$basetexture"			"scope_lens"
        	"$translucent" 1
        }
        """;

    // Faint blue-tinted glass without env_cubemap; still rasterises, so ARC9's holosight stencil keeps working.
    private const string Arc9ClearLensVmt = """
        "UnlitGeneric"
        {
        	"$basetexture"	"vgui/white"
        	"$color2"	"[0.04 0.06 0.07]"
        	"$additive"	1
        }
        """;

    // CW 2.5 Reflex lens mesh sits in front of the projected reticle: hide it with $no_draw (like CW2 glass.vmt) so the sight window stays clear.
    private const string Cw25ClearLensVmt = """
        "VertexLitGeneric"
        {
        	"$basetexture"	"vgui/white"
        	"$no_draw"	"1"
        	"$nodraw"	"1"
        }
        """;

    /// <summary>
    /// RT-space side of an IW7 scope reticle: IW7 draws it at its texture size on a 1280x720 canvas, clipped to the lens, so
    /// its share of the lens is (texture px scaled to the screen) / (lens diameter on screen). The lens is measured from CW's
    /// eye-space scope cache (_scopeLensLocal: depth x, disc radius u/v) through the live viewmodel FOV.
    /// </summary>
    private const string Cw25ReticleScaleLua = """
        -- Generated by Alchemy Stars: IW7 scope reticle sizing & FLIR thermal pass for CW 2.5 render-target optics.
        AddCSLuaFile()
        if not CLIENT then return end

        CodIW7Reticle = CodIW7Reticle or {}

        local function len(v)
        	if not v then return 0 end

        	return math.sqrt(v.x * v.x + v.y * v.y + v.z * v.z)
        end

        function CodIW7Reticle.Side(wep, size, nativeSide)
        	local cache = wep._scopeLensLocal
        	if not (cache and cache.c and cache.u) then return size * 0.65 end

        	local depth = math.max((cache.rc or cache.c).x, 0.5)
        	local radius = math.max(len(cache.u), len(cache.v)) * (cache.rtScale or 1)
        	if radius <= 0 then return size * 0.65 end

        	local fov = wep.CurVMFOV or wep.ViewModelFOV or 54
        	local tanHalf = math.tan(math.rad(fov * 0.5)) * (ScrW() / ScrH()) / (4 / 3)
        	-- on-screen width of the square the RT is mapped onto
        	local lensPx = (radius / depth) / tanHalf * ScrW()
        	if lensPx < 8 then return size * 0.65 end

        	local px = nativeSide * ScrH() / 720

        	return math.Clamp(size * px / lensPx, size * 0.12, size * 0.82)
        end

        local flirColdMat = CreateMaterial("cod_iw7_flir_cold_cc", "g_colourmodify", {
        	["$pp_colour_addr"] = -0.04,
        	["$pp_colour_addg"] = 0.03,
        	["$pp_colour_addb"] = 0.14,
        	["$pp_colour_brightness"] = -0.06,
        	["$pp_colour_contrast"] = 1.25,
        	["$pp_colour_colour"] = 0.08,
        	["$pp_colour_mulr"] = 0,
        	["$pp_colour_mulg"] = 0,
        	["$pp_colour_mulb"] = 0,
        	["$fbtexture"] = "_rt_fullframefb"
        })
        local flirHotMat = CreateMaterial("cod_iw7_flir_hot_ent", "UnlitGeneric", {
        	["$basetexture"] = "color/white",
        	["$model"] = "1"
        })
        local flirCopyRTs = {}
        local thermalRTSize = 512
        local thermalActive = false
        local thermalInPass = false
        local thermalOwner = nil

        local function getFlirCopyRT(w, h)
        	local key = w .. "x" .. h
        	local rt = flirCopyRTs[key]
        	if not rt then
        		rt = GetRenderTargetEx("cod_iw7_flir_copy_" .. key, w, h, RT_SIZE_LITERAL, MATERIAL_RT_DEPTH_NONE, 16, 0, IMAGE_FORMAT_RGB888)
        		flirCopyRTs[key] = rt
        	end

        	return rt
        end

        local function isThermalActor(ent)
        	if not IsValid(ent) or ent == thermalOwner or ent:GetNoDraw() then return false end
        	if ent:IsPlayer() then return ent:Alive() end
        	if ent:IsNPC() then return (ent:Health() or 1) > 0 end
        	if ent.IsNextBot and ent:IsNextBot() then return (ent:Health() or 1) > 0 end

        	return false
        end

        hook.Add("PostDrawTranslucentRenderables", "CodIW7ThermalScope", function(bDrawingDepth, bDrawingSkybox)
        	if not thermalActive or thermalInPass or bDrawingDepth or bDrawingSkybox then return end

        	thermalInPass = true
        	local ok, err = pcall(function()
        		local curRT = render.GetRenderTarget()
        		local w = (curRT and curRT.Width and curRT:Width()) or thermalRTSize
        		local h = (curRT and curRT.Height and curRT:Height()) or thermalRTSize
        		local copyRT = getFlirCopyRT(w, h)
        		if copyRT then
        			render.CopyRenderTargetToTexture(copyRT)
        			flirColdMat:SetTexture("$fbtexture", copyRT)
        		end

        		render.OverrideDepthEnable(true, false)
        		cam.Start2D()
        			cam.IgnoreZ(true)
        				surface.SetMaterial(flirColdMat)
        				surface.SetDrawColor(255, 255, 255, 255)
        				surface.DrawTexturedRect(0, 0, w, h)
        				surface.SetDrawColor(16, 58, 88, 26)
        				for y = 0, h - 1, 4 do
        					surface.DrawRect(0, y, w, 1)
        				end
        			cam.IgnoreZ(false)
        		cam.End2D()
        		render.OverrideDepthEnable(false)

        		render.SuppressEngineLighting(true)
        		render.MaterialOverride(flirHotMat)
        		render.SetColorModulation(1.0, 0.94, 0.72)
        		render.SetBlend(1)
        		for _, ent in ipairs(ents.GetAll()) do
        			if isThermalActor(ent) then
        				ent:DrawModel()
        				local aw = ent.GetActiveWeapon and ent:GetActiveWeapon()
        				if IsValid(aw) then aw:DrawModel() end
        			end
        		end
        	end)
        	render.OverrideDepthEnable(false)
        	render.SetColorModulation(1, 1, 1)
        	render.MaterialOverride(nil)
        	render.SuppressEngineLighting(false)
        	thermalInPass = false
        	if not ok then ErrorNoHalt("[CodIW7Thermal] " .. tostring(err) .. "\n") end
        end)

        function CodIW7Reticle.RenderThermal(wep, scopeRT)
        	if not (IsValid(wep) and wep.renderTelescopicsRT) then return end

        	if wep.getRenderTargetSize then
        		local sz = wep:getRenderTargetSize()
        		if sz and sz > 0 then thermalRTSize = sz end
        	end

        	thermalOwner = wep:GetOwner()
        	thermalActive = true
        	local ok, err = pcall(wep.renderTelescopicsRT, wep, scopeRT)
        	thermalActive = false
        	thermalOwner = nil
        	if not ok then ErrorNoHalt("[CodIW7ThermalRT] " .. tostring(err) .. "\n") end
        end
        """;

    private const string Cw25InvisibleStencilVmt = """
        "VertexLitGeneric"
        {
        	"$basetexture"	"vgui/white"
        	"$no_draw"	"1"
        	"$nodraw"	"1"
        }
        """;

    private const string Cw25DigitalLensIdleVmt = """
        "VertexLitGeneric"
        {
        	"$basetexture"	"vgui/white"
        	"$bumpmap"	"dev/flat_normal"
        	"$color2"	"[0.14 0.16 0.17]"
        	"$phong"	"1"
        	"$phongboost"	"3.5"
        	"$phongexponent"	"42"
        	"$phongfresnelranges"	"[0.25 0.65 1.0]"
        	"$envmap"	"cw2/shared/envmaps/specularity_75"
        	"$envmaptint"	"[0.55 0.62 0.68]"
        	"$envmapfresnel"	"1"
        }
        """;

    private const string Cw25BlankShadowMaskVmt = """
        "UnlitGeneric"
        {
        	"$basetexture"	"cod_attachments/reticles/blank_shadow_mask"
        	"$translucent"	"1"
        	"$vertexcolor"	"1"
        	"$vertexalpha"	"1"
        	"$nolod"	"1"
        	"$nomip"	"1"
        }
        """;

    [GeneratedRegex("^(att_)?(viewmodel_|vm_)", RegexOptions.IgnoreCase)] private static partial Regex ViewModelAttachmentPrefix();
    [GeneratedRegex("^(attachment_|weapon_)", RegexOptions.IgnoreCase)] private static partial Regex Iw7AttachmentPrefix();
    [GeneratedRegex("_vm(_camo)?$", RegexOptions.IgnoreCase)] private static partial Regex Iw7ViewModelSuffix();
    [GeneratedRegex("_vm(_camo)?$", RegexOptions.IgnoreCase)] private static partial Regex Iw7AttachmentSuffix();
    [GeneratedRegex("_(v\\d+|\\d{3})$")] private static partial Regex AttachmentTokenSuffix();
    [GeneratedRegex("^ads_scope_lens")] private static partial Regex ScopeLensMaterial();
    [GeneratedRegex("_(tall|pstl)$")] private static partial Regex MountVariantSuffix();
    [GeneratedRegex("^ATTACHMENT\\.Name = .*\n", RegexOptions.Multiline)] private static partial Regex IconLine();

    internal static string Cw25AimKey(string className) =>
        "Cod" + string.Concat(className["att_cod_".Length..].Split('_', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..]));

    private static string InsertCw25Icon(string lua, string? icon)
    {
        if (icon is null) return lua;
        var norm = lua.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (norm.Contains("if CLIENT then\n", StringComparison.Ordinal))
            return norm.Replace("if CLIENT then\n", $"if CLIENT then\n\tatt.displayIcon = surface.GetTextureID(\"{icon}\")\n", StringComparison.Ordinal);
        var clientBlock = $"\nif CLIENT then\n\tatt.displayIcon = surface.GetTextureID(\"{icon}\")\nend\n";
        var attachIdx = norm.IndexOf("\nfunction att:attachFunc()", StringComparison.Ordinal);
        if (attachIdx >= 0) return norm.Insert(attachIdx, clientBlock);
        var regIdx = norm.IndexOf("\nCustomizableWeaponry:registerAttachment(att)", StringComparison.Ordinal);
        return regIdx >= 0 ? norm.Insert(regIdx, clientBlock) : norm;
    }

    private static string FormatEllipseAperture(IReadOnlyList<System.Numerics.Vector3> aperture)
    {
        static string N(float value) => (value + 0f).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        float minY = aperture.Min(p => p.Y), maxY = aperture.Max(p => p.Y);
        float minZ = aperture.Min(p => p.Z), maxZ = aperture.Max(p => p.Z);
        float cx = aperture[0].X;
        float cy = (minY + maxY) * 0.5f;
        float cz = (minZ + maxZ) * 0.5f;
        float ry = MathF.Max(0.05f, (maxY - minY) * 0.5f);
        float rz = MathF.Max(0.05f, (maxZ - minZ) * 0.5f);
        return $"CustomizableWeaponry.buildEllipseAperture(\"x\", {N(cx)}, {N(cy)}, {N(cz)}, {N(ry)}, {N(rz)}, 24)";
    }

    private static IReadOnlyList<System.Numerics.Vector3> ExtractLensAperture(string merged, HashSet<int> indices,
        System.Numerics.Vector3? nearPoint = null, float maxDist = float.MaxValue)
    {
        if (indices.Count == 0) return [];
        var model = CastReader.Load(merged).RootNodes.SelectMany(DescendantsAndSelf).OfType<ModelNode>().Single();
        var pts = indices.Where(i => i < model.Meshes.Length)
            .SelectMany(i => model.Meshes[i].VertexPositionBuffer.Values)
            .Select(p => p * Inches)
            .Where(p => nearPoint is not { } np || System.Numerics.Vector3.Distance(p, np) <= maxDist)
            .ToArray();
        if (pts.Length < 3) return [];
        float minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X);
        float minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
        float minZ = pts.Min(p => p.Z), maxZ = pts.Max(p => p.Z);
        float cx = (minX + maxX) * 0.5f, cy = (minY + maxY) * 0.5f, cz = (minZ + maxZ) * 0.5f;
        float ry = MathF.Max(0.05f, (maxY - minY) * 0.5f), rz = MathF.Max(0.05f, (maxZ - minZ) * 0.5f);
        var center = new System.Numerics.Vector3(cx, cy, cz);
        var tris = new List<System.Numerics.Vector3>();
        const int Segments = 16;
        for (var i = 0; i < Segments; i++)
        {
            var a0 = MathF.PI * 2 * i / Segments;
            var a1 = MathF.PI * 2 * (i + 1) / Segments;
            tris.Add(center);
            tris.Add(new(cx, cy + MathF.Cos(a0) * ry, cz + MathF.Sin(a0) * rz));
            tris.Add(new(cx, cy + MathF.Cos(a1) * ry, cz + MathF.Sin(a1) * rz));
        }
        return tris;
    }

    private static (System.Numerics.Vector3 Center, System.Numerics.Vector3 UAxis, System.Numerics.Vector3 VAxis)? ExtractPipScopeLens(
        string merged, HashSet<int> indices, Func<System.Numerics.Vector3, System.Numerics.Vector3>? transform = null)
    {
        if (indices.Count == 0) return null;
        var model = CastReader.Load(merged).RootNodes.SelectMany(DescendantsAndSelf).OfType<ModelNode>().Single();
        var pts = indices.Where(i => i < model.Meshes.Length)
            .SelectMany(i => model.Meshes[i].VertexPositionBuffer.Values)
            .Select(p => transform is not null ? transform(p * Inches) : p * Inches).ToArray();
        if (pts.Length < 3) return null;
        // Ocular lens faces rearwards (-X); take the rear half/max extent in YZ at min-X plane if tube-shaped, else centroid.
        float minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X);
        var ocularPts = (maxX - minX) > 0.5f ? pts.Where(p => p.X <= minX + 0.25f).ToArray() : pts;
        if (ocularPts.Length < 3) ocularPts = pts;
        var center = new System.Numerics.Vector3(
            ocularPts.Average(p => p.X),
            (ocularPts.Min(p => p.Y) + ocularPts.Max(p => p.Y)) * 0.5f,
            (ocularPts.Min(p => p.Z) + ocularPts.Max(p => p.Z)) * 0.5f);
        var ry = MathF.Max(0.1f, (ocularPts.Max(p => p.Y) - ocularPts.Min(p => p.Y)) * 0.5f);
        var rz = MathF.Max(0.1f, (ocularPts.Max(p => p.Z) - ocularPts.Min(p => p.Z)) * 0.5f);
        var r = MathF.Max(ry, rz);
        return (center, new System.Numerics.Vector3(0, r, 0), new System.Numerics.Vector3(0, 0, r));
    }

    private static string Cw25SightLua(string mount, string className, string token, string display, string baseClass, string reticle,
        System.Numerics.Vector3 eyeLocal, IReadOnlyList<System.Numerics.Vector3> aperture,
        (System.Numerics.Vector3 Center, System.Numerics.Vector3 UAxis, System.Numerics.Vector3 VAxis)? pip,
        (System.Numerics.Vector3 Pos, float RollDeg, string Reticle, IReadOnlyList<System.Numerics.Vector3> Aperture)? backup = null,
        string? vmh1xReticle = null)
    {
        static string N(float value) => (value + 0f).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        static string V(System.Numerics.Vector3 v) => $"Vector({N(v.X)}, {N(v.Y)}, {N(v.Z)})";
        var aimKey = Cw25AimKey(className);
        var isVmh = vmh1xReticle is not null && pip is not null;
        var optic = pip is not null;
        var isElo = token.Contains("elo", StringComparison.OrdinalIgnoreCase);
        var isPhase = token.Contains("phase", StringComparison.OrdinalIgnoreCase) || token.Contains("pellet", StringComparison.OrdinalIgnoreCase);
        var isVr = token.Contains("vr_rifle_scope", StringComparison.OrdinalIgnoreCase);
        var isThermal = token.Contains("therm", StringComparison.OrdinalIgnoreCase);
        float fov = isThermal ? 13f : baseClass switch { "att_optic_10x" => 4f, "att_optic_4x" => 9f, "att_hybrid_3x" => 8.5f, "att_optic_2x" => 9.5f, _ => 9.5f };
        var aimPosLocal = pip is { } pipVal ? pipVal.Center : eyeLocal;
        var sb = new StringBuilder();
        sb.AppendLine($"-- mount: {mount}")
            .AppendLine($"-- reticle: {N(aimPosLocal.X)} {N(aimPosLocal.Y)} {N(aimPosLocal.Z)}")
            .AppendLine($"-- aimkey: {aimKey}");
        if (pip is { } pipForRadius)
        {
            var lensRadius = MathF.Max(MathF.Abs(pipForRadius.UAxis.Y), MathF.Abs(pipForRadius.VAxis.Z));
            if (lensRadius > 0.05f)
                sb.AppendLine($"-- lensradius: {N(lensRadius)}");
        }
        if (backup is { } bk)
            sb.AppendLine($"-- backup: {N(bk.Pos.X)} {N(bk.Pos.Y)} {N(bk.Pos.Z)} {N(bk.RollDeg)}");
        sb.AppendLine("local att = {}")
            .AppendLine($"att.name = \"{className}\"")
            .AppendLine($"att.displayName = \"{MwBaseLua.LuaString(display)}\"")
            .AppendLine($"att.displayNameShort = \"{MwBaseLua.LuaString(Cw25Lua.ShortName(display))}\"")
            .AppendLine($"att.aimPos = {{\"{aimKey}Pos\", \"{aimKey}Ang\"}}")
            .AppendLine($"att.FOVModifier = {(isVmh ? 16 : optic ? 20 : 15)}")
            .AppendLine("att.isSight = true")
            .AppendLine("att.SpeedDec = 1");
        if (!optic || isVmh)
            sb.AppendLine("att.colorType = CustomizableWeaponry.colorableParts.COLOR_TYPE_SIGHT");
        sb.AppendLine()
            .AppendLine("if CLIENT then");
        if ((!optic || isVmh) && aperture.Count > 0)
            sb.AppendLine($"\tatt.stencilAperture = {FormatEllipseAperture(aperture)}");
        if (!optic)
        {
            // Authentic COD13 reticle-to-aperture ratio at 100u collimation plane (measured from lens aperture & PNG active fraction).
            var retSize = isElo ? "1.85" : isPhase ? "1.8" : isVr ? "2.0" : "1.9";
            sb.AppendLine($"\tatt.reticle = \"{reticle}\"")
                .AppendLine($"\tatt._reticleSize = {retSize}");
            if (isElo)
            {
                sb.AppendLine()
                    .AppendLine("\tlocal eloDefaultColor = Color(255, 160, 45, 255)")
                    .AppendLine()
                    .AppendLine("\tfunction att:drawReticle()")
                    .AppendLine("\t\tlocal sc = self.SightColors and self.SightColors[att.name]")
                    .AppendLine("\t\tlocal parts = CustomizableWeaponry.colorableParts")
                    .AppendLine("\t\tlocal def = parts and parts.defaultColors and parts.defaultColors[att.colorType]")
                    .AppendLine("\t\tif sc and def and sc.color == def.color then")
                    .AppendLine("\t\t\tlocal saved = sc.color")
                    .AppendLine("\t\t\tsc.color = eloDefaultColor")
                    .AppendLine($"\t\t\tself:drawSimpleReticle(att, self.{aimKey}Pos, self.{aimKey}Ang, 1)")
                    .AppendLine("\t\t\tsc.color = saved")
                    .AppendLine("\t\telse")
                    .AppendLine($"\t\t\tself:drawSimpleReticle(att, self.{aimKey}Pos, self.{aimKey}Ang, 1)")
                    .AppendLine("\t\tend")
                    .AppendLine("\tend");
            }
            else
            {
                sb.AppendLine()
                    .AppendLine("\tfunction att:drawReticle()")
                    .AppendLine($"\t\tself:drawSimpleReticle(att, self.{aimKey}Pos, self.{aimKey}Ang, 1)")
                    .AppendLine("\tend");
            }
        }
        else if (isVmh)
        {
            var (c, u, v) = pip!.Value;
            var uprightBind = className.Contains("noalt", StringComparison.OrdinalIgnoreCase);
            var flipOnLine = uprightBind
                ? "\tlocal flipOnKeys  = {-90, -90, -85.7, -74.9, -59.2, -41.8, -24.5, -9.8, 0, 0}"
                : "\tlocal flipOnKeys  = {0, 0, 4.3, 15.1, 30.8, 48.2, 65.5, 80.2, 90, 90}";
            var flipOffLine = uprightBind
                ? "\tlocal flipOffKeys = {0, -6.6, -23.7, -46.4, -70.3, -90, -83.0, -83.8, -85.8, -88.0, -90}"
                : "\tlocal flipOffKeys = {90, 83.4, 66.3, 43.6, 19.7, 0, 7.0, 6.2, 4.2, 2.0, 0}";
            var steadyDegExpr = uprightBind ? "(self._vmhZoomed and 0 or -90)" : "(self._vmhZoomed and 90 or 0)";
            sb.AppendLine("\tatt.description = {")
                .AppendLine("\t\t[1] = {t = \"Integrated 1x-2x flip-up magnifier optic.\", c = CustomizableWeaponry.textColors.POSITIVE},")
                .AppendLine("\t\t[2] = {t = \"Press [E] while aiming to toggle 1x / 2x zoom.\", c = CustomizableWeaponry.textColors.POSITIVE}")
                .AppendLine("\t}")
                .AppendLine($"\tatt.reticle = \"{vmh1xReticle}\"")
                .AppendLine("\tatt._reticleSize = 1.9")
                .AppendLine()
                .AppendLine("\tCustomizableWeaponry.pipScopeLenses = CustomizableWeaponry.pipScopeLenses or {}")
                .AppendLine($"\tCustomizableWeaponry.pipScopeLenses[\"models/{AttachmentPackModels}{className}.mdl\"] = {{")
                .AppendLine($"\t\tbone = \"{mount}\",")
                .AppendLine($"\t\tcenter = {V(c)},")
                .AppendLine($"\t\tuAxis = {V(u)},")
                .AppendLine($"\t\tvAxis = {V(v)},")
                .AppendLine("\t}")
                .AppendLine()
                .AppendLine("\thook.Add(\"PlayerBindPress\", \"CodIW7VmhZoomBind\", function(ply, bind, pressed)")
                .AppendLine("\t\tif not pressed or not string.find(bind, \"+use\", 1, true) then return end")
                .AppendLine("\t\tlocal wep = IsValid(ply) and ply:GetActiveWeapon()")
                .AppendLine("\t\tif not IsValid(wep) or not wep.CW20Weapon or wep:GetOwner() ~= ply then return end")
                .AppendLine("\t\tif not (wep.dt and wep.dt.State == CW_AIMING) then return end")
                .AppendLine("\t\tif not (wep.ActiveAttachments and (wep.ActiveAttachments[\"att_cod_vmh\"] or wep.ActiveAttachments[\"att_cod_vmh_noalt\"])) then return end")
                .AppendLine("\t\tif wep.dt and wep.dt.M203Active then return end")
                .AppendLine("\t\tif wep.isReloading and wep:isReloading() then return end")
                .AppendLine("\t\twep._vmhPendingToggle = true")
                .AppendLine("\t\twep.HighReadyLastUse = 0")
                .AppendLine("\t\treturn true")
                .AppendLine("\tend)")
                .AppendLine()
                .AppendLine($"\tlocal reticle2x = surface.GetTextureID(\"{reticle}\")")
                .AppendLine($"\tlocal blankMask = surface.GetTextureID(\"{AttachmentPackMaterials}/reticles/blank_shadow_mask\")")
                .AppendLine("\tatt.zoomTextures = {[1] = {tex = reticle2x, offset = {0, 1}}}")
                .AppendLine("\tatt.newTelescopicsFOV = true")
                .AppendLine("\tatt.shadowMaskConfig = {")
                .AppendLine("\t\ttextureID = blankMask,")
                .AppendLine("\t\tw = 768, h = 768, wOff = 2048, hOff = 2048,")
                .AppendLine("\t\tmaxOffset = 0, maskMaxStrength = 0, maxZoom = 0,")
                .AppendLine("\t\tposX = 1, posY = 1, flipAngles = false")
                .AppendLine("\t}")
                .AppendLine()
                .AppendLine("\t-- Exact IW7 j_flip_magnifier keyframe curves calibrated to the model's j_flip_magnifier bind angle.")
                .AppendLine(flipOnLine)
                .AppendLine(flipOffLine)
                .AppendLine()
                .AppendLine("\tlocal function sampleCurve(keys, frac)")
                .AppendLine("\t\tlocal n = #keys")
                .AppendLine("\t\tlocal pos = math.Clamp(frac, 0, 1) * (n - 1) + 1")
                .AppendLine("\t\tlocal i0 = math.floor(pos)")
                .AppendLine("\t\tlocal i1 = math.min(i0 + 1, n)")
                .AppendLine("\t\treturn Lerp(pos - i0, keys[i0], keys[i1])")
                .AppendLine("\tend")
                .AppendLine()
                .AppendLine("\tlocal scopeRT = {")
                .AppendLine("\t\tfov = 18,")
                .AppendLine("\t\taimPos = att.aimPos[1],")
                .AppendLine("\t\tshadowMaskConfig = att.shadowMaskConfig,")
                .AppendLine("\t\tdrawReticle = function(wep, size)")
                .AppendLine("\t\t\tlocal zf = wep._vmhZoomFrac == nil and 1 or wep._vmhZoomFrac")
                .AppendLine("\t\t\tlocal alpha = math.Clamp((zf - 0.35) / 0.45, 0, 1) * 255")
                .AppendLine("\t\t\tlocal rSize = size * 0.34")
                .AppendLine("\t\t\tlocal ox = (size - rSize) * 0.5")
                .AppendLine("\t\t\tlocal oy = (size - rSize) * 0.5 - size * 0.02")
                .AppendLine("\t\t\tsurface.SetDrawColor(255, 255, 255, alpha)")
                .AppendLine("\t\t\tsurface.SetTexture(reticle2x)")
                .AppendLine("\t\t\tsurface.DrawTexturedRect(ox, oy, rSize, rSize)")
                .AppendLine("\t\tend")
                .AppendLine("\t}")
                .AppendLine()
                .AppendLine("\tfunction att:drawReticle()")
                .AppendLine("\t\tlocal zf = self._vmhZoomFrac == nil and 1 or self._vmhZoomFrac")
                .AppendLine("\t\tif zf >= 0.45 then return end")
                .AppendLine($"\t\tself:drawSimpleReticle(att, self.{aimKey}Pos, self.{aimKey}Ang, 1)")
                .AppendLine("\tend")
                .AppendLine()
                .AppendLine("\tfunction att:drawRenderTarget()")
                .AppendLine("\t\tif self._vmhZoomed == nil then self._vmhZoomed = true self._vmhZoomFrac = 1 end")
                .AppendLine("\t\tlocal owner = self:GetOwner()")
                .AppendLine("\t\tlocal isAiming = self.dt and self.dt.State == CW_AIMING and not (self.dt and self.dt.M203Active)")
                .AppendLine("\t\tlocal useDown = IsValid(owner) and owner:KeyDown(IN_USE)")
                .AppendLine("\t\tlocal wantToggle = self._vmhPendingToggle")
                .AppendLine("\t\tself._vmhPendingToggle = nil")
                .AppendLine("\t\tif not wantToggle and isAiming and useDown and not self._vmhUseHeld then")
                .AppendLine("\t\t\twantToggle = true")
                .AppendLine("\t\tend")
                .AppendLine("\t\tif wantToggle and isAiming and not (self.isReloading and self:isReloading()) then")
                .AppendLine("\t\t\tself._vmhZoomed = not self._vmhZoomed")
                .AppendLine("\t\t\tself._vmhAnimStart = UnPredictedCurTime()")
                .AppendLine("\t\t\tself._vmhAnimTo2x = self._vmhZoomed")
                .AppendLine("\t\t\tself.HighReadyLastUse = 0")
                .AppendLine("\t\t\tself:EmitSound(\"CW_TAKEAIM\", 60, self._vmhZoomed and 115 or 95)")
                .AppendLine("\t\tend")
                .AppendLine("\t\tself._vmhUseHeld = useDown")
                .AppendLine("\t\tlocal target = self._vmhZoomed and 1 or 0")
                .AppendLine("\t\tlocal dt = (FrameTimeCW20 and FrameTimeCW20()) or FrameTime()")
                .AppendLine("\t\tlocal cur = self._vmhZoomFrac == nil and 1 or self._vmhZoomFrac")
                .AppendLine("\t\tlocal rate = self._vmhZoomed and (1 / 0.34) or (1 / 0.28)")
                .AppendLine("\t\tcur = math.Approach(cur, target, dt * rate)")
                .AppendLine("\t\tself._vmhZoomFrac = cur")
                .AppendLine("\t\tlocal smoothT = cur * cur * (3 - 2 * cur)")
                .AppendLine("\t\t-- Smooth 1x <-> 2x magnification & sensitivity transition (~2x optical zoom at fov 18)")
                .AppendLine("\t\tscopeRT.fov = Lerp(smoothT, 28, 18)")
                .AppendLine("\t\tself.ZoomAmount = Lerp(smoothT, 10, 16)")
                .AppendLine("\t\tself.AimViewModelFOV = Lerp(smoothT, 60, 56)")
                .AppendLine("\t\tself.OverrideAimMouseSens = smoothT > 0.05 and Lerp(smoothT, 0.95, 0.65) or nil")
                .AppendLine("\t\tself.SimpleTelescopicsFOV = Lerp(smoothT, 22, 16)")
                .AppendLine("\t\tself.BlurOnAim = smoothT > 0.5")
                .AppendLine("\t\t-- Drive j_flip_magnifier along the authentic IW7 flip curve & force bone-cache rebuild after SetAngles")
                .AppendLine("\t\tlocal vmModels = self.AttachmentModelsVM")
                .AppendLine("\t\tlocal data = vmModels and vmModels[att.name]")
                .AppendLine("\t\tif data then")
                .AppendLine("\t\t\tdata.animated = true")
                .AppendLine("\t\t\tdata._wmDirty = true")
                .AppendLine("\t\tend")
                .AppendLine("\t\tlocal ent = data and data.ent")
                .AppendLine("\t\tlocal aimingMain = self:canSeeThroughTelescopics(att.aimPos[1])")
                .AppendLine("\t\tlocal showPip = aimingMain and cur >= 0.35")
                .AppendLine("\t\tif IsValid(ent) then")
                .AppendLine("\t\t\tif ent._vmhFlipBone == nil then")
                .AppendLine("\t\t\t\tent._vmhFlipBone = ent:LookupBone(\"j_flip_magnifier\") or false")
                .AppendLine("\t\t\tend")
                .AppendLine("\t\t\tif ent._vmhFlipBone ~= false then")
                .AppendLine("\t\t\t\tlocal deg")
                .AppendLine("\t\t\t\tif self._vmhAnimStart then")
                .AppendLine("\t\t\t\t\tlocal dur = self._vmhAnimTo2x and 0.44 or 0.37")
                .AppendLine("\t\t\t\t\tlocal af = (UnPredictedCurTime() - self._vmhAnimStart) / dur")
                .AppendLine("\t\t\t\t\tdeg = sampleCurve(self._vmhAnimTo2x and flipOnKeys or flipOffKeys, af)")
                .AppendLine("\t\t\t\t\tif af >= 1 then self._vmhAnimStart = nil end")
                .AppendLine("\t\t\t\telse")
                .AppendLine($"\t\t\t\t\tdeg = {steadyDegExpr}")
                .AppendLine("\t\t\t\tend")
                .AppendLine("\t\t\t\tent:ManipulateBoneAngles(ent._vmhFlipBone, Angle(deg, 0, 0))")
                .AppendLine("\t\t\t\tent:InvalidateBoneCache()")
                .AppendLine("\t\t\tend")
                .AppendLine("\t\t\tif ent._rtSubMat == nil then")
                .AppendLine("\t\t\t\tent._rtSubMat = false")
                .AppendLine("\t\t\t\tfor idx, matName in ipairs(ent:GetMaterials()) do")
                .AppendLine("\t\t\t\t\tif string.sub(matName, -3) == \"/rt\" or matName == \"rt\" then")
                .AppendLine("\t\t\t\t\t\tent._rtSubMat = idx - 1")
                .AppendLine("\t\t\t\t\t\tbreak")
                .AppendLine("\t\t\t\t\tend")
                .AppendLine("\t\t\t\tend")
                .AppendLine("\t\t\tend")
                .AppendLine("\t\t\tif ent._rtSubMat ~= false then")
                .AppendLine("\t\t\t\tlocal wantIdle = not showPip")
                .AppendLine("\t\t\t\tif ent._rtIdleActive ~= wantIdle then")
                .AppendLine("\t\t\t\t\tent._rtIdleActive = wantIdle")
                .AppendLine($"\t\t\t\t\tent:SetSubMaterial(ent._rtSubMat, wantIdle and \"{AttachmentPackMaterials}/digital_lens_idle\" or \"\")")
                .AppendLine("\t\t\t\tend")
                .AppendLine("\t\t\tend")
                .AppendLine("\t\tend")
                .AppendLine("\t\tif not showPip then return end")
                .AppendLine("\t\tself:renderTelescopicsRT(scopeRT)")
                .AppendLine("\tend");
        }
        else
        {
            var (c, u, v) = pip!.Value;
            // Per-reticle calibrated COD13 scale & vertical centering inside the PiP lens RT.
            var (retScale, retYShift, fixedLensScale) = reticle switch
            {
                var r when r.Contains("kbs_sniper", StringComparison.OrdinalIgnoreCase) => (0.62f, 0.097f, true),
                var r when r.Contains("sniper_intervention", StringComparison.OrdinalIgnoreCase) => (0.62f, 0f, true),
                var r when r.Contains("ba50", StringComparison.OrdinalIgnoreCase) => (0.62f, 0f, true),
                var r when r.Contains("m8_sniper", StringComparison.OrdinalIgnoreCase) => (0.62f, 0f, true),
                var r when r.Contains("proteus", StringComparison.OrdinalIgnoreCase) => (0.64f, 0f, true),
                var r when r.Contains("udm45", StringComparison.OrdinalIgnoreCase) => (0.64f, 0f, true),
                var r when r.Contains("thermal", StringComparison.OrdinalIgnoreCase) => (0.68f, 0f, true),
                var r when r.Contains("acog_default", StringComparison.OrdinalIgnoreCase) => (0.68f, 0f, true),
                var r when r.Contains("acog_d", StringComparison.OrdinalIgnoreCase) => (0.55f, -0.045f, true),
                _ when baseClass == "att_optic_10x" => (0.62f, 0f, true),
                _ => (0.68f, 0f, false),
            };
            if (backup is { } bk2)
            {
                sb.AppendLine("\tatt.description = {")
                    .AppendLine("\t\t[1] = {t = \"Provides magnified digital optic.\", c = CustomizableWeaponry.textColors.POSITIVE},")
                    .AppendLine("\t\t[2] = {t = \"Has right-side backup sight. Hold USE while aiming to toggle.\", c = CustomizableWeaponry.textColors.POSITIVE}")
                    .AppendLine("\t}");
                if (bk2.Aperture.Count > 0)
                {
                    sb.AppendLine()
                        .AppendLine($"\tlocal backupRetMat = Material(\"{bk2.Reticle}\")")
                        .AppendLine("\tlocal backupStencilMat = CreateMaterial(\"cw25_canted_stencil_\" .. att.name, \"UnlitGeneric\", {[\"$basetexture\"] = \"color/white\", [\"$model\"] = \"1\"})")
                        .AppendLine($"\tlocal backupTris = {FormatEllipseAperture(bk2.Aperture)}")
                        .AppendLine("\tlocal backupWhite = Color(255, 255, 255, 255)")
                        .AppendLine("\tlocal backupMatrix = Matrix()")
                        .AppendLine()
                        .AppendLine("\tfunction att:drawReticle()")
                        .AppendLine("\t\tif not (self.isUsingBackupSights and self:isUsingBackupSights()) then return end")
                        .AppendLine("\t\tif not self:isReticleActive() or self:isReloading() then return end")
                        .AppendLine("\t\tlocal state = self.dt and self.dt.State")
                        .AppendLine("\t\tif state == CW_CUSTOMIZE or state == CW_HOLSTER_START then return end")
                        .AppendLine("\t\tlocal vm = self.CW_VM")
                        .AppendLine("\t\tlocal data = self.AttachmentModelsVM and self.AttachmentModelsVM[att.name]")
                        .AppendLine("\t\tlocal ent = data and data.ent")
                        .AppendLine("\t\tlocal bk = self.BackupSights and self.BackupSights[att.name]")
                        .AppendLine("\t\tif not (IsValid(vm) and IsValid(ent) and bk) then return end")
                        .AppendLine("\t\tlocal ang = vm:GetAngles()")
                        .AppendLine("\t\tlocal zero = bk[2]")
                        .AppendLine("\t\tif zero then")
                        .AppendLine("\t\t\tang:RotateAroundAxis(ang:Forward(), -zero.z)")
                        .AppendLine("\t\t\tang:RotateAroundAxis(ang:Up(), -zero.y)")
                        .AppendLine("\t\t\tang:RotateAroundAxis(ang:Right(), -zero.x)")
                        .AppendLine("\t\tend")
                        .AppendLine("\t\tlocal p = EyePos() + ang:Forward() * 100")
                        .AppendLine("\t\tlocal r = ang:Right() * 0.65")
                        .AppendLine("\t\tlocal up = ang:Up() * 0.65")
                        .AppendLine("\t\trender.SetStencilWriteMask(0xFF)")
                        .AppendLine("\t\trender.SetStencilTestMask(0xFF)")
                        .AppendLine("\t\trender.SetStencilReferenceValue(1)")
                        .AppendLine("\t\trender.SetStencilCompareFunction(STENCIL_ALWAYS)")
                        .AppendLine("\t\trender.SetStencilPassOperation(STENCIL_REPLACE)")
                        .AppendLine("\t\trender.SetStencilFailOperation(STENCIL_KEEP)")
                        .AppendLine("\t\trender.SetStencilZFailOperation(STENCIL_KEEP)")
                        .AppendLine("\t\trender.ClearStencil()")
                        .AppendLine("\t\trender.SetStencilEnable(true)")
                        .AppendLine("\t\trender.OverrideColorWriteEnable(true, false)")
                        .AppendLine("\t\trender.OverrideAlphaWriteEnable(true, false)")
                        .AppendLine("\t\trender.SetMaterial(backupStencilMat)")
                        .AppendLine("\t\tbackupMatrix:Identity()")
                        .AppendLine("\t\tbackupMatrix:Translate(ent:GetPos())")
                        .AppendLine("\t\tbackupMatrix:Rotate(ent:GetAngles())")
                        .AppendLine("\t\tcam.PushModelMatrix(backupMatrix)")
                        .AppendLine("\t\t\tmesh.Begin(MATERIAL_TRIANGLES, #backupTris / 3)")
                        .AppendLine("\t\t\tfor i = 1, #backupTris do mesh.Position(backupTris[i]) mesh.AdvanceVertex() end")
                        .AppendLine("\t\t\tmesh.End()")
                        .AppendLine("\t\tcam.PopModelMatrix()")
                        .AppendLine("\t\trender.OverrideAlphaWriteEnable(false, false)")
                        .AppendLine("\t\trender.OverrideColorWriteEnable(false, false)")
                        .AppendLine("\t\trender.SetStencilCompareFunction(STENCIL_EQUAL)")
                        .AppendLine("\t\trender.SetStencilPassOperation(STENCIL_KEEP)")
                        .AppendLine("\t\tcam.IgnoreZ(true)")
                        .AppendLine("\t\t\trender.SetMaterial(backupRetMat)")
                        .AppendLine("\t\t\trender.DrawQuad(p - r + up, p + r + up, p + r - up, p - r - up, backupWhite)")
                        .AppendLine("\t\t\trender.DrawQuad(p - r + up, p + r + up, p + r - up, p - r - up, backupWhite)")
                        .AppendLine("\t\tcam.IgnoreZ(false)")
                        .AppendLine("\t\trender.SetStencilEnable(false)")
                        .AppendLine("\tend");
                }
            }
            sb.AppendLine()
                .AppendLine("\tCustomizableWeaponry.pipScopeLenses = CustomizableWeaponry.pipScopeLenses or {}")
                .AppendLine($"\tCustomizableWeaponry.pipScopeLenses[\"models/{AttachmentPackModels}{className}.mdl\"] = {{")
                .AppendLine($"\t\tbone = \"{mount}\",")
                .AppendLine($"\t\tcenter = {V(c)},")
                .AppendLine($"\t\tuAxis = {V(u)},")
                .AppendLine($"\t\tvAxis = {V(v)},")
                .AppendLine("\t}")
                .AppendLine()
                .AppendLine($"\tlocal reticle = surface.GetTextureID(\"{reticle}\")")
                .AppendLine($"\tlocal blankMask = surface.GetTextureID(\"{AttachmentPackMaterials}/reticles/blank_shadow_mask\")")
                .AppendLine("\tatt.zoomTextures = {[1] = {tex = reticle, offset = {0, 1}}}")
                .AppendLine("\tatt.newTelescopicsFOV = true")
                .AppendLine("\tatt.shadowMaskConfig = {")
                .AppendLine("\t\ttextureID = blankMask,")
                .AppendLine("\t\tw = 768, h = 768, wOff = 2048, hOff = 2048,")
                .AppendLine("\t\tmaxOffset = 0, maskMaxStrength = 0, maxZoom = 0,")
                .AppendLine("\t\tposX = 1, posY = 1, flipAngles = false")
                .AppendLine("\t}")
                .AppendLine()
                .AppendLine("\tlocal scopeRT = {")
                .AppendLine($"\t\tfov = {N(fov)},")
                .AppendLine("\t\taimPos = att.aimPos[1],")
                .AppendLine("\t\tshadowMaskConfig = att.shadowMaskConfig,")
                .AppendLine("\t\tdrawReticle = function(wep, size)")
                .AppendLine("\t\t\tsurface.SetDrawColor(255, 255, 255, 255)")
                .AppendLine("\t\t\tsurface.SetTexture(reticle)");
            var nativeSide = ReticleNativeSide.TryGetValue(reticle, out var ns) ? ns : 0;
            if (!fixedLensScale && nativeSide > 0)
            {
                var yShift = retYShift / retScale;
                sb.AppendLine($"\t\t\tlocal rs = CodIW7Reticle and CodIW7Reticle.Side(wep, size, {nativeSide}) or size * {N(retScale)}")
                    .AppendLine("\t\t\tlocal ox = (size - rs) * 0.5")
                    .AppendLine($"\t\t\tlocal oy = (size - rs) * 0.5 + rs * {N(yShift)}")
                    .AppendLine("\t\t\tsurface.DrawTexturedRect(ox, oy, rs, rs)");
            }
            else if (MathF.Abs(retScale - 1f) < 0.001f && MathF.Abs(retYShift) < 0.001f)
            {
                sb.AppendLine("\t\t\tsurface.DrawTexturedRect(0, 0, size, size)");
            }
            else
            {
                sb.AppendLine($"\t\t\tlocal rs = size * {N(retScale)}")
                    .AppendLine("\t\t\tlocal ox = (size - rs) * 0.5")
                    .AppendLine($"\t\t\tlocal oy = (size - rs) * 0.5 + size * {N(retYShift)}")
                    .AppendLine("\t\t\tsurface.DrawTexturedRect(ox, oy, rs, rs)");
            }
            sb.AppendLine("\t\tend")
                .AppendLine("\t}")
                .AppendLine()
                .AppendLine("\tfunction att:drawRenderTarget()")
                .AppendLine("\t\tlocal aimingMain = self:canSeeThroughTelescopics(att.aimPos[1])")
                .AppendLine("\t\tlocal vmModels = self.AttachmentModelsVM")
                .AppendLine("\t\tlocal data = vmModels and vmModels[att.name]")
                .AppendLine("\t\tlocal ent = data and data.ent")
                .AppendLine("\t\tif IsValid(ent) then")
                .AppendLine("\t\t\tif ent._rtSubMat == nil then")
                .AppendLine("\t\t\t\tent._rtSubMat = false")
                .AppendLine("\t\t\t\tfor idx, matName in ipairs(ent:GetMaterials()) do")
                .AppendLine("\t\t\t\t\tif string.sub(matName, -3) == \"/rt\" or matName == \"rt\" then")
                .AppendLine("\t\t\t\t\t\tent._rtSubMat = idx - 1")
                .AppendLine("\t\t\t\t\t\tbreak")
                .AppendLine("\t\t\t\t\tend")
                .AppendLine("\t\t\t\tend")
                .AppendLine("\t\t\tend")
                .AppendLine("\t\t\tif ent._rtSubMat ~= false then")
                .AppendLine("\t\t\t\tlocal wantIdle = not aimingMain")
                .AppendLine("\t\t\t\tif ent._rtIdleActive ~= wantIdle then")
                .AppendLine("\t\t\t\t\tent._rtIdleActive = wantIdle")
                .AppendLine($"\t\t\t\t\tent:SetSubMaterial(ent._rtSubMat, wantIdle and \"{AttachmentPackMaterials}/digital_lens_idle\" or \"\")")
                .AppendLine("\t\t\t\tend")
                .AppendLine("\t\t\tend")
                .AppendLine("\t\tend")
                .AppendLine("\t\tif not aimingMain then return end");
            if (isThermal)
                sb.AppendLine("\t\tif CodIW7Reticle and CodIW7Reticle.RenderThermal then CodIW7Reticle.RenderThermal(self, scopeRT) else self:renderTelescopicsRT(scopeRT) end");
            else
                sb.AppendLine("\t\tself:renderTelescopicsRT(scopeRT)");
            sb.AppendLine("\tend");
        }
        sb.AppendLine("end");
        if (isVmh)
        {
            sb.AppendLine()
                .AppendLine("function att:attachFunc()")
                .AppendLine("\tself._vmhZoomed = true")
                .AppendLine("\tself._vmhZoomFrac = 1")
                .AppendLine("\tself._vmhAnimStart = nil")
                .AppendLine("\tself.OverrideAimMouseSens = 0.65")
                .AppendLine("\tself.SimpleTelescopicsFOV = 16")
                .AppendLine("\tself.AimViewModelFOV = 56")
                .AppendLine("\tself.ZoomAmount = 16")
                .AppendLine("\tself.BlurOnAim = true")
                .AppendLine("\tself.ZoomTextures = att.zoomTextures")
                .AppendLine("end")
                .AppendLine()
                .AppendLine("function att:detachFunc()")
                .AppendLine("\tlocal data = CLIENT and self.AttachmentModelsVM and self.AttachmentModelsVM[att.name]")
                .AppendLine("\tif data and IsValid(data.ent) then")
                .AppendLine("\t\tif data.ent._rtSubMat then")
                .AppendLine("\t\t\tdata.ent:SetSubMaterial(data.ent._rtSubMat, \"\")")
                .AppendLine("\t\t\tdata.ent._rtIdleActive = nil")
                .AppendLine("\t\tend")
                .AppendLine("\t\tif data.ent._vmhFlipBone then")
                .AppendLine("\t\t\tdata.ent:ManipulateBoneAngles(data.ent._vmhFlipBone, Angle(0, 0, 0))")
                .AppendLine("\t\tend")
                .AppendLine("\tend")
                .AppendLine("\tself._vmhZoomed = nil")
                .AppendLine("\tself._vmhZoomFrac = nil")
                .AppendLine("\tself._vmhAnimStart = nil")
                .AppendLine("\tself.OverrideAimMouseSens = nil")
                .AppendLine("\tself.SimpleTelescopicsFOV = nil")
                .AppendLine("\tself.AimViewModelFOV = self.AimViewModelFOV_Orig")
                .AppendLine("\tself.ZoomAmount = self.ZoomAmount_Orig")
                .AppendLine("\tself.BlurOnAim = false")
                .AppendLine("\tself.ZoomTextures = nil")
                .AppendLine("end");
        }
        else if (optic)
        {
            sb.AppendLine()
                .AppendLine("function att:attachFunc()")
                .AppendLine("\tself.OverrideAimMouseSens = 0.35")
                .AppendLine($"\tself.SimpleTelescopicsFOV = {N(fov + 2)}")
                .AppendLine($"\tself.AimViewModelFOV = {(isThermal ? 56 : 48)}")
                .AppendLine("\tself.BlurOnAim = true")
                .AppendLine("\tself.ZoomTextures = att.zoomTextures")
                .AppendLine("end")
                .AppendLine()
                .AppendLine("function att:detachFunc()")
                .AppendLine("\tlocal data = CLIENT and self.AttachmentModelsVM and self.AttachmentModelsVM[att.name]")
                .AppendLine("\tif data and IsValid(data.ent) and data.ent._rtSubMat then")
                .AppendLine("\t\tdata.ent:SetSubMaterial(data.ent._rtSubMat, \"\")")
                .AppendLine("\t\tdata.ent._rtIdleActive = nil")
                .AppendLine("\tend")
                .AppendLine("\tself.OverrideAimMouseSens = nil")
                .AppendLine("\tself.SimpleTelescopicsFOV = nil")
                .AppendLine("\tself.AimViewModelFOV = self.AimViewModelFOV_Orig")
                .AppendLine("\tself.BlurOnAim = false")
                .AppendLine("\tself.ZoomTextures = nil")
                .AppendLine("end");
        }
        sb.AppendLine()
            .AppendLine("CustomizableWeaponry:registerAttachment(att)");
        return sb.ToString();
    }

    private static string Cw25AttachmentLua(string mount, string className, string token, string category, string display,
        IReadOnlyDictionary<string, float>? mods)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"-- mount: {mount}")
            .AppendLine("local att = {}")
            .AppendLine($"att.name = \"{className}\"")
            .AppendLine($"att.displayName = \"{MwBaseLua.LuaString(display)}\"")
            .AppendLine($"att.displayNameShort = \"{MwBaseLua.LuaString(Cw25Lua.ShortName(display))}\"");
        var isSilencer = category == "muzzles" && (token.Contains("silencer", StringComparison.OrdinalIgnoreCase) || token.Contains("sup", StringComparison.OrdinalIgnoreCase));
        if (isSilencer) sb.AppendLine("att.isSuppressor = true");
        var statBlock = Cw25Lua.StatModifiersBlock(mods);
        if (statBlock.Length == 0)
        {
            statBlock = category == "muzzles"
                ? (isSilencer ? "{RecoilMult = -0.15, DamageMult = -0.05}" : "{RecoilMult = -0.1, HipSpreadMult = -0.08}")
                : "{RecoilMult = -0.12, VelocitySensitivityMult = -0.1}";
        }
        sb.AppendLine($"att.statModifiers = {statBlock}");
        if (isSilencer)
        {
            sb.AppendLine()
                .AppendLine("if CLIENT then")
                .AppendLine("\tatt.description = {[1] = {t = \"Decreases firing noise.\", c = CustomizableWeaponry.textColors.POSITIVE}}")
                .AppendLine("end")
                .AppendLine()
                .AppendLine("function att:attachFunc()")
                .AppendLine("\tself.dt.Suppressed = true")
                .AppendLine("end")
                .AppendLine()
                .AppendLine("function att:detachFunc()")
                .AppendLine("\tself:resetSuppressorStatus()")
                .AppendLine("end");
        }
        sb.AppendLine()
            .AppendLine("CustomizableWeaponry:registerAttachment(att)");
        return sb.ToString();
    }
}
