using System.Numerics;

namespace AlchemyStars.Engine;

public sealed record Rc8BodySeqSpec(
    string Name,
    string CastAnimPath,
    bool Loop = false,
    bool SingleFrame = false,
    int FrameIndex = 0,
    bool AdditiveOverIdle = false,
    bool UseLastFrame = false,
    bool MeasureStrideSpeed = false,
    bool StripHorizontalRoot = true);

public sealed record Rc8ViewSeqSpec(
    string Name,
    string CastAnimPath,
    bool Loop = false);

public sealed record Rc8SoundEntry(
    string Key,
    string SourceWavPath,
    string OutputFileName,
    bool TrimSilence = true,
    bool LoopCue = false);

public sealed record Iw7Rc8PackRequest(
    string AddonId,
    string AddonTitle,
    string ModelFolder,
    string BodyStandardCastPath,
    string ShieldTopCastPath,
    string ShieldBottomCastPath,
    string ViewModelCastPath,
    string CannonWmCastPath,
    string CannonVmCastPath,
    string? DropPodCastPath,
    IReadOnlyList<string>? DropPodPanelCastPaths,
    string IdleAnimCastPath,
    IReadOnlyList<Rc8BodySeqSpec> BodySequences,
    IReadOnlyDictionary<int, string> AimMatrixAnimPaths,
    IReadOnlyList<Rc8ViewSeqSpec> ViewSequences,
    IReadOnlyList<Rc8SoundEntry> Sounds,
    string? SpawnIconPngPath,
    string? KillIconPngPath,
    string WorkDir,
    string AddonOutputDir,
    float TargetBodyHeightHu = 82f,
    int MaterialMaxSize = 1024,
    string? HudImagesDir = null);

public sealed record Rc8SeqMeta(
    string Name,
    float Seconds,
    int Frames,
    bool Loop,
    float GroundSpeed,
    float[]? Footsteps = null);

public sealed record Rc8ModelBuildResult(
    IReadOnlyList<string> QcPaths,
    string MechDataLuaPath,
    int BodyBoneCount,
    int ViewBoneCount,
    int BodySeqCount,
    int ViewSeqCount,
    float BodyScale,
    Vector3 ShieldMin,
    Vector3 ShieldMax);

public sealed record Iw7Rc8PackResult(
    IReadOnlyList<string> QcPaths,
    string MechDataLuaPath,
    string AudioDataLuaPath,
    int BodySeqCount,
    int ViewSeqCount,
    int MaterialCount,
    int SoundCount);
