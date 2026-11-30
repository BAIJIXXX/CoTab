using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CoTab.Models;

namespace CoTab.Helpers;

/// <summary>
/// Optional appearance theme: palette values for the knobs the personalisation page
/// already exposes, plus a few decorative layers the classic look leaves empty.
/// Switching a theme only writes these values into the settings, so every colour can
/// still be tweaked afterwards without the theme snapping back.
/// </summary>
public sealed class ThemePreset
{
    public required string PanelColor { get; init; }
    public required double PanelOpacity { get; init; }
    public required string SettingsColor { get; init; }
    public required string CloseColor { get; init; }
    public required string AddColor { get; init; }
    public required string NoteFillColor { get; init; }
    public required string NoteFontColor { get; init; }

    /// <summary>Neon edge colour for the panel border and the collapsed tab.</summary>
    public required Color EdgeColor { get; init; }

    /// <summary>Accent used by the AI assistant window, so both windows match.</summary>
    public string? AiAccentColor { get; init; }

    // Lazily resolved artwork, so a missing file degrades to a plain colour panel.
    private BitmapImage? _scanlines;
    private BitmapImage? _thumbnail;

    public BitmapImage? Scanlines => _scanlines ??= ThemePresets.TryLoad("closure-scanlines.png");
    public BitmapImage? Thumbnail => _thumbnail ??= ThemePresets.TryLoad("closure-thumb.png");
}

public static class ThemePresets
{
    /// <summary>Arknights "全能的可露希尔" stronghold terminal palette.</summary>
    public static readonly ThemePreset ClosureTerminal = new()
    {
        PanelColor = "#0B1020",
        PanelOpacity = 0.92,
        SettingsColor = "#9EEBFF",
        CloseColor = "#9EEBFF",
        AddColor = "#FFB6EC",
        NoteFillColor = "#14203A",
        NoteFontColor = "#DDF3FF",
        EdgeColor = Color.FromRgb(0x5F, 0xE8, 0xFF),
        AiAccentColor = "#5FE8FF"
    };

    public static ThemePreset? For(AppTheme theme) => theme switch
    {
        AppTheme.ClosureTerminal => ClosureTerminal,
        _ => null
    };

    /// <summary>Artwork that only the closure theme draws; resolved next to the exe.</summary>
    public static string AssetPath(string fileName)
        => Path.Combine(AppContext.BaseDirectory, "Assets", "Theme", fileName);

    public static BitmapImage? TryLoad(string fileName)
    {
        try
        {
            var path = AssetPath(fileName);
            if (!File.Exists(path)) return null;

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path, UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }
}
