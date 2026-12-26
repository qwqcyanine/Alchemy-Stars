using System.Globalization;
using System.Text;
using Cast.NET;
using Cast.NET.Nodes;
using static Alchemist.UI.CastNodeTraversal;

namespace AlchemyStars.Engine;

public sealed record CastAnimNoteEntry(int Frame, string Notification);

public sealed record CastAnimNoteReport(
    string SourceFile,
    string AnimationName,
    float Framerate,
    bool Looping,
    IReadOnlyList<CastAnimNoteEntry> Entries);

public sealed record CastAnimNoteDumpSummary(
    IReadOnlyList<CastAnimNoteReport> Reports,
    IReadOnlyList<string> OutputFiles,
    int TotalNotifications,
    int SoundNotifications,
    int IkNotifications,
    int CheckpointNotifications);

/// <summary>
/// Built-in C# port of CastAnimNoteDumperV2: extracts notification tracks from .cast animation
/// files and formats/writes &lt;anim_stem&gt;_notes.txt reports without any external executable.
/// </summary>
public static class CastAnimNoteDumper
{
    public static CastAnimNoteReport Read(string castFilePath)
    {
        var full = Path.GetFullPath(castFilePath);
        var scene = CastReader.Load(full);
        var anim = scene.RootNodes.SelectMany(DescendantsAndSelf).OfType<AnimationNode>().FirstOrDefault()
            ?? throw new InvalidDataException($"No animation node found in CAST file: {full}");
        return FromAnimationNode(full, anim);
    }

    public static bool TryRead(string castFilePath, out CastAnimNoteReport? report)
    {
        report = null;
        try
        {
            var full = Path.GetFullPath(castFilePath);
            var scene = CastReader.Load(full);
            var anim = scene.RootNodes.SelectMany(DescendantsAndSelf).OfType<AnimationNode>().FirstOrDefault();
            if (anim is null) return false;
            report = FromAnimationNode(full, anim);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static CastAnimNoteReport FromAnimationNode(string fullPath, AnimationNode anim)
    {
        var animName = anim.Properties.TryGetValue("n", out var nameProp) && nameProp is CastStringProperty sp && !string.IsNullOrWhiteSpace(sp.Value)
            ? sp.Value.Trim()
            : Path.GetFileNameWithoutExtension(fullPath);

        var entries = new List<CastAnimNoteEntry>();
        foreach (var track in anim.NotificationTracks)
        {
            var note = track.Name?.Trim() ?? "";
            if (note.Length == 0) continue;
            foreach (var frame in track.EnumerateKeyFrames())
                entries.Add(new CastAnimNoteEntry((int)MathF.Round(frame), note));
        }

        entries.Sort((a, b) =>
        {
            var cmp = a.Frame.CompareTo(b.Frame);
            return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.Notification, b.Notification);
        });

        return new CastAnimNoteReport(fullPath, animName, anim.Framerate, anim.Looping, entries);
    }

    public static string FormatReport(CastAnimNoteReport report)
    {
        var sb = new StringBuilder();
        var fileName = Path.GetFileName(report.SourceFile);
        var displayName = string.IsNullOrWhiteSpace(report.AnimationName) ? "(unnamed)" : report.AnimationName;
        var fpsText = report.Framerate.ToString("0.##", CultureInfo.InvariantCulture);

        sb.AppendLine("============================================================");
        sb.AppendLine($"File: {fileName}");
        sb.AppendLine("============================================================");
        sb.AppendLine();
        sb.AppendLine($"Animation : {displayName}");
        sb.AppendLine($"Framerate : {fpsText} fps");
        sb.AppendLine($"Looping   : {(report.Looping ? "Yes" : "No")}");
        sb.AppendLine();
        sb.AppendLine("Frame                   Notification");
        sb.AppendLine("----------------------------------------");
        foreach (var entry in report.Entries)
            sb.AppendLine($"[{entry.Frame,-6}] {entry.Notification}");
        sb.AppendLine();
        sb.AppendLine($"Total notifications: {report.Entries.Count}");
        return sb.ToString();
    }

    public static string DumpFile(string castFilePath, string? outputDir = null)
    {
        var report = Read(castFilePath);
        var targetDir = string.IsNullOrWhiteSpace(outputDir)
            ? Path.GetDirectoryName(Path.GetFullPath(castFilePath))!
            : Path.GetFullPath(outputDir);
        Directory.CreateDirectory(targetDir);
        var outPath = Path.Combine(targetDir, $"{Path.GetFileNameWithoutExtension(castFilePath)}_notes.txt");
        File.WriteAllText(outPath, FormatReport(report), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return outPath;
    }

    public static CastAnimNoteDumpSummary DumpDirectory(string animationsDir, string? outputDir = null)
    {
        if (!Directory.Exists(animationsDir))
            throw new DirectoryNotFoundException($"Animations directory not found: {animationsDir}");

        var targetDir = string.IsNullOrWhiteSpace(outputDir)
            ? Path.GetFullPath(animationsDir)
            : Path.GetFullPath(outputDir);
        Directory.CreateDirectory(targetDir);

        var reports = new List<CastAnimNoteReport>();
        var files = new List<string>();
        int totalNotes = 0;
        int soundNotes = 0;
        int ikNotes = 0;
        int checkpointNotes = 0;

        foreach (var castPath in Directory.EnumerateFiles(animationsDir, "*.cast").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (!TryRead(castPath, out var report) || report is null) continue;
            reports.Add(report);
            var outPath = Path.Combine(targetDir, $"{Path.GetFileNameWithoutExtension(castPath)}_notes.txt");
            File.WriteAllText(outPath, FormatReport(report), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            files.Add(outPath);

            foreach (var entry in report.Entries)
            {
                totalNotes++;
                var n = entry.Notification;
                if (n.Contains("wfoly", StringComparison.OrdinalIgnoreCase)
                    || n.Contains("wpfoly", StringComparison.OrdinalIgnoreCase)
                    || n.StartsWith("ps_", StringComparison.OrdinalIgnoreCase)
                    || n.StartsWith("weap_", StringComparison.OrdinalIgnoreCase)
                    || n.StartsWith("vestgear_", StringComparison.OrdinalIgnoreCase))
                    soundNotes++;
                else if (n.StartsWith("ik_", StringComparison.OrdinalIgnoreCase))
                    ikNotes++;
                else if (n.Equals("reload checkpoint", StringComparison.OrdinalIgnoreCase))
                    checkpointNotes++;
            }
        }

        return new CastAnimNoteDumpSummary(reports, files, totalNotes, soundNotes, ikNotes, checkpointNotes);
    }
}
