using System.Globalization;

namespace DoorSim.Client.Components.Shared;

public partial class MockReader
{
    private const string Keys = "123456789*0#";

    // Unique suffix so multiple readers on one page don't share the same SVG filter ID.
    private readonly string _uid = Guid.NewGuid().ToString("N")[..8];

    [Parameter]
    [EditorRequired]
    public string Label { get; set; } = string.Empty;

    [Parameter]
    [EditorRequired]
    public ProtocolType Protocol { get; set; }

    [Parameter]
    public bool IsConnected { get; set; }

    [Parameter]
    public ReaderLedState? LedState { get; set; }

    [Parameter]
    public SimulationStatus SimStatus { get; set; }

    /// <summary>Show the character LCD. Ignored for Wiegand, which has no text channel.</summary>
    [Parameter]
    public bool HasDisplay { get; set; }

    [Parameter]
    public bool HasKeypad { get; set; }

    /// <summary>LCD size used until the first status update arrives (the server then sends a sized display).</summary>
    [Parameter]
    public int DisplayRows { get; set; } = ReaderDisplayDefaults.Rows;

    [Parameter]
    public int DisplayColumns { get; set; } = ReaderDisplayDefaults.Columns;

    [Parameter]
    public ReaderDisplayState? Display { get; set; }

    /// <summary>Render size multiplier; 1 is the reader's natural size.</summary>
    [Parameter]
    public double Scale { get; set; } = 1;

    [Parameter]
    public ReaderLcdStyle LcdStyle { get; set; } = ReaderLcdStyle.Blue;

    [Parameter]
    public bool KeysDisabled { get; set; }

    [Parameter]
    public EventCallback<char> OnKey { get; set; }

    // -------------------------------------------------------------------------
    // Layout — one geometry table per reader shape. Coordinates are in viewBox units; the
    // body is drawn 4 units smaller than the viewBox to leave room for the drop shadow.
    // The variants were chosen from docs/mockups/reader-variants.html.
    // -------------------------------------------------------------------------

    private sealed record Box(double X, double Y, double W, double H);

    private sealed record Point(double X, double Y);

    private sealed record TapIcon(double Cx, double Cy, double Size, double Opacity)
    {
        // The arcs are drawn around (38, 56) in the original reader's coordinates.
        public string Transform => $"translate({Fmt(Cx)} {Fmt(Cy)}) scale({Fmt(Size)}) translate(-38 -56)";
    }

    private sealed record Screws(double X1, double X2, double Y);

    private sealed record ReaderLayout(
        double Width,
        double Height,
        Box Led,
        Box? Lcd,
        Box[] Faces,
        TapIcon Tap,
        Box Badge,
        Point Conn,
        Point Buzzer,
        Point? Brand,
        double BrandSize,
        Screws Screws,
        Box? Keypad = null,
        double KeyGapX = 0,
        double KeyGapY = 0,
        bool TranslucentKeys = false);

    // No LCD, no keypad: the original reader, unchanged.
    private static readonly ReaderLayout Classic = new(80, 112,
        Led: new Box(7, 7, 62, 14),
        Lcd: null,
        Faces: [new Box(8, 30, 60, 56)],
        Tap: new TapIcon(38, 56, 1, 1),
        Badge: new Box(48, 32, 16, 8),
        Conn: new Point(63, 81),
        Buzzer: new Point(12, 38),
        Brand: new Point(38, 97),
        BrandSize: 5.5,
        Screws: new Screws(14, 62, 97));

    // LCD only (mockup A): a little taller, LCD above the tap zone.
    private static readonly ReaderLayout DisplayOnly = new(80, 132,
        Led: new Box(7, 7, 62, 14),
        Lcd: new Box(9, 27, 58, 20),
        Faces: [new Box(8, 52, 60, 54)],
        Tap: new TapIcon(38, 79, 1, 1),
        Badge: new Box(48, 54, 16, 8),
        Conn: new Point(63, 100),
        Buzzer: new Point(13, 57),
        Brand: new Point(38, 117),
        BrandSize: 5.5,
        Screws: new Screws(14, 62, 117));

    // LCD and keypad (mockup D): wide terminal, tap zone and keypad side by side.
    private static readonly ReaderLayout Terminal = new(172, 124,
        Led: new Box(7, 7, 154, 10),
        Lcd: new Box(9, 23, 150, 20),
        Faces: [new Box(8, 49, 74, 56), new Box(88, 49, 72, 56)],
        Tap: new TapIcon(45, 77, 1, 1),
        Badge: new Box(62, 51, 16, 8),
        Conn: new Point(77, 100),
        Buzzer: new Point(13, 53),
        Brand: new Point(84, 113),
        BrandSize: 5.5,
        Screws: new Screws(14, 154, 113),
        Keypad: new Box(91, 52, 66, 50),
        KeyGapX: 3,
        KeyGapY: 2.5);

    // Keypad only (mockup F): today's footprint, translucent keys over a faint tap icon.
    private static readonly ReaderLayout KeypadOnly = new(80, 112,
        Led: new Box(7, 7, 62, 14),
        Lcd: null,
        Faces: [new Box(8, 27, 60, 66)],
        Tap: new TapIcon(38, 62, 1.5, 0.18),
        Badge: new Box(30, 96, 16, 7),
        Conn: new Point(62, 100),
        Buzzer: new Point(70, 30),
        Brand: null,
        BrandSize: 0,
        Screws: new Screws(14, 62, 100),
        Keypad: new Box(12, 31, 52, 58),
        KeyGapX: 3,
        KeyGapY: 3,
        TranslucentKeys: true);

    private bool ShowsDisplay => HasDisplay && Protocol == ProtocolType.Osdp;

    private ReaderLayout L => (ShowsDisplay, HasKeypad) switch
    {
        (true, true) => Terminal,
        (true, false) => DisplayOnly,
        (false, true) => KeypadOnly,
        var _ => Classic,
    };

    // "WIEGAND" overflows the 16-unit badge. The classic reader keeps its original badge; the
    // keypad layout (the only other one a Wiegand door can get) widens it about its centre.
    private Box Badge => Protocol == ProtocolType.Wiegand && L != Classic
        ? L.Badge with { X = L.Badge.X - 3, W = L.Badge.W + 6 }
        : L.Badge;

    // -------------------------------------------------------------------------
    // LCD
    // -------------------------------------------------------------------------

    private sealed record LcdColors(string Background, string Foreground);

    private LcdColors LcdPalette => LcdStyle switch
    {
        ReaderLcdStyle.Green => new LcdColors("#3d5a1e", "#d9f99d"),
        ReaderLcdStyle.Amber => new LcdColors("#3a2806", "#fbbf24"),
        ReaderLcdStyle.Oled => new LcdColors("#050505", "#e5e7eb"),
        var _ => new LcdColors("#1d3b8f", "#dbeafe"),
    };

    // Spaces become non-breaking so SVG text keeps leading and repeated spaces (column alignment).
    private IReadOnlyList<string> LcdLines =>
        Display is { Lines.Count: > 0 } display
            ? [.. display.Lines.Select(l => l.Replace(' ', ' '))]
            : [.. Enumerable.Repeat(new string(' ', Math.Max(DisplayColumns, 1)), Math.Max(DisplayRows, 1))];

    private sealed record TextMetrics(double X, double FirstRowY, double RowHeight, double FontSize, double TextWidth);

    // Sizes the font so rows × columns fit the glass, then centres the text at its natural
    // monospace width; textLength pins the grid so columns line up exactly.
    private TextMetrics LcdTextMetrics(Box lcd)
    {
        const double pad = 2;
        const double glyphAspect = 0.6;

        var lines = LcdLines;
        var rows = lines.Count;
        var columns = Math.Max(lines.Max(l => l.Length), 1);
        var innerWidth = lcd.W - pad * 2;
        var rowHeight = (lcd.H - pad * 2) / rows;
        var fontSize = Math.Min(rowHeight * 0.85, innerWidth / columns / glyphAspect);
        var textWidth = columns * fontSize * glyphAspect;

        return new TextMetrics(lcd.X + pad + (innerWidth - textWidth) / 2,
            lcd.Y + pad + rowHeight / 2,
            rowHeight,
            fontSize,
            textWidth);
    }

    // -------------------------------------------------------------------------
    // Keypad
    // -------------------------------------------------------------------------

    private sealed record KeyCap(char Key, Box Rect, double FontSize);

    private IEnumerable<KeyCap> KeypadKeys(Box pad)
    {
        var keyWidth = (pad.W - 2 * L.KeyGapX) / 3;
        var keyHeight = (pad.H - 3 * L.KeyGapY) / 4;
        var fontSize = Math.Min(keyWidth, keyHeight) * 0.62;

        return Keys.Select((key, i) => new KeyCap(key,
            new Box(pad.X + i % 3 * (keyWidth + L.KeyGapX),
                pad.Y + i / 3 * (keyHeight + L.KeyGapY),
                keyWidth,
                keyHeight),
            fontSize));
    }

    private Task OnKeyClick(char key) =>
        KeysDisabled
            ? Task.CompletedTask
            : OnKey.InvokeAsync(key);

    private static string Fmt(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    // -------------------------------------------------------------------------
    // Effective LED color
    // -------------------------------------------------------------------------

    // For OSDP: use what the panel commanded.
    // For Wiegand: derive a colour from simulation status so there is still
    //              a visual cue even though there is no back-channel.
    private OsdpLedColor EffectiveColor => Protocol == ProtocolType.Osdp && LedState is not null
        ? LedState.Color
        : SimStatus switch
        {
            SimulationStatus.Running => OsdpLedColor.Amber,
            SimulationStatus.Success => OsdpLedColor.Green,
            SimulationStatus.Error => OsdpLedColor.Red,
            var _ => OsdpLedColor.Off,
        };

    private bool EffectiveBlink => Protocol == ProtocolType.Osdp
        ? LedState?.Blink ?? false
        : SimStatus == SimulationStatus.Running;

    private string LedCssColor => EffectiveColor switch
    {
        OsdpLedColor.Red => "#ef4444",
        OsdpLedColor.Green => "#22c55e",
        OsdpLedColor.Amber => "#f59e0b",
        OsdpLedColor.Blue => "#3b82f6",
        OsdpLedColor.Magenta => "#d946ef",
        OsdpLedColor.Cyan => "#06b6d4",
        OsdpLedColor.White => "#f8fafc",
        var _ => "#2a2a2c", // Off — matches body colour
    };

    private string LedColorLabel => EffectiveColor switch
    {
        OsdpLedColor.Off => "Off",
        OsdpLedColor.Red => "Red",
        OsdpLedColor.Green => "Green",
        OsdpLedColor.Amber => "Amber",
        OsdpLedColor.Blue => "Blue",
        OsdpLedColor.Magenta => "Magenta",
        OsdpLedColor.Cyan => "Cyan",
        OsdpLedColor.White => "White",
        var _ => "Off",
    };

    private string LedClass => EffectiveBlink
        ? "led-blink"
        : string.Empty;

    // Tap icon follows the LED color when lit, otherwise a neutral dim grey.
    private string TapIconColor => EffectiveColor == OsdpLedColor.Off
        ? "#444"
        : LedCssColor;

    private string ProtocolBadgeFill => Protocol == ProtocolType.Osdp
        ? "#2563eb"
        : "#78716c";
}
