using Avalonia.Controls;
using RTXLens.App.Controls;
using static RTXLens.App.Views.Configuration.ConfigurationPage;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;
using static RTXLens.App.Views.Shell.DesktopControls;

namespace RTXLens.App.Views.Configuration;

internal sealed partial class FleetView
{
    private readonly NumericUpDown _retention = Number(1, 365, 1);
    private readonly ContentControl _storageAlert = Alert();
    private readonly ContentControl _clearReview = new() { IsVisible = false };
    private readonly StackPanel _retentionSettings = new() { Spacing = 8 };
    private readonly Button _saveRetention;
    private readonly Button _clearStorage;

    private SectionPanel StorageSettings()
    {
        _retention.Width = 138;
        _retention.ValueChanged += (_, _) => RefreshRetention();

        _retentionSettings.Children.Add(Actions(Title("Keep records for", size: 14), _retention, Caption("days"), _saveRetention));
        _retentionSettings.Children.Add(Caption("Keep incidents, activity and last known device readings on this manager for 1–365 days."));

        _clearReview.Content = Stack(Title("Clear all saved fleet data on this PC?", "ErrorBrush"),
            Caption("This permanently removes local fleet history, activity and saved readings. Paired PCs, live monitoring and records on agents are unaffected."),
            Actions(RemoveButton("Clear permanently", ClearStorageAsync),
                ActionButton("Cancel", "cancel-action", () => ReviewClear(false))));

        var section = Section("Fleet storage", Stack(_retentionSettings, _clearReview, _storageAlert));
        section.HeaderActions = _clearStorage;

        return section;
    }

    private void ReviewClear(bool reviewing)
    {
        _clearReview.IsVisible = reviewing;
        _retentionSettings.IsVisible = !reviewing;
        _clearStorage.IsVisible = !reviewing;

        RefreshRetention();
    }

    private void RefreshRetention()
    {
        var days = _retention.Value;
        var saved = _status?.Options.RetentionDays;

        _saveRetention.IsEnabled = days is >= 1 and <= 365 && days != saved;

        SetAlert(_storageAlert, !_clearReview.IsVisible && days < saved
            ? $"Saving will delete fleet records older than {days} days on this PC." : null, "warning");
    }

    private Task SaveRetentionAsync() => RunAsync(_storageAlert, async api =>
    {
        var options = _status!.Options with { RetentionDays = Whole(_retention, "Retention period") };

        await ConfigureAsync(api, options);

        RefreshRetention();
        SetAlert(_storageAlert, "Fleet retention saved.", "success");
    });

    private Task ClearStorageAsync() => RunAsync(_storageAlert, async api =>
    {
        await api.ClearFleetStorageAsync(Shell.StopToken);

        ReviewClear(false);
        SetAlert(_storageAlert, "Fleet storage cleared. Live monitoring continues.", "success");
    });
}
