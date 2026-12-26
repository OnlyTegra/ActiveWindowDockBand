using ActiveWindowDockBand.Core;

namespace ActiveWindowDockBand.Tests;

public sealed class AppTitleNormalizerTests
{
    private static ActiveWindowInfo MakeInfo(string rawTitle, string processName, string exePath = "") =>
        new(0x100, rawTitle, processName, exePath, "TestClass", IsDesktopOrShell: false);

    [Theory]
    [InlineData("Nuova scheda - Google Chrome", "chrome", "Chrome \u2014 Nuova scheda")]
    [InlineData("GitHub - Profilo 1 - Google Chrome", "chrome", "Chrome \u2014 GitHub")]
    [InlineData("Docs e altre 4 pagine - Profilo 1 - Microsoft\u200B Edge", "msedge", "Edge \u2014 Docs")]
    [InlineData("GitHub and 3 more pages - Profile 2 - Microsoft Edge", "msedge", "Edge \u2014 GitHub")]
    [InlineData("Inbox - InPrivate - Microsoft Edge", "msedge", "Edge \u2014 Inbox")]
    [InlineData("YouTube \u2014 Mozilla Firefox", "firefox", "Firefox \u2014 YouTube")]
    [InlineData("Search - Brave", "brave", "Brave \u2014 Search")]
    [InlineData("Home - Opera GX", "opera_gx", "Opera \u2014 Home")]
    [InlineData("News - Vivaldi", "vivaldi", "Vivaldi \u2014 News")]
    [InlineData("Wikipedia \u2014 Zen Browser", "zen", "Zen \u2014 Wikipedia")]
    [InlineData("Linear - Arc", "arc", "Arc \u2014 Linear")]
    [InlineData("Google Chrome", "chrome", "Chrome")]
    public void Normalize_Browsers_StripsBrowserProfileAndExtraPages(string rawTitle, string process, string expected)
    {
        var normalizer = new AppTitleNormalizer(_ => null);

        NormalizedWindowTitle result = normalizer.Normalize(MakeInfo(rawTitle, process));

        Assert.Equal(expected, result.DisplayText);
    }

    [Fact]
    public void Normalize_VsCode_IncludesWorkspaceWhenFits()
    {
        var normalizer = new AppTitleNormalizer(_ => null);
        var info = MakeInfo("Program.cs - ActiveWindowDockBand - Visual Studio Code", "Code");

        NormalizedWindowTitle result = normalizer.Normalize(info, maxLength: 80);

        Assert.Equal("VS Code", result.AppName);
        Assert.Equal("VS Code \u2014 Program.cs (ActiveWindowDockBand)", result.DisplayText);
    }

    [Fact]
    public void Normalize_VsCode_DropsWorkspaceWhenMaxLengthIsTight()
    {
        var normalizer = new AppTitleNormalizer(_ => null);
        var info = MakeInfo("\u25CF Program.cs - ActiveWindowDockBand - Visual Studio Code", "code");

        NormalizedWindowTitle result = normalizer.Normalize(info, maxLength: 25);

        Assert.Equal("VS Code \u2014 Program.cs", result.DisplayText);
    }

    [Theory]
    [InlineData("ActiveWindowDockBand - Microsoft Visual Studio", "devenv", 80, "Visual Studio \u2014 ActiveWindowDockBand")]
    [InlineData("MySolution \u2013 Program.cs", "rider64", 80, "Rider \u2014 Program.cs (MySolution)")]
    [InlineData("MySolution \u2013 Program.cs", "rider64", 20, "Rider \u2014 Program.cs")]
    [InlineData(@"*C:\temp\notes.txt - Notepad++", "notepad++", 80, "Notepad++ \u2014 notes.txt")]
    [InlineData("appunti.txt - Blocco note", "notepad", 80, "Notepad \u2014 appunti.txt")]
    [InlineData("Notepad", "notepad", 80, "Notepad")]
    public void Normalize_EditorsAndIdes_ProducesCleanDisplay(string rawTitle, string process, int maxLen, string expected)
    {
        var normalizer = new AppTitleNormalizer(_ => null);

        NormalizedWindowTitle result = normalizer.Normalize(MakeInfo(rawTitle, process), maxLength: maxLen);

        Assert.Equal(expected, result.DisplayText);
    }

    [Theory]
    [InlineData("\u2022 #generale - Discord", "discord", "Discord \u2014 #generale")]
    [InlineData("(3) #dev | PowerToys - Discord", "discord", "Discord \u2014 #dev | PowerToys")]
    [InlineData("Discord", "discord", "Discord")]
    [InlineData("Chat - Telegram", "telegram", "Telegram \u2014 Chat")]
    [InlineData("WhatsApp", "WhatsApp.Root", "WhatsApp")]
    [InlineData("Daft Punk - Harder Better Faster", "spotify", "Spotify \u2014 Daft Punk - Harder Better Faster")]
    [InlineData("Spotify Free", "spotify", "Spotify")]
    [InlineData("Spotify Premium", "spotify", "Spotify")]
    [InlineData("Spotify", "spotify", "Spotify")]
    [InlineData("movie.mkv - VLC media player", "vlc", "VLC \u2014 movie.mkv")]
    public void Normalize_CommunicationAndMedia_CleansPrefixesAndIdleStates(string rawTitle, string process, string expected)
    {
        var normalizer = new AppTitleNormalizer(_ => null);

        NormalizedWindowTitle result = normalizer.Normalize(MakeInfo(rawTitle, process));

        Assert.Equal(expected, result.DisplayText);
    }

    [Theory]
    [InlineData("Download - Esplora file", "explorer", "Esplora file \u2014 Download")]
    [InlineData("Esplora file", "explorer", "Esplora file")]
    [InlineData(@"C:\Program Files\PowerShell\7\pwsh.exe", "WindowsTerminal", "Terminal \u2014 PowerShell")]
    [InlineData(@"C:\Windows\System32\cmd.exe", "wt", "Terminal \u2014 Command Prompt")]
    [InlineData("PowerShell - Windows Terminal", "WindowsTerminal", "Terminal \u2014 PowerShell")]
    [InlineData("Windows PowerShell", "powershell", "PowerShell")]
    [InlineData("Amministratore: Windows PowerShell", "powershell", "PowerShell \u2014 Admin")]
    [InlineData("Prompt dei comandi", "cmd", "Prompt dei comandi")]
    [InlineData("Gestione attivit\u00E0", "Taskmgr", "Gestione attivit\u00E0")]
    [InlineData("Impostazioni", "SystemSettings", "Impostazioni")]
    public void Normalize_SystemAndTerminals_FormatsCleanly(string rawTitle, string process, string expected)
    {
        var normalizer = new AppTitleNormalizer(_ => null);

        NormalizedWindowTitle result = normalizer.Normalize(MakeInfo(rawTitle, process));

        Assert.Equal(expected, result.DisplayText);
    }

    [Theory]
    [InlineData("Steam", "steam", "Steam")]
    [InlineData("Library - Steam", "steamwebhelper", "Steam \u2014 Library")]
    [InlineData("League of Legends (TM) Client", "LeagueClientUx", "League of Legends \u2014 Client")]
    [InlineData("League of Legends", "League of Legends", "League of Legends")]
    [InlineData("World of Warcraft - DirectX 12", "Wow", "World of Warcraft")]
    [InlineData("Counter-Strike 2 (64-bit)", "cs2", "Counter-Strike 2")]
    public void Normalize_GamesAndLaunchers_RemovesTechnicalSuffixes(string rawTitle, string process, string expected)
    {
        var normalizer = new AppTitleNormalizer(_ => null);

        NormalizedWindowTitle result = normalizer.Normalize(MakeInfo(rawTitle, process));

        Assert.Equal(expected, result.DisplayText);
    }

    [Fact]
    public void Normalize_GenericApp_UsesCachedExecutableNameAndInvertsSuffix()
    {
        int resolverCalls = 0;
        var normalizer = new AppTitleNormalizer(path =>
        {
            resolverCalls++;
            return path.Contains("miaapp", StringComparison.OrdinalIgnoreCase)
                ? "MiaApp Studio\u2122"
                : null;
        });

        var info1 = MakeInfo("Documento.pdf - MiaApp Studio", "mia_host", @"C:\Apps\MiaApp.exe");
        var info2 = MakeInfo("MiaApp Studio - Report.docx", "mia_host", @"c:\apps\miaapp.exe");
        var info3 = MakeInfo("MiaApp Studio", "mia_host", @"C:\Apps\MiaApp.exe");
        var info4 = MakeInfo(string.Empty, "mia_host", @"C:\Apps\MiaApp.exe");

        Assert.Equal("MiaApp Studio \u2014 Documento.pdf", normalizer.Normalize(info1).DisplayText);
        Assert.Equal("MiaApp Studio \u2014 Report.docx", normalizer.Normalize(info2).DisplayText);
        Assert.Equal("MiaApp Studio", normalizer.Normalize(info3).DisplayText);
        Assert.Equal("MiaApp Studio", normalizer.Normalize(info4).DisplayText);
        Assert.Equal(1, resolverCalls);
        Assert.Equal(1, normalizer.CachedExecutableCount);
    }

    [Theory]
    [InlineData("Electron")]
    [InlineData("Microsoft Windows Operating System")]
    [InlineData("Chromium")]
    [InlineData("Application")]
    public void ResolveAppName_GenericPlaceholders_FallsBackToHumanizedProcessName(string placeholder)
    {
        var normalizer = new AppTitleNormalizer(_ => placeholder);
        var info = MakeInfo("Window", "my_tool", @"C:\Apps\my_tool.exe");

        string appName = normalizer.ResolveAppName(info);

        Assert.Equal("My tool", appName);
    }

    [Theory]
    [InlineData("Impostazioni", "Impostazioni")]
    [InlineData("Microsoft Store", "Microsoft Store")]
    [InlineData("Application Frame Host - Impostazioni", "Impostazioni")]
    [InlineData("Application Frame Host", "")]
    [InlineData("", "")]
    public void Normalize_ApplicationFrameHost_NeverPrefixesHostName(string rawTitle, string expected)
    {
        var normalizer = new AppTitleNormalizer(_ => null);
        var info = MakeInfo(rawTitle, "ApplicationFrameHost", @"C:\Windows\System32\ApplicationFrameHost.exe");

        NormalizedWindowTitle result = normalizer.Normalize(info);

        Assert.Equal(expected, result.DisplayText);
        Assert.DoesNotContain("Application Frame Host \u2014 ", result.DisplayText, StringComparison.OrdinalIgnoreCase);
    }
}
