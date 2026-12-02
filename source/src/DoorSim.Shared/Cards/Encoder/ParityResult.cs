namespace DoorSim.Shared.Cards.Encoder;

/// <summary>One parity rule's outcome for a decoded frame.</summary>
/// <param name="BitIndex">Bit position of the parity bit itself, or -1 if the mask declares none.</param>
/// <param name="IsEven">True for even parity, false for odd.</param>
/// <param name="BitsSet">How many bits the rule saw set, including its own parity bit.</param>
/// <param name="Ok">Whether the rule holds.</param>
public readonly record struct ParityResult(int BitIndex, bool IsEven, int BitsSet, bool Ok);