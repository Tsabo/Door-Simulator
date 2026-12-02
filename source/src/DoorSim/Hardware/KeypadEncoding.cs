using System.Text;

namespace DoorSim.Hardware;

/// <summary>
/// Pure keypad rules shared by the simulators, REST validation and MCP tools: which key strings
/// are legal for a door, and how keys are framed on the Wiegand data lines. Kept static and free
/// of hardware so it is unit-testable (the same reason <see cref="OsdpCapabilityMapper" /> exists).
/// </summary>
internal static class KeypadEncoding
{
    /// <summary>Longest key string accepted in one request.</summary>
    public const int MaxKeys = 32;

    /// <summary>Largest PIN a <see cref="WiegandKeypadMode.Pin26" /> frame can carry (16-bit card number).</summary>
    public const int MaxPin26Value = ushort.MaxValue;

    /// <summary>Door-independent checks: non-empty, length cap, and only 0-9, * and #.</summary>
    public static string? ValidateKeys(string? keys)
    {
        if (string.IsNullOrEmpty(keys))
            return "Keys cannot be empty.";

        if (keys.Length > MaxKeys)
            return $"Keys cannot exceed {MaxKeys} characters.";

        foreach (var c in keys)
        {
            if (!IsKey(c))
                return "Keys must contain only the digits 0-9, '*' and '#'.";
        }

        return null;
    }

    /// <summary>
    /// Full check for sending <paramref name="keys" /> to a specific door: the door must have a
    /// keypad, and a Wiegand <see cref="WiegandKeypadMode.Pin26" /> door needs every PIN
    /// terminated by '#' and small enough for a 16-bit card number.
    /// </summary>
    public static string? ValidateFor(DoorConfiguration config, string? keys)
    {
        if (ValidateKeys(keys) is { } keysError)
            return keysError;

        if (!config.HasKeypad)
            return $"Door {config.Id} ({config.Label}) has no keypad. Enable 'Has keypad' in the door settings.";

        if (config.Protocol == ProtocolType.Wiegand && EffectiveMode(config) == WiegandKeypadMode.Pin26)
            return SplitPins(keys!, out var _);

        return null;
    }

    /// <summary>Simulator-side backstop for <see cref="ValidateFor" />; endpoints and MCP tools check first.</summary>
    /// <exception cref="InvalidOperationException">The door has no keypad.</exception>
    /// <exception cref="ArgumentException">The keys are not valid for this door.</exception>
    public static void ThrowIfInvalid(DoorConfiguration config, string keys)
    {
        if (ValidateFor(config, keys) is not { } error)
            return;

        if (!config.HasKeypad)
            throw new InvalidOperationException(error);

        throw new ArgumentException(error, nameof(keys));
    }

    /// <summary>The door's Wiegand keypad mode, with null resolved to the stock <see cref="WiegandKeypadMode.FourBit" />.</summary>
    public static WiegandKeypadMode EffectiveMode(DoorConfiguration config) =>
        config.WiegandKeypadMode ?? WiegandKeypadMode.FourBit;

    /// <summary>
    /// The Wiegand frames to transmit for <paramref name="keys" />, one bit string per message.
    /// Burst modes produce one frame per key; Pin26 produces one 26-bit frame per '#'-terminated PIN.
    /// </summary>
    /// <exception cref="ArgumentException">The keys are not valid for the mode (see <see cref="ValidateFor" />).</exception>
    public static IReadOnlyList<string> WiegandFrames(string keys, WiegandKeypadMode mode, byte facilityCode)
    {
        if (ValidateKeys(keys) is { } keysError)
            throw new ArgumentException(keysError, nameof(keys));

        switch (mode)
        {
            case WiegandKeypadMode.FourBit:
                return [.. keys.Select(FourBit)];
            case WiegandKeypadMode.EightBit:
                return [.. keys.Select(EightBit)];
            case WiegandKeypadMode.Pin26:
                if (SplitPins(keys, out var pins) is { } pinError)
                    throw new ArgumentException(pinError, nameof(keys));

                return [.. pins.Select(pin => Pin26(pin, facilityCode))];
            default:
                throw new ArgumentOutOfRangeException(nameof(mode), mode, null);
        }
    }

    /// <summary>4-bit burst: digits as their value, * = 10 (1010), # = 11 (1011).</summary>
    internal static string FourBit(char key) =>
        Convert.ToString(KeyValue(key), 2).PadLeft(4, '0');

    /// <summary>8-bit burst: the inverted key nibble followed by the key nibble, so 1 → 1110 0001.</summary>
    internal static string EightBit(char key)
    {
        var value = KeyValue(key);

        return Convert.ToString((~value & 0xF) << 4 | value, 2).PadLeft(8, '0');
    }

    /// <summary>A PIN sent as the card number of a standard 26-bit frame.</summary>
    internal static string Pin26(ushort pin, byte facilityCode) =>
        Convert.ToString((long)WiegandTransmitter.BuildWiegand26(facilityCode, pin), 2).PadLeft(26, '0');

    /// <summary>
    /// Splits a Pin26 key string into PINs the way a buffering reader would: digits accumulate,
    /// '*' clears the buffer, '#' submits it. Returns an error when a PIN is empty, too large, or
    /// left unsubmitted at the end of the string.
    /// </summary>
    private static string? SplitPins(string keys, out List<ushort> pins)
    {
        pins = [];
        var buffer = new StringBuilder();

        foreach (var c in keys)
        {
            switch (c)
            {
                case '*':
                    buffer.Clear();
                    break;
                case '#':
                    if (buffer.Length == 0)
                        return "Pin26 keypad mode needs at least one digit before '#'.";

                    // TryParse fails on overflow, so an over-long PIN reports cleanly instead of throwing.
                    if (!uint.TryParse(buffer.ToString(), out var pin) || pin > MaxPin26Value)
                        return $"Pin26 keypad mode PINs cannot exceed {MaxPin26Value} (a 16-bit card number).";

                    pins.Add((ushort)pin);
                    buffer.Clear();
                    break;
                default:
                    buffer.Append(c);
                    break;
            }
        }

        return buffer.Length > 0
            ? "Pin26 keypad mode only transmits on '#'; end the PIN with '#'."
            : null;
    }

    private static bool IsKey(char c) => c is >= '0' and <= '9' or '*' or '#';

    private static int KeyValue(char key) => key switch
    {
        >= '0' and <= '9' => key - '0',
        '*' => 10,
        '#' => 11,
        var _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Keypad keys are 0-9, '*' and '#'."),
    };
}
