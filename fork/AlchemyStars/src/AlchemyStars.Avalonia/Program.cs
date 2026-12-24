using Avalonia;
using System.Globalization;

namespace AlchemyStars.Avalonia;

internal static class Program
{
    internal static bool StartupSmokeRequested { get; private set; }
    internal static bool DesktopSmokeRequested { get; private set; }
    internal static bool AppearanceSmokeRequested { get; private set; }
    internal static bool CustomAppearanceSmokeRequested { get; private set; }
    internal static bool AppearanceSamplesSmokeRequested { get; private set; }
    internal static string? RenderSmokePath { get; private set; }
    internal static bool ZoomOutPreviewForRender { get; private set; }
    internal static bool UbuntuThemeSmokeRequested { get; private set; }
    internal static PixelSize? RenderSmokeSize { get; private set; }
    internal static WorkspacePage? RenderSmokePage { get; private set; }
    internal static string? RenderDialogKind { get; private set; }
    internal static string? StartupProjectPath { get; private set; }
    internal static bool AccessibilitySmokeRequested { get; private set; }
    internal static bool AccessibilityInteractionSmokeRequested { get; private set; }
    internal static string? PreviewSmokePath { get; private set; }
    internal static bool BuildPreviewSmoke { get; private set; }
    internal static bool FirstPersonPreviewRequested { get; private set; }
    internal static string? ExternalLinkLogPath { get; private set; }
    internal static string? UpdateResultPath { get; private set; }
    internal static bool UtilitiesSmokeRequested { get; private set; }
    internal static bool ShortcutsSmokeRequested { get; private set; }
    internal static bool TextMenuSmokeRequested { get; private set; }
    internal static bool InspectorSmokeRequested { get; private set; }
    internal static bool WindowChromeSmokeRequested { get; private set; }
    internal static bool SharedBaseBatchSmokeRequested { get; private set; }
    internal static bool CodWeaponDbUiSmokeRequested { get; private set; }
    internal static bool ModelMergerUiSmokeRequested { get; private set; }
    internal static string? ModelMergerPreviewUiPath { get; private set; }
    /// <summary>Opt-in: the COD smokes additionally query the real Call of Duty Wiki.</summary>
    internal static bool CodWeaponDbLiveRequested { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--apply-update") return UpdateInstaller.Run(args);
        if (args.Contains("--update-self-test", StringComparer.OrdinalIgnoreCase)) return UpdateSelfTest.Run();
        if (args.Contains("--update-helper-self-test", StringComparer.OrdinalIgnoreCase)) return UpdateSelfTest.RunHelper();
        if (args.Length > 0 && args[0] == "--update-launch-self-test") return UpdateSelfTest.RunLauncher(args);
        if (args.Contains("--update-check-smoke", StringComparer.OrdinalIgnoreCase)) return UpdateSelfTest.RunLiveCheck();
        var cultureName = GetOption(args, "--culture");
        if (cultureName is not null)
        {
            var culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
        }

        if (args.Contains("--self-test", StringComparer.OrdinalIgnoreCase))
            return SelfTest.Run();
        if (args.Contains("--model-merger-preview-smoke", StringComparer.OrdinalIgnoreCase))
            return ModelMergerPreviewSmoke.Run(args);
        if (GetOption(args, "--model-merger-service-smoke") is { } mergerOutput)
        {
            try { ModelMergerServiceSmoke.RunAsync(mergerOutput).GetAwaiter().GetResult(); return 0; }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        var qcIndex = Array.IndexOf(args, "--qc-smoke");
        if (qcIndex >= 0) return QcSmoke.Run(args.Skip(qcIndex + 1).ToArray());
        if (GetOption(args, "--cw25-smoke") is { } cw25Output) return QcSmoke.RunCw25Synthetic(cw25Output);
        if (GetOption(args, "--legacy-turnkey-smoke") is { } legacySmokeWeapon)
            return QcSmoke.RunLegacyTurnkeySmoke(
                legacySmokeWeapon,
                splitByCategory: !args.Contains("--single-addon", StringComparer.OrdinalIgnoreCase),
                packPrefix: GetOption(args, "--pack-prefix") ?? "cw25_iw7");
        // --legacy-build <iw7_x_mp,...|all-cached> [--no-compile] [--author <name>] [--single-addon] [--pack-prefix <prefix>]: regenerate into CW 2.5 split or single addon(s).
        if (GetOption(args, "--legacy-build") is { } legacyBuildWeapons)
        {
            var env = LegacyCodTurnkeyService.DetectEnvironment();
            var split = !args.Contains("--single-addon", StringComparer.OrdinalIgnoreCase);
            return QcSmoke.RunLegacyTurnkeySmoke(legacyBuildWeapons, split ? env.GmodAddonsDir : env.DefaultAddonOutput,
                compile: !args.Contains("--no-compile", StringComparer.OrdinalIgnoreCase),
                forceReExtract: args.Contains("--force-extract", StringComparer.OrdinalIgnoreCase),
                author: GetOption(args, "--author") ?? "",
                splitByCategory: split,
                packPrefix: GetOption(args, "--pack-prefix") ?? "cw25_iw7");
        }
        // --legacy-build-taunts [1p|3p|both] [--force-extract] [--no-compile] [--author <name>] [--addons-root <dir>]
        if (GetOption(args, "--legacy-build-taunts") is { } tauntMode)
        {
            try
            {
                return LegacyCodTauntService.BuildIw7TauntPacks(
                    mode: tauntMode.ToLowerInvariant(),
                    compile: !args.Contains("--no-compile", StringComparer.OrdinalIgnoreCase),
                    forceExtract: args.Contains("--force-extract", StringComparer.OrdinalIgnoreCase),
                    author: GetOption(args, "--author") ?? "",
                    addonsRootOverride: GetOption(args, "--addons-root"),
                    log: Console.WriteLine);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
        // --legacy-build-shield <iw7_bullcharge> [--force-extract] [--no-compile] [--addons-root <dir>]
        if (GetOption(args, "--legacy-build-shield") is { } shieldId)
        {
            try
            {
                return LegacyCodShieldService.BuildShieldAddon(
                    shieldId: shieldId.ToLowerInvariant(),
                    compile: !args.Contains("--no-compile", StringComparer.OrdinalIgnoreCase),
                    forceExtract: args.Contains("--force-extract", StringComparer.OrdinalIgnoreCase),
                    addonsRootOverride: GetOption(args, "--addons-root"),
                    log: Console.WriteLine);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
        // --legacy-build-rc8 [--force-extract] [--no-compile] [--addons-root <dir>]
        if (args.Contains("--legacy-build-rc8", StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                return LegacyCodRc8Service.BuildRc8Addon(
                    compile: !args.Contains("--no-compile", StringComparer.OrdinalIgnoreCase),
                    forceExtract: args.Contains("--force-extract", StringComparer.OrdinalIgnoreCase),
                    addonsRootOverride: GetOption(args, "--addons-root"),
                    log: Console.WriteLine);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
        if (args.Contains("--legacy-rebuild-cached", StringComparer.OrdinalIgnoreCase))
        {
            var env = LegacyCodTurnkeyService.DetectEnvironment();
            var split = !args.Contains("--single-addon", StringComparer.OrdinalIgnoreCase);
            return QcSmoke.RunLegacyTurnkeySmoke("all-cached", split ? env.GmodAddonsDir : env.DefaultAddonOutput,
                author: GetOption(args, "--author") ?? "",
                splitByCategory: split,
                packPrefix: GetOption(args, "--pack-prefix") ?? "cw25_iw7");
        }
        // --legacy-split-addon <sourceDir> [--addons-root <dir>] [--pack-prefix <prefix>] [--delete-source]
        if (GetOption(args, "--legacy-split-addon") is { } splitSource)
        {
            try
            {
                var env = LegacyCodTurnkeyService.DetectEnvironment();
                var targetRoot = GetOption(args, "--addons-root") ?? env.GmodAddonsDir;
                var prefix = GetOption(args, "--pack-prefix") ?? "cw25_iw7";
                var deleteSource = args.Contains("--delete-source", StringComparer.OrdinalIgnoreCase);
                LegacyCodTurnkeyService.SplitMonolithicAddon(splitSource, targetRoot, prefix, Console.WriteLine, deleteSource);
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
        var attachmentPackIndex = Array.IndexOf(args, "--att-pack-smoke");
        if (attachmentPackIndex >= 0) return AttachmentPackSmoke.Run(args.Skip(attachmentPackIndex + 1).ToArray());
        if (GetOption(args, "--axis-smoke") is { } axisDirectory)
        {
            try { CastAxisSmoke.Run(axisDirectory, args.Contains("--fbx")); return 0; }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        var gripIndex = Array.IndexOf(args, "--grip-smoke");
        if (gripIndex >= 0) return GripSmoke.Run(args.Skip(gripIndex + 1).ToArray());
        var combinedIndex = Array.IndexOf(args, "--combined-dual-smoke");
        if (combinedIndex >= 0) return CombinedDualSmoke.Run(args.Skip(combinedIndex + 1).ToArray());
        var dualIndex = Array.IndexOf(args, "--dual-smoke");
        if (dualIndex >= 0) return DualWieldSmoke.Run(args.Skip(dualIndex + 1).ToArray());
        var codDbIndex = Array.IndexOf(args, "--cod-weapon-db-smoke");
        if (codDbIndex >= 0) return CodWeaponDbSmoke.Run(args.Skip(codDbIndex + 1).ToArray());
        var assetPairIndex = Array.IndexOf(args, "--asset-pair-smoke");
        if (assetPairIndex >= 0) return AssetPairSmoke.Run(args.Skip(assetPairIndex + 1).ToArray());
        if (GetOption(args, "--preview-test") is { } previewTest)
            return SelfTest.RunPreview(previewTest, GetOption(args, "--skeleton-project"));

        var hawkArgumentIndex = Array.FindIndex(args, argument =>
            argument.Equals("--hawk-smoke", StringComparison.OrdinalIgnoreCase));
        if (hawkArgumentIndex >= 0)
            return SelfTest.RunHawk(args.Skip(hawkArgumentIndex + 1).ToArray());

        var modelExportArgumentIndex = Array.FindIndex(args, argument =>
            argument.Equals("--model-export-smoke", StringComparison.OrdinalIgnoreCase));
        if (modelExportArgumentIndex >= 0)
            return SelfTest.RunModelExport(args.Skip(modelExportArgumentIndex + 1).ToArray());

        var projectArgumentIndex = Array.FindIndex(args, argument =>
            argument.Equals("--project-smoke", StringComparison.OrdinalIgnoreCase));
        if (projectArgumentIndex >= 0)
            return SelfTest.RunProject(args.Skip(projectArgumentIndex + 1).ToArray());

        var renderPath = GetOption(args, "--render-smoke");
        ZoomOutPreviewForRender = renderPath is not null && args.Contains("--preview-zoom-out", StringComparer.OrdinalIgnoreCase);
        UbuntuThemeSmokeRequested = args.Contains("--ubuntu-theme-smoke", StringComparer.OrdinalIgnoreCase);
        DesktopSmokeRequested = args.Contains("--desktop-smoke", StringComparer.OrdinalIgnoreCase);
        AppearanceSmokeRequested = args.Contains("--appearance-smoke", StringComparer.OrdinalIgnoreCase);
        CustomAppearanceSmokeRequested = args.Contains("--custom-appearance-smoke", StringComparer.OrdinalIgnoreCase);
        AppearanceSamplesSmokeRequested = args.Contains("--appearance-samples-smoke", StringComparer.OrdinalIgnoreCase);
        RenderSmokePath = renderPath is not null
            ? Path.GetFullPath(renderPath)
            : null;
        var renderSize = GetOption(args, "--window-size");
        RenderSmokeSize = renderSize is null ? null : ParseSize(renderSize);
        RenderSmokePage = ParsePage(GetOption(args, "--page"));
        RenderDialogKind = GetOption(args, "--dialog");
        PreviewSmokePath = GetOption(args, "--preview-cast");
        BuildPreviewSmoke = args.Contains("--build-preview", StringComparer.OrdinalIgnoreCase);
        FirstPersonPreviewRequested = args.Contains("--first-person-preview", StringComparer.OrdinalIgnoreCase);
        AccessibilitySmokeRequested = args.Contains("--accessibility-smoke", StringComparer.OrdinalIgnoreCase);
        AccessibilityInteractionSmokeRequested = args.Contains("--accessibility-interaction-smoke", StringComparer.OrdinalIgnoreCase);
        ExternalLinkLogPath = GetOption(args, "--external-link-log");
        UpdateResultPath = GetOption(args, "--update-result");
        UtilitiesSmokeRequested = args.Contains("--utilities-smoke", StringComparer.OrdinalIgnoreCase);
        ShortcutsSmokeRequested = args.Contains("--shortcuts-smoke", StringComparer.OrdinalIgnoreCase);
        TextMenuSmokeRequested = args.Contains("--textmenu-smoke", StringComparer.OrdinalIgnoreCase);
        InspectorSmokeRequested = args.Contains("--inspector-smoke", StringComparer.OrdinalIgnoreCase);
        WindowChromeSmokeRequested = args.Contains("--window-chrome-smoke", StringComparer.OrdinalIgnoreCase);
        SharedBaseBatchSmokeRequested = args.Contains("--shared-base-batch-smoke", StringComparer.OrdinalIgnoreCase);
        CodWeaponDbUiSmokeRequested = args.Contains("--cod-weapon-db-ui-smoke", StringComparer.OrdinalIgnoreCase);
        ModelMergerUiSmokeRequested = args.Contains("--model-merger-ui-smoke", StringComparer.OrdinalIgnoreCase);
        ModelMergerPreviewUiPath = GetOption(args, "--model-merger-preview-ui");
        CodWeaponDbLiveRequested = args.Contains("--cod-weapon-db-live", StringComparer.OrdinalIgnoreCase);
        StartupProjectPath = args
            .Where(argument => !argument.StartsWith("--", StringComparison.Ordinal))
            .FirstOrDefault(argument => string.Equals(Path.GetExtension(argument), ".aprj", StringComparison.OrdinalIgnoreCase) && File.Exists(argument));
        StartupSmokeRequested = RenderSmokePath is not null
            || args.Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder
        .Configure<App>()
        .UsePlatformDetect()
        .LogToTrace();

    private static string? GetOption(IReadOnlyList<string> arguments, string name)
    {
        for (var index = 0; index < arguments.Count - 1; index++)
        {
            if (arguments[index].Equals(name, StringComparison.OrdinalIgnoreCase))
                return arguments[index + 1];
        }
        return null;
    }

    private static PixelSize ParseSize(string value)
    {
        var separator = value.IndexOfAny(['x', 'X']);
        if (separator <= 0
            || !int.TryParse(value.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out var width)
            || !int.TryParse(value.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var height)
            || width < 900
            || height < 600)
        {
            throw new ArgumentException("Window size must be WIDTHxHEIGHT and at least 900x600.", nameof(value));
        }
        return new PixelSize(width, height);
    }

    private static WorkspacePage? ParsePage(string? value) => value?.ToLowerInvariant() switch
    {
        "animations" => WorkspacePage.Animations,
        "parts" => WorkspacePage.ModelParts,
        "dual" => WorkspacePage.DualAnimations,
        "cod-weapons" => WorkspacePage.CodWeaponDb,
        "model-merger" => WorkspacePage.ModelMerger,
        "qc" => WorkspacePage.QcGenerator,
        "legacy-qc" => WorkspacePage.LegacyQcGenerator,
        "settings" => WorkspacePage.Settings,
        "about" => WorkspacePage.About,
        _ => null,
    };
}
