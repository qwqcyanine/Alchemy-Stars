using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using Alchemist.UI;

namespace AlchemyStars.Engine;

public readonly record struct TauntSkeletonNode(int Index, string Name, int ParentIndex);

/// <summary>
/// Target Source Engine skeleton (c_arms for 1P GCAL, or official 60-bone ValveBiped m_anm.mdl for 3P DynaBase/ActMod).
/// </summary>
public sealed class TauntSkeleton
{
    private const float TwoPi = MathF.PI * 2f;

    public IReadOnlyList<TauntSkeletonNode> Nodes { get; }
    public IReadOnlyDictionary<string, int> NameToIndex { get; }
    public Vector3[] LocalPos { get; }
    public Quaternion[] LocalRot { get; }
    public Vector3[] WorldPos { get; }
    public Quaternion[] WorldRot { get; }

    private TauntSkeleton(
        List<TauntSkeletonNode> nodes,
        Vector3[] localPos,
        Quaternion[] localRot)
    {
        Nodes = nodes;
        LocalPos = localPos;
        LocalRot = localRot;

        var map = new Dictionary<string, int>(nodes.Count, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < nodes.Count; i++)
            map[nodes[i].Name] = i;
        NameToIndex = map;

        WorldPos = new Vector3[nodes.Count];
        WorldRot = new Quaternion[nodes.Count];
        var computed = new bool[nodes.Count];

        void Compute(int idx)
        {
            if (computed[idx]) return;
            var parent = nodes[idx].ParentIndex;
            if (parent < 0)
            {
                WorldPos[idx] = localPos[idx];
                WorldRot[idx] = localRot[idx];
            }
            else
            {
                Compute(parent);
                WorldPos[idx] = WorldPos[parent] + Vector3.Transform(localPos[idx], WorldRot[parent]);
                WorldRot[idx] = Quaternion.Normalize(WorldRot[parent] * localRot[idx]);
            }
            computed[idx] = true;
        }

        for (var i = 0; i < nodes.Count; i++)
            Compute(i);
    }

    public static Quaternion SmdEulerToQuaternion(float rx, float ry, float rz)
    {
        var qx = Quaternion.CreateFromAxisAngle(Vector3.UnitX, rx);
        var qy = Quaternion.CreateFromAxisAngle(Vector3.UnitY, ry);
        var qz = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, rz);
        return Quaternion.Normalize(qz * qy * qx);
    }

    public static TauntSkeleton LoadFromSmd(string smdPath, string? filterPrefix = null)
    {
        var rawNodes = new List<TauntSkeletonNode>();
        var rawLocal = new Dictionary<int, (Vector3 Pos, Quaternion Rot)>();
        string? section = null;
        var inTime0 = false;

        foreach (var rawLine in File.ReadLines(smdPath))
        {
            var s = rawLine.Trim();
            if (s is "nodes" or "skeleton" or "triangles")
            {
                section = s;
                continue;
            }
            if (s == "end")
            {
                section = null;
                inTime0 = false;
                continue;
            }

            if (section == "nodes")
            {
                var q1 = s.IndexOf('"');
                var q2 = s.LastIndexOf('"');
                if (q1 < 0 || q2 <= q1) continue;
                var idx = int.Parse(s[..q1].Trim(), CultureInfo.InvariantCulture);
                var name = s[(q1 + 1)..q2];
                var parent = int.Parse(s[(q2 + 1)..].Trim(), CultureInfo.InvariantCulture);
                rawNodes.Add(new TauntSkeletonNode(idx, name, parent));
            }
            else if (section == "skeleton")
            {
                if (s.StartsWith("time ", StringComparison.Ordinal))
                {
                    inTime0 = s == "time 0";
                }
                else if (inTime0 && s.Length > 0)
                {
                    var parts = s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 7) continue;
                    var idx = int.Parse(parts[0], CultureInfo.InvariantCulture);
                    var pos = new Vector3(
                        float.Parse(parts[1], CultureInfo.InvariantCulture),
                        float.Parse(parts[2], CultureInfo.InvariantCulture),
                        float.Parse(parts[3], CultureInfo.InvariantCulture));
                    var rot = SmdEulerToQuaternion(
                        float.Parse(parts[4], CultureInfo.InvariantCulture),
                        float.Parse(parts[5], CultureInfo.InvariantCulture),
                        float.Parse(parts[6], CultureInfo.InvariantCulture));
                    rawLocal[idx] = (pos, rot);
                }
            }
        }

        var oldToNew = new Dictionary<int, int>();
        var nodes = new List<TauntSkeletonNode>();
        var localPos = new List<Vector3>();
        var localRot = new List<Quaternion>();

        foreach (var n in rawNodes)
        {
            if (filterPrefix is not null && !n.Name.StartsWith(filterPrefix, StringComparison.OrdinalIgnoreCase))
                continue;
            var newIdx = nodes.Count;
            oldToNew[n.Index] = newIdx;
            var newParent = n.ParentIndex >= 0 && oldToNew.TryGetValue(n.ParentIndex, out var mapped) ? mapped : -1;
            nodes.Add(new TauntSkeletonNode(newIdx, n.Name, newParent));
            var (p, r) = rawLocal.TryGetValue(n.Index, out var pr) ? pr : (Vector3.Zero, Quaternion.Identity);
            localPos.Add(p);
            localRot.Add(r);
        }

        return new TauntSkeleton(nodes, localPos.ToArray(), localRot.ToArray());
    }

    /// <summary>
    /// Reads official ValveBiped rest skeleton directly from a compiled StudioMDL v48/v49 .mdl (e.g. m_anm.mdl).
    /// Note: m_anm.mdl bone headers are already in Source SMD space (-Y forward, +X left, +Z up).
    /// </summary>
    public static TauntSkeleton LoadFromMdl(string mdlPath)
    {
        var data = File.ReadAllBytes(mdlPath);
        if (data.Length < 164 || data[0] != (byte)'I' || data[1] != (byte)'D' || data[2] != (byte)'S' || data[3] != (byte)'T')
            throw new InvalidDataException($"Not a valid StudioMDL file: {mdlPath}");

        var numBones = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(156, 4));
        var boneIndex = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(160, 4));

        var nodes = new List<TauntSkeletonNode>(numBones);
        var localPos = new Vector3[numBones];
        var localRot = new Quaternion[numBones];

        for (var i = 0; i < numBones; i++)
        {
            var off = boneIndex + i * 216;
            var szNameIndex = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(off, 4));
            var parent = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(off + 4, 4));
            var nameStart = off + szNameIndex;
            var nameEnd = Array.IndexOf(data, (byte)0, nameStart);
            if (nameEnd < 0) nameEnd = data.Length;
            var name = Encoding.ASCII.GetString(data, nameStart, nameEnd - nameStart);

            var px = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(off + 32, 4));
            var py = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(off + 36, 4));
            var pz = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(off + 40, 4));
            var rx = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(off + 60, 4));
            var ry = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(off + 64, 4));
            var rz = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(off + 68, 4));

            nodes.Add(new TauntSkeletonNode(i, name, parent));
            localPos[i] = new Vector3(px, py, pz);
            localRot[i] = SmdEulerToQuaternion(rx, ry, rz);
        }

        return new TauntSkeleton(nodes, localPos, localRot);
    }

    public void WriteSmd(
        string outputPath,
        IReadOnlyList<(Vector3 Pos, Quaternion Rot)[]> frames,
        bool includeDummyTriangles = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var prevEuler = new Vector3[Nodes.Count];
        var hasPrev = new bool[Nodes.Count];

        using var stream = File.Create(outputPath);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.NewLine = "\n";
        writer.WriteLine("version 1");
        writer.WriteLine("nodes");
        foreach (var n in Nodes)
            writer.WriteLine($"  {n.Index} \"{n.Name}\" {n.ParentIndex}");
        writer.WriteLine("end");
        writer.WriteLine("skeleton");

        for (var t = 0; t < frames.Count; t++)
        {
            writer.WriteLine($"  time {t}");
            var frame = frames[t];
            for (var i = 0; i < Nodes.Count; i++)
            {
                var (pos, rot) = frame[i];
                var euler = SmdAnimationExporter.ToEulerXyz(rot);
                if (hasPrev[i])
                    euler = Unwrap(euler, prevEuler[i]);
                prevEuler[i] = euler;
                hasPrev[i] = true;

                writer.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"    {i} {pos.X:0.######} {pos.Y:0.######} {pos.Z:0.######} {euler.X:0.######} {euler.Y:0.######} {euler.Z:0.######}"));
            }
        }

        writer.WriteLine("end");
        if (includeDummyTriangles)
        {
            writer.WriteLine("triangles");
            writer.WriteLine("end");
        }
    }

    private static Vector3 Unwrap(Vector3 v, Vector3 p) => new(
        UnwrapAxis(v.X, p.X),
        UnwrapAxis(v.Y, p.Y),
        UnwrapAxis(v.Z, p.Z));

    private static float UnwrapAxis(float v, float p)
    {
        while (v - p > MathF.PI) v -= TwoPi;
        while (v - p < -MathF.PI) v += TwoPi;
        return v;
    }
}
