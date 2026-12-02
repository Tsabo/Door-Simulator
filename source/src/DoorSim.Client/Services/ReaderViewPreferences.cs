using System.Globalization;
using Microsoft.JSInterop;

namespace DoorSim.Client.Services;

/// <summary>Backlight colour scheme for the mock reader's character LCD.</summary>
public enum ReaderLcdStyle
{
    Blue,
    Green,
    Amber,
    Oled,
}

/// <summary>
/// Per-browser display preferences for the mock reader, persisted to localStorage through
/// js/prefs.js. These are view-only choices — they never reach the server or change what a
/// reader transmits — so, like the theme mode, they live in the browser rather than the database.
/// </summary>
public sealed class ReaderViewPreferences(IJSRuntime js)
{
    public static readonly double[] Scales = [0.75, 1, 1.25, 1.5, 2];

    private const string ScaleKey = "reader.scale";
    private const string LcdStyleKey = "reader.lcdStyle";

    private bool _loaded;

    public double Scale { get; private set; } = 1;

    public ReaderLcdStyle LcdStyle { get; private set; } = ReaderLcdStyle.Blue;

    /// <summary>Raised after any preference changes, so open pages can re-render.</summary>
    public event Action? Changed;

    /// <summary>
    /// Reads the stored values once per app session. Synchronous, like the theme bootstrap, so the
    /// first render already uses the stored scale with no resize flash.
    /// </summary>
    public void EnsureLoaded()
    {
        if (_loaded)
            return;

        _loaded = true;
        var inProcess = (IJSInProcessRuntime)js;

        if (double.TryParse(inProcess.Invoke<string?>("doorsimPrefs.get", ScaleKey), NumberStyles.Float, CultureInfo.InvariantCulture, out var scale)
            && Scales.Contains(scale))
            Scale = scale;

        if (Enum.TryParse<ReaderLcdStyle>(inProcess.Invoke<string?>("doorsimPrefs.get", LcdStyleKey), true, out var style))
            LcdStyle = style;
    }

    public async Task SetScaleAsync(double scale)
    {
        Scale = Scales.Contains(scale)
            ? scale
            : 1;

        await js.InvokeVoidAsync("doorsimPrefs.set", ScaleKey, Scale.ToString(CultureInfo.InvariantCulture));
        Changed?.Invoke();
    }

    public async Task SetLcdStyleAsync(ReaderLcdStyle style)
    {
        LcdStyle = style;
        await js.InvokeVoidAsync("doorsimPrefs.set", LcdStyleKey, style.ToString());
        Changed?.Invoke();
    }
}
