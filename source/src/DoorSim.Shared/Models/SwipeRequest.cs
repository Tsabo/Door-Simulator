namespace DoorSim.Shared.Models;

public record SwipeRequest(int ReaderId, int CardEntryId);

/// <summary>Ad-hoc card send — no library entry required.</summary>
public record RawCardRequest(
    int ReaderId,
    ulong CardNumber,
    ushort FacilityCode,
    WiegandFormat Format,
    int? CustomFormatId = null);

/// <summary>Raw bit-stream card send — transmits literal bits without format calculation.</summary>
public record RawBitsRequest(
    int ReaderId,
    string Bits);

/// <summary>Keypad entry — keys 0-9, '*' and '#', sent in order.</summary>
public record KeypadRequest(
    int ReaderId,
    string Keys);
