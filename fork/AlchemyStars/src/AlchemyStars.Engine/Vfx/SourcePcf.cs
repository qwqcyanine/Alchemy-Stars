using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AlchemyStars.Engine;

/// <summary>RGBA 8-bit color used by DMX/PCF particle systems and sprite generation.</summary>
public readonly record struct Rgba(byte R, byte G, byte B, byte A = 255)
{
    public byte[] ToBytes() => [R, G, B, A];
    public static Rgba Lerp(Rgba a, Rgba b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new(
            (byte)Math.Clamp((int)MathF.Round(a.R + (b.R - a.R) * t), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(a.G + (b.G - a.G) * t), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(a.B + (b.B - a.B) * t), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(a.A + (b.A - a.A) * t), 0, 255));
    }
}

/// <summary>Blueprint particle tint triplet: dominant neon hue, secondary accent, and deep core/bloom accent.</summary>
public sealed record BlueprintColorPalette(Rgba Primary, Rgba Secondary, Rgba Accent);

/// <summary>
/// Pure C# Source Engine DMX Binary (v2–v5) / PCF (v1–v2) reader, writer, template cloner/retinter, and procedural builder.
/// Strictly aligned with SourceParticleEditor (dmxBinary.ts / pcfAdapter.ts) so emitted .pcf files open losslessly
/// in SourceParticleEditor and load directly in Garry's Mod.
/// </summary>
public static partial class SourcePcf
{
    // Exact Source DMX scalar type order (codes 1..14 scalar, 15..28 array).
    private static readonly string[] ScalarTypes =
    [
        "element", "int", "float", "bool", "string", "binary", "time", "color",
        "vector2", "vector3", "vector4", "qangle", "quaternion", "vmatrix",
    ];

    // Exact Source DMX binary GUID byte order.
    private static readonly int[] GuidOrder = [3, 2, 1, 0, 5, 4, 7, 6, 8, 9, 10, 11, 12, 13, 14, 15];

    private static readonly HashSet<string> RetintColorKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "color", "color1", "color2", "color_fade", "constant_color",
        "m_ColorMin", "m_ColorMax", "m_ColorFade", "m_ConstantColor",
        "color min", "color max", "color fade",
    };

    private static readonly string[] PipelineKeys =
        ["emitters", "initializers", "operators", "forces", "constraints", "renderers", "children"];

    public sealed record ElementStub(string Name);

    public sealed class DmxValue
    {
        public string Type { get; }
        public object? Value { get; set; }

        public DmxValue(string type, object? value)
        {
            Type = type;
            Value = value;
        }

        public bool IsArray => Type.EndsWith("[]", StringComparison.Ordinal);
        public string BaseType => IsArray ? Type[..^2] : Type;

        public DmxValue Clone(Func<Guid, Guid>? remapGuid = null)
        {
            object? cloned = Value switch
            {
                null => null,
                Guid g => remapGuid is null ? g : remapGuid(g),
                ElementStub s => new ElementStub(s.Name),
                byte[] b => (byte[])b.Clone(),
                float[] f => (float[])f.Clone(),
                List<object?> list => list.Select(item => item switch
                {
                    null => null,
                    Guid g => (object?)(remapGuid is null ? g : remapGuid(g)),
                    ElementStub s => new ElementStub(s.Name),
                    byte[] b => (byte[])b.Clone(),
                    float[] f => (float[])f.Clone(),
                    _ => item,
                }).ToList(),
                _ => Value,
            };
            return new DmxValue(Type, cloned);
        }

        public static DmxValue Element(Guid? id) => new("element", id);
        public static DmxValue ElementArray(params Guid[] ids) => new("element[]", ids.Cast<object?>().ToList());
        public static DmxValue Int(int v) => new("int", v);
        public static DmxValue Float(float v) => new("float", v);
        public static DmxValue Bool(bool v) => new("bool", v);
        public static DmxValue String(string v) => new("string", v);
        public static DmxValue Time(float seconds) => new("time", seconds);
        public static DmxValue Color(Rgba c) => new("color", c.ToBytes());
        public static DmxValue Vector3(float x, float y, float z) => new("vector3", new[] { x, y, z });
    }

    public sealed class DmxElement
    {
        public Guid Id { get; set; }
        public string Type { get; set; }
        public string Name { get; set; }
        public Dictionary<string, DmxValue> Attributes { get; } = new(StringComparer.Ordinal);

        public DmxElement(string type, string name, Guid? id = null)
        {
            Type = type;
            Name = name;
            Id = id ?? Guid.NewGuid();
        }
    }

    public sealed class DmxDocument
    {
        public int EncodingVersion { get; set; } = 2;
        public int FormatVersion { get; set; } = 1;
        public bool WideLayout { get; set; }
        public List<string> StringTable { get; } = [];
        public List<DmxElement> Elements { get; } = [];

        public DmxElement? Root => Elements.Count > 0 ? Elements[0] : null;

        public DmxElement EnsureRoot()
        {
            if (Elements.Count > 0 && Elements[0].Type == "DmeElement")
                return Elements[0];
            var root = new DmxElement("DmeElement", "untitled");
            root.Attributes["particleSystemDefinitions"] = DmxValue.ElementArray();
            Elements.Insert(0, root);
            return root;
        }

        public DmxElement? FindById(Guid id) => Elements.FirstOrDefault(e => e.Id == id);

        public DmxElement? FindSystem(string name) =>
            Elements.FirstOrDefault(e => e.Type == "DmeParticleSystemDefinition" && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));

        public IEnumerable<DmxElement> Systems =>
            Elements.Where(e => e.Type == "DmeParticleSystemDefinition");

        public void RegisterSystem(DmxElement sys)
        {
            var root = EnsureRoot();
            if (!Elements.Contains(sys))
                Elements.Add(sys);
            if (!root.Attributes.TryGetValue("particleSystemDefinitions", out var listAttr) || listAttr.Value is not List<object?> list)
            {
                listAttr = DmxValue.ElementArray();
                root.Attributes["particleSystemDefinitions"] = listAttr;
                list = (List<object?>)listAttr.Value!;
            }
            if (!list.Contains(sys.Id))
                list.Add(sys.Id);
        }
    }

    // --- Binary DMX Decode / Encode (matches SourceParticleEditor dmxBinary.ts) ---

    public static DmxDocument Decode(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var nul = Array.IndexOf(data, (byte)0);
        if (nul <= 0) throw new InvalidDataException("Missing DMX header terminator.");
        var header = Encoding.ASCII.GetString(data, 0, nul);
        var m = HeaderRegex().Match(header);
        if (!m.Success) throw new InvalidDataException($"Unsupported DMX/PCF header: {header}");

        var version = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var formatVersion = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        var start = nul + 1;

        bool[] layouts = version is 3 or 4 ? [false, true] : [false];
        bool[] legacyIds = version == 2 ? [true, false] : [false];
        var errors = new List<string>();
        foreach (var wide in layouts)
            foreach (var legacy in legacyIds)
            {
                try { return ReadBody(data, start, version, formatVersion, wide, legacy); }
                catch (Exception ex) { errors.Add(ex.Message); }
            }
        throw new InvalidDataException("Invalid DMX binary: " + string.Join(" / ", errors.Distinct()));
    }

    public static byte[] Encode(DmxDocument doc, int? versionOverride = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var version = versionOverride ?? doc.EncodingVersion;
        if (version is < 2 or > 5) throw new ArgumentOutOfRangeException(nameof(versionOverride), "DMX version must be 2..5.");
        var wide = doc.WideLayout && version == doc.EncodingVersion;
        var wideCount = version >= 4 || (version == 3 && wide);
        var wideIndex = version == 5 || (version == 4 && wide);

        var strings = new List<string>();
        var stringIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        void Intern(string s)
        {
            if (stringIndices.ContainsKey(s)) return;
            stringIndices[s] = strings.Count;
            strings.Add(s);
        }

        // Preserve any imported stringTable ordering while interning any newly added entries.
        foreach (var s in doc.StringTable) Intern(s);
        foreach (var el in doc.Elements)
        {
            Intern(el.Type);
            if (version >= 4) Intern(el.Name);
            foreach (var (key, attr) in el.Attributes)
            {
                Intern(key);
                if (version >= 4 && attr.Type == "string" && attr.Value is string sv)
                    Intern(sv);
            }
        }

        var elemIndices = new Dictionary<Guid, int>();
        for (var i = 0; i < doc.Elements.Count; i++)
        {
            if (!elemIndices.TryAdd(doc.Elements[i].Id, i))
                throw new InvalidDataException($"Duplicate DMX element GUID: {doc.Elements[i].Id}");
        }

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        void WriteStr(string s)
        {
            w.Write(Encoding.UTF8.GetBytes(s));
            w.Write((byte)0);
        }
        void WriteCount(int n, bool isWide)
        {
            if (isWide) w.Write(n);
            else w.Write(checked((short)n));
        }
        void WriteIndex(string s)
        {
            var idx = stringIndices[s];
            if (wideIndex) w.Write(idx);
            else w.Write(checked((short)idx));
        }
        void WriteGuid(Guid g)
        {
            var bytes = g.ToByteArray(); // Windows .NET GUID layout matches Source's 3,2,1,0,5,4,7,6,8..15 hex mapping? Verify explicitly via hex!
            var hex = g.ToString("N");
            for (var i = 0; i < 16; i++)
            {
                var src = GuidOrder[i];
                w.Write(byte.Parse(hex.AsSpan(src * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            }
            _ = bytes;
        }
        void WriteScalar(string baseType, object? val, bool isArray)
        {
            switch (baseType)
            {
                case "element":
                    if (val is null) w.Write(-1);
                    else if (val is ElementStub stub) { w.Write(-2); WriteStr(stub.Name); }
                    else if (val is Guid g && elemIndices.TryGetValue(g, out var idx)) w.Write(idx);
                    else throw new InvalidDataException($"Unknown DMX element reference: {val}");
                    break;
                case "int": w.Write((int)(val ?? 0)); break;
                case "float": w.Write((float)(val ?? 0f)); break;
                case "bool": w.Write((byte)((bool)(val ?? false) ? 1 : 0)); break;
                case "string":
                    var sv = (string)(val ?? "");
                    if (version >= 4 && !isArray) WriteIndex(sv);
                    else WriteStr(sv);
                    break;
                case "binary":
                    var bin = (byte[])(val ?? Array.Empty<byte>());
                    w.Write(bin.Length);
                    w.Write(bin);
                    break;
                case "time":
                    w.Write((int)MathF.Round((float)(val ?? 0f) * 10000f));
                    break;
                case "objectid":
                    WriteGuid((Guid)(val ?? Guid.Empty));
                    break;
                case "color":
                    var rgba = (byte[])(val ?? new byte[] { 255, 255, 255, 255 });
                    if (rgba.Length != 4) throw new InvalidDataException("color attribute must have 4 bytes.");
                    w.Write(rgba);
                    break;
                default:
                    var floats = (float[])(val ?? Array.Empty<float>());
                    var dim = DimensionOf(baseType);
                    if (floats.Length != dim) throw new InvalidDataException($"{baseType} expects {dim} floats, got {floats.Length}.");
                    foreach (var f in floats) w.Write(f);
                    break;
            }
        }

        WriteStr($"<!-- dmx encoding binary {version} format pcf {doc.FormatVersion} -->\n");
        WriteCount(strings.Count, wideCount);
        foreach (var s in strings) WriteStr(s);

        w.Write(doc.Elements.Count);
        foreach (var el in doc.Elements)
        {
            WriteIndex(el.Type);
            if (version >= 4) WriteIndex(el.Name);
            else WriteStr(el.Name);
            WriteGuid(el.Id);
        }

        string? type7 = null;
        foreach (var el in doc.Elements)
        {
            w.Write(el.Attributes.Count);
            foreach (var (key, attr) in el.Attributes)
            {
                WriteIndex(key);
                var isArray = attr.IsArray;
                var baseType = attr.BaseType;
                if (baseType is "objectid" or "time")
                {
                    if (baseType == "objectid" && version != 2)
                        throw new InvalidDataException("objectid is only valid in DMX v2.");
                    if (type7 is not null && type7 != baseType)
                        throw new InvalidDataException("Mixed objectid and time attributes in DMX v2.");
                    type7 = baseType;
                }
                var scalarKey = baseType == "objectid" ? "time" : baseType;
                var code = Array.IndexOf(ScalarTypes, scalarKey) + 1;
                if (code <= 0) throw new InvalidDataException($"Unknown DMX scalar type '{baseType}'.");
                w.Write((byte)(code + (isArray ? 14 : 0)));
                if (isArray)
                {
                    var items = (List<object?>)(attr.Value ?? new List<object?>());
                    w.Write(items.Count);
                    foreach (var item in items) WriteScalar(baseType, item, true);
                }
                else
                {
                    WriteScalar(baseType, attr.Value, false);
                }
            }
        }

        w.Flush();
        return ms.ToArray();
    }

    private static DmxDocument ReadBody(byte[] data, int start, int version, int formatVersion, bool wide, bool legacyId)
    {
        var pos = start;
        var wideCount = version >= 4 || (version == 3 && wide);
        var wideIndex = version == 5 || (version == 4 && wide);

        byte ReadU8()
        {
            if (pos >= data.Length) throw new InvalidDataException($"Truncated DMX at {pos}");
            return data[pos++];
        }
        int ReadInt(bool isWide = true)
        {
            var need = isWide ? 4 : 2;
            if (pos + need > data.Length) throw new InvalidDataException($"Truncated DMX at {pos}");
            var v = isWide ? BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4)) : BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(pos, 2));
            pos += need;
            return v;
        }
        float ReadFloat()
        {
            if (pos + 4 > data.Length) throw new InvalidDataException($"Truncated DMX at {pos}");
            var v = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pos, 4));
            pos += 4;
            return v;
        }
        int ReadCount(bool isWide = true, int minBytes = 1)
        {
            var n = ReadInt(isWide);
            if (n < 0 || n > (data.Length - pos) / minBytes) throw new InvalidDataException($"Invalid DMX count {n}");
            return n;
        }
        byte[] ReadBytes(int n)
        {
            if (n < 0 || pos + n > data.Length) throw new InvalidDataException($"Truncated DMX at {pos}");
            var arr = new byte[n];
            Buffer.BlockCopy(data, pos, arr, 0, n);
            pos += n;
            return arr;
        }
        string ReadStr()
        {
            var end = Array.IndexOf(data, (byte)0, pos);
            if (end < 0) throw new InvalidDataException("Unterminated DMX string");
            var s = Encoding.UTF8.GetString(data, pos, end - pos);
            pos = end + 1;
            return s;
        }
        Guid ReadGuid()
        {
            var raw = ReadBytes(16);
            Span<char> hex = stackalloc char[32];
            for (var i = 0; i < 16; i++)
            {
                var b = raw[GuidOrder[i]];
                hex[i * 2] = HexChar(b >> 4);
                hex[i * 2 + 1] = HexChar(b & 0xF);
            }
            return Guid.ParseExact(hex, "N");
        }

        var doc = new DmxDocument { EncodingVersion = version, FormatVersion = formatVersion, WideLayout = wide };
        var nStrings = ReadCount(wideCount);
        for (var i = 0; i < nStrings; i++) doc.StringTable.Add(ReadStr());

        string Indexed(bool allowEmpty = false)
        {
            var idx = ReadInt(wideIndex);
            if (allowEmpty && idx == -1) return "";
            if (idx < 0 || idx >= doc.StringTable.Count) throw new InvalidDataException($"Invalid DMX string index {idx}");
            return doc.StringTable[idx];
        }

        var size = ReadCount(true, 23);
        var ids = new HashSet<Guid>();
        for (var i = 0; i < size; i++)
        {
            var type = Indexed();
            var name = version >= 4 ? Indexed(true) : ReadStr();
            var id = ReadGuid();
            if (!ids.Add(id)) throw new InvalidDataException($"Duplicate DMX element GUID {id}");
            doc.Elements.Add(new DmxElement(type, name, id));
        }

        object? ReadScalar(string baseType, bool isArray) => baseType switch
        {
            "element" => ReadInt() switch
            {
                -1 => null,
                -2 => new ElementStub(ReadStr()),
                var idx when idx >= 0 && idx < size => doc.Elements[idx].Id,
                var bad => throw new InvalidDataException($"Invalid DMX element index {bad}"),
            },
            "int" => ReadInt(),
            "float" => ReadFloat(),
            "bool" => ReadU8() != 0,
            "string" => version >= 4 && !isArray ? Indexed(true) : ReadStr(),
            "binary" => ReadBytes(ReadCount()),
            "time" => ReadInt() / 10000f,
            "objectid" => ReadGuid(),
            "color" => ReadBytes(4),
            _ => ReadFloats(DimensionOf(baseType)),
        };

        float[] ReadFloats(int count)
        {
            var arr = new float[count];
            for (var i = 0; i < count; i++) arr[i] = ReadFloat();
            return arr;
        }

        foreach (var el in doc.Elements)
        {
            var count = ReadCount(true, 3);
            for (var i = 0; i < count; i++)
            {
                var name = Indexed();
                var code = ReadU8();
                if (code is < 1 or > 28) throw new InvalidDataException($"Invalid DMX attribute type {code}");
                var isArray = code > 14;
                var baseType = ScalarTypes[(code - 1) % 14];
                if (baseType == "time" && legacyId) baseType = "objectid";
                if (el.Attributes.ContainsKey(name)) throw new InvalidDataException($"Duplicate DMX attribute {name}");
                if (isArray)
                {
                    var len = ReadCount();
                    var list = new List<object?>(len);
                    for (var j = 0; j < len; j++) list.Add(ReadScalar(baseType, true));
                    el.Attributes[name] = new DmxValue(baseType + "[]", list);
                }
                else
                {
                    el.Attributes[name] = new DmxValue(baseType, ReadScalar(baseType, false));
                }
            }
        }

        if (pos != data.Length) throw new InvalidDataException($"Unexpected trailing DMX bytes at {pos}");
        return doc;
    }

    private static int DimensionOf(string baseType) => baseType switch
    {
        "vector2" => 2,
        "vector3" => 3,
        "vector4" => 4,
        "qangle" => 3,
        "quaternion" => 4,
        "vmatrix" => 16,
        _ => throw new InvalidDataException($"Unsupported DMX scalar type '{baseType}'."),
    };

    private static char HexChar(int nibble) => (char)(nibble < 10 ? '0' + nibble : 'a' + (nibble - 10));

    // --- Template Cloning & Palette Retinting ---

    /// <summary>
    /// Deep-clones a particle system (and all transitively referenced operators &amp; child systems) from <paramref name="source"/>
    /// into <paramref name="target"/> under a unique prefixed name, shifting RGB color attributes into <paramref name="palette"/>
    /// while preserving luminance and alpha.
    /// </summary>
    public static DmxElement? CloneAndRetintSystem(
        DmxDocument source,
        DmxDocument target,
        string sourceSystemName,
        string newRootName,
        BlueprintColorPalette palette,
        string childPrefix)
    {
        var rootSrc = source.FindSystem(sourceSystemName);
        if (rootSrc is null) return null;

        var idMap = new Dictionary<Guid, Guid>();
        var nameMap = new Dictionary<Guid, string>();
        var colorIdx = 0;

        Guid Reserve(DmxElement src, bool isRoot)
        {
            if (idMap.TryGetValue(src.Id, out var existing)) return existing;
            var fresh = Guid.NewGuid();
            idMap[src.Id] = fresh;
            if (src.Type == "DmeParticleSystemDefinition")
                nameMap[src.Id] = isRoot ? newRootName : MakeUniqueSystemName(target, $"{childPrefix}_{src.Name}");
            else
                nameMap[src.Id] = src.Name;

            foreach (var (_, attr) in src.Attributes)
            {
                if (attr.BaseType != "element") continue;
                if (attr.Value is Guid gid && source.FindById(gid) is { } child)
                    Reserve(child, isRoot: false);
                else if (attr.Value is List<object?> list)
                    foreach (var item in list)
                        if (item is Guid lgid && source.FindById(lgid) is { } lchild)
                            Reserve(lchild, isRoot: false);
            }
            return fresh;
        }

        Reserve(rootSrc, isRoot: true);

        foreach (var (oldId, newId) in idMap)
        {
            var src = source.FindById(oldId)!;
            var clone = new DmxElement(src.Type, nameMap[oldId], newId);
            foreach (var (k, v) in src.Attributes)
            {
                var copy = v.Clone(g => idMap.TryGetValue(g, out var mapped) ? mapped : g);
                if (copy.Type == "color" && RetintColorKeys.Contains(k) && copy.Value is byte[] rgba && rgba.Length == 4)
                    copy.Value = Retint(rgba, palette, colorIdx++).ToBytes();
                else if (copy.Type == "color[]" && RetintColorKeys.Contains(k) && copy.Value is List<object?> list)
                {
                    for (var i = 0; i < list.Count; i++)
                        if (list[i] is byte[] c && c.Length == 4)
                            list[i] = Retint(c, palette, colorIdx++).ToBytes();
                }
                clone.Attributes[k] = copy;
            }
            target.Elements.Add(clone);
        }

        var newRoot = target.FindById(idMap[rootSrc.Id])!;
        target.RegisterSystem(newRoot);
        // Ensure nested child systems also register in particleSystemDefinitions so Source can resolve them by name.
        foreach (var (oldId, newId) in idMap)
        {
            if (oldId == rootSrc.Id) continue;
            var el = target.FindById(newId);
            if (el?.Type == "DmeParticleSystemDefinition")
                target.RegisterSystem(el);
        }
        return newRoot;
    }

    private static string MakeUniqueSystemName(DmxDocument doc, string desired)
    {
        var existing = doc.Systems.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(desired)) return desired;
        for (var i = 2; i < 999; i++)
        {
            var cand = $"{desired}_{i}";
            if (!existing.Contains(cand)) return cand;
        }
        return desired + "_" + Guid.NewGuid().ToString("N")[..6];
    }

    private static Rgba Retint(byte[] src, BlueprintColorPalette palette, int slot)
    {
        var lum = (0.299f * src[0] + 0.587f * src[1] + 0.114f * src[2]) / 255f;
        var alpha = src[3];
        // Leave pure black smoke/shadow bytes dark, while tinting sparks/glows/flames vividly into the palette.
        if (lum < 0.06f) return new Rgba(src[0], src[1], src[2], alpha);
        var target = (slot % 3) switch
        {
            0 => palette.Primary,
            1 => palette.Secondary,
            _ => palette.Accent,
        };
        // Hot cores (lum > 0.85) lift slightly toward white for luminous neon bloom.
        var whiteLift = Math.Clamp((lum - 0.72f) / 0.28f, 0f, 0.55f);
        var scale = Math.Clamp(lum * 1.15f + 0.25f, 0.35f, 1.15f);
        float Mix(byte ch) => Math.Clamp(ch * scale * (1f - whiteLift) + 255f * whiteLift, 0f, 255f);
        return new Rgba((byte)Mix(target.R), (byte)Mix(target.G), (byte)Mix(target.B), alpha);
    }

    // --- Procedural Particle Builder Helpers (SourceParticleEditor compatible) ---

    public static DmxElement CreateSystem(DmxDocument doc, string name, string material, int maxParticles, bool viewModelEffect = false)
    {
        var sys = new DmxElement("DmeParticleSystemDefinition", name);
        sys.Attributes["material"] = DmxValue.String(material);
        sys.Attributes["max_particles"] = DmxValue.Int(maxParticles);
        sys.Attributes["bounding_box_min"] = DmxValue.Vector3(-128, -128, -64);
        sys.Attributes["bounding_box_max"] = DmxValue.Vector3(128, 128, 192);
        sys.Attributes["cull_radius"] = DmxValue.Float(0f);
        if (viewModelEffect)
            sys.Attributes["view model effect"] = DmxValue.Bool(true);
        foreach (var pipe in PipelineKeys)
            sys.Attributes[pipe] = DmxValue.ElementArray();
        doc.RegisterSystem(sys);
        return sys;
    }

    public static DmxElement AddOperator(DmxDocument doc, DmxElement system, string pipeline, string functionName, params (string Key, DmxValue Value)[] attrs)
    {
        var op = new DmxElement("DmeParticleOperator", functionName);
        op.Attributes["functionName"] = DmxValue.String(functionName);
        foreach (var (k, v) in attrs)
            op.Attributes[k] = v;
        doc.Elements.Add(op);
        AppendRef(system, pipeline, op.Id);
        return op;
    }

    public static DmxElement AddChild(DmxDocument doc, DmxElement parentSystem, DmxElement childSystem, float delay = 0f, bool endCap = false)
    {
        var child = new DmxElement("DmeParticleChild", childSystem.Name);
        child.Attributes["child"] = DmxValue.Element(childSystem.Id);
        child.Attributes["delay"] = DmxValue.Float(delay);
        if (endCap) child.Attributes["end cap effect"] = DmxValue.Bool(true);
        doc.Elements.Add(child);
        AppendRef(parentSystem, "children", child.Id);
        return child;
    }

    private static void AppendRef(DmxElement el, string key, Guid id)
    {
        if (!el.Attributes.TryGetValue(key, out var attr) || attr.Value is not List<object?> list)
        {
            attr = DmxValue.ElementArray();
            el.Attributes[key] = attr;
            list = (List<object?>)attr.Value!;
        }
        list.Add(id);
    }

    public static void EmitInstant(DmxDocument doc, DmxElement sys, int count, float startTime = 0f) =>
        AddOperator(doc, sys, "emitters", "emit_instantaneously",
            ("num_to_emit", DmxValue.Int(count)),
            ("num_to_emit_minimum", DmxValue.Int(count)),
            ("emission_start_time", DmxValue.Float(startTime)));

    public static void EmitContinuous(DmxDocument doc, DmxElement sys, float rate, float duration = 0f) =>
        AddOperator(doc, sys, "emitters", "emit_continuously",
            ("emission_rate", DmxValue.Float(rate)),
            ("emission_duration", DmxValue.Float(duration)));

    public static void InitLifetime(DmxDocument doc, DmxElement sys, float min, float max) =>
        AddOperator(doc, sys, "initializers", "Lifetime Random",
            ("lifetime_min", DmxValue.Float(min)),
            ("lifetime_max", DmxValue.Float(max)));

    public static void InitRadius(DmxDocument doc, DmxElement sys, float min, float max) =>
        AddOperator(doc, sys, "initializers", "Radius Random",
            ("radius_min", DmxValue.Float(min)),
            ("radius_max", DmxValue.Float(max)));

    public static void InitColorRandom(DmxDocument doc, DmxElement sys, Rgba c1, Rgba c2) =>
        AddOperator(doc, sys, "initializers", "Color Random",
            ("color1", DmxValue.Color(c1)),
            ("color2", DmxValue.Color(c2)));

    public static void InitPositionSphere(DmxDocument doc, DmxElement sys, float distanceMax, float speedMin = 0f, float speedMax = 0f, int cp = 0) =>
        AddOperator(doc, sys, "initializers", "Position Within Sphere Random",
            ("distance_max", DmxValue.Float(distanceMax)),
            ("speed_min", DmxValue.Float(speedMin)),
            ("speed_max", DmxValue.Float(speedMax)),
            ("control_point_number", DmxValue.Int(cp)));

    public static void InitPositionRing(DmxDocument doc, DmxElement sys, float radius, float thickness = 2f) =>
        AddOperator(doc, sys, "initializers", "Position Along Ring",
            ("initial_radius", DmxValue.Float(radius)),
            ("thickness", DmxValue.Float(thickness)));

    public static void InitVelocityRandom(DmxDocument doc, DmxElement sys, float[] min, float[] max) =>
        AddOperator(doc, sys, "initializers", "Velocity Random",
            ("velocity_min", DmxValue.Vector3(min[0], min[1], min[2])),
            ("velocity_max", DmxValue.Vector3(max[0], max[1], max[2])));

    public static void InitRotationRandom(DmxDocument doc, DmxElement sys, float maxDeg = 360f) =>
        AddOperator(doc, sys, "initializers", "Rotation Random",
            ("rotation_offset_max", DmxValue.Float(maxDeg)));

    public static void InitTrailLength(DmxDocument doc, DmxElement sys, float min, float max) =>
        AddOperator(doc, sys, "initializers", "Trail Length Random",
            ("length_min", DmxValue.Float(min)),
            ("length_max", DmxValue.Float(max)));

    public static void InitSequentialPath(DmxDocument doc, DmxElement sys, int particles = 24, int startCp = 0, int endCp = 1) =>
        AddOperator(doc, sys, "initializers", "Position Along Path Sequential",
            ("maximum distance", DmxValue.Float(0f)),
            ("particles to map from start to end", DmxValue.Float(particles)),
            ("start control point number", DmxValue.Int(startCp)),
            ("end control point number", DmxValue.Int(endCp)));

    public static void OpMovementBasic(DmxDocument doc, DmxElement sys, float gravityZ = 0f, float drag = 0f) =>
        AddOperator(doc, sys, "operators", "Movement Basic",
            ("gravity", DmxValue.Vector3(0f, 0f, gravityZ)),
            ("drag", DmxValue.Float(drag)),
            ("max_constraint_passes", DmxValue.Int(2)));

    public static void OpAlphaFadeAndDecay(DmxDocument doc, DmxElement sys, float fadeInEnd = 0.08f, float fadeOutStart = 0.45f) =>
        AddOperator(doc, sys, "operators", "Alpha Fade and Decay",
            ("start_fade_in_time", DmxValue.Float(0f)),
            ("end_fade_in_time", DmxValue.Float(fadeInEnd)),
            ("start_fade_out_time", DmxValue.Float(fadeOutStart)),
            ("end_fade_out_time", DmxValue.Float(1f)),
            ("start_alpha", DmxValue.Float(0f)),
            ("end_alpha", DmxValue.Float(0f)));

    public static void OpRadiusScale(DmxDocument doc, DmxElement sys, float startScale, float endScale) =>
        AddOperator(doc, sys, "operators", "Radius Scale",
            ("start_time", DmxValue.Float(0f)),
            ("end_time", DmxValue.Float(1f)),
            ("radius_start_scale", DmxValue.Float(startScale)),
            ("radius_end_scale", DmxValue.Float(endScale)));

    public static void OpColorFade(DmxDocument doc, DmxElement sys, Rgba target, float start = 0.25f, float end = 1f) =>
        AddOperator(doc, sys, "operators", "Color Fade",
            ("color_fade", DmxValue.Color(target)),
            ("fade_start_time", DmxValue.Float(start)),
            ("fade_end_time", DmxValue.Float(end)),
            ("ease_in_and_out", DmxValue.Bool(true)));

    public static void OpRotationSpin(DmxDocument doc, DmxElement sys, float minDegPerSec = 20f, float maxDegPerSec = 80f)
    {
        AddOperator(doc, sys, "initializers", "Rotation Speed Random",
            ("rotation_speed_random_min", DmxValue.Float(minDegPerSec)),
            ("rotation_speed_random_max", DmxValue.Float(maxDegPerSec)),
            ("rotation_random_flip", DmxValue.Bool(true)));
        AddOperator(doc, sys, "operators", "Rotation Basic");
    }

    public static void OpTwistAndPull(DmxDocument doc, DmxElement sys, float twist = 120f, float pull = 40f)
    {
        AddOperator(doc, sys, "forces", "Twist Around Axis",
            ("amount_of_force", DmxValue.Float(twist)),
            ("twist_axis", DmxValue.Vector3(0f, 0f, 1f)));
        AddOperator(doc, sys, "forces", "Pull Towards Control Point",
            ("amount_of_force", DmxValue.Float(pull)),
            ("falloff_power", DmxValue.Float(0f)));
    }

    public static void RenderSprites(DmxDocument doc, DmxElement sys, bool additive = true) =>
        AddOperator(doc, sys, "renderers", "render_animated_sprites",
            ("blend_mode", DmxValue.Int(additive ? 1 : 0)));

    public static void RenderSpriteTrail(DmxDocument doc, DmxElement sys, float minLength = 2f, float maxLength = 32f) =>
        AddOperator(doc, sys, "renderers", "render_sprite_trail",
            ("min_length", DmxValue.Float(minLength)),
            ("max_length", DmxValue.Float(maxLength)));

    [GeneratedRegex(@"^<!-- dmx encoding binary ([2-5]) format pcf ([12]) -->\n$")]
    private static partial Regex HeaderRegex();
}
