using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace AlchemyStars.Engine;

public sealed record TauntEntrySpec(
    string Id,
    string DisplayName,
    string CastAnimPath,
    string HandMode = "left",
    bool Repeat = false,
    string? SoundPath = null);

public sealed record Taunt1pPackRequest(
    string PackId,
    string PackTitle,
    string Author,
    string SourceViewHandsCastPath,
    string TargetCArmsSmdPath,
    string WorkDir,
    string AddonOutputDir,
    IReadOnlyList<TauntEntrySpec> Entries);

public sealed record Taunt3pPackRequest(
    string PackId,
    string PackTitle,
    string CategoryTitle,
    string Author,
    string SourceBodyCastPath,
    string TargetValveBipedMdlPath,
    string WorkDir,
    string AddonOutputDir,
    IReadOnlyList<TauntEntrySpec> Entries);

public sealed record TauntPackBuildResult(
    IReadOnlyList<string> QcPaths,
    IReadOnlyList<string> LuaPaths,
    int ExportedCount,
    int SkippedCount);

/// <summary>
/// Builds complete split GMod taunt addons:
/// - 1P GCAL addon (c_arms SMD/QC + GCAL Lua with notetrack timings & console commands)
/// - 3P DynaBase + ActMod addon (60-bone ValveBiped SMD/QC + DynaBase register + pure return-table ActMod config)
/// </summary>
public static partial class TauntPackBuilder
{
    private const int MaxSequencesPerMdl = 160;

    [GeneratedRegex("[^a-z0-9_]")]
    private static partial Regex NonSlugChars();

    public static string SanitizeId(string raw)
    {
        var lower = raw.Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
        var clean = NonSlugChars().Replace(lower, "");
        while (clean.Contains("__", StringComparison.Ordinal))
            clean = clean.Replace("__", "_", StringComparison.Ordinal);
        return clean.Trim('_');
    }

    public static TauntPackBuildResult Build1pGcalPack(Taunt1pPackRequest request, Action<string>? log = null)
    {
        var srcRig = TauntRetargeter.CastRig.Load(request.SourceViewHandsCastPath);
        var tgtSkel = TauntSkeleton.LoadFromSmd(request.TargetCArmsSmdPath);

        Directory.CreateDirectory(request.WorkDir);
        Directory.CreateDirectory(request.AddonOutputDir);

        // Write eye-space reference SMD
        var refFrame = new (Vector3 Pos, Quaternion Rot)[tgtSkel.Nodes.Count];
        for (var i = 0; i < tgtSkel.Nodes.Count; i++)
        {
            refFrame[i] = i == 0
                ? (new Vector3(0f, 0f, -6f), tgtSkel.LocalRot[i])
                : (tgtSkel.LocalPos[i], tgtSkel.LocalRot[i]);
        }
        tgtSkel.WriteSmd(Path.Combine(request.WorkDir, "ref.smd"), [refFrame], includeDummyTriangles: true);

        var built = new List<(TauntEntrySpec Entry, string SeqName, string ModelRelPath, TauntClipTiming Timing)>();
        var skipped = 0;
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in request.Entries)
        {
            var id = SanitizeId(entry.Id);
            if (string.IsNullOrEmpty(id) || !seenIds.Add(id)) continue;
            if (!File.Exists(entry.CastAnimPath))
            {
                skipped++;
                continue;
            }

            try
            {
                var smdPath = Path.Combine(request.WorkDir, $"{id}.smd");
                var timing = TauntRetargeter.Retarget1pGesture(srcRig, tgtSkel, entry.CastAnimPath, smdPath, entry.HandMode);
                built.Add((entry with { Id = id }, id, "", timing));
            }
            catch (Exception ex)
            {
                log?.Invoke($"[1P skip] {id}: {ex.Message}");
                skipped++;
            }
        }

        // Partition into chunks of MaxSequencesPerMdl
        var qcPaths = new List<string>();
        var totalChunks = Math.Max(1, (built.Count + MaxSequencesPerMdl - 1) / MaxSequencesPerMdl);
        for (var chunk = 0; chunk < totalChunks; chunk++)
        {
            var slice = built.Skip(chunk * MaxSequencesPerMdl).Take(MaxSequencesPerMdl).ToList();
            var mdlStem = totalChunks == 1 ? $"c_{request.PackId}" : $"c_{request.PackId}_p{chunk + 1}";
            var mdlRel = $"{request.PackId}/{mdlStem}.mdl";

            for (var i = 0; i < slice.Count; i++)
            {
                var globalIdx = chunk * MaxSequencesPerMdl + i;
                built[globalIdx] = built[globalIdx] with { ModelRelPath = mdlRel };
            }

            var qc = new StringBuilder();
            qc.AppendLine($"$modelname \"{mdlRel}\"");
            qc.AppendLine("$cdmaterials \"\"");
            qc.AppendLine();
            foreach (var n in tgtSkel.Nodes)
                qc.AppendLine($"$bonemerge \"{n.Name}\"");
            qc.AppendLine();
            qc.AppendLine("$sequence \"idle\" \"ref.smd\" fps 30");
            foreach (var item in slice)
                qc.AppendLine(string.Create(CultureInfo.InvariantCulture, $"$sequence \"{item.SeqName}\" \"{item.SeqName}.smd\" fps {item.Timing.Framerate:0.##}"));

            var qcPath = Path.Combine(request.WorkDir, $"{mdlStem}.qc");
            File.WriteAllText(qcPath, qc.ToString(), new UTF8Encoding(false));
            qcPaths.Add(qcPath);
        }

        // Write GCAL Lua registration script
        var luaPath = Path.Combine(request.AddonOutputDir, "lua", "autorun", $"sh_{request.PackId}.lua");
        Directory.CreateDirectory(Path.GetDirectoryName(luaPath)!);
        var ns = ToLuaNamespace(request.PackId);

        var lua = new StringBuilder();
        lua.AppendLine("AddCSLuaFile()");
        lua.AppendLine();
        lua.AppendLine("if not CLIENT then return end");
        lua.AppendLine();
        lua.AppendLine($"{ns} = {ns} or {{}}");
        lua.AppendLine();
        lua.AppendLine("local GESTURES = {");
        foreach (var item in built)
        {
            var cmd = $"{request.PackId}_{item.SeqName}";
            lua.AppendLine("    {");
            lua.AppendLine($"        id = \"{item.SeqName}\",");
            lua.AppendLine($"        name = \"{EscapeLua(item.Entry.DisplayName)}\",");
            lua.AppendLine($"        cmd = \"{cmd}\",");
            lua.AppendLine($"        model = \"{item.ModelRelPath}\",");
            lua.AppendLine($"        sequence = \"{item.SeqName}\",");
            lua.AppendLine($"        hand = \"{item.Entry.HandMode}\",");
            lua.AppendLine(string.Create(CultureInfo.InvariantCulture, $"        duration = {item.Timing.DurationSeconds:0.####},"));
            lua.AppendLine(string.Create(CultureInfo.InvariantCulture, $"        ease_in_time = {item.Timing.EaseInSeconds:0.####},"));
            lua.AppendLine(string.Create(CultureInfo.InvariantCulture, $"        lerp_peak = {item.Timing.LerpPeakSeconds:0.####},"));
            lua.AppendLine(string.Create(CultureInfo.InvariantCulture, $"        ease_out_time = {item.Timing.EaseOutSeconds:0.####},"));
            if (!string.IsNullOrWhiteSpace(item.Entry.SoundPath))
                lua.AppendLine($"        sound = \"{EscapeLua(item.Entry.SoundPath)}\",");
            lua.AppendLine("    },");
        }
        lua.AppendLine("}");
        lua.AppendLine();
        lua.AppendLine($"function {ns}.RegisterAll()");
        lua.AppendLine("    if not GCAL or not GCAL.RegisterHandAnim then return false end");
        lua.AppendLine();
        lua.AppendLine("    for _, entry in ipairs(GESTURES) do");
        lua.AppendLine("        local cfg = {");
        lua.AppendLine("            model = entry.model,");
        lua.AppendLine("            sequence = entry.sequence,");
        lua.AppendLine("            speed = 1 / entry.duration,");
        lua.AppendLine("            lerp_peak = entry.lerp_peak,");
        lua.AppendLine("            ease_in_time = entry.ease_in_time,");
        lua.AppendLine("            ease_out_time = entry.ease_out_time,");
        lua.AppendLine("            easing_in = \"OutQuad\",");
        lua.AppendLine("            easing_out = \"OutQuad\",");
        lua.AppendLine("            loop = false,");
        lua.AppendLine($"            addon_name = \"{EscapeLua(request.PackTitle)}\",");
        lua.AppendLine("        }");
        lua.AppendLine("        if entry.sound then");
        lua.AppendLine("            cfg.sounds = { [entry.sound] = 0.05 }");
        lua.AppendLine("        end");
        lua.AppendLine("        GCAL:RegisterHandAnim(entry.id, entry.hand, cfg)");
        lua.AppendLine("    end");
        lua.AppendLine();
        lua.AppendLine("    return true");
        lua.AppendLine("end");
        lua.AppendLine();
        lua.AppendLine($"function {ns}.Play(id)");
        lua.AppendLine("    if not GCAL or not GCAL.Play then");
        lua.AppendLine($"        chat.AddText(Color(255, 100, 100), \"[{EscapeLua(request.PackTitle)}] \", color_white, \"GCAL is not loaded.\")");
        lua.AppendLine("        return");
        lua.AppendLine("    end");
        lua.AppendLine($"    if not GCAL:GetAnim(id) then {ns}.RegisterAll() end");
        lua.AppendLine("    GCAL:Play(id)");
        lua.AppendLine("end");
        lua.AppendLine();
        lua.AppendLine("for _, entry in ipairs(GESTURES) do");
        lua.AppendLine($"    concommand.Add(entry.cmd, function() {ns}.Play(entry.id) end)");
        lua.AppendLine("end");
        lua.AppendLine();
        lua.AppendLine($"concommand.Add(\"{request.PackId}_list\", function()");
        lua.AppendLine($"    print(\"[{EscapeLua(request.PackTitle)}] \" .. #GESTURES .. \" gestures registered:\")");
        lua.AppendLine("    for _, entry in ipairs(GESTURES) do");
        lua.AppendLine("        print(\"  \" .. entry.cmd .. \"  (\" .. entry.name .. \")\")");
        lua.AppendLine("    end");
        lua.AppendLine("end)");
        lua.AppendLine();
        lua.AppendLine($"hook.Add(\"InitPostEntity\", \"{ns}_Register\", function()");
        lua.AppendLine($"    {ns}.RegisterAll()");
        lua.AppendLine("end)");
        lua.AppendLine();
        lua.AppendLine($"{ns}.RegisterAll()");

        File.WriteAllText(luaPath, lua.ToString(), new UTF8Encoding(false));
        WriteAddonJson(request.AddonOutputDir, request.PackTitle, "effects");

        log?.Invoke($"[1P GCAL] Built {built.Count} gestures ({qcPaths.Count} QC), skipped {skipped}.");
        return new TauntPackBuildResult(qcPaths, [luaPath], built.Count, skipped);
    }

    public static TauntPackBuildResult Build3pActModPack(Taunt3pPackRequest request, Action<string>? log = null)
    {
        var srcRig = TauntRetargeter.CastRig.Load(request.SourceBodyCastPath);
        var tgtSkel = TauntSkeleton.LoadFromMdl(request.TargetValveBipedMdlPath);

        Directory.CreateDirectory(request.WorkDir);
        Directory.CreateDirectory(request.AddonOutputDir);

        var refFrame = new (Vector3 Pos, Quaternion Rot)[tgtSkel.Nodes.Count];
        for (var i = 0; i < tgtSkel.Nodes.Count; i++)
            refFrame[i] = (tgtSkel.LocalPos[i], tgtSkel.LocalRot[i]);
        tgtSkel.WriteSmd(Path.Combine(request.WorkDir, "ref.smd"), [refFrame], includeDummyTriangles: true);

        var built = new List<(TauntEntrySpec Entry, string SeqName, TauntClipTiming Timing)>();
        var skipped = 0;
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in request.Entries)
        {
            var id = SanitizeId(entry.Id);
            if (string.IsNullOrEmpty(id) || !seenIds.Add(id)) continue;
            if (!File.Exists(entry.CastAnimPath))
            {
                skipped++;
                continue;
            }

            try
            {
                var smdPath = Path.Combine(request.WorkDir, $"{id}.smd");
                var timing = TauntRetargeter.Retarget3pTaunt(srcRig, tgtSkel, entry.CastAnimPath, smdPath);
                built.Add((entry with { Id = id }, id, timing));
            }
            catch (Exception ex)
            {
                log?.Invoke($"[3P skip] {id}: {ex.Message}");
                skipped++;
            }
        }

        // Partition into chunks of MaxSequencesPerMdl
        var qcPaths = new List<string>();
        var mdlPaths = new List<string>();
        var totalChunks = Math.Max(1, (built.Count + MaxSequencesPerMdl - 1) / MaxSequencesPerMdl);
        for (var chunk = 0; chunk < totalChunks; chunk++)
        {
            var slice = built.Skip(chunk * MaxSequencesPerMdl).Take(MaxSequencesPerMdl).ToList();
            var mdlStem = totalChunks == 1 ? $"anm_{request.PackId}" : $"anm_{request.PackId}_p{chunk + 1}";
            var mdlRel = $"{request.PackId}/{mdlStem}.mdl";
            mdlPaths.Add($"models/{mdlRel}");

            var qc = new StringBuilder();
            qc.AppendLine($"$modelname \"{mdlRel}\"");
            qc.AppendLine("$cdmaterials \"\"");
            qc.AppendLine();
            foreach (var n in tgtSkel.Nodes)
                qc.AppendLine($"$bonemerge \"{n.Name}\"");
            qc.AppendLine();
            foreach (var item in slice)
            {
                var loopFlag = item.Entry.Repeat ? " loop" : "";
                qc.AppendLine(string.Create(CultureInfo.InvariantCulture, $"$sequence \"{item.SeqName}\" \"{item.SeqName}.smd\" fps {item.Timing.Framerate:0.##}{loopFlag}"));
            }

            var qcPath = Path.Combine(request.WorkDir, $"{mdlStem}.qc");
            File.WriteAllText(qcPath, qc.ToString(), new UTF8Encoding(false));
            qcPaths.Add(qcPath);
        }

        // 1. Write DynaBase register script
        var dynaLuaPath = Path.Combine(request.AddonOutputDir, "lua", "wos", "dynabase", "registers", $"{request.PackId}_register.lua");
        Directory.CreateDirectory(Path.GetDirectoryName(dynaLuaPath)!);
        var dyna = new StringBuilder();
        dyna.AppendLine("local MODELS = {");
        foreach (var mp in mdlPaths)
            dyna.AppendLine($"    \"{mp}\",");
        dyna.AppendLine("}");
        dyna.AppendLine();
        dyna.AppendLine($"hook.Add(\"InitLoadAnimations\", \"wOS.DynaBase.Register_{request.PackId}\", function()");
        dyna.AppendLine("    for i, mdl in ipairs(MODELS) do");
        dyna.AppendLine("        local suffix = #MODELS > 1 and (\" (Part \" .. i .. \")\") or \"\"");
        dyna.AppendLine("        wOS.DynaBase:RegisterSource({");
        dyna.AppendLine($"            Name = \"{EscapeLua(request.PackTitle)}\" .. suffix,");
        dyna.AppendLine("            Type = WOS_DYNABASE.EXTENSION,");
        dyna.AppendLine("            Shared = mdl,");
        dyna.AppendLine("        })");
        dyna.AppendLine("    end");
        dyna.AppendLine("end)");
        dyna.AppendLine();
        dyna.AppendLine($"hook.Add(\"PreLoadAnimations\", \"wOS.DynaBase.Mount_{request.PackId}\", function(gender)");
        dyna.AppendLine("    if gender ~= WOS_DYNABASE.SHARED then return end");
        dyna.AppendLine("    for _, mdl in ipairs(MODELS) do");
        dyna.AppendLine("        IncludeModel(mdl)");
        dyna.AppendLine("    end");
        dyna.AppendLine("end)");
        File.WriteAllText(dynaLuaPath, dyna.ToString(), new UTF8Encoding(false));

        // 2. Write ActMod pure return-table config (strictly compliant with IsLuaFileOnlyReturnTable!)
        var actLuaPath = Path.Combine(request.AddonOutputDir, "lua", "actmod", "am_animc", $"{request.PackId}.lua");
        Directory.CreateDirectory(Path.GetDirectoryName(actLuaPath)!);
        var author = string.IsNullOrWhiteSpace(request.Author) ? "Alchemy Stars" : request.Author;
        var act = new StringBuilder();
        act.AppendLine("return {");
        foreach (var item in built)
        {
            act.AppendLine($"    [\"{item.SeqName}\"] = {{");
            act.AppendLine("        Config = {");
            act.AppendLine($"            Name = \"{EscapeLua(item.Entry.DisplayName)}\",");
            act.AppendLine($"            Anim = \"{item.SeqName}\",");
            act.AppendLine($"            Repeat = {(item.Entry.Repeat ? "true" : "false")},");
            act.AppendLine("            CList = {");
            act.AppendLine($"                Title = \"{EscapeLua(request.CategoryTitle)}\",");
            act.AppendLine("            },");
            act.AppendLine("        },");
            if (!string.IsNullOrWhiteSpace(item.Entry.SoundPath))
            {
                act.AppendLine("        Sounds = {");
                act.AppendLine($"            Start = {{ Sound = \"{EscapeLua(item.Entry.SoundPath)}\", Delay = 0 }},");
                act.AppendLine("        },");
            }
            act.AppendLine("        About = {");
            act.AppendLine($"            Author = \"{EscapeLua(author)}\",");
            act.AppendLine("            Version = \"1.0\",");
            act.AppendLine("        },");
            act.AppendLine("    },");
        }
        act.AppendLine("}");
        File.WriteAllText(actLuaPath, act.ToString(), new UTF8Encoding(false));

        WriteAddonJson(request.AddonOutputDir, request.PackTitle, "effects");

        log?.Invoke($"[3P ActMod] Built {built.Count} taunts ({qcPaths.Count} QC), skipped {skipped}.");
        return new TauntPackBuildResult(qcPaths, [dynaLuaPath, actLuaPath], built.Count, skipped);
    }

    private static void WriteAddonJson(string addonDir, string title, string type)
    {
        var jsonPath = Path.Combine(addonDir, "addon.json");
        var json =
            $$"""
            {
              "title": "{{EscapeLua(title)}}",
              "type": "{{type}}",
              "tags": [ "fun", "roleplay" ],
              "ignore": []
            }
            """;
        File.WriteAllText(jsonPath, json, new UTF8Encoding(false));
    }

    private static string ToLuaNamespace(string packId)
    {
        var sb = new StringBuilder();
        foreach (var part in packId.Split('_', StringSplitOptions.RemoveEmptyEntries))
            sb.Append(char.ToUpperInvariant(part[0])).Append(part[1..]);
        return sb.Length > 0 ? sb.ToString() : "AlchemyTaunts";
    }

    private static string EscapeLua(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal)
        .Replace("\r", " ", StringComparison.Ordinal)
        .Replace("\n", " ", StringComparison.Ordinal);
}
