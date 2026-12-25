using System.Globalization;
using System.Text;

namespace ActiveWindowDockBand.Core;

public sealed record WindowFormatOptions(
    int MaxTitleLength = WindowTitleFormatter.DefaultMaxTitleLength,
    string DesktopFallbackText = "Desktop",
    bool ShowProcessSubtitle = true,
    bool AdaptiveWidth = true,
    string SubtitlePrefix = WindowTitleFormatter.DefaultSubtitlePrefix,
    bool NormalizeTitles = true);

public sealed record FormattedWindowDisplay(
    string Title,
    string Subtitle,
    string FullTitle,
    string ProcessName);

public static class WindowTitleFormatter
{
    public const char Ellipsis = '\u2026';
    public const int DefaultMaxTitleLength = 80;
    public const int MinAllowedTitleLength = 10;
    public const int MaxAllowedTitleLength = 200;
    public const int DefaultAdaptiveSafetyCap = 120;
    public const string DefaultSubtitlePrefix = "Active Window";

    private static readonly HashSet<string> ShellOrDesktopClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Shell_InputSwitchTopLevelWindow",
        "TaskListThumbnailWnd",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
    };

    private static readonly HashSet<string> ShellProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "SearchHost",
        "StartMenuExperienceHost",
        "ShellExperienceHost",
        "LockApp",
    };

    public static int GetEffectiveMaxLength(WindowFormatOptions? options)
    {
        options ??= new WindowFormatOptions();
        if (options.AdaptiveWidth && options.MaxTitleLength <= 0)
        {
            return DefaultAdaptiveSafetyCap;
        }

        return Math.Clamp(options.MaxTitleLength, MinAllowedTitleLength, MaxAllowedTitleLength);
    }

    public static FormattedWindowDisplay Format(
        ActiveWindowInfo info,
        WindowFormatOptions? options = null,
        AppTitleNormalizer? normalizer = null)
    {
        ArgumentNullException.ThrowIfNull(info);

        options ??= new WindowFormatOptions();
        int maxLen = GetEffectiveMaxLength(options);

        string fallback = string.IsNullOrWhiteSpace(options.DesktopFallbackText)
            ? "Desktop"
            : NormalizeWhitespace(options.DesktopFallbackText);
        if (string.IsNullOrEmpty(fallback))
        {
            fallback = "Desktop";
        }

        string prefix = ResolveSubtitlePrefix(options.SubtitlePrefix);
        string rawTitle = NormalizeWhitespace(info.RawTitle);
        string processName = NormalizeWhitespace(info.ProcessName);

        if (info.IsDesktopOrShell)
        {
            return new FormattedWindowDisplay(
                TruncateWithEllipsis(fallback, maxLen),
                options.ShowProcessSubtitle ? prefix : string.Empty,
                fallback,
                processName);
        }

        if (options.NormalizeTitles)
        {
            NormalizedWindowTitle normalized = (normalizer ?? AppTitleNormalizer.Default).Normalize(info, maxLen);
            string displayFull = !string.IsNullOrEmpty(normalized.DisplayText)
                ? normalized.DisplayText
                : !string.IsNullOrEmpty(processName) ? processName : fallback;
            string displayTitle = TruncateWithEllipsis(displayFull, maxLen);
            string displayApp = !string.IsNullOrEmpty(normalized.AppName) ? normalized.AppName : processName;

            string normSubtitle;
            if (!options.ShowProcessSubtitle)
            {
                normSubtitle = string.Empty;
            }
            else if (string.IsNullOrEmpty(displayApp)
                || string.Equals(displayApp, displayFull, StringComparison.OrdinalIgnoreCase)
                || string.Equals(displayApp, displayTitle, StringComparison.OrdinalIgnoreCase))
            {
                normSubtitle = prefix;
            }
            else
            {
                normSubtitle = string.IsNullOrEmpty(prefix)
                    ? displayApp
                    : $"{prefix} \u2022 {displayApp}";
            }

            return new FormattedWindowDisplay(displayTitle, normSubtitle, displayFull, processName);
        }

        if (string.IsNullOrEmpty(rawTitle))
        {
            string emptyTitleFallback = !string.IsNullOrEmpty(processName) ? processName : fallback;
            return new FormattedWindowDisplay(
                TruncateWithEllipsis(emptyTitleFallback, maxLen),
                options.ShowProcessSubtitle ? prefix : string.Empty,
                emptyTitleFallback,
                processName);
        }

        string fullTitle = rawTitle;
        string title = TruncateWithEllipsis(fullTitle, maxLen);

        string subtitle;
        if (!options.ShowProcessSubtitle)
        {
            subtitle = string.Empty;
        }
        else if (string.IsNullOrEmpty(processName)
            || string.Equals(processName, fullTitle, StringComparison.OrdinalIgnoreCase)
            || string.Equals(processName, title, StringComparison.OrdinalIgnoreCase))
        {
            subtitle = prefix;
        }
        else
        {
            subtitle = string.IsNullOrEmpty(prefix)
                ? processName
                : $"{prefix} \u2022 {processName}";
        }

        return new FormattedWindowDisplay(title, subtitle, fullTitle, processName);
    }

    private static string ResolveSubtitlePrefix(string? subtitlePrefix)
    {
        // Explicit empty string means "no prefix"; whitespace-only falls back to default.
        if (subtitlePrefix is { Length: 0 })
        {
            return string.Empty;
        }

        string normalized = NormalizeWhitespace(subtitlePrefix);
        return string.IsNullOrEmpty(normalized) ? DefaultSubtitlePrefix : normalized;
    }

    public static string TruncateWithEllipsis(string text, int maxLength)
    {
        if (string.IsNullOrEmpty(text) || maxLength <= 0)
        {
            return string.Empty;
        }

        var stringInfo = new StringInfo(text);
        if (stringInfo.LengthInTextElements <= maxLength)
        {
            return text;
        }

        if (maxLength == 1)
        {
            return Ellipsis.ToString();
        }

        string prefix = stringInfo.SubstringByTextElements(0, maxLength - 1);
        string trimmed = prefix.TrimEnd();
        return (trimmed.Length > 0 ? trimmed : prefix) + Ellipsis;
    }

    public static string NormalizeWhitespace(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        bool pendingSpace = false;
        bool hasOutput = false;

        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                if (hasOutput)
                {
                    pendingSpace = true;
                }
            }
            else if (char.IsControl(c) || c is '\u200B' or '\u200C' or '\u200D' or '\uFEFF')
            {
                continue;
            }
            else
            {
                if (pendingSpace)
                {
                    builder.Append(' ');
                    pendingSpace = false;
                }

                builder.Append(c);
                hasOutput = true;
            }
        }

        return builder.ToString();
    }

    public static bool IsShellOrDesktopClass(string? className) =>
        !string.IsNullOrWhiteSpace(className) && ShellOrDesktopClasses.Contains(className.Trim());

    public static bool IsShellProcessName(string? processName) =>
        !string.IsNullOrWhiteSpace(processName) && ShellProcessNames.Contains(processName.Trim());
}
