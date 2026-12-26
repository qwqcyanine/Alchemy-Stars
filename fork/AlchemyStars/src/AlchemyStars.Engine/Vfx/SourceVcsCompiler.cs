using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace AlchemyStars.Engine;

/// <summary>
/// Pure-C# HLSL -> Valve Compiled Shader (VCS v6) compiler backed by Windows <c>d3dcompiler_47.dll</c>.
/// Matches the uncompressed VCS v6 container written by <c>blueshank-gh/pixshade-labs</c> and loaded by
/// Garry's Mod <c>screenspace_general</c> (<c>meetric1/gmod_shader_guide</c>).
/// </summary>
public static unsafe class SourceVcsCompiler
{
    private const uint D3DCompilePackMatrixRowMajor = 1u << 3;
    private const uint D3DCompileOptimizationLevel3 = 1u << 15;
    private const uint VcsVersion = 6u;
    private const uint VcsSentinel = 0xFFFFFFFFu;
    private const uint VcsUncompressedBlock = 0x80000000u;

    [DllImport("d3dcompiler_47.dll", ExactSpelling = true)]
    private static extern int D3DCompile(
        byte* pSrcData,
        nuint srcDataSize,
        byte* pSourceName,
        nint pDefines,
        nint pInclude,
        byte* pEntrypoint,
        byte* pTarget,
        uint flags1,
        uint flags2,
        out nint ppCode,
        out nint ppErrorMsgs);

    [DllImport("d3dcompiler_47.dll", ExactSpelling = true)]
    private static extern int D3DDisassemble(
        byte* pSrcData,
        nuint srcDataSize,
        uint flags,
        byte* szComments,
        out nint ppDisassembly);

    private static ReadOnlySpan<byte> ReadBlob(nint blob)
    {
        var vtbl = *(nint**)blob;
        var getPtr = (delegate* unmanaged[Stdcall]<nint, nint>)vtbl[3];
        var getSize = (delegate* unmanaged[Stdcall]<nint, nuint>)vtbl[4];
        var ptr = getPtr(blob);
        var size = (int)getSize(blob);
        return ptr == 0 || size <= 0 ? ReadOnlySpan<byte>.Empty : new ReadOnlySpan<byte>((void*)ptr, size);
    }

    private static void ReleaseBlob(nint blob)
    {
        if (blob == 0) return;
        var vtbl = *(nint**)blob;
        var release = (delegate* unmanaged[Stdcall]<nint, uint>)vtbl[2];
        release(blob);
    }

    public static byte[] CompileToVcs(
        string hlslSource,
        string profile = "ps_2_b",
        string entryPoint = "main",
        string sourceName = "shader.hlsl")
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("SourceVcsCompiler requires Windows d3dcompiler_47.dll.");

        var srcBytes = Encoding.UTF8.GetBytes(hlslSource);
        var entryBytes = Encoding.ASCII.GetBytes(entryPoint + "\0");
        var targetBytes = Encoding.ASCII.GetBytes(profile + "\0");
        var nameBytes = Encoding.ASCII.GetBytes(sourceName + "\0");

        const uint Flags = D3DCompilePackMatrixRowMajor | D3DCompileOptimizationLevel3;
        nint codeBlob = 0;
        nint errBlob = 0;
        try
        {
            int hr;
            fixed (byte* pSrc = srcBytes)
            fixed (byte* pEntry = entryBytes)
            fixed (byte* pTarget = targetBytes)
            fixed (byte* pName = nameBytes)
            {
                hr = D3DCompile(
                    pSrc,
                    (nuint)srcBytes.Length,
                    pName,
                    0,
                    0,
                    pEntry,
                    pTarget,
                    Flags,
                    0,
                    out codeBlob,
                    out errBlob);
            }

            if (hr < 0 || codeBlob == 0)
            {
                var errText = errBlob != 0
                    ? Encoding.UTF8.GetString(ReadBlob(errBlob)).TrimEnd('\0', '\r', '\n', ' ')
                    : $"HRESULT 0x{hr:X8}";
                throw new InvalidOperationException($"HLSL compile failed ({sourceName} [{profile}]): {errText}");
            }

            var bytecode = ReadBlob(codeBlob).ToArray();
            return WrapVcs6(bytecode);
        }
        finally
        {
            ReleaseBlob(errBlob);
            ReleaseBlob(codeBlob);
        }
    }

    /// <summary>Wraps raw D3D9 shader bytecode into an uncompressed Valve VCS v6 container.</summary>
    public static byte[] WrapVcs6(ReadOnlySpan<byte> bytecode)
    {
        // Header (7 * u32 = 28) + static dictionary (5 * u32 = 20) + block header (3 * u32 = 12) + payload + sentinel (4)
        var comboOffset = 48u;
        var totalSize = checked(60 + bytecode.Length + 4);
        var outBuf = new byte[totalSize];
        var span = outBuf.AsSpan();

        // Header
        BinaryPrimitives.WriteUInt32LittleEndian(span[0..4], VcsVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..8], 1u);   // totalCombos
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..12], 1u);  // dynamicCombos
        BinaryPrimitives.WriteUInt32LittleEndian(span[12..16], 0u); // flags
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..20], 0u); // centroidMask
        BinaryPrimitives.WriteUInt32LittleEndian(span[20..24], 2u); // numStaticCombos (entry + sentinel)
        BinaryPrimitives.WriteUInt32LittleEndian(span[24..28], 0u); // crc

        // Static combo dictionary (combo 0 -> offset 48, sentinel -> EOF)
        BinaryPrimitives.WriteUInt32LittleEndian(span[28..32], 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(span[32..36], comboOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(span[36..40], VcsSentinel);
        BinaryPrimitives.WriteUInt32LittleEndian(span[40..44], (uint)totalSize);
        BinaryPrimitives.WriteUInt32LittleEndian(span[44..48], 0u); // numDuplicates

        // Uncompressed combo block at offset 48
        var comboSize = (uint)bytecode.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(span[48..52], VcsUncompressedBlock | (8u + comboSize));
        BinaryPrimitives.WriteUInt32LittleEndian(span[52..56], 0u); // dynamicComboId
        BinaryPrimitives.WriteUInt32LittleEndian(span[56..60], comboSize);
        bytecode.CopyTo(span[60..]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(60 + bytecode.Length)..], VcsSentinel);
        return outBuf;
    }

    public static bool ValidateVcs(byte[] vcs, out string summary)
    {
        if (vcs.Length < 68)
        {
            summary = $"too short ({vcs.Length} bytes)";
            return false;
        }
        var span = vcs.AsSpan();
        var version = BinaryPrimitives.ReadUInt32LittleEndian(span[0..4]);
        var totalCombos = BinaryPrimitives.ReadUInt32LittleEndian(span[4..8]);
        var dynamicCombos = BinaryPrimitives.ReadUInt32LittleEndian(span[8..12]);
        var numStatic = BinaryPrimitives.ReadUInt32LittleEndian(span[20..24]);
        var comboOffset = BinaryPrimitives.ReadUInt32LittleEndian(span[32..36]);
        var sentinel = BinaryPrimitives.ReadUInt32LittleEndian(span[36..40]);
        var eofOffset = BinaryPrimitives.ReadUInt32LittleEndian(span[40..44]);
        var blockHeader = BinaryPrimitives.ReadUInt32LittleEndian(span[48..52]);
        var bytecodeLen = BinaryPrimitives.ReadUInt32LittleEndian(span[56..60]);
        var tailSentinel = BinaryPrimitives.ReadUInt32LittleEndian(span[(vcs.Length - 4)..]);
        var d3dVerToken = BinaryPrimitives.ReadUInt32LittleEndian(span[60..64]);

        var ok = version == VcsVersion
            && totalCombos == 1
            && dynamicCombos == 1
            && numStatic == 2
            && comboOffset == 48
            && sentinel == VcsSentinel
            && eofOffset == (uint)vcs.Length
            && (blockHeader & VcsUncompressedBlock) != 0
            && (blockHeader & 0x7FFFFFFFu) == 8u + bytecodeLen
            && 60 + bytecodeLen + 4 == (uint)vcs.Length
            && tailSentinel == VcsSentinel
            && d3dVerToken is 0xFFFF0200u or 0xFFFF0201u or 0xFFFF0300u or 0xFFFE0200u or 0xFFFE0300u;

        summary = $"v{version} len={vcs.Length} bytecode={bytecodeLen} token=0x{d3dVerToken:X8} {(ok ? "OK" : "INVALID")}";
        return ok;
    }

    public static string DisassembleVcs(byte[] vcs)
    {
        if (!ValidateVcs(vcs, out var summary))
            throw new InvalidDataException($"Invalid VCS container: {summary}");
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("SourceVcsCompiler requires Windows d3dcompiler_47.dll.");

        var bytecodeLen = BinaryPrimitives.ReadUInt32LittleEndian(vcs.AsSpan(56, 4));
        nint disasmBlob = 0;
        try
        {
            int hr;
            fixed (byte* pCode = &vcs[60])
            {
                hr = D3DDisassemble(pCode, bytecodeLen, 0, null, out disasmBlob);
            }
            if (hr < 0 || disasmBlob == 0)
                throw new InvalidOperationException($"D3DDisassemble failed: 0x{hr:X8}");
            return Encoding.UTF8.GetString(ReadBlob(disasmBlob)).TrimEnd('\0');
        }
        finally
        {
            ReleaseBlob(disasmBlob);
        }
    }
}
