using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using SkiaSharp;

namespace AlchemyStars.Engine;

/// <summary>
/// Packages a complete standalone multiplayer GMod RC-8 addon:
/// - 3P RC-8 mech (Base Standard skin + dual shield + aim matrix), 1P cockpit arms, optional drop pod + panels
/// - Standalone VertexLitGeneric PBR materials using Iw7Rc8EnvMapTint matproxy
/// - Authentic RC-8 spawnmenu / weapon selection / killicon PNGs
/// - Source-ready 44100 Hz 16-bit PCM WAV audio + audio_data.lua (loop cue chunks only on explicit loops)
/// - addon.json
/// </summary>
public static class Rc8PackBuilder
{
    private const int TargetSampleRate = 44100;

    public static Iw7Rc8PackResult Build(Iw7Rc8PackRequest req, Action<string>? log = null)
    {
        Directory.CreateDirectory(req.WorkDir);
        Directory.CreateDirectory(req.AddonOutputDir);

        var mdlRes = Rc8ModelBuilder.BuildAll(req, log);

        var cdMats = $"models/{req.ModelFolder}/";
        var matDir = Path.Combine(req.AddonOutputDir, "materials", "models", req.ModelFolder.Replace('/', Path.DirectorySeparatorChar));
        var castFiles = new List<string>
        {
            req.BodyStandardCastPath,
            req.ShieldTopCastPath,
            req.ShieldBottomCastPath,
            req.ViewModelCastPath,
            req.CannonWmCastPath,
            req.CannonVmCastPath,
        };
        if (!string.IsNullOrWhiteSpace(req.DropPodCastPath) && File.Exists(req.DropPodCastPath))
            castFiles.Add(req.DropPodCastPath);
        if (req.DropPodPanelCastPaths is { Count: > 0 })
            castFiles.AddRange(req.DropPodPanelCastPaths.Where(File.Exists));

        if (Directory.Exists(matDir))
        {
            foreach (var stale in Directory.GetFiles(matDir, "*.vmt").Concat(Directory.GetFiles(matDir, "*.vtf")))
                File.Delete(stale);
        }

        var matLog = CodMaterialConverter.Convert(
            castFiles,
            matDir,
            cdMats,
            VmtEnvmapStyle.Cubemap,
            req.MaterialMaxSize,
            include: name => !name.Equals("stencil_outline", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("model_nodraw", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("cosmetic_suctioncup", StringComparison.OrdinalIgnoreCase));
        foreach (var line in matLog) log?.Invoke($"[mat] {line}");
        var matCount = RewriteStandaloneVmts(matDir, cdMats, log);
        matCount += WriteOpaqueShieldVmt(matDir, cdMats, log);

        BuildHudMaterials(req, log);
        BuildIcons(req, log);

        var audioLua = Path.Combine(req.AddonOutputDir, "lua", req.AddonId, "audio_data.lua");
        var soundCount = BuildAudio(req, audioLua, log);

        var addonJsonPath = Path.Combine(req.AddonOutputDir, "addon.json");
        var addonJson = $$"""
            {
              "title": "{{req.AddonTitle}}",
              "type": "weapon",
              "tags": [ "fun", "realism", "roleplay" ],
              "ignore": []
            }
            """;
        File.WriteAllText(addonJsonPath, addonJson.Replace("\r\n", "\n") + "\n", new UTF8Encoding(false));

        return new Iw7Rc8PackResult(
            mdlRes.QcPaths,
            mdlRes.MechDataLuaPath,
            audioLua,
            mdlRes.BodySeqCount,
            mdlRes.ViewSeqCount,
            matCount,
            soundCount);
    }

    private static int RewriteStandaloneVmts(string matDir, string cdMats, Action<string>? log)
    {
        if (!Directory.Exists(matDir)) return 0;
        var count = 0;

        foreach (var vmtPath in Directory.GetFiles(matDir, "*.vmt"))
        {
            var stem = Path.GetFileNameWithoutExtension(vmtPath).ToLowerInvariant();
            var texBase = cdMats.TrimEnd('/') + "/" + stem;
            var hasNorm = File.Exists(Path.Combine(matDir, stem + "_n.vtf"));
            var hasExp = File.Exists(Path.Combine(matDir, stem + "_e.vtf"));
            string vmt;

            if (stem.Contains("screen", StringComparison.OrdinalIgnoreCase))
            {
                vmt = $$"""
                    "VertexLitGeneric"
                    {
                        "$basetexture" "{{texBase}}_rgb"
                        "$translucent" "1"
                        "$nocull" "1"
                        "$alpha" "0.14"
                        "$color2" "[0.65 0.88 1.0]"
                        "$phong" "1"
                        "$phongboost" "1.2"
                        "$phongfresnelranges" "[0.4 0.7 1.0]"
                        "$envmap" "env_cubemap"
                        "$envmaptint" "[0.15 0.25 0.35]"
                    }
                    """;
            }
            else if (stem.Contains("glass", StringComparison.OrdinalIgnoreCase) || stem.Contains("kevlar", StringComparison.OrdinalIgnoreCase))
            {
                var normLine = hasNorm ? $"\n                        \"$bumpmap\" \"{texBase}_n\"" : "";
                vmt = $$"""
                    "VertexLitGeneric"
                    {
                        "$basetexture" "{{texBase}}_rgb"{{normLine}}
                        "$translucent" "1"
                        "$nocull" "1"
                        "$alpha" "0.20"
                        "$phong" "1"
                        "$phongboost" "2.2"
                        "$phongfresnelranges" "[0.5 0.75 1.0]"
                        "$envmap" "env_cubemap"
                        "$envmaptint" "[0.18 0.24 0.30]"
                    }
                    """;
            }
            else if (stem.Contains("alpha", StringComparison.OrdinalIgnoreCase) || stem.Contains("decal", StringComparison.OrdinalIgnoreCase))
            {
                var normLine = hasNorm ? $"\n                        \"$bumpmap\" \"{texBase}_n\"" : "";
                vmt = $$"""
                    "VertexLitGeneric"
                    {
                        "$basetexture" "{{texBase}}_rgb"{{normLine}}
                        "$alphatest" "1"
                        "$nocull" "1"
                        "$phong" "1"
                        "$phongboost" "1.0"
                    }
                    """;
            }
            else
            {
                var sb = new StringBuilder();
                sb.AppendLine("\"VertexLitGeneric\"");
                sb.AppendLine("{");
                sb.AppendLine($"    \"$basetexture\" \"{texBase}_rgb\"");
                if (hasNorm) sb.AppendLine($"    \"$bumpmap\" \"{texBase}_n\"");
                if (hasExp) sb.AppendLine($"    \"$phongexponenttexture\" \"{texBase}_e\"");
                sb.AppendLine();
                sb.AppendLine("    \"$phong\" \"1\"");
                sb.AppendLine("    \"$phongboost\" \"1\"");
                sb.AppendLine("    \"$phongalbedotint\" \"1\"");
                sb.AppendLine("    \"$phongalbedoboost\" \"8\"");
                sb.AppendLine("    \"$phongfresnelranges\" \"[0.8 0.2 0]\"");
                sb.AppendLine();
                sb.AppendLine("    \"$rimlight\" \"1\"");
                sb.AppendLine("    \"$rimlightexponent\" \"80\"");
                sb.AppendLine("    \"$rimmask\" \"1\"");
                sb.AppendLine("    \"$rimlightboost\" \"0.5\"");
                sb.AppendLine();
                sb.AppendLine("    \"$normalmapalphaenvmapmask\" \"1\"");
                sb.AppendLine("    \"$envmap\" \"env_cubemap\"");
                sb.AppendLine("    \"$envmaptint\" \"[0.45 0.45 0.5]\"");
                sb.AppendLine();
                sb.AppendLine("    \"Proxies\"");
                sb.AppendLine("    {");
                sb.AppendLine("        \"Iw7Rc8EnvMapTint\"");
                sb.AppendLine("        {");
                sb.AppendLine("            \"min\" \"0\"");
                sb.AppendLine("            \"max\" \"0.55\"");
                sb.AppendLine("            \"color\" \"[0.85 0.90 0.98]\"");
                sb.AppendLine("        }");
                sb.AppendLine("    }");
                sb.AppendLine("}");
                vmt = sb.ToString();
            }

            File.WriteAllText(vmtPath, vmt.Replace("\r\n", "\n").TrimEnd() + "\n", new UTF8Encoding(false));
            count++;
        }

        log?.Invoke($"[mat] Rewrote {count} standalone VMT(s) in {matDir}");
        return count;
    }

    private static int WriteOpaqueShieldVmt(string matDir, string cdMats, Action<string>? log)
    {
        var texBase = cdMats.TrimEnd('/') + "/weapon_retract_shield_kevlar";
        if (!File.Exists(Path.Combine(matDir, "weapon_retract_shield_kevlar_rgb.vtf")))
        {
            log?.Invoke("[mat] SKIP weapon_retract_shield_kevlar_mp (missing kevlar_rgb.vtf)");
            return 0;
        }
        var hasNorm = File.Exists(Path.Combine(matDir, "weapon_retract_shield_kevlar_n.vtf"));
        var sb = new StringBuilder();
        sb.AppendLine("\"VertexLitGeneric\"");
        sb.AppendLine("{");
        sb.AppendLine($"    \"$basetexture\" \"{texBase}_rgb\"");
        if (hasNorm) sb.AppendLine($"    \"$bumpmap\" \"{texBase}_n\"");
        sb.AppendLine("    \"$nocull\" \"1\"");
        sb.AppendLine("    \"$phong\" \"1\"");
        sb.AppendLine("    \"$phongboost\" \"1.6\"");
        sb.AppendLine("    \"$phongexponent\" \"24\"");
        sb.AppendLine("    \"$phongfresnelranges\" \"[0.4 0.7 1.0]\"");
        sb.AppendLine("    \"$envmap\" \"env_cubemap\"");
        sb.AppendLine("    \"$envmaptint\" \"[0.22 0.26 0.30]\"");
        sb.AppendLine("}");
        File.WriteAllText(Path.Combine(matDir, "weapon_retract_shield_kevlar_mp.vmt"), sb.ToString().Replace("\r\n", "\n"), new UTF8Encoding(false));
        log?.Invoke("[mat] Wrote opaque 3P shield VMT weapon_retract_shield_kevlar_mp.vmt");
        return 1;
    }

    private static void BuildHudMaterials(Iw7Rc8PackRequest req, Action<string>? log)
    {
        if (string.IsNullOrWhiteSpace(req.HudImagesDir) || !Directory.Exists(req.HudImagesDir)) return;

        var hudDir = Path.Combine(req.AddonOutputDir, "materials", "vgui", req.AddonId, "hud");
        Directory.CreateDirectory(hudDir);

        (string Name, int MaxSize, bool Additive, bool ConvertDarken)[] sprites =
        [
            ("hud_robot_hack_bottom_meter", 2048, true, false),
            ("hud_robot_hack_top_meter", 1024, true, false),
            ("hud_robot_hack_side_bracket", 1024, true, false),
            ("hud_robot_hack_crosshair_line", 1024, true, false),
            ("hud_robot_hack_crosshair_line_vert", 512, true, false),
            ("hud_robot_hack_top_right_meter", 512, true, false),
            ("hud_robot_hack_bottom_right_meter", 512, true, false),
            ("hud_robot_hack_lines_middle", 1024, true, false),
            ("hud_ability_frame_outer_circle", 256, true, false),
            ("hud_ability_frame_spin", 256, true, false),
            ("hud_rt_circle_spin", 256, true, false),
            ("hud_robot_hack_arc_vignette_opache", 1024, false, false),
            ("hud_glitch_robot", 1024, false, false),
            ("hud_pixel_grid_glitch", 1024, false, false),
            ("hud_icon_c8_destruct", 256, false, false),
            ("hud_scorestreak_edge_darken", 1024, false, true),
        ];

        var built = 0;
        foreach (var (name, maxSize, additive, convertDarken) in sprites)
        {
            var srcPng = Path.Combine(req.HudImagesDir, name + ".png");
            if (!File.Exists(srcPng))
            {
                log?.Invoke($"[hud] SKIP missing: {srcPng}");
                continue;
            }

            var dstVtf = Path.Combine(hudDir, name + ".vtf");
            var dstVmt = Path.Combine(hudDir, name + ".vmt");
            if (convertDarken)
            {
                var tmpPng = Path.Combine(req.WorkDir, name + "_alpha.png");
                using (var srcBmp = SKBitmap.Decode(srcPng))
                using (var outBmp = new SKBitmap(new SKImageInfo(srcBmp.Width, srcBmp.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul)))
                {
                    for (var y = 0; y < srcBmp.Height; y++)
                    {
                        for (var x = 0; x < srcBmp.Width; x++)
                        {
                            var px = srcBmp.GetPixel(x, y);
                            var lum = (int)Math.Clamp(Math.Round(px.Red * 0.2126 + px.Green * 0.7152 + px.Blue * 0.0722), 0, 255);
                            outBmp.SetPixel(x, y, new SKColor(0, 0, 0, (byte)(255 - lum)));
                        }
                    }
                    using var img = SKImage.FromBitmap(outBmp);
                    using var data = img.Encode(SKEncodedImageFormat.Png, 100);
                    using var fs = File.Create(tmpPng);
                    data.SaveTo(fs);
                }
                CodMaterialConverter.WriteReticleVtf(tmpPng, dstVtf, maxSize, padToSquare: false);
            }
            else
            {
                CodMaterialConverter.WriteReticleVtf(srcPng, dstVtf, maxSize, padToSquare: false);
            }

            var blendLine = additive ? "    \"$additive\" \"1\"" : "    \"$translucent\" \"1\"";
            var vmt = $$"""
                "UnlitGeneric"
                {
                    "$basetexture" "vgui/{{req.AddonId}}/hud/{{name}}"
                {{blendLine}}
                    "$vertexcolor" "1"
                    "$vertexalpha" "1"
                    "$ignorez" "1"
                    "$nocull" "1"
                }
                """;
            File.WriteAllText(dstVmt, vmt.Replace("\r\n", "\n").TrimEnd() + "\n", new UTF8Encoding(false));
            built++;
        }

        log?.Invoke($"[hud] Built {built} official IW7 HUD VMT/VTF sprite(s) -> {hudDir}");
    }

    private static void BuildIcons(Iw7Rc8PackRequest req, Action<string>? log)
    {
        var mechIcon = Path.Combine(req.AddonOutputDir, "materials", "entities", "iw7_rc8_mech.png");
        var remIcon = Path.Combine(req.AddonOutputDir, "materials", "entities", "iw7_rc8_remote.png");
        var selIcon = Path.Combine(req.AddonOutputDir, "materials", "vgui", req.AddonId, "selection.png");
        var killIcon = Path.Combine(req.AddonOutputDir, "materials", "vgui", req.AddonId, "killicon.png");
        Directory.CreateDirectory(Path.GetDirectoryName(mechIcon)!);
        Directory.CreateDirectory(Path.GetDirectoryName(selIcon)!);

        using var spawnBmp = !string.IsNullOrWhiteSpace(req.SpawnIconPngPath) && File.Exists(req.SpawnIconPngPath)
            ? SKBitmap.Decode(req.SpawnIconPngPath)
            : null;
        using var killBmp = !string.IsNullOrWhiteSpace(req.KillIconPngPath) && File.Exists(req.KillIconPngPath)
            ? SKBitmap.Decode(req.KillIconPngPath)
            : null;

        if (killBmp is not null)
            CodMaterialConverter.WriteIconPng(req.KillIconPngPath!, killIcon, 256, 256);

        void WriteBadge(string outPath, string label, SKColor accent, SKBitmap? icon)
        {
            using var surf = SKSurface.Create(new SKImageInfo(512, 512, SKColorType.Rgba8888, SKAlphaType.Premul));
            var c = surf.Canvas;
            c.Clear(SKColors.Transparent);
            using var bgPaint = new SKPaint
            {
                IsAntialias = true,
                Shader = SKShader.CreateLinearGradient(
                    new SKPoint(0, 0), new SKPoint(512, 512),
                    [new SKColor(22, 30, 42, 245), new SKColor(10, 14, 22, 252)],
                    SKShaderTileMode.Clamp),
            };
            using var borderPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 8,
                Color = accent,
            };
            var rr = new SKRoundRect(new SKRect(16, 16, 496, 496), 28, 28);
            c.DrawRoundRect(rr, bgPaint);
            c.DrawRoundRect(rr, borderPaint);

            using var glowPaint = new SKPaint
            {
                IsAntialias = true,
                Shader = SKShader.CreateRadialGradient(
                    new SKPoint(256, 236), 170,
                    [new SKColor(accent.Red, accent.Green, accent.Blue, 110), new SKColor(accent.Red, accent.Green, accent.Blue, 0)],
                    SKShaderTileMode.Clamp),
            };
            c.DrawCircle(256, 236, 170, glowPaint);

            if (icon is not null)
            {
                using var tint = new SKPaint { IsAntialias = true };
                c.DrawBitmap(icon, new SKRect(102, 68, 410, 376), tint);
            }

            using var font = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), 42);
            using var textPaint = new SKPaint { IsAntialias = true, Color = accent };
            c.DrawText(label, 256, 434, SKTextAlign.Center, font, textPaint);

            using var img = surf.Snapshot();
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            using var fs = File.Create(outPath);
            data.SaveTo(fs);
        }

        WriteBadge(mechIcon, "RC-8 MECH", new SKColor(82, 200, 255, 240), spawnBmp ?? killBmp);
        WriteBadge(remIcon, "RC-8 REMOTE", new SKColor(255, 174, 66, 240), killBmp ?? spawnBmp);

        using (var surf = SKSurface.Create(new SKImageInfo(512, 256, SKColorType.Rgba8888, SKAlphaType.Premul)))
        {
            var c = surf.Canvas;
            c.Clear(SKColors.Transparent);
            using var glowPaint = new SKPaint
            {
                IsAntialias = true,
                Shader = SKShader.CreateRadialGradient(
                    new SKPoint(256, 128), 115,
                    [new SKColor(82, 200, 255, 125), new SKColor(82, 200, 255, 0)],
                    SKShaderTileMode.Clamp),
            };
            c.DrawCircle(256, 128, 115, glowPaint);
            var icon = killBmp ?? spawnBmp;
            if (icon is not null)
            {
                using var tint = new SKPaint { IsAntialias = true };
                c.DrawBitmap(icon, new SKRect(156, 28, 356, 228), tint);
            }
            using var img = surf.Snapshot();
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            using var fs = File.Create(selIcon);
            data.SaveTo(fs);
        }

        log?.Invoke("[icons] Generated mech, remote, selection, and killicon PNGs.");
    }

    private static int BuildAudio(Iw7Rc8PackRequest req, string audioLuaPath, Action<string>? log)
    {
        var outSoundDir = Path.Combine(req.AddonOutputDir, "sound", req.AddonId);
        if (Directory.Exists(outSoundDir))
        {
            foreach (var staleWav in Directory.GetFiles(outSoundDir, "*.wav"))
                File.Delete(staleWav);
        }
        Directory.CreateDirectory(outSoundDir);
        Directory.CreateDirectory(Path.GetDirectoryName(audioLuaPath)!);

        var grouped = new Dictionary<string, List<(string RelPath, float Seconds, float Lead)>>(StringComparer.OrdinalIgnoreCase);
        var count = 0;

        foreach (var entry in req.Sounds)
        {
            if (!File.Exists(entry.SourceWavPath))
            {
                log?.Invoke($"[audio] SKIP missing: {entry.SourceWavPath}");
                continue;
            }

            var (samples, channels, srcRate) = ReadPcm16Wav(entry.SourceWavPath);
            if (samples.Length == 0) continue;

            var pcm44 = srcRate == TargetSampleRate ? samples : ResamplePcm16(samples, channels, srcRate, TargetSampleRate);
            var leadSec = 0f;
            if (entry.TrimSilence)
            {
                var (trimmed, leadSamples) = TrimLeadingSilence(pcm44, channels, TargetSampleRate);
                pcm44 = trimmed;
                leadSec = (float)leadSamples / TargetSampleRate;
            }

            var dstPath = Path.Combine(outSoundDir, entry.OutputFileName);
            WritePcm16Wav(dstPath, pcm44, channels, TargetSampleRate, addLoopCue: entry.LoopCue);

            var duration = (float)(pcm44.Length / Math.Max(1, channels)) / TargetSampleRate;
            var rel = $"{req.AddonId}/{entry.OutputFileName}".Replace('\\', '/');
            if (!grouped.TryGetValue(entry.Key, out var list))
            {
                list = [];
                grouped[entry.Key] = list;
            }
            list.Add((rel, duration, leadSec));
            count++;
        }

        var sb = new StringBuilder();
        sb.AppendLine("-- GENERATED by AlchemyStars Rc8PackBuilder. Do not edit by hand.");
        sb.AppendLine("-- key = { { path, seconds, lead }, ... }");
        sb.AppendLine("return {");
        foreach (var (key, list) in grouped)
        {
            sb.AppendLine($"    {key} = {{");
            foreach (var (rel, sec, lead) in list)
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"        {{ \"{rel}\", {sec:0.####}, {lead:0.####} }},"));
            sb.AppendLine("    },");
        }
        sb.AppendLine("}");
        File.WriteAllText(audioLuaPath, sb.ToString(), new UTF8Encoding(false));
        log?.Invoke($"[audio] Wrote {count} Source-ready 44100Hz 16-bit PCM WAVs.");
        return count;
    }

    private static (short[] Samples, int Channels, int SampleRate) ReadPcm16Wav(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 44 || Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF" || Encoding.ASCII.GetString(bytes, 8, 4) != "WAVE")
            throw new InvalidDataException($"Not a valid WAV file: {path}");

        var pos = 12;
        var channels = 1;
        var sampleRate = 44100;
        var bitsPerSample = 16;
        ReadOnlySpan<byte> pcmData = default;

        while (pos + 8 <= bytes.Length)
        {
            var chunkId = Encoding.ASCII.GetString(bytes, pos, 4);
            var chunkSize = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(pos + 4, 4));
            var dataStart = pos + 8;
            if (chunkId == "fmt " && chunkSize >= 16)
            {
                var fmt = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(dataStart, 2));
                if (fmt != 1) throw new NotSupportedException($"Only PCM WAV supported in {path} (got format {fmt}).");
                channels = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(dataStart + 2, 2));
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(dataStart + 4, 4));
                bitsPerSample = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(dataStart + 14, 2));
            }
            else if (chunkId == "data")
            {
                var safeLen = Math.Min(chunkSize, bytes.Length - dataStart);
                pcmData = bytes.AsSpan(dataStart, Math.Max(0, safeLen));
                break;
            }
            pos = dataStart + chunkSize + (chunkSize & 1);
        }

        if (bitsPerSample != 16)
            throw new NotSupportedException($"Expected 16-bit PCM WAV in {path}, got {bitsPerSample}-bit.");

        var sampleCount = pcmData.Length / 2;
        var samples = new short[sampleCount];
        for (var i = 0; i < sampleCount; i++)
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(pcmData.Slice(i * 2, 2));
        return (samples, channels, sampleRate);
    }

    private static short[] ResamplePcm16(short[] src, int channels, int srcRate, int dstRate)
    {
        var srcFrames = src.Length / channels;
        var dstFrames = Math.Max(1, (int)Math.Round((double)srcFrames * dstRate / srcRate));
        var dst = new short[dstFrames * channels];
        var ratio = (double)(srcFrames - 1) / Math.Max(1, dstFrames - 1);

        for (var i = 0; i < dstFrames; i++)
        {
            var pos = i * ratio;
            var lo = (int)pos;
            var hi = Math.Min(lo + 1, srcFrames - 1);
            var frac = pos - lo;
            for (var c = 0; c < channels; c++)
            {
                var v = src[lo * channels + c] * (1.0 - frac) + src[hi * channels + c] * frac;
                dst[i * channels + c] = (short)Math.Clamp(Math.Round(v), short.MinValue, short.MaxValue);
            }
        }
        return dst;
    }

    private static (short[] Trimmed, int LeadFrames) TrimLeadingSilence(short[] pcm, int channels, int sampleRate)
    {
        var totalFrames = pcm.Length / channels;
        const int Threshold = 180;
        var firstLoud = 0;
        while (firstLoud < totalFrames)
        {
            var loud = false;
            for (var c = 0; c < channels; c++)
            {
                if (Math.Abs(pcm[firstLoud * channels + c]) >= Threshold) { loud = true; break; }
            }
            if (loud) break;
            firstLoud++;
        }

        var keepFrom = Math.Max(0, firstLoud - sampleRate / 100);
        if (keepFrom == 0 || totalFrames - keepFrom < sampleRate / 20)
            return (pcm, 0);

        var outLen = (totalFrames - keepFrom) * channels;
        var trimmed = new short[outLen];
        Array.Copy(pcm, keepFrom * channels, trimmed, 0, outLen);
        return (trimmed, keepFrom);
    }

    private static void WritePcm16Wav(string path, short[] samples, int channels, int sampleRate, bool addLoopCue = false)
    {
        var byteLen = samples.Length * 2;
        var extraBytes = addLoopCue ? 36 : 0;
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs, Encoding.ASCII);
        bw.Write("RIFF"u8);
        bw.Write(36 + byteLen + extraBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * 2);
        bw.Write((short)(channels * 2));
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(byteLen);
        foreach (var s in samples) bw.Write(s);
        if (addLoopCue)
        {
            bw.Write("cue "u8);
            bw.Write(28);
            bw.Write(1);
            bw.Write(0);
            bw.Write(0);
            bw.Write("data"u8);
            bw.Write(0);
            bw.Write(0);
            bw.Write(0);
        }
    }
}
