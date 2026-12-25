using System;
using System.Globalization;
using System.IO;
using ActiveWindowDockBand.Core;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace ActiveWindowDockBand.Helpers;

internal sealed partial class SettingsManager : JsonSettingsManager
{
    private const string Namespace = "ActiveWindowDockBand";
    private const int DefaultMaxTitleLength = WindowTitleFormatter.DefaultMaxTitleLength;
    private const string DefaultDesktopFallbackText = "Desktop";

    private static string Namespaced(string propertyName) => $"{Namespace}.{propertyName}";

    private readonly TextSetting _maxTitleLength = new(
        Namespaced(nameof(MaxTitleLength)),
        "Max title length",
        "Maximum characters shown before truncating with an ellipsis (10–200). Set to 0 with adaptive width for automatic safety cap (120).",
        DefaultMaxTitleLength.ToString(CultureInfo.InvariantCulture));

    private readonly ToggleSetting _normalizeTitles = new(
        Namespaced(nameof(NormalizeTitles)),
        "Normalize app titles (Linux style)",
        "Formats active window titles cleanly as \"App — Context\" (Waybar style). Disable to show raw Windows titles.",
        true);

    private readonly ToggleSetting _adaptiveWidth = new(
        Namespaced(nameof(AdaptiveWidth)),
        "Adaptive label width",
        "Lets the Active Window Dock band expand naturally with the window title up to the maximum length.",
        true);

    private readonly ToggleSetting _showActiveAppIcon = new(
        Namespaced(nameof(ShowActiveAppIcon)),
        "Show active app icon",
        "Shows the active application's live icon in the Dock (uses the Active Window badge on Desktop or when disabled).",
        true);

    private readonly TextSetting _desktopFallbackText = new(
        Namespaced(nameof(DesktopFallbackText)),
        "Empty / Desktop label",
        "Text shown by Active Window when the desktop or a shell surface has focus.",
        DefaultDesktopFallbackText);

    private readonly ToggleSetting _showProcessSubtitle = new(
        Namespaced(nameof(ShowProcessSubtitle)),
        "Show Active Window subtitle",
        "Displays \"Active Window • process\" below the title (hidden in Compact dock mode).",
        true);

    private readonly ToggleSetting _ignoreCommandPalette = new(
        Namespaced(nameof(IgnoreCommandPalette)),
        "Ignore Command Palette focus",
        "Keeps showing the previous active window when interacting with Command Palette or its Dock.",
        true);

    public int MaxTitleLength
    {
        get
        {
            if (int.TryParse(_maxTitleLength.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                if (parsed <= 0 && AdaptiveWidth)
                {
                    return 0;
                }

                return Math.Clamp(
                    parsed,
                    WindowTitleFormatter.MinAllowedTitleLength,
                    WindowTitleFormatter.MaxAllowedTitleLength);
            }

            return DefaultMaxTitleLength;
        }
    }

    public bool NormalizeTitles => _normalizeTitles.Value;

    public bool AdaptiveWidth => _adaptiveWidth.Value;

    public bool ShowActiveAppIcon => _showActiveAppIcon.Value;

    public string DesktopFallbackText =>
        string.IsNullOrWhiteSpace(_desktopFallbackText.Value)
            ? DefaultDesktopFallbackText
            : _desktopFallbackText.Value;

    public bool ShowProcessSubtitle => _showProcessSubtitle.Value;

    public bool IgnoreCommandPalette => _ignoreCommandPalette.Value;

    public SettingsManager()
    {
        FilePath = SettingsJsonPath();

        Settings.Add(_maxTitleLength);
        Settings.Add(_normalizeTitles);
        Settings.Add(_adaptiveWidth);
        Settings.Add(_showActiveAppIcon);
        Settings.Add(_desktopFallbackText);
        Settings.Add(_showProcessSubtitle);
        Settings.Add(_ignoreCommandPalette);

        LoadSettings();

        Settings.SettingsChanged += (_, _) => SaveSettings();
    }

    public WindowFormatOptions ToFormatOptions() =>
        new(
            MaxTitleLength,
            DesktopFallbackText,
            ShowProcessSubtitle,
            AdaptiveWidth,
            NormalizeTitles: NormalizeTitles);

    private static string SettingsJsonPath()
    {
        var directory = Utilities.BaseSettingsPath("ActiveWindowDockBand");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "settings.json");
    }
}
