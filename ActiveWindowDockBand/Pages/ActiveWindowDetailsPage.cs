using System;
using System.Text;
using System.Threading;
using ActiveWindowDockBand.Core;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace ActiveWindowDockBand.Pages;

internal sealed partial class ActiveWindowDetailsPage : ContentPage
{
    private readonly Func<ActiveWindowInfo> _getCurrentWindow;
    private readonly MarkdownContent _markdownContent = new(string.Empty);
    private readonly Lock _updateLock = new();

    public ActiveWindowDetailsPage(Func<ActiveWindowInfo> getCurrentWindow)
    {
        ArgumentNullException.ThrowIfNull(getCurrentWindow);
        _getCurrentWindow = getCurrentWindow;

        Id = ActiveWindowIds.DetailsPageId;
        Name = "Active Window Details";
        Title = "Active Window";
        Icon = IconHelpers.FromRelativePaths("Assets\\DockIcon.light.png", "Assets\\DockIcon.dark.png");
    }

    public override IContent[] GetContent()
    {
        Refresh();
        return [_markdownContent];
    }

    public void Refresh() => Update(_getCurrentWindow());

    public void Update(ActiveWindowInfo info)
    {
        var effectiveInfo = info ?? ActiveWindowInfo.Empty;
        var markdown = BuildMarkdown(effectiveInfo);

        lock (_updateLock)
        {
            if (string.Equals(_markdownContent.Body, markdown, StringComparison.Ordinal))
            {
                return;
            }

            _markdownContent.Body = markdown;
        }
    }

    private static string BuildMarkdown(ActiveWindowInfo info)
    {
        var normalized = info.IsDesktopOrShell
            ? null
            : AppTitleNormalizer.Default.Normalize(info);
        var heading = normalized is { DisplayText.Length: > 0 }
            ? EscapeMarkdownText(normalized.DisplayText)
            : string.IsNullOrWhiteSpace(info.RawTitle)
                ? "N/A"
                : EscapeMarkdownText(info.RawTitle);
        var rawTitle = string.IsNullOrWhiteSpace(info.RawTitle)
            ? "N/A"
            : FormatCodeSpan(NormalizeSingleLine(info.RawTitle));
        var normalizedTitle = normalized is { DisplayText.Length: > 0 }
            ? FormatCodeSpan(NormalizeSingleLine(normalized.DisplayText))
            : "N/A";
        var processName = FormatCodeOrNA(info.ProcessName);
        var executablePath = FormatCodeOrNA(info.ExecutablePath);
        var className = FormatCodeOrNA(info.ClassName);
        var windowHandle = FormatCodeSpan($"0x{info.WindowHandle:X}");
        var surfaceType = info.IsDesktopOrShell ? "Desktop / Shell" : "Application";

        var builder = new StringBuilder(320);
        builder.Append("## ").AppendLine(heading);
        builder.AppendLine();
        builder.AppendLine("| Property | Value |");
        builder.AppendLine("| :--- | :--- |");
        builder.Append("| **Normalized Title** | ").Append(normalizedTitle).AppendLine(" |");
        builder.Append("| **Raw Window Title** | ").Append(rawTitle).AppendLine(" |");
        builder.Append("| **Process Name** | ").Append(processName).AppendLine(" |");
        builder.Append("| **Executable Path** | ").Append(executablePath).AppendLine(" |");
        builder.Append("| **Window Class** | ").Append(className).AppendLine(" |");
        builder.Append("| **Window Handle** | ").Append(windowHandle).AppendLine(" |");
        builder.Append("| **Surface Type** | ").Append(surfaceType).AppendLine(" |");
        return builder.ToString();
    }

    private static string FormatCodeOrNA(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "N/A" : FormatCodeSpan(NormalizeSingleLine(value));

    private static string FormatCodeSpan(string value)
    {
        var maxRun = 0;
        var currentRun = 0;
        foreach (var ch in value)
        {
            if (ch == '`')
            {
                currentRun++;
                if (currentRun > maxRun)
                {
                    maxRun = currentRun;
                }
            }
            else
            {
                currentRun = 0;
            }
        }

        var fence = new string('`', maxRun + 1);
        var needsPadding = value.Length > 0 && (value[0] == '`' || value[^1] == '`' || value[0] == ' ' || value[^1] == ' ');
        return needsPadding ? $"{fence} {value} {fence}" : $"{fence}{value}{fence}";
    }

    private static string EscapeMarkdownText(string value)
    {
        var normalized = NormalizeSingleLine(value);
        var builder = new StringBuilder(normalized.Length + 8);
        foreach (var ch in normalized)
        {
            if (ch is '\\' or '`' or '*' or '_' or '{' or '}' or '[' or ']' or '(' or ')' or '#' or '+' or '-' or '!' or '|' or '~' or '<' or '>')
            {
                builder.Append('\\');
            }

            builder.Append(ch);
        }

        return builder.ToString();
    }

    private static string NormalizeSingleLine(string value) =>
        value.Replace("\r\n", " ", StringComparison.Ordinal)
             .Replace('\r', ' ')
             .Replace('\n', ' ');
}
