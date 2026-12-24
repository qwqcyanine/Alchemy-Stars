using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using SkiaSharp;

namespace AlchemyStars.Engine;

/// <summary>
/// Packages a complete standalone GMod shield addon:
/// - Retargeted 1P/WM/3P QCs & tpp_data.lua (via ShieldRetargeter)
/// - Standalone VertexLitGeneric PBR materials using our own Iw7BullChargeEnvMapTint matproxy
/// - Spawnmenu / selection / killicon PNGs composited from the authentic IW7 icon
/// - Source-compatible 44100 Hz 16-bit PCM WAV audio + audio_data.lua
/// - addon.json
/// </summary>
public static class ShieldPackBuilder
{
    private const int TargetSampleRate = 44100;

    public static Iw7ShieldPackResult Build(Iw7ShieldPackRequest req, Action<string>? log = null)
    {
        Directory.CreateDirectory(req.WorkDir);
        Directory.CreateDirectory(req.AddonOutputDir);

        // 1. Retarget 1P, WM, 3P Male & Female + emit tpp_data.lua
        var retarget = ShieldRetargeter.BuildAll(req, log);

        // 2. Convert shield materials (standalone VertexLitGeneric + Iw7BullChargeEnvMapTint, zero CW2.5/MWB dependency)
        var cdMats = $"models/{req.ModelFolder}/";
        var matDir = Path.Combine(req.AddonOutputDir, "materials", "models", req.ModelFolder.Replace('/', Path.DirectorySeparatorChar));
        var castFiles = new[] { req.ViewShieldCastPath, req.WorldShieldCastPath };
        var matLog = CodMaterialConverter.Convert(
            castFiles,
            matDir,
            cdMats,
            VmtEnvmapStyle.Cubemap,
            req.MaterialMaxSize,
            include: name => !name.Equals("stencil_outline", StringComparison.OrdinalIgnoreCase));

        foreach (var line in matLog) log?.Invoke($"[mat] {line}");
        var matCount = RewriteStandaloneVmts(matDir, cdMats, log);

        // 3. Generate icons (killicon, spawnmenu entity icon, HUD weapon selection band)
        BuildIcons(req, log);

        // 4. Resample & verify WAV audio -> sound/<shieldId>/ + lua/<shieldId>/audio_data.lua
        var audioLua = Path.Combine(req.AddonOutputDir, "lua", req.ShieldId, "audio_data.lua");
        var soundCount = BuildAudio(req, audioLua, log);

        // 5. addon.json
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

        return new Iw7ShieldPackResult(
            retarget.QcPaths,
            retarget.TppDataLuaPath,
            audioLua,
            retarget.ViewSeqCount,
            retarget.BodySeqCount,
            soundCount,
            matCount);
    }

    private static int RewriteStandaloneVmts(string matDir, string cdMats, Action<string>? log)
    {
        if (!Directory.Exists(matDir)) return 0;
        var count = 0;

        foreach (var vmtPath in Directory.GetFiles(matDir, "*.vmt"))
        {
            var stem = Path.GetFileNameWithoutExtension(vmtPath).ToLowerInvariant();
            var texBase = cdMats.TrimEnd('/') + "/" + stem;
            string vmt;

            if (stem.Contains("screen", StringComparison.OrdinalIgnoreCase))
            {
                // Hexagonal armored digital visor — semi-transparent so the player sees clearly through it in 1P!
                vmt = $$"""
                    "VertexLitGeneric"
                    {
                        "$basetexture" "{{texBase}}_rgb"
                        "$translucent" "1"
                        "$nocull" "1"
                        "$alpha" "0.32"
                        "$color2" "[0.65 0.88 1.0]"
                        "$phong" "1"
                        "$phongboost" "1.2"
                        "$phongfresnelranges" "[0.4 0.7 1.0]"
                        "$envmap" "env_cubemap"
                        "$envmaptint" "[0.15 0.25 0.35]"
                    }
                    """;
            }
            else if (stem.Contains("glass", StringComparison.OrdinalIgnoreCase))
            {
                var hasNorm = File.Exists(Path.Combine(matDir, stem + "_n.vtf"));
                var normLine = hasNorm ? $"\n                        \"$bumpmap\" \"{texBase}_n\"" : "";
                vmt = $$"""
                    "VertexLitGeneric"
                    {
                        "$basetexture" "{{texBase}}_rgb"{{normLine}}
                        "$translucent" "1"
                        "$nocull" "1"
                        "$alpha" "0.28"
                        "$phong" "1"
                        "$phongboost" "2.0"
                        "$phongfresnelranges" "[0.5 0.75 1.0]"
                        "$envmap" "env_cubemap"
                        "$envmaptint" "[0.2 0.25 0.3]"
                    }
                    """;
            }
            else
            {
                // Deliberately omit $color2 / $blendtintbybasealpha to avoid black surfaces on constant-alpha textures.
                var hasExp = File.Exists(Path.Combine(matDir, stem + "_e.vtf"));
                var hasNorm = File.Exists(Path.Combine(matDir, stem + "_n.vtf"));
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
                sb.AppendLine("        \"Iw7BullChargeEnvMapTint\"");
                sb.AppendLine("        {");
                sb.AppendLine("            \"min\" \"0\"");
                sb.AppendLine("            \"max\" \"0.55\"");
                sb.AppendLine("            \"color\" \"[0.85 0.88 0.95]\"");
                sb.AppendLine("        }");
                sb.AppendLine("    }");
                sb.AppendLine("}");
                vmt = sb.ToString();
            }

            File.WriteAllText(vmtPath, vmt.Replace("\r\n", "\n").TrimEnd() + "\n", new UTF8Encoding(false));
            count++;
        }

        // Write nodraw stencil_outline placeholder VMT in case anything references it.
        log?.Invoke($"[mat] Rewrote {count} standalone VMT(s) in {matDir}");
        return count;
    }

    private static void BuildIcons(Iw7ShieldPackRequest req, Action<string>? log)
    {
        var entIconPath = Path.Combine(req.AddonOutputDir, "materials", "entities", $"{req.ShieldId}.png");
        var selIconPath = Path.Combine(req.AddonOutputDir, "materials", "vgui", req.ShieldId, "selection.png");
        var killIconPath = Path.Combine(req.AddonOutputDir, "materials", "vgui", req.ShieldId, "killicon.png");
        Directory.CreateDirectory(Path.GetDirectoryName(entIconPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(selIconPath)!);

        using var srcBmp = !string.IsNullOrWhiteSpace(req.KillIconPngPath) && File.Exists(req.KillIconPngPath)
            ? SKBitmap.Decode(req.KillIconPngPath)
            : null;

        // 1. Killicon (256x256 clean white silhouette)
        if (srcBmp is not null)
        {
            CodMaterialConverter.WriteIconPng(req.KillIconPngPath!, killIconPath, 256, 256);
        }

        // 2. Spawnmenu icon (512x512 crisp IW7 Bull Charge amber/steel badge)
        using (var surf = SKSurface.Create(new SKImageInfo(512, 512, SKColorType.Rgba8888, SKAlphaType.Premul)))
        {
            var c = surf.Canvas;
            c.Clear(SKColors.Transparent);
            using var bgPaint = new SKPaint
            {
                IsAntialias = true,
                Shader = SKShader.CreateLinearGradient(
                    new SKPoint(0, 0), new SKPoint(512, 512),
                    [new SKColor(28, 34, 44, 245), new SKColor(14, 18, 26, 250)],
                    SKShaderTileMode.Clamp),
            };
            using var borderPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 8,
                Color = new SKColor(255, 164, 48, 235),
            };
            var rr = new SKRoundRect(new SKRect(16, 16, 496, 496), 28, 28);
            c.DrawRoundRect(rr, bgPaint);
            c.DrawRoundRect(rr, borderPaint);

            using var glowPaint = new SKPaint
            {
                IsAntialias = true,
                Shader = SKShader.CreateRadialGradient(
                    new SKPoint(256, 240), 170,
                    [new SKColor(255, 150, 30, 110), new SKColor(255, 150, 30, 0)],
                    SKShaderTileMode.Clamp),
            };
            c.DrawCircle(256, 240, 170, glowPaint);

            if (srcBmp is not null)
            {
                using var tint = new SKPaint
                {
                    IsAntialias = true,
                    ColorFilter = SKColorFilter.CreateBlendMode(new SKColor(255, 245, 225, 255), SKBlendMode.Modulate),
                };
                c.DrawBitmap(srcBmp, new SKRect(108, 72, 404, 368), tint);
            }

            using var font = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), 42);
            using var textPaint = new SKPaint { IsAntialias = true, Color = new SKColor(255, 198, 108, 255) };
            c.DrawText("BULL CHARGE", 256, 434, SKTextAlign.Center, font, textPaint);

            using var img = surf.Snapshot();
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            using var fs = File.Create(entIconPath);
            data.SaveTo(fs);
        }

        // 3. Weapon selection band (512x256 wide HUD icon)
        using (var surf = SKSurface.Create(new SKImageInfo(512, 256, SKColorType.Rgba8888, SKAlphaType.Premul)))
        {
            var c = surf.Canvas;
            c.Clear(SKColors.Transparent);
            if (srcBmp is not null)
            {
                using var glowPaint = new SKPaint
                {
                    IsAntialias = true,
                    Shader = SKShader.CreateRadialGradient(
                        new SKPoint(256, 128), 115,
                        [new SKColor(255, 150, 30, 130), new SKColor(255, 150, 30, 0)],
                        SKShaderTileMode.Clamp),
                };
                c.DrawCircle(256, 128, 115, glowPaint);
                using var tint = new SKPaint { IsAntialias = true };
                c.DrawBitmap(srcBmp, new SKRect(156, 28, 356, 228), tint);
            }
            using var img = surf.Snapshot();
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            using var fs = File.Create(selIconPath);
            data.SaveTo(fs);
        }

        log?.Invoke("[icons] Generated entity, selection, and killicon PNGs.");
    }

    private static int BuildAudio(Iw7ShieldPackRequest req, string audioLuaPath, Action<string>? log)
    {
        var outSoundDir = Path.Combine(req.AddonOutputDir, "sound", req.ShieldId);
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

            // Resample to Source-compatible 44100 Hz if needed (e.g. 48000 Hz / 36000 Hz).
            var pcm44 = srcRate == TargetSampleRate ? samples : ResamplePcm16(samples, channels, srcRate, TargetSampleRate);
            var leadSec = 0f;
            if (entry.TrimSilence)
            {
                var (trimmed, leadSamples) = TrimLeadingSilence(pcm44, channels, TargetSampleRate);
                pcm44 = trimmed;
                leadSec = (float)leadSamples / TargetSampleRate;
            }

            var dstPath = Path.Combine(outSoundDir, entry.OutputFileName);
            WritePcm16Wav(dstPath, pcm44, channels, TargetSampleRate, addLoopCue: entry.Key.Equals("charge_hum", StringComparison.OrdinalIgnoreCase));

            var duration = (float)(pcm44.Length / Math.Max(1, channels)) / TargetSampleRate;
            var rel = $"{req.ShieldId}/{entry.OutputFileName}".Replace('\\', '/');
            if (!grouped.TryGetValue(entry.Key, out var list))
            {
                list = [];
                grouped[entry.Key] = list;
            }
            list.Add((rel, duration, leadSec));
            count++;
        }

        var sb = new StringBuilder();
        sb.AppendLine("-- GENERATED by AlchemyStars ShieldPackBuilder. Do not edit by hand.");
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
        const int Threshold = 180; // ~ -45 dBFS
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

        // Keep at least 10 ms pre-roll so attacks never click; do not trim if almost the whole clip is quiet.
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
