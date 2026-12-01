using DoorSim.Data;
using DoorSim.Hosting;
using DoorSim.Services;
using DoorSim.Shared.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DoorSim.Tests;

public class OsdpOverIpTests
{
    private static DoorConfiguration MakeTcpDoor(
        OsdpTransport transport,
        string? host = null,
        int? port = 4900,
        string label = "IP Door") => new(
        0,
        label,
        ProtocolType.Osdp,
        null,
        null,
        0,
        null,
        null,
        null,
        null,
        null,
        null,
        null,
        null,
        null,
        null,
        OsdpTransport: transport,
        OsdpTcpHost: host,
        OsdpTcpPort: port);

    [Test]
    public async Task Create_TcpListen_RoundTripsTransportAndPort()
    {
        using var fixture = new TestDbFixture();
        var svc = new DoorConfigService(fixture.Db);

        var (result, error) = await svc.CreateAsync(MakeTcpDoor(OsdpTransport.TcpListen));

        await Assert.That(error).IsNull();
        await Assert.That(result!.OsdpTransport).IsEqualTo(OsdpTransport.TcpListen);
        await Assert.That(result.OsdpTcpPort).IsEqualTo(4900);
        await Assert.That(result.OsdpSerialPort).IsNull();
    }

    [Test]
    public async Task Create_TcpConnect_RoundTripsHost()
    {
        using var fixture = new TestDbFixture();
        var svc = new DoorConfigService(fixture.Db);

        var (result, error) = await svc.CreateAsync(MakeTcpDoor(OsdpTransport.TcpConnect, "192.168.1.50"));

        await Assert.That(error).IsNull();
        await Assert.That(result!.OsdpTransport).IsEqualTo(OsdpTransport.TcpConnect);
        await Assert.That(result.OsdpTcpHost).IsEqualTo("192.168.1.50");
    }

    [Test]
    public async Task Create_TcpMissingPort_ReturnsError()
    {
        using var fixture = new TestDbFixture();
        var svc = new DoorConfigService(fixture.Db);

        var (result, error) = await svc.CreateAsync(MakeTcpDoor(OsdpTransport.TcpListen, port: null));

        await Assert.That(result).IsNull();
        await Assert.That(error!).Contains("TCP port");
    }

    [Test]
    public async Task Create_TcpConnectMissingHost_ReturnsError()
    {
        using var fixture = new TestDbFixture();
        var svc = new DoorConfigService(fixture.Db);

        var (result, error) = await svc.CreateAsync(MakeTcpDoor(OsdpTransport.TcpConnect));

        await Assert.That(result).IsNull();
        await Assert.That(error!).Contains("host");
    }

    [Test]
    public async Task Create_TcpListen_DuplicatePort_ReturnsError()
    {
        using var fixture = new TestDbFixture();
        var svc = new DoorConfigService(fixture.Db);

        await svc.CreateAsync(MakeTcpDoor(OsdpTransport.TcpListen, label: "First"));
        var (result, error) = await svc.CreateAsync(MakeTcpDoor(OsdpTransport.TcpListen, label: "Second"));

        await Assert.That(result).IsNull();
        await Assert.That(error!).Contains("already used");
    }

    [Test]
    public async Task Update_TcpListen_KeepingOwnPort_Succeeds()
    {
        using var fixture = new TestDbFixture();
        var svc = new DoorConfigService(fixture.Db);

        var (created, _) = await svc.CreateAsync(MakeTcpDoor(OsdpTransport.TcpListen));
        var (updated, error) = await svc.UpdateAsync(created!.Id, created with { Label = "Renamed" });

        await Assert.That(error).IsNull();
        await Assert.That(updated!.Label).IsEqualTo("Renamed");
    }

    [Test]
    public async Task Create_SerialWithoutPort_StillRejected()
    {
        using var fixture = new TestDbFixture();
        var svc = new DoorConfigService(fixture.Db);

        var (result, error) = await svc.CreateAsync(MakeTcpDoor(OsdpTransport.Serial));

        await Assert.That(result).IsNull();
        await Assert.That(error!).Contains("serial port");
    }

    [Test]
    public async Task DataPaths_WindowsService_UsesServiceDirectory()
    {
        using var temp = new TempDirectory();
        var service = Path.Combine(temp.Path, "programdata");

        var root = DataPaths.EnsureRoot(null, null, false, Path.Combine(temp.Path, "user"), _ => true, service);

        await Assert.That(root).IsEqualTo(service);
        await Assert.That(Directory.Exists(service)).IsTrue();
    }

    [Test]
    public async Task DataPaths_ExplicitRoot_BeatsWindowsServiceDirectory()
    {
        using var temp = new TempDirectory();
        var explicitRoot = Path.Combine(temp.Path, "explicit");

        var root = DataPaths.EnsureRoot(explicitRoot, null, false, Path.Combine(temp.Path, "user"), _ => true,
            Path.Combine(temp.Path, "programdata"));

        await Assert.That(root).IsEqualTo(explicitRoot);
    }

    private sealed class TestDbFixture : IDisposable
    {
        private readonly SqliteConnection _connection;

        public TestDbFixture()
        {
            _connection = new SqliteConnection("Filename=:memory:");
            _connection.Open();
            Db = new DoorSimDbContext(
                new DbContextOptionsBuilder<DoorSimDbContext>()
                    .UseSqlite(_connection)
                    .Options);

            Db.Database.EnsureCreated();
        }

        public DoorSimDbContext Db { get; }

        public void Dispose()
        {
            Db.Dispose();
            _connection.Dispose();
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"doorsim-test-{Guid.NewGuid():N}");

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, true);
            }
            catch (IOException)
            {
                /* best-effort cleanup */
            }
        }
    }
}
