namespace DoorSim.Client.Components.Pages;

public partial class Settings
{
    private string? _error;
    private TimingFormModel _form = new();
    private bool _loading = true;
    private bool _saved;
    private bool _saving;
    private SystemInfo? _systemInfo;

    private static readonly ReaderDisplayState PreviewDisplay = new(["    DoorSim     ", "  Present card  "], false);

    protected override async Task OnInitializedAsync()
    {
        ReaderPrefs.EnsureLoaded();

        var systemInfoTask = SystemClient.GetInfoAsync();
        var current = await SettingsClient.GetTimingAsync();
        _form = new TimingFormModel
        {
            CardToDoorDelayMs = current.CardToDoorDelayMs,
            DoorOpenMs = current.DoorOpenMs,
            RexLeadMs = current.RexLeadMs,
            QuickRexMs = current.QuickRexMs,
            MetricsRetentionDays = current.MetricsRetentionDays,
            QueueItemDelayMs = current.QueueItemDelayMs,
        };

        _systemInfo = await systemInfoTask;
        _loading = false;
    }

    private async Task SaveAsync()
    {
        _saving = true;
        _saved = false;
        _error = null;

        var dto = new SimulationTimingSettings(
            _form.CardToDoorDelayMs,
            _form.DoorOpenMs,
            _form.RexLeadMs,
            _form.QuickRexMs,
            _form.MetricsRetentionDays,
            _form.QueueItemDelayMs);

        var (_, error) = await SettingsClient.UpdateTimingAsync(dto);
        if (error is not null)
            _error = error;
        else
            _saved = true;

        _saving = false;
    }

    private sealed class TimingFormModel
    {
        public int CardToDoorDelayMs { get; set; } = 500;
        public int DoorOpenMs { get; set; } = 5000;
        public int RexLeadMs { get; set; } = 500;
        public int QuickRexMs { get; set; } = 2000;
        public int MetricsRetentionDays { get; set; } = 30;
        public int QueueItemDelayMs { get; set; } = 1000;
    }
}
