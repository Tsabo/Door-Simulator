using System.ComponentModel;

namespace DoorSim.Shared.Models;

/// <summary>
/// How an OSDP door's simulated reader (PD) reaches the panel (ACU).
/// </summary>
[Description("Physical link between the simulated OSDP reader and the panel.")]
public enum OsdpTransport
{
    [Description("RS-485 serial port. Default.")]
    Serial,

    [Description("OSDP over IP, PD listens: DoorSim opens a TCP port and the panel connects to it.")]
    TcpListen,

    [Description("OSDP over IP, PD connects out: DoorSim dials the panel's host and TCP port.")]
    TcpConnect,
}
