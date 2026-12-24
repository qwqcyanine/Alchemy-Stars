namespace AlchemyStars.Engine;

public sealed record Shield1pSequenceSpec(
    string Name,
    string HandsCastPath,
    string? RightHandCastPath,
    string ShieldCastPath,
    bool Loop,
    int? StartFrame = null,
    int? EndFrame = null);

public sealed record Shield3pSequenceSpec(
    string Name,
    string CastAnimPath,
    bool Loop,
    bool UpperBodyCopy = false,
    bool UseLeftHand = false,
    bool SingleFrame = false,
    int FrameIndex = 0,
    bool MeasureStrideSpeed = false);

public sealed record ShieldSoundEntry(
    string Key,
    string SourceWavPath,
    string OutputFileName,
    bool TrimSilence = true);

public sealed record Iw7ShieldPackRequest(
    string ShieldId,
    string AddonTitle,
    string ModelFolder,
    string ViewHandsCastPath,
    string ViewShieldCastPath,
    string WorldShieldCastPath,
    string BodyCastPath,
    string MaleValveBipedMdlPath,
    string FemaleValveBipedMdlPath,
    string UnfoldAnimCastPath,
    IReadOnlyList<Shield1pSequenceSpec> ViewSequences,
    IReadOnlyList<Shield3pSequenceSpec> BodySequences,
    IReadOnlyList<ShieldSoundEntry> Sounds,
    string? KillIconPngPath,
    string WorkDir,
    string AddonOutputDir,
    string MountBone1p = "j_shield_le",
    int MaterialMaxSize = 1024);

public sealed record Iw7ShieldPackResult(
    IReadOnlyList<string> QcPaths,
    string TppDataLuaPath,
    string AudioDataLuaPath,
    int ViewSequenceCount,
    int BodySequenceCount,
    int SoundCount,
    int MaterialCount);
