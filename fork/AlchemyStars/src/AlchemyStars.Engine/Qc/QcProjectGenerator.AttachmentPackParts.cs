namespace AlchemyStars.Engine;

public static partial class QcProjectGenerator
{
    /// <summary>
    /// The CoD attachment pack's sights / muzzles / grips (category, class, mount bone from each part's "-- mount:" first
    /// line) in any addon next to the weapon output, read from the selected base's Lua directory.
    /// Empty when no matching pack has been generated beside it.
    /// </summary>
    private static List<(string Category, string Class, string Mount)> AttachmentPackParts(string output, QcTarget target)
    {
        var addons = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(output)));
        if (addons is null || !Directory.Exists(addons)) return [];
        return Directory.GetDirectories(addons)
            .Select(addon => target switch
            {
                QcTarget.MwBase => Path.Combine(addon, "lua", "weapons", "mg_base", "modules", "attachmentss", "cod"),
                QcTarget.Arc9 => Path.Combine(addon, "lua", "arc9", "common", "attachments"),
                _ => Path.Combine(addon, "lua", "cw", "shared", "attachments"),
            })
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.GetFiles(folder, "att_cod_*.lua", SearchOption.AllDirectories))
            .Select(file => (Category: Path.GetFileName(Path.GetDirectoryName(file)!), Class: Path.GetFileNameWithoutExtension(file),
                Mount: (File.ReadLines(file).FirstOrDefault() ?? "").Replace("-- mount:", "").Trim()))
            .Select(part => (Category: target == QcTarget.MwBase ? part.Category : AttachmentCategory(part.Mount) ?? "", part.Class, part.Mount))
            .Where(part => part.Category is "sights" or "muzzles" or "grips" && part.Mount.Length > 0)
            .DistinctBy(part => part.Class).OrderBy(part => part.Class, StringComparer.Ordinal).ToList();
    }

    private static List<Cw25PackPart> Cw25AttachmentPackParts(string output)
    {
        var addons = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(output)));
        if (addons is null || !Directory.Exists(addons)) return [];
        var parts = new List<Cw25PackPart>();
        foreach (var addon in Directory.GetDirectories(addons))
        {
            var folder = Path.Combine(addon, "lua", "cw", "shared", "attachments");
            if (!Directory.Exists(folder)) continue;
            foreach (var file in Directory.GetFiles(folder, "att_cod_*.lua", SearchOption.AllDirectories))
            {
                string mount = "", aimKey = "";
                System.Numerics.Vector3? reticle = null, backupPos = null;
                float backupRoll = 0f;
                float? lensRadius = null;
                foreach (var line in File.ReadLines(file).Take(8))
                {
                    if (line.StartsWith("-- mount:", StringComparison.Ordinal))
                        mount = line["-- mount:".Length..].Trim();
                    else if (line.StartsWith("-- aimkey:", StringComparison.Ordinal))
                        aimKey = line["-- aimkey:".Length..].Trim();
                    else if (line.StartsWith("-- lensradius:", StringComparison.Ordinal))
                    {
                        if (float.TryParse(line["-- lensradius:".Length..].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lr))
                            lensRadius = lr;
                    }
                    else if (line.StartsWith("-- reticle:", StringComparison.Ordinal))
                    {
                        var coords = line["-- reticle:".Length..].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (coords.Length == 3
                            && float.TryParse(coords[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x)
                            && float.TryParse(coords[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y)
                            && float.TryParse(coords[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var z))
                            reticle = new(x, y, z);
                    }
                    else if (line.StartsWith("-- backup:", StringComparison.Ordinal))
                    {
                        var coords = line["-- backup:".Length..].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (coords.Length == 4
                            && float.TryParse(coords[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var bx)
                            && float.TryParse(coords[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var by)
                            && float.TryParse(coords[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var bz)
                            && float.TryParse(coords[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var br))
                        {
                            backupPos = new(bx, by, bz);
                            backupRoll = br;
                        }
                    }
                }
                if (AttachmentCategory(mount) is not { } category) continue;
                var className = Path.GetFileNameWithoutExtension(file);
                parts.Add(new(category, className, mount, reticle, aimKey.Length > 0 ? aimKey : Cw25AimKey(className), backupPos, backupRoll, lensRadius));
            }
        }
        return parts.DistinctBy(part => part.Class).OrderBy(part => part.Class, StringComparer.Ordinal).ToList();
    }

    /// <summary>Earlier packs added themselves to weapons through MW Base injectors; weapons now list the parts themselves.</summary>
    private static void RemoveOldInjectors(string pack)
    {
        var modules = Path.Combine(pack, "lua", "weapons", "mg_base", "modules");
        var children = Path.Combine(modules, "attachmentss", "cod", "injected");
        if (Directory.Exists(children)) Directory.Delete(children, recursive: true);
        var injectors = Path.Combine(modules, "injectors");
        if (Directory.Exists(injectors)) foreach (var stale in Directory.GetFiles(injectors, "cod_*.lua")) File.Delete(stale);
    }
}
