using System;
using System.Threading;
using ActiveWindowDockBand.Band;
using ActiveWindowDockBand.Core;
using ActiveWindowDockBand.Helpers;
using ActiveWindowDockBand.Pages;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace ActiveWindowDockBand;

public sealed partial class ActiveWindowCommandsProvider : CommandProvider
{
    private readonly SettingsManager _settingsManager = new();
    private readonly ActiveWindowTracker _tracker;
    private readonly WindowIconExtractor _iconExtractor = new();
    private readonly AppIconResolver _iconResolver;
    private readonly ActiveWindowDetailsPage _detailsPage;
    private readonly CommandItem _topLevelItem;
    private readonly ActiveWindowDockItem _dockItem;
    private readonly WrappedDockItem _dockBand;
    private int _disposed;

    public ActiveWindowCommandsProvider()
    {
        Id = ActiveWindowIds.ProviderId;
        DisplayName = "Active Window";
        Icon = IconHelpers.FromRelativePaths("Assets\\DockIcon.light.png", "Assets\\DockIcon.dark.png");
        Settings = _settingsManager.Settings;

        _iconResolver = new AppIconResolver(_iconExtractor, Icon);
        _tracker = new ActiveWindowTracker(CreateIgnorePredicate(_settingsManager));
        _detailsPage = new ActiveWindowDetailsPage(() => _tracker.CurrentWindow);

        _topLevelItem = new CommandItem(_detailsPage)
        {
            Title = DisplayName,
            Subtitle = "Inspect the active foreground window (title, process, path, HWND)",
            Icon = Icon,
            MoreCommands = [new CommandContextItem(_settingsManager.Settings.SettingsPage)],
        };

        _dockItem = new ActiveWindowDockItem(_tracker, _settingsManager, _detailsPage, _iconResolver);
        _dockBand = new WrappedDockItem([_dockItem], ActiveWindowIds.DockBandId, "Active Window")
        {
            Icon = Icon,
        };

        _settingsManager.Settings.SettingsChanged += OnSettingsChanged;
        _tracker.Start();
    }

    public override ICommandItem[] TopLevelCommands() => [_topLevelItem];

    public override ICommandItem[] GetDockBands() => [_dockBand];

    public override ICommandItem? GetCommandItem(string id)
    {
        if (string.Equals(id, ActiveWindowIds.DetailsPageId, StringComparison.Ordinal))
        {
            return _topLevelItem;
        }

        if (string.Equals(id, ActiveWindowIds.DockBandCommandId, StringComparison.Ordinal))
        {
            return new ListItem(_dockItem.CopyTitleCommand)
            {
                Title = _dockItem.Title,
                Subtitle = _dockItem.Subtitle,
                Icon = Icon,
            };
        }

        return null;
    }

    public override void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _settingsManager.Settings.SettingsChanged -= OnSettingsChanged;
        _dockItem.Dispose();
        _tracker.Dispose();
        _iconResolver.Dispose();

        GC.SuppressFinalize(this);
        base.Dispose();
    }

    private void OnSettingsChanged(object sender, Settings args) =>
        _tracker.ShouldIgnoreProcess = CreateIgnorePredicate(_settingsManager);

    private static Func<string, bool> CreateIgnorePredicate(SettingsManager settings) =>
        processName => settings.IgnoreCommandPalette && IsCommandPaletteProcess(processName);

    private static bool IsCommandPaletteProcess(string processName) =>
        string.Equals(processName, "Microsoft.CmdPal.UI", StringComparison.OrdinalIgnoreCase)
        || string.Equals(processName, "CmdPal", StringComparison.OrdinalIgnoreCase);
}
