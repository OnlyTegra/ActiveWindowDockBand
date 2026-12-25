using System;
using System.Globalization;
using System.Threading;
using ActiveWindowDockBand.Core;
using ActiveWindowDockBand.Helpers;
using ActiveWindowDockBand.Pages;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace ActiveWindowDockBand.Band;

internal sealed partial class ActiveWindowDockItem : ListItem, IDisposable
{
    private const string DockMinLabelWidthKey = "Microsoft.CommandPalette.Dock.MinLabelWidth";
    private const string DockMaxLabelWidthKey = "Microsoft.CommandPalette.Dock.MaxLabelWidth";
    private const string DockLabelWidthPropertyName = "DockLabelWidth";

    private readonly IActiveWindowTracker _tracker;
    private readonly SettingsManager _settingsManager;
    private readonly ActiveWindowDetailsPage _detailsPage;
    private readonly AppIconResolver _iconResolver;
    private readonly CopyTextCommand _copyTitleCommand;
    private readonly CopyTextCommand _copyProcessCommand;
    private readonly Lock _updateLock = new();
    private string? _currentIconKey;
    private string? _currentMaxLabelWidth;
    private bool _disposed;

    internal CopyTextCommand CopyTitleCommand => _copyTitleCommand;

    public ActiveWindowDockItem(
        IActiveWindowTracker tracker,
        SettingsManager settingsManager,
        ActiveWindowDetailsPage detailsPage,
        AppIconResolver iconResolver)
    {
        ArgumentNullException.ThrowIfNull(tracker);
        ArgumentNullException.ThrowIfNull(settingsManager);
        ArgumentNullException.ThrowIfNull(detailsPage);
        ArgumentNullException.ThrowIfNull(iconResolver);

        _tracker = tracker;
        _settingsManager = settingsManager;
        _detailsPage = detailsPage;
        _iconResolver = iconResolver;

        _copyTitleCommand = new CopyTextCommand(string.Empty)
        {
            Id = ActiveWindowIds.DockBandCommandId,
            Name = "Active Window — Copy full title",
        };

        _copyProcessCommand = new CopyTextCommand(string.Empty)
        {
            Id = ActiveWindowIds.CopyProcessCommandId,
            Name = "Active Window — Copy process name",
        };

        Command = _copyTitleCommand;
        Icon = _iconResolver.FallbackIcon;
        _currentIconKey = AppIconResolver.DefaultIconKey;

        MoreCommands =
        [
            new CommandContextItem(_copyTitleCommand),
            new CommandContextItem(_copyProcessCommand),
            new CommandContextItem(_detailsPage),
            new CommandContextItem(_settingsManager.Settings.SettingsPage),
        ];

        ApplyDockLabelWidthConstraints();

        _tracker.ActiveWindowChanged += OnActiveWindowChanged;
        _settingsManager.Settings.SettingsChanged += OnSettingsChanged;

        UpdateFromWindow(_tracker.CurrentWindow);
    }

    public void UpdateFromWindow(ActiveWindowInfo info)
    {
        ActiveWindowInfo effectiveInfo = info ?? ActiveWindowInfo.Empty;
        WindowFormatOptions options = _settingsManager.ToFormatOptions();
        bool showAppIcon = _settingsManager.ShowActiveAppIcon;

        lock (_updateLock)
        {
            if (_disposed)
            {
                return;
            }
        }

        // Resolve icon outside _updateLock so Win32/stream work never blocks disposal or reads.
        (IconInfo resolvedIcon, string iconKey) = _iconResolver.Resolve(effectiveInfo, showAppIcon);
        FormattedWindowDisplay formatted = WindowTitleFormatter.Format(effectiveInfo, options);

        lock (_updateLock)
        {
            if (_disposed)
            {
                return;
            }

            if (!string.Equals(_copyTitleCommand.Text, formatted.FullTitle, StringComparison.Ordinal))
            {
                _copyTitleCommand.Text = formatted.FullTitle;
            }

            if (!string.Equals(_copyProcessCommand.Text, formatted.ProcessName, StringComparison.Ordinal))
            {
                _copyProcessCommand.Text = formatted.ProcessName;
            }

            _detailsPage.Update(effectiveInfo);

            if (!string.Equals(_currentIconKey, iconKey, StringComparison.Ordinal))
            {
                _currentIconKey = iconKey;
                Icon = resolvedIcon;
            }

            if (!string.Equals(Title, formatted.Title, StringComparison.Ordinal))
            {
                Title = formatted.Title;
            }

            if (!string.Equals(Subtitle, formatted.Subtitle, StringComparison.Ordinal))
            {
                Subtitle = formatted.Subtitle;
            }
        }
    }

    private void ApplyDockLabelWidthConstraints()
    {
        int effectiveMax = WindowTitleFormatter.GetEffectiveMaxLength(_settingsManager.ToFormatOptions());
        string maxLabelWidth = $"{effectiveMax.ToString(CultureInfo.InvariantCulture)}ch";

        bool changed = false;
        lock (_updateLock)
        {
            if (_disposed)
            {
                return;
            }

            if (!string.Equals(_currentMaxLabelWidth, maxLabelWidth, StringComparison.Ordinal))
            {
                IDictionary<string, object> properties = GetProperties();
                properties[DockMinLabelWidthKey] = 0.0;
                properties[DockMaxLabelWidthKey] = maxLabelWidth;
                _currentMaxLabelWidth = maxLabelWidth;
                changed = true;
            }
        }

        if (changed)
        {
            OnPropertyChanged(DockLabelWidthPropertyName);
        }
    }

    private void OnActiveWindowChanged(object? sender, ActiveWindowInfo info) =>
        UpdateFromWindow(info);

    private void OnSettingsChanged(object sender, Settings args)
    {
        ApplyDockLabelWidthConstraints();
        UpdateFromWindow(_tracker.CurrentWindow);
    }

    public void Dispose()
    {
        lock (_updateLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _tracker.ActiveWindowChanged -= OnActiveWindowChanged;
            _settingsManager.Settings.SettingsChanged -= OnSettingsChanged;
        }
    }
}
