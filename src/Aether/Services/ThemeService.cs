using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Aether.Core;

namespace Aether.Services;

/// <summary>
/// Loads the three supported visual skin packs and applies them through WPF resources.
/// Packs contain data only (palette and layout metrics); they cannot load code or XAML.
/// A user override may be placed under %LOCALAPPDATA%\\Aether\\Themes\\<pack>.
/// </summary>
public static class ThemeService
{
    public sealed record ThemeVisual(
        string BodyFontFamily,
        string HeadingFontFamily,
        double PanelRadius,
        double CardRadius,
        double ButtonRadius,
        double PosterRadius,
        double PanelPadding,
        double CardPaddingX,
        double CardPaddingY,
        double ButtonPaddingX,
        double ButtonPaddingY,
        double BorderThickness,
        string SurfaceStyle,
        bool AccentGlow);

    public sealed record ThemeStrings(
        string BrandTitle,
        string BrandSubtitle,
        string ThemeButton,
        string ProfileButton,
        string ExitButton,
        string MinimizeButton,
        string ScanButton,
        string AddButton,
        string LibraryHeader,
        string SearchPlaceholder,
        string VideoButton,
        string GovernorOn,
        string GovernorOff,
        string ReadyStatus,
        string SafeStatus,
        string ScanningStatus,
        string LaunchVerb,
        string EmptyLibrary,
        string FiltersAllStores,
        string FiltersAllGenres,
        string Sigil,
        string BrandMotto,
        string ActionsHeader,
        string ActionsHint,
        string FiltersHeader,
        string MonitorHeader,
        string MediaHeader);

    public sealed record ThemeMotion(
        string Style,
        int ThemeTransitionMs,
        int ContentFadeMs,
        int StaggerMs,
        int LaunchPulseMs,
        string Easing);

    public sealed record ThemePalette(
        string Id,
        string DisplayName,
        Color Accent,
        Color AccentHover,
        Color WindowBg,
        Color PanelBg,
        Color PanelBgElevated,
        Color TextMain,
        Color TextMuted,
        Color TextDim,
        Color BorderSubtle,
        Color ProgressTrack,
        Color Success,
        Color Danger,
        ThemeVisual Visual,
        ThemeStrings Strings,
        ThemeMotion Motion);

    private sealed class ThemePackDocument
    {
        public int SchemaVersion { get; set; }
        public string? Id { get; set; }
        public string? DisplayName { get; set; }
        public ThemeColors? Colors { get; set; }
        public ThemeVisualDocument? Visual { get; set; }
        public ThemeStringsDocument? Strings { get; set; }
        public ThemeMotionDocument? Motion { get; set; }
    }

    private sealed class ThemeStringsDocument
    {
        public string? BrandTitle { get; set; }
        public string? BrandSubtitle { get; set; }
        public string? ThemeButton { get; set; }
        public string? ProfileButton { get; set; }
        public string? ExitButton { get; set; }
        public string? MinimizeButton { get; set; }
        public string? ScanButton { get; set; }
        public string? AddButton { get; set; }
        public string? LibraryHeader { get; set; }
        public string? SearchPlaceholder { get; set; }
        public string? VideoButton { get; set; }
        public string? GovernorOn { get; set; }
        public string? GovernorOff { get; set; }
        public string? ReadyStatus { get; set; }
        public string? SafeStatus { get; set; }
        public string? ScanningStatus { get; set; }
        public string? LaunchVerb { get; set; }
        public string? EmptyLibrary { get; set; }
        public string? FiltersAllStores { get; set; }
        public string? FiltersAllGenres { get; set; }
        public string? Sigil { get; set; }
        public string? BrandMotto { get; set; }
        public string? ActionsHeader { get; set; }
        public string? ActionsHint { get; set; }
        public string? FiltersHeader { get; set; }
        public string? MonitorHeader { get; set; }
        public string? MediaHeader { get; set; }
    }

    private sealed class ThemeMotionDocument
    {
        public string? Style { get; set; }
        public int ThemeTransitionMs { get; set; }
        public int ContentFadeMs { get; set; }
        public int StaggerMs { get; set; }
        public int LaunchPulseMs { get; set; }
        public string? Easing { get; set; }
    }

    private sealed class ThemeColors
    {
        public string? Accent { get; set; }
        public string? AccentHover { get; set; }
        public string? WindowBg { get; set; }
        public string? PanelBg { get; set; }
        public string? PanelBgElevated { get; set; }
        public string? TextMain { get; set; }
        public string? TextMuted { get; set; }
        public string? TextDim { get; set; }
        public string? BorderSubtle { get; set; }
        public string? ProgressTrack { get; set; }
        public string? Success { get; set; }
        public string? Danger { get; set; }
    }

    private sealed class ThemeVisualDocument
    {
        public string? BodyFontFamily { get; set; }
        public string? HeadingFontFamily { get; set; }
        public double PanelRadius { get; set; }
        public double CardRadius { get; set; }
        public double ButtonRadius { get; set; }
        public double PosterRadius { get; set; }
        public double PanelPadding { get; set; }
        public double CardPaddingX { get; set; }
        public double CardPaddingY { get; set; }
        public double ButtonPaddingX { get; set; }
        public double ButtonPaddingY { get; set; }
        public double BorderThickness { get; set; }
        public string? SurfaceStyle { get; set; }
        public bool AccentGlow { get; set; }
    }

    private static readonly JsonSerializerOptions PackJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8
    };

    private static readonly IReadOnlyDictionary<string, string> ThemeFolders =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["warhammer"] = "Warhammer",
            ["crimson"] = "Crimson",
            ["warface"] = "Warface"
        };

    private static readonly HashSet<string> AllowedBodyFonts = new(StringComparer.OrdinalIgnoreCase)
    {
        "Segoe UI", "Segoe UI Variable", "Bahnschrift"
    };

    private static readonly HashSet<string> AllowedHeadingFonts = new(StringComparer.OrdinalIgnoreCase)
    {
        "Georgia", "Segoe UI Variable", "Bahnschrift"
    };

    public static readonly IReadOnlyDictionary<string, ThemePalette> BuiltInThemes =
        new Dictionary<string, ThemePalette>(StringComparer.OrdinalIgnoreCase)
        {
            ["warhammer"] = CreateFallback(
                "warhammer", "Warhammer 40,000 — Империум Человечества",
                "#D8B66F", "#F5DDA0", "#080807", "#171511", "#242018",
                "#F3EBDD", "#BBAE96", "#81745D", "#66502E", "#100F0C", "#8FAE78", "#C45140",
                new ThemeVisual("Segoe UI", "Georgia", 1, 1, 1, 1, 16, 14, 11, 16, 9, 1, "imperial", true),
                DefaultStringsWarhammer(), DefaultMotionImperial()),
            ["crimson"] = CreateFallback(
                "crimson", "Crimson — Redline Overdrive",
                "#FF2458", "#FF7896", "#080509", "#170811", "#29101D",
                "#FFF0F4", "#D5A9B7", "#9B6C7C", "#792A49", "#351222", "#59F0A2", "#FF315B",
                new ThemeVisual("Bahnschrift", "Segoe UI Variable", 15, 11, 8, 8, 15, 14, 11, 17, 10, 1, "crimson", true),
                DefaultStringsCrimson(), DefaultMotionCrimson()),
            ["warface"] = CreateFallback(
                "warface", "Warface — Tactical Command",
                "#D8A84E", "#F4CB72", "#080D12", "#121A21", "#1C2933",
                "#EDF3F7", "#A6B7C3", "#748A99", "#3A5668", "#1B2A35", "#53D18A", "#F06464",
                new ThemeVisual("Segoe UI Variable", "Bahnschrift", 3, 2, 1, 1, 13, 11, 8, 14, 8, 1, "tactical", false),
                DefaultStringsWarface(), DefaultMotionTactical())
        };

    public static string? CurrentThemeId { get; private set; }
    private static string? _currentDisplayName;
    public static ThemeStrings CurrentStrings { get; private set; } = DefaultStringsWarface();
    public static ThemeMotion CurrentMotion { get; private set; } = DefaultMotionTactical();
    public static ThemePalette? CurrentPalette { get; private set; }

    public static event EventHandler? ThemeChanged;

    public static void ApplyTheme(string themeId)
    {
        try
        {
            if (!BuiltInThemes.TryGetValue(themeId, out var fallback))
            {
                fallback = BuiltInThemes["warface"];
                themeId = "warface";
            }

            var palette = LoadThemePack(themeId, fallback);
            var app = Application.Current;
            if (app?.Resources is null) return;

            CurrentThemeId = themeId;
            _currentDisplayName = palette.DisplayName;
            CurrentPalette = palette;
            CurrentStrings = palette.Strings;
            CurrentMotion = palette.Motion;
            SetColorResources(app.Resources, palette);
            SetVisualResources(app.Resources, palette);

            SettingsService.Current.ThemeId = themeId;
            if (!SettingsService.TrySave())
                LogService.Warn("Theme was applied for this session, but its selection could not be saved.");

            LogService.Info($"Theme applied: {palette.DisplayName} ({palette.Visual.SurfaceStyle}).");
            ThemeChanged?.Invoke(null, EventArgs.Empty);
            TryApplyCursor(themeId);
        }
        catch (Exception ex)
        {
            LogService.Error("Theme apply failed", ex);
        }
    }

    public static string GetDisplayName(string themeId)
    {
        if (string.Equals(CurrentThemeId, themeId, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(_currentDisplayName))
            return _currentDisplayName;
        return BuiltInThemes.TryGetValue(themeId, out var palette) ? palette.DisplayName : themeId;
    }

    private static ThemePalette CreateFallback(
        string id, string name,
        string accent, string accentHover, string windowBg, string panelBg, string panelBgElevated,
        string textMain, string textMuted, string textDim, string border, string track, string success, string danger,
        ThemeVisual visual, ThemeStrings strings, ThemeMotion motion) => new(
            id, name, ParseColor(accent), ParseColor(accentHover), ParseColor(windowBg),
            ParseColor(panelBg), ParseColor(panelBgElevated), ParseColor(textMain), ParseColor(textMuted),
            ParseColor(textDim), ParseColor(border), ParseColor(track), ParseColor(success), ParseColor(danger),
            visual, strings, motion);

    private static ThemeStrings DefaultStringsWarhammer() => new(
        "AETHER", "· ✠ IMPERIUM · МИЛЛИОНЫ МИРОВ", "Сменить орден", "Военная доктрина", "К ТЕРРЕ", "—",
        "Призвать легионы", "+ ВНЕСТИ РЕЛИКВИЮ", "✠ АРМОРИУМ ИМПЕРИУМА", "Отыскать реликвию или мир…",
        "Сервочереп · обзор", "Эдикт приоритета: действует", "Эдикт приоритета: снят",
        "ИМПЕРИУМ БДИТ · СИСТЕМЫ В НОРМЕ", "САНКТУМ ЗАПЕЧАТАН · БЕЗОПАСНЫЙ РЕЖИМ",
        "СБОР СВЕДЕНИЙ ПО СЕГМЕНТУМУ…", "ЗА ИМПЕРАТОРА", "Армориум пуст. Призовите свои легионы.",
        "Все миры", "Все доктрины", "✠", "AVE IMPERATOR · СЛУЖИ И НЕСИ ВЕРУ",
        "ДЕКРЕТЫ", "ПКМ — выбрать канал запуска (мир-магазин)", "СЕГМЕНТУМЫ",
        "АУГУРНЫЙ СЕРВОМОНИТОР", "СИГНАЛ САНКТУМА · МЕДИА");

    private static ThemeStrings DefaultStringsCrimson() => new(
        "AETHER", "· CRIMSON // OVERDRIVE", "Перегрузка", "Ядро системы", "ABORT", "—",
        "ИМПУЛЬСНЫЙ ПОИСК", "+ В ДОСЬЕ", "КРАСНЫЙ АРСЕНАЛ", "Найти цель…",
        "Медиапоток", "Импульсный режим: активен", "Импульсный режим: отключён",
        "CRIMSON ONLINE // ПУЛЬС СТАБИЛЕН", "ИЗОЛЯЦИЯ АКТИВНА // МОДУЛИ ОТКЛЮЧЕНЫ",
        "СКАНИРОВАНИЕ КРАСНОГО СЕКТОРА…", "EXECUTE", "Арсенал пуст. Добавьте новую цель.",
        "Все каналы", "Все метки", "◈", "REDLINE PROTOCOL · NO LIMITS",
        "КОМАНДЫ", "ПКМ — источник запуска", "КОНТРОЛЬ СЕКТОРА",
        "ПУЛЬС СИСТЕМЫ · LIVE", "НЕЙРОКАНАЛ · MEDIA LINK");

    private static ThemeStrings DefaultStringsWarface() => new(
        "AETHER", "· WARFACE // TACTICAL OPS", "Смена экипировки", "Боевой профиль", "ВЫХОД", "—",
        "СКАНИРОВАТЬ СЕКТОР", "+ ДОБАВИТЬ В ОПЕРАЦИИ", "ЦЕНТР ОПЕРАЦИЙ", "Поиск по оперативной базе…",
        "Тактический видеоканал", "Контроль фона: активен", "Контроль фона: отключён",
        "WARFACE // СИСТЕМЫ ГОТОВЫ", "SAFE MODE // НЕОБЯЗАТЕЛЬНЫЕ МОДУЛИ ОТКЛЮЧЕНЫ",
        "СКАНИРОВАНИЕ ТАКТИЧЕСКОЙ СЕТИ…", "В БОЙ", "Список операций пуст. Добавьте игру.",
        "Все платформы", "Все категории", "⌖", "TACTICAL COMMAND · OPERATION READY",
        "БОЕВОЕ УПРАВЛЕНИЕ", "ПКМ — выбрать платформу запуска", "ФИЛЬТРЫ ЗАДАЧ",
        "ТАКТИЧЕСКАЯ СВОДКА", "КОММС-КАНАЛ · MEDIA");

    private static ThemeMotion DefaultMotionImperial() => new("imperial", 390, 310, 46, 290, "EaseOut");
    private static ThemeMotion DefaultMotionCrimson() => new("crimson", 190, 170, 24, 180, "EaseInOut");
    private static ThemeMotion DefaultMotionTactical() => new("tactical", 145, 130, 14, 125, "EaseOut");

    private static ThemeStrings ParseStrings(ThemeStringsDocument? doc, ThemeStrings fallback)
    {
        if (doc is null) return fallback;
        string P(string? v, string f) => string.IsNullOrWhiteSpace(v) || v.Length > 80 ? f : v.Trim();
        return new ThemeStrings(
            P(doc.BrandTitle, fallback.BrandTitle), P(doc.BrandSubtitle, fallback.BrandSubtitle),
            P(doc.ThemeButton, fallback.ThemeButton), P(doc.ProfileButton, fallback.ProfileButton),
            P(doc.ExitButton, fallback.ExitButton), P(doc.MinimizeButton, fallback.MinimizeButton),
            P(doc.ScanButton, fallback.ScanButton), P(doc.AddButton, fallback.AddButton),
            P(doc.LibraryHeader, fallback.LibraryHeader), P(doc.SearchPlaceholder, fallback.SearchPlaceholder),
            P(doc.VideoButton, fallback.VideoButton), P(doc.GovernorOn, fallback.GovernorOn),
            P(doc.GovernorOff, fallback.GovernorOff), P(doc.ReadyStatus, fallback.ReadyStatus),
            P(doc.SafeStatus, fallback.SafeStatus), P(doc.ScanningStatus, fallback.ScanningStatus),
            P(doc.LaunchVerb, fallback.LaunchVerb), P(doc.EmptyLibrary, fallback.EmptyLibrary),
            P(doc.FiltersAllStores, fallback.FiltersAllStores), P(doc.FiltersAllGenres, fallback.FiltersAllGenres),
            P(doc.Sigil, fallback.Sigil), P(doc.BrandMotto, fallback.BrandMotto),
            P(doc.ActionsHeader, fallback.ActionsHeader), P(doc.ActionsHint, fallback.ActionsHint),
            P(doc.FiltersHeader, fallback.FiltersHeader), P(doc.MonitorHeader, fallback.MonitorHeader),
            P(doc.MediaHeader, fallback.MediaHeader));
    }

    private static ThemeMotion ParseMotion(ThemeMotionDocument? doc, ThemeMotion fallback)
    {
        if (doc is null) return fallback;
        var style = doc.Style is "imperial" or "crimson" or "tactical" ? doc.Style : fallback.Style;
        int Clamp(int v, int min, int max, int def) => v >= min && v <= max ? v : def;
        var easing = doc.Easing is "EaseOut" or "EaseInOut" or "Linear" ? doc.Easing! : fallback.Easing;
        return new ThemeMotion(style,
            Clamp(doc.ThemeTransitionMs, 50, 600, fallback.ThemeTransitionMs),
            Clamp(doc.ContentFadeMs, 50, 600, fallback.ContentFadeMs),
            Clamp(doc.StaggerMs, 0, 80, fallback.StaggerMs),
            Clamp(doc.LaunchPulseMs, 50, 600, fallback.LaunchPulseMs),
            easing);
    }

    private static ThemePalette LoadThemePack(string themeId, ThemePalette fallback)
    {
        if (!ThemeFolders.TryGetValue(themeId, out var folderName)) return fallback;

        // The user-data override wins. Both paths are constructed from an explicit allowlist;
        // arbitrary IDs and path fragments are never accepted from settings or the JSON file.
        var candidates = new[]
        {
            Path.Combine(SettingsService.AppDir, "Themes", folderName, "palette.json"),
            Path.Combine(AppContext.BaseDirectory, "Themes", folderName, "palette.json")
        };

        foreach (var candidate in candidates)
        {
            if (!File.Exists(candidate)) continue;
            try
            {
                var info = new FileInfo(candidate);
                if (info.Length is <= 0 or > 32 * 1024)
                    throw new InvalidDataException("Theme pack must be between 1 byte and 32 KiB.");

                using var stream = new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.Read);
                var pack = JsonSerializer.Deserialize<ThemePackDocument>(stream, PackJsonOptions)
                    ?? throw new InvalidDataException("Theme pack is empty.");
                return ValidateAndBuild(pack, themeId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
            {
                LogService.Warn($"Theme pack '{themeId}' at '{candidate}' is invalid; trying fallback. {ex.Message}");
            }
        }

        return fallback;
    }

    private static ThemePalette ValidateAndBuild(ThemePackDocument pack, string expectedId)
    {
        if (pack.SchemaVersion != 1)
            throw new InvalidDataException("Unsupported theme schemaVersion.");
        if (!string.Equals(pack.Id, expectedId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Theme pack ID does not match its folder.");
        if (string.IsNullOrWhiteSpace(pack.DisplayName) || pack.DisplayName.Length > 64)
            throw new InvalidDataException("Theme displayName is missing or too long.");
        if (pack.Colors is null || pack.Visual is null)
            throw new InvalidDataException("Theme pack must contain colors and visual sections.");

        var c = pack.Colors;
        var v = pack.Visual;
        var bodyFont = RequireAllowed(v.BodyFontFamily, AllowedBodyFonts, "bodyFontFamily");
        var headingFont = RequireAllowed(v.HeadingFontFamily, AllowedHeadingFonts, "headingFontFamily");
        if (v.SurfaceStyle is not ("imperial" or "crimson" or "tactical"))
            throw new InvalidDataException("Unsupported surfaceStyle.");

        ValidateRange(v.PanelRadius, 0, 24, "panelRadius");
        ValidateRange(v.CardRadius, 0, 20, "cardRadius");
        ValidateRange(v.ButtonRadius, 0, 16, "buttonRadius");
        ValidateRange(v.PosterRadius, 0, 16, "posterRadius");
        ValidateRange(v.PanelPadding, 8, 24, "panelPadding");
        ValidateRange(v.CardPaddingX, 4, 24, "cardPaddingX");
        ValidateRange(v.CardPaddingY, 4, 20, "cardPaddingY");
        ValidateRange(v.ButtonPaddingX, 6, 24, "buttonPaddingX");
        ValidateRange(v.ButtonPaddingY, 4, 16, "buttonPaddingY");
        ValidateRange(v.BorderThickness, 0, 2, "borderThickness");

        var visual = new ThemeVisual(
            bodyFont, headingFont, v.PanelRadius, v.CardRadius, v.ButtonRadius, v.PosterRadius,
            v.PanelPadding, v.CardPaddingX, v.CardPaddingY, v.ButtonPaddingX, v.ButtonPaddingY,
            v.BorderThickness, v.SurfaceStyle, v.AccentGlow);

        var fallback = BuiltInThemes.TryGetValue(expectedId, out var fb) ? fb : BuiltInThemes["warface"];
        var strings = ParseStrings(pack.Strings, fallback.Strings);
        var motion = ParseMotion(pack.Motion, fallback.Motion);

        return new ThemePalette(
            expectedId, pack.DisplayName.Trim(), ParseColor(c.Accent), ParseColor(c.AccentHover),
            ParseColor(c.WindowBg), ParseColor(c.PanelBg), ParseColor(c.PanelBgElevated),
            ParseColor(c.TextMain), ParseColor(c.TextMuted), ParseColor(c.TextDim),
            ParseColor(c.BorderSubtle), ParseColor(c.ProgressTrack), ParseColor(c.Success),
            ParseColor(c.Danger), visual, strings, motion);
    }

    private static string RequireAllowed(string? value, HashSet<string> allowlist, string field)
    {
        if (string.IsNullOrWhiteSpace(value) || !allowlist.Contains(value.Trim()))
            throw new InvalidDataException($"Unsupported {field}.");
        return value.Trim();
    }

    private static void ValidateRange(double value, double minimum, double maximum, string field)
    {
        if (!double.IsFinite(value) || value < minimum || value > maximum)
            throw new InvalidDataException($"Invalid {field} value.");
    }

    private static Color ParseColor(string? value)
    {
        if (value is null || !Regex.IsMatch(value, "^#[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant))
            throw new InvalidDataException("Theme colors must use #RRGGBB notation.");

        return Color.FromRgb(
            Convert.ToByte(value.Substring(1, 2), 16),
            Convert.ToByte(value.Substring(3, 2), 16),
            Convert.ToByte(value.Substring(5, 2), 16));
    }

    private static void SetColorResources(ResourceDictionary resources, ThemePalette palette)
    {
        resources["AccentColor"] = palette.Accent;
        resources["Accent"] = new SolidColorBrush(palette.Accent);
        resources["AccentHover"] = new SolidColorBrush(palette.AccentHover);
        resources["AccentSoft"] = new SolidColorBrush(Color.FromArgb(0x33, palette.Accent.R, palette.Accent.G, palette.Accent.B));
        resources["WindowBg"] = new SolidColorBrush(palette.WindowBg);
        resources["PanelBg"] = new SolidColorBrush(palette.PanelBg);
        resources["PanelBgElevated"] = new SolidColorBrush(palette.PanelBgElevated);
        resources["TextMain"] = new SolidColorBrush(palette.TextMain);
        resources["TextMuted"] = new SolidColorBrush(palette.TextMuted);
        resources["TextDim"] = new SolidColorBrush(palette.TextDim);
        resources["BorderSubtle"] = new SolidColorBrush(palette.BorderSubtle);
        resources["ProgressTrack"] = new SolidColorBrush(palette.ProgressTrack);
        resources["Success"] = new SolidColorBrush(palette.Success);
        resources["Danger"] = new SolidColorBrush(palette.Danger);
    }

    private static void SetVisualResources(ResourceDictionary resources, ThemePalette palette)
    {
        var visual = palette.Visual;

        resources["ThemeBodyFontFamily"] = new FontFamily(visual.BodyFontFamily);
        resources["ThemeHeadingFontFamily"] = new FontFamily(visual.HeadingFontFamily);
        resources["PanelCornerRadius"] = new CornerRadius(visual.PanelRadius);
        resources["CardCornerRadius"] = new CornerRadius(visual.CardRadius);
        resources["ButtonCornerRadius"] = new CornerRadius(visual.ButtonRadius);
        resources["PosterCornerRadius"] = new CornerRadius(visual.PosterRadius);
        resources["PanelPadding"] = new Thickness(visual.PanelPadding);
        resources["CardPadding"] = new Thickness(visual.CardPaddingX, visual.CardPaddingY, visual.CardPaddingX, visual.CardPaddingY);
        resources["ButtonPadding"] = new Thickness(visual.ButtonPaddingX, visual.ButtonPaddingY, visual.ButtonPaddingX, visual.ButtonPaddingY);
        resources["ThemePanelBorderThickness"] = new Thickness(visual.BorderThickness);
        resources["ThemeControlCornerRadius"] = new CornerRadius(Math.Max(3, visual.ButtonRadius - 1));
        resources["ThemePanelBorderBrush"] = Solid(palette.BorderSubtle);
        resources["ThemeSegmentSurfaceBrush"] = Solid(Blend(palette.PanelBgElevated, palette.WindowBg, 0.12));
        resources["ThemeSegmentSelectedBrush"] = Solid(Blend(palette.PanelBgElevated, palette.Accent, visual.SurfaceStyle == "crimson" ? 0.34 : 0.25));
        resources["ThemeSegmentHoverBrush"] = Solid(Blend(palette.PanelBgElevated, palette.Accent, 0.17));
        resources["ThemeSegmentTextBrush"] = Solid(Blend(palette.TextMuted, palette.TextMain, 0.35));
        resources["ThemeSegmentSelectedTextBrush"] = Solid(palette.TextMain);
        resources["ThemeComboSurfaceBrush"] = Solid(Blend(palette.PanelBgElevated, palette.WindowBg, 0.08));
        resources["ThemeComboPopupBrush"] = Solid(Blend(palette.PanelBg, palette.WindowBg, 0.16));
        resources["ThemeComboItemHoverBrush"] = Solid(Blend(palette.PanelBgElevated, palette.Accent, 0.22));
        resources["ThemeSliderTrackBrush"] = Solid(Blend(palette.BorderSubtle, palette.PanelBgElevated, 0.35));
        resources["ThemeSliderFillBrush"] = Solid(palette.Accent);
        resources["ThemeSliderThumbBrush"] = Solid(palette.TextMain);
        resources["ThemeSliderThumbBorderBrush"] = Solid(palette.AccentHover);
        resources["ThemeBackdropBrush"] = CreateBackdrop(palette);
        resources["ThemeAmbientGlowBrush"] = CreateAmbientGlow(palette);
        resources["ThemeAmbientLineBrush"] = Solid(Color.FromArgb(0x55,
            palette.Accent.R, palette.Accent.G, palette.Accent.B));
        resources["ThemeEmblemBrush"] = Solid(Color.FromArgb(
            (byte)(visual.SurfaceStyle == "imperial" ? 0x22 : visual.SurfaceStyle == "crimson" ? 0x24 : 0x1B),
            palette.Accent.R, palette.Accent.G, palette.Accent.B));
        resources["ThemeHeaderPlateBrush"] = Solid(Color.FromArgb(0x35,
            palette.Accent.R, palette.Accent.G, palette.Accent.B));
        resources["ThemeSigilText"] = palette.Strings.Sigil;
        resources["ThemeMottoText"] = palette.Strings.BrandMotto;
        resources["ThemeLaunchButtonText"] = palette.Strings.LaunchVerb;
        resources["ThemePanelCaptionBrush"] = Solid(Color.FromArgb(0xB8,
            palette.Accent.R, palette.Accent.G, palette.Accent.B));
        var shadow = new DropShadowEffect
        {
            Color = palette.Accent,
            BlurRadius = visual.AccentGlow ? 18 : 7,
            ShadowDepth = 0,
            Opacity = visual.AccentGlow ? 0.16 : 0.06
        };
        if (shadow.CanFreeze) shadow.Freeze();
        resources["ThemePanelShadow"] = shadow;
        resources["ThemeHeaderAccentWidth"] = visual.SurfaceStyle == "imperial" ? 4d : visual.SurfaceStyle == "crimson" ? 7d : 5d;
        resources["ThemeHeaderAccentHeight"] = visual.SurfaceStyle == "imperial" ? 28d : 22d;
        resources["ThemeMotionStyle"] = palette.Motion.Style;
        resources["ThemeSurfaceStyle"] = visual.SurfaceStyle;
        resources["ThemePanelSurfaceBrush"] = visual.SurfaceStyle switch
        {
            "imperial" => new LinearGradientBrush(Blend(palette.PanelBg, palette.Accent, 0.075), Blend(palette.PanelBg, Color.FromRgb(0x4A, 0x2F, 0x1B), 0.10), 90),
            "crimson" => new LinearGradientBrush(Blend(palette.PanelBg, palette.Accent, 0.12), Blend(palette.PanelBg, Color.FromRgb(0x3B, 0x0B, 0x1C), 0.12), 90),
            _ => new LinearGradientBrush(Blend(palette.PanelBg, Color.FromRgb(0x2F, 0x4A, 0x5C), 0.16), Blend(palette.PanelBg, Color.FromRgb(0x0C, 0x13, 0x19), 0.10), 90)
        };
        resources["ThemeCardSurfaceBrush"] = visual.SurfaceStyle switch
        {
            "imperial" => new LinearGradientBrush(Blend(palette.PanelBgElevated, palette.Accent, 0.10), palette.PanelBgElevated, 90),
            "crimson" => new LinearGradientBrush(Blend(palette.PanelBgElevated, palette.Accent, 0.16), palette.PanelBgElevated, 90),
            _ => new LinearGradientBrush(Blend(palette.PanelBgElevated, Color.FromRgb(0x35, 0x54, 0x68), 0.15), palette.PanelBgElevated, 90)
        };
        resources["ThemeHeaderSurfaceBrush"] = visual.SurfaceStyle switch
        {
            "imperial" => new LinearGradientBrush(Blend(palette.WindowBg, Color.FromRgb(0x35, 0x24, 0x12), 0.10), Blend(palette.WindowBg, palette.Accent, 0.09), 0),
            "crimson" => new LinearGradientBrush(Blend(palette.WindowBg, Color.FromRgb(0x36, 0x08, 0x1A), 0.12), Blend(palette.WindowBg, palette.Accent, 0.13), 0),
            _ => new LinearGradientBrush(Blend(palette.WindowBg, Color.FromRgb(0x12, 0x24, 0x30), 0.14), Blend(palette.WindowBg, Color.FromRgb(0x35, 0x4A, 0x5B), 0.10), 0)
        };

        SetGameLibraryResources(resources, palette);
    }

    /// <summary>
    /// Publishes an independent, high-contrast visual language for game rows. The title
    /// brush is intentionally brighter than general body text so game names never inherit
    /// a dark/black text style from a parent control or a theme override.
    /// </summary>
    private static void SetGameLibraryResources(ResourceDictionary resources, ThemePalette palette)
    {
        var style = palette.Visual.SurfaceStyle;
        var imperial = style == "imperial";
        var crimson = style == "crimson";

        var titleLight = imperial
            ? Color.FromRgb(0xFF, 0xF2, 0xD6)
            : crimson
                ? Color.FromRgb(0xFF, 0xF3, 0xF7)
                : Color.FromRgb(0xF2, 0xF8, 0xFC);
        var titleDeep = imperial
            ? Color.FromRgb(0xE2, 0xBD, 0x79)
            : crimson
                ? Color.FromRgb(0xFF, 0x77, 0x9D)
                : Color.FromRgb(0xA8, 0xD8, 0xEA);
        var kicker = imperial
            ? Color.FromRgb(0xD8, 0xB6, 0x6F)
            : crimson
                ? Color.FromRgb(0xFF, 0x83, 0xA2)
                : Color.FromRgb(0x91, 0xC4, 0xDD);
        var cardTint = imperial
            ? Color.FromRgb(0x55, 0x3D, 0x20)
            : crimson
                ? Color.FromRgb(0x4A, 0x12, 0x2A)
                : Color.FromRgb(0x2D, 0x4A, 0x5A);
        var cardBase = Blend(palette.PanelBgElevated, cardTint, imperial ? 0.13 : crimson ? 0.17 : 0.15);
        var cardDeep = Blend(palette.PanelBg, cardTint, imperial ? 0.15 : crimson ? 0.16 : 0.17);
        var hoverBase = Blend(palette.PanelBgElevated, palette.Accent, imperial ? 0.19 : crimson ? 0.23 : 0.20);
        var hoverDeep = Blend(palette.PanelBg, palette.Accent, imperial ? 0.13 : crimson ? 0.17 : 0.15);
        var posterTop = Blend(palette.PanelBgElevated, palette.Accent, imperial ? 0.15 : crimson ? 0.20 : 0.17);
        var posterBottom = Blend(palette.WindowBg, cardTint, 0.22);

        resources["ThemeGameTitleBrush"] = Gradient(titleLight, titleDeep, 0);
        resources["ThemeGameTitlePlateBrush"] = Solid(Color.FromArgb(
            (byte)(imperial ? 0x24 : crimson ? 0x2D : 0x29),
            palette.Accent.R, palette.Accent.G, palette.Accent.B));
        resources["ThemeGameTitleBorderBrush"] = Solid(Color.FromArgb(
            (byte)(imperial ? 0x76 : crimson ? 0x8A : 0x78),
            titleDeep.R, titleDeep.G, titleDeep.B));
        resources["ThemeGameTitleSigilBrush"] = Solid(titleDeep);
        resources["ThemeGameKickerBrush"] = Solid(kicker);
        resources["ThemeGameCardBrush"] = Gradient(cardBase, cardDeep, 90);
        resources["ThemeGameCardHoverBrush"] = Gradient(hoverBase, hoverDeep, 90);
        resources["ThemeGameCardSelectedBrush"] = Gradient(
            Blend(hoverBase, palette.Accent, 0.10), Blend(hoverDeep, palette.Accent, 0.08), 90);
        resources["ThemeGameCardBorderBrush"] = Solid(Color.FromArgb(
            (byte)(imperial ? 0x70 : crimson ? 0x74 : 0x78),
            palette.Accent.R, palette.Accent.G, palette.Accent.B));
        resources["ThemeGameCardHoverBorderBrush"] = Solid(titleDeep);
        resources["ThemeGameRailBrush"] = Solid(titleDeep);
        resources["ThemeGamePosterBrush"] = Gradient(posterTop, posterBottom, 90);
        resources["ThemeGamePosterFrameBrush"] = Solid(Color.FromArgb(0xB8,
            palette.Accent.R, palette.Accent.G, palette.Accent.B));
        resources["ThemeGamePosterRailBrush"] = Solid(titleDeep);
        resources["ThemeGameMetaBrush"] = Solid(palette.TextMuted);
        resources["ThemeGameSourceBrush"] = Solid(titleDeep);
        resources["ThemeGameMetaPillBrush"] = Solid(Color.FromArgb(0x38,
            palette.Accent.R, palette.Accent.G, palette.Accent.B));

        var titleGlow = new DropShadowEffect
        {
            Color = palette.Accent,
            BlurRadius = imperial ? 8 : crimson ? 13 : 5,
            ShadowDepth = 0,
            Opacity = imperial ? 0.28 : crimson ? 0.40 : 0.16
        };
        if (titleGlow.CanFreeze) titleGlow.Freeze();
        resources["ThemeGameTitleGlow"] = titleGlow;

        resources["ThemeGameTitleSigilText"] = imperial ? "✠" : crimson ? "◈" : "⌖";
        resources["ThemeGameKickerText"] = imperial
            ? "АРХИВ ИМПЕРИУМА // ЗАПИСЬ"
            : crimson
                ? "REDLINE // TARGET FILE"
                : "TACTICAL OPS // GAME RECORD";
        resources["ThemeGamePosterFallbackText"] = imperial ? "✠" : crimson ? "◈" : "⌖";
    }

    private static LinearGradientBrush Gradient(Color start, Color end, double angle)
    {
        var brush = new LinearGradientBrush(start, end, angle);
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }

    private static Brush CreateBackdrop(ThemePalette palette)
    {
        var secondary = palette.Visual.SurfaceStyle switch
        {
            "imperial" => Color.FromRgb(0x52, 0x35, 0x1B),
            "crimson" => Color.FromRgb(0x53, 0x0A, 0x27),
            _ => Color.FromRgb(0x17, 0x31, 0x40)
        };
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        brush.GradientStops.Add(new GradientStop(Blend(palette.WindowBg, secondary, 0.20), 0));
        brush.GradientStops.Add(new GradientStop(Blend(palette.WindowBg, palette.Accent, 0.035), 0.52));
        brush.GradientStops.Add(new GradientStop(palette.WindowBg, 1));
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }

    private static RadialGradientBrush CreateAmbientGlow(ThemePalette palette)
    {
        var style = palette.Visual.SurfaceStyle;
        var centerAlpha = style == "crimson" ? (byte)0x35 : style == "imperial" ? (byte)0x2B : (byte)0x22;
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(centerAlpha,
            palette.Accent.R, palette.Accent.G, palette.Accent.B), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0,
            palette.Accent.R, palette.Accent.G, palette.Accent.B), 1));
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }

    private static SolidColorBrush Solid(Color color)
    {
        var brush = new SolidColorBrush(color);
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }

    private static Color Blend(Color baseColor, Color overlay, double amount) => Color.FromRgb(
        (byte)Math.Clamp(Math.Round(baseColor.R * (1 - amount) + overlay.R * amount), 0, 255),
        (byte)Math.Clamp(Math.Round(baseColor.G * (1 - amount) + overlay.G * amount), 0, 255),
        (byte)Math.Clamp(Math.Round(baseColor.B * (1 - amount) + overlay.B * amount), 0, 255));

    private static void TryApplyCursor(string themeId)
    {
        try
        {
            if (!ThemeFolders.TryGetValue(themeId, out var folderName)) return;
            var candidates = new[]
            {
                Path.Combine(SettingsService.AppDir, "Themes", folderName, "cursors"),
                Path.Combine(AppContext.BaseDirectory, "Themes", folderName, "cursors")
            };
            foreach (var dir in candidates)
            {
                var arrow = Path.Combine(dir, "arrow.cur");
                if (!File.Exists(arrow)) arrow = Path.Combine(dir, "cursor.cur");
                if (!File.Exists(arrow)) continue;
                using var stream = File.OpenRead(arrow);
                var cursor = new System.Windows.Input.Cursor(stream);
                if (Application.Current?.MainWindow is not null)
                    Application.Current.MainWindow.Cursor = cursor;
                return;
            }
        }
        catch (Exception ex)
        {
            LogService.Warn("Theme cursor not applied: " + ex.Message);
        }
    }
}
