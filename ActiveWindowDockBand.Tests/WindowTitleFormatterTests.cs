using System.Globalization;
using ActiveWindowDockBand.Core;

namespace ActiveWindowDockBand.Tests;

public sealed class WindowTitleFormatterTests
{
    [Fact]
    public void Format_NormalTitle_NormalizesLinuxStyleByDefault()
    {
        var info = new ActiveWindowInfo(
            WindowHandle: 0x1234,
            RawTitle: "Program.cs - ActiveWindowDockBand - Visual Studio Code",
            ProcessName: "Code",
            ExecutablePath: @"C:\Program Files\Microsoft VS Code\Code.exe",
            ClassName: "Chrome_WidgetWin_1",
            IsDesktopOrShell: false);

        var result = WindowTitleFormatter.Format(info);

        Assert.Equal("VS Code \u2014 Program.cs (ActiveWindowDockBand)", result.Title);
        Assert.Equal("Active Window \u2022 VS Code", result.Subtitle);
        Assert.Equal("VS Code \u2014 Program.cs (ActiveWindowDockBand)", result.FullTitle);
        Assert.Equal("Code", result.ProcessName);
    }

    [Fact]
    public void Format_NormalizeTitlesFalse_PreservesRawWindowsTitle()
    {
        var info = new ActiveWindowInfo(
            WindowHandle: 0x1234,
            RawTitle: "Visual Studio Code \u2014 Program.cs",
            ProcessName: "Code",
            ExecutablePath: @"C:\Program Files\Microsoft VS Code\Code.exe",
            ClassName: "Chrome_WidgetWin_1",
            IsDesktopOrShell: false);
        var options = new WindowFormatOptions(NormalizeTitles: false);

        var result = WindowTitleFormatter.Format(info, options);

        Assert.Equal("Visual Studio Code \u2014 Program.cs", result.Title);
        Assert.Equal("Active Window \u2022 Code", result.Subtitle);
        Assert.Equal("Visual Studio Code \u2014 Program.cs", result.FullTitle);
        Assert.Equal("Code", result.ProcessName);
    }

    [Fact]
    public void Format_CustomEmptySubtitlePrefix_ReturnsAppNameOnly()
    {
        var info = new ActiveWindowInfo(0x1, "Program.cs - Visual Studio Code", "Code", string.Empty, "Chrome_WidgetWin_1", false);
        var options = new WindowFormatOptions(SubtitlePrefix: string.Empty);

        var result = WindowTitleFormatter.Format(info, options);

        Assert.Equal("VS Code", result.Subtitle);
    }

    [Fact]
    public void Format_NullInfo_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => WindowTitleFormatter.Format(null!));
    }

    [Fact]
    public void Format_ShowProcessSubtitleFalse_ReturnsEmptySubtitle()
    {
        var info = new ActiveWindowInfo(
            0x1,
            "Visual Studio Code \u2014 Program.cs",
            "Code",
            string.Empty,
            "Chrome_WidgetWin_1",
            false);
        var options = new WindowFormatOptions(MaxTitleLength: 80, ShowProcessSubtitle: false, NormalizeTitles: false);

        var result = WindowTitleFormatter.Format(info, options);

        Assert.Equal("Visual Studio Code \u2014 Program.cs", result.Title);
        Assert.Equal(string.Empty, result.Subtitle);
        Assert.Equal("Code", result.ProcessName);
    }

    [Theory]
    [InlineData("Notepad", "notepad")]
    [InlineData("CODE", "code")]
    [InlineData("  Terminal  ", "terminal")]
    public void Format_SubtitleMatchesFullTitleCaseInsensitive_UsesPrefixOnly(string rawTitle, string processName)
    {
        var info = new ActiveWindowInfo(0x1, rawTitle, processName, string.Empty, "TestClass", false);

        var result = WindowTitleFormatter.Format(info, new WindowFormatOptions(NormalizeTitles: false));

        Assert.Equal(rawTitle.Trim(), result.Title);
        Assert.Equal("Active Window", result.Subtitle);
    }

    [Fact]
    public void Format_SubtitleMatchesTruncatedTitleCaseInsensitive_UsesPrefixOnly()
    {
        string truncatedMatch = "123456789\u2026";
        var info = new ActiveWindowInfo(
            0x1,
            "123456789012345",
            truncatedMatch.ToUpperInvariant(),
            string.Empty,
            "TestClass",
            false);
        var options = new WindowFormatOptions(MaxTitleLength: 10, NormalizeTitles: false);

        var result = WindowTitleFormatter.Format(info, options);

        Assert.Equal("123456789\u2026", result.Title);
        Assert.Equal("Active Window", result.Subtitle);
    }

    [Theory]
    [InlineData("Progman")]
    [InlineData("WorkerW")]
    [InlineData("Shell_TrayWnd")]
    [InlineData("Shell_SecondaryTrayWnd")]
    [InlineData("Shell_InputSwitchTopLevelWindow")]
    [InlineData("TaskListThumbnailWnd")]
    [InlineData("NotifyIconOverflowWindow")]
    [InlineData("TopLevelWindowForOverflowXamlIsland")]
    [InlineData("progman")]
    [InlineData("  SHELL_TRAYWND  ")]
    public void IsShellOrDesktopClass_KnownShellClasses_ReturnsTrue(string className)
    {
        Assert.True(WindowTitleFormatter.IsShellOrDesktopClass(className));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Chrome_WidgetWin_1")]
    [InlineData("Notepad")]
    [InlineData("ApplicationFrameWindow")]
    public void IsShellOrDesktopClass_NonShellClasses_ReturnsFalse(string? className)
    {
        Assert.False(WindowTitleFormatter.IsShellOrDesktopClass(className));
    }

    [Theory]
    [InlineData("Progman")]
    [InlineData("WorkerW")]
    [InlineData("Shell_TrayWnd")]
    [InlineData("Shell_SecondaryTrayWnd")]
    [InlineData("Shell_InputSwitchTopLevelWindow")]
    [InlineData("TaskListThumbnailWnd")]
    [InlineData("NotifyIconOverflowWindow")]
    [InlineData("TopLevelWindowForOverflowXamlIsland")]
    public void Format_DesktopOrShellSurface_ReturnsFallbackAndPrefixSubtitle(string className)
    {
        var info = new ActiveWindowInfo(
            0x2,
            "Program Manager",
            "explorer",
            @"C:\Windows\explorer.exe",
            className,
            IsDesktopOrShell: true);

        var defaultResult = WindowTitleFormatter.Format(info);
        Assert.Equal("Desktop", defaultResult.Title);
        Assert.Equal("Active Window", defaultResult.Subtitle);
        Assert.Equal("Desktop", defaultResult.FullTitle);

        var customResult = WindowTitleFormatter.Format(
            info,
            new WindowFormatOptions(DesktopFallbackText: "Workspace", ShowProcessSubtitle: false));
        Assert.Equal("Workspace", customResult.Title);
        Assert.Equal(string.Empty, customResult.Subtitle);
        Assert.Equal("Workspace", customResult.FullTitle);
    }

    [Fact]
    public void Format_EmptyTitleNonShellWithProcess_FallsBackToProcessNameWithPrefixSubtitle()
    {
        var info = new ActiveWindowInfo(0x3, "   \r\n\t ", "wt", string.Empty, "CASCADIA_HOSTING_WINDOW_CLASS", false);

        var normalized = WindowTitleFormatter.Format(info);
        Assert.Equal("Terminal", normalized.Title);
        Assert.Equal("Active Window", normalized.Subtitle);
        Assert.Equal("Terminal", normalized.FullTitle);

        var raw = WindowTitleFormatter.Format(info, new WindowFormatOptions(NormalizeTitles: false));
        Assert.Equal("wt", raw.Title);
        Assert.Equal("Active Window", raw.Subtitle);
        Assert.Equal("wt", raw.FullTitle);
    }

    [Fact]
    public void Format_EmptyTitleAndEmptyProcess_FallsBackToDesktopFallbackText()
    {
        var info = new ActiveWindowInfo(0x4, string.Empty, string.Empty, string.Empty, "UnknownClass", false);

        var defaultResult = WindowTitleFormatter.Format(info);
        Assert.Equal("Desktop", defaultResult.Title);
        Assert.Equal("Active Window", defaultResult.Subtitle);
        Assert.Equal("Desktop", defaultResult.FullTitle);

        var customResult = WindowTitleFormatter.Format(
            info,
            new WindowFormatOptions(DesktopFallbackText: "No Window", ShowProcessSubtitle: false));
        Assert.Equal("No Window", customResult.Title);
        Assert.Equal(string.Empty, customResult.Subtitle);
        Assert.Equal("No Window", customResult.FullTitle);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    [InlineData("\0\u0007\u001B")]
    [InlineData(" \0 \u0001 \t ")]
    public void Format_BlankOrControlOnlyDesktopFallbackText_DefaultsToDesktop(string fallbackText)
    {
        var info = ActiveWindowInfo.Empty;

        var result = WindowTitleFormatter.Format(info, new WindowFormatOptions(DesktopFallbackText: fallbackText));

        Assert.Equal("Desktop", result.Title);
        Assert.Equal("Desktop", result.FullTitle);
        Assert.Equal("Active Window", result.Subtitle);
    }

    [Fact]
    public void Format_DefaultOptions_DoesNotTruncateAt40Chars()
    {
        string title60 = new('X', 60);
        var info = new ActiveWindowInfo(0x10, title60, "Code", string.Empty, "Chrome_WidgetWin_1", false);

        var result = WindowTitleFormatter.Format(info, new WindowFormatOptions(NormalizeTitles: false));

        Assert.Equal(title60, result.Title);
        Assert.Equal(80, WindowTitleFormatter.DefaultMaxTitleLength);
    }

    [Fact]
    public void GetEffectiveMaxLength_AdaptiveWidthWithZero_ReturnsSafetyCap120()
    {
        var options = new WindowFormatOptions(MaxTitleLength: 0, AdaptiveWidth: true);

        Assert.Equal(WindowTitleFormatter.DefaultAdaptiveSafetyCap, WindowTitleFormatter.GetEffectiveMaxLength(options));
        Assert.Equal(120, WindowTitleFormatter.GetEffectiveMaxLength(options));
    }

    [Fact]
    public void GetEffectiveMaxLength_NonAdaptiveWithZero_ClampsToMin10()
    {
        var options = new WindowFormatOptions(MaxTitleLength: 0, AdaptiveWidth: false);

        Assert.Equal(WindowTitleFormatter.MinAllowedTitleLength, WindowTitleFormatter.GetEffectiveMaxLength(options));
    }

    [Fact]
    public void NormalizeWhitespace_CollapsesWhitespaceAndRemovesControlAndZeroWidthChars()
    {
        string input = "  Hello\r\n\t  Microsoft\u200B World\u0000!\u0007   Foo\u001BBar\uFEFF  ";

        string normalized = WindowTitleFormatter.NormalizeWhitespace(input);

        Assert.Equal("Hello Microsoft World! FooBar", normalized);
    }

    [Fact]
    public void NormalizeWhitespace_NullOrWhitespace_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, WindowTitleFormatter.NormalizeWhitespace(null));
        Assert.Equal(string.Empty, WindowTitleFormatter.NormalizeWhitespace(string.Empty));
        Assert.Equal(string.Empty, WindowTitleFormatter.NormalizeWhitespace("  \r\n\t  "));
    }

    [Fact]
    public void TruncateWithEllipsis_ExactBoundary_DoesNotAppendEllipsis()
    {
        string text = "1234567890";

        string result = WindowTitleFormatter.TruncateWithEllipsis(text, 10);

        Assert.Equal("1234567890", result);
    }

    [Fact]
    public void TruncateWithEllipsis_OneCharOver_TruncatesWithUnicodeEllipsis()
    {
        string text = "12345678901";

        string result = WindowTitleFormatter.TruncateWithEllipsis(text, 10);

        Assert.Equal("123456789\u2026", result);
    }

    [Fact]
    public void TruncateWithEllipsis_TrailingWhitespaceBeforeEllipsis_TrimsWhitespace()
    {
        string text = "Hello     World";

        string result = WindowTitleFormatter.TruncateWithEllipsis(text, 10);

        Assert.Equal("Hello\u2026", result);
    }

    [Fact]
    public void TruncateWithEllipsis_SurrogatePairsAndEmoji_NeverSplitsSurrogatePair()
    {
        string emojis = "😀😁😂😃😄😅";

        string result = WindowTitleFormatter.TruncateWithEllipsis(emojis, 4);

        Assert.Equal("😀😁😂\u2026", result);
        AssertNoUnpairedSurrogates(result);
        Assert.Equal(4, new StringInfo(result).LengthInTextElements);
    }

    [Fact]
    public void TruncateWithEllipsis_GraphemeClusterCombiningMarks_PreservesCluster()
    {
        string text = "e\u0301e\u0301e\u0301e\u0301";

        string result = WindowTitleFormatter.TruncateWithEllipsis(text, 3);

        Assert.Equal("e\u0301e\u0301\u2026", result);
        Assert.Equal(3, new StringInfo(result).LengthInTextElements);
    }

    [Fact]
    public void TruncateWithEllipsis_EdgeCases_EmptyZeroOne()
    {
        Assert.Equal(string.Empty, WindowTitleFormatter.TruncateWithEllipsis(string.Empty, 10));
        Assert.Equal(string.Empty, WindowTitleFormatter.TruncateWithEllipsis("Hello", 0));
        Assert.Equal(string.Empty, WindowTitleFormatter.TruncateWithEllipsis("Hello", -5));
        Assert.Equal("\u2026", WindowTitleFormatter.TruncateWithEllipsis("Hello", 1));
        Assert.Equal("H", WindowTitleFormatter.TruncateWithEllipsis("H", 1));
    }

    [Fact]
    public void Format_MaxTitleLengthBelowMin_ClampedTo10WhenNotAdaptive()
    {
        var info = new ActiveWindowInfo(0x5, "123456789012345", "app", string.Empty, "Cls", false);

        var result = WindowTitleFormatter.Format(
            info,
            new WindowFormatOptions(MaxTitleLength: 3, AdaptiveWidth: false, NormalizeTitles: false));

        Assert.Equal("123456789\u2026", result.Title);
        Assert.Equal(10, result.Title.Length);
    }

    [Fact]
    public void Format_MaxTitleLengthAboveMax_ClampedTo200()
    {
        string longTitle = new('A', 250);
        var info = new ActiveWindowInfo(0x6, longTitle, "app", string.Empty, "Cls", false);

        var result = WindowTitleFormatter.Format(
            info,
            new WindowFormatOptions(MaxTitleLength: 500, NormalizeTitles: false));

        Assert.Equal(new string('A', 199) + "\u2026", result.Title);
        Assert.Equal(200, result.Title.Length);
        Assert.Equal(longTitle, result.FullTitle);
    }

    [Theory]
    [InlineData("SearchHost")]
    [InlineData("StartMenuExperienceHost")]
    [InlineData("ShellExperienceHost")]
    [InlineData("LockApp")]
    [InlineData("searchhost")]
    [InlineData("STARTMENUEXPERIENCEHOST")]
    [InlineData("  lockapp  ")]
    public void IsShellProcessName_KnownShellProcesses_ReturnsTrue(string processName)
    {
        Assert.True(WindowTitleFormatter.IsShellProcessName(processName));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Code")]
    [InlineData("explorer")]
    [InlineData("pwsh")]
    public void IsShellProcessName_NonShellProcesses_ReturnsFalse(string? processName)
    {
        Assert.False(WindowTitleFormatter.IsShellProcessName(processName));
    }

    private static void AssertNoUnpairedSurrogates(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]))
            {
                Assert.True(i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]), $"Unpaired high surrogate at index {i}.");
                i++;
            }
            else
            {
                Assert.False(char.IsLowSurrogate(value[i]), $"Unpaired low surrogate at index {i}.");
            }
        }
    }
}
