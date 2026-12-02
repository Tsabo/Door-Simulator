using OSDP.Net;
using OSDP.Net.Model;
using OSDP.Net.Model.CommandData;
using OSDP.Net.Model.ReplyData;
using CommunicationConfiguration = OSDP.Net.Model.CommandData.CommunicationConfiguration;
using DeviceCapabilities = OSDP.Net.Model.ReplyData.DeviceCapabilities;
using ManufacturerSpecific = OSDP.Net.Model.CommandData.ManufacturerSpecific;

namespace DoorSim.Hardware;

/// <summary>
/// Extends <see cref="Device" /> with structured logging of every CP command received,
/// and provides OSDP-compliant responses for the handshake and polling commands.
/// The base <see cref="Device" /> class returns NAK for every <c>Handle*</c> method by
/// default — all overrides here must return a real reply rather than calling base.
/// </summary>
internal sealed class LoggingDevice : Device
{
    private readonly int _baudRate;
    private readonly OsdpComsetBehavior _comsetBehavior;
    private readonly int _doorId;

    private readonly Func<bool> _getDoorOpen;
    private readonly Func<bool> _getRexActive;
    private readonly DeviceIdentification _identification;
    private readonly string _label;
    private readonly ILogger _logger;
    private readonly bool _nakManufacturerCommand;

    // Replies for the osdp_CAP and osdp_ID handshake, built once per door from its advanced
    // OSDP settings. These are operator-declared, NOT a description of what the simulator
    // actually supports — a door may deliberately over-state its capabilities to test how a
    // panel reacts. Per-instance rather than static: making them static again would silently
    // re-share one door's declared personality across every door.
    private readonly DeviceCapabilities _pdCapabilities;

    // Cancels any pending revert-to-permanent task when a new LED command arrives.
    private CancellationTokenSource _ledRevertCts = new();

    // Volatile reference ensures the latest state is visible across threads without locking.
    // ReaderLedState is an immutable record so partial reads are impossible. Initial value is
    // set in the constructor from the door's configured idle color (stock: Off).
    private volatile ReaderLedState _ledState;

    // Character display (null when the door has no LCD). _permanentText is the buffer permanent
    // osdp_TEXT writes into; _displayState is what the UI sees — the permanent text, or a
    // temporary overlay until its timer reverts it. _textLock serialises buffer updates against
    // the revert task.
    private readonly bool _hasDisplay;
    private readonly Lock _textLock = new();
    private string[] _permanentText = [];
    private CancellationTokenSource _textRevertCts = new();
    private volatile ReaderDisplayState? _displayState;

    // Mutated when an accepted osdp_COMSET changes the address, so a later pdCOMMSET reply
    // reports the address the PD will actually answer on.
    private volatile byte _osdpAddress;

    public LoggingDevice(DeviceConfiguration config,
        ILoggerFactory loggerFactory,
        DoorConfiguration door,
        int baudRate,
        Func<bool> getDoorOpen,
        Func<bool> getRexActive)
        : base(config, loggerFactory)
    {
        _logger = loggerFactory.CreateLogger<LoggingDevice>();
        _doorId = door.Id;
        _label = door.Label;
        _getDoorOpen = getDoorOpen;
        _getRexActive = getRexActive;
        _osdpAddress = config.Address;
        _baudRate = baudRate;

        _nakManufacturerCommand = door.OsdpNakManufacturerCommand;
        _comsetBehavior = door.OsdpComsetHandling;
        _pdCapabilities = OsdpCapabilityMapper.BuildCapabilities(door);
        _identification = OsdpCapabilityMapper.BuildIdentification(door);
        _ledState = new ReaderLedState(door.OsdpDefaultLedColor ?? OsdpLedColor.Off, false, false);

        _hasDisplay = door.HasDisplay;
        if (_hasDisplay)
        {
            var (rows, columns) = OsdpTextMapper.SizeOf(door);
            _permanentText = OsdpTextMapper.Blank(rows, columns);
            _displayState = new ReaderDisplayState(_permanentText, false);
        }
    }

    /// <summary>The last LED and buzzer state commanded by the panel.</summary>
    public ReaderLedState CurrentLedState => _ledState;

    /// <summary>The character display as last written by osdp_TEXT; null when the door has no LCD.</summary>
    public ReaderDisplayState? CurrentDisplayState => _displayState;

    // -------------------------------------------------------------------------
    // Connection setup — logged at Debug; fire once per session
    // -------------------------------------------------------------------------

    protected override PayloadData HandleIdReport()
    {
        _logger.LogDebug("Door {Id} ({Label}): CP requested osdp_ID (connection setup)", _doorId, _label);

        return _identification;
    }

    protected override PayloadData HandleDeviceCapabilities()
    {
        _logger.LogDebug("Door {Id} ({Label}): CP requested osdp_CAP (connection setup)", _doorId, _label);

        return _pdCapabilities;
    }

    // -------------------------------------------------------------------------
    // Panel response to card reads — logged at Debug.
    // If these fire after a card send, the panel saw the card.
    // -------------------------------------------------------------------------

    protected override PayloadData HandleReaderLEDControl(ReaderLedControls controls)
    {
        var led0 = controls.Controls.FirstOrDefault(p => p.LedNumber == 0)
                   ?? controls.Controls.FirstOrDefault();

        if (led0 is null)
            return new Ack();

        // Cancel any previously scheduled revert.
        var oldCts = Interlocked.Exchange(ref _ledRevertCts, new CancellationTokenSource());
        oldCts.Cancel();
        oldCts.Dispose();

        var isTemp = led0 is
        {
            TemporaryMode: TemporaryReaderControlCode.SetTemporaryAndStartTimer,
            TemporaryTimer: > 0,
        };

        var tempVisibleBlink = ShouldVisiblyBlink(led0.TemporaryOnColor, led0.TemporaryOffColor, led0.TemporaryOffTime);
        var permVisibleBlink = led0.PermanentMode == PermanentReaderControlCode.SetPermanentState
                               && ShouldVisiblyBlink(led0.PermanentOnColor, led0.PermanentOffColor, led0.PermanentOffTime);

        _logger.LogDebug(
            "Door {Id} ({Label}): osdp_LED led={Led} tmp(mode={TmpMode},timer={TmpTimer},on={TmpOn},off={TmpOff},offTime={TmpOffTime},blink={TmpBlink}) perm(mode={PermMode},on={PermOn},off={PermOff},offTime={PermOffTime},blink={PermBlink})",
            _doorId,
            _label,
            led0.LedNumber,
            led0.TemporaryMode,
            led0.TemporaryTimer,
            led0.TemporaryOnColor,
            led0.TemporaryOffColor,
            led0.TemporaryOffTime,
            tempVisibleBlink,
            led0.PermanentMode,
            led0.PermanentOnColor,
            led0.PermanentOffColor,
            led0.PermanentOffTime,
            permVisibleBlink);

        // Permanent state — render as steady color in the mock UI.
        // Panels often use permanent blink patterns as heartbeat/idle signals, which causes
        // "always blinking" readers in the simulator and masks temporary card feedback.
        var permColor = MapLedColor(led0.PermanentOnColor);
        var permanentState = new ReaderLedState(permColor, false, _ledState.BuzzerActive);

        if (isTemp)
        {
            // Show the temporary (flash) color immediately …
            var tempColor = MapLedColor(led0.TemporaryOnColor);
            _ledState = new ReaderLedState(tempColor, tempVisibleBlink, _ledState.BuzzerActive);

            // … then revert to the permanent state after TemporaryTimer × 100 ms.
            var revertMs = led0.TemporaryTimer * 100;
            var revertCts = _ledRevertCts;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(revertMs, revertCts.Token).ConfigureAwait(false);
                    _ledState = permanentState;
                }
                catch (OperationCanceledException) { }
            }, revertCts.Token);
        }
        else if (led0.TemporaryMode == TemporaryReaderControlCode.CancelAnyTemporaryAndDisplayPermanent
                 || led0.PermanentMode == PermanentReaderControlCode.SetPermanentState)
            _ledState = permanentState;

        return new Ack();
    }

    protected override PayloadData HandleBuzzerControl(ReaderBuzzerControl control)
    {
        _logger.LogInformation(
            "Door {Id} ({Label}): CP sent osdp_BUZ — panel is responding to a card event: {Control}",
            _doorId, _label, control);

        _ledState = new ReaderLedState(_ledState.Color, _ledState.Blink,
            control.ToneCode == ToneCode.Default);

        return new Ack();
    }

    protected override PayloadData HandleTextOutput(ReaderTextOutput textOutput)
    {
        _logger.LogInformation(
            "Door {Id} ({Label}): CP sent osdp_TEXT {Command} row={Row} col={Column} tempTime={TempTime} — \"{Text}\"",
            _doorId, _label, textOutput.TextCommand, textOutput.Row, textOutput.Column,
            textOutput.TemporaryTextTime, textOutput.Text);

        if (!_hasDisplay)
            return new Ack();

        var wrap = OsdpTextMapper.Wraps(textOutput.TextCommand);

        lock (_textLock)
        {
            // Any new text cancels a pending temporary revert.
            var oldCts = Interlocked.Exchange(ref _textRevertCts, new CancellationTokenSource());
            oldCts.Cancel();
            oldCts.Dispose();

            if (!OsdpTextMapper.IsTemporary(textOutput.TextCommand))
            {
                _permanentText = OsdpTextMapper.Apply(_permanentText, textOutput.Row, textOutput.Column, textOutput.Text, wrap);
                _displayState = new ReaderDisplayState(_permanentText, false);

                return new Ack();
            }

            // Temporary text overlays a copy of the permanent text, then reverts to it.
            var overlay = OsdpTextMapper.Apply(_permanentText, textOutput.Row, textOutput.Column, textOutput.Text, wrap);
            _displayState = new ReaderDisplayState(overlay, true);

            if (OsdpTextMapper.TemporaryDuration(textOutput.TemporaryTextTime) is not { } duration)
                return new Ack();

            var revertCts = _textRevertCts;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(duration, revertCts.Token).ConfigureAwait(false);

                    lock (_textLock)
                    {
                        if (!revertCts.IsCancellationRequested)
                            _displayState = new ReaderDisplayState(_permanentText, false);
                    }
                }
                catch (OperationCanceledException) { }
            }, revertCts.Token);
        }

        return new Ack();
    }

    // -------------------------------------------------------------------------
    // Output / access control responses
    // -------------------------------------------------------------------------

    protected override PayloadData HandleOutputControl(OutputControls controls)
    {
        _logger.LogInformation(
            "Door {Id} ({Label}): CP sent osdp_OUT (relay/output control): {Controls}",
            _doorId, _label, controls);

        return new Ack();
    }

    protected override PayloadData HandleManufacturerCommand(ManufacturerSpecific commandPayload)
    {
        _logger.LogInformation(
            "Door {Id} ({Label}): CP sent osdp_MFG vendor={Vendor} data={Data} [Response={Response}]",
            _doorId, _label,
            BitConverter.ToString(commandPayload.VendorCode),
            BitConverter.ToString(commandPayload.Data),
            _nakManufacturerCommand
                ? "NAK"
                : "ACK");

        return _nakManufacturerCommand
            ? new Nak(ErrorCode.UnknownCommandCode)
            : new Ack();
    }

    // -------------------------------------------------------------------------
    // Ongoing status polls — logged at Trace to avoid noise at Debug
    // -------------------------------------------------------------------------

    protected override PayloadData HandleLocalStatusReport()
    {
        _logger.LogTrace("Door {Id} ({Label}): CP sent osdp_LSTAT", _doorId, _label);

        return new LocalStatus(false, false);
    }

    protected override PayloadData HandleReaderStatusReport()
    {
        _logger.LogTrace("Door {Id} ({Label}): CP sent osdp_RSTAT", _doorId, _label);

        return new ReaderStatus([ReaderTamperStatus.Normal]);
    }

    protected override PayloadData HandleInputStatusReport()
    {
        _logger.LogTrace("Door {Id} ({Label}): CP sent osdp_ISTAT", _doorId, _label);

        return new InputStatus([
            _getDoorOpen()
                ? InputStatusValue.Active
                : InputStatusValue.Inactive, // DPS
            _getRexActive()
                ? InputStatusValue.Active
                : InputStatusValue.Inactive, // REX
        ]);
    }

    /// <remarks>
    /// The base class inspects this reply: a pdCOMMSET reply whose address differs from the
    /// current one causes it to update its own device configuration, which the connection loop
    /// re-reads on every incoming connection. That update happens through a private method, so
    /// it cannot be undone from here — which is why an accepted address change unavoidably
    /// takes effect on the next reconnect, and why the enum member is named for that rather
    /// than for merely acknowledging. The listener is never restarted, so the requested baud
    /// rate is echoed back but never applied.
    /// </remarks>
    protected override PayloadData HandleCommunicationSet(CommunicationConfiguration config)
    {
        if (_comsetBehavior == OsdpComsetBehavior.Nak)
        {
            _logger.LogInformation(
                "Door {Id} ({Label}): CP sent osdp_COMSET (address={Addr}, baud={Baud}) — replying Nak (COMSET declared unsupported)",
                _doorId, _label, config.Address, config.BaudRate);

            return new Nak(ErrorCode.UnknownCommandCode);
        }

        var accept = _comsetBehavior == OsdpComsetBehavior.AcceptAddress;
        var address = accept
            ? config.Address
            : _osdpAddress;

        var baudRate = accept
            ? config.BaudRate
            : _baudRate;

        if (accept && address != _osdpAddress)
        {
            _logger.LogWarning(
                "Door {Id} ({Label}): accepted osdp_COMSET address {OldAddr} -> {NewAddr} (baud {Baud} echoed but NOT applied). "
                + "The new address takes effect on the next connection; the stored door configuration still says {StoredAddr} — update it to persist this.",
                _doorId, _label, _osdpAddress, address, config.BaudRate, _osdpAddress);

            _osdpAddress = address;
        }
        else
        {
            _logger.LogDebug(
                "Door {Id} ({Label}): CP sent osdp_COMSET (address={Addr}, baud={Baud}) — {Behavior}; replying address={ReplyAddr}, baud={ReplyBaud}",
                _doorId, _label, config.Address, config.BaudRate, _comsetBehavior, address, baudRate);
        }

        // Must return the ReplyData type (pdCOMMSET reply), not the CommandData type.
        return new OSDP.Net.Model.ReplyData.CommunicationConfiguration(address, baudRate);
    }


    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    // The simulator UI can render a single color + optional blink; it cannot display
    // alternating two-color patterns. Treat blink as a visible pulse only when the
    // panel cycles from a lit color to black.
    private static bool ShouldVisiblyBlink(LedColor onColor, LedColor offColor, byte offTime) =>
        offTime > 0 && onColor != LedColor.Black && offColor == LedColor.Black;

    private static OsdpLedColor MapLedColor(LedColor c) => c switch
    {
        LedColor.Red => OsdpLedColor.Red,
        LedColor.Green => OsdpLedColor.Green,
        LedColor.Amber => OsdpLedColor.Amber,
        LedColor.Blue => OsdpLedColor.Blue,
        LedColor.Magenta => OsdpLedColor.Magenta,
        LedColor.Cyan => OsdpLedColor.Cyan,
        LedColor.White => OsdpLedColor.White,
        var _ => OsdpLedColor.Off, // Black / None
    };
}
