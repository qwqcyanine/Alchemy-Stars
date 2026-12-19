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
            ["$pp_colour_addr"] = -0.03,
            ["$pp_colour_addg"] = 0.04,
            ["$pp_colour_addb"] = 0.13,
            ["$pp_colour_brightness"] = -0.06,
            ["$pp_colour_contrast"] = 1.2,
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
        local thermalActive = false
        local thermalInPass = false
        local thermalOwner = nil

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
                render.UpdateScreenEffectTexture()
                local fb = render.GetScreenEffectTexture()
                if fb then flirColdMat:SetTexture("$fbtexture", fb) end
                cam.Start2D()
                    local w, h = ScrW(), ScrH()
                    surface.SetMaterial(flirColdMat)
                    surface.SetDrawColor(255, 255, 255, 255)
                    surface.DrawTexturedRect(0, 0, w, h)
                    surface.SetDrawColor(20, 65, 95, 28)
                    for y = 0, h - 1, 4 do
                        surface.DrawRect(0, y, w, 1)
                    end
                cam.End2D()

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
            render.SetColorModulation(1, 1, 1)
            render.MaterialOverride(nil)
            render.SuppressEngineLighting(false)
            thermalInPass = false
            if not ok then ErrorNoHalt("[CodIW7Thermal] " .. tostring(err) .. "\n") end
        end)

        function CodIW7Reticle.RenderThermal(wep, scopeRT)
            if not (IsValid(wep) and wep.renderTelescopicsRT) then return end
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

    private static string InsertCw25Icon(string lua, string? icon) => icon is null
        ? lua
        : lua.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("if CLIENT then\n", $"if CLIENT then\n    att.displayIcon = surface.GetTextureID(\"{icon}\")\n", StringComparison.Ordinal);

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
        float fov = baseClass switch { "att_optic_10x" => 4f, "att_optic_4x" => 9f, "att_hybrid_3x" => 8.5f, "att_optic_2x" => 9.5f, _ => 9.5f };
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
            .AppendLine($"att.FOVModifier = {(isVmh ? 24 : optic ? 20 : 15)}")
            .AppendLine("att.isSight = true")
            .AppendLine("att.SpeedDec = 1");
        if (!optic || isVmh)
        {
            sb.AppendLine("att.colorType = CustomizableWeaponry.colorableParts.COLOR_TYPE_SIGHT");
            if (aperture.Count > 0)
            {
                sb.AppendLine("att.stencilAperture = {")
                    .AppendLine(string.Join(",\n", aperture.Select(v => "    " + V(v))))
                    .AppendLine("}");
            }
        }
        sb.AppendLine("if CLIENT then");
        if (!optic)
        {
            // Authentic COD13 reticle-to-aperture ratio at 100u collimation plane (measured from lens aperture & PNG active fraction).
            var retSize = isElo ? "1.85" : isPhase ? "1.8" : isVr ? "2.0" : "1.9";
            sb.AppendLine($"    att.reticle = \"{reticle}\"")
                .AppendLine($"    att._reticleSize = {retSize}");
            if (isElo)
            {
                sb.AppendLine("    local eloDefaultColor = Color(255, 160, 45, 255)")
                    .AppendLine("    function att:drawReticle()")
                    .AppendLine("        local sc = self.SightColors and self.SightColors[att.name]")
                    .AppendLine("        local parts = CustomizableWeaponry.colorableParts")
                    .AppendLine("        local def = parts and parts.defaultColors and parts.defaultColors[att.colorType]")
                    .AppendLine("        if sc and sc == def then")
                    .AppendLine("            local saved = sc.color")
                    .AppendLine("            sc.color = eloDefaultColor")
                    .AppendLine($"            self:drawSimpleReticle(att, self.{aimKey}Pos, self.{aimKey}Ang, 1)")
                    .AppendLine("            sc.color = saved")
                    .AppendLine("        else")
                    .AppendLine($"            self:drawSimpleReticle(att, self.{aimKey}Pos, self.{aimKey}Ang, 1)")
                    .AppendLine("        end")
                    .AppendLine("    end");
            }
            else
            {
                sb.AppendLine("    function att:drawReticle()")
                    .AppendLine($"        self:drawSimpleReticle(att, self.{aimKey}Pos, self.{aimKey}Ang, 1)")
                    .AppendLine("    end");
            }
        }
        else if (isVmh)
        {
            var (c, u, v) = pip!.Value;
            var uprightBind = className.Contains("noalt", StringComparison.OrdinalIgnoreCase);
            var flipOnLine = uprightBind
                ? "    local flipOnKeys  = {-90, -90, -85.7, -74.9, -59.2, -41.8, -24.5, -9.8, 0, 0}"
                : "    local flipOnKeys  = {0, 0, 4.3, 15.1, 30.8, 48.2, 65.5, 80.2, 90, 90}";
            var flipOffLine = uprightBind
                ? "    local flipOffKeys = {0, -6.6, -23.7, -46.4, -70.3, -90, -83.0, -83.8, -85.8, -88.0, -90}"
                : "    local flipOffKeys = {90, 83.4, 66.3, 43.6, 19.7, 0, 7.0, 6.2, 4.2, 2.0, 0}";
            var steadyDegExpr = uprightBind ? "(self._vmhZoomed and 0 or -90)" : "(self._vmhZoomed and 90 or 0)";
            sb.AppendLine("    att.description = {")
                .AppendLine("        [1] = {t = \"Integrated 1x-2x flip-up magnifier optic.\", c = CustomizableWeaponry.textColors.POSITIVE},")
                .AppendLine("        [2] = {t = \"Press [E] while aiming to toggle 1x / 2x zoom.\", c = CustomizableWeaponry.textColors.POSITIVE}")
                .AppendLine("    }")
                .AppendLine($"    att.reticle = \"{vmh1xReticle}\"")
                .AppendLine("    att._reticleSize = 1.9")
                .AppendLine("    CustomizableWeaponry.pipScopeLenses = CustomizableWeaponry.pipScopeLenses or {}")
                .AppendLine($"    CustomizableWeaponry.pipScopeLenses[\"models/{AttachmentPackModels}{className}.mdl\"] = {{")
                .AppendLine($"        bone = \"{mount}\",")
                .AppendLine($"        center = {V(c)},")
                .AppendLine($"        uAxis = {V(u)},")
                .AppendLine($"        vAxis = {V(v)},")
                .AppendLine("    }")
                .AppendLine("    hook.Add(\"PlayerBindPress\", \"CodIW7VmhZoomBind\", function(ply, bind, pressed)")
                .AppendLine("        if not pressed or not string.find(bind, \"+use\", 1, true) then return end")
                .AppendLine("        local wep = IsValid(ply) and ply:GetActiveWeapon()")
                .AppendLine("        if not IsValid(wep) or not (wep.dt and wep.dt.State == CW_AIMING) then return end")
                .AppendLine("        if not (wep.ActiveAttachments and (wep.ActiveAttachments[\"att_cod_vmh\"] or wep.ActiveAttachments[\"att_cod_vmh_noalt\"])) then return end")
                .AppendLine("        if wep.dt and wep.dt.M203Active then return end")
                .AppendLine("        if wep.isReloading and wep:isReloading() then return end")
                .AppendLine("        wep._vmhPendingToggle = true")
                .AppendLine("        wep.HighReadyLastUse = 0")
                .AppendLine("        return true")
                .AppendLine("    end)")
                .AppendLine($"    local reticle2x = surface.GetTextureID(\"{reticle}\")")
                .AppendLine($"    local blankMask = surface.GetTextureID(\"{AttachmentPackMaterials}/reticles/blank_shadow_mask\")")
                .AppendLine("    att.newTelescopicsFOV = true")
                .AppendLine("    att.shadowMaskConfig = {")
                .AppendLine("        textureID = blankMask,")
                .AppendLine("        w = 768, h = 768, wOff = 2048, hOff = 2048,")
                .AppendLine("        maxOffset = 0, maskMaxStrength = 0, maxZoom = 0,")
                .AppendLine("        posX = 1, posY = 1, flipAngles = false")
                .AppendLine("    }")
                .AppendLine("    -- Exact IW7 j_flip_magnifier keyframe curves calibrated to the model's j_flip_magnifier bind angle.")
                .AppendLine(flipOnLine)
                .AppendLine(flipOffLine)
                .AppendLine("    local function sampleCurve(keys, frac)")
                .AppendLine("        local n = #keys")
                .AppendLine("        local pos = math.Clamp(frac, 0, 1) * (n - 1) + 1")
                .AppendLine("        local i0 = math.floor(pos)")
                .AppendLine("        local i1 = math.min(i0 + 1, n)")
                .AppendLine("        return Lerp(pos - i0, keys[i0], keys[i1])")
                .AppendLine("    end")
                .AppendLine("    local scopeRT = {")
                .AppendLine("        fov = 8.5,")
                .AppendLine("        aimPos = att.aimPos[1],")
                .AppendLine("        shadowMaskConfig = att.shadowMaskConfig,")
                .AppendLine("        drawReticle = function(wep, size)")
                .AppendLine("            local zf = wep._vmhZoomFrac == nil and 1 or wep._vmhZoomFrac")
                .AppendLine("            local alpha = math.Clamp((zf - 0.35) / 0.45, 0, 1) * 255")
                .AppendLine("            local rSize = size * 0.52")
                .AppendLine("            local ox = (size - rSize) * 0.5")
                .AppendLine("            local oy = (size - rSize) * 0.5 - size * 0.045")
                .AppendLine("            surface.SetDrawColor(255, 255, 255, alpha)")
                .AppendLine("            surface.SetTexture(reticle2x)")
                .AppendLine("            surface.DrawTexturedRect(ox, oy, rSize, rSize)")
                .AppendLine("        end")
                .AppendLine("    }")
                .AppendLine("    function att:drawReticle()")
                .AppendLine("        local zf = self._vmhZoomFrac == nil and 1 or self._vmhZoomFrac")
                .AppendLine("        if zf >= 0.45 then return end")
                .AppendLine($"        self:drawSimpleReticle(att, self.{aimKey}Pos, self.{aimKey}Ang, 1)")
                .AppendLine("    end")
                .AppendLine("    function att:drawRenderTarget()")
                .AppendLine("        if self._vmhZoomed == nil then self._vmhZoomed = true self._vmhZoomFrac = 1 end")
                .AppendLine("        local owner = self:GetOwner()")
                .AppendLine("        local isAiming = self.dt and self.dt.State == CW_AIMING and not (self.dt and self.dt.M203Active)")
                .AppendLine("        local useDown = IsValid(owner) and owner:KeyDown(IN_USE)")
                .AppendLine("        local wantToggle = self._vmhPendingToggle")
                .AppendLine("        self._vmhPendingToggle = nil")
                .AppendLine("        if not wantToggle and isAiming and useDown and not self._vmhUseHeld then")
                .AppendLine("            wantToggle = true")
                .AppendLine("        end")
                .AppendLine("        if wantToggle and isAiming and not (self.isReloading and self:isReloading()) then")
                .AppendLine("            self._vmhZoomed = not self._vmhZoomed")
                .AppendLine("            self._vmhAnimStart = UnPredictedCurTime()")
                .AppendLine("            self._vmhAnimTo2x = self._vmhZoomed")
                .AppendLine("            self.HighReadyLastUse = 0")
                .AppendLine("            self:EmitSound(\"CW_TAKEAIM\", 60, self._vmhZoomed and 115 or 95)")
                .AppendLine("        end")
                .AppendLine("        self._vmhUseHeld = useDown")
                .AppendLine("        local target = self._vmhZoomed and 1 or 0")
                .AppendLine("        local dt = FrameTime()")
                .AppendLine("        local cur = self._vmhZoomFrac == nil and 1 or self._vmhZoomFrac")
                .AppendLine("        local rate = self._vmhZoomed and (1 / 0.34) or (1 / 0.28)")
                .AppendLine("        cur = math.Approach(cur, target, dt * rate)")
                .AppendLine("        self._vmhZoomFrac = cur")
                .AppendLine("        local smoothT = cur * cur * (3 - 2 * cur)")
                .AppendLine("        -- Smooth 1x <-> 2x magnification & sensitivity transition (true 2x optical zoom at fov 8.5)")
                .AppendLine("        scopeRT.fov = Lerp(smoothT, 18, 8.5)")
                .AppendLine("        att.FOVModifier = Lerp(smoothT, 12, 24)")
                .AppendLine("        self.AimFOV = att.FOVModifier")
                .AppendLine("        self.AimViewModelFOV = Lerp(smoothT, 52, 44)")
                .AppendLine("        self.OverrideAimMouseSens = smoothT > 0.05 and Lerp(smoothT, 0.95, 0.55) or nil")
                .AppendLine("        self.SimpleTelescopicsFOV = Lerp(smoothT, 22, 11)")
                .AppendLine("        self.BlurOnAim = smoothT > 0.5")
                .AppendLine("        -- Drive j_flip_magnifier along the authentic IW7 flip curve & force bone-cache rebuild after SetAngles")
                .AppendLine("        local vmModels = self.AttachmentModelsVM")
                .AppendLine("        local data = vmModels and vmModels[att.name]")
                .AppendLine("        if data then")
                .AppendLine("            data.animated = true")
                .AppendLine("            data._wmDirty = true")
                .AppendLine("        end")
                .AppendLine("        local ent = data and data.ent")
                .AppendLine("        local aimingMain = self:canSeeThroughTelescopics(att.aimPos[1])")
                .AppendLine("        local showPip = aimingMain and cur >= 0.35")
                .AppendLine("        if IsValid(ent) then")
                .AppendLine("            if ent._vmhFlipBone == nil then")
                .AppendLine("                ent._vmhFlipBone = ent:LookupBone(\"j_flip_magnifier\") or false")
                .AppendLine("            end")
                .AppendLine("            if ent._vmhFlipBone ~= false then")
                .AppendLine("                local deg")
                .AppendLine("                if self._vmhAnimStart then")
                .AppendLine("                    local dur = self._vmhAnimTo2x and 0.44 or 0.37")
                .AppendLine("                    local af = (UnPredictedCurTime() - self._vmhAnimStart) / dur")
                .AppendLine("                    deg = sampleCurve(self._vmhAnimTo2x and flipOnKeys or flipOffKeys, af)")
                .AppendLine("                    if af >= 1 then self._vmhAnimStart = nil end")
                .AppendLine("                else")
                .AppendLine($"                    deg = {steadyDegExpr}")
                .AppendLine("                end")
                .AppendLine("                ent:ManipulateBoneAngles(ent._vmhFlipBone, Angle(deg, 0, 0))")
                .AppendLine("                ent:InvalidateBoneCache()")
                .AppendLine("            end")
                .AppendLine("            if ent._rtSubMat == nil then")
                .AppendLine("                ent._rtSubMat = false")
                .AppendLine("                for idx, matName in ipairs(ent:GetMaterials()) do")
                .AppendLine("                    if string.sub(matName, -3) == \"/rt\" or matName == \"rt\" then")
                .AppendLine("                        ent._rtSubMat = idx - 1")
                .AppendLine("                        break")
                .AppendLine("                    end")
                .AppendLine("                end")
                .AppendLine("            end")
                .AppendLine("            if ent._rtSubMat ~= false then")
                .AppendLine("                local wantIdle = not showPip")
                .AppendLine("                if ent._rtIdleActive ~= wantIdle then")
                .AppendLine("                    ent._rtIdleActive = wantIdle")
                .AppendLine($"                    ent:SetSubMaterial(ent._rtSubMat, wantIdle and \"{AttachmentPackMaterials}/digital_lens_idle\" or \"\")")
                .AppendLine("                end")
                .AppendLine("            end")
                .AppendLine("        end")
                .AppendLine("        if not showPip then return end")
                .AppendLine("        self:renderTelescopicsRT(scopeRT)")
                .AppendLine("    end");
        }
        else
        {
            var (c, u, v) = pip!.Value;
            var isThermal = token.Contains("therm", StringComparison.OrdinalIgnoreCase);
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
                sb.AppendLine("    att.description = {")
                    .AppendLine("        [1] = {t = \"Provides magnified digital optic.\", c = CustomizableWeaponry.textColors.POSITIVE},")
                    .AppendLine("        [2] = {t = \"Has right-side backup sight. Hold USE while aiming to toggle.\", c = CustomizableWeaponry.textColors.POSITIVE}")
                    .AppendLine("    }");
                if (bk2.Aperture.Count > 0)
                {
                    sb.AppendLine($"    local backupRetMat = Material(\"{bk2.Reticle}\")")
                        .AppendLine("    local backupStencilMat = CreateMaterial(\"cw25_canted_stencil_\" .. att.name, \"UnlitGeneric\", {[\"$basetexture\"] = \"color/white\", [\"$model\"] = \"1\"})")
                        .AppendLine("    local backupTris = {")
                        .AppendLine(string.Join(",\n", bk2.Aperture.Select(pt => "        " + V(pt))))
                        .AppendLine("    }")
                        .AppendLine("    local backupWhite = Color(255, 255, 255, 255)")
                        .AppendLine("    local backupMatrix = Matrix()")
                        .AppendLine("    function att:drawReticle()")
                        .AppendLine("        if not (self.isUsingBackupSights and self:isUsingBackupSights()) then return end")
                        .AppendLine("        if not self:isReticleActive() or self:isReloading() then return end")
                        .AppendLine("        local state = self.dt and self.dt.State")
                        .AppendLine("        if state == CW_CUSTOMIZE or state == CW_HOLSTER_START then return end")
                        .AppendLine("        local vm = self.CW_VM")
                        .AppendLine("        local data = self.AttachmentModelsVM and self.AttachmentModelsVM[att.name]")
                        .AppendLine("        local ent = data and data.ent")
                        .AppendLine("        local bk = self.BackupSights and self.BackupSights[att.name]")
                        .AppendLine("        if not (IsValid(vm) and IsValid(ent) and bk) then return end")
                        .AppendLine("        local ang = vm:GetAngles()")
                        .AppendLine("        local zero = bk[2]")
                        .AppendLine("        if zero then")
                        .AppendLine("            ang:RotateAroundAxis(ang:Forward(), -zero.z)")
                        .AppendLine("            ang:RotateAroundAxis(ang:Up(), -zero.y)")
                        .AppendLine("            ang:RotateAroundAxis(ang:Right(), -zero.x)")
                        .AppendLine("        end")
                        .AppendLine("        local p = EyePos() + ang:Forward() * 100")
                        .AppendLine("        local r = ang:Right() * 0.65")
                        .AppendLine("        local up = ang:Up() * 0.65")
                        .AppendLine("        render.SetStencilWriteMask(0xFF)")
                        .AppendLine("        render.SetStencilTestMask(0xFF)")
                        .AppendLine("        render.SetStencilReferenceValue(1)")
                        .AppendLine("        render.SetStencilCompareFunction(STENCIL_ALWAYS)")
                        .AppendLine("        render.SetStencilPassOperation(STENCIL_REPLACE)")
                        .AppendLine("        render.SetStencilFailOperation(STENCIL_KEEP)")
                        .AppendLine("        render.SetStencilZFailOperation(STENCIL_KEEP)")
                        .AppendLine("        render.ClearStencil()")
                        .AppendLine("        render.SetStencilEnable(true)")
                        .AppendLine("        render.OverrideColorWriteEnable(true, false)")
                        .AppendLine("        render.OverrideAlphaWriteEnable(true, false)")
                        .AppendLine("        render.SetMaterial(backupStencilMat)")
                        .AppendLine("        backupMatrix:Identity()")
                        .AppendLine("        backupMatrix:Translate(ent:GetPos())")
                        .AppendLine("        backupMatrix:Rotate(ent:GetAngles())")
                        .AppendLine("        cam.PushModelMatrix(backupMatrix)")
                        .AppendLine("            mesh.Begin(MATERIAL_TRIANGLES, #backupTris / 3)")
                        .AppendLine("            for i = 1, #backupTris do mesh.Position(backupTris[i]) mesh.AdvanceVertex() end")
                        .AppendLine("            mesh.End()")
                        .AppendLine("        cam.PopModelMatrix()")
                        .AppendLine("        render.OverrideAlphaWriteEnable(false, false)")
                        .AppendLine("        render.OverrideColorWriteEnable(false, false)")
                        .AppendLine("        render.SetStencilCompareFunction(STENCIL_EQUAL)")
                        .AppendLine("        render.SetStencilPassOperation(STENCIL_KEEP)")
                        .AppendLine("        cam.IgnoreZ(true)")
                        .AppendLine("            render.SetMaterial(backupRetMat)")
                        .AppendLine("            render.DrawQuad(p - r + up, p + r + up, p + r - up, p - r - up, backupWhite)")
                        .AppendLine("            render.DrawQuad(p - r + up, p + r + up, p + r - up, p - r - up, backupWhite)")
                        .AppendLine("        cam.IgnoreZ(false)")
                        .AppendLine("        render.SetStencilEnable(false)")
                        .AppendLine("    end");
                }
            }
            sb.AppendLine("    CustomizableWeaponry.pipScopeLenses = CustomizableWeaponry.pipScopeLenses or {}")
                .AppendLine($"    CustomizableWeaponry.pipScopeLenses[\"models/{AttachmentPackModels}{className}.mdl\"] = {{")
                .AppendLine($"        bone = \"{mount}\",")
                .AppendLine($"        center = {V(c)},")
                .AppendLine($"        uAxis = {V(u)},")
                .AppendLine($"        vAxis = {V(v)},")
                .AppendLine("    }")
                .AppendLine($"    local reticle = surface.GetTextureID(\"{reticle}\")")
                .AppendLine($"    local blankMask = surface.GetTextureID(\"{AttachmentPackMaterials}/reticles/blank_shadow_mask\")")
                .AppendLine("    att.newTelescopicsFOV = true")
                .AppendLine("    att.shadowMaskConfig = {")
                .AppendLine("        textureID = blankMask,")
                .AppendLine("        w = 768, h = 768, wOff = 2048, hOff = 2048,")
                .AppendLine("        maxOffset = 0, maskMaxStrength = 0, maxZoom = 0,")
                .AppendLine("        posX = 1, posY = 1, flipAngles = false")
                .AppendLine("    }")
                .AppendLine("    local scopeRT = {")
                .AppendLine($"        fov = {N(fov)},")
                .AppendLine("        aimPos = att.aimPos[1],")
                .AppendLine("        shadowMaskConfig = att.shadowMaskConfig,")
                .AppendLine("        drawReticle = function(wep, size)")
                .AppendLine("            surface.SetDrawColor(255, 255, 255, 255)")
                .AppendLine("            surface.SetTexture(reticle)");
            var nativeSide = ReticleNativeSide.TryGetValue(reticle, out var ns) ? ns : 0;
            if (!fixedLensScale && nativeSide > 0)
            {
                var yShift = retYShift / retScale;
                sb.AppendLine($"            local rs = CodIW7Reticle and CodIW7Reticle.Side(wep, size, {nativeSide}) or size * {N(retScale)}")
                    .AppendLine("            local ox = (size - rs) * 0.5")
                    .AppendLine($"            local oy = (size - rs) * 0.5 + rs * {N(yShift)}")
                    .AppendLine("            surface.DrawTexturedRect(ox, oy, rs, rs)");
            }
            else if (MathF.Abs(retScale - 1f) < 0.001f && MathF.Abs(retYShift) < 0.001f)
            {
                sb.AppendLine("            surface.DrawTexturedRect(0, 0, size, size)");
            }
            else
            {
                sb.AppendLine($"            local rs = size * {N(retScale)}")
                    .AppendLine("            local ox = (size - rs) * 0.5")
                    .AppendLine($"            local oy = (size - rs) * 0.5 + size * {N(retYShift)}")
                    .AppendLine("            surface.DrawTexturedRect(ox, oy, rs, rs)");
            }
            sb.AppendLine("        end")
                .AppendLine("    }")
                .AppendLine("    function att:drawRenderTarget()")
                .AppendLine("        local aimingMain = self:canSeeThroughTelescopics(att.aimPos[1])")
                .AppendLine("        local vmModels = self.AttachmentModelsVM")
                .AppendLine("        local data = vmModels and vmModels[att.name]")
                .AppendLine("        local ent = data and data.ent")
                .AppendLine("        if IsValid(ent) then")
                .AppendLine("            if ent._rtSubMat == nil then")
                .AppendLine("                ent._rtSubMat = false")
                .AppendLine("                for idx, matName in ipairs(ent:GetMaterials()) do")
                .AppendLine("                    if string.sub(matName, -3) == \"/rt\" or matName == \"rt\" then")
                .AppendLine("                        ent._rtSubMat = idx - 1")
                .AppendLine("                        break")
                .AppendLine("                    end")
                .AppendLine("                end")
                .AppendLine("            end")
                .AppendLine("            if ent._rtSubMat ~= false then")
                .AppendLine("                local wantIdle = not aimingMain")
                .AppendLine("                if ent._rtIdleActive ~= wantIdle then")
                .AppendLine("                    ent._rtIdleActive = wantIdle")
                .AppendLine($"                    ent:SetSubMaterial(ent._rtSubMat, wantIdle and \"{AttachmentPackMaterials}/digital_lens_idle\" or \"\")")
                .AppendLine("                end")
                .AppendLine("            end")
                .AppendLine("        end")
                .AppendLine("        if not aimingMain then return end");
            if (isThermal)
                sb.AppendLine("        if CodIW7Reticle and CodIW7Reticle.RenderThermal then CodIW7Reticle.RenderThermal(self, scopeRT) else self:renderTelescopicsRT(scopeRT) end");
            else
                sb.AppendLine("        self:renderTelescopicsRT(scopeRT)");
            sb.AppendLine("    end");
        }
        sb.AppendLine("end");
        if (isVmh)
        {
            sb.AppendLine("function att:attachFunc()")
                .AppendLine("    self._vmhZoomed = true")
                .AppendLine("    self._vmhZoomFrac = 1")
                .AppendLine("    self._vmhAnimStart = nil")
                .AppendLine("    att.FOVModifier = 24")
                .AppendLine("    self.OverrideAimMouseSens = 0.55")
                .AppendLine("    self.SimpleTelescopicsFOV = 11")
                .AppendLine("    self.AimViewModelFOV = 44")
                .AppendLine("    self.BlurOnAim = true")
                .AppendLine("end")
                .AppendLine("function att:detachFunc()")
                .AppendLine("    local data = CLIENT and self.AttachmentModelsVM and self.AttachmentModelsVM[att.name]")
                .AppendLine("    if data and IsValid(data.ent) then")
                .AppendLine("        if data.ent._rtSubMat then")
                .AppendLine("            data.ent:SetSubMaterial(data.ent._rtSubMat, \"\")")
                .AppendLine("            data.ent._rtIdleActive = nil")
                .AppendLine("        end")
                .AppendLine("        if data.ent._vmhFlipBone then")
                .AppendLine("            data.ent:ManipulateBoneAngles(data.ent._vmhFlipBone, Angle(0, 0, 0))")
                .AppendLine("        end")
                .AppendLine("    end")
                .AppendLine("    self._vmhZoomed = nil")
                .AppendLine("    self._vmhZoomFrac = nil")
                .AppendLine("    self._vmhAnimStart = nil")
                .AppendLine("    att.FOVModifier = 24")
                .AppendLine("    self.OverrideAimMouseSens = nil")
                .AppendLine("    self.SimpleTelescopicsFOV = nil")
                .AppendLine("    self.AimViewModelFOV = self.AimViewModelFOV_Orig")
                .AppendLine("    self.BlurOnAim = false")
                .AppendLine("end");
        }
        else if (optic)
        {
            sb.AppendLine("function att:attachFunc()")
                .AppendLine("    self.OverrideAimMouseSens = 0.35")
                .AppendLine($"    self.SimpleTelescopicsFOV = {N(fov + 2)}")
                .AppendLine("    self.AimViewModelFOV = 48")
                .AppendLine("    self.BlurOnAim = true")
                .AppendLine("end")
                .AppendLine("function att:detachFunc()")
                .AppendLine("    local data = CLIENT and self.AttachmentModelsVM and self.AttachmentModelsVM[att.name]")
                .AppendLine("    if data and IsValid(data.ent) and data.ent._rtSubMat then")
                .AppendLine("        data.ent:SetSubMaterial(data.ent._rtSubMat, \"\")")
                .AppendLine("        data.ent._rtIdleActive = nil")
                .AppendLine("    end")
                .AppendLine("    self.OverrideAimMouseSens = nil")
                .AppendLine("    self.SimpleTelescopicsFOV = nil")
                .AppendLine("    self.AimViewModelFOV = self.AimViewModelFOV_Orig")
                .AppendLine("    self.BlurOnAim = false")
                .AppendLine("end");
        }
        sb.AppendLine("CustomizableWeaponry:registerAttachment(att)");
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
        sb.AppendLine("if CLIENT then")
            .AppendLine("end");
        if (isSilencer)
        {
            sb.AppendLine("function att:attachFunc()")
                .AppendLine("    self:updateSoundTo(self.FireSoundSuppressed, CustomizableWeaponry.sounds.SUPPRESSED)")
                .AppendLine("    self.dt.Suppressed = true")
                .AppendLine("end")
                .AppendLine("function att:detachFunc()")
                .AppendLine("    self:restoreSound()")
                .AppendLine("    self.dt.Suppressed = false")
                .AppendLine("end");
        }
        sb.AppendLine("CustomizableWeaponry:registerAttachment(att)");
        return sb.ToString();
    }
}
