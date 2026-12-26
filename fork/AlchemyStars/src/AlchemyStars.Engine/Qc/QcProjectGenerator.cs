using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using Alchemist.UI;
using Cast.NET;
using Cast.NET.Nodes;
using RedFox.Graphics3D;
using RedFox.Graphics3D.Skeletal;
using static Alchemist.UI.CastNodeTraversal;

namespace AlchemyStars.Engine;

/// <param name="Parts">View hands, weapon receiver and attachments. Attachments sharing a root bone form one bodygroup; the first is the default.</param>
/// <param name="AnimationDirectory">Weapon CAST clips (idle, raise, reload…).</param>
/// <param name="LocomotionDirectory">Optional shared folder searched first for jog/walk/sprint/ADS layers.</param>
/// <param name="GripDirectory">Optional CoD attachment folder: each grip's tag_ik_loc_le_foregrip gets its own MW Base left-hand pose.</param>
/// <param name="StatsFile">Optional cod20_weapons.json (or its folder): COD20 damage/range/RPM/ADS/recoil and part modifiers for the MW Base Lua.</param>
/// <param name="IconDirectory">Optional saluki images/icon_attachment: MW Base parts get their CoD UI icon (ATTACHMENT.Icon).</param>
/// <param name="BlueprintDirectory">Optional saluki blueprint export (folders "&lt;model&gt;_&lt;base model&gt;"): MW Base official
/// layout writes them as a separate &lt;output&gt;_blueprints addon of cosmetic parts and injectors.</param>
/// <param name="SubCategory">MW Base spawn menu group (SWEP.SubCategory); empty = detected from the CoD class (sm_ -> Submachine Guns).</param>
/// <param name="Category">ARC9 spawn menu tab (SWEP.Category, attachment MenuCategory); empty = "ARC9 - Generated".</param>
/// <param name="BlueprintFilled">Blueprint CAST → copy with its magazine rounds filled (QcAmmoFiller), used for the mesh.</param>
/// <param name="ModelPath">Model path without prefix/extension, e.g. "weapons/mw3/pmike" → weapons/mw3/v_pmike.mdl + w_pmike.mdl. Blank = automatic.</param>
public sealed record QcProjectRequest(
    IReadOnlyList<ModelPartSpec> Parts,
    string AnimationDirectory,
    string LocomotionDirectory,
    string OutputDirectory,
    string ModelPath = "",
    string MaterialsPath = "",
    QcTarget Target = QcTarget.MwBase,
    QcLocomotionScale? Scale = null,
    bool ConvertMaterials = false,
    int MaterialMaxSize = 2048,
    bool IncludeHands = false,
    string PrintName = "",
    string SoundDirectory = "",
    QcMwLayout MwLayout = QcMwLayout.Official,
    string GripDirectory = "",
    string StatsFile = "",
    string IconDirectory = "",
    string BlueprintDirectory = "",
    IReadOnlyDictionary<string, string>? BlueprintFilled = null,
    string SubCategory = "",
    string Category = "",
    QcTrivia? Trivia = null,
    bool SurfaceGgx = false,
    string Author = "",
    string BlueprintVfxConfig = "",
    string MwBaseParticlesDirectory = "");

/// <summary>ARC9 SWEP.Trivia values typed by the user; blank Manufacturer/Caliber come from the CoD dump, other blanks are left out.</summary>
public sealed record QcTrivia(string Manufacturer = "", string Caliber = "", string Country = "", string Weight = "");

/// <summary>
/// MW Base project layout. Official = Source-Files-MW-Public (weapon_viewmodel.qc + includes, attachments as separate
/// bonemerged models). SingleFile = third-party packs like mw2_dm_sr25 (one v_/w_ QC, attachments as bodygroups).
/// </summary>
public enum QcMwLayout { Official, SingleFile }

/// <summary>Amplitude (0..1.5) of shared-locomotion weapon/camera motion per loop family.</summary>
public sealed record QcLocomotionScale(float Walk = 1, float Jog = 1, float Sprint = 0.5f, float SuperSprint = 0.5f)
{
    public float For(string layer) => layer switch
    {
        _ when layer.StartsWith("walk", StringComparison.Ordinal) => Walk,
        _ when layer.StartsWith("jog", StringComparison.Ordinal) => Jog,
        _ when layer.StartsWith("super_sprint", StringComparison.Ordinal) => SuperSprint,
        _ when layer.StartsWith("sprint", StringComparison.Ordinal) => Sprint,
        _ => 1,
    };
}

/// <summary>Which weapon base the QC targets. Values match the saved project index (0 was the removed "Both").</summary>
public enum QcTarget { MwBase = 1, Arc9 = 2, Cw25 = 3 }

public sealed record QcProjectResult(
    string ViewModelQc,
    string WorldModelQc,
    IReadOnlyList<string> Sequences,
    IReadOnlyList<string> Layers,
    IReadOnlyList<string> MissingLayers,
    IReadOnlyList<string>? AttachmentQcs = null,
    string? LuaDirectory = null,
    IReadOnlyList<string>? MaterialLog = null,
    CodSoundSet? Sounds = null,
    IReadOnlyList<string>? Notes = null);

/// <summary>
/// Writes a Source viewmodel + worldmodel QC project (Source-Files-MW-Public layout) with SMDs from CAST assets.
/// Names follow MW Base (attachments muzzle/shell_eject/camera, pose-parameter layers, 5004/9011/9021/9031 events);
/// attachment order (1 muzzle, 2 shell, 4 camera) and alias sequences (ready, enter_sights…) match ARC9 defaults.
/// </summary>
public static partial class QcProjectGenerator
{
    private const float Inches = 1 / 2.54f;
    private const float Fps = WorkspacePaths.StandardAnimationFramerate;
    private const string HandBone = "ValveBiped.Bip01_R_Hand";
    private const string LeftHandBone = "ValveBiped.Bip01_L_Hand";
    private static readonly IkChainSpec LeftIk = new("j_shoulder_le", "j_elbow_le", "j_wrist_le", "tag_ik_loc_le");
    private static readonly IkChainSpec RightIk = new("j_shoulder_ri", "j_elbow_ri", "j_wrist_ri", "tag_ik_loc_ri");

    // MW Base pose-parameter layers. Loops subtract their own first frame; poses are layered over idle and subtract idle.
    private static readonly (string Layer, string Source, bool Loop)[] LayerSources =
    [
        ("aim_offset", "ads_additive", false),
        ("jog_loop", "jog_loop", true),
        ("jog_offset", "jog_offset_additive", false),
        ("walk_loop", "walk_loop", true),
        ("walk_offset", "walk_offset_additive", false),
        ("sprint_loop", "sprint_loop", true),
        ("sprint_offset", "sprint_offset_additive", false),
        ("super_sprint_loop", "super_sprint_loop", true),
        ("super_sprint_offset", "super_sprint_offset_additive", false),
        ("freefall_loop", "freefall_loop", true),
        ("grip_ang_offset", "pose_l_gripang", false),
        ("grip_vert_offset", "pose_l_gripvert", false),
        ("grip_gl_offset", "pose_l_gl", false),
        ("grip_mk01_offset", "pose_l_mk01", false),
        ("empty_offset", "idle_empty", false),
    ];

    // MW Base plays these by name (Sprint_In/Sprint_Out are required: GetAnimLength errors without them).
    // Shared clips go from rest to the sprint pose, so they bake as weapon-only deltas over idle.
    private static readonly (string Sequence, string Source)[] Transitions =
    [
        ("sprint_in", "walk_to_sprint"), ("sprint_out", "sprint_to_walk"), ("jog_out", "jog_to_walk"),
        ("super_sprint_in", "walk_to_super_sprint"), ("super_sprint_out", "super_sprint_to_walk"),
    ];

    // MW Base layer -> pose parameter ARC9-COD2019 drives (CustomPoseParamsHandler: blend_move jog, blend_walk walk, empty).
    private static readonly Dictionary<string, string> Arc9Params = new()
    {
        ["jog_loop"] = "blend_move", ["jog_offset"] = "blend_move", ["walk_loop"] = "blend_walk", ["walk_offset"] = "blend_walk",
        ["empty_offset"] = "empty",
    };

    // upper > 1 scales the layer down: the parameter tops out at 1, so a_<layer> is never reached at full weight.
    // poses: a_<layer>_00..NN spread evenly over the blend instead of the a_<layer>_zero / a_<layer> pair.
    private static void LayerSequence(StringBuilder text, string layer, string name, string param, float upper = 1, int? poses = null)
    {
        text.AppendLine($"$sequence \"{name}\" {{");
        foreach (var animation in poses is { } count ? Enumerable.Range(0, count).Select(index => $"a_{layer}_{index:00}") : [$"a_{layer}_zero", $"a_{layer}"])
            text.AppendLine($"\t{animation}");
        text.AppendLine($"\tblendwidth {poses ?? 2}").AppendLine($"\tblend {param} 0 {Number(upper)}").AppendLine("\tdelta").AppendLine("\trealtime").AppendLine("}");
    }

    // ARC9 picks sequences by name automatically; these duplicate MW Base names under ARC9's.
    // No enter_sights/exit_sights: CoD's ads_up only moves tag_ads, so ARC9 would snap back to hip idle after it.
    // ARC9 ADS is procedural instead (IronSights solved by SolveSight).
    private static readonly (string Arc9, string Source)[] Arc9Aliases =
    [
        ("ready", "draw_first"),
        ("fire_empty", "fire_last"), ("bash", "melee_hit_01"), ("enter_sprint", "sprint_in"), ("exit_sprint", "sprint_out"),
    ];

    // Attachments in ARC9 QCA order (1 muzzle, 2 shell, 3 mag, 4 camera); MW Base looks them up by name.
    private static readonly (string Name, string[] Bones)[] AttachmentSlots =
    [
        ("muzzle", ["tag_flash"]), ("shell_eject", ["tag_brass"]), ("mag", ["j_mag1", "tag_mag_attach"]),
        ("camera", ["tag_camera", "tag_playerhelmet"]), ("reflex", ["tag_reflex"]), ("holo", ["tag_holo"]),
        ("scope", ["tag_scope"]), ("acog", ["tag_acog_2"]), ("hybrid", ["tag_hybrid"]), ("align", ["tag_align_gun"]),
        ("tag_sling", ["tag_sling"]), ("tag_weapon_focus", ["tag_weapon_focus"]),
    ];

    private static readonly string[] SkippedClips = ["branched", "transition", "additive", "pose", "settle", "non_loop", "override", "retracted", "hybrid", "nvg"];
    private static readonly string[] SequenceClips = [
        "idle", "raise", "pullout", "drop", "putaway", "fire", "rechamber", "reload", "inspect", "melee", "selectsemi", "ads_up", "ads_down",
        "gl_idle", "gl_to_gl", "gl_to_idle", "gl_togrenade", "gl_fromgrenade", "gl_draw", "gl_holster", "gl_raise", "gl_drop",
        "gl_fire", "gl_fire_ads", "gl_ads_up", "gl_ads_down", "gl_reload", "gl_reload_fast", "gl_inspect", "gl_melee", "gl_melee_hit",
        "gl_sprint_in", "gl_sprint_out", "gl_super_sprint_in", "gl_super_sprint_out", "gl_jog_out",
        "mk01_idle", "mk01_to_mk01", "mk01_to_idle", "mk01_draw", "mk01_holster",
        "mk01_fire", "mk01_fire_ads", "mk01_ads_up", "mk01_ads_down",
        "mk01_reload_start", "mk01_reload_loop", "mk01_reload_end", "mk01_inspect", "mk01_melee", "mk01_melee_hit",
        "mk01_sprint_in", "mk01_sprint_out", "mk01_super_sprint_in", "mk01_super_sprint_out", "mk01_jog_out",
    ];

    private static IReadOnlyList<(string Key, string Value)> Trivia(QcTrivia? typed, Cod20Stats? stats, Cod20Stats.Weapon? weapon)
    {
        typed ??= new();
        static string? Pick(string text, string? auto) => text.Trim() is { Length: > 0 } t ? t : auto;
        return new (string Key, string? Value)[]
        {
            ("Manufacturer", Pick(typed.Manufacturer, weapon is null ? null : stats!.Manufacturer(weapon))),
            ("Country of Origin", Pick(typed.Country, null)),
            ("Caliber", Pick(typed.Caliber, weapon is null ? null : stats!.Caliber(weapon))),
            ("Weight", Pick(typed.Weight, null)),
        }.Where(row => row.Value is not null).Select(row => (row.Key, row.Value!)).ToArray();
    }

    public static QcProjectResult Generate(QcProjectRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        CodFolders.Reset();
        var hands = request.Parts.SingleOrDefault(part => part.Kind == ModelPartKind.ViewHands)
            ?? throw new InvalidDataException("需要一个手臂模型 / Exactly one view-hands model is required.");
        var weapon = request.Parts.FirstOrDefault(part => part.Kind == ModelPartKind.Weapon)
            ?? throw new InvalidDataException("需要武器主体模型 / A weapon receiver model is required.");
        if (!Directory.Exists(request.AnimationDirectory))
            throw new DirectoryNotFoundException(request.AnimationDirectory);
        var weaponStem = PartStem(weapon.FilePath);
        // Default part first (QcAttachments.DefaultFirst); slots of optional extras (CoD grip tapes) start empty.
        var emptyDefaults = new List<bool>();
        var groups = request.Parts.Where(part => part.Kind == ModelPartKind.Attachment)
            .GroupBy(part => RootBone(part.FilePath), StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var parts = group.Select(part => (Part: part, Token: Token(PartStem(part.FilePath), weaponStem))).ToArray();
                parts = QcAttachments.DefaultFirst(parts, item => item.Token, out var emptyDefault);
                emptyDefaults.Add(emptyDefault);
                return parts;
            })
            .ToArray();

        var output = Path.GetFullPath(request.OutputDirectory);
        foreach (var folder in new[] { "", "anims", "meshes", "additives", "macros" })
            Directory.CreateDirectory(Path.Combine(output, folder));
        var staging = Path.Combine(Path.GetTempPath(), "AlchemyStarsQc", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var defaults = new[] { hands, weapon }.Concat(groups.Select(group => group[0].Part)).ToArray();
            var plan = Plan(defaults);
            var notes = new List<string>();
            var bones = plan.Skeleton.Bones.Select(bone => bone.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var receiver = Token(weaponStem, weaponStem);
            var mwOnly = request.Target == QcTarget.MwBase;
            var isArc9 = request.Target == QcTarget.Arc9;
            var isCw25 = request.Target == QcTarget.Cw25;
            // MW Base official layout: v_/w_ carry only the receiver; attachments become separate bonemerged models.
            // Single-file layout keeps them as viewmodel bodygroups (SWEP attachments set ATTACHMENT.Bodygroups).
            var separate = mwOnly && request.MwLayout == QcMwLayout.Official;
            // Official layout titles fragment sections like Source-Files-MW-Public; the other layouts stay unchanged.
            string Heading(string title) => separate ? $"// {title}\n\n" : "";
            var useMw = mwOnly;
            var useArc9 = isArc9;
            // ARC9-COD2019 drives aim_blend (0 hip, 1 ADS); MW Base drives aim_offset. CW 2.5 uses procedural sights.
            var aimParam = isArc9 ? "aim_blend" : "aim_offset";
            var (viewMeshes, worldMeshes, worldPlan) = WriteMeshes(output, staging, hands, weapon, receiver, groups, separate, request.IncludeHands, mwOnly);
            var isRevolver = IsRevolver(weaponStem, groups);
            if (isCw25)
                return GenerateCw25(request, output, staging, hands, weapon, weaponStem, receiver, groups, emptyDefaults, plan, viewMeshes, worldMeshes, worldPlan, bones, notes);

            // Animations
            var clips = Clips(request.AnimationDirectory);
            AliasNumberedRevolverReloads(clips);
            var idle = clips.GetValueOrDefault("idle") ?? throw new InvalidDataException("动画目录缺少 idle / Animation folder has no idle clip.");
            var lengths = new Dictionary<string, int> { ["idle"] = Bake(plan, idle, Path.Combine(output, "anims", "idle.smd")) };
            // IronSights only trims the CoD ADS hold pose (aim_offset) onto screen centre.
            var checkpoints = new Dictionary<string, int?>();
            var magSeats = new Dictionary<string, int>();
            var magSwaps = new Dictionary<string, int>();
            var basic = new StringBuilder();
            var adsSequences = new StringBuilder();
            var transitionIncludes = new StringBuilder();
            var sequences = new List<string>();
            var sequenceSources = new Dictionary<string, string>();
            foreach (var group in clips.Where(clip => SequenceName(clip.Key) is not null)
                .GroupBy(clip => clip.Key.StartsWith("ads_", StringComparison.Ordinal) ? clip.Key : string.Join('_', clip.Key.Split('_').Where(token => token != "ads")))
                .OrderBy(group => group.Key == "idle" ? 0 : 1)
                .ThenBy(group => group.Key, StringComparer.Ordinal))
            {
                var hip = group.FirstOrDefault(clip => clip.Key == group.Key);
                if (hip.Value is null) continue;
                var ads = group.FirstOrDefault(clip => clip.Key != hip.Key);
                var name = SequenceName(group.Key)!;
                if (sequences.Contains(name)) continue;
                if (hip.Key.StartsWith("pullout", StringComparison.Ordinal) && clips.ContainsKey("raise" + hip.Key[7..])) continue;
                if (hip.Key.StartsWith("putaway", StringComparison.Ordinal) && clips.ContainsKey("drop" + hip.Key[7..])) continue;
                if (hip.Key != "idle")
                    lengths[name] = Bake(plan, hip.Value, Path.Combine(output, "anims", hip.Key + ".smd"), basePose: idle);
                if (LastCheckpoint(hip.Value) is { } checkpoint) checkpoints[name] = checkpoint;
                if (useMw && name.StartsWith("reload", StringComparison.Ordinal) && MagSeatFrame(hip.Value) is { } seat) magSeats[name] = seat;
                if (MagSwapFrame(hip.Value) is { } swap) magSwaps[name] = swap;
                if (ads.Value is not null) Bake(plan, ads.Value, Path.Combine(output, "anims", ads.Key + ".smd"), basePose: idle);
                var eventLines = Events(hip.Value, name, emitShellEject: !isRevolver).ToArray();
                var body = new StringBuilder();
                // MW Base plays Ads_In on its own clock but swaps to Idle + aim_offset at cycle 0.5, and the client starts the
                // clip a frame or two after AimDelta (measured cycle 0.29 vs AimDelta 0.43), so the gun jumped at the swap.
                // When aim_offset carries the ads_up frames itself, ads_in is a held idle and the whole move follows AimDelta.
                // Same for ads_out: ads_down ends at hip while the lagging aim_offset still holds some ADS, a jump back at the swap.
                var adsInHeld = useMw && name is "ads_in" or "ads_out" && clips.ContainsKey("ads_up") && Find(clips, "ads_additive") is null;
                body.AppendLine(adsInHeld ? $"\t\"anims/{HeldIdle(output, name, lengths[name])}\"" : $"\t\"anims/{hip.Key}.smd\"");
                if (ads.Value is not null)
                {
                    body.AppendLine($"\t\"anims/{ads.Key}.smd\"");
                    body.AppendLine("\t$include \"macros/aim_blend.qc\"");
                }
                foreach (var line in eventLines) body.AppendLine("\t" + line);
                // ads_in/ads_out carry the ADS move themselves; aim_offset on top would apply it twice (akilo47 layers_noaim).
                body.AppendLine(useMw && !adsInHeld && name is "ads_in" or "ads_out" ? "\t$include \"macros/layers_noaim.qc\"" : "\t$include \"macros/layers.qc\"");
                // Full-length touch rules even where CoD frees the hand (ik_out/ik_in): Source stores the wrist relative to
                // tag_ik_loc_le per source frame, so the hand keeps the clip's pose on the gun under walk/sprint layers, whose
                // idle-baked arm deltas would otherwise pull it off the mag (official mcharlie reload_fast: range 0 0 50 50).
                body.AppendLine("\t$include \"macros/ik.qc\"");
                body.AppendLine($"\tfps {Number(Fps)}");
                body.AppendLine(name == "idle" ? "\tloop" : "\tsnap");
                var sequenceFile = separate && (name is "ads_in" or "ads_out") ? adsSequences : basic;
                sequenceFile.AppendLine($"$sequence \"{name}\" {{").Append(body).AppendLine("}").AppendLine();
                sequences.Add(name);
                sequenceSources[name] = body.ToString();
            }

            // Pose-parameter layers (MW Base)
            var locomotion = string.IsNullOrWhiteSpace(request.LocomotionDirectory) ? [] : Clips(request.LocomotionDirectory);
            File.WriteAllText(Path.Combine(output, "additives", "_reference.qc"),
                "// Idle reference subtracted by every pose layer\n$animation a_idle_ref \"anims/idle.smd\"\n");
            var layers = new List<string>();
            var missing = new List<string>();
            foreach (var (layer, source, loop) in LayerSources)
            {
                // ARC9-only layer: MW Base's super sprint transitions carry the pose, and its output must stay unchanged.
                if (useMw && layer == "super_sprint_offset") continue;
                var hasGl = bones.Contains("tag_grenade_launcher") || clips.Keys.Any(k => k.StartsWith("gl_fire", StringComparison.OrdinalIgnoreCase) || k.StartsWith("gl_idle", StringComparison.OrdinalIgnoreCase));
                var hasMk01 = bones.Contains("tag_shtgn_attach") || clips.Keys.Any(k => k.StartsWith("mk01_fire", StringComparison.OrdinalIgnoreCase) || k.StartsWith("mk01_idle", StringComparison.OrdinalIgnoreCase));
                if (layer == "grip_gl_offset" && !hasGl) continue;
                if (layer == "grip_mk01_offset" && !hasMk01) continue;
                // Weapon clips first; shared locomotion (another gun's rig) only fills gaps. IW7 names vertical grip pose "pose_grip" or "grip_pose".
                var own = Find(clips, source) ?? layer switch
                {
                    "grip_vert_offset" => Find(clips, "pose_grip") ?? Find(clips, "grip_pose"),
                    "grip_gl_offset" => Find(clips, "pose_l_ubgl") ?? Find(clips, "pose_l_m203") ?? Find(clips, "gl_idle"),
                    "grip_mk01_offset" => Find(clips, "pose_l_masterkey") ?? Find(clips, "pose_l_ubsh") ?? Find(clips, "mk01_idle"),
                    _ => null,
                };
                // MW Base holds ADS only through aim_offset (Ads_In then returns to Idle). Without ads_additive use the
                // ads_up end pose; a shared ads_additive is the other rig's left arm and has no tag_ads move at all.
                var adsHold = layer == "aim_offset" && own is null && useMw && clips.ContainsKey("ads_up")
                    ? Path.Combine(output, "anims", "ads_up.smd") : null;
                // Super sprint is borrowed like x123 borrows mike4 (both targets): the whole clip as a delta, hands kept on by ikrule.
                var file = own ?? adsHold ?? Find(locomotion, source);
                if (file is null)
                {
                    if (layer is not ("freefall_loop" or "grip_gl_offset" or "grip_mk01_offset")) missing.Add(layer);
                    continue;
                }
                var smd = Path.Combine(output, "anims", layer + ".smd");
                var text = new StringBuilder(Heading("Subtracted animations"));
                float upper = 1;
                IReadOnlyList<string>? poses = null;
                if (adsHold is not null)
                {
                    // MW Base swaps Ads_In for Idle + aim_offset at cycle 0.5, with aim_offset rising linearly. One pose per
                    // ads_up frame (evenly spread over the blend) makes aim_offset = t show ads_up at cycle t, so the swap
                    // lands on the same pose and keeps CoD's ease instead of a straight two-pose lerp (felt as a hitch).
                    poses = FrameSmds(adsHold, output, layer);
                    foreach (var (pose, index) in poses.Select((pose, index) => (pose, index)))
                        text.AppendLine($"$animation a_{layer}_{index:00} \"anims/{pose}\" subtract a_idle_ref 0");
                }
                else if (own is null && (mwOnly || layer.StartsWith("super_sprint", StringComparison.Ordinal)) && loop)
                {
                    // The other rig's loop as is, minus its own first frame: only its motion lands on this gun.
                    // Locomotion scale caps the blend instead (parameter 1 reaches scale of the way to a_<layer>).
                    var weight = Math.Clamp((request.Scale ?? new()).For(layer), 0, 1);
                    if (weight <= 0) { missing.Add(layer); continue; }
                    upper = 1 / weight;
                    // Super sprint's left hand is off the gun (CoD's transitions release its IK): left IK on the loop pins
                    // the wrist to a rest tag_ik_loc_le it cannot reach, and the elbow flips between solutions per frame.
                    // Its clavicles also slide up to ~20 units per stride; studiomdl turns that into shoulder/elbow flips, so drop it.
                    var superSprint = !useMw && layer.StartsWith("super_sprint", StringComparison.Ordinal);
                    // ARC9 plays the loop at full weight (no cap like MW Base's), so the locomotion scale tames the weapon's
                    // bob instead: CoD's ±8 tz stride read as a fast swing next to COD2019's MP5 (~2 units).
                    var bob = useMw ? 1 : Math.Clamp((request.Scale ?? new()).For(layer), 0, 1);
                    var frames = Bake(plan, superSprint ? WithoutClavicleSlide(file, staging, bob) : file, smd, leftIk: !superSprint);
                    text.AppendLine($"$animation a_{layer}_ref \"anims/{layer}.smd\"");
                    text.AppendLine($"$animation a_{layer}_zero \"anims/{HeldIdle(output, layer, frames)}\" fps {Number(Fps)} subtract a_idle_ref 0");
                    text.AppendLine($"$animation a_{layer} \"anims/{layer}.smd\" fps {Number(Fps)} subtract a_{layer}_ref 0");
                }
                else if (own is null)
                {
                    // A shared clip's arms grip a different gun. Keep only its weapon/camera motion as a delta,
                    // layer it on this weapon's idle and let the baked IK keep the hands on tag_ik_loc_*.
                    // The scale only tames loops: a halved offset left ARC9's sprint pose at half CoD's roll and the in/out
                    // transitions (full pose) snapped to it. Super sprint is one-handed, so its pose keeps the arms too.
                    var delta = layer == "super_sprint_offset" ? file
                        : WeaponOnlyDelta(file, loop, staging, loop || useMw ? Math.Clamp((request.Scale ?? new()).For(layer), 0, 1.5f) : 1);
                    var frames = Bake(plan, idle, smd, [new AnimationLayerSpec(delta, AnimationLayerKind.Additive)], leftIk: layer != "super_sprint_offset");
                    if (loop)
                    {
                        text.AppendLine($"$animation a_{layer}_ref \"anims/{layer}.smd\"");
                        text.AppendLine($"$animation a_{layer}_zero \"anims/{HeldIdle(output, layer, frames)}\" fps {Number(Fps)} subtract a_idle_ref 0");
                        text.AppendLine($"$animation a_{layer} \"anims/{layer}.smd\" fps {Number(Fps)} subtract a_{layer}_ref 0");
                    }
                    else
                    {
                        text.AppendLine($"$animation a_{layer}_zero \"anims/idle.smd\" subtract a_idle_ref 0");
                        text.AppendLine($"$animation a_{layer} \"anims/{layer}.smd\" subtract a_idle_ref 0");
                    }
                }
                else if (loop)
                {
                    var isSuper = layer.StartsWith("super_sprint", StringComparison.Ordinal);
                    var frames = IsAdditiveClip(file)
                        ? Bake(plan, idle, smd, [new AnimationLayerSpec(file, AnimationLayerKind.Additive)], leftIk: !isSuper)
                        : Bake(plan, file, smd, leftIk: !isSuper);
                    text.AppendLine($"$animation a_{layer}_ref \"anims/{layer}.smd\"");
                    text.AppendLine($"$animation a_{layer}_zero \"anims/{HeldIdle(output, layer, frames)}\" fps {Number(Fps)} subtract a_idle_ref 0");
                    text.AppendLine($"$animation a_{layer} \"anims/{layer}.smd\" fps {Number(Fps)} subtract a_{layer}_ref 0");
                }
                else
                {
                    // pose_l_* is CoD's left-hand pose layer: bake it like the converter's LeftHandPoseFile (additive over idle, IK on).
                    var grip = layer.StartsWith("grip_", StringComparison.Ordinal);
                    var isSuper = layer.StartsWith("super_sprint", StringComparison.Ordinal);
                    if (grip) Bake(plan, idle, smd, [GripTarget(plan, idle, file, staging)], leftHandPose: file);
                    else Bake(plan, idle, smd, [new AnimationLayerSpec(file, IsAdditiveClip(file) ? AnimationLayerKind.Additive : AnimationLayerKind.Normal)], leftIk: !isSuper);
                    text.AppendLine($"$animation a_{layer}_zero \"anims/idle.smd\" subtract a_idle_ref 0");
                    text.AppendLine($"$animation a_{layer} \"anims/{layer}.smd\" subtract a_idle_ref 0");
                }
                text.AppendLine().Append(Heading("Delta"));
                if (useMw) LayerSequence(text, layer, layer, layer, upper, poses?.Count);
                if (useArc9 && Arc9Params.TryGetValue(layer, out var arc9Param)) LayerSequence(text, layer, "a9_" + layer, arc9Param);
                File.WriteAllText(Path.Combine(output, "additives", layer + ".qc"), text.ToString());
                layers.Add(layer);
            }

            // CoD grips' own hand targets: one pose per distinct tag_ik_loc_le_foregrip; each pack grip's copy sets its pose.
            var codGripPoses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(request.GripDirectory))
            {
                // Source caps a model at 24 pose parameters; bullets_offset and the ARC9 ones come on top of the layers.
                // ARC9-only: only grip pose parameters (plus aim_blend in ARC9) are declared.
                var room = 24 - 1 - (useMw ? layers.Count : 1)
                    - (useArc9 ? Arc9Params.Values.Distinct().Count() : 0);
                var foregrips = new Dictionary<(string Pose, string Mount), (Vector3 P, Quaternion Q)>();
                foreach (var grip in CodGrips(request.GripDirectory))
                {
                    if (!bones.Contains(grip.Mount) || NearestGripPose(plan, idle, clips, staging, grip, foregrips) is not { } pose) continue;
                    if (room-- <= 0) { notes.Add($"{grip.Layer}: skipped, Source allows 24 pose parameters"); continue; }
                    notes.Add($"{grip.Layer}: {Path.GetFileNameWithoutExtension(pose)} ({grip.Classes.Length} grips)");
                    Bake(plan, idle, Path.Combine(output, "anims", grip.Layer + ".smd"), [GripTarget(plan, idle, pose, staging, grip)], leftHandPose: pose);
                    var text = new StringBuilder(Heading("Subtracted animations"))
                        .AppendLine($"$animation a_{grip.Layer}_zero \"anims/idle.smd\" subtract a_idle_ref 0")
                        .AppendLine($"$animation a_{grip.Layer} \"anims/{grip.Layer}.smd\" subtract a_idle_ref 0")
                        .AppendLine().Append(Heading("Delta"));
                    LayerSequence(text, grip.Layer, grip.Layer, grip.Layer);
                    File.WriteAllText(Path.Combine(output, "additives", grip.Layer + ".qc"), text.ToString());
                    layers.Add(grip.Layer);
                    foreach (var item in grip.Classes) codGripPoses[item] = grip.Layer;
                }
            }

            // sprint_loop and super_sprint_loop are both driven by MW Base's sprint delta: never stack them.
            var commonLayers = layers.Where(layer => !layer.StartsWith("super_sprint", StringComparison.Ordinal)).ToArray();
            string? hold = null;
            foreach (var (sequence, source) in Transitions)
            {
                var own = Find(clips, source);
                var file = own ?? Find(locomotion, source);
                if (file is null) continue;
                var super = sequence.StartsWith("super_sprint", StringComparison.Ordinal);
                var smd = Path.Combine(output, "anims", sequence + ".smd");
                // Official layout: one additives/<transition>.qc each (akilo47 sprint_in.qc); otherwise inline in animations_basic.
                var transition = separate ? new StringBuilder() : basic;
                var body = new StringBuilder();
                var leftHand = new List<string>();
                // ARC9 too: super sprint frees the left hand, which only the arm delta plus ranged lhand ikrule below can do.
                var held = mwOnly || super;
                if (held)
                {
                    // akilo47 sprint_in/sprint_out: a held idle timed to the clip plus the clip as a delta layer. In-transitions
                    // subtract frame 0 (rest -> pose), out-transitions their last frame (pose -> rest, ends on idle).
                    var frames = own is not null && IsAdditiveClip(own)
                        ? Bake(plan, idle, smd, [new AnimationLayerSpec(own, AnimationLayerKind.Additive)], leftIk: !super)
                        : Bake(plan, file, smd, leftIk: !super);
                    var reference = sequence.EndsWith("_out", StringComparison.Ordinal) ? frames - 1 : 0;
                    transition.Append(Heading("To Sub")).AppendLine($"$animation a_{sequence}_ref \"anims/{sequence}.smd\"");
                    transition.Append(Heading("Delta")).AppendLine($"$sequence \"a_{sequence}\" {{\n\t\"anims/{sequence}.smd\"\n\tsubtract a_{sequence}_ref {reference}\n\tdelta\n\tfps {Number(Fps)}\n}}\n");
                    // Super sprint frees the left hand only between CoD's ik_out/ik_in notetracks. The clip's arm delta over this
                    // gun's idle does not keep it on the grip outside them (a borrowed rig's wrist sinks ~4 in through the gun),
                    // so a ranged lhand ikrule does. Ranges count frames of the main animation: hold idle for the clip's length.
                    if (super) leftHand.AddRange(LeftHandIkRanges(file, frames).Select(range => $"\tikrule lhand touch \"{LeftIk.TargetBone}\" usesource range {range}"));
                    var heldSmd = leftHand.Count > 0 ? HeldIdle(output, sequence, frames) : (hold ??= HeldIdle(output, "hold", 2));
                    var heldFps = leftHand.Count > 0 ? Fps : Fps / Math.Max(1, frames - 1);
                    body.AppendLine($"\t\"anims/{heldSmd}\"\n\tfps {Number(heldFps)}\n\taddlayer \"a_{sequence}\"");
                    lengths[sequence] = frames;
                }
                else
                {
                    // Transitions carry the full sprint pose (MW Base drives no sprint_offset); the locomotion scale only tames loops.
                    lengths[sequence] = own is not null
                        ? (IsAdditiveClip(own)
                            ? Bake(plan, idle, smd, [new AnimationLayerSpec(own, AnimationLayerKind.Additive)], leftIk: !super)
                            : Bake(plan, own, smd, basePose: idle, leftIk: !super))
                        : Bake(plan, idle, smd, [new AnimationLayerSpec(WeaponOnlyDelta(file, false, staging, 1), AnimationLayerKind.Additive)]);
                    body.AppendLine($"\t\"anims/{sequence}.smd\"");
                }
                body.AppendLine(super ? "\t$include \"macros/layers_super.qc\"" : "\t$include \"macros/layers.qc\"");
                // Super sprint is one-handed (akilo47 super_sprint_in comments out the lhand rule): the left hand only in its range.
                body.AppendLine(super ? string.Join('\n', leftHand.Prepend($"\tikrule rhand touch \"{RightIk.TargetBone}\" usesource")) : "\t$include \"macros/ik.qc\"").AppendLine(held ? "" : $"\tfps {Number(Fps)}").AppendLine("\tfadein 0.2\n\tfadeout 0.2");
                transition.Append(Heading("Sequence")).AppendLine($"$sequence \"{sequence}\" {{").Append(body).AppendLine("}").AppendLine();
                if (separate)
                {
                    File.WriteAllText(Path.Combine(output, "additives", sequence + ".qc"), transition.ToString());
                    transitionIncludes.AppendLine($"$include \"additives/{sequence}.qc\"");
                }
                sequences.Add(sequence);
                sequenceSources[sequence] = body.ToString();
            }

            // ARC9 aliases. idle_sprint holds idle (as long as the loop) with the sprint offset and loop at full weight:
            // ARC9 drives no sprint pose parameter (ARC9-COD2019's mp5 does the same with sprint/sprint_loop/sprint_offset).
            var arc9 = new StringBuilder("// ARC9 sequence names (MW Base ignores these)\n");
            foreach (var (alias, source) in Arc9Aliases)
                if (sequenceSources.TryGetValue(source, out var body))
                    arc9.AppendLine($"$sequence \"{alias}\" {{").Append(body).AppendLine("}").AppendLine();
            if (layers.Contains("sprint_loop"))
            {
                arc9.AppendLine("$sequence \"a9_sprint_loop_full\" {\n\ta_sprint_loop\n\tdelta\n\tloop\n}\n");
                if (layers.Contains("sprint_offset")) arc9.AppendLine("$sequence \"a9_sprint_offset_full\" {\n\ta_sprint_offset\n\tdelta\n}\n");
                arc9.AppendLine($"$sequence \"idle_sprint\" {{\n\t\"anims/sprint_loop_idle.smd\"\n"
                    + (layers.Contains("sprint_offset") ? "\taddlayer \"a9_sprint_offset_full\"\n" : "")
                    + $"\taddlayer \"a9_sprint_loop_full\"\n\t$include \"macros/ik.qc\"\n\tfps {Number(Fps)}\n\tloop\n}}");
            }
            // ARC9-COD2019 super_sprint_idle (perk_super_sprint): one-handed, so only the right hand is pinned.
            // shortcut: plays the borrowed loop at full weight (MW Base caps it with QcLocomotionScale.SuperSprint); scale the
            // delta in the bake if a borrowed super sprint looks too wild in ARC9.
            if (layers.Contains("super_sprint_loop"))
                arc9.AppendLine().AppendLine("$sequence \"a9_super_sprint_loop_full\" {\n\ta_super_sprint_loop\n\tdelta\n\tloop\n}\n")
                    .AppendLine(layers.Contains("super_sprint_offset") ? "$sequence \"a9_super_sprint_offset_full\" {\n\ta_super_sprint_offset\n\tdelta\n}\n" : "")
                    .AppendLine($"$sequence \"super_sprint_idle\" {{\n\t\"anims/super_sprint_loop_idle.smd\"\n"
                        + (layers.Contains("super_sprint_offset") ? "\taddlayer \"a9_super_sprint_offset_full\"\n" : "")
                        + "\taddlayer \"a9_super_sprint_loop_full\"\n"
                        + $"\tikrule rhand touch \"{RightIk.TargetBone}\" usesource\n\tfps {Number(Fps)}\n\tloop\n}}");
            if (useArc9) File.WriteAllText(Path.Combine(output, "animations_arc9.qc"), arc9.ToString());

            File.WriteAllText(Path.Combine(output, "animations_basic.qc"), Heading("Sequences") + basic);
            if (separate)
                File.WriteAllText(Path.Combine(output, "animations_ads.qc"), Heading("ADS sequences") + adsSequences);
            var arc9Layers = useArc9 ? layers.Where(Arc9Params.ContainsKey).Select(layer => "a9_" + layer).ToArray() : [];
            // MW Base already stacks the grip layers through commonLayers; ARC9 sets them via pose parameters.
            string[] gripLayers = useArc9 && !useMw ? [.. codGripPoses.Values.Distinct()] : [];
            arc9Layers = [.. arc9Layers, .. gripLayers];
            string AddLayers(IEnumerable<string> names) => string.Concat(names.Select(layer => $"addlayer \"{layer}\"\n"));
            File.WriteAllText(Path.Combine(output, "macros", "layers.qc"), AddLayers((useMw ? commonLayers : []).Concat(arc9Layers)));
            File.WriteAllText(Path.Combine(output, "macros", "layers_super.qc"), AddLayers((useMw
                ? commonLayers.Where(layer => layer != "sprint_loop").Append("super_sprint_loop").Where(layers.Contains) : []).Concat(arc9Layers)));
            File.WriteAllText(Path.Combine(output, "macros", "layers_noaim.qc"), AddLayers((useMw ? commonLayers.Where(layer => layer != "aim_offset") : []).Concat(arc9Layers)));
            File.WriteAllText(Path.Combine(output, "macros", "aim_blend.qc"), $"blend {aimParam} 0 1\nblendwidth 2\n");
            File.WriteAllText(Path.Combine(output, "macros", "ik.qc"), string.Concat(new[] { RightIk, LeftIk }
                .Where(chain => bones.Contains(chain.TargetBone))
                .Select(chain => $"ikrule {(chain == RightIk ? "rhand" : "lhand")} touch \"{chain.TargetBone}\" usesource\n")));
            File.WriteAllText(Path.Combine(output, "meshes.qc"), Heading("Meshes") + viewMeshes);
            File.WriteAllText(Path.Combine(output, "meshes_worldmodel.qc"), Heading("Meshes") + worldMeshes);
            var chands = ValveBipedBones();
            // First-person views never show legs; their $definebone lines only spend the 256-bone budget (15 for the MW rig).
            // MW Base layout also drops the attachments' own sockets (see AttachmentSockets): they belong to the att_*.mdl.
            var sockets = separate ? AttachmentSockets(plan.Skeleton, groups.SelectMany(group => group).Select(item => item.Part), [hands, weapon]) : [];
            var viewBones = plan.Skeleton.Bones.Where(bone => !IsLegBone(bone) && !sockets.Contains(bone.Name!)).ToArray();
            var budget = viewBones.Length + DefineBoneName().Matches(chands.Definitions).Count;
            // Third person bonemerges the same att_*.mdl onto the worldmodel, so it drops the same sockets.
            var worldBones = worldPlan.Skeleton.Bones.Where(bone => !sockets.Contains(bone.Name!)).ToArray();
            notes.Add($"viewmodel bones: {budget} defined of {MaxStudioBones} ({plan.Skeleton.Bones.Count(IsLegBone)} leg bones dropped"
                + (sockets.Count > 0 ? $", {sockets.Count} attachment sockets left to the att_*.mdl" : "") + ")");
            if (budget > MaxStudioBones)
                notes.Add($"WARNING: {budget} bones exceed studiomdl's {MaxStudioBones}; remove attachments that add bones or split them into att_*.mdl (MW Base layout)");
            var viewOrigin = isCw25 ? SkeletonBoneInRoot(plan.Skeleton, "tag_view") : Vector3.Zero;
            if (separate)
            {
                // akilo47 split: arm rig plus c_hands transforms, weapon bones, and c_hands bonemerge in its own file.
                var rigNames = Plan([hands]).Skeleton.Bones.Select(bone => bone.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var isRig = viewBones.ToLookup(bone => rigNames.Contains(bone.Name!));
                File.WriteAllText(Path.Combine(output, "bones_mwrig.qci"),
                    Heading("MW Rig Bones") + DefineBoneLines(isRig[true], null) + "\n" + chands.Definitions);
                File.WriteAllText(Path.Combine(output, "bones_weapon.qc"), Heading("Weapon Bones") + DefineBoneLines(isRig[false], null));
                File.WriteAllText(Path.Combine(output, "bones_chands.qci"), Heading("C Hands Bonemerge") + chands.Bonemerge);
                File.WriteAllText(Path.Combine(output, "bones_weapon_worldmodel.qc"), HandRig(worldBones) is { } handRig
                    // w_mcharlie: hand-rooted rig, and every bone bonemerged so the att_*.mdl parts have set-up mounts to snap to.
                    ? DefineBones(handRig, null) + "\n// Bonemerge targets\n" + Bonemerges(handRig.Bones.Select(bone => bone.Name!))
                    : DefineBones(worldBones, HandBone));
            }
            else
            {
                File.WriteAllText(Path.Combine(output, "bones.qci"), DefineBones(viewBones, null, -viewOrigin));
                File.WriteAllText(Path.Combine(output, "bones_chands.qci"), chands.Definitions.TrimEnd() + "\n\n" + chands.Bonemerge);
                File.WriteAllText(Path.Combine(output, "bones_worldmodel.qci"), DefineBones(worldPlan.Skeleton, HandBone));
            }
            File.WriteAllText(Path.Combine(output, "attachments.qc"), Heading("Attachments") + Attachments(viewBones));
            File.WriteAllText(Path.Combine(output, "attachments_worldmodel.qc"), Heading("Attachments") + Attachments(worldBones));

            var (modelDirectory, weaponName) = ModelPath(request.ModelPath, weaponStem, groups);
            var materials = string.IsNullOrWhiteSpace(request.MaterialsPath) ? $"models/weapons/{weaponName}/" : request.MaterialsPath.Trim();
            var common = $"$surfaceprop \"weapon\"\n$contents \"solid\"\n$illumposition 0 0 0\n$mostlyopaque\n$cdmaterials \"{materials}\"\n";
            // VMT/VTF land in <output>/materials/<cdmaterials>, ready to copy into the addon next to models/ and lua/.
            var envStyle = request.Target switch
            {
                QcTarget.Arc9 => VmtEnvmapStyle.Arc9,
                QcTarget.Cw25 => VmtEnvmapStyle.Cw25,
                _ => VmtEnvmapStyle.MwBase,
            };
            var materialLog = request.ConvertMaterials
                ? CodMaterialConverter.Convert(request.Parts.Select(part => part.FilePath), Path.Combine(output, "materials", materials.Replace('/', Path.DirectorySeparatorChar)),
                    materials, envStyle, request.MaterialMaxSize, surfaceGgx: request.SurfaceGgx)
                : null;
            // One sound script per weapon, in the folder its base auto-loads: MW Base mw_loader IncludeDir("weapons/mg_base/modules/sounds")
            // (official mw_sounds_ar_akilo47.lua); ARC9 packs keep theirs in lua/arc9/shared.
            var soundScript = string.IsNullOrWhiteSpace(request.SoundDirectory) ? null
                : Path.Combine(output, "lua", mwOnly ? Path.Combine("weapons", "mg_base", "modules", "sounds") : Path.Combine("arc9", "shared"),
                    (mwOnly ? "mw_sounds_" : "sh_arc9_") + weaponName + ".lua");
            if (soundScript is not null)
            {
                if (File.Exists(soundScript)) File.Delete(soundScript); // both builders append
                LuaFile.Append(soundScript, $"-- Generated by Alchemy Stars: {weaponName} sounds\n");
            }
            // Fire: CoD layers shot + mech + lfe per shot; pre-mixed into one wav per variant for Source.
            var fire = soundScript is null || CodFireSound.Token(weapon.FilePath) is not { } codToken ? null
                : CodFireSound.Build(request.SoundDirectory!.Trim(), output, weaponName, codToken, soundScript, tail: useArc9);
            if (fire is not null) notes.AddRange(fire.Log.Select(line => "fire sound: " + line));
            // Foley + melee: resolved for ARC9 right here; for MW Base resolved after WriteMwBaseAkimboModels so Akimbo clips are included too.
            CodSoundSet? sounds = null;
            CodMeleeSet? melee = null;
            if (soundScript is not null && !mwOnly)
            {
                sounds = CodSoundResolver.Resolve(CodSoundResolver.Aliases(sequenceSources.Values), request.SoundDirectory!.Trim(), output, weaponName, soundScript);
                melee = CodFireSound.Token(weapon.FilePath) is not { } meleeToken ? null
                    : CodSoundResolver.Melee(request.SoundDirectory!.Trim(), output, meleeToken, arc9: true);
            }
            // Integrally suppressed barrels (barsil) carry tag_flash_silenced instead of tag_flash.
            var suppressed = groups.SelectMany(group => group).Where(item => Plan([item.Part with { ParentBoneTag = "" }]).Skeleton.Bones
                .Any(bone => string.Equals(bone.Name, "tag_flash_silenced", StringComparison.OrdinalIgnoreCase))).Select(item => item.Token).ToHashSet();

            string[] worldKeep = [];
            {
                // Bones that must always be set up (akilo47 bones_weapon.qc): Source skips bones nothing uses, so an
                // attachment bonemerged onto tag_sight_on2 etc. would read an unset matrix and float off the gun, and the
                // ikrule touch targets would leave the hands with nothing to reach. All weapon/attachment tags qualify.
                var keep = groups.SelectMany(group => group).SelectMany(item => Plan([item.Part with { ParentBoneTag = "" }]).Skeleton.Bones.Select(bone => bone.Name!))
                    .Append(LeftIk.TargetBone).Append(RightIk.TargetBone).Concat(SightMounts)
                    .Concat(["tag_elo", "tag_thermal", "tag_phase", "tag_smart", "tag_silencer", "tag_folding_grip", "tag_grip_attach", "tag_laser", "tag_grenade_launcher", "tag_shtgn_attach", "tag_pistol_offset"])
                    .Where(name => bones.Contains(name) && !sockets.Contains(name))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();
                File.AppendAllText(Path.Combine(output, separate ? "bones_weapon.qc" : "bones.qci"), "\n// Bonemerge and IK targets\n" + Bonemerges(keep));
                var hasStrap = viewMeshes.Contains("$bodygroup \"strap\"", StringComparison.Ordinal);
                if (hasStrap && !separate)
                {
                    var strapJiggle = JiggleStrapBones(viewBones);
                    if (strapJiggle.Length > 0)
                        File.AppendAllText(Path.Combine(output, "bones.qci"), "\n// Sling strap physics\n" + strapJiggle);
                }
                // ARC9 and MW Base (native TPIK + underbarrels + tag_pistol_offset) attach pack parts onto the world model too.
                if (useArc9 || mwOnly)
                {
                    var worldNames = worldPlan.Skeleton.Bones.Select(bone => bone.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    worldKeep = keep.Where(worldNames.Contains).ToArray();
                    File.AppendAllText(Path.Combine(output, separate ? "bones_weapon_worldmodel.qc" : "bones_worldmodel.qci"), "\n// Bonemerge targets\n" + Bonemerges(worldKeep));
                    if (useArc9 && hasStrap)
                    {
                        var worldStrapJiggle = JiggleStrapBones(worldBones);
                        if (worldStrapJiggle.Length > 0)
                            File.AppendAllText(Path.Combine(output, "bones_worldmodel.qci"), "\n// Sling strap physics\n" + worldStrapJiggle);
                    }
                }
            }
            var viewQc = Path.Combine(output, "weapon_viewmodel.qc");
            var worldQc = Path.Combine(output, "weapon_worldmodel.qc");
            if (separate) WriteOfficialEntries(output, modelDirectory, weaponName, materials, receiver, layers, transitionIncludes.ToString());
            else
            {
                var arc9Params = arc9Layers.Except(gripLayers).Select(layer => Arc9Params[layer[3..]]).Concat(gripLayers);
                var poseParams = (useMw ? layers : []).Concat(arc9Params).Append(aimParam).Distinct();
                WriteCombinedEntries(viewQc, worldQc, request.Target, modelDirectory, weaponName, common, receiver,
                    poseParams, layers, useArc9, viewOrigin, null);
            }
            if (mwOnly && request.MwLayout == QcMwLayout.SingleFile)
            {
                // Third-party layout (v_sr25.qc): one self-contained QC per model, so no fragment can be compiled alone.
                viewQc = Flatten(output, viewQc, Path.Combine(output, $"v_{weaponName}.qc"));
                worldQc = Flatten(output, worldQc, Path.Combine(output, $"w_{weaponName}.qc"));
                foreach (var fragment in new[] { "weapon_viewmodel.qc", "weapon_worldmodel.qc", "meshes.qc", "meshes_worldmodel.qc", "bones.qci",
                    "bones_worldmodel.qci", "bones_chands.qci", "attachments.qc", "attachments_worldmodel.qc", "animations_basic.qc" })
                    File.Delete(Path.Combine(output, fragment));
                foreach (var folder in new[] { "additives", "macros" })
                {
                    foreach (var fragment in Directory.GetFiles(Path.Combine(output, folder), "*.qc")) File.Delete(fragment);
                    if (!Directory.EnumerateFileSystemEntries(Path.Combine(output, folder)).Any()) Directory.Delete(Path.Combine(output, folder));
                }
            }

            // COD20/IW7 numbers: prefer explicit ModelPath name (e.g. iw7_m1c vs shared weapon_m1_vm_camo), then receiver token.
            var stats = Cod20Stats.Load(request.StatsFile);
            var codStats = stats is null ? null
                : (request.ModelPath.Trim().Length > 0 ? stats.Find(weaponName) : null)
                    ?? (CodFireSound.Token(weapon.FilePath) is { } statsToken ? stats.Find(statsToken) : null)
                    ?? stats.Find(weaponName) ?? stats.Find(weaponStem);
            if (stats is not null) notes.Add(codStats is null ? "COD20 stats: no weapon for this receiver" : $"COD20 stats: {codStats.Name}");
            var partMods = codStats is null || stats is null ? null : groups.SelectMany(group => group).ToDictionary(item => item.Token,
                item => stats.PartMods(codStats, item.Token, QcAttachments.Capacity(item.Token)));
            // suffix "" = display name, "_desc" = CoD description (same localize key + _DESC).
            Dictionary<string, string>? PartStrings(string suffix) => codStats is null || stats is null ? null : groups.SelectMany(group => group)
                .Select(item => (item.Token, Name: stats.ResolvePartName(codStats, item.Token, QcAttachments.Capacity(item.Token), suffix)))
                .Where(item => item.Name is not null).ToDictionary(item => item.Token, item => item.Name!);
            var printName = request.PrintName.Trim();
            if (printName.Length == 0 && codStats is not null && stats is not null)
                printName = stats.WeaponDisplayName(codStats) ?? "";
            var partNames = PartStrings("");
            var partIcons = groups.SelectMany(group => group)
                .Select(item => (item.Token, Icon: AttachmentIcon(request.IconDirectory, item.Part.FilePath, Path.Combine(output, "materials"), $"{materials.TrimEnd('/')}/icons/{item.Token}")))
                .Where(item => item.Icon is not null).ToDictionary(item => item.Token, item => item.Icon!);
            var pack = AttachmentPackParts(output, request.Target);
            HashSet<string>? allowedPackClasses = codStats?.AllowedViewModels is { Length: > 0 } avms
                ? avms.Select(AttachmentPackClass).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : InferAllowedPackClassesFromStats(codStats, weaponName);
            if (allowedPackClasses is not null)
                pack = pack.Where(p => allowedPackClasses.Contains(p.Class)).ToList();
            notes.Add(pack.Count == 0 ? "CoD attachment pack: none next to the output (generate the pack first)" : $"CoD attachment pack: {pack.Count} parts");
            // The user's model name (sm_pmike) is often shorter than CoD's: also try the receiver's (vm_jup_jp03_sm_pmike_rec_000).
            var codName = ReceiverName().Match(weaponStem) is { Success: true } receiverName ? receiverName.Groups[1].Value : weaponName;
            if (isArc9)
            {
                // ARC9: one combined model, bodygroup attachments driven by AttachmentElements.
                var arc9Sequences = sequences.ToDictionary(name => name, name => (lengths.GetValueOrDefault(name, 1), checkpoints.GetValueOrDefault(name), sequenceSources[name]));
                if (useArc9 && layers.Contains("sprint_loop")) arc9Sequences["idle_sprint"] = (lengths["idle"], null, "");
                if (useArc9 && layers.Contains("super_sprint_loop")) arc9Sequences["super_sprint_idle"] = (lengths["idle"], null, "");
                var adsUp = Path.Combine(output, "anims", "ads_up.smd");
                var sight = File.Exists(adsUp) ? SolveSight(Path.Combine(output, "anims", "idle.smd"), adsUp) : null;
                var muzzleOffsets = CollectMuzzleOffsets(groups);
                var arc9Lua = Arc9Lua.Write(output, new(weaponName, $"models/{modelDirectory}v_{weaponName}.mdl", $"models/{modelDirectory}w_{weaponName}.mdl",
                        groups.Select(group => group.Select(item => (item.Token, RootBone(item.Part.FilePath))).ToArray()).ToArray(), arc9Sequences, sight, printName, sounds?.Aliases.Keys.ToHashSet(), BulletBones(plan.Skeleton), magSwaps,
                        emptyDefaults, suppressed, fire, codStats, partMods, partNames, partIcons, pack, bones, request.SubCategory.Trim(),
                        WeaponIcon(request.IconDirectory, weaponName, codName, Path.Combine(output, "materials"), notes, arc9: true), muzzleOffsets, codGripPoses, BarrelTags(plan.Skeleton),
                        request.Category.Trim(), codStats is null ? null : stats!.Description(codStats), PartStrings("_desc"), Trivia(request.Trivia, stats, codStats), melee));
                return new(viewQc, worldQc, sequences, layers, missing, LuaDirectory: arc9Lua, MaterialLog: materialLog, Sounds: sounds, Notes: notes);
            }
            var attachmentDirectory = $"{modelDirectory}attachments/{weaponName}/";
            var attachmentQcs = separate ? WriteAttachmentModels(output, staging, groups, attachmentDirectory, common, clips) : [];
            var akimboSpec = DetectMwBaseAkimbo(modelDirectory, weaponName, clips, sequences, locomotion);
            IReadOnlyList<string> akimboBodies = [];
            if (akimboSpec is not null)
            {
                var akimboQcs = WriteMwBaseAkimboModels(output, modelDirectory, weaponName, materials, common, receiver,
                    plan, worldBones, worldKeep, clips, locomotion, idle, layers, separate, request.MwLayout == QcMwLayout.SingleFile, isRevolver, akimboSpec, out akimboSpec, out akimboBodies);
                attachmentQcs.AddRange(akimboQcs);
            }
            if (soundScript is not null && mwOnly)
            {
                sounds = CodSoundResolver.Resolve(CodSoundResolver.Aliases(sequenceSources.Values.Concat(akimboBodies)), request.SoundDirectory!.Trim(), output, weaponName, soundScript);
                melee = CodFireSound.Token(weapon.FilePath) is not { } meleeToken ? null
                    : CodSoundResolver.Melee(request.SoundDirectory!.Trim(), output, meleeToken, arc9: false);
                AddMeleeSounds(Path.Combine(output, "animations_basic.qc"), melee);
                notes.Add(melee is null ? "melee sound: no iw9/wpn/melee export, using MW Base's MW_Melee.*_Large" : $"melee sound: {melee.Swing} / {melee.Flesh}");
            }
            if (separate) FormatOfficialFiles(output, new[] { viewQc, worldQc }.Concat(attachmentQcs));
            var barrelMounts = groups.SelectMany(group => group).ToDictionary(item => item.Token,
                item => Plan([item.Part with { ParentBoneTag = "" }]).Skeleton.Bones.Select(bone => bone.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase));
            var hideOnWorldModel = barrelMounts
                .Where(pair => pair.Value.Contains("j_bullet_loader"))
                .Select(pair => pair.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var lua = MwBaseLua.Write(output, new(weaponName, $"models/{modelDirectory}v_{weaponName}.mdl", $"models/{modelDirectory}w_{weaponName}.mdl",
                $"models/{attachmentDirectory}", groups.Select(group => group.Select(item => (item.Token, RootBone(item.Part.FilePath))).ToArray()).ToArray(),
                sequences.Select(name => (name, lengths.GetValueOrDefault(name, 1), magSeats.TryGetValue(name, out var seat) ? seat : checkpoints.GetValueOrDefault(name))).ToArray(),
                layers.Where(layer => layer.StartsWith("grip_", StringComparison.Ordinal)).ToArray(), printName,
                separate ? null : groups.Select(GroupName).ToArray(),
                separate ? groups.SelectMany(group => group).Select(item => (item.Token, Rounds: MagazineRounds(item.Part)))
                    .Where(item => item.Rounds is not null).ToDictionary(item => item.Token, item => item.Rounds!.Value) : null,
                emptyDefaults, suppressed, fire,
                // Mount tags shared MW Base sights/muzzles/lasers/grips bonemerge onto: on the viewmodel, and per barrel.
                bones,
                barrelMounts,
                viewMeshes.Contains("$bodygroup \"laser\"", StringComparison.Ordinal),
                // Shared grips/lasers follow tag_barrel_attach as VElements placed at each barrel's own mount tags.
                groups.SelectMany(group => group).ToDictionary(item => item.Token, item => BarrelTags(Plan([item.Part with { ParentBoneTag = "" }]).Skeleton)),
                codGripPoses, codStats,
                partMods, partNames, partIcons, pack, request.SubCategory.Trim(), WeaponIcon(request.IconDirectory, weaponName, codName, Path.Combine(output, "materials"), notes),
                Akimbo: akimboSpec,
                HideOnWorldModel: hideOnWorldModel.Count > 0 ? hideOnWorldModel : null,
                IsRevolverOverride: isRevolver));
            if (separate && Directory.Exists(request.BlueprintDirectory.Trim()))
            {
                var blueprintQcs = WriteBlueprints(request, output, staging, weaponStem, receiver, groups, attachmentDirectory, common, materials, clips,
                    weaponName, codName, stats, sequences, akimboSpec, bones, notes);
                FormatOfficialFiles(BlueprintOutput(output), blueprintQcs);
                attachmentQcs.AddRange(blueprintQcs);
            }
            return new(viewQc, worldQc, sequences, layers, missing, attachmentQcs, lua, materialLog, sounds, notes);
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Maps a COD clip suffix to a Source sequence name, or null when it is not a playable viewmodel sequence.</summary>
    public static string? SequenceName(string clip)
    {
        if (SkippedClips.Any(clip.Contains) || !SequenceClips.Any(prefix => clip.StartsWith(prefix, StringComparison.Ordinal)))
            return null;
        return StartAlias().Replace(clip, match => match.Value switch
        {
            "raise" or "pullout" => "draw",
            "drop" or "putaway" => "holster",
            "ads_up" => "ads_in",
            "ads_down" => "ads_out",
            "gl_togrenade" => "gl_to_gl",
            "gl_fromgrenade" => "gl_to_idle",
            "gl_raise" => "gl_draw",
            "gl_drop" => "gl_holster",
            _ => "semi",
        });
    }

    /// <summary>Converts one CAST notetrack to a MW Base QC event line, or null when Source has no equivalent.</summary>
    public static string? EventLine(string note, int frame, string sequence, ref bool checkpointSeen)
    {
        note = note.Trim();
        var comma = note.IndexOf(',');
        if (comma > 0) note = note[..comma].Trim();
        var hadPsPrefix = note.StartsWith("ps_", StringComparison.OrdinalIgnoreCase);
        if (hadPsPrefix) note = note[3..].Trim();
        if ((hadPsPrefix && note.Length > 0 && !note.Equals("snd_none", StringComparison.OrdinalIgnoreCase))
            || note.Contains("wfoly", StringComparison.OrdinalIgnoreCase)
            || note.Contains("wpfoly", StringComparison.OrdinalIgnoreCase)
            || note.StartsWith("vestgear_", StringComparison.OrdinalIgnoreCase)
            || note.StartsWith("weap_", StringComparison.OrdinalIgnoreCase)
            || note.StartsWith("wp_e_", StringComparison.OrdinalIgnoreCase))
            return $"{{ event 5004 {frame} \"{note}\" }}";
        var hand = IkHand().Match(note);
        if (hand.Success)
            return $"{{ event {(hand.Groups[2].Value == "left" ? 9011 : 9021)} {frame} \"{(hand.Groups[1].Value == "in" ? 1 : 0)}\" }}";
        if (Rattle().Match(note) is { Success: true } rattle)
            return $"{{ event 5004 {frame} \"Viewmodel.{char.ToUpperInvariant(rattle.Groups[1].Value[0])}{rattle.Groups[1].Value[1..]}\" }}";
        if (note == "reload checkpoint" && sequence.StartsWith("reload", StringComparison.Ordinal) && !checkpointSeen)
        {
            checkpointSeen = true;
            return $"{{ event 9031 {frame} \"ResetBullets\" }}";
        }
        return null;
    }

    /// <summary>vm_jup_jp03_sm_pmike_mag_30_9p_000 relative to vm_jup_jp03_sm_pmike_rec_000 → mag_30_9p.</summary>
    public static string Token(string stem, string weaponStem)
    {
        var common = stem.Zip(weaponStem).TakeWhile(pair => pair.First == pair.Second).Count();
        var cut = stem.LastIndexOf('_', Math.Max(0, Math.Min(common, stem.Length - 1))) + 1;
        if (stem == weaponStem) cut = stem.LastIndexOf('_', stem.LastIndexOf('_') - 1) + 1;
        var token = VariantSuffix().Replace(stem[cut..], "");
        return string.IsNullOrEmpty(token) ? stem : token;
    }

    /// <summary>
    /// MW Base plays melee sounds from the model (akilo47 animations_basic.qc: melee_miss_* 5004 "MW_Melee.Miss_Medium",
    /// melee_hit_* "MW_Melee.Flesh_Medium"); its Lua Animations Events are never run. CoD's melee clips carry no sound
    /// notetracks, so the swing goes on every bash and the body hit on hits (the QC cannot tell a wall from an actor).
    /// </summary>
    private static void AddMeleeSounds(string qc, CodMeleeSet? melee)
    {
        if (!File.Exists(qc)) return;
        var swing = melee?.Swing ?? "MW_Melee.Miss_Large";
        var hit = melee?.Flesh ?? "MW_Melee.Flesh_Large";
        var lines = File.ReadAllLines(qc).ToList();
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            if (MeleeSequence().Match(lines[i]) is not { Success: true } match) continue;
            // After the sequence's first line (its animation file).
            var events = match.Groups[1].Value == "hit" ? new[] { swing, hit } : [swing];
            lines.InsertRange(i + 2, events.Select(sound => $"	{{ event 5004 0 \"{sound}\" }}"));
        }
        File.WriteAllLines(qc, lines);
    }

    [GeneratedRegex(@"^\$sequence ""melee_(hit|miss)_\d+"" \{")] private static partial Regex MeleeSequence();
    [GeneratedRegex(@"^(?:viewmodel_|[vw]m_)?(.+?)_(?:rec|receiver)(?:_|$)", RegexOptions.IgnoreCase)] private static partial Regex ReceiverName();
    [GeneratedRegex(@"sightglass|sights?_glass|sightalpha|sights_holo", RegexOptions.IgnoreCase)] private static partial Regex BuiltInHoloGlass();

    internal static bool IsRevolver(string weaponStem, IReadOnlyList<(ModelPartSpec Part, string Token)[]> groups)
    {
        if (groups.SelectMany(g => g).Any(item =>
                item.Token.StartsWith("cylinder", StringComparison.OrdinalIgnoreCase)
                || item.Token.StartsWith("cyl", StringComparison.OrdinalIgnoreCase)))
            return true;
        var lower = weaponStem.ToLowerInvariant();
        return lower.Contains("rsierra", StringComparison.Ordinal)
            || lower.Contains("cpapa", StringComparison.Ordinal)
            || lower.Contains("swhiskey", StringComparison.Ordinal)
            || lower.Contains("revolver", StringComparison.Ordinal);
    }

    private static IEnumerable<string> Events(string file, string sequence, bool emitShellEject = true, bool hasWeaponFocus = true)
    {
        var animation = CastReader.Load(file).RootNodes.SelectMany(DescendantsAndSelf).OfType<AnimationNode>().FirstOrDefault();
        var lines = new List<(int Frame, string Line)>();
        // MW Base ResetBullets flips j_mag1 to the new round count: put it where j_mag1 turns into the new magazine.
        var reset = animation is not null && sequence.StartsWith("reload", StringComparison.Ordinal) ? MagCutFrame(animation) : null;
        if (sequence.StartsWith("fire", StringComparison.Ordinal))
        {
            lines.Add((0, "{ event 9001 0 \"MuzzleFlash muzzle\" }"));
            if (emitShellEject)
                lines.Add((0, "{ event 6001 0 \"shell_eject\" }"));
        }
        else if (sequence.StartsWith("gl_fire", StringComparison.Ordinal))
        {
            lines.Add((0, "{ event 9001 0 \"UnderbarrelMuzzleFlash muzzle\" }"));
        }
        else if (sequence.StartsWith("mk01_fire", StringComparison.Ordinal))
        {
            lines.Add((0, "{ event 9001 0 \"UnderbarrelMuzzleFlash muzzle\" }"));
            lines.Add((0, "{ event 6001 0 \"shell_eject\" }"));
        }
        if (animation is not null)
        {
            var scale = animation.Framerate > 0 ? Fps / animation.Framerate : 1;
            var checkpoint = false;
            var isBlueprintInspect = sequence.StartsWith("inspect_v", StringComparison.OrdinalIgnoreCase);
            // CoD clips carry the foley of every magazine variant (inspect has plain + smag + xmag); keep this sequence's own.
            var variant = QcAttachments.VariantOf(sequence);
            foreach (var (note, frame) in animation.NotificationTracks
                .SelectMany(track => Frames(track.KeyFrameBuffer).Select(value => (Name: track.Name ?? "", Frame: (int)MathF.Round(value * scale))))
                .Where(item => !item.Name.Contains("wfoly", StringComparison.OrdinalIgnoreCase) || QcAttachments.VariantOf(item.Name) == variant)
                .OrderBy(item => item.Frame))
            {
                if (isBlueprintInspect && BlueprintInspectVfxEvent(note, frame, hasWeaponFocus) is { } vfxLine)
                {
                    lines.Add((frame, vfxLine));
                    continue;
                }
                if (EventLine(note, frame, sequence, ref checkpoint) is { } line)
                    lines.Add(reset is { } cut && line.Contains("ResetBullets", StringComparison.Ordinal) ? (cut, $"{{ event 9031 {cut} \"ResetBullets\" }}") : (frame, line));
            }
        }
        return lines.OrderBy(item => item.Frame).Select(item => item.Line);
    }

    private static string? BlueprintInspectVfxEvent(string rawNote, int frame, bool hasWeaponFocus)
    {
        var parts = rawNote.Split(',');
        if (parts.Length < 2) return null;
        if (!parts[0].Trim().Equals("fx_playfxontag", StringComparison.OrdinalIgnoreCase)) return null;
        var fxPath = parts[1].Trim().ToLowerInvariant();
        var tag = parts.Length >= 3 ? parts[2].Trim().ToLowerInvariant() : "";
        if (tag == "tag_camera") return null; // avoid blinding the viewport with full-screen camera FX
        if (fxPath.Contains("gun_flash", StringComparison.Ordinal) || fxPath.Contains("flash", StringComparison.Ordinal))
            return $"{{ event 9001 {frame} \"Inspect_Flash tag_sling\" }}";
        var attach = hasWeaponFocus && (tag == "tag_weapon_focus" || tag.Length == 0) ? "tag_weapon_focus" : "tag_sling";
        return $"{{ event 9001 {frame} \"Inspect_Aura {attach}\" }}";
    }

    /// <summary>
    /// ikrule ranges (start peak tail end, 30 fps frames) while CoD's notetracks keep the left hand on the gun:
    /// ik_out_*_left_hand release it (walk_to_super_sprint), ik_in_*_left_hand bring it back (super_sprint_to_walk).
    /// shortcut: assumes one release and/or one return per clip, as in CoD transitions; split windows if a clip has more.
    /// </summary>
    private static List<string> LeftHandIkRanges(string file, int frames)
    {
        var ranges = new List<string>();
        var animation = CastReader.Load(file).RootNodes.SelectMany(DescendantsAndSelf).OfType<AnimationNode>().FirstOrDefault();
        if (animation is null) return ranges;
        var scale = animation.Framerate > 0 ? Fps / animation.Framerate : 1;
        var last = frames - 1;
        int? Note(string name) => animation.NotificationTracks.Where(track => track.Name.Trim() == name)
            .SelectMany(track => Frames(track.KeyFrameBuffer)).Select(value => (int?)Math.Clamp((int)MathF.Round(value * scale), 0, last)).Min();
        if (Note("ik_out_start_left_hand") is { } release && Math.Max(release, Note("ik_out_end_left_hand") ?? release) > 0)
            ranges.Add($"0 0 {release} {Math.Max(release, Note("ik_out_end_left_hand") ?? release)}");
        if (Note("ik_in_start_left_hand") is { } back)
            ranges.Add($"{back} {Math.Max(back, Note("ik_in_end_left_hand") ?? back)} {last} {last}");
        return ranges;
    }

    private static IEnumerable<float> Frames(CastProperty property) => property switch
    {
        CastArrayProperty<byte> values => values.Values.Select(value => (float)value),
        CastArrayProperty<ushort> values => values.Values.Select(value => (float)value),
        CastArrayProperty<uint> values => values.Values.Select(value => (float)value),
        CastArrayProperty<float> values => values.Values,
        _ => [],
    };

    private static SkeletonMergePlan Plan(IEnumerable<ModelPartSpec> parts) =>
        SkeletonMergePlan.Build(parts.Select(AnimationExportEngine.ToCompatibilityPart), false);

    private static Dictionary<string, Vector3> CollectMuzzleOffsets(IReadOnlyList<(ModelPartSpec Part, string Token)[]> groups)
    {
        var muzzleOffsets = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            var tips = group.Select(item => (item.Token, Tags: BarrelTags(Plan([item.Part with { ParentBoneTag = "" }]).Skeleton))).ToArray();
            if (!tips[0].Tags.TryGetValue("tag_silencer", out var home)) continue;
            foreach (var (token, tags) in tips.Skip(1))
                if (tags.TryGetValue("tag_silencer", out var tip) && (tip.P - home.P).Length() > 0.01f)
                    muzzleOffsets[token] = tip.P - home.P;
        }
        return muzzleOffsets;
    }

    /// <summary>
    /// CW 2.5 IronsightPos / IronsightAng reproducing CoD's ADS pose. CW 2.5 rotates FIRST
    /// (R = Ry(-ax) * Rz(ay) * Rx(az)) and translates SECOND in that rotated frame (Right*px + Forward*py + Up*pz).
    /// </summary>
    public static (Vector3 Pos, Vector3 Ang)? SolveCwSight(string idleSmd, string adsSmd)
    {
        // The delta is rigid, so any gun bone gives the same answer. Weapons without tag_sight_on (Erad, KBS Longbow, Revolver,
        // Chargeshot, Cheytac...) used to get IronsightPos 0,0,0 and no ADS at all.
        foreach (var bone in new[] { "tag_sight_on", "j_gun", "tag_weapon" })
            if (BoneInView(idleSmd, bone) is { } hip && BoneInView(adsSmd, bone) is { } ads)
                return SolveCwSightFromPoses(hip, LevelResidualRoll(ads));
        return null;
    }

    internal static (Vector3 P, Quaternion Q) LevelResidualRoll((Vector3 P, Quaternion Q) pose)
    {
        var x = Vector3.Transform(Vector3.UnitX, pose.Q);
        var y = Vector3.Transform(Vector3.UnitY, pose.Q);
        var z = Vector3.Transform(Vector3.UnitZ, pose.Q);
        const float Deg = 180f / MathF.PI;
        var pitch = MathF.Atan2(x.Z, x.X) * Deg;
        var yaw = MathF.Asin(Math.Clamp(x.Y, -1f, 1f)) * Deg;
        var rollRad = MathF.Atan2(-z.Y, y.Y);
        var roll = rollRad * Deg;
        // Level pure side-cant hip rolls (e.g. Trencher -13.5°, Auger -10°) without touching pitched launchers/tilted frames.
        if (MathF.Abs(pitch) < 5f && MathF.Abs(yaw) < 5f && MathF.Abs(roll) > 2f && MathF.Abs(roll) < 30f)
        {
            var levelQ = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -rollRad);
            return (Vector3.Transform(pose.P, levelQ), Quaternion.Normalize(levelQ * pose.Q));
        }
        return pose;
    }

    internal static (Vector3 Pos, Vector3 Ang) SolveCwSightFromPoses((Vector3 P, Quaternion Q) hip, (Vector3 P, Quaternion Q) ads)
    {
        var (t, q) = Mul(ads, Inverse(hip));
        Vector3 Column(Vector3 axis) => Vector3.Transform(axis, q);
        var (x, y, z) = (Column(Vector3.UnitX), Column(Vector3.UnitY), Column(Vector3.UnitZ));
        const float Degrees = 180 / MathF.PI;
        var ay = MathF.Asin(Math.Clamp(x.Y, -1, 1));
        var ax = MathF.Atan2(x.Z, x.X);
        var az = MathF.Atan2(-z.Y, y.Y);
        var tLocal = Vector3.Transform(t, Quaternion.Conjugate(q));
        return (new Vector3(-tLocal.Y, tLocal.X, tLocal.Z), new Vector3(ax, ay, az) * Degrees);
    }

    private static Dictionary<string, (Vector3 Pos, Vector3 Ang)> SolveCwOpticSights(string animsDir, string idleSmd, string adsSmd, IReadOnlyList<Cw25PackPart> pack)
    {
        var result = new Dictionary<string, (Vector3 Pos, Vector3 Ang)>(StringComparer.Ordinal);
        foreach (var part in pack)
        {
            if (part.Category != "sights" || part.AimKey is null || part.ReticleLocal is not { } reticleLocal) continue;
            if (BoneInView(idleSmd, part.Mount) is not { } mountPose) continue;
            var reticleInView = mountPose.P + Vector3.Transform(reticleLocal, mountPose.Q);
            var isVmhPart = part.Class.Contains("vmh", StringComparison.OrdinalIgnoreCase);
            var isMagnified = isVmhPart
                || part.Class.Contains("acog", StringComparison.OrdinalIgnoreCase)
                || part.Class.Contains("fourx", StringComparison.OrdinalIgnoreCase)
                || part.Class.Contains("scope", StringComparison.OrdinalIgnoreCase)
                || part.Class.Contains("hybrid", StringComparison.OrdinalIgnoreCase)
                || part.Class.Contains("therm", StringComparison.OrdinalIgnoreCase);

            // Prefer CoD's authored per-optic ADS clip (ads_up_acog, ads_up_elo, ads_up_reflex...) for authentic eye relief.
            // In CoD, magnified optics also zoom the viewmodel FOV (~32° vs CW 2.5 PiP's unzoomed 48° outer viewmodel), so pull PiP
            // scopes closer along X so the scope housing subtends the authentic screen width.
            float eyeDist = isVmhPart ? 5.6f : (isMagnified ? 5.2f : 8.5f);
            var opticAdsSmd = FindOpticAdsSmd(animsDir, part.Class, part.Mount);
            if (opticAdsSmd is not null && BoneInView(opticAdsSmd, part.Mount) is { } adsMount)
            {
                var adsReticle = adsMount.P + Vector3.Transform(reticleLocal, adsMount.Q);
                eyeDist = isVmhPart ? adsReticle.X * 0.74f : (isMagnified ? adsReticle.X * 0.71f : adsReticle.X);
            }
            if (part.LensRadius is > 0.05f and var lensR && part.Class.Contains("scope", StringComparison.OrdinalIgnoreCase))
                eyeDist = MathF.Max(eyeDist, lensR * 9.2f);
            var targetReticle = new Vector3(eyeDist, 0, 0);
            var fallbackAdsQ = File.Exists(adsSmd) && BoneInView(adsSmd, part.Mount) is { } baseAdsMount ? baseAdsMount.Q : Quaternion.Identity;
            var rawTargetQ = opticAdsSmd is not null && BoneInView(opticAdsSmd, part.Mount) is { } am ? am.Q : fallbackAdsQ;
            var targetQ = LevelResidualRoll((Vector3.Zero, rawTargetQ)).Q;
            result[part.AimKey] = SolveCwSightFromPoses((reticleInView, mountPose.Q), (targetReticle, targetQ));
        }
        return result;
    }

    private static Dictionary<string, (Vector3 Pos, Vector3 Ang)> SolveCwBackupSights(string animsDir, string idleSmd, IReadOnlyList<Cw25PackPart> pack)
    {
        var result = new Dictionary<string, (Vector3 Pos, Vector3 Ang)>(StringComparer.Ordinal);
        foreach (var part in pack)
        {
            if (part.Category != "sights" || part.BackupReticleLocal is not { } backupLocal) continue;
            if (BoneInView(idleSmd, part.Mount) is not { } mountPose) continue;
            var cantedPosHip = mountPose.P + Vector3.Transform(backupLocal, mountPose.Q);
            var cantedRotHip = Quaternion.Normalize(mountPose.Q * Quaternion.CreateFromAxisAngle(Vector3.UnitX, part.BackupRollDeg * MathF.PI / 180f));

            float eyeDist = 7.1f;
            var isAdsSmd = Path.Combine(animsDir, "ads_up_acog_is.smd");
            if (File.Exists(isAdsSmd) && BoneInView(isAdsSmd, part.Mount) is { } adsMount)
                eyeDist = (adsMount.P + Vector3.Transform(backupLocal, adsMount.Q)).X * 0.71f;

            result[part.Class] = SolveCwSightFromPoses((cantedPosHip, cantedRotHip), (new Vector3(eyeDist, 0, 0), Quaternion.Identity));
        }
        return result;
    }

    /// <summary>
    /// Solves CW 2.5 WMPos / WMAng aligning the worldmodel's weapon root bone (parented at origin of ValveBiped.Bip01_R_Hand
    /// with $origin 0 0 0 -90) to CoD's right-hand grip pose in idle.smd via ValveBipedBones.qci's j_wrist_ri -> Bip01_R_Hand offset.
    /// </summary>
    public static (Vector3 Pos, Vector3 Ang)? SolveCwWorldModel(string idleSmd, Skeleton worldSkeleton)
    {
        if (!File.Exists(idleSmd) || worldSkeleton.Bones.Count == 0) return null;
        var worldRoot = worldSkeleton.Bones[0].Name!;
        if (BoneInView(idleSmd, "j_wrist_ri") is not { } wrist) return null;
        var gun = BoneInView(idleSmd, worldRoot + "__weapon") ?? BoneInView(idleSmd, worldRoot);
        if (gun is not { } gunPose) return null;
        if (TryGetValveBipedHandInWrist() is not { } handInWrist) return null;
        var hand = Mul(wrist, handInWrist);
        var handToGun = Mul(Inverse(hand), gunPose);
        return SolveCwSightFromPoses((Vector3.Zero, Quaternion.Identity), handToGun);
    }

    private static (Vector3 P, Quaternion Q)? TryGetValveBipedHandInWrist()
    {
        foreach (var line in ValveBipedBones().Definitions.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("$definebone \"ValveBiped.Bip01_R_Hand\" \"j_wrist_ri\"", StringComparison.Ordinal)) continue;
            var after = trimmed["$definebone \"ValveBiped.Bip01_R_Hand\" \"j_wrist_ri\"".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (after.Length < 6) return null;
            float Parse(int idx) => float.Parse(after[idx], CultureInfo.InvariantCulture);
            const float Deg2Rad = MathF.PI / 180f;
            var p = new Vector3(Parse(0), Parse(1), Parse(2));
            var pitchY = Parse(3) * Deg2Rad;
            var yawZ = Parse(4) * Deg2Rad;
            var rollX = Parse(5) * Deg2Rad;
            var q = Quaternion.Normalize(
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, yawZ)
                * Quaternion.CreateFromAxisAngle(Vector3.UnitY, pitchY)
                * Quaternion.CreateFromAxisAngle(Vector3.UnitX, rollX));
            return (p, q);
        }
        return null;
    }

    /// <summary>
    /// Writes anims/w_idle.smd for CW 2.5 worldmodels: keeps the weapon root at rest on ValveBiped.Bip01_R_Hand while applying
    /// idle.smd's frame-0 local transforms to child bones (such as CoD spline sling straps whose bind pose is an unposed strip).
    /// </summary>
    private static void WriteWorldIdleSmd(string idleSmd, Skeleton worldSkeleton, string outSmd)
    {
        var idleNames = new Dictionary<int, string>();
        var idleIndexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var idleParents = new Dictionary<int, int>();
        var idleFrame0 = new Dictionary<int, float[]>();
        if (File.Exists(idleSmd))
        {
            string? mode = null;
            var inFrame0 = false;
            foreach (var line in File.ReadLines(idleSmd))
            {
                var trimmed = line.Trim();
                if (trimmed is "nodes" or "skeleton") { mode = trimmed; continue; }
                if (trimmed == "end") { if (mode == "skeleton") break; mode = null; continue; }
                if (mode == "nodes")
                {
                    var quoted = line.Split('"');
                    if (quoted.Length < 3) continue;
                    var idx = int.Parse(quoted[0].Trim(), CultureInfo.InvariantCulture);
                    idleNames[idx] = quoted[1];
                    idleIndexByName[quoted[1]] = idx;
                    idleParents[idx] = int.Parse(quoted[2].Trim(), CultureInfo.InvariantCulture);
                }
                else if (mode == "skeleton")
                {
                    var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 0) continue;
                    if (parts[0] == "time")
                    {
                        if (inFrame0) break;
                        inFrame0 = parts.Length > 1 && parts[1] == "0";
                        continue;
                    }
                    if (inFrame0 && parts.Length >= 7 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var bIdx))
                        idleFrame0[bIdx] = parts[1..7].Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                }
            }
        }

        var boneIndex = new Dictionary<SkeletonBone, int>();
        for (var i = 0; i < worldSkeleton.Bones.Count; i++) boneIndex[worldSkeleton.Bones[i]] = i + 1;

        var sb = new StringBuilder();
        sb.AppendLine("version 1\nnodes");
        sb.AppendLine($"0 \"{HandBone}\" -1");
        for (var i = 0; i < worldSkeleton.Bones.Count; i++)
        {
            var bone = worldSkeleton.Bones[i];
            var parentIdx = bone.Parent is { } p && boneIndex.TryGetValue(p, out var pIdx) ? pIdx : 0;
            sb.AppendLine($"{i + 1} \"{bone.Name}\" {parentIdx}");
        }
        sb.AppendLine("end\nskeleton\ntime 0");
        sb.AppendLine("0 0 0 0 0 0 0");
        var spareMag = SpareMagazineBones(worldSkeleton);
        for (var i = 0; i < worldSkeleton.Bones.Count; i++)
        {
            var bone = worldSkeleton.Bones[i];
            float[]? posed = null;
            if (bone.Parent is { } parent && !spareMag.Contains(bone.Name!))
            {
                int matchIdx = -1;
                if (idleIndexByName.TryGetValue(bone.Name + "__weapon", out var wIdx)) matchIdx = wIdx;
                else if (idleIndexByName.TryGetValue(bone.Name!, out var nIdx)
                    && idleParents.TryGetValue(nIdx, out var pNode) && pNode >= 0
                    && idleNames.TryGetValue(pNode, out var pName)
                    && (string.Equals(pName, parent.Name, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(pName, parent.Name + "__weapon", StringComparison.OrdinalIgnoreCase)))
                {
                    matchIdx = nIdx;
                }
                if (matchIdx >= 0) idleFrame0.TryGetValue(matchIdx, out posed);
            }
            if (posed is not null)
            {
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"{i + 1} {Number(posed[0])} {Number(posed[1])} {Number(posed[2])} {Number(posed[3])} {Number(posed[4])} {Number(posed[5])}"));
            }
            else
            {
                var p = bone.BaseLocalTranslation * Inches;
                var e = SmdAnimationExporter.ToEulerXyz(bone.BaseLocalRotation);
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"{i + 1} {Number(p.X)} {Number(p.Y)} {Number(p.Z)} {Number(e.X)} {Number(e.Y)} {Number(e.Z)}"));
            }
        }
        sb.AppendLine("end");
        File.WriteAllText(outSmd, sb.ToString());
    }

    private static string? FindOpticAdsSmd(string animsDir, string className, string mount)
    {
        var low = (className + "_" + mount).ToLowerInvariant();
        string[] suffixes = low.Contains("acog") ? ["acog"]
            : low.Contains("elo") ? ["elo"]
            : low.Contains("vmh") || low.Contains("hybrid") ? ["hybrid", "vmh"]
            : low.Contains("thermal") || low.Contains("therm") ? ["thermal"]
            : low.Contains("phase") ? ["phase"]
            : low.Contains("reflex") ? ["reflex"]
            : [];
        foreach (var suffix in suffixes)
        {
            var candidate = Path.Combine(animsDir, $"ads_up_{suffix}.smd");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    internal static HashSet<string>? InferAllowedPackClassesFromStats(Cod20Stats.Weapon? codStats, string weaponName)
    {
        if (codStats?.Attachments is not { Length: > 0 } atts) return null;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var profile = Iw7WeaponProfiles.Resolve(codStats.Name, weaponName);
        var isEnergy = Cw25Traits.IsEnergyWeapon(codStats, profile);
        foreach (var raw in atts)
        {
            var a = raw.ToLowerInvariant();
            if (a.StartsWith("reflex")) set.Add("att_cod_reflex_base");
            else if (a.StartsWith("elo")) set.Add("att_cod_elosight");
            else if (a.StartsWith("phase")) set.Add("att_cod_phasetracker");
            else if (a.StartsWith("thermal")) set.Add("att_cod_thermalhybrid");
            else if (a.StartsWith("acog")) set.Add(a.Contains("noalt") ? "att_cod_acogdigital_sniper" : "att_cod_acogdigital");
            else if (a.StartsWith("hybrid") || a.StartsWith("vmh")) set.Add(a.Contains("noalt") ? "att_cod_vmh_noalt" : "att_cod_vmh");
            else if (a.Contains("silencer") || a.Contains("suppressor"))
                set.Add(Cw25Traits.PickPreferredSuppressor(codStats.WeapClass, isEnergy, profile));
            else if (a.StartsWith("grip") && !a.StartsWith("griphide"))
                set.Add(Cw25Traits.PickPreferredForegrip(codStats.WeapClass, profile));
        }
        if (profile?.FactoryScope is { } factoryScope)
            set.Add(factoryScope);
        return set.Count > 0 ? set : null;
    }

    internal static List<Cw25PackPart> NormalizeCw25MuzzleSelection(List<Cw25PackPart> cwPack, Cod20Stats.Weapon? codStats, string weaponName)
    {
        var muzzles = cwPack.Where(p => p.Category.Equals("muzzles", StringComparison.OrdinalIgnoreCase)).ToList();
        if (muzzles.Count <= 1) return cwPack;
        var profile = Iw7WeaponProfiles.Resolve(codStats?.Name, weaponName);
        var isEnergy = Cw25Traits.IsEnergyWeapon(codStats, profile);
        var preferred = Cw25Traits.PickPreferredSuppressor(codStats?.WeapClass, isEnergy, profile);
        var chosen = muzzles.FirstOrDefault(m => m.Class.Equals(preferred, StringComparison.OrdinalIgnoreCase)) ?? muzzles[0];
        return cwPack.Where(p => !p.Category.Equals("muzzles", StringComparison.OrdinalIgnoreCase) || p.Class.Equals(chosen.Class, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private static Vector3? SmdBoundsCenter(string smd)
    {
        if (!File.Exists(smd)) return null;
        var inTriangles = false;
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        var count = 0;
        foreach (var line in File.ReadLines(smd))
        {
            var trimmed = line.Trim();
            if (trimmed == "triangles") { inTriangles = true; continue; }
            if (trimmed == "end") { if (inTriangles) break; continue; }
            if (!inTriangles) continue;
            var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4 || !int.TryParse(parts[0], out _)) continue;
            if (float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                && float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
            {
                var p = new Vector3(x, y, z);
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
                count++;
            }
        }
        return count == 0 ? null : (min + max) * 0.5f;
    }

    /// <summary>ARC9 IronSights reproducing CoD's ADS pose: the rigid move of tag_sight_on (in tag_view space) from the hip idle to
    /// the last frame of ads_up. ARC9 adds Pos along (right, forward, up) and then rotates about the fixed up/right/forward
    /// axes by Ang (p, y, r), i.e. Q = Rfwd(r) * Rright(y) * Rup(p); in view space (x fwd, y left, z up) that is Rx(r) Ry(-y) Rz(p).
    /// </summary>
    private static (Vector3 Pos, Vector3 Ang)? SolveSight(string idleSmd, string adsSmd)
    {
        if (BoneInView(idleSmd, "tag_sight_on") is not { } hip || BoneInView(adsSmd, "tag_sight_on") is not { } ads) return null;
        var (t, q) = Mul(ads, Inverse(hip));
        Vector3 Column(Vector3 axis) => Vector3.Transform(axis, q);
        var (x, y, z) = (Column(Vector3.UnitX), Column(Vector3.UnitY), Column(Vector3.UnitZ));
        const float Degrees = 180 / MathF.PI;
        var pitchAboutRight = -MathF.Asin(Math.Clamp(z.X, -1, 1));
        var yawAboutUp = MathF.Atan2(-y.X, x.X);
        var rollAboutForward = MathF.Atan2(-z.Y, z.Z);
        return (new Vector3(-t.Y, t.X, t.Z), new Vector3(yawAboutUp, pitchAboutRight, rollAboutForward) * Degrees);
    }

    /// <summary>Named bone in tag_view space at the SMD's last frame.</summary>
    private static (Vector3 P, Quaternion Q)? BoneInView(string smd, string boneName)
    {
        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var parents = new Dictionary<int, int>();
        var pose = new Dictionary<int, float[]>();
        string? mode = null;
        foreach (var line in File.ReadLines(smd))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            if (parts[0] is "nodes" or "skeleton") { mode = parts[0]; continue; }
            if (parts[0] == "end") { if (mode == "skeleton") break; mode = null; continue; }
            if (mode == "nodes")
            {
                var quoted = line.Split('"');
                var index = int.Parse(parts[0], CultureInfo.InvariantCulture);
                names[quoted[1]] = index;
                parents[index] = int.Parse(quoted[2], CultureInfo.InvariantCulture);
            }
            // Later frames overwrite earlier ones: the last frame wins.
            else if (mode == "skeleton" && parts[0] != "time")
                pose[int.Parse(parts[0], CultureInfo.InvariantCulture)] = parts[1..7].Select(value => float.Parse(value, CultureInfo.InvariantCulture)).ToArray();
        }
        if (!names.TryGetValue("tag_view", out var view) || !names.TryGetValue(boneName, out var target)) return null;
        var cache = new Dictionary<int, (Vector3 P, Quaternion Q)>();
        (Vector3 P, Quaternion Q) World(int bone)
        {
            if (cache.TryGetValue(bone, out var hit)) return hit;
            var v = pose[bone];
            // SMD euler: R = Rz * Ry * Rx.
            var local = (new Vector3(v[0], v[1], v[2]), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, v[5])
                * Quaternion.CreateFromAxisAngle(Vector3.UnitY, v[4]) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, v[3]));
            return cache[bone] = parents[bone] < 0 ? local : Mul(World(parents[bone]), local);
        }
        return Mul(Inverse(World(view)), World(target));
    }

    /// <summary>Writes <paramref name="qc"/> with every $include replaced by the file's text (recursively, paths relative to the project).</summary>
    private static string Flatten(string root, string qc, string output)
    {
        var text = new StringBuilder();
        void Append(string file)
        {
            foreach (var line in File.ReadLines(file))
            {
                var include = IncludeLine().Match(line);
                if (include.Success) Append(Path.Combine(root, include.Groups[1].Value.Replace('\\', '/')));
                else text.AppendLine(line);
            }
        }
        Append(qc);
        File.WriteAllText(output, text.ToString());
        return output;
    }

    /// <summary>Bodygroup name of an attachment group: its shortest token's first word (bar_long + bar_short -> bar).</summary>
    private static string GroupName((ModelPartSpec Part, string Token)[] group) => group.MinBy(item => item.Token.Length).Token.Split('_')[0];

    /// <summary>Writes every frame of an animation SMD as its own one-frame SMD (held poses); returns their anims/ names.</summary>
    private static List<string> FrameSmds(string source, string output, string layer)
    {
        var lines = File.ReadAllLines(source);
        var start = Array.IndexOf(lines, "time 0");
        var end = Array.FindIndex(lines, start, line => line == "end");
        var times = Enumerable.Range(start, end - start).Where(index => lines[index].StartsWith("time ", StringComparison.Ordinal)).Append(end).ToArray();
        var names = new List<string>();
        for (var frame = 0; frame < times.Length - 1; frame++)
        {
            var name = $"{layer}_{frame:00}.smd";
            File.WriteAllLines(Path.Combine(output, "anims", name),
                lines[..start].Append("time 0").Concat(lines[(times[frame] + 1)..times[frame + 1]]).Append("end"));
            names.Add(name);
        }
        return names;
    }

    /// <summary>
    /// Writes anims/&lt;layer&gt;_idle.smd: the idle's first pose held for the loop's frame count. Both blend
    /// endpoints of a delta sequence need equal length, otherwise studiomdl resamples them and the layer shakes.
    /// </summary>
    private static string HeldIdle(string output, string layer, int frames)
    {
        var lines = File.ReadAllLines(Path.Combine(output, "anims", "idle.smd"));
        var start = Array.IndexOf(lines, "time 0");
        var end = Array.FindIndex(lines, start + 1, line => line.StartsWith("time ", StringComparison.Ordinal) || line == "end");
        var pose = lines[(start + 1)..end];
        var text = new StringBuilder();
        foreach (var line in lines[..start]) text.AppendLine(line);
        for (var frame = 0; frame < Math.Max(1, frames); frame++)
        {
            text.AppendLine($"time {frame}");
            foreach (var line in pose) text.AppendLine(line);
        }
        text.AppendLine("end");
        var name = layer + "_idle.smd";
        File.WriteAllText(Path.Combine(output, "anims", name), text.ToString());
        return name;
    }

    private static readonly string[] WeaponMotionBones = ["tag_weapon", "tag_camera"];

    /// <summary>
    /// Copies a shared locomotion clip keeping only tag_weapon/tag_camera as additive deltas, scaled. Loops are taken
    /// relative to their first key; offset and transition clips (*_additive, *_to_*) are already deltas from rest
    /// (mpapa5 jog_offset_additive is -8.8°, akilo47's decompiled jog_offset -8.6°), so they are kept as-is.
    /// </summary>
    private static string WeaponOnlyDelta(string file, bool loop, string staging, float scale)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        var cast = CastReader.Load(file);
        foreach (var animation in cast.RootNodes.SelectMany(DescendantsAndSelf).OfType<AnimationNode>().ToArray())
            foreach (var curve in animation.Children.OfType<CurveNode>().ToArray())
            {
                if (!WeaponMotionBones.Contains(curve.NodeName, StringComparer.OrdinalIgnoreCase)) { animation.Children.Remove(curve); continue; }
                switch (curve.KeyValueBuffer)
                {
                    case CastArrayProperty<Vector4> { Values.Count: > 0 } values:
                        var inverse = loop ? Quaternion.Inverse(Quaternion.Normalize(ToQuaternion(values.Values[0]))) : Quaternion.Identity;
                        values.Values = values.Values.Select(value => { var q = Quaternion.Slerp(Quaternion.Identity, Quaternion.Normalize(inverse * ToQuaternion(value)), scale); return new Vector4(q.X, q.Y, q.Z, q.W); }).ToList();
                        break;
                    case CastArrayProperty<float> { Values.Count: > 0 } values:
                        var first = loop ? values.Values[0] : 0;
                        values.Values = values.Values.Select(value => (value - first) * scale).ToList();
                        break;
                    default: animation.Children.Remove(curve); continue;
                }
                curve.Mode = "additive";
            }
        var output = Path.Combine(staging, $"{name}_weapon_delta.cast");
        CastWriter.Save(output, cast);
        return output;
    }

    private static string WithoutClavicleSlide(string file, string staging, float bob = 1)
    {
        var cast = CastReader.Load(file);
        foreach (var animation in cast.RootNodes.SelectMany(DescendantsAndSelf).OfType<AnimationNode>().ToArray())
            foreach (var curve in animation.Children.OfType<CurveNode>().ToArray())
            {
                if (curve.NodeName.StartsWith("j_clavicle_", StringComparison.OrdinalIgnoreCase) && curve.KeyPropertyName is "tx" or "ty" or "tz")
                    animation.Children.Remove(curve);
                // Scaled around frame 0: the loop layer subtracts its first frame. tag_weapon's ~30° pitch wobble moves the
                // gun as much as its translation does.
                else if (bob != 1 && WeaponMotionBones.Contains(curve.NodeName, StringComparer.OrdinalIgnoreCase))
                    switch (curve.KeyValueBuffer)
                    {
                        case CastArrayProperty<float> { Values.Count: > 0 } values:
                            var first = values.Values[0];
                            values.Values = values.Values.Select(value => first + (value - first) * bob).ToList();
                            break;
                        case CastArrayProperty<Vector4> { Values.Count: > 0 } values:
                            var q0 = Quaternion.Normalize(ToQuaternion(values.Values[0]));
                            var inverse = Quaternion.Inverse(q0);
                            values.Values = values.Values.Select(value => { var q = q0 * Quaternion.Slerp(Quaternion.Identity, Quaternion.Normalize(inverse * ToQuaternion(value)), bob); return new Vector4(q.X, q.Y, q.Z, q.W); }).ToList();
                            break;
                    }
            }
        var output = Path.Combine(staging, $"{Path.GetFileNameWithoutExtension(file)}_no_clavicle_slide.cast");
        CastWriter.Save(output, cast);
        return output;
    }

    private static Quaternion ToQuaternion(Vector4 value) => new(value.X, value.Y, value.Z, value.W);

    private static int Bake(SkeletonMergePlan plan, string file, string output, IReadOnlyList<AnimationLayerSpec>? layers = null, string? basePose = null,
        string leftHandPose = "", bool leftIk = true, string leftIkTarget = "", bool smoothIkTransitions = false, bool rightIk = true)
    {
        // Camera-only clips (ads_up/down, idle_empty: just tag_ads) leave the arms in bind pose;
        // play them as a Normal layer over idle and keep only the clip's own length.
        int? trim = null;
        if (layers is null && basePose is not null && file != basePose && !AnimatesBone(file, RightIk.EndBone) && !AnimatesBone(file, LeftIk.EndBone))
        {
            trim = (int)MathF.Ceiling(AnimationClipMetadataReader.Read(file, Fps).FrameCount);
            layers = [new AnimationLayerSpec(file, AnimationLayerKind.Normal)];
            file = basePose;
        }
        var job = new AnimationExportJob(file, Path.GetFileNameWithoutExtension(output), Path.GetDirectoryName(output)!, Fps,
            EnableLeftHandIk: leftIk, EnableRightHandIk: rightIk, LeftHandPoseFile: leftHandPose, Layers: layers);
        var baked = AnimationConverter.Bake(plan, AnimationExportEngine.ToCompatibilityAnimation(job),
            AnimationExportEngine.ToIkSettings(LeftIk, leftIkTarget), AnimationExportEngine.ToIkSettings(RightIk, ""), false, false,
            smoothIkTransitions: smoothIkTransitions);
        if (trim is { } frames)
            foreach (var target in baked.Targets)
            {
                target.TranslationFrames?.RemoveAll(key => key.Frame >= frames);
                target.RotationFrames?.RemoveAll(key => key.Frame >= frames);
                target.ScaleFrames?.RemoveAll(key => key.Frame >= frames);
            }
        SmdAnimationExporter.Save(output, baked, Inches);
        return Math.Max(1, (int)baked.GetAnimationFrameCount());
    }

    private static (Vector3 P, Quaternion Q) Mul((Vector3 P, Quaternion Q) a, (Vector3 P, Quaternion Q) b) =>
        (a.P + Vector3.Transform(b.P, a.Q), Quaternion.Normalize(a.Q * b.Q));

    private static (Vector3 P, Quaternion Q) Inverse((Vector3 P, Quaternion Q) a)
    {
        var q = Quaternion.Inverse(a.Q);
        return (-Vector3.Transform(a.P, q), q);
    }

    /// <summary>
    /// The grip pose keys tag_weapon_left (gun in left-wrist space). With the pose applied, the wrist that holds the
    /// gun there is gun * inverse(tag_weapon_left). Bakes the pose once, solves that wrist, and returns a Normal layer
    /// keying tag_ik_loc_le onto it so the baked left IK moves the hand to the foregrip (MW Base grip_*_offset).
    /// A CoD grip instead puts the wrist where CoD's IK does: its own tag_ik_loc_le_foregrip plus the pose's offset of that tag.
    /// </summary>
    private static AnimationLayerSpec GripTarget(SkeletonMergePlan plan, string idle, string pose, string staging, CodGrip? grip = null)
    {
        var (world, wrist, bones) = PoseFrame(plan, idle, pose, staging);
        var target = bones[LeftIk.TargetBone];
        if (grip is not null) wrist = Mul(world(bones[grip.Mount]), GripWrist(grip.Target, ForegripOffset(pose)));
        else if (bones.TryGetValue("tag_ik_loc_le_foregrip", out var weaponFg)) wrist = GripWrist(world(weaponFg), ForegripOffset(pose));
        var (position, rotation) = Mul(Inverse(world(target.Parent)), wrist);

        var cast = CastReader.Load(idle);
        var animation = cast.RootNodes.SelectMany(DescendantsAndSelf).OfType<AnimationNode>().First();
        foreach (var child in animation.Children.ToArray()) animation.Children.Remove(child);
        void Add(string key, CastProperty value) => animation.Children.Add(new CurveNode
        {
            NodeName = target.Name!, KeyPropertyName = key, Mode = "absolute",
            KeyFrameBuffer = new CastArrayProperty<uint>([0]), KeyValueBuffer = value,
        });
        Add("rq", new CastArrayProperty<Vector4>([new(rotation.X, rotation.Y, rotation.Z, rotation.W)]));
        Add("tx", new CastArrayProperty<float>([position.X]));
        Add("ty", new CastArrayProperty<float>([position.Y]));
        Add("tz", new CastArrayProperty<float>([position.Z]));
        var output = Path.Combine(staging, (grip?.Layer ?? Path.GetFileNameWithoutExtension(pose)) + "_iktarget.cast");
        CastWriter.Save(output, cast);
        return new AnimationLayerSpec(output, AnimationLayerKind.Normal);
    }

    /// <summary>Idle with the left-hand pose baked once: world transform per bone, and the wrist that holds the gun at tag_weapon_left.</summary>
    private static (Func<SkeletonBone?, (Vector3 P, Quaternion Q)> World, (Vector3 P, Quaternion Q) Wrist, Dictionary<string, SkeletonBone> Bones)
        PoseFrame(SkeletonMergePlan plan, string idle, string pose, string staging)
    {
        var job = new AnimationExportJob(idle, "grip", staging, Fps, LeftHandPoseFile: pose);
        var baked = AnimationConverter.Bake(plan, AnimationExportEngine.ToCompatibilityAnimation(job),
            AnimationExportEngine.ToIkSettings(LeftIk, ""), AnimationExportEngine.ToIkSettings(RightIk, ""), false, false);
        var tracks = baked.Targets.ToDictionary(item => item.BoneName, StringComparer.OrdinalIgnoreCase);
        (Vector3 P, Quaternion Q) Local(SkeletonBone bone) => tracks.TryGetValue(bone.Name!, out var track)
            ? (track.TranslationFrameCount > 0 ? track.SampleTranslation(0) : bone.BaseLocalTranslation,
               Quaternion.Normalize(track.RotationFrameCount > 0 ? track.SampleRotation(0) : bone.BaseLocalRotation))
            : (bone.BaseLocalTranslation, bone.BaseLocalRotation);
        (Vector3 P, Quaternion Q) World(SkeletonBone? bone) => bone is null ? (Vector3.Zero, Quaternion.Identity) : Mul(World(bone.Parent), Local(bone));
        var bones = plan.Skeleton.Bones.ToDictionary(bone => bone.Name!, StringComparer.OrdinalIgnoreCase);
        var gun = bones.GetValueOrDefault("tag_weapon") ?? throw new InvalidDataException("grip pose needs tag_weapon");
        var weaponLeft = bones.GetValueOrDefault("tag_weapon_left") ?? throw new InvalidDataException("grip pose needs tag_weapon_left");
        return (World, Mul(World(gun), Inverse(Local(weaponLeft))), bones);
    }

    /// <summary>
    /// CoD's left wrist relative to a grip mount: the grip's tag_ik_loc_le_foregrip with the pose's tag keys on top
    /// (translation added in the mount frame, rotation after the tag's). Matches the gun-held wrist of the family's own
    /// grip within 0.05 in (pmike gripvert on vert_01, gripang on angled_01).
    /// </summary>
    private static (Vector3 P, Quaternion Q) GripWrist((Vector3 P, Quaternion Q) foregrip, (Vector3 P, Quaternion Q) offset) =>
        (foregrip.P + offset.P, Quaternion.Normalize(foregrip.Q * offset.Q));

    /// <summary>The pose_l_* keys of tag_ik_loc_le_foregrip: where that pose holds the wrist relative to the foregrip.</summary>
    private static (Vector3 P, Quaternion Q) ForegripOffset(string pose)
    {
        var curves = CastReader.Load(pose).RootNodes.SelectMany(DescendantsAndSelf).OfType<CurveNode>()
            .Where(curve => string.Equals(curve.NodeName, "tag_ik_loc_le_foregrip", StringComparison.OrdinalIgnoreCase)).ToArray();
        float Axis(string key) => curves.FirstOrDefault(curve => curve.KeyPropertyName == key)?.KeyValueBuffer is CastArrayProperty<float> { Values.Count: > 0 } values ? values.Values[0] : 0;
        var rotation = curves.FirstOrDefault(curve => curve.KeyPropertyName == "rq")?.KeyValueBuffer is CastArrayProperty<Vector4> { Values.Count: > 0 } keys
            ? Quaternion.Normalize(ToQuaternion(keys.Values[0])) : Quaternion.Identity;
        return (new(Axis("tx"), Axis("ty"), Axis("tz")), rotation);
    }

    /// <summary>
    /// CoD's pose for a grip family: the pose_l_grip* whose own foregrip (gun-held wrist minus its tag offset, in the mount
    /// frame) is nearest the grip's tag_ik_loc_le_foregrip, by distance plus hand turn (1 rad ~ 3 in; position alone ties
    /// stop_05, rotation alone sends angled_05 to gripvert). pmike: gripang ~ angled, gripvert ~ vert, gripvertshort ~ stop/angled_05.
    /// </summary>
    private static string? NearestGripPose(SkeletonMergePlan plan, string idle, Dictionary<string, string> clips, string staging,
        CodGrip grip, Dictionary<(string Pose, string Mount), (Vector3 P, Quaternion Q)> cache)
    {
        string? best = null;
        var score = float.MaxValue;
        foreach (var name in new[] { "pose_l_gripang", "pose_l_gripvert", "pose_l_gripvertshort" })
        {
            if (Find(clips, name) is not { } pose) continue;
            if (!cache.TryGetValue((pose, grip.Mount), out var foregrip))
            {
                var (world, wrist, bones) = PoseFrame(plan, idle, pose, staging);
                var local = Mul(Inverse(world(bones[grip.Mount])), wrist);
                var offset = ForegripOffset(pose);
                cache[(pose, grip.Mount)] = foregrip = (local.P - offset.P, Quaternion.Normalize(local.Q * Quaternion.Inverse(offset.Q)));
            }
            var turn = 2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(foregrip.Q, grip.Target.Q)), 0, 1));
            var value = Vector3.Distance(foregrip.P, grip.Target.P) * Inches + 3 * turn;
            if (value < score) (best, score) = (pose, value);
        }
        return best;
    }

    /// <param name="Target">tag_ik_loc_le_foregrip relative to the grip's mount tag (CAST units).</param>
    /// <param name="Classes">att_cod_* grips (AttachmentPackClass) sharing this hand target.</param>
    private sealed record CodGrip(string Layer, string Mount, (Vector3 P, Quaternion Q) Target, string[] Classes);

    /// <summary>
    /// CoD viewmodel grips under <paramref name="directory"/> grouped by mount + tag_ik_loc_le_foregrip (CoD's left-hand IK
    /// target on the grip).
    /// </summary>
    private static IEnumerable<CodGrip> CodGrips(string directory) =>
        Directory.GetFiles(directory, "*_LOD0.cast", SearchOption.AllDirectories).Where(IsAttachmentPackCast)
            .Select(cast => (Cast: cast, Bones: Plan([new ModelPartSpec(cast, ModelPartKind.Attachment)]).Skeleton.Bones))
            .Select(item => (item.Cast, Root: item.Bones.FirstOrDefault(bone => bone.Parent is null),
                Hand: item.Bones.FirstOrDefault(bone => string.Equals(bone.Name, "tag_ik_loc_le_foregrip", StringComparison.OrdinalIgnoreCase))))
            // CoD's stop grips keep the idle hand (no pose_l_*), so they get no pose layer and keep the idle hand.
            .Where(item => item.Hand?.Parent == item.Root && AttachmentCategory(item.Root?.Name ?? "") == "grips" && !IsStopGrip(item.Cast))
            .Select(item => (item.Cast, Mount: item.Root!.Name!.ToLowerInvariant(),
                Target: (P: item.Hand!.BaseLocalTranslation, Q: Quaternion.Normalize(item.Hand.BaseLocalRotation))))
            // 0.01 cm / ~0.1 degree: CoD copies the tag between variants of one grip family exactly.
            .GroupBy(item => FormattableString.Invariant($"{item.Mount} {item.Target.P.X:0.00} {item.Target.P.Y:0.00} {item.Target.P.Z:0.00} {item.Target.Q.X:0.000} {item.Target.Q.Y:0.000} {item.Target.Q.Z:0.000}"))
            .Select(group =>
            {
                var classes = group.Select(item => AttachmentPackClass(item.Cast)).Order(StringComparer.Ordinal).ToArray();
                return new CodGrip($"grip_{classes[0]["att_cod_".Length..].Replace("jup_", "").Replace("grip_", "")}_offset", group.First().Mount, group.First().Target, classes);
            })
            .OrderBy(grip => grip.Layer, StringComparer.Ordinal);

    private static bool IsStopGrip(string cast) => Path.GetFileName(cast).Contains("grip_stop", StringComparison.OrdinalIgnoreCase);

    private static bool AnimatesBone(string file, string bone) => CastReader.Load(file).RootNodes.SelectMany(DescendantsAndSelf)
        .OfType<CurveNode>().Any(curve => string.Equals(curve.NodeName, bone, StringComparison.OrdinalIgnoreCase));

    /// <summary>Last "reload checkpoint" frame (mag seated; earlier ones mark mag-out), at 30 fps.</summary>
    /// <summary>
    /// When the shown round count flips to the new magazine: halfway between the first checkpoint (old magazine out) and
    /// the last (new one seated), where the magazine is off the gun. A single checkpoint (tactical) is used as is.
    /// </summary>
    private static int? MagSwapFrame(string file)
    {
        var animation = CastReader.Load(file).RootNodes.SelectMany(DescendantsAndSelf).OfType<AnimationNode>().FirstOrDefault();
        if (animation is null) return null;
        var scale = animation.Framerate > 0 ? Fps / animation.Framerate : 1;
        var frames = animation.NotificationTracks.Where(track => track.Name.Trim() == "reload checkpoint")
            .SelectMany(track => Frames(track.KeyFrameBuffer)).ToArray();
        return frames.Length == 0 ? null : (int)MathF.Round((frames.Min() + frames.Max()) / 2f * scale);
    }

    /// <summary>
    /// Frame (30 fps) where j_mag1 becomes the new magazine: the biggest isolated jump of j_mag1 between the first and last
    /// reload checkpoint (single checkpoint: to the end) that does not land in the far park spot. Measured on pmike: tactical
    /// reload f62 (park -> seat), reload_empty f21 (hand -> hand), fast f19. Null without checkpoints or j_mag1 curves.
    /// </summary>
    private static int? MagCutFrame(AnimationNode animation)
    {
        var checkpoints = animation.NotificationTracks.Where(track => track.Name.Trim() == "reload checkpoint")
            .SelectMany(track => Frames(track.KeyFrameBuffer)).ToArray();
        if (checkpoints.Length == 0 || Mag1Path(animation) is not { } path) return null;
        var last = path.Length - 1;
        float Step(int frame) => frame < 1 || frame > last ? 0 : Vector3.Distance(path[frame], path[frame - 1]);
        // Parked copies sit far below the gun (~61 in on pmike); hand positions stay well inside that.
        var reach = path.Max(point => Vector3.Distance(point, path[0]));
        var from = Math.Max(1, (int)checkpoints.Min());
        var to = checkpoints.Length > 1 ? Math.Min(last, (int)checkpoints.Max()) : last;
        int? best = null;
        var score = 0f;
        for (var frame = from; frame <= to; frame++)
        {
            var jump = Step(frame) - MathF.Max(Step(frame - 1), Step(frame + 1));
            if (jump <= score || Vector3.Distance(path[frame], path[0]) >= 0.8f * reach) continue;
            (best, score) = (frame, jump);
        }
        var scale = animation.Framerate > 0 ? Fps / animation.Framerate : 1;
        return best is { } cut ? (int)MathF.Round(cut * scale) : null;
    }

    /// <summary>
    /// Frame (30 fps) where the new magazine is seated: j_mag1 or j_mag2 last arrives at j_mag1's end-of-reload spot (within
    /// 1 in) after the well was empty. MW Base adds the rounds at MagLength; the last "reload checkpoint" is earlier (pmike
    /// tactical f30, old mag still coming out) and j_mag1 alone is later (the j_mag2 → j_mag1 swap). pmike: tactical f45,
    /// empty f39, fast f30, xmag f54. Null without j_mag1 curves.
    /// </summary>
    private static int? MagSeatFrame(string file)
    {
        var animation = CastReader.Load(file).RootNodes.SelectMany(DescendantsAndSelf).OfType<AnimationNode>().FirstOrDefault();
        if (animation is null || Mag1Path(animation) is not { } path) return null;
        // The new magazine is often j_mag2 (pmike tactical: seated f45, swapped back to j_mag1 at f62; xmag f54 vs f81).
        var copy = Mag1Path(animation, "j_mag2");
        bool Near(Vector3[]? bone, int frame) => bone is { Length: > 0 } && Vector3.Distance(bone[Math.Min(frame, bone.Length - 1)], path[^1]) <= 1f;
        bool Home(int frame) => Near(path, frame) || Near(copy, frame);
        // Away for 2+ frames: reload_empty_xmag has a 1-frame j_mag1 spike at f86 after the mag is in (f45).
        var seat = Enumerable.Range(2, Math.Max(0, path.Length - 2)).LastOrDefault(frame => Home(frame) && !Home(frame - 1) && !Home(frame - 2));
        var scale = animation.Framerate > 0 ? Fps / animation.Framerate : 1;
        return seat > 0 ? (int)MathF.Round(seat * scale) : null;
    }

    /// <summary>A magazine bone's local position per source frame (j_mag1 and j_mag2 share tag_mag_attach), or null when not animated.</summary>
    private static Vector3[]? Mag1Path(AnimationNode animation, string bone = "j_mag1")
    {
        var axes = animation.Children.OfType<CurveNode>()
            .Where(curve => string.Equals(curve.NodeName, bone, StringComparison.OrdinalIgnoreCase)
                && curve.KeyPropertyName is "tx" or "ty" or "tz" && curve.KeyValueBuffer is CastArrayProperty<float> { Values.Count: > 0 })
            .ToDictionary(curve => curve.KeyPropertyName!, curve => (Keys: Frames(curve.KeyFrameBuffer).ToArray(), Values: ((CastArrayProperty<float>)curve.KeyValueBuffer!).Values));
        if (axes.Count == 0) return null;
        static float Sample(float[] keys, IReadOnlyList<float> values, int frame)
        {
            var count = Math.Min(keys.Length, values.Count);
            if (count == 0) return 0;
            if (frame <= keys[0]) return values[0];
            for (var i = 1; i < count; i++)
                if (frame <= keys[i])
                    return keys[i] == keys[i - 1] ? values[i] : values[i - 1] + (values[i] - values[i - 1]) * (frame - keys[i - 1]) / (keys[i] - keys[i - 1]);
            return values[count - 1];
        }
        var last = (int)axes.Values.Max(axis => axis.Keys.Length > 0 ? axis.Keys[^1] : 0);
        return Enumerable.Range(0, last + 1).Select(frame => new Vector3(
            axes.TryGetValue("tx", out var x) ? Sample(x.Keys, x.Values, frame) : 0,
            axes.TryGetValue("ty", out var y) ? Sample(y.Keys, y.Values, frame) : 0,
            axes.TryGetValue("tz", out var z) ? Sample(z.Keys, z.Values, frame) : 0)).ToArray();
    }

    private static int? LastCheckpoint(string file)
    {
        var animation = CastReader.Load(file).RootNodes.SelectMany(DescendantsAndSelf).OfType<AnimationNode>().FirstOrDefault();
        if (animation is null) return null;
        var scale = animation.Framerate > 0 ? Fps / animation.Framerate : 1;
        var frames = animation.NotificationTracks.Where(track => track.Name.Trim() == "reload checkpoint")
            .SelectMany(track => Frames(track.KeyFrameBuffer)).ToArray();
        return frames.Length == 0 ? null : (int)MathF.Round(frames.Max() * scale);
    }

    /// <summary>
    /// One studiomdl project per attachment part (MW Base bonemerges it onto the viewmodel by bone name): the part's own
    /// skeleton, its mesh, a muzzle attachment for barrels and an idle sequence.
    /// </summary>
    private static List<string> WriteAttachmentModels(string output, string staging, IReadOnlyList<(ModelPartSpec Part, string Token)[]> groups,
        string modelDirectory, string common, Dictionary<string, string> clips)
    {
        var qcs = new List<string>();
        foreach (var (part, token) in groups.SelectMany(group => group))
        {
            var plan = Plan([part with { ParentBoneTag = "" }]);
            var merged = Path.Combine(staging, "att_" + token + ".cast");
            MayaCastPackage.SaveModel(merged, plan, AnimationConverter.TranslatorFactory);
            // The idle sequence animates bones to the SMD's skeleton frame, overriding $definebone: moved mounts go in both.
            var skeleton = new Skeleton(plan.Skeleton.Name ?? token, [.. MoveMounts(plan.Skeleton)]);
            skeleton.AssignBoneIndices();
            var mesh = $"meshes/att_{token}.smd";
            SmdModelExporter.Save(Path.Combine(output, mesh), merged, skeleton, Inches, meshFilter: bones => !IsIronSight(bones));
            var sight = $"meshes/att_{token}_sight.smd";
            var hasSight = SmdModelExporter.Save(Path.Combine(output, sight), merged, skeleton, Inches, meshFilter: IsIronSight) > 0;
            if (!hasSight) File.Delete(Path.Combine(output, sight));
            var names = plan.Skeleton.Bones.Select(bone => bone.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var text = new StringBuilder($"// MW Base attachment, bonemerged onto the viewmodel by bone name\n\n$modelname \"{modelDirectory}att_{token}.mdl\"\n\n");
            text.AppendLine($"// Meshes\n\n$bodygroup \"{token}\"\n{{\n\tstudio \"{mesh}\"\n}}\n");
            if (hasSight) text.AppendLine(IronSightBodygroup(sight));
            text.Append(common.Replace("$cdmaterials", "\n// Materials\n\n$cdmaterials", StringComparison.Ordinal));
            // Keep unweighted tags (tag_grip_attach, tag_flash…): grips/muzzles bonemerge onto them. $bonemerge makes Source
            // set them up although nothing in this model uses them; otherwise a grip parented here reads an unset matrix.
            text.AppendLine("\n// Weapon Bones\n").Append(DefineBones(skeleton, null));
            text.AppendLine("\n// Bonemerge targets\n").Append(Bonemerges(names.Order(StringComparer.Ordinal)));
            if (new[] { "tag_flash", "tag_flash_silenced" }.FirstOrDefault(names.Contains) is { } flash)
                text.AppendLine($"\n// Attachments\n\n$attachment \"muzzle\" \"{flash}\" 0 0 0 rotate 0 0 0");
            text.AppendLine($"\n// Sequences\n");
            text.AppendLine(MagazineRounds(part) is not null && BulletPoses(plan, clips, token, output) is { } bullets
                ? bullets : $"$sequence \"idle\" {{\n\t\"{mesh}\"\n\tfps 30\n}}");
            var qc = Path.Combine(output, $"att_{token}.qc");
            File.WriteAllText(qc, text.ToString());
            qcs.Add(qc);
        }
        return qcs;
    }

    /// <summary>
    /// Magazine spring: CoD's bullet_additive[_&lt;capacity&gt;] keys the round stack and j_mag_follower per round fired
    /// (frame i = i fired; at capacity-1 the rounds drop away and the follower rises to the lips). MW Base att_magazine
    /// sets the mag model's "bullets_offset" pose to MaxClip1 - Clip1, clamped to its range, so the idle becomes a blend
    /// with one held pose per round. Leading frames equal to the full pose are cut and the range starts there instead
    /// (studiomdl allows 32 blends; 50-round mags only move over their last 12). Null without the clip.
    /// </summary>
    private static string? BulletPoses(SkeletonMergePlan plan, Dictionary<string, string> clips, string token, string output)
    {
        var clip = (QcAttachments.Capacity(token) is { } capacity
                ? clips.GetValueOrDefault($"bullet_additive_{capacity}")
                    ?? clips.GetValueOrDefault($"bullet_additive_{capacity}rnd")
                    ?? clips.GetValueOrDefault($"bullet_additive_{capacity}rd")
                : null)
            ?? clips.GetValueOrDefault("bullet_additive");
        if (clip is null) return null;
        var name = $"att_{token}_bullets";
        var smd = Path.Combine(output, "anims", name + ".smd");
        Bake(plan, clip, smd);
        var poses = FrameSmds(smd, output, name);
        File.Delete(smd);
        var full = File.ReadAllText(Path.Combine(output, "anims", poses[0]));
        var moves = poses.FindIndex(pose => File.ReadAllText(Path.Combine(output, "anims", pose)) != full);
        // shortcut: a clip still moving over more than 32 rounds keeps only its last 32 poses.
        var start = Math.Max(Math.Max(0, moves - 1), poses.Count - 32);
        foreach (var pose in poses.Take(start)) File.Delete(Path.Combine(output, "anims", pose));
        var last = poses.Count - 1;
        if (start >= last) return null;
        return $"$poseparameter \"bullets_offset\" {start} {last}\n\n$sequence \"idle\" {{\n"
            + string.Concat(poses.Skip(start).Select(pose => $"\t\"anims/{pose}\"\n"))
            + $"\tblendwidth {last - start + 1}\n\tblend \"bullets_offset\" {start} {last}\n\tfps 30\n}}";
    }

    /// <summary>Writes one SMD per part for the viewmodel (with hands) and the worldmodel (weapon only), returning both meshes.qc texts.</summary>
    /// <param name="splitSights">MW Base only: worldmodels get the official hand-rooted skeleton (HandRig).</param>
    private static (string View, string World, SkeletonMergePlan WorldPlan) WriteMeshes(string output, string staging,
        ModelPartSpec hands, ModelPartSpec weapon, string receiver, IReadOnlyList<(ModelPartSpec Part, string Token)[]> groups, bool receiverOnly, bool includeHands,
        bool splitSights)
    {
        var standalone = weapon with { ParentBoneTag = "" };
        // Resolve full descendant subtrees of tag_sight_on / tag_sight_off / tag_rail on the weapon skeleton so
        // child sight bones (tag_scope_offset, j_sight_swivel, j_rear_sights, j_backironsight*, tag_glass_hip/ads,
        // tag_rail, j_rail_rot) are cleanly split per-triangle out of the receiver even when sharing a Cast MeshNode.
        var weaponPlan = Plan([hands, weapon]);
        SetIronSightSubtrees(weaponPlan.Skeleton);
        try
        {
        var sightOnBones = SubtreeBones(weaponPlan.Skeleton, IronSightOnBones);
        var sightOffBones = SubtreeBones(weaponPlan.Skeleton, IronSightOffBones);
        var allSightBones = new HashSet<string>(sightOnBones, StringComparer.OrdinalIgnoreCase);
        allSightBones.UnionWith(sightOffBones);

        int Export(string name, ModelPartSpec part, ModelPartSpec[] context, Func<IReadOnlySet<string>, bool>? filter = null,
            Func<IReadOnlySet<string>, string, bool>? materialFilter = null,
            IReadOnlySet<string>? excludeTris = null, IReadOnlySet<string>? includeTris = null)
        {
            var parts = context.Append(part).ToArray();
            var plan = Plan(parts);
            var merged = Path.Combine(staging, name + ".cast");
            MayaCastPackage.SaveModel(merged, plan, AnimationConverter.TranslatorFactory);
            var skip = context.Sum(item => MeshCount(item.FilePath));
            var smd = Path.Combine(output, "meshes", name + ".smd");
            var isWorld = name.StartsWith("w_", StringComparison.Ordinal);
            var rig = splitSights && isWorld ? HandRig(plan.Skeleton.Bones) : null;
            // Worldmodels never play first-person reload sequences, so exclude the offhand reload magazine (j_mag2 and its rounds),
            // including when j_mag1 and j_mag2 triangles share a single Cast MeshNode.
            var spareMag = isWorld ? SpareMagazineBones(rig ?? plan.Skeleton) : null;
            HashSet<string>? combinedExclude = null;
            if (spareMag is { Count: > 0 } || excludeTris is { Count: > 0 })
            {
                combinedExclude = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (spareMag is not null) combinedExclude.UnionWith(spareMag);
                if (excludeTris is not null) combinedExclude.UnionWith(excludeTris);
            }
            var effectiveFilter = filter;
            if (spareMag is { Count: > 0 })
            {
                var baseFilter = filter;
                effectiveFilter = bones => (baseFilter is null || baseFilter(bones)) && !(bones.Count > 0 && bones.All(spareMag.Contains));
            }
            var written = SmdModelExporter.Save(smd, merged, rig ?? plan.Skeleton, Inches, skip, MeshCount(part.FilePath), effectiveFilter,
                rig?.Bones.Select((bone, index) => (bone.Name!, index)).ToDictionary(StringComparer.OrdinalIgnoreCase) is { } index
                    ? plan.Skeleton.Bones.Select(bone => index[bone.Name!]).ToArray() : null,
                meshMaterialFilter: materialFilter, excludeTriangleBones: combinedExclude, includeTriangleBones: includeTris);
            if (written == 0 && (effectiveFilter is not null || materialFilter is not null || combinedExclude is { Count: > 0 } || includeTris is { Count: > 0 })) File.Delete(smd);
            return written;
        }

        // Iron sights, optic rails, laser rail covers, test charms (tag_cosmetic), and sling straps go to their own bodygroups or are excluded.
        Func<IReadOnlySet<string>, bool> body = bones => !(bones.Count > 0 && bones.All(allSightBones.Contains)) && !IsLaserRail(bones) && !IsCosmeticTestCharm(bones) && !IsSlingStrap(bones);
        Export(receiver, weapon, [hands], body, excludeTris: allSightBones);
        Export("w_" + receiver, standalone, [], body, excludeTris: allSightBones);
        // MW Base: a blank lets a blueprint receiver (att_receiver, WriteBlueprints) hide the stock one.
        var view = new StringBuilder($"$bodygroup \"receiver\"\n{{\n\tstudio \"meshes/{receiver}.smd\"\n{(splitSights ? "\tblank\n" : "")}}}\n");
        var world = new StringBuilder($"$bodygroup \"receiver\"\n{{\n\tstudio \"meshes/w_{receiver}.smd\"\n}}\n");
        if (includeHands)
        {
            // Preview only: games draw c_hands bonemerged on ValveBiped, so ship with this off (or set the bodygroup to blank).
            // Taken from the same hands+weapon merge as the receiver: a hands-only plan places the arms in another frame.
            var plan = Plan([hands, weapon]);
            var merged = Path.Combine(staging, "hands.cast");
            MayaCastPackage.SaveModel(merged, plan, AnimationConverter.TranslatorFactory);
            SmdModelExporter.Save(Path.Combine(output, "meshes", "hands.smd"), merged, plan.Skeleton, Inches, 0, MeshCount(hands.FilePath));
            view.Append("$bodygroup \"hands\"\n{\n\tstudio \"meshes/hands.smd\"\n\tblank\n}\n");
        }
        foreach (var group in receiverOnly ? [] : groups)
        {
            var header = $"$bodygroup \"{GroupName(group)}\"\n{{\n";
            view.Append(header);
            world.Append(header);
            foreach (var (part, token) in group)
            {
                Export(token, part, [hands, weapon]);
                Export("w_" + token, part, [standalone]);
                view.AppendLine($"\tstudio \"meshes/{token}.smd\"");
                world.AppendLine($"\tstudio \"meshes/w_{token}.smd\"");
            }
            view.AppendLine("\tblank\n}");
            world.AppendLine("\tblank\n}");
        }
        // After the part groups: ARC9 elements address bodygroups by index (receiver 0, parts 1..).
        // IW7 guns bundle PEQ laser/cords (*accessories* material) onto tag_sight_on/off; split ONLY the PEQ laser into rail_laser,
        // while keeping ALL non-accessory iron-sight housings, posts, tritium vials, and top rail panels together inside tag_sight
        // so iron sights are never torn apart into a bogus "Rail Cover" bodygroup.
        var hasBundled = allSightBones.Count > 0 && HasBundledSightAccessories(weapon.FilePath, allSightBones);
        static bool IsAccessoryMat(string mat) =>
            mat.Contains("accessories", StringComparison.OrdinalIgnoreCase);

        if (hasBundled)
        {
            var hasOn = sightOnBones.Count > 0 && Export(receiver + "_sight", weapon, [hands], null, (_, m) => !IsAccessoryMat(m), includeTris: sightOnBones) > 0;
            var hasOff = sightOffBones.Count > 0 && Export(receiver + "_sight_off", weapon, [hands], null, (_, m) => !IsAccessoryMat(m), includeTris: sightOffBones) > 0;
            if (hasOn || hasOff)
            {
                var hasWorldOn = hasOn && Export("w_" + receiver + "_sight", standalone, [], null, (_, m) => !IsAccessoryMat(m), includeTris: sightOnBones) > 0;
                var hasWorldOff = hasOff && Export("w_" + receiver + "_sight_off", standalone, [], null, (_, m) => !IsAccessoryMat(m), includeTris: sightOffBones) > 0;
                view.AppendLine(IronSightBodygroup(hasOn ? $"meshes/{receiver}_sight.smd" : null, hasOff ? $"meshes/{receiver}_sight_off.smd" : null));
                world.AppendLine(IronSightBodygroup(hasWorldOn ? $"meshes/w_{receiver}_sight.smd" : null, hasWorldOff ? $"meshes/w_{receiver}_sight_off.smd" : null));
            }
            var hasTop = sightOnBones.Count > 0 && Export(receiver + "_laser_top", weapon, [hands], null, (_, m) => IsAccessoryMat(m), includeTris: sightOnBones) > 0;
            var hasSide = sightOffBones.Count > 0 && Export(receiver + "_laser_side", weapon, [hands], null, (_, m) => IsAccessoryMat(m), includeTris: sightOffBones) > 0;
            if (hasTop || hasSide)
            {
                if (hasTop) Export("w_" + receiver + "_laser_top", standalone, [], null, (_, m) => IsAccessoryMat(m), includeTris: sightOnBones);
                if (hasSide) Export("w_" + receiver + "_laser_side", standalone, [], null, (_, m) => IsAccessoryMat(m), includeTris: sightOffBones);
                view.AppendLine(RailLaserBodygroup(hasTop ? $"meshes/{receiver}_laser_top.smd" : null, hasSide ? $"meshes/{receiver}_laser_side.smd" : null));
                world.AppendLine(RailLaserBodygroup(hasTop ? $"meshes/w_{receiver}_laser_top.smd" : null, hasSide ? $"meshes/w_{receiver}_laser_side.smd" : null));
            }
        }
        else
        {
            var hasOn = sightOnBones.Count > 0 && Export(receiver + "_sight", weapon, [hands], includeTris: sightOnBones) > 0;
            var hasOff = sightOffBones.Count > 0 && Export(receiver + "_sight_off", weapon, [hands], includeTris: sightOffBones) > 0;
            if (hasOn || hasOff)
            {
                var hasWorldOn = hasOn && Export("w_" + receiver + "_sight", standalone, [], includeTris: sightOnBones) > 0;
                var hasWorldOff = hasOff && Export("w_" + receiver + "_sight_off", standalone, [], includeTris: sightOffBones) > 0;
                view.AppendLine(IronSightBodygroup(hasOn ? $"meshes/{receiver}_sight.smd" : null, hasOff ? $"meshes/{receiver}_sight_off.smd" : null));
                world.AppendLine(IronSightBodygroup(hasWorldOn ? $"meshes/w_{receiver}_sight.smd" : null, hasWorldOff ? $"meshes/w_{receiver}_sight_off.smd" : null));
            }
        }
        if (Export(receiver + "_laser", weapon, [hands], IsLaserRail) > 0)
        {
            Export("w_" + receiver + "_laser", standalone, [], IsLaserRail);
            view.AppendLine(LaserRailBodygroup($"meshes/{receiver}_laser.smd"));
            world.AppendLine(LaserRailBodygroup($"meshes/w_{receiver}_laser.smd"));
        }
        if (Export(receiver + "_strap", weapon, [hands], IsSlingStrap) > 0)
        {
            Export("w_" + receiver + "_strap", standalone, [], IsSlingStrap);
            view.AppendLine(SlingStrapBodygroup($"meshes/{receiver}_strap.smd"));
            world.AppendLine(SlingStrapBodygroup($"meshes/w_{receiver}_strap.smd"));
        }
        var worldPlan = Plan(new[] { standalone }.Concat(groups.Select(group => group[0].Part)));
        return (view.ToString(), world.ToString(), worldPlan);
        }
        finally
        {
            sightOnSubtree = null;
            sightOffSubtree = null;
        }
    }

    /// <summary>CAST bind pose as $definebone (inches, QAngle pitch=eulerY yaw=eulerZ roll=eulerX); an optional parent receives the root.</summary>
    private static string DefineBones(Skeleton skeleton, string? rootParent) => DefineBones(skeleton.Bones, rootParent);

    /// <summary>
    /// Official MW Base worldmodel skeleton (w_mcharlie): ValveBiped.Bip01_R_Hand is the root and its idle holds tag_sling
    /// at <see cref="SlingInHand"/>; SWEP.WorldModelOffsets (ManipulateBone on tag_sling) is tuned on top of that pose.
    /// CoD roots the gun on j_gun with tag_sling 10 in away, which turned and threw the worldmodel off the hand. The hand
    /// bone is placed so tag_sling lands on the official pose: every other bone keeps its model-space transform, so the
    /// vertices need no change and the official offsets fit. Null when there is no tag_sling.
    /// </summary>
    private static Skeleton? HandRig(IEnumerable<SkeletonBone> source, string handBone = HandBone)
    {
        var bones = source.ToArray();
        if (bones.FirstOrDefault(bone => string.Equals(bone.Name, "tag_sling", StringComparison.OrdinalIgnoreCase)) is not { } sling) return null;
        static (Vector3 P, Quaternion Q) World(SkeletonBone bone) => bone.Parent is null
            ? (bone.BaseLocalTranslation, bone.BaseLocalRotation)
            : Mul(World(bone.Parent), (bone.BaseLocalTranslation, bone.BaseLocalRotation));
        var anchor = Mul(World(sling), Inverse(SlingInHand));
        var hand = new SkeletonBone(handBone) { BaseLocalTranslation = anchor.P, BaseLocalRotation = anchor.Q };
        // tag_sling must be the hand's direct child: WorldModelOffsets manipulates it in its parent's frame.
        var slingCopy = new SkeletonBone(sling.Name!) { Parent = hand, BaseLocalTranslation = SlingInHand.P, BaseLocalRotation = SlingInHand.Q };
        var copies = new Dictionary<SkeletonBone, SkeletonBone> { [sling] = slingCopy };
        foreach (var bone in bones)
        {
            if (bone == sling) continue;
            var copy = new SkeletonBone(bone.Name!) { BaseLocalTranslation = bone.BaseLocalTranslation, BaseLocalRotation = bone.BaseLocalRotation };
            if (bone.Parent is { } parent && copies.TryGetValue(parent, out var parentCopy)) copy.Parent = parentCopy;
            else
            {
                // Former roots (j_gun, CoD's parent of tag_sling) and bones whose parent was filtered out hang off
                // tag_sling at their model-space pose, like every w_mcharlie bone.
                var local = Mul(Inverse(World(sling)), World(bone));
                copy.Parent = slingCopy;
                copy.BaseLocalTranslation = local.P;
                copy.BaseLocalRotation = Quaternion.Normalize(local.Q);
            }
            copies[bone] = copy;
        }
        var skeleton = new Skeleton(handBone, [hand, slingCopy, .. copies.Values.Where(copy => copy != slingCopy)]);
        skeleton.AssignBoneIndices();
        return skeleton;
    }

    // w_mcharlie idle, measured in Gmod: tag_sling in hand space at (-0.541, 4.594, -0.418) in, QAngle (-90, -90, 0).
    // Source angles: Rz(yaw) * Ry(pitch) * Rx(roll); bone translations are cm (Inches converts on write).
    private static readonly (Vector3 P, Quaternion Q) SlingInHand = (new Vector3(-0.541016f, 4.59375f, -0.418457f) / Inches,
        Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2));

    private static string DefineBones(IEnumerable<SkeletonBone> bones, string? rootParent, Vector3 rootOffset = default) =>
        "// CAST bind pose in inches; rotation is QAngle pitch yaw roll\n" + DefineBoneLines(bones, rootParent, rootOffset);

    /// <summary>studiomdl's MAXSTUDIOBONES: compiling more fails with "Too many bones used in model".</summary>
    private const int MaxStudioBones = 256;

    // Receiver tags MW Base's shared sights are rooted on (att_vm_holo_west01 -> tag_holo...): they carry no weight, so
    // without $bonemerge Source never sets them up and a bonemerged sight reads an unset matrix.
    private static readonly string[] SightMounts = ["tag_reflex", "tag_holo", "tag_hybrid", "tag_acog_2", "tag_thermal", "tag_scope"];

    // CoD iron sights: meshes weighted to upright sight tags (submodel 0) or folded backup sight / optic rail tags (submodel 1).
    private static readonly HashSet<string> IronSightOnBones = new(["tag_sight_on", "tag_sight_on2", "j_cord_01", "tag_ammo_display"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> IronSightOffBones = new(["tag_sight_off", "tag_sight_off2", "j_cord_01_off", "tag_rail", "j_rail_rot"], StringComparer.OrdinalIgnoreCase);

    private static HashSet<string> SubtreeBones(Skeleton skeleton, IReadOnlySet<string> roots)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var bone in skeleton.Bones)
        {
            if (bone.Name is { } selfName && selfName.Contains("_strap_", StringComparison.OrdinalIgnoreCase))
                continue;
            for (var cur = bone; cur is not null; cur = cur.Parent)
            {
                if (cur.Name is { } n && roots.Contains(n))
                {
                    if (bone.Name is { } bn) set.Add(bn);
                    break;
                }
            }
        }
        return set;
    }

    // Bones parented under tag_sight_on/off in the weapon being written (tag_scope_offset on the KBAR-32, j_sight_swivel on the
    // Titan scope, tag_glass_hip/ads of built-in holo glass, the RPR Evo flip screen...). CoD hides the whole subtree when an
    // optic is fitted; matching only the tag names left those meshes in the receiver, visible through every optic.
    [ThreadStatic] private static HashSet<string>? sightOnSubtree;
    [ThreadStatic] private static HashSet<string>? sightOffSubtree;

    private static void SetIronSightSubtrees(Skeleton skeleton)
    {
        HashSet<string> Under(HashSet<string> roots)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var bone in skeleton.Bones)
            {
                if (bone.Name is { } selfName && selfName.Contains("_strap_", StringComparison.OrdinalIgnoreCase))
                    continue;
                for (var cur = bone; cur is not null; cur = cur.Parent)
                    if (cur.Name is { } n && roots.Contains(n)) { set.Add(bone.Name!); break; }
            }
            return set;
        }
        sightOnSubtree = Under(new(["tag_sight_on", "tag_sight_on2"], StringComparer.OrdinalIgnoreCase));
        sightOffSubtree = Under(new(["tag_sight_off", "tag_sight_off2"], StringComparer.OrdinalIgnoreCase));
    }

    private static bool OnBone(string bone) => IronSightOnBones.Contains(bone) || sightOnSubtree?.Contains(bone) == true;
    private static bool OffBone(string bone) => IronSightOffBones.Contains(bone) || sightOffSubtree?.Contains(bone) == true;

    private static bool IsIronSightOn(IReadOnlySet<string> weightedBones) =>
        weightedBones.Count > 0 && weightedBones.All(OnBone);

    private static bool IsIronSightOff(IReadOnlySet<string> weightedBones) =>
        weightedBones.Count > 0 && weightedBones.All(OffBone);

    private static bool IsIronSight(IReadOnlySet<string> weightedBones) =>
        weightedBones.Count > 0 && weightedBones.All(bone => OnBone(bone) || OffBone(bone));

    // CoD laser rail cover: a receiver mesh weighted only to tag_laser_show, drawn when CoD fits a laser.
    private static bool IsLaserRail(IReadOnlySet<string> weightedBones) =>
        weightedBones.Count > 0 && weightedBones.All(bone => bone.Equals("tag_laser_show", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Hidden by default; MW Base laser subclasses show it with Bodygroups ["laser"] = 1, like the official akilo47
    /// "laser" group (its attachments use AttachmentBodygroups because the rail lives on the barrel model there).
    /// </summary>
    private static string LaserRailBodygroup(string mesh) => $"$bodygroup \"laser\"\n{{\n\tblank\n\tstudio \"{mesh}\"\n}}\n";

    // IW7 dev test charm suction cup weighted solely to tag_cosmetic.
    private static bool IsCosmeticTestCharm(IReadOnlySet<string> weightedBones) =>
        weightedBones.Count > 0 && weightedBones.All(bone => bone.Equals("tag_cosmetic", StringComparison.OrdinalIgnoreCase));

    // Hanging sling strap weighted to *_strap_* (plus sling loop / gun root joints).
    private static bool IsSlingStrap(IReadOnlySet<string> weightedBones) =>
        weightedBones.Any(bone => bone.Contains("_strap_", StringComparison.OrdinalIgnoreCase))
        && weightedBones.All(bone => bone.Contains("_strap_", StringComparison.OrdinalIgnoreCase)
            || bone.StartsWith("j_slingloop", StringComparison.OrdinalIgnoreCase)
            || bone.Equals("j_gun", StringComparison.OrdinalIgnoreCase));

    private static string SlingStrapBodygroup(string mesh) => $"$bodygroup \"strap\"\n{{\n\tblank\n\tstudio \"{mesh}\"\n}}\n";

    private static string HandguardBodygroup(string mesh) => $"$bodygroup \"handguard\"\n{{\n\tstudio \"{mesh}\"\n\tblank\n}}\n";

    private static string RailLaserBodygroup(string? topMesh, string? sideMesh)
    {
        var sb = new StringBuilder("$bodygroup \"rail_laser\"\n{\n\tblank\n");
        if (topMesh is not null) sb.AppendLine($"\tstudio \"{topMesh}\"");
        if (sideMesh is not null) sb.AppendLine($"\tstudio \"{sideMesh}\"");
        sb.Append("}\n");
        return sb.ToString();
    }

    private static bool HasBundledSightAccessories(string castPath, IReadOnlySet<string>? sightBones = null)
    {
        var model = CastReader.Load(castPath).RootNodes.SelectMany(DescendantsAndSelf).OfType<ModelNode>().SingleOrDefault();
        if (model is null) return false;
        var bones = (model.Skeleton?.Bones ?? []).Select(b => b.Name ?? "").ToArray();
        bool hasNonAccOn = false, hasAccOn = false, hasAccOff = false;
        foreach (var mesh in model.Meshes)
        {
            var mat = mesh.Material?.Name ?? "";
            var isAcc = mat.Contains("accessories", StringComparison.OrdinalIgnoreCase);
            var indices = mesh.VertexWeightBoneBuffer switch
            {
                CastArrayProperty<byte> v => v.Values.Select(x => (int)x).ToArray(),
                CastArrayProperty<ushort> v => v.Values.Select(x => (int)x).ToArray(),
                CastArrayProperty<uint> v => v.Values.Select(x => checked((int)x)).ToArray(),
                _ => [],
            };
            var weights = mesh.VertexWeightValueBuffer?.Values;
            var weighted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < indices.Length; i++)
                if ((weights is null || (i < weights.Count && weights[i] > 0)) && (uint)indices[i] < (uint)bones.Length)
                    weighted.Add(bones[indices[i]]);
            if (weighted.Count == 0 || (sightBones is not null && !weighted.Any(sightBones.Contains))) continue;
            if (IsIronSightOn(weighted))
            {
                if (isAcc) hasAccOn = true;
                else hasNonAccOn = true;
            }
            else if (IsIronSightOff(weighted) && isAcc)
            {
                hasAccOff = true;
            }
        }
        // Only split into rail_laser when a distinct PEQ laser shifts between top (sight_on) and side (sight_off) alongside a separate iron-sight mesh (e.g. NV4).
        // Weapons like Titan (lmg03, no sight_off accessory) or Karma-45 (crb, iron sight itself uses *_accessories_camo) keep their full iron sight intact.
        return hasNonAccOn && hasAccOn && hasAccOff;
    }

    private static Vector3 SkeletonBoneInRoot(Skeleton skeleton, string boneName)
    {
        var target = skeleton.Bones.FirstOrDefault(bone => string.Equals(bone.Name, boneName, StringComparison.OrdinalIgnoreCase));
        if (target is null) return Vector3.Zero;
        var world = new Dictionary<SkeletonBone, (Vector3 P, Quaternion Q)>();
        (Vector3 P, Quaternion Q) Pose(SkeletonBone bone)
        {
            if (world.TryGetValue(bone, out var hit)) return hit;
            var local = (bone.BaseLocalTranslation, bone.BaseLocalRotation);
            return world[bone] = bone.Parent is { } parent ? Mul(Pose(parent), local) : local;
        }
        return Pose(target).P * Inches;
    }

    private static HashSet<string> SpareMagazineBones(Skeleton skeleton)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var bone in skeleton.Bones)
        {
            for (var cur = bone; cur is not null; cur = cur.Parent)
            {
                if (string.Equals(cur.Name, "j_mag2", StringComparison.OrdinalIgnoreCase))
                {
                    set.Add(bone.Name!);
                    break;
                }
            }
        }
        return set;
    }

    private static string JiggleStrapBones(IReadOnlyList<SkeletonBone> bones)
    {
        // Only jiggle chained _strap_ child links (parent is also a _strap_ bone): unchained sibling spline control points
        // (such as IW7's j_kbm4_strap_05..09 under tag_zerog_off) have a 43-inch vertical bind-pose strip that $jigglebone
        // would restore over CoD's curved idle animation.
        var sb = new StringBuilder();
        var chained = bones
            .Where(b => b.Name is { } n && n.Contains("_strap_", StringComparison.OrdinalIgnoreCase)
                && b.Parent?.Name is { } pn && pn.Contains("_strap_", StringComparison.OrdinalIgnoreCase))
            .Select(b => b.Name!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal);
        foreach (var bone in chained)
        {
            sb.AppendLine($"$jigglebone \"{bone}\"")
              .AppendLine("{")
              .AppendLine("\tis_flexible")
              .AppendLine("\t{")
              .AppendLine("\t\tlength 6")
              .AppendLine("\t\ttip_mass 0")
              .AppendLine("\t\tpitch_stiffness 120")
              .AppendLine("\t\tpitch_damping 8")
              .AppendLine("\t\tyaw_stiffness 120")
              .AppendLine("\t\tyaw_damping 8")
              .AppendLine("\t\tangle_constraint 25")
              .AppendLine("\t}")
              .AppendLine("}");
        }
        return sb.ToString();
    }

    private static int? BodygroupIndex(string meshesQc, string groupName)
    {
        var index = 0;
        foreach (var line in meshesQc.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("$bodygroup \"", StringComparison.Ordinal)) continue;
            var end = trimmed.IndexOf('"', "$bodygroup \"".Length);
            if (end > 0)
            {
                var name = trimmed["$bodygroup \"".Length..end];
                if (string.Equals(name, groupName, StringComparison.OrdinalIgnoreCase))
                    return index;
            }
            index++;
        }
        return null;
    }

    /// <summary>
    /// Copy of the skeleton with a side-mounted tag_laser_attach rolled so its +Z points away from the gun. MW Base's box
    /// lasers (laser01-03) clamp on their -Z face; with CoD's identity side tag they lay flat and sank into the handguard.
    /// Grip tags stay where CoD put them: every shared grip of a slot hangs off the same tag, so per-grip fit-up is the
    /// attachment's own ATTACHMENT.VElement in the generated Lua, not a tag move.
    /// </summary>
    /// <summary>Every bone of an attachment as its att_*.mdl compiles it (MoveMounts applied), in root-bone space, inches.</summary>
    private static Dictionary<string, (Vector3 P, Quaternion Q)> BarrelTags(Skeleton skeleton)
    {
        var tags = new Dictionary<string, (Vector3 P, Quaternion Q)>(StringComparer.OrdinalIgnoreCase);
        var world = new Dictionary<SkeletonBone, (Vector3 P, Quaternion Q)>();
        foreach (var bone in MoveMounts(skeleton))
        {
            (Vector3 P, Quaternion Q) local = (bone.BaseLocalTranslation, bone.BaseLocalRotation);
            // The root is the barrel's tag_barrel_attach, which the VElement follows: it is the origin.
            var pose = world[bone] = bone.Parent is { } parent && world.TryGetValue(parent, out var up) ? Mul(up, local) : (Vector3.Zero, Quaternion.Identity);
            tags[bone.Name!] = (pose.P * Inches, pose.Q);
        }
        return tags;
    }

    private static IReadOnlyList<SkeletonBone> MoveMounts(Skeleton skeleton)
    {
        static bool IsBarrelChild(SkeletonBone bone) => string.Equals(bone.Parent?.Name, "tag_barrel_attach", StringComparison.OrdinalIgnoreCase);
        Quaternion? SideRoll(SkeletonBone bone)
        {
            if (!string.Equals(bone.Name, "tag_laser_attach", StringComparison.OrdinalIgnoreCase) || !IsBarrelChild(bone)) return null;
            var position = bone.BaseLocalTranslation;
            if (MathF.Abs(position.Y) * Inches < 0.3f || MathF.Abs(position.Y) <= MathF.Abs(position.Z)) return null;
            var outward = new Vector3(0, MathF.Sign(position.Y), 0);
            if (Vector3.Dot(Vector3.Transform(Vector3.UnitZ, bone.BaseLocalRotation), outward) > 0.7f) return null;
            // Roll about the tag's own X: +90 deg turns +Z to -Y (right side), -90 deg to +Y (left side).
            return bone.BaseLocalRotation * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.Sign(position.Y) * MathF.PI / 2);
        }
        if (skeleton.Bones.All(bone => SideRoll(bone) is null)) return skeleton.Bones;
        var copies = new Dictionary<SkeletonBone, SkeletonBone>();
        foreach (var bone in skeleton.Bones)
        {
            var copy = new SkeletonBone(bone.Name!) { BaseLocalTranslation = bone.BaseLocalTranslation, BaseLocalRotation = bone.BaseLocalRotation };
            if (bone.Parent is { } parent && copies.TryGetValue(parent, out var parentCopy)) copy.Parent = parentCopy;
            if (SideRoll(bone) is { } rolled) copy.BaseLocalRotation = rolled;
            copies[bone] = copy;
        }
        return [.. copies.Values];
    }

    /// <summary>
    /// akilo47/anovember94 meshes.qc: MW Base sights set Bodygroups / AttachmentBodygroups ["tag_sight"] = 1 (2 for hybrids)
    /// on the viewmodel and every attachment model, so both indices are blank and the iron sight disappears under an optic.
    /// </summary>
    private static string IronSightBodygroup(string? onMesh, string? offMesh = null) =>
        $"$bodygroup \"tag_sight\"\n{{\n\t{(onMesh is not null ? $"studio \"{onMesh}\"" : "blank")}\n\t{(offMesh is not null ? $"studio \"{offMesh}\"" : "blank")}\n\tblank\n}}\n";

    /// <summary>
    /// MW Base layout: an attachment's own sockets (bar_hvylong tag_flash, tag_silencer, tag_tip...) must not exist on the
    /// viewmodel. EF_BONEMERGE snaps every same-named child bone onto the parent, so a longer barrel's muzzle, tip and
    /// grip/laser tags would sit at the default barrel's positions. Official akilo47 avoids the clash by naming the barrel's
    /// muzzle tag_flash_attachment; dropping the viewmodel copies does the same for CoD-named parts.
    /// shortcut: treats a part's tag_* below its root as static sockets (CoD names animated joints j_*); no HRM-9 clip
    /// animates one. Check the clips' curves if a weapon animates an attachment tag.
    /// </summary>
    private static HashSet<string> AttachmentSockets(Skeleton view, IEnumerable<ModelPartSpec> parts, IEnumerable<ModelPartSpec> owners)
    {
        var owned = Plan(owners).Skeleton.Bones.Select(bone => bone.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = parts.SelectMany(part => Plan([part with { ParentBoneTag = "" }]).Skeleton.Bones.Skip(1))
            .Where(bone => IsSocket(bone) && !owned.Contains(bone.Name!)).Select(bone => bone.Name!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Only whole subtrees: a kept bone must not lose its parent.
        bool Droppable(SkeletonBone bone) => candidates.Contains(bone.Name!) && view.Bones.Where(child => child.Parent == bone).All(Droppable);
        return view.Bones.Where(Droppable).Select(bone => bone.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    // Rounds and follower (children of j_mag1/j_mag2) belong to the mag model too: its bullets_offset pose moves them,
    // and a viewmodel copy would bonemerge its rest pose over that, leaving the follower at the bottom of an empty mag.
    // Animated speedloader parts (j_bullet_loader, j_bullet_top) stay on the viewmodel so their reload curves play.
    private static bool IsSocket(SkeletonBone bone) => bone.Name!.StartsWith("tag_", StringComparison.OrdinalIgnoreCase)
        || bone.Parent?.Name is { } parent
            && (string.Equals(parent, "j_mag1", StringComparison.OrdinalIgnoreCase) || string.Equals(parent, "j_mag2", StringComparison.OrdinalIgnoreCase))
            && (bone.Name.StartsWith("j_ammo_", StringComparison.OrdinalIgnoreCase)
                || bone.Name.Contains("follower", StringComparison.OrdinalIgnoreCase)
                || bone.Name.Contains("spring", StringComparison.OrdinalIgnoreCase)
                || bone.Name.Contains("loose_round", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// MW rig legs: j_hip_le/_ri and everything under them (knees, ankles, tag_stowed_thigh) plus the foot IK tags.
    /// Without $definebone studiomdl drops them, as nothing in a viewmodel weights, attaches or bonemerges to them.
    /// </summary>
    private static bool IsLegBone(SkeletonBone bone)
    {
        if (bone.Name?.StartsWith("tag_ik_foot_loc", StringComparison.OrdinalIgnoreCase) == true) return true;
        for (var current = bone; current is not null; current = current.Parent)
            if (current.Name is { } name && (name.Equals("j_hip_le", StringComparison.OrdinalIgnoreCase) || name.Equals("j_hip_ri", StringComparison.OrdinalIgnoreCase)))
                return true;
        return false;
    }

    /// <summary>$definebone lines only, for a subset of a skeleton (bones keep their parents' names).</summary>
    private static string DefineBoneLines(IEnumerable<SkeletonBone> bones, string? rootParent, Vector3 rootOffset = default)
    {
        var text = new StringBuilder();
        if (rootParent is not null)
            text.AppendLine($"$definebone \"{rootParent}\" \"\" 0 0 0 0 0 0 0 0 0 0 0 0");
        foreach (var bone in bones)
        {
            var p = bone.BaseLocalTranslation * Inches + (bone.Parent is null && rootParent is null ? rootOffset : Vector3.Zero);
            var e = SmdAnimationExporter.ToEulerXyz(bone.BaseLocalRotation) * (180 / MathF.PI);
            var parent = bone.Parent?.Name ?? rootParent ?? "";
            text.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"$definebone \"{bone.Name}\" \"{parent}\" {Number(p.X)} {Number(p.Y)} {Number(p.Z)} {Number(e.Y)} {Number(e.Z)} {Number(e.X)} 0 0 0 0 0 0"));
        }
        return text.ToString();
    }

    /// <summary>
    /// j_ammo_* per magazine bone (j_mag1, j_mag2), zipped by slot so each entry hides one round in both copies: CoD
    /// animates either copy as "the" magazine (inspect shows j_mag2, reload_empty pulls j_mag1), so both follow the clip.
    /// </summary>
    private static IReadOnlyList<string[]> BulletBones(Skeleton skeleton)
    {
        var mags = skeleton.Bones
            .Where(bone => bone.Name!.StartsWith("j_ammo_", StringComparison.OrdinalIgnoreCase) && bone.Parent?.Name?.StartsWith("j_mag", StringComparison.OrdinalIgnoreCase) == true)
            .GroupBy(bone => bone.Parent!.Name!, StringComparer.OrdinalIgnoreCase).OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => group.Select(bone => bone.Name!).Order(StringComparer.Ordinal).ToArray()).ToArray();
        return mags.Length == 0 ? [] : Enumerable.Range(0, mags.Min(names => names.Length)).Select(index => mags.Select(names => names[index]).ToArray()).ToArray();
    }

    /// <summary>
    /// MW Base att_magazine round lists of one magazine part, top round first: BulletList = j_mag1 (the gun's magazine,
    /// frozen at the old count until ResetBullets), ReserveBulletList = j_mag2 (the offhand new one). Null without rounds.
    /// </summary>
    private static (string[] Current, string[] Reserve)? MagazineRounds(ModelPartSpec part)
    {
        string[] Rounds(string mag) => Plan([part with { ParentBoneTag = "" }]).Skeleton.Bones
            .Where(bone => bone.Name!.StartsWith("j_ammo_", StringComparison.OrdinalIgnoreCase) && string.Equals(bone.Parent?.Name, mag, StringComparison.OrdinalIgnoreCase))
            .Select(bone => bone.Name!).Order(StringComparer.Ordinal).ToArray();
        var current = Rounds("j_mag1");
        return current.Length == 0 ? null : (current, Rounds("j_mag2"));
    }

    /// <summary>c_hands helper bones: the embedded $definebone template and a $bonemerge line for each of them.</summary>
    private static (string Definitions, string Bonemerge) ValveBipedBones()
    {
        using var stream = typeof(QcProjectGenerator).Assembly.GetManifestResourceStream("ValveBipedBones.qci")
            ?? throw new InvalidOperationException("ValveBipedBones.qci resource is missing.");
        var template = new StreamReader(stream).ReadToEnd();
        return (template, Bonemerges(DefineBoneName().Matches(template).Select(match => match.Groups[1].Value)));
    }

    private static string Bonemerges(IEnumerable<string> names) => string.Concat(names.Select(name => $"$bonemerge \"{name}\"\n"));

    /// <summary>The first four slots always exist so ARC9 QCA indices stay 1..4; missing bones fall back to the root.</summary>
    private static string Attachments(Skeleton skeleton) => Attachments(skeleton.Bones);

    private static string Attachments(IReadOnlyList<SkeletonBone> bones)
    {
        var names = bones.Select(bone => bone.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var root = bones[0].Name;
        var text = new StringBuilder();
        for (var index = 0; index < AttachmentSlots.Length; index++)
        {
            var (name, candidates) = AttachmentSlots[index];
            var bone = candidates.FirstOrDefault(names.Contains) ?? (index < 4 ? root : null);
            if (bone is not null) text.AppendLine($"$attachment \"{name}\" \"{bone}\" 0 0 0 rotate 0 0 0");
        }
        return text.ToString();
    }

    private static (string Directory, string Name) ModelPath(string requested, string weaponStem, IReadOnlyList<(ModelPartSpec Part, string Token)[]> groups)
    {
        requested = requested.Trim().Replace('\\', '/');
        if (requested.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)) requested = requested[..^4];
        if (requested.Length > 0)
        {
            var slash = requested.LastIndexOf('/');
            var name = ViewWorldPrefix().Replace(requested[(slash + 1)..], "");
            return (slash < 0 ? "" : requested[..(slash + 1)], name);
        }
        // Shared prefix of receiver and attachments: vm_jup_jp03_sm_pmike_rec_000 + _bar_000 -> jup_jp03_sm_pmike.
        var family = groups.Count == 0 ? weaponStem : PartStem(groups[0][0].Part.FilePath);
        var shared = weaponStem[..weaponStem.Zip(family).TakeWhile(pair => pair.First == pair.Second).Count()];
        var automatic = Regex.Replace(shared.Length > 0 && groups.Count > 0 ? shared[..(shared.LastIndexOf('_') + 1)] : weaponStem, "^vm_|_+$", "");
        return ("weapons/", automatic);
    }

    /// <summary>Indexes CAST clips by the suffix that follows the folder's shared file-name prefix.</summary>
    private static Dictionary<string, string> Clips(string directory)
    {
        var files = Directory.GetFiles(directory, "*.cast");
        var stems = files.Select(file => Path.GetFileNameWithoutExtension(file)).ToArray();
        var prefix = stems.Length < 2 ? "" : stems.Aggregate((a, b) => a[..a.Zip(b).TakeWhile(pair => pair.First == pair.Second).Count()]);
        prefix = prefix[..(prefix.LastIndexOf('_') + 1)];
        return files.ToDictionary(file => Path.GetFileNameWithoutExtension(file)[prefix.Length..], file => file, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Exact clip key, else the shortest key ending in _source (mixed-prefix shared folders; ubgl_jog_loop loses to jog_loop).</summary>
    private static string? Find(Dictionary<string, string> clips, string source) => clips.GetValueOrDefault(source)
        ?? clips.Where(clip => clip.Key.EndsWith("_" + source, StringComparison.OrdinalIgnoreCase))
            .OrderBy(clip => clip.Key.Length).Select(clip => clip.Value).FirstOrDefault();

    private static string PartStem(string path) => LodSuffix().Replace(Path.GetFileNameWithoutExtension(path), "");

    private static string RootBone(string path) => CastReader.Load(path).RootNodes.SelectMany(DescendantsAndSelf).OfType<ModelNode>()
        .SelectMany(model => model.Skeleton?.Bones ?? []).FirstOrDefault(bone => bone.ParentIndex < 0)?.Name ?? "";

    private static int MeshCount(string path) => CastReader.Load(path).RootNodes.SelectMany(DescendantsAndSelf).OfType<ModelNode>()
        .Sum(model => model.Meshes.Length);

    private static string Number(float value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    [GeneratedRegex("_LOD\\d+$", RegexOptions.IgnoreCase)] private static partial Regex LodSuffix();
    [GeneratedRegex("_\\d+$")] private static partial Regex VariantSuffix();
    [GeneratedRegex("^[vwc]_")] private static partial Regex ViewWorldPrefix();
    private static readonly (string Key, string SourceKey, string Sequence, string[] Suffixes)[] AkimboSlotMap =
    [
        ("Idle", "Idle", "idle", ["idle"]),
        ("Draw", "Draw", "draw", ["draw", "raise", "pullout"]),
        ("Equip", "Equip", "draw_first", ["draw_first", "raise_first", "pullout_first"]),
        ("Holster", "Holster", "holster", ["holster", "drop", "putaway"]),
        ("Akimbo_Reload", "Reload", "reload", ["reload"]),
        ("Akimbo_Reload_Empty", "Reload_Empty", "reload_empty", ["reload_empty"]),
        ("Akimbo_Reload_Fast", "Reload_Fast", "reload_fast", ["reload_fast"]),
        ("Akimbo_Reload_Empty_Fast", "Reload_Empty_Fast", "reload_empty_fast", ["reload_empty_fast"]),
        ("Fire", "Fire", "fire", ["fire"]),
        ("Fire_Last", "Fire_Last", "fire_last", ["fire_last"]),
        ("Inspect", "Inspect", "inspect", ["inspect"]),
        ("Sprint_In", "Sprint_In", "sprint_in", ["sprint_in", "walk_to_sprint", "jog_to_sprint"]),
        ("Sprint_Loop", "Sprint_Loop", "sprint_loop", ["sprint_loop"]),
        ("Sprint_Out", "Sprint_Out", "sprint_out", ["sprint_out", "sprint_to_walk", "sprint_to_jog"]),
        ("Super_Sprint_In", "Super_Sprint_In", "super_sprint_in", ["super_sprint_in", "walk_to_super_sprint", "jog_to_super_sprint"]),
        ("Super_Sprint_Loop", "Super_Sprint_Loop", "super_sprint_loop", ["super_sprint_loop"]),
        ("Super_Sprint_Out", "Super_Sprint_Out", "super_sprint_out", ["super_sprint_out", "super_sprint_to_walk", "super_sprint_to_jog"]),
        ("Akimbo_Sprint_From_Super", "Sprint_In", "sprint_from_super", ["sprint_from_super", "super_sprint_to_sprint"]),
        ("Jog_Out", "Jog_Out", "jog_out", ["jog_out", "jog_to_walk"]),
        ("Jump", "Jump", "jump", ["jump"]),
        ("Land", "Land", "jump_land", ["jump_land", "land"]),
        ("Charge", "Charge", "charge", ["charge"]),
    ];

    private static string? FindAkimboClip(IReadOnlyDictionary<string, string> clips, string side, params string[] suffixes) =>
        FindAkimboClipPath(clips, null, side, allowCrossSideFallback: true, suffixes);

    private static string? FindAkimboClipPath(
        IReadOnlyDictionary<string, string> clips,
        IReadOnlyDictionary<string, string>? locomotion,
        string side,
        bool allowCrossSideFallback,
        params string[] suffixes)
    {
        static string? LookupIn(IReadOnlyDictionary<string, string> map, string sideName, string[] names, bool checkSharedPrefixes, bool allowBareSidePrefix = false)
        {
            if (checkSharedPrefixes)
            {
                foreach (var prefix in new[] { $"akimbo_{sideName}_", "akimbo_", "ak_" })
                {
                    foreach (var suffix in names)
                    {
                        var key = prefix + suffix;
                        if (map.TryGetValue(key, out var exact)) return exact;
                    }
                }
            }
            else
            {
                foreach (var suffix in names)
                {
                    if (map.TryGetValue($"akimbo_{sideName}_{suffix}", out var exact)) return exact;
                    // Clips(akimbo_locomotion) strips shared "..._akimbo_" prefix, leaving keys like "r_walk_to_sprint" / "l_sprint_loop".
                    if (allowBareSidePrefix && map.TryGetValue($"{sideName}_{suffix}", out var sideExact)) return sideExact;
                }
            }

            foreach (var suffix in names)
            {
                var tail = $"_akimbo_{sideName}_{suffix}";
                var match = map.Where(kv => kv.Key.EndsWith(tail, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(kv => kv.Key.Length)
                    .Select(kv => kv.Value)
                    .FirstOrDefault();
                if (match is not null) return match;
            }
            return null;
        }

        var inClips = LookupIn(clips, side, suffixes, checkSharedPrefixes: true);
        if (inClips is not null) return inClips;

        if (locomotion is { Count: > 0 })
        {
            var inLoco = LookupIn(locomotion, side, suffixes, checkSharedPrefixes: false, allowBareSidePrefix: true);
            if (inLoco is not null) return inLoco;
        }

        // For left hand action clips (never locomotion), fall back to right hand clip when no dedicated left clip exists.
        if (allowCrossSideFallback && side == "l")
            return LookupIn(clips, "r", suffixes, checkSharedPrefixes: false);

        return null;
    }

    internal static MwBaseAkimboSpec? DetectMwBaseAkimbo(
        string modelDirectory,
        string weaponName,
        IReadOnlyDictionary<string, string> clips,
        IReadOnlyList<string> sequences,
        IReadOnlyDictionary<string, string>? locomotion = null)
    {
        if (sequences.Contains("reload_loop")) return null;
        var hasAkimbo = clips.Keys.Any(k =>
            k.StartsWith("akimbo_", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("ak_", StringComparison.OrdinalIgnoreCase));
        if (!hasAkimbo) return null;

        var anims = new Dictionary<string, (string SourceKey, string[] Sequences, int Frames, float Fps, int? MagFrame)>(StringComparer.Ordinal);
        foreach (var (key, sourceKey, seqName, suffixes) in AkimboSlotMap)
        {
            var isLoco = key is "Sprint_In" or "Sprint_Loop" or "Sprint_Out"
                or "Super_Sprint_In" or "Super_Sprint_Loop" or "Super_Sprint_Out"
                or "Akimbo_Sprint_From_Super" or "Jog_Out";
            var matchedPath = FindAkimboClipPath(clips, isLoco ? locomotion : null, "r", allowCrossSideFallback: !isLoco, suffixes)
                ?? FindAkimboClipPath(clips, isLoco ? locomotion : null, "l", allowCrossSideFallback: !isLoco, suffixes);
            if (matchedPath is null) continue;
            var anim = CastReader.Load(matchedPath).RootNodes.SelectMany(DescendantsAndSelf).OfType<AnimationNode>().FirstOrDefault();
            var fps = anim is { Framerate: > 0 } ? anim.Framerate : Fps;
            var frames = anim is not null ? Math.Max(1, anim.Curves.Select(c => c.KeyFrameBuffer is { } kb ? Frames(kb).Count() : 0).DefaultIfEmpty(30).Max()) : 30;
            int? magFrame = key.Contains("Reload", StringComparison.Ordinal) ? MagSeatFrame(matchedPath) : null;
            anims[key] = (sourceKey, [seqName], frames, fps, magFrame);
        }
        if (anims.TryGetValue("Akimbo_Reload", out var akRel) && !anims.ContainsKey("Akimbo_Reload_Empty"))
            anims["Akimbo_Reload_Empty"] = akRel with { SourceKey = "Reload_Empty" };
        if (anims.TryGetValue("Akimbo_Reload_Fast", out var akRelFast) && !anims.ContainsKey("Akimbo_Reload_Empty_Fast"))
            anims["Akimbo_Reload_Empty_Fast"] = akRelFast with { SourceKey = "Reload_Empty_Fast" };

        return new MwBaseAkimboSpec(
            RightViewModel: $"models/{modelDirectory}v_{weaponName}_akimbo_r.mdl",
            LeftViewModel: $"models/{modelDirectory}v_{weaponName}_akimbo_l.mdl",
            LeftWorldModel: $"models/{modelDirectory}w_{weaponName}_akimbo_l.mdl",
            AdditiveSequence: "akimbo_additive_v3",
            NeutralSprint: true,
            StableLocomotion: true,
            Animations: anims.Count > 0 ? anims : null);
    }

    internal static bool IsAdditiveClip(string file)
    {
        var anim = CastReader.Load(file).RootNodes.SelectMany(DescendantsAndSelf).OfType<AnimationNode>().FirstOrDefault();
        if (anim is null) return false;

        var curves = anim.Children.OfType<CurveNode>().ToArray();
        var rqCurves = curves.Where(curve => string.Equals(curve.KeyPropertyName, "rq", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (rqCurves.Length > 0 && rqCurves.All(curve =>
            string.Equals(curve.Mode, "additive", StringComparison.OrdinalIgnoreCase)
            || string.Equals(curve.Mode, "relative", StringComparison.OrdinalIgnoreCase)))
            return true;

        var hasViewTrans = curves.Any(curve =>
            string.Equals(curve.NodeName, "tag_view", StringComparison.OrdinalIgnoreCase)
            && curve.KeyPropertyName is "tx" or "ty" or "tz");
        if (hasViewTrans) return false;

        var armBones = new[] { "j_shoulder_ri", "j_shoulder_le", "j_elbow_ri", "j_elbow_le" };
        var armRq = rqCurves
            .Where(curve => armBones.Contains(curve.NodeName, StringComparer.OrdinalIgnoreCase)
                && curve.KeyValueBuffer is CastArrayProperty<Vector4> { Values.Count: > 0 })
            .ToArray();
        if (armRq.Length == 0) return false;

        // cos(15° / 2) = cos(7.5°) ≈ 0.9914449f
        const float IdentityCosHalfAngle = 0.9914449f;
        static bool IsNearIdentity(Vector4 raw)
        {
            var q = Quaternion.Normalize(ToQuaternion(raw));
            return MathF.Abs(q.W) > IdentityCosHalfAngle;
        }

        var firstNearIdentity = armRq.All(curve => IsNearIdentity(((CastArrayProperty<Vector4>)curve.KeyValueBuffer!).Values[0]));
        var lastNearIdentity = armRq.All(curve => IsNearIdentity(((CastArrayProperty<Vector4>)curve.KeyValueBuffer!).Values[^1]));
        return firstNearIdentity || lastNearIdentity;
    }

    private static void ParkUnusedAkimboArm(string idleSmdPath, string targetSmdPath, string unusedClavicleBone)
    {
        static (Dictionary<int, string> IdlePose, HashSet<int> UnusedIndices) ReadIdleUnused(string path, string rootBone)
        {
            var lines = File.ReadAllLines(path);
            var names = new Dictionary<int, string>();
            var parents = new Dictionary<int, int>();
            var idlePose = new Dictionary<int, string>();
            string? mode = null;
            var inFrame0 = false;
            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                if (trimmed == "nodes") { mode = "nodes"; continue; }
                if (trimmed == "skeleton") { mode = "skeleton"; continue; }
                if (trimmed == "end")
                {
                    if (mode == "skeleton") break;
                    mode = null;
                    continue;
                }
                if (mode == "nodes")
                {
                    var quoted = line.Split('"');
                    if (quoted.Length >= 3)
                    {
                        var idx = int.Parse(quoted[0].Trim(), CultureInfo.InvariantCulture);
                        names[idx] = quoted[1];
                        parents[idx] = int.Parse(quoted[2].Trim(), CultureInfo.InvariantCulture);
                    }
                }
                else if (mode == "skeleton")
                {
                    if (trimmed.StartsWith("time ", StringComparison.Ordinal))
                    {
                        if (inFrame0) break;
                        inFrame0 = trimmed == "time 0";
                        continue;
                    }
                    if (inFrame0 && trimmed.Length > 0)
                    {
                        var sp = trimmed.IndexOf(' ');
                        if (sp > 0 && int.TryParse(trimmed[..sp], NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx))
                            idlePose[idx] = line;
                    }
                }
            }

            var unused = new HashSet<int>();
            foreach (var (idx, _) in names)
            {
                for (var cur = idx; cur >= 0; cur = parents.TryGetValue(cur, out var p) ? p : -1)
                {
                    if (names.TryGetValue(cur, out var n) && string.Equals(n, rootBone, StringComparison.OrdinalIgnoreCase))
                    {
                        unused.Add(idx);
                        break;
                    }
                }
            }
            return (idlePose, unused);
        }

        var (idlePose, unusedIndices) = ReadIdleUnused(idleSmdPath, unusedClavicleBone);
        if (unusedIndices.Count == 0) return;

        var targetLines = File.ReadAllLines(targetSmdPath);
        var inSkeleton = false;
        var outLines = new List<string>(targetLines.Length);
        foreach (var line in targetLines)
        {
            var trimmed = line.Trim();
            if (trimmed == "skeleton") { inSkeleton = true; outLines.Add(line); continue; }
            if (inSkeleton && trimmed == "end") { inSkeleton = false; outLines.Add(line); continue; }
            if (inSkeleton && !trimmed.StartsWith("time ", StringComparison.Ordinal) && trimmed.Length > 0)
            {
                var sp = trimmed.IndexOf(' ');
                if (sp > 0 && int.TryParse(trimmed[..sp], NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx)
                    && unusedIndices.Contains(idx) && idlePose.TryGetValue(idx, out var parkedLine))
                {
                    outLines.Add(parkedLine);
                    continue;
                }
            }
            outLines.Add(line);
        }
        File.WriteAllLines(targetSmdPath, outLines);
    }

    private static List<string> WriteMwBaseAkimboModels(
        string output,
        string modelDirectory,
        string weaponName,
        string materials,
        string common,
        string receiver,
        SkeletonMergePlan plan,
        IReadOnlyList<SkeletonBone> worldBones,
        IReadOnlyList<string> worldKeep,
        Dictionary<string, string> clips,
        Dictionary<string, string> locomotion,
        string singleIdle,
        IReadOnlyList<string> layers,
        bool separate,
        bool flattenSingle,
        bool isRevolver,
        MwBaseAkimboSpec initialSpec,
        out MwBaseAkimboSpec updatedSpec,
        out IReadOnlyList<string> sequenceBodies)
    {
        var emittedQcs = new List<string>();
        var collectedBodies = new List<string>();
        var compiledAnims = new Dictionary<string, (string SourceKey, string[] Sequences, int Frames, float Fps, int? MagFrame)>(StringComparer.Ordinal);

        var akimboLocoLoopLayers = new (string Layer, string Source, string? LuaKey)[]
        {
            ("walk_loop", "walk_loop", null),
            ("jog_loop", "jog_loop", null),
            ("sprint_loop", "sprint_loop", "Sprint_Loop"),
            ("super_sprint_loop", "super_sprint_loop", "Super_Sprint_Loop"),
            ("freefall_loop", "freefall_loop", null),
        };
        var akimboLocoOffsetLayers = new (string Layer, string Source)[]
        {
            ("jog_offset", "jog_offset_additive"),
            ("sprint_offset", "sprint_offset_additive"),
            ("super_sprint_offset", "super_sprint_offset_additive"),
        };
        var akimboTransitions = new (string Key, string SourceKey, string SeqName, string[] Suffixes, bool SubtractEnd, string? LoopLayer)[]
        {
            ("Sprint_In", "Sprint_In", "sprint_in", ["sprint_in", "walk_to_sprint", "jog_to_sprint"], false, "sprint_loop"),
            ("Sprint_Out", "Sprint_Out", "sprint_out", ["sprint_out", "sprint_to_walk", "sprint_to_jog"], true, null),
            ("Super_Sprint_In", "Super_Sprint_In", "super_sprint_in", ["super_sprint_in", "walk_to_super_sprint", "jog_to_super_sprint"], false, "super_sprint_loop"),
            ("Super_Sprint_Out", "Super_Sprint_Out", "super_sprint_out", ["super_sprint_out", "super_sprint_to_walk", "super_sprint_to_jog"], true, null),
            ("Akimbo_Sprint_From_Super", "Sprint_In", "sprint_from_super", ["sprint_from_super", "super_sprint_to_sprint"], false, "sprint_loop"),
            ("Jog_Out", "Jog_Out", "jog_out", ["jog_out", "jog_to_walk"], true, null),
        };
        var locoHandledKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "Sprint_In", "Sprint_Loop", "Sprint_Out",
            "Super_Sprint_In", "Super_Sprint_Loop", "Super_Sprint_Out",
            "Akimbo_Sprint_From_Super", "Jog_Out",
        };

        string BakeSide(string side)
        {
            var animDir = Path.Combine(output, "anims", $"akimbo_{side}");
            Directory.CreateDirectory(animDir);
            var unusedClavicle = side == "r" ? "j_clavicle_le" : "j_clavicle_ri";

            var idlePath = FindAkimboClipPath(clips, null, side, allowCrossSideFallback: true, "idle");
            var idleSource = idlePath ?? singleIdle;
            var idleSmdRel = $"anims/akimbo_{side}/idle.smd";
            var idleSmdPath = Path.Combine(output, idleSmdRel);
            var idleFrames = Bake(plan, idleSource, idleSmdPath, basePose: singleIdle, leftIk: false, rightIk: false);

            // Helper: write a held-idle SMD repeating frame 0 of Akimbo idle for `frameCount` frames.
            string HeldAkimboIdle(string fileName, int frameCount)
            {
                var rel = $"anims/akimbo_{side}/{fileName}";
                var full = Path.Combine(output, rel);
                var lines = File.ReadAllLines(idleSmdPath);
                var header = new List<string>();
                var frame0 = new List<string>();
                var inSkel = false;
                var inTime0 = false;
                foreach (var line in lines)
                {
                    var trimmed = line.Trim();
                    if (!inSkel)
                    {
                        header.Add(line);
                        if (trimmed == "skeleton") inSkel = true;
                        continue;
                    }
                    if (trimmed == "end") break;
                    if (trimmed.StartsWith("time ", StringComparison.Ordinal))
                    {
                        if (inTime0) break;
                        inTime0 = trimmed == "time 0";
                        continue;
                    }
                    if (inTime0) frame0.Add(line);
                }
                var sb = new StringBuilder();
                foreach (var h in header) sb.AppendLine(h);
                var count = Math.Max(1, frameCount);
                for (var t = 0; t < count; t++)
                {
                    sb.AppendLine($"time {t}");
                    foreach (var row in frame0) sb.AppendLine(row);
                }
                sb.AppendLine("end");
                File.WriteAllText(full, sb.ToString());
                return rel;
            }

            int BakeAkimboMotion(string clipPath, string outSmdPath)
            {
                var frames = IsAdditiveClip(clipPath)
                    ? Bake(plan, idleSource, outSmdPath, [new AnimationLayerSpec(clipPath, AnimationLayerKind.Additive)], leftIk: false, rightIk: false)
                    : Bake(plan, clipPath, outSmdPath, basePose: idleSource, leftIk: false, rightIk: false);
                ParkUnusedAkimboArm(idleSmdPath, outSmdPath, unusedClavicle);
                return frames;
            }

            // 1. Pre-bake locomotion delta layers & transitions
            var animDecls = new StringBuilder();
            var layerSeqs = new StringBuilder();
            var builtLayers = new List<string>();
            var hasAnyLoco = false;

            foreach (var (layer, source, luaKey) in akimboLocoLoopLayers)
            {
                var clipPath = FindAkimboClipPath(clips, locomotion, side, allowCrossSideFallback: false, source);
                if (clipPath is null) continue;
                if (!hasAnyLoco)
                {
                    animDecls.AppendLine($"$animation a_ak_idle_ref \"{idleSmdRel}\"\n");
                    hasAnyLoco = true;
                }
                var smdRel = $"anims/akimbo_{side}/{layer}.smd";
                var frames = BakeAkimboMotion(clipPath, Path.Combine(output, smdRel));
                var heldRel = HeldAkimboIdle($"held_{layer}.smd", frames);
                animDecls.AppendLine($"$animation a_ak_{layer}_ref \"{smdRel}\"");
                animDecls.AppendLine($"$animation a_ak_{layer}_zero \"{heldRel}\" fps 30 subtract a_ak_idle_ref 0");
                animDecls.AppendLine($"$animation a_ak_{layer} \"{smdRel}\" fps 30 subtract a_ak_{layer}_ref 0\n");

                layerSeqs.AppendLine($"$sequence \"{layer}\" {{");
                layerSeqs.AppendLine($"\ta_ak_{layer}_zero");
                layerSeqs.AppendLine($"\ta_ak_{layer}");
                layerSeqs.AppendLine("\tblendwidth 2");
                layerSeqs.AppendLine($"\tblend {layer} 0 1");
                layerSeqs.AppendLine("\tdelta");
                layerSeqs.AppendLine("\trealtime");
                layerSeqs.AppendLine("}\n");

                builtLayers.Add(layer);
                if (side == "r" && luaKey is not null)
                    compiledAnims[luaKey] = (luaKey, [layer], frames, Fps, null);
            }

            foreach (var (layer, source) in akimboLocoOffsetLayers)
            {
                var clipPath = FindAkimboClipPath(clips, locomotion, side, allowCrossSideFallback: false, source);
                if (clipPath is null || !IsAdditiveClip(clipPath)) continue;
                if (!hasAnyLoco)
                {
                    animDecls.AppendLine($"$animation a_ak_idle_ref \"{idleSmdRel}\"\n");
                    hasAnyLoco = true;
                }
                var smdRel = $"anims/akimbo_{side}/{layer}.smd";
                BakeAkimboMotion(clipPath, Path.Combine(output, smdRel));
                animDecls.AppendLine($"$animation a_ak_{layer}_zero \"{idleSmdRel}\" subtract a_ak_idle_ref 0");
                animDecls.AppendLine($"$animation a_ak_{layer} \"{smdRel}\" subtract a_ak_idle_ref 0\n");

                layerSeqs.AppendLine($"$sequence \"{layer}\" {{");
                layerSeqs.AppendLine($"\ta_ak_{layer}_zero");
                layerSeqs.AppendLine($"\ta_ak_{layer}");
                layerSeqs.AppendLine("\tblendwidth 2");
                layerSeqs.AppendLine($"\tblend {layer} 0 1");
                layerSeqs.AppendLine("\tdelta");
                layerSeqs.AppendLine("\trealtime");
                layerSeqs.AppendLine("}\n");

                builtLayers.Add(layer);
            }

            var transitionSeqs = new StringBuilder();
            bool hasSprintIn = false;
            bool hasSprintOut = false;
            string? hold2fRel = null;

            foreach (var (key, sourceKey, seqName, suffixes, subtractEnd, loopLayer) in akimboTransitions)
            {
                var clipPath = FindAkimboClipPath(clips, locomotion, side, allowCrossSideFallback: false, suffixes);
                if (clipPath is null) continue;
                if (!hasAnyLoco)
                {
                    animDecls.AppendLine($"$animation a_ak_idle_ref \"{idleSmdRel}\"\n");
                    hasAnyLoco = true;
                }
                if (seqName == "sprint_in") hasSprintIn = true;
                if (seqName == "sprint_out") hasSprintOut = true;

                var smdRel = $"anims/akimbo_{side}/{seqName}.smd";
                var isAdditive = IsAdditiveClip(clipPath);
                var frames = BakeAkimboMotion(clipPath, Path.Combine(output, smdRel));
                hold2fRel ??= HeldAkimboIdle("hold_2f.smd", 2);
                var heldFps = Fps / Math.Max(1, frames - 1);

                var subtractTarget = seqName == "sprint_from_super" && isAdditive
                    ? "a_ak_idle_ref 0"
                    : $"a_ak_{seqName}_ref {(subtractEnd ? frames - 1 : 0)}";
                if (!subtractTarget.StartsWith("a_ak_idle_ref", StringComparison.Ordinal))
                    animDecls.AppendLine($"$animation a_ak_{seqName}_ref \"{smdRel}\"");

                transitionSeqs.AppendLine($"$sequence \"ak_{seqName}_delta\" {{");
                transitionSeqs.AppendLine($"\t\"{smdRel}\"");
                transitionSeqs.AppendLine($"\tsubtract {subtractTarget}");
                transitionSeqs.AppendLine("\tdelta");
                transitionSeqs.AppendLine($"\tfps {Number(Fps)}");
                transitionSeqs.AppendLine("}\n");

                transitionSeqs.AppendLine($"$sequence \"{seqName}\" {{");
                transitionSeqs.AppendLine($"\t\"{hold2fRel}\"");
                transitionSeqs.AppendLine($"\tfps {Number(heldFps)}");
                transitionSeqs.AppendLine($"\taddlayer \"ak_{seqName}_delta\"");
                if (loopLayer is not null && builtLayers.Contains(loopLayer))
                    transitionSeqs.AppendLine($"\taddlayer \"{loopLayer}\"");
                transitionSeqs.AppendLine("\tfadein 0.2");
                transitionSeqs.AppendLine("\tfadeout 0.2");
                transitionSeqs.AppendLine("}\n");

                if (side == "r")
                    compiledAnims[key] = (sourceKey, [seqName], frames, Fps, null);
            }

            // 2. Assemble QC: $animation declarations first, then $sequence "idle" as index 0, then action/layer/transition sequences
            var seqText = new StringBuilder($"// MW Base Akimbo ({side}) sequences\n\n");
            if (animDecls.Length > 0) seqText.Append(animDecls);

            seqText.AppendLine("$sequence \"idle\" {");
            seqText.AppendLine($"\t\"{idleSmdRel}\"");
            foreach (var layer in builtLayers)
                seqText.AppendLine($"\taddlayer \"{layer}\"");
            seqText.AppendLine($"\tfps {Number(Fps)}");
            seqText.AppendLine("\tloop");
            seqText.AppendLine("}\n");

            if (side == "r")
                compiledAnims["Idle"] = ("Idle", ["idle"], idleFrames, Fps, null);

            foreach (var (key, sourceKey, seqName, suffixes) in AkimboSlotMap)
            {
                if (seqName == "idle" || locoHandledKeys.Contains(key)) continue;
                var clipPath = FindAkimboClipPath(clips, null, side, allowCrossSideFallback: true, suffixes);
                if (clipPath is null) continue;
                var smdRel = $"anims/akimbo_{side}/{seqName}.smd";
                var smdPath = Path.Combine(output, smdRel);
                var frames = Bake(plan, clipPath, smdPath, basePose: idleSource, leftIk: false, rightIk: false);
                ParkUnusedAkimboArm(idleSmdPath, smdPath, unusedClavicle);
                var eventLines = Events(clipPath, seqName, emitShellEject: !isRevolver).ToArray();
                int? magFrame = key.Contains("Reload", StringComparison.Ordinal) ? MagSeatFrame(clipPath) : null;
                var bodyLines = string.Join('\n', eventLines);
                if (bodyLines.Length > 0) collectedBodies.Add(bodyLines);

                seqText.AppendLine($"$sequence \"{seqName}\" {{");
                seqText.AppendLine($"\t\"{smdRel}\"");
                foreach (var ev in eventLines) seqText.AppendLine("\t" + ev);
                if (seqName == "inspect")
                {
                    foreach (var layer in new[] { "jog_offset", "walk_loop", "jog_loop", "freefall_loop" })
                        if (builtLayers.Contains(layer))
                            seqText.AppendLine($"\taddlayer \"{layer}\"");
                }
                seqText.AppendLine($"\tfps {Number(Fps)}");
                seqText.AppendLine(seqName.EndsWith("_loop", StringComparison.Ordinal) ? "\tloop" : "\tsnap");
                seqText.AppendLine("}\n");

                if (side == "r")
                    compiledAnims[key] = (sourceKey, [seqName], frames, Fps, magFrame);
            }

            // Blueprint custom inspect sequences (e.g. inspect_v101, inspect_v101_xmaglrg) with synced fx_playfxontag 9001 events.
            var hasWeaponFocus = plan.Skeleton.Bones.Any(b => string.Equals(b.Name, "tag_weapon_focus", StringComparison.OrdinalIgnoreCase));
            var bpInspectPrefix = $"akimbo_{side}_";
            var bpInspectSuffixes = clips.Keys
                .Where(k => k.StartsWith(bpInspectPrefix + "inspect_v", StringComparison.OrdinalIgnoreCase))
                .Select(k => k[bpInspectPrefix.Length..].ToLowerInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            foreach (var seqName in bpInspectSuffixes)
            {
                var clipPath = FindAkimboClipPath(clips, null, side, allowCrossSideFallback: true, seqName);
                if (clipPath is null) continue;
                var smdRel = $"anims/akimbo_{side}/{seqName}.smd";
                var smdPath = Path.Combine(output, smdRel);
                var frames = Bake(plan, clipPath, smdPath, basePose: idleSource, leftIk: false, rightIk: false);
                ParkUnusedAkimboArm(idleSmdPath, smdPath, unusedClavicle);
                var eventLines = Events(clipPath, seqName, emitShellEject: !isRevolver, hasWeaponFocus: hasWeaponFocus).ToArray();
                var bodyLines = string.Join('\n', eventLines);
                if (bodyLines.Length > 0) collectedBodies.Add(bodyLines);

                seqText.AppendLine($"$sequence \"{seqName}\" {{");
                seqText.AppendLine($"\t\"{smdRel}\"");
                foreach (var ev in eventLines) seqText.AppendLine("\t" + ev);
                foreach (var layer in new[] { "jog_offset", "walk_loop", "jog_loop", "freefall_loop" })
                    if (builtLayers.Contains(layer))
                        seqText.AppendLine($"\taddlayer \"{layer}\"");
                seqText.AppendLine($"\tfps {Number(Fps)}");
                seqText.AppendLine("\tsnap");
                seqText.AppendLine("}\n");

                if (side == "r")
                    compiledAnims[MwBaseLua.BlueprintInspectLuaKey(seqName)] = ("Inspect", [seqName], frames, Fps, null);
            }

            // Optional melee_miss_01..03 / melee_hit_01..03
            foreach (var (luaKey, srcKey, stem) in new[] { ("Melee", "Melee", "melee_miss"), ("Melee_Hit", "Melee_Hit", "melee_hit") })
            {
                var foundSeqs = new List<string>();
                int meleeFrames = 1;
                foreach (var idx in new[] { "01", "02", "03" })
                {
                    var clipPath = FindAkimboClipPath(clips, null, side, allowCrossSideFallback: true, $"{stem}_{idx}");
                    if (clipPath is null) continue;
                    var seqName = $"{stem}_{idx}";
                    var smdRel = $"anims/akimbo_{side}/{seqName}.smd";
                    var smdPath = Path.Combine(output, smdRel);
                    meleeFrames = Bake(plan, clipPath, smdPath, basePose: idleSource, leftIk: false, rightIk: false);
                    ParkUnusedAkimboArm(idleSmdPath, smdPath, unusedClavicle);
                    seqText.AppendLine($"$sequence \"{seqName}\" {{");
                    seqText.AppendLine($"\t\"{smdRel}\"");
                    seqText.AppendLine($"\tfps {Number(Fps)}");
                    seqText.AppendLine("\tsnap");
                    seqText.AppendLine("}\n");
                    foundSeqs.Add(seqName);
                }
                if (side == "r" && foundSeqs.Count > 0)
                    compiledAnims[luaKey] = (srcKey, [.. foundSeqs], meleeFrames, Fps, null);
            }

            if (layerSeqs.Length > 0) seqText.Append(layerSeqs);
            if (transitionSeqs.Length > 0) seqText.Append(transitionSeqs);

            // MWBase Akimbo marker sequence: only emit when the side has authentic Akimbo sprint_in/sprint_out clips.
            // Without it, UsesAkimboNeutralSprint() stays true so MWBase uses neutral sprint instead of single-wield deltas.
            if (hasSprintIn && hasSprintOut)
            {
                seqText.AppendLine("$sequence \"akimbo_additive_v3\" {");
                seqText.AppendLine($"\t\"{idleSmdRel}\"");
                seqText.AppendLine("\thidden");
                seqText.AppendLine("\tfps 30");
                seqText.AppendLine("}\n");
            }

            var animQcRel = $"animations_akimbo_{side}.qc";
            File.WriteAllText(Path.Combine(output, animQcRel), seqText.ToString());

            var vmQcPath = Path.Combine(output, $"weapon_akimbo_{side}.qc");
            if (separate)
            {
                File.WriteAllText(vmQcPath, $$"""
                    // Generated by Alchemy Stars. MW Base Akimbo ({{side}}) viewmodel.
                    $illumposition 0 0 0
                    $origin 0 0 0 -90

                    $modelname "{{modelDirectory}}v_{{weaponName}}_akimbo_{{side}}.mdl"

                    // Meshes
                    $include "meshes.qc"

                    // C Hands Bones
                    $include "bones_chands.qci"

                    // MW Rig Bones
                    $include "bones_mwrig.qci"

                    // Weapon Bones
                    $include "bones_weapon.qc"

                    // Attachments
                    $include "attachments.qc"

                    $surfaceprop "weapon"
                    $contents "solid"
                    $mostlyopaque

                    // Materials
                    $cdmaterials "{{materials}}"

                    // IK
                    $ikchain rhand "j_wrist_ri" knee 0.707 0.707 0
                    $ikchain lhand "j_wrist_le" knee 0.707 0.707 0

                    // Animations
                    $include "{{animQcRel}}"
                    """);
            }
            else
            {
                var sb = new StringBuilder($"// Generated by Alchemy Stars. MW Base Akimbo ({side}) viewmodel.\n");
                sb.AppendLine($"$modelname \"{modelDirectory}v_{weaponName}_akimbo_{side}.mdl\"");
                sb.AppendLine("$origin 0 0 0 -90");
                sb.AppendLine("$include \"meshes.qc\"\n$include \"bones.qci\"\n$include \"bones_chands.qci\"\n$include \"attachments.qc\"");
                sb.Append(common);
                sb.AppendLine("$ikchain rhand \"j_wrist_ri\" knee 0.707 0.707 0");
                sb.AppendLine("$ikchain lhand \"j_wrist_le\" knee 0.707 0.707 0");
                sb.AppendLine($"$include \"{animQcRel}\"");
                File.WriteAllText(vmQcPath, sb.ToString());
            }

            if (flattenSingle)
            {
                var flat = Flatten(output, vmQcPath, Path.Combine(output, $"v_{weaponName}_akimbo_{side}.qc"));
                File.Delete(vmQcPath);
                File.Delete(Path.Combine(output, animQcRel));
                return flat;
            }
            return vmQcPath;
        }

        emittedQcs.Add(BakeSide("r"));
        emittedQcs.Add(BakeSide("l"));

        // Official MWBase cl_akimbo_worldmodel.lua requires ValveBiped.Bip01_L_Hand on w_*_akimbo_l.mdl.
        static void RewriteWorldSmdToLeftHand(string srcSmd, string dstSmd)
        {
            var lines = File.ReadAllLines(srcSmd);
            var inNodes = false;
            for (var i = 0; i < lines.Length; i++)
            {
                var trimmed = lines[i].Trim();
                if (trimmed == "nodes") { inNodes = true; continue; }
                if (inNodes && trimmed == "end") break;
                if (inNodes && lines[i].Contains($"\"{HandBone}\"", StringComparison.Ordinal))
                    lines[i] = lines[i].Replace($"\"{HandBone}\"", $"\"{LeftHandBone}\"", StringComparison.Ordinal);
            }
            File.WriteAllLines(dstSmd, lines);
        }

        var wmMeshesSrc = File.ReadAllText(Path.Combine(output, "meshes_worldmodel.qc"));
        var wmMeshesLeft = Regex.Replace(wmMeshesSrc, @"""(meshes/w_[^""]+)\.smd""", match =>
        {
            var origRel = match.Groups[1].Value + ".smd";
            var leftRel = match.Groups[1].Value + "_akimbo_l.smd";
            var origFull = Path.Combine(output, origRel.Replace('/', Path.DirectorySeparatorChar));
            var leftFull = Path.Combine(output, leftRel.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(origFull))
                RewriteWorldSmdToLeftHand(origFull, leftFull);
            return $"\"{leftRel}\"";
        });
        var wmMeshesLeftQc = Path.Combine(output, "meshes_worldmodel_akimbo_l.qc");
        File.WriteAllText(wmMeshesLeftQc, wmMeshesLeft);

        var wmBonesLeftQc = Path.Combine(output, "bones_weapon_worldmodel_akimbo_l.qc");
        var leftHandRig = HandRig(worldBones, LeftHandBone);
        if (leftHandRig is not null)
        {
            File.WriteAllText(wmBonesLeftQc, DefineBones(leftHandRig, null) + "\n// Bonemerge targets\n" + Bonemerges(leftHandRig.Bones.Select(bone => bone.Name!)));
        }
        else
        {
            var leftTargets = worldKeep.Prepend(LeftHandBone).Distinct(StringComparer.OrdinalIgnoreCase);
            File.WriteAllText(wmBonesLeftQc, DefineBones(worldBones, LeftHandBone) + "\n// Bonemerge targets\n" + Bonemerges(leftTargets));
        }

        var wmAttLeftQc = Path.Combine(output, "attachments_worldmodel_akimbo_l.qc");
        var wmAttSrc = File.ReadAllText(Path.Combine(output, "attachments_worldmodel.qc"));
        if (!wmAttSrc.Contains($"\"{LeftHandBone}\"", StringComparison.Ordinal))
            wmAttSrc = wmAttSrc.TrimEnd() + $"\n$attachment \"right_hand\" \"{LeftHandBone}\" 0 0 0 rotate 0 0 0\n";
        File.WriteAllText(wmAttLeftQc, wmAttSrc);

        var wmLeftReceiverSmd = $"meshes/w_{receiver}_akimbo_l.smd";
        if (!File.Exists(Path.Combine(output, wmLeftReceiverSmd.Replace('/', Path.DirectorySeparatorChar))))
            RewriteWorldSmdToLeftHand(Path.Combine(output, "meshes", $"w_{receiver}.smd"), Path.Combine(output, "meshes", $"w_{receiver}_akimbo_l.smd"));

        var wmAkPath = Path.Combine(output, "weapon_worldmodel_akimbo_l.qc");
        if (separate)
        {
            File.WriteAllText(wmAkPath, $$"""
                // Generated by Alchemy Stars. MW Base Akimbo left-hand worldmodel.
                $illumposition 0 0 0

                $modelname "{{modelDirectory}}w_{{weaponName}}_akimbo_l.mdl"

                // Meshes
                $include "meshes_worldmodel_akimbo_l.qc"

                // Weapon Bones
                $include "bones_weapon_worldmodel_akimbo_l.qc"

                // Attachments
                $include "attachments_worldmodel_akimbo_l.qc"

                $surfaceprop "weapon"
                $contents "solid"
                $mostlyopaque

                // Materials
                $cdmaterials "{{materials}}"

                // Sequences
                $sequence "idle" {
                    "{{wmLeftReceiverSmd}}"
                    fps 30
                }

                // Collision
                $collisionmodel "{{wmLeftReceiverSmd}}" {
                    $mass 5
                }
                """);
        }
        else
        {
            var sb = new StringBuilder("// Generated by Alchemy Stars. MW Base Akimbo left-hand worldmodel.\n");
            sb.AppendLine($"$modelname \"{modelDirectory}w_{weaponName}_akimbo_l.mdl\"");
            sb.AppendLine("$include \"meshes_worldmodel_akimbo_l.qc\"\n$include \"bones_weapon_worldmodel_akimbo_l.qc\"\n$include \"attachments_worldmodel_akimbo_l.qc\"");
            sb.Append(common);
            sb.AppendLine($"$sequence \"idle\" \"{wmLeftReceiverSmd}\" fps 30");
            sb.AppendLine($"$collisionmodel \"{wmLeftReceiverSmd}\" {{\n\t$mass 5\n}}");
            File.WriteAllText(wmAkPath, sb.ToString());
        }

        if (flattenSingle)
        {
            var flatWm = Flatten(output, wmAkPath, Path.Combine(output, $"w_{weaponName}_akimbo_l.qc"));
            File.Delete(wmAkPath);
            File.Delete(wmMeshesLeftQc);
            File.Delete(wmBonesLeftQc);
            File.Delete(wmAttLeftQc);
            emittedQcs.Add(flatWm);
        }
        else
        {
            emittedQcs.Add(wmAkPath);
        }

        if (compiledAnims.TryGetValue("Akimbo_Reload", out var compRel) && !compiledAnims.ContainsKey("Akimbo_Reload_Empty"))
            compiledAnims["Akimbo_Reload_Empty"] = compRel with { SourceKey = "Reload_Empty" };
        if (compiledAnims.TryGetValue("Akimbo_Reload_Fast", out var compRelFast) && !compiledAnims.ContainsKey("Akimbo_Reload_Empty_Fast"))
            compiledAnims["Akimbo_Reload_Empty_Fast"] = compRelFast with { SourceKey = "Reload_Empty_Fast" };

        updatedSpec = initialSpec with { Animations = compiledAnims.Count > 0 ? compiledAnims : initialSpec.Animations };
        sequenceBodies = collectedBodies;
        return emittedQcs;
    }

    private static void AliasNumberedRevolverReloads(Dictionary<string, string> clips)
    {
        if (clips.ContainsKey("reload")) return;
        int bestN = -1;
        string? bestKey = null;
        foreach (var key in clips.Keys)
        {
            var m = NumberedReload().Match(key);
            if (!m.Success) continue;
            if (int.TryParse(m.Groups[1].Value, out var n) && n > bestN)
            {
                bestN = n;
                bestKey = key;
            }
        }
        if (bestKey is null) return;
        clips["reload"] = clips[bestKey];
        if (!clips.ContainsKey("reload_empty"))
            clips["reload_empty"] = clips[bestKey];
        if (clips.TryGetValue($"reload_{bestN}_ads", out var adsClip) && !clips.ContainsKey("reload_ads"))
        {
            clips["reload_ads"] = adsClip;
            if (!clips.ContainsKey("reload_empty_ads"))
                clips["reload_empty_ads"] = adsClip;
        }
        if (!clips.ContainsKey("reload_fast") && clips.TryGetValue($"reload_{bestN}_fast", out var fastClip))
        {
            clips["reload_fast"] = fastClip;
            if (!clips.ContainsKey("reload_empty_fast"))
                clips["reload_empty_fast"] = fastClip;
            if (clips.TryGetValue($"reload_{bestN}_fast_ads", out var fastAdsClip) && !clips.ContainsKey("reload_fast_ads"))
            {
                clips["reload_fast_ads"] = fastAdsClip;
                if (!clips.ContainsKey("reload_empty_fast_ads"))
                    clips["reload_empty_fast_ads"] = fastAdsClip;
            }
        }
    }

    [GeneratedRegex(@"^reload_(\d+)$", RegexOptions.IgnoreCase)] private static partial Regex NumberedReload();

    [GeneratedRegex("^(raise|pullout|drop|putaway|selectsemi|ads_up|ads_down|gl_togrenade|gl_fromgrenade|gl_raise|gl_drop)")] private static partial Regex StartAlias();
    [GeneratedRegex("^ik_(in|out)_start_(left|right)_hand$")] private static partial Regex IkHand();
    [GeneratedRegex("^viewmodel_(small|medium|large)$")] private static partial Regex Rattle();
    [GeneratedRegex("\\$definebone \"([^\"]+)\"")] private static partial Regex DefineBoneName();
    [GeneratedRegex("^\\s*\\$include\\s+\"([^\"]+)\"")] private static partial Regex IncludeLine();
}
