using System.IO.Ports;

namespace DoorSim.Services;

/// <summary>
/// CRUD service for <see cref="DoorConfigEntity" />.
/// Validates GPIO pin and Modbus channel uniqueness, and OSDP baud rate values.
/// Rejects GPIO-dependent settings (Wiegand, GPIO DPS/REX pins) when <see cref="HostCapabilities" />
/// reports no GPIO; <paramref name="capabilities" /> defaults to <see cref="HostCapabilities.Unrestricted" />.
/// </summary>
public class DoorConfigService(DoorSimDbContext db, HostCapabilities? capabilities = null)
{
    private readonly HostCapabilities _capabilities = capabilities ?? HostCapabilities.Unrestricted;

    public async Task<DoorConfiguration[]> GetAllAsync() =>
        await db.Doors
            .OrderBy(p => p.Label)
            .Select(p => p.ToDto())
            .ToArrayAsync()
            .ConfigureAwait(false);

    public async Task<DoorConfiguration?> GetAsync(int id)
    {
        var entity = await db.Doors.FindAsync(id).ConfigureAwait(false);

        return entity?.ToDto();
    }

    public async Task<string[]> GetAvailableSerialPortsAsync(int? excludeDoorId = null)
    {
        var usedPorts = (await db.Doors
                .Where(p => excludeDoorId == null || p.Id != excludeDoorId)
                .Where(p => p.Protocol == nameof(ProtocolType.Osdp))
                .Select(p => p.OsdpSerialPort)
                .ToListAsync()
                .ConfigureAwait(false))
            .Where(port => !string.IsNullOrWhiteSpace(port))
            .Select(port => port!.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return
        [
            .. DiscoverSerialPorts()
                .Where(port => !usedPorts.Contains(port)),
        ];
    }

    public async Task<(DoorConfiguration? Result, string? Error)> CreateAsync(DoorConfiguration dto)
    {
        dto = SanitizeStrings(dto);

        var error = await ValidateAsync(dto, null);

        if (error is not null)
            return (null, error);

        var entity = DoorConfigEntity.FromDto(dto with { Id = 0 });
        db.Doors.Add(entity);
        await db.SaveChangesAsync().ConfigureAwait(false);

        return (entity.ToDto(), null);
    }

    public async Task<(DoorConfiguration? Result, string? Error)> UpdateAsync(int id, DoorConfiguration dto)
    {
        dto = SanitizeStrings(dto);

        var entity = await db.Doors.FindAsync(id).ConfigureAwait(false);

        if (entity is null)
            return (null, null);

        var error = await ValidateAsync(dto, id).ConfigureAwait(false);

        if (error is not null)
            return (null, error);

        // Shares its body with DoorConfigEntity.FromDto, so a field can't be wired into
        // create and forgotten here — the failure mode that omission produces is invisible
        // (create works, update silently no-ops).
        entity.ApplyDto(dto);

        await db.SaveChangesAsync().ConfigureAwait(false);

        return (entity.ToDto(), null);
    }

    public async Task<bool> DeleteAsync(int id)
    {
        var entity = await db.Doors.FindAsync(id).ConfigureAwait(false);

        if (entity is null)
            return false;

        db.Doors.Remove(entity);
        await db.SaveChangesAsync().ConfigureAwait(false);

        return true;
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    /// <summary>
    /// Strips control characters (including CR/LF) from the free-text fields that get
    /// interpolated into structured log templates downstream, so a malicious value can't
    /// forge fake log entries (CWE-117 / CodeQL cs/log-forging).
    /// </summary>
    private static DoorConfiguration SanitizeStrings(DoorConfiguration dto) => dto with
    {
        Label = Sanitize(dto.Label)!,
        OsdpSerialPort = Sanitize(dto.OsdpSerialPort),
        OsdpTcpHost = Sanitize(dto.OsdpTcpHost),
        ModbusSerialPort = Sanitize(dto.ModbusSerialPort),
        ModbusTcpHost = Sanitize(dto.ModbusTcpHost),
        OsdpIdVendorCode = Sanitize(dto.OsdpIdVendorCode),
    };

    private static string? Sanitize(string? value) =>
        value?.Replace("\r", "").Replace("\n", "");

    private async Task<string?> ValidateAsync(DoorConfiguration dto, int? excludeId)
    {
        if (string.IsNullOrWhiteSpace(dto.Label))
            return "Door label cannot be empty.";

        if (dto.Label.Length > 100)
            return "Door label cannot exceed 100 characters.";

        if (!_capabilities.GpioAvailable)
        {
            if (dto.Protocol == ProtocolType.Wiegand)
                return $"Wiegand doors cannot be used on this host. {HostCapabilities.GpioUnavailableMessage}";

            if (dto.DpsPin is not null || dto.RexPin is not null)
                return $"GPIO DPS/REX pins cannot be used on this host. {HostCapabilities.GpioUnavailableMessage}";
        }

        if (dto.Protocol == ProtocolType.Wiegand)
        {
            if (dto.D0Pin is null || dto.D1Pin is null)
                return "Wiegand protocol requires both D0Pin and D1Pin.";

            if (dto.D0Pin == dto.D1Pin)
                return "D0Pin and D1Pin must be different pins.";

            if (dto.D0Pin < 0 || dto.D0Pin > 27 || dto.D1Pin < 0 || dto.D1Pin > 27)
                return "GPIO pins must be in the valid BCM range (0 to 27).";
        }
        else if (dto.Protocol == ProtocolType.Osdp)
        {
            if (dto.OsdpAddress is null or > 126)
                return "OSDP address is required and must be between 0 and 126.";

            var transportError = await ValidateOsdpTransportAsync(dto, excludeId).ConfigureAwait(false);

            if (transportError is not null)
                return transportError;

            if (dto.OsdpBaudRate is not null && !OsdpBaudRates.IsSupported(dto.OsdpBaudRate.Value))
            {
                return $"OSDP baud rate {dto.OsdpBaudRate} is not supported. " +
                       $"Valid rates: {string.Join(", ", OsdpBaudRates.Supported)}.";
            }

            var advancedError = ValidateAdvancedOsdp(dto);

            if (advancedError is not null)
                return advancedError;
        }
        else
            return $"Invalid protocol: {dto.Protocol}.";

        // Display and keypad settings are validated regardless of protocol (HasDisplay is simply
        // ignored on Wiegand), so a door flipped between protocols keeps a saveable config.
        if (dto.DisplayRows is < 1 or > ReaderDisplayDefaults.MaxRows)
            return $"Display rows must be between 1 and {ReaderDisplayDefaults.MaxRows}.";

        if (dto.DisplayColumns is < ReaderDisplayDefaults.MinColumns or > ReaderDisplayDefaults.MaxColumns)
            return $"Display columns must be between {ReaderDisplayDefaults.MinColumns} and {ReaderDisplayDefaults.MaxColumns}.";

        if (dto.WiegandKeypadMode is not null && !Enum.IsDefined(dto.WiegandKeypadMode.Value))
            return $"Invalid Wiegand keypad mode: {dto.WiegandKeypadMode}.";

        if (dto.DpsPin is < 0 or > 27)
            return "DPS GPIO pin must be in the valid BCM range (0 to 27).";

        if (dto.RexPin is < 0 or > 27)
            return "REX GPIO pin must be in the valid BCM range (0 to 27).";

        if (dto is { DpsPin: not null, DpsModbusChannel: not null })
            return "A door cannot have both a GPIO DPS pin and a Modbus DPS channel configured.";

        if (dto is { RexPin: not null, RexModbusChannel: not null })
            return "A door cannot have both a GPIO REX pin and a Modbus REX channel configured.";

        if (dto.DpsModbusChannel is < 0)
            return "DPS Modbus channel cannot be negative.";

        if (dto.RexModbusChannel is < 0)
            return "REX Modbus channel cannot be negative.";

        if (dto is { DpsModbusChannel: not null, RexModbusChannel: not null } && dto.DpsModbusChannel == dto.RexModbusChannel)
            return "DPS Modbus channel and REX Modbus channel must be different on the same door.";

        var hasModbusChannels = dto.DpsModbusChannel.HasValue || dto.RexModbusChannel.HasValue;
        if (hasModbusChannels)
        {
            if (dto.ModbusUnitId is null or < 1 or > 247)
                return "Modbus channels require a ModbusUnitId between 1 and 247.";

            if (dto.ModbusTcpHost is not null)
            {
                if (string.IsNullOrWhiteSpace(dto.ModbusTcpHost))
                    return "Modbus TCP host cannot be empty.";

                if (Uri.CheckHostName(dto.ModbusTcpHost.Trim()) == UriHostNameType.Unknown)
                    return $"Invalid Modbus TCP host: '{dto.ModbusTcpHost}'.";

                if (dto.ModbusTcpPort is < 1 or > 65535)
                    return "Modbus TCP port must be between 1 and 65,535.";
            }
            else if (string.IsNullOrWhiteSpace(dto.ModbusSerialPort))
                return "Modbus RTU channels require a ModbusSerialPort.";
        }

        var selfPins = new[] { dto.D0Pin, dto.D1Pin, dto.DpsPin, dto.RexPin }.OfType<int>().ToList();

        if (selfPins.Count != selfPins.Distinct().Count())
            return "Duplicate GPIO pins specified for this door.";

        var others = await db.Doors
            .Where(p => excludeId == null || p.Id != excludeId)
            .ToListAsync()
            .ConfigureAwait(false);

        var usedPins = others
            .SelectMany(p => new[] { p.D0Pin, p.D1Pin, p.DpsPin, p.RexPin })
            .OfType<int>()
            .ToHashSet();

        foreach (var pin in selfPins)
        {
            if (usedPins.Contains(pin))
                return $"GPIO pin {pin} is already assigned to another door.";
        }

        // Validate Modbus RTU channel uniqueness per (serialPort, unitId) board
        if (dto.ModbusTcpHost is null && dto.ModbusSerialPort is not null && dto.ModbusUnitId.HasValue)
        {
            var boardPeers = others
                .Where(p =>
                    p.ModbusTcpHost == null &&
                    p.ModbusSerialPort == dto.ModbusSerialPort &&
                    p.ModbusUnitId == dto.ModbusUnitId)
                .ToList();

            var usedChannels = boardPeers
                .SelectMany(p => new[] { p.DpsModbusChannel, p.RexModbusChannel })
                .OfType<int>()
                .ToHashSet();

            foreach (var ch in new[] { dto.DpsModbusChannel, dto.RexModbusChannel }.OfType<int>())
            {
                if (usedChannels.Contains(ch))
                    return $"Modbus channel {ch} on {dto.ModbusSerialPort} unit {dto.ModbusUnitId} is already assigned to another door.";
            }
        }

        // Validate Modbus TCP channel uniqueness per (host, port, unitId) device
        if (dto.ModbusTcpHost is not null && dto.ModbusUnitId.HasValue)
        {
            int tcpPort = dto.ModbusTcpPort ?? 502;
            var boardPeers = others
                .Where(p =>
                    string.Equals(p.ModbusTcpHost, dto.ModbusTcpHost, StringComparison.OrdinalIgnoreCase) &&
                    (p.ModbusTcpPort ?? 502) == tcpPort &&
                    p.ModbusUnitId == dto.ModbusUnitId)
                .ToList();

            var usedChannels = boardPeers
                .SelectMany(p => new[] { p.DpsModbusChannel, p.RexModbusChannel })
                .OfType<int>()
                .ToHashSet();

            foreach (var ch in new[] { dto.DpsModbusChannel, dto.RexModbusChannel }.OfType<int>())
            {
                if (usedChannels.Contains(ch))
                    return $"Modbus channel {ch} on {dto.ModbusTcpHost}:{tcpPort} unit {dto.ModbusUnitId} is already assigned to another door.";
            }
        }

        return null;
    }

    /// <summary>
    /// Validates the link settings for an OSDP door: a serial port for RS-485, or a TCP port (and,
    /// when DoorSim dials out, a host) for OSDP over IP. Two doors cannot listen on the same TCP port.
    /// </summary>
    private async Task<string?> ValidateOsdpTransportAsync(DoorConfiguration dto, int? excludeId)
    {
        if (!Enum.IsDefined(dto.OsdpTransport))
            return $"Invalid OSDP transport: {dto.OsdpTransport}.";

        if (dto.OsdpTransport == OsdpTransport.Serial)
        {
            return string.IsNullOrWhiteSpace(dto.OsdpSerialPort)
                ? "OSDP protocol requires an OSDP serial port."
                : null;
        }

        if (dto.OsdpTcpPort is null or < 1 or > 65535)
            return "OSDP over IP requires a TCP port between 1 and 65,535.";

        if (dto.OsdpTransport == OsdpTransport.TcpConnect)
        {
            if (string.IsNullOrWhiteSpace(dto.OsdpTcpHost))
                return "OSDP over IP (connect mode) requires the panel's host name or IP address.";

            if (Uri.CheckHostName(dto.OsdpTcpHost.Trim()) == UriHostNameType.Unknown)
                return $"Invalid OSDP TCP host: '{dto.OsdpTcpHost}'.";

            return null;
        }

        var listenPeers = await db.Doors
            .Where(p => excludeId == null || p.Id != excludeId)
            .Where(p => p.Protocol == nameof(ProtocolType.Osdp)
                        && p.OsdpTransport == nameof(OsdpTransport.TcpListen)
                        && p.OsdpTcpPort == dto.OsdpTcpPort)
            .AnyAsync()
            .ConfigureAwait(false);

        return listenPeers
            ? $"TCP port {dto.OsdpTcpPort} is already used by another OSDP door."
            : null;
    }

    /// <summary>
    /// Validates the advanced OSDP settings. Only called for OSDP doors, so a door flipped to
    /// Wiegand with stale advanced values still saves.
    /// </summary>
    /// <remarks>
    /// Compliance levels are checked against the same <see cref="OsdpAdvancedDefaults" />
    /// tables the edit dialog renders, so the dialog structurally cannot offer a value this
    /// method rejects.
    /// </remarks>
    private static string? ValidateAdvancedOsdp(DoorConfiguration dto)
    {
        if (!OsdpAdvancedDefaults.IsLegalLevel(OsdpAdvancedDefaults.CardDataFormatLevels, dto.OsdpCapCardDataFormatCompliance))
            return LevelError("Card data format", OsdpAdvancedDefaults.CardDataFormatLevels);

        if (!OsdpAdvancedDefaults.IsLegalLevel(OsdpAdvancedDefaults.LedControlLevels, dto.OsdpCapLedControlCompliance))
            return LevelError("Reader LED control", OsdpAdvancedDefaults.LedControlLevels);

        if (!OsdpAdvancedDefaults.IsLegalLevel(OsdpAdvancedDefaults.CheckCharacterLevels, dto.OsdpCapCheckCharacterCompliance))
            return LevelError("Check character support", OsdpAdvancedDefaults.CheckCharacterLevels);

        if (!OsdpAdvancedDefaults.IsLegalLevel(OsdpAdvancedDefaults.ContactStatusLevels, dto.OsdpCapContactStatusCompliance))
            return LevelError("Contact status monitoring", OsdpAdvancedDefaults.ContactStatusLevels);

        if (!OsdpAdvancedDefaults.IsLegalLevel(OsdpAdvancedDefaults.OutputControlLevels, dto.OsdpCapOutputControlCompliance))
            return LevelError("Output control", OsdpAdvancedDefaults.OutputControlLevels);

        if (!OsdpAdvancedDefaults.IsLegalLevel(OsdpAdvancedDefaults.AudibleOutputLevels, dto.OsdpCapAudibleOutputCompliance))
            return LevelError("Reader audible output", OsdpAdvancedDefaults.AudibleOutputLevels);

        if (!OsdpAdvancedDefaults.IsLegalLevel(OsdpAdvancedDefaults.TextOutputLevels, dto.OsdpCapTextOutputCompliance))
            return LevelError("Reader text output", OsdpAdvancedDefaults.TextOutputLevels);

        if (!OsdpAdvancedDefaults.IsLegalLevel(OsdpAdvancedDefaults.OsdpVersionLevels, dto.OsdpCapOsdpVersion))
            return LevelError("OSDP version", OsdpAdvancedDefaults.OsdpVersionLevels);

        // A declared count of zero is never meaningful for these three.
        if (dto.OsdpCapContactStatusInputs is 0)
            return "Declared input count must be at least 1.";

        if (dto.OsdpCapOutputControlCount is 0)
            return "Declared output count must be at least 1.";

        if (dto.OsdpCapLedsPerReader is 0)
            return "Declared LEDs per reader must be at least 1.";

        // Reject an orphaned count rather than silently dropping it — a value that looks
        // saved but never reaches the wire is expensive to diagnose on a live bus.
        if (dto is { OsdpCapContactStatusInputs: not null, OsdpCapContactStatusCompliance: null })
            return "Declared input count requires a contact status monitoring compliance level.";

        if (dto is { OsdpCapOutputControlCount: not null, OsdpCapOutputControlCompliance: null })
            return "Declared output count requires an output control compliance level.";

        if (dto is { OsdpCapTextOutputDisplays: not null, OsdpCapTextOutputCompliance: null })
            return "Declared display count requires a reader text output compliance level.";

        // The default-key bit is meaningless without the AES-128 support bit.
        if (dto is { OsdpCapDeclareDefaultAesKey: true, OsdpCapDeclareAes128: false })
            return "Declaring the default AES-128 key requires declaring AES-128 support.";

        if (dto.OsdpCapReceiveBufferSize is not null && !IsLegalMessageSize(dto.OsdpCapReceiveBufferSize.Value))
            return MessageSizeError("Receive buffer size");

        if (dto.OsdpCapLargestCombinedMessageSize is not null && !IsLegalMessageSize(dto.OsdpCapLargestCombinedMessageSize.Value))
            return MessageSizeError("Largest combined message size");

        if (!OsdpAdvancedDefaults.TryParseVendorCode(dto.OsdpIdVendorCode, out var _))
        {
            return $"Invalid OSDP vendor code '{dto.OsdpIdVendorCode}'. " +
                   $"Expected three hex bytes, for example {OsdpAdvancedDefaults.VendorCodeText}.";
        }

        if (dto.OsdpConnectionTimeoutSeconds is < OsdpAdvancedDefaults.MinConnectionTimeoutSeconds or > OsdpAdvancedDefaults.MaxConnectionTimeoutSeconds)
        {
            return $"OSDP connection timeout must be between {OsdpAdvancedDefaults.MinConnectionTimeoutSeconds} " +
                   $"and {OsdpAdvancedDefaults.MaxConnectionTimeoutSeconds} seconds.";
        }

        if (dto.OsdpReplyTimeoutMilliseconds is < OsdpAdvancedDefaults.MinReplyTimeoutMilliseconds or > OsdpAdvancedDefaults.MaxReplyTimeoutMilliseconds)
        {
            return $"OSDP reply timeout must be between {OsdpAdvancedDefaults.MinReplyTimeoutMilliseconds} " +
                   $"and {OsdpAdvancedDefaults.MaxReplyTimeoutMilliseconds} ms.";
        }

        // A reply timeout at or above the connection timeout guarantees Device.IsConnected
        // flickers false, which is the documented root cause of the "readers keep showing
        // disconnected" bug. Compare the resolved values so setting only one still trips.
        if (OsdpAdvancedDefaults.ResolveReplyTimeout(dto.OsdpReplyTimeoutMilliseconds)
            >= OsdpAdvancedDefaults.ResolveConnectionTimeout(dto.OsdpConnectionTimeoutSeconds))
            return "OSDP reply timeout must be shorter than the connection timeout.";

        return null;

        static bool IsLegalMessageSize(int size) =>
            size is >= OsdpAdvancedDefaults.MinMessageSize and <= OsdpAdvancedDefaults.MaxMessageSize;

        static string MessageSizeError(string name) =>
            $"{name} must be between {OsdpAdvancedDefaults.MinMessageSize} " +
            $"and {OsdpAdvancedDefaults.MaxMessageSize}.";

        static string LevelError(string name, OsdpCapabilityLevel[] levels) =>
            $"{name} compliance level must be one of: {string.Join(", ", levels.Select(l => l.Value))}.";
    }

    private static string[] DiscoverSerialPorts()
    {
        var ports = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && Directory.Exists("/dev"))
        {
            try
            {
                foreach (var path in Directory.EnumerateFiles("/dev", "tty*"))
                {
                    var fileName = Path.GetFileName(path);
                    if (fileName.StartsWith("ttyRS485", StringComparison.OrdinalIgnoreCase)
                        || fileName.StartsWith("ttyACM", StringComparison.OrdinalIgnoreCase)
                        || fileName.StartsWith("ttyAMA", StringComparison.OrdinalIgnoreCase)
                        || fileName.StartsWith("ttyUSB", StringComparison.OrdinalIgnoreCase)
                        || fileName.StartsWith("ttyS", StringComparison.OrdinalIgnoreCase))
                        ports.Add(path);
                }
            }
            catch
            {
                /* best-effort */
            }
        }

        try
        {
            foreach (var name in SerialPort.GetPortNames())
            {
                if (!string.IsNullOrWhiteSpace(name))
                    ports.Add(name);
            }
        }
        catch
        {
            /* best-effort */
        }

        return [.. ports.OrderBy(p => p, StringComparer.OrdinalIgnoreCase)];
    }
}
