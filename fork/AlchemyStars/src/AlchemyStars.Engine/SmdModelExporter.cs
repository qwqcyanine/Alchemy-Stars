using System.Globalization;
using System.Numerics;
using System.Text;
using Alchemist.UI;
using Cast.NET;
using Cast.NET.Nodes;
using RedFox.Graphics3D;
using RedFox.Graphics3D.Skeletal;
using static Alchemist.UI.CastNodeTraversal;

namespace AlchemyStars.Engine;

internal static class SmdModelExporter
{
    /// <param name="skipMeshes">Merged meshes to skip; with <paramref name="takeMeshes"/> selects one part's meshes.</param>
    /// <param name="meshFilter">Keeps a mesh only if true for the names of the bones its vertices are weighted to.</param>
    /// <param name="boneMap">CAST weight bone index -> index in <paramref name="skeleton"/>, when that is a rebuilt rig.</param>
    /// <returns>Meshes written.</returns>
    /// <param name="keepMeshes">Merged mesh indices to write, when a part is split into several SMDs.</param>
    internal static int Save(string output, string mergedCast, Skeleton skeleton, float scale = 1,
        int skipMeshes = 0, int takeMeshes = int.MaxValue, Func<IReadOnlySet<string>, bool>? meshFilter = null, IReadOnlyList<int>? boneMap = null,
        IReadOnlySet<int>? keepMeshes = null, Func<IReadOnlySet<string>, string, bool>? meshMaterialFilter = null,
        Func<string, Vector3, Vector2>? uvOverride = null, IReadOnlySet<string>? excludeTriangleBones = null,
        IReadOnlySet<string>? includeTriangleBones = null)
    {
        var hasIncludeFilter = includeTriangleBones is { Count: > 0 };
        var excludedBoneIds = excludeTriangleBones is { Count: > 0 }
            ? skeleton.Bones.Select((b, i) => (b.Name!, i)).Where(x => excludeTriangleBones.Contains(x.Item1)).Select(x => x.i).ToHashSet()
            : null;
        var includedBoneIds = hasIncludeFilter
            ? skeleton.Bones.Select((b, i) => (b.Name!, i)).Where(x => includeTriangleBones!.Contains(x.Item1)).Select(x => x.i).ToHashSet()
            : null;
        if (hasIncludeFilter && (includedBoneIds is null || includedBoneIds.Count == 0))
            return 0;
        var bind = new SkeletonAnimation("bind", skeleton) { TransformType = TransformType.Absolute, Framerate = 30 };
        for (var index = 0; index < skeleton.Bones.Count; index++)
        {
            bind.Targets[index].AddTranslationFrame(0, skeleton.Bones[index].BaseLocalTranslation);
            bind.Targets[index].AddRotationFrame(0, skeleton.Bones[index].BaseLocalRotation);
        }
        SmdAnimationExporter.Save(output, bind, scale);
        using var writer = new StreamWriter(output, true, new UTF8Encoding(false));
        writer.WriteLine("triangles");
        var model = CastReader.Load(mergedCast).RootNodes.SelectMany(DescendantsAndSelf).OfType<ModelNode>().Single();
        var written = 0;
        var meshIndex = skipMeshes - 1;
        foreach (var mesh in model.Meshes.Skip(skipMeshes).Take(takeMeshes))
        {
            if (keepMeshes is not null && !keepMeshes.Contains(++meshIndex)) continue;
            var bones = mesh.VertexWeightBoneBuffer is { } boneBuffer ? Integers(boneBuffer).Select(bone => boneMap is null || (uint)bone >= boneMap.Count ? bone : boneMap[bone]).ToArray() : [];
            var weights = mesh.VertexWeightValueBuffer?.Values;
            var weighted = meshFilter is not null || meshMaterialFilter is not null ? WeightedBones(skeleton, bones, weights) : null;
            if (meshFilter is not null && !meshFilter(weighted!)) continue;
            var material = mesh.Material?.Name;
            if (string.IsNullOrWhiteSpace(material)) material = "material";
            if (meshMaterialFilter is not null && !meshMaterialFilter(weighted!, material)) continue;
            var positions = mesh.VertexPositionBuffer.Values;
            var normals = mesh.VertexNormalBuffer?.Values;
            var uv = (mesh.GetUVLayer(0) as CastArrayProperty<Vector2>)?.Values;
            var indices = Integers(mesh.FaceBuffer);
            if (material.Contains('\n') || material.Contains('\r')) throw new InvalidDataException("Invalid material name.");
            if (indices.Length % 3 != 0) throw new InvalidDataException("Invalid triangles.");
            var meshWroteAny = false;
            for (var index = 0; index < indices.Length; index += 3)
            {
                bool VertexAllIn(int v, HashSet<int> boneSet)
                {
                    var hasAny = false;
                    for (var inf = 0; inf < mesh.MaximumWeightInfluence; inf++)
                    {
                        var wi = v * mesh.MaximumWeightInfluence + inf;
                        if (weights is null || wi >= weights.Count || weights[wi] <= 0) continue;
                        hasAny = true;
                        if (!boneSet.Contains(bones[wi])) return false;
                    }
                    return hasAny;
                }
                if (excludedBoneIds is { Count: > 0 }
                    && VertexAllIn(indices[index], excludedBoneIds)
                    && VertexAllIn(indices[index + 1], excludedBoneIds)
                    && VertexAllIn(indices[index + 2], excludedBoneIds))
                    continue;
                if (hasIncludeFilter
                    && !(VertexAllIn(indices[index], includedBoneIds!)
                        && VertexAllIn(indices[index + 1], includedBoneIds!)
                        && VertexAllIn(indices[index + 2], includedBoneIds!)))
                    continue;
                meshWroteAny = true;
                writer.WriteLine(material);
                var a = positions[indices[index]];
                var b = positions[indices[index + 1]];
                var c = positions[indices[index + 2]];
                var faceNormal = Vector3.Cross(b - a, c - a);
                faceNormal = faceNormal.LengthSquared() > 1e-12f ? Vector3.Normalize(faceNormal) : Vector3.UnitZ;
                for (var corner = 0; corner < 3; corner++)
                {
                    var vertex = indices[index + corner];
                    var position = positions[vertex] * scale;
                    var normal = normals is not null ? normals[vertex] : faceNormal;
                    normal = normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : faceNormal;
                    // CAST UVs have a top-left origin; SMD (Source, Blender) expects bottom-left.
                    var texture = uvOverride is not null && material.Equals("rt", StringComparison.OrdinalIgnoreCase)
                        ? uvOverride(material, position)
                        : (uv is not null ? new Vector2(uv[vertex].X, 1 - uv[vertex].Y) : Vector2.Zero);
                    var links = new Dictionary<int, float>();
                    for (var influence = 0; influence < mesh.MaximumWeightInfluence; influence++)
                    {
                        var weightIndex = vertex * mesh.MaximumWeightInfluence + influence;
                        if (weights is null || weightIndex >= weights.Count || weights[weightIndex] <= 0) continue;
                        var bone = bones[weightIndex];
                        if ((uint)bone >= skeleton.Bones.Count || !float.IsFinite(weights[weightIndex]))
                            throw new InvalidDataException("Invalid skin weights.");
                        links[bone] = links.GetValueOrDefault(bone) + weights[weightIndex];
                    }
                    if (links.Count == 0) links[boneMap is { Count: > 0 } ? boneMap[0] : 0] = 1;
                    var total = links.Values.Sum();
                    var primaryBone = links.MaxBy(link => link.Value).Key;
                    writer.Write(FormattableString.Invariant($"{primaryBone} {position.X:R} {position.Y:R} {position.Z:R} {normal.X:R} {normal.Y:R} {normal.Z:R} {texture.X:R} {texture.Y:R} {links.Count}"));
                    foreach (var (bone, weight) in links)
                        writer.Write(" " + bone + " " + (weight / total).ToString("R", CultureInfo.InvariantCulture));
                    writer.WriteLine();
                }
            }
            if (meshWroteAny) written++;
        }
        writer.WriteLine("end");
        return written;
    }

    private static HashSet<string> WeightedBones(Skeleton skeleton, int[] bones, IReadOnlyList<float>? weights)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < bones.Length; index++)
            if ((weights is null || index < weights.Count && weights[index] > 0) && (uint)bones[index] < skeleton.Bones.Count)
                names.Add(skeleton.Bones[bones[index]].Name!);
        return names;
    }

    private static int[] Integers(CastProperty property) => property switch
    {
        CastArrayProperty<byte> values => values.Values.Select(value => (int)value).ToArray(),
        CastArrayProperty<ushort> values => values.Values.Select(value => (int)value).ToArray(),
        CastArrayProperty<uint> values => values.Values.Select(value => checked((int)value)).ToArray(),
        _ => throw new InvalidDataException("Unsupported mesh index buffer."),
    };
}
