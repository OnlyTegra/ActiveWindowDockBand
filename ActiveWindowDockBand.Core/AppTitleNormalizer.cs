using System.Diagnostics;
using System.Text.RegularExpressions;

namespace ActiveWindowDockBand.Core;

public sealed record NormalizedWindowTitle(
    string AppName,
    string Context,
    string DisplayText);

public sealed partial class AppTitleNormalizer
{
    public const string DefaultSeparator = " \u2014 ";
    public const int DefaultMaxCacheEntries = 256;

    public static AppTitleNormalizer Default { get; } = new();

    private static readonly Dictionary<string, string> CuratedAppNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Browser
        ["chrome"] = "Chrome",
        ["msedge"] = "Edge",
        ["firefox"] = "Firefox",
        ["brave"] = "Brave",
        ["opera"] = "Opera",
        ["opera_gx"] = "Opera",
        ["vivaldi"] = "Vivaldi",
        ["zen"] = "Zen",
        ["arc"] = "Arc",
        ["floorp"] = "Floorp",
        ["librewolf"] = "LibreWolf",
        ["waterfox"] = "Waterfox",

        // Editor / IDE
        ["code"] = "VS Code",
        ["code - insiders"] = "VS Code",
        ["cursor"] = "Cursor",
        ["windsurf"] = "Windsurf",
        ["antigravity"] = "Antigravity",
        ["devenv"] = "Visual Studio",
        ["rider64"] = "Rider",
        ["rider"] = "Rider",
        ["idea64"] = "IntelliJ IDEA",
        ["idea"] = "IntelliJ IDEA",
        ["pycharm64"] = "PyCharm",
        ["pycharm"] = "PyCharm",
        ["webstorm64"] = "WebStorm",
        ["webstorm"] = "WebStorm",
        ["clion64"] = "CLion",
        ["clion"] = "CLion",
        ["goland64"] = "GoLand",
        ["goland"] = "GoLand",
        ["notepad++"] = "Notepad++",
        ["notepad"] = "Notepad",
        ["sublime_text"] = "Sublime Text",
        ["zed"] = "Zed",

        // Communication & Media
        ["discord"] = "Discord",
        ["discordptb"] = "Discord",
        ["discordcanary"] = "Discord",
        ["telegram"] = "Telegram",
        ["whatsapp"] = "WhatsApp",
        ["whatsapp.root"] = "WhatsApp",
        ["slack"] = "Slack",
        ["ms-teams"] = "Teams",
        ["teams"] = "Teams",
        ["spotify"] = "Spotify",
        ["vlc"] = "VLC",
        ["obs64"] = "OBS Studio",
        ["obs32"] = "OBS Studio",
        ["mpv"] = "mpv",
        ["foobar2000"] = "foobar2000",

        // System & Terminals
        ["explorer"] = "Esplora file",
        ["windowsterminal"] = "Terminal",
        ["wt"] = "Terminal",
        ["powershell"] = "PowerShell",
        ["pwsh"] = "PowerShell",
        ["cmd"] = "Prompt dei comandi",
        ["taskmgr"] = "Gestione attivit\u00E0",
        ["systemsettings"] = "Impostazioni",
        ["regedit"] = "Editor del Registro",
        ["calculatorapp"] = "Calcolatrice",
        ["calc"] = "Calcolatrice",
        ["mspaint"] = "Paint",
        ["snippingtool"] = "Strumento di cattura",

        // Games & Launchers
        ["steam"] = "Steam",
        ["steamwebhelper"] = "Steam",
        ["epicgameslauncher"] = "Epic Games",
        ["riotclientux"] = "Riot Client",
        ["riotclientservices"] = "Riot Client",
        ["leagueclientux"] = "League of Legends",
        ["leagueclient"] = "League of Legends",
        ["league of legends"] = "League of Legends",
        ["valorant-win64-shipping"] = "VALORANT",
        ["valorant"] = "VALORANT",
        ["wow"] = "World of Warcraft",
        ["wowclassic"] = "World of Warcraft",
        ["cs2"] = "Counter-Strike 2",
        ["dota2"] = "Dota 2",
        ["battle.net"] = "Battle.net",
        ["galaxyclient"] = "GOG Galaxy",
        ["xboxpcapp"] = "Xbox",
        ["xboxapp"] = "Xbox",
    };

    private static readonly HashSet<string> BrowserProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "opera_gx",
        "vivaldi", "zen", "arc", "floorp", "librewolf", "waterfox",
    };

    private static readonly HashSet<string> ModernEditorProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "code", "code - insiders", "cursor", "windsurf", "antigravity",
    };

    private static readonly HashSet<string> JetBrainsProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "rider64", "rider", "idea64", "idea", "pycharm64", "pycharm",
        "webstorm64", "webstorm", "clion64", "clion", "goland64", "goland",
    };

    private static readonly HashSet<string> GameProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam", "steamwebhelper", "epicgameslauncher", "riotclientux", "riotclientservices",
        "leagueclientux", "leagueclient", "league of legends", "valorant-win64-shipping",
        "valorant", "wow", "wowclassic", "cs2", "dota2", "battle.net", "galaxyclient",
        "xboxpcapp", "xboxapp",
    };

    private static readonly HashSet<string> GenericVersionPlaceholders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft Windows Operating System",
        "Windows Operating System",
        "Electron",
        "Chromium",
        "Application",
        "Host Process for Windows Services",
        "Windows Explorer",
        "Application Frame Host",
        "ApplicationFrameHost",
    };

    private readonly Func<string, string?> _executableNameResolver;
    private readonly int _maxCacheEntries;
    private readonly Lock _cacheLock = new();
    private readonly Dictionary<string, string?> _exeNameCache = new(StringComparer.Ordinal);
    private readonly Queue<string> _insertionOrder = new();

    public AppTitleNormalizer(
        Func<string, string?>? executableNameResolver = null,
        int maxCacheEntries = DefaultMaxCacheEntries)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCacheEntries);

        _executableNameResolver = executableNameResolver ?? ResolveFromFileVersionInfo;
        _maxCacheEntries = maxCacheEntries;
    }

    public int CachedExecutableCount
    {
        get
        {
            lock (_cacheLock)
            {
                return _exeNameCache.Count;
            }
        }
    }

    public string ResolveAppName(ActiveWindowInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);

        string rawProcKey = ExtractProcessKey(info.ProcessName);
        if (string.Equals(rawProcKey, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        if (rawProcKey.Length > 0 && CuratedAppNames.TryGetValue(rawProcKey, out string? curated))
        {
            return curated;
        }

        string? fromExe = GetCachedExecutableAppName(info.ExecutablePath);
        if (!string.IsNullOrEmpty(fromExe))
        {
            return fromExe;
        }

        return HumanizeProcessName(rawProcKey);
    }

    public NormalizedWindowTitle Normalize(
        ActiveWindowInfo info,
        int maxLength = WindowTitleFormatter.DefaultMaxTitleLength,
        string separator = DefaultSeparator)
    {
        ArgumentNullException.ThrowIfNull(info);

        string sep = string.IsNullOrEmpty(separator) ? DefaultSeparator : separator;
        string rawProcKey = ExtractProcessKey(info.ProcessName);
        string procKey = rawProcKey.ToLowerInvariant();
        string appName = ResolveAppName(info);
        string rawTitle = WindowTitleFormatter.NormalizeWhitespace(info.RawTitle);

        if (string.Equals(procKey, "applicationframehost", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(rawTitle))
            {
                return new NormalizedWindowTitle(string.Empty, string.Empty, string.Empty);
            }

            string[] hostTokens = ["Application Frame Host", "ApplicationFrameHost"];
            string cleanedTitle = StripKnownSuffixes(rawTitle, hostTokens);
            cleanedTitle = StripKnownPrefixes(cleanedTitle, hostTokens);
            cleanedTitle = StripKnownSuffixes(cleanedTitle, hostTokens);
            cleanedTitle = WindowTitleFormatter.NormalizeWhitespace(cleanedTitle);

            return string.IsNullOrEmpty(cleanedTitle)
                ? new NormalizedWindowTitle(string.Empty, string.Empty, string.Empty)
                : new NormalizedWindowTitle(cleanedTitle, string.Empty, cleanedTitle);
        }

        if (string.IsNullOrEmpty(rawTitle))
        {
            return CreateResult(appName, string.Empty, sep);
        }

        string context;
        if (BrowserProcessNames.Contains(procKey))
        {
            context = NormalizeBrowser(rawTitle, appName);
        }
        else if (ModernEditorProcesses.Contains(procKey))
        {
            context = NormalizeModernEditor(rawTitle, appName, maxLength, sep);
        }
        else if (string.Equals(procKey, "devenv", StringComparison.OrdinalIgnoreCase))
        {
            context = StripKnownSuffixes(rawTitle, ["Microsoft Visual Studio", "Visual Studio"]);
        }
        else if (JetBrainsProcesses.Contains(procKey))
        {
            context = NormalizeJetBrains(rawTitle, appName, maxLength, sep);
        }
        else if (string.Equals(procKey, "notepad++", StringComparison.OrdinalIgnoreCase))
        {
            context = NormalizeNotepadPlusPlus(rawTitle);
        }
        else if (string.Equals(procKey, "notepad", StringComparison.OrdinalIgnoreCase))
        {
            context = NormalizeNotepad(rawTitle);
        }
        else if (procKey is "discord" or "discordptb" or "discordcanary")
        {
            context = NormalizeDiscord(rawTitle);
        }
        else if (string.Equals(procKey, "spotify", StringComparison.OrdinalIgnoreCase))
        {
            context = NormalizeSpotify(rawTitle);
        }
        else if (string.Equals(procKey, "vlc", StringComparison.OrdinalIgnoreCase))
        {
            context = StripKnownSuffixes(rawTitle, ["VLC media player", "Lettore multimediale VLC", "VLC"]);
        }
        else if (procKey is "telegram" or "whatsapp" or "whatsapp.root" or "slack" or "ms-teams" or "teams")
        {
            context = StripKnownSuffixes(rawTitle, [appName, "Microsoft Teams", "Telegram Desktop", "WhatsApp Desktop"]);
        }
        else if (string.Equals(procKey, "explorer", StringComparison.OrdinalIgnoreCase))
        {
            context = StripKnownSuffixes(rawTitle, ["Esplora file", "File Explorer"]);
        }
        else if (procKey is "windowsterminal" or "wt")
        {
            context = NormalizeTerminal(rawTitle);
        }
        else if (procKey is "powershell" or "pwsh")
        {
            context = NormalizePowerShell(rawTitle);
        }
        else if (string.Equals(procKey, "cmd", StringComparison.OrdinalIgnoreCase))
        {
            context = NormalizeCmd(rawTitle);
        }
        else if (procKey is "taskmgr" or "systemsettings")
        {
            context = NormalizeSimpleSystemApp(rawTitle, appName);
        }
        else if (GameProcesses.Contains(procKey))
        {
            context = NormalizeGame(rawTitle, appName);
        }
        else
        {
            context = NormalizeGeneric(rawTitle, appName, rawProcKey, GetCachedExecutableAppName(info.ExecutablePath));
        }

        return CreateResult(appName, context, sep);
    }

    public void ClearCache()
    {
        lock (_cacheLock)
        {
            _exeNameCache.Clear();
            _insertionOrder.Clear();
        }
    }

    private string? GetCachedExecutableAppName(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return null;
        }

        string cacheKey = executablePath.Trim().ToUpperInvariant();
        lock (_cacheLock)
        {
            if (_exeNameCache.TryGetValue(cacheKey, out string? cached))
            {
                return cached;
            }
        }

        string? resolved = null;
        try
        {
            string? raw = _executableNameResolver(executablePath);
            resolved = CleanExecutableAppName(raw);
        }
        catch
        {
            resolved = null;
        }

        lock (_cacheLock)
        {
            if (_exeNameCache.TryGetValue(cacheKey, out string? existing))
            {
                return existing;
            }

            while (_exeNameCache.Count >= _maxCacheEntries && _insertionOrder.TryDequeue(out string? oldest))
            {
                _exeNameCache.Remove(oldest);
            }

            _exeNameCache[cacheKey] = resolved;
            _insertionOrder.Enqueue(cacheKey);
        }

        return resolved;
    }

    private static string? ResolveFromFileVersionInfo(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return null;
        }

        FileVersionInfo versionInfo = FileVersionInfo.GetVersionInfo(executablePath);
        string? product = CleanExecutableAppName(versionInfo.ProductName);
        if (product is not null)
        {
            return product;
        }

        return CleanExecutableAppName(versionInfo.FileDescription);
    }

    private static string? CleanExecutableAppName(string? value)
    {
        string cleaned = WindowTitleFormatter.NormalizeWhitespace(value);
        if (string.IsNullOrEmpty(cleaned))
        {
            return null;
        }

        cleaned = TrademarkRegex().Replace(cleaned, string.Empty);
        cleaned = TrailingExeRegex().Replace(cleaned, string.Empty);
        cleaned = WindowTitleFormatter.NormalizeWhitespace(cleaned);

        if (cleaned.Length == 0 || GenericVersionPlaceholders.Contains(cleaned))
        {
            return null;
        }

        return cleaned;
    }

    private static string NormalizeBrowser(string rawTitle, string appName)
    {
        string current = rawTitle;

        string[] suffixes =
        [
            "Google Chrome", "Chrome",
            "Microsoft Edge", "Edge",
            "Mozilla Firefox", "Firefox",
            "Brave", "Brave Browser",
            "Opera GX", "Opera",
            "Vivaldi",
            "Zen Browser", "Zen",
            "Arc",
            "Floorp",
            "LibreWolf",
            "Waterfox",
            // Profiles / modes
            "InPrivate",
            "Incognito",
            "Navigazione in incognito",
            "Private Browsing",
            "Navigazione anonima",
            "Guest",
            "Ospite",
            "Work",
            "Personal",
            "Lavoro",
            "Personale",
            appName,
        ];

        // Iteratively strip trailing browser names, profile names, and extra-page counters.
        for (int i = 0; i < 6; i++)
        {
            string before = current;
            current = StripKnownSuffixes(current, suffixes);
            current = BrowserProfileSuffixRegex().Replace(current, string.Empty).Trim();
            current = BrowserExtraPagesRegex().Replace(current, string.Empty).Trim();
            current = TrailingSeparatorRegex().Replace(current, string.Empty).Trim();
            if (string.Equals(current, before, StringComparison.Ordinal))
            {
                break;
            }
        }

        return IsSameTitle(current, appName) ? string.Empty : current;
    }

    private static string NormalizeModernEditor(string rawTitle, string appName, int maxLength, string separator)
    {
        string current = DirtyIndicatorPrefixRegex().Replace(rawTitle, string.Empty).Trim();
        current = StripKnownSuffixes(
            current,
            [
                "Visual Studio Code - Insiders",
                "Visual Studio Code",
                "VS Code",
                "Cursor",
                "Windsurf",
                "Antigravity",
                appName,
            ]);

        if (string.IsNullOrEmpty(current) || IsSameTitle(current, appName))
        {
            return string.Empty;
        }

        string[] parts = SplitTitleParts(current);
        if (parts.Length >= 2)
        {
            string file = parts[0];
            string workspace = parts[1];
            string withWorkspace = $"{file} ({workspace})";
            if (maxLength <= 0 || appName.Length + separator.Length + withWorkspace.Length <= maxLength)
            {
                return withWorkspace;
            }

            return file;
        }

        return current;
    }

    private static string NormalizeJetBrains(string rawTitle, string appName, int maxLength, string separator)
    {
        string current = StripKnownSuffixes(
            rawTitle,
            [
                "JetBrains Rider", "Rider",
                "IntelliJ IDEA", "PyCharm", "WebStorm", "CLion", "GoLand",
                appName,
            ]);

        string[] parts = SplitTitleParts(current);
        if (parts.Length >= 2)
        {
            string project = parts[0];
            string file = parts[^1];
            string withProject = $"{file} ({project})";
            if (maxLength <= 0 || appName.Length + separator.Length + withProject.Length <= maxLength)
            {
                return withProject;
            }

            return file;
        }

        return IsSameTitle(current, appName) ? string.Empty : current;
    }

    private static string NormalizeNotepadPlusPlus(string rawTitle)
    {
        string current = rawTitle.TrimStart('*').Trim();
        current = StripKnownSuffixes(current, ["Notepad++"]);
        current = ExtractFileNameIfFullPath(current);
        return IsSameTitle(current, "Notepad++") ? string.Empty : current;
    }

    private static string NormalizeNotepad(string rawTitle)
    {
        string current = rawTitle.TrimStart('*').Trim();
        current = StripKnownSuffixes(current, ["Blocco note", "Notepad"]);
        current = ExtractFileNameIfFullPath(current);
        return IsSameTitle(current, "Notepad") || IsSameTitle(current, "Blocco note")
            ? string.Empty
            : current;
    }

    private static string NormalizeDiscord(string rawTitle)
    {
        string current = DiscordPrefixRegex().Replace(rawTitle, string.Empty).Trim();
        current = StripKnownSuffixes(current, ["Discord"]);
        if (string.IsNullOrEmpty(current) || IsSameTitle(current, "Discord"))
        {
            return string.Empty;
        }

        // Convert "#generale | Server" cleanly while keeping "#generale" intact.
        return current;
    }

    private static string NormalizeSpotify(string rawTitle)
    {
        if (string.Equals(rawTitle, "Spotify", StringComparison.OrdinalIgnoreCase)
            || string.Equals(rawTitle, "Spotify Free", StringComparison.OrdinalIgnoreCase)
            || string.Equals(rawTitle, "Spotify Premium", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        return rawTitle;
    }

    private static string NormalizeTerminal(string rawTitle)
    {
        string current = StripKnownSuffixes(rawTitle, ["Windows Terminal", "Terminal"]);
        if (string.IsNullOrEmpty(current) || IsSameTitle(current, "Terminal"))
        {
            return string.Empty;
        }

        return NormalizeShellPathTitle(current);
    }

    private static string NormalizePowerShell(string rawTitle)
    {
        bool isAdmin = false;
        string current = rawTitle;

        if (AdminPrefixRegex().IsMatch(current))
        {
            isAdmin = true;
            current = AdminPrefixRegex().Replace(current, string.Empty).Trim();
        }

        current = NormalizeShellPathTitle(current);
        if (string.Equals(current, "Windows PowerShell", StringComparison.OrdinalIgnoreCase)
            || string.Equals(current, "PowerShell", StringComparison.OrdinalIgnoreCase)
            || string.Equals(current, "PowerShell 7", StringComparison.OrdinalIgnoreCase))
        {
            return isAdmin ? "Admin" : string.Empty;
        }

        return isAdmin && !string.IsNullOrEmpty(current) ? $"Admin ({current})" : current;
    }

    private static string NormalizeCmd(string rawTitle)
    {
        bool isAdmin = false;
        string current = rawTitle;

        if (AdminPrefixRegex().IsMatch(current))
        {
            isAdmin = true;
            current = AdminPrefixRegex().Replace(current, string.Empty).Trim();
        }

        current = NormalizeShellPathTitle(current);
        if (string.Equals(current, "Command Prompt", StringComparison.OrdinalIgnoreCase)
            || string.Equals(current, "Prompt dei comandi", StringComparison.OrdinalIgnoreCase))
        {
            return isAdmin ? "Admin" : string.Empty;
        }

        return isAdmin && !string.IsNullOrEmpty(current) ? $"Admin ({current})" : current;
    }

    private static string NormalizeSimpleSystemApp(string rawTitle, string appName)
    {
        if (IsSameTitle(rawTitle, appName)
            || string.Equals(rawTitle, "Task Manager", StringComparison.OrdinalIgnoreCase)
            || string.Equals(rawTitle, "Settings", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        return StripKnownSuffixes(rawTitle, [appName, "Task Manager", "Settings"]);
    }

    private static string NormalizeGame(string rawTitle, string appName)
    {
        string current = TrademarkRegex().Replace(rawTitle, string.Empty);
        current = GameTechnicalSuffixRegex().Replace(current, string.Empty);
        current = StripKnownSuffixes(current, [appName]);
        current = StripKnownPrefixes(current, [appName]);
        current = WindowTitleFormatter.NormalizeWhitespace(current);

        // Handle e.g. "League of Legends Client" after stripping "(TM)".
        if (!string.IsNullOrEmpty(appName)
            && current.StartsWith(appName + " ", StringComparison.OrdinalIgnoreCase))
        {
            current = current[(appName.Length + 1)..].Trim();
        }

        if (string.IsNullOrEmpty(current)
            || IsSameTitle(current, appName)
            || string.Equals(current, "Steam", StringComparison.OrdinalIgnoreCase)
            && string.Equals(appName, "Steam", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        return current;
    }

    private static string NormalizeGeneric(string rawTitle, string appName, string procKey, string? exeAppName)
    {
        var candidates = new List<string>(3);
        if (!string.IsNullOrEmpty(appName))
        {
            candidates.Add(appName);
        }

        if (!string.IsNullOrEmpty(exeAppName) && !string.Equals(exeAppName, appName, StringComparison.OrdinalIgnoreCase))
        {
            candidates.Add(exeAppName);
        }

        if (!string.IsNullOrEmpty(procKey) && !string.Equals(procKey, appName, StringComparison.OrdinalIgnoreCase))
        {
            candidates.Add(procKey);
        }

        string current = StripKnownSuffixes(rawTitle, candidates);
        current = StripKnownPrefixes(current, candidates);

        if (string.IsNullOrEmpty(current)
            || candidates.Any(c => IsSameTitle(current, c)))
        {
            return string.Empty;
        }

        return current;
    }

    private static NormalizedWindowTitle CreateResult(string appName, string context, string separator)
    {
        string cleanApp = WindowTitleFormatter.NormalizeWhitespace(appName);
        string cleanContext = WindowTitleFormatter.NormalizeWhitespace(context);

        if (string.IsNullOrEmpty(cleanApp))
        {
            return new NormalizedWindowTitle(string.Empty, cleanContext, cleanContext);
        }

        if (string.IsNullOrEmpty(cleanContext) || IsSameTitle(cleanContext, cleanApp))
        {
            return new NormalizedWindowTitle(cleanApp, string.Empty, cleanApp);
        }

        return new NormalizedWindowTitle(cleanApp, cleanContext, $"{cleanApp}{separator}{cleanContext}");
    }

    private static string NormalizeShellPathTitle(string title)
    {
        string trimmed = title.Trim();
        if (WindowsPathRegex().IsMatch(trimmed))
        {
            string fileName = Path.GetFileName(trimmed);
            if (fileName.Equals("pwsh.exe", StringComparison.OrdinalIgnoreCase)
                || fileName.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase))
            {
                return "PowerShell";
            }

            if (fileName.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase))
            {
                return "Command Prompt";
            }

            if (fileName.Equals("bash.exe", StringComparison.OrdinalIgnoreCase)
                || fileName.Equals("wsl.exe", StringComparison.OrdinalIgnoreCase))
            {
                return "WSL";
            }
        }

        if (string.Equals(trimmed, "Windows PowerShell", StringComparison.OrdinalIgnoreCase))
        {
            return "PowerShell";
        }

        return trimmed;
    }

    private static string ExtractFileNameIfFullPath(string title)
    {
        // Preserve trailing " - ..." context only if the whole string is literally a Windows file path.
        string trimmed = title.Trim();
        if (WindowsPathRegex().IsMatch(trimmed))
        {
            string fileName = Path.GetFileName(trimmed);
            if (!string.IsNullOrEmpty(fileName))
            {
                return fileName;
            }
        }

        return trimmed;
    }

    private static string StripKnownSuffixes(string input, IEnumerable<string> suffixes)
    {
        string current = input.Trim();
        bool changed = true;

        while (changed && current.Length > 0)
        {
            changed = false;
            foreach (string suffix in suffixes)
            {
                if (string.IsNullOrWhiteSpace(suffix))
                {
                    continue;
                }

                if (string.Equals(current, suffix, StringComparison.OrdinalIgnoreCase))
                {
                    return string.Empty;
                }

                foreach (string sep in TrailingSeparators)
                {
                    string token = sep + suffix;
                    if (current.EndsWith(token, StringComparison.OrdinalIgnoreCase))
                    {
                        current = current[..^token.Length].Trim();
                        changed = true;
                        break;
                    }
                }

                if (changed)
                {
                    break;
                }
            }
        }

        return current;
    }

    private static string StripKnownPrefixes(string input, IEnumerable<string> prefixes)
    {
        string current = input.Trim();
        foreach (string prefix in prefixes)
        {
            if (string.IsNullOrWhiteSpace(prefix))
            {
                continue;
            }

            foreach (string sep in LeadingSeparators)
            {
                string token = prefix + sep;
                if (current.StartsWith(token, StringComparison.OrdinalIgnoreCase))
                {
                    return current[token.Length..].Trim();
                }
            }
        }

        return current;
    }

    private static string[] SplitTitleParts(string value) =>
        TitleSegmentSplitRegex()
            .Split(value)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToArray();

    private static string ExtractProcessKey(string? processName)
    {
        string normalized = WindowTitleFormatter.NormalizeWhitespace(processName);
        return TrailingExeRegex().Replace(normalized, string.Empty).Trim();
    }

    private static string HumanizeProcessName(string processKey)
    {
        if (string.IsNullOrEmpty(processKey))
        {
            return string.Empty;
        }

        string spaced = processKey.Replace('_', ' ').Trim();
        if (spaced.Length == 0)
        {
            return string.Empty;
        }

        if (spaced.Equals(spaced.ToLowerInvariant(), StringComparison.Ordinal))
        {
            return char.ToUpper(spaced[0], System.Globalization.CultureInfo.CurrentCulture) + spaced[1..];
        }

        return spaced;
    }

    private static bool IsSameTitle(string a, string b) =>
        string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static readonly string[] TrailingSeparators = [" - ", " \u2014 ", " \u2013 ", " | "];
    private static readonly string[] LeadingSeparators = [" - ", " \u2014 ", " \u2013 ", " | ", ": "];

    [GeneratedRegex(@"\s*(?:[-\u2014\u2013|]\s*)?(?:Profilo|Profile)\s+\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BrowserProfileSuffixRegex();

    [GeneratedRegex(@"\s+(?:e\s+(?:altre\s+\d+\s+pagine|un'altra\s+pagina)|and\s+(?:\d+\s+more\s+pages|1\s+more\s+page))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BrowserExtraPagesRegex();

    [GeneratedRegex(@"\s*[-\u2014\u2013|]\s*$")]
    private static partial Regex TrailingSeparatorRegex();

    [GeneratedRegex(@"^[\u2022\u25CF]\s+")]
    private static partial Regex DirtyIndicatorPrefixRegex();

    [GeneratedRegex(@"^(?:[\u2022\u25CF*]\s*|\(\d+\)\s*)+")]
    private static partial Regex DiscordPrefixRegex();

    [GeneratedRegex(@"^(?:Administrator|Amministratore|Select|Seleziona)\s*:\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AdminPrefixRegex();

    [GeneratedRegex(@"(?:\u2122|\u00AE|\(TM\)|\(R\))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrademarkRegex();

    [GeneratedRegex(@"\s*(?:[-\u2014\u2013]\s*)?(?:\(\s*64-bit\s*\)|64-bit|x64|DirectX\s*\d+|DX\d+|Vulkan|OpenGL)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GameTechnicalSuffixRegex();

    [GeneratedRegex(@"\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingExeRegex();

    [GeneratedRegex(@"^[A-Za-z]:\\[^<>|*?""]+$")]
    private static partial Regex WindowsPathRegex();

    [GeneratedRegex(@"\s+[-\u2014\u2013|]\s+")]
    private static partial Regex TitleSegmentSplitRegex();
}
