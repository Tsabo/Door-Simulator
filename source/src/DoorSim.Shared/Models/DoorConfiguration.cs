namespace DoorSim.Shared.Models;

/// <summary>
/// Represents a configured door/reader in the simulation bank.
/// D0Pin/D1Pin are used for Wiegand; OsdpAddress is used for OSDP.
/// OsdpBaudRate overrides the bus speed for this door; null means
/// <see cref="OsdpBaudRates.Default" />.
/// DpsPin/RexPin are GPIO-based contacts. DpsModbusChannel/RexModbusChannel route
/// through the Modbus relay board instead of GPIO.
/// RTU path: ModbusSerialPort + ModbusUnitId.
/// TCP path: ModbusTcpHost (+ optional ModbusTcpPort, default 502) + ModbusUnitId.
/// When ModbusTcpHost is set it takes precedence over ModbusSerialPort for relay control.
/// OsdpNakManufacturerCommand controls the reply to an incoming osdp_MFG command: false
/// (default) ACKs it, since some panels appear to abandon the session after a NAK to an
/// unsupported vendor command; true NAKs it as unsupported instead, matching a real PD with
/// no vendor extension implemented. Named for the non-default (Nak) case so that a column
/// SQLite adds to pre-existing rows — always defaulted to false — lands on the correct
/// default (Ack) automatically, with no backfill needed.
/// </summary>
/// <remarks>
/// The <c>OsdpCap*</c>, <c>OsdpId*</c>, <c>OsdpComsetHandling</c>, <c>Osdp*Timeout*</c> and
/// <c>OsdpDefaultLedColor</c> members are the advanced OSDP settings, and they all share one
/// rule: <b>null means the simulator's stock behaviour.</b> For the capabilities the simulator
/// already advertises — CardDataFormat, ReaderLEDControl, CheckCharacterSupport and
/// CommunicationSecurity — stock means "advertised at the value in
/// <see cref="OsdpAdvancedDefaults" />". For every other capability, stock means "absent from
/// the osdp_CAP reply entirely". A non-null value always means "declare exactly this".
/// <para>
/// The <c>OsdpCap*</c> and <c>OsdpId*</c> settings change only what the PD <i>declares</i> to
/// the panel; they do not change what the simulator actually does. Declaring a capability the
/// simulator does not implement is a deliberate negative-test tool.
/// <c>OsdpComsetHandling</c> and <c>OsdpDefaultLedColor</c> are the exceptions — they change
/// actual simulator behaviour (the osdp_COMSET reply, and the reader's idle LED color before
/// any osdp_LED command arrives, respectively), not just what's declared.
/// </para>
/// <para>
/// Like <c>OsdpNakManufacturerCommand</c>, the two bool flags are named for their non-default
/// case so a column added to pre-existing rows lands on stock behaviour with no backfill.
/// </para>
/// </remarks>
public record DoorConfiguration(
    int Id,
    string Label,
    ProtocolType Protocol,
    int? D0Pin,
    int? D1Pin,
    byte? OsdpAddress,
    string? OsdpSerialPort,
    int? OsdpBaudRate,
    int? DpsPin,
    int? RexPin,
    string? ModbusSerialPort,
    byte? ModbusUnitId,
    int? DpsModbusChannel,
    int? RexModbusChannel,
    string? ModbusTcpHost,
    int? ModbusTcpPort,
    bool DpsNormallyOpen = false,
    bool RexNormallyOpen = false,
    bool OsdpNakManufacturerCommand = false,

    // --- Advanced OSDP: advertised capabilities (osdp_CAP) ---
    byte? OsdpCapContactStatusCompliance = null,
    byte? OsdpCapContactStatusInputs = null,
    byte? OsdpCapOutputControlCompliance = null,
    byte? OsdpCapOutputControlCount = null,
    byte? OsdpCapAudibleOutputCompliance = null,
    byte? OsdpCapTextOutputCompliance = null,
    byte? OsdpCapTextOutputDisplays = null,
    byte? OsdpCapCardDataFormatCompliance = null,
    byte? OsdpCapLedControlCompliance = null,
    byte? OsdpCapLedsPerReader = null,
    byte? OsdpCapCheckCharacterCompliance = null,
    bool OsdpCapDeclareAes128 = false,
    bool OsdpCapDeclareDefaultAesKey = false,
    int? OsdpCapReceiveBufferSize = null,
    int? OsdpCapLargestCombinedMessageSize = null,
    byte? OsdpCapOsdpVersion = null,
    byte? OsdpCapDownstreamReaders = null,

    // --- Advanced OSDP: device identity (osdp_ID) ---
    string? OsdpIdVendorCode = null,
    byte? OsdpIdModelNumber = null,
    byte? OsdpIdHardwareVersion = null,
    int? OsdpIdSerialNumber = null,
    byte? OsdpIdFirmwareMajor = null,
    byte? OsdpIdFirmwareMinor = null,
    byte? OsdpIdFirmwareBuild = null,

    // --- Advanced OSDP: protocol behaviour and timing ---
    OsdpComsetBehavior OsdpComsetHandling = OsdpComsetBehavior.Ignore,
    int? OsdpConnectionTimeoutSeconds = null,
    int? OsdpReplyTimeoutMilliseconds = null,

    // Idle LED color shown before the panel sends its first osdp_LED command (and after any
    // reset with no color set). Null means stock behaviour — Off, i.e. today's hardcoded
    // startup state. Useful for panels that never send osdp_LED at all (e.g. Verkada, Inner
    // Range Integriti), so the mock reader can still show a realistic idle color.
    OsdpLedColor? OsdpDefaultLedColor = null,

    // --- OSDP over IP ---
    // Serial (default) keeps OsdpSerialPort/OsdpBaudRate in play. TcpListen uses OsdpTcpPort as
    // the local listening port; TcpConnect dials OsdpTcpHost:OsdpTcpPort. The baud rate still
    // applies in both TCP modes — it only paces the simulated timing.
    OsdpTransport OsdpTransport = OsdpTransport.Serial,
    string? OsdpTcpHost = null,
    int? OsdpTcpPort = null,

    // --- Reader peripherals ---
    // HasDisplay is OSDP-only (Wiegand has no text channel): the mock reader renders an LCD
    // showing the panel's osdp_TEXT. DisplayRows/DisplayColumns size that LCD; null means
    // ReaderDisplayDefaults (2×16). HasKeypad works on both protocols. For Wiegand,
    // WiegandKeypadMode picks the key encoding (null means FourBit) and
    // WiegandKeypadFacilityCode is the FC used by the buffered Pin26 mode (null means 0).
    bool HasDisplay = false,
    byte? DisplayRows = null,
    byte? DisplayColumns = null,
    bool HasKeypad = false,
    WiegandKeypadMode? WiegandKeypadMode = null,
    byte? WiegandKeypadFacilityCode = null);
