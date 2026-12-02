namespace DoorSim.Shared.Models;

/// <summary>Stock size and limits for the mock reader's character LCD.</summary>
public static class ReaderDisplayDefaults
{
    public const byte Rows = 2;
    public const byte Columns = 16;

    public const byte MaxRows = 4;
    public const byte MinColumns = 8;
    public const byte MaxColumns = 40;
}
