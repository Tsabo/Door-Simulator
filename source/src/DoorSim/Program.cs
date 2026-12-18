using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using DoorSim.Endpoints;
using DoorSim.Hosting;
using DoorSim.OpenApi;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.OpenApi;
using ModelContextProtocol.Protocol;
using Scalar.AspNetCore;
using Serilog;

// Under the Service Control Manager there is no console, and the real logger is not built until
// builder.Build(), so a failure (or hang) earlier than that leaves no trace beyond event 7009.
// Write a bootstrap log to %ProgramData%\DoorSim\logs\startup-*.log so those cases are diagnosable.
if (WindowsServiceHelpers.IsWindowsService())
{
    try
    {
        var bootstrapPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData,
                Environment.SpecialFolderOption.Create),
            "DoorSim", "logs", "startup-.log");

        Log.Logger = new LoggerConfiguration()
            .WriteTo.File(bootstrapPath, rollingInterval: RollingInterval.Day, retainedFileCountLimit: 3,
                shared: true, flushToDiskInterval: TimeSpan.FromSeconds(1))
            .CreateLogger();
    }
    catch
    {
        // Diagnostics must never be the reason the service fails to start.
    }
}

Log.Information("DoorSim starting (pid {Pid}, base {Base}, cwd {Cwd})",
    Environment.ProcessId, AppContext.BaseDirectory, Directory.GetCurrentDirectory());

AppDomain.CurrentDomain.UnhandledException += (_, args) =>
{
    var ex = args.ExceptionObject as Exception;
    Log.Fatal(ex, "Unhandled exception in AppDomain (IsTerminating={IsTerminating}): {Message}",
        args.IsTerminating, ex?.Message);
};

TaskScheduler.UnobservedTaskException += (_, args) =>
{
    Log.Warning(args.Exception, "Unobserved task exception: {Message}", args.Exception.Message);
    args.SetObserved();
};

// A packaged build may be launched from any directory (e.g. ~/Downloads/doorsim/DoorSim), and the
// default content root is the working directory. Anchor it to the install folder so appsettings.json
// and wwwroot are found, unless the working directory is itself a project folder (dotnet run).
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "appsettings.json"))
        ? null
        : AppContext.BaseDirectory,
});

// Lets the same binary run as a Windows service (scripts/windows/install-service.ps1). It only
// takes effect when the Service Control Manager launched the process; from a console, or on
// Linux/macOS, this is a no-op. When active it anchors the content root to the install folder
// (services start in System32) and routes lifetime/stop signals through the SCM.
builder.Host.UseWindowsService(options => options.ServiceName = "DoorSim");

// Package installs (.deb) keep host-specific settings in /etc/doorsim/appsettings.json so upgrades
// never overwrite them. Slotted in right after the bundled appsettings*.json files, so environment
// variables and the command line still override it.
const string etcConfigDirectory = "/etc/doorsim";

if (OperatingSystem.IsLinux() && Directory.Exists(etcConfigDirectory))
{
    var sources = builder.Configuration.Sources;
    var insertAt = 0;

    for (var i = 0; i < sources.Count; i++)
    {
        if (sources[i] is JsonConfigurationSource)
            insertAt = i + 1;
    }

    sources.Insert(insertAt, new JsonConfigurationSource
    {
        Path = "appsettings.json",
        FileProvider = new PhysicalFileProvider(etcConfigDirectory),
        Optional = true,
        ReloadOnChange = false,
    });
}

// Database and log files live under one platform-appropriate root (see DataPaths).
var dataDirectory = DataPaths.EnsureRoot(builder.Configuration);
Log.Information("Builder created; data directory {DataDirectory}, content root {ContentRoot}",
    dataDirectory, builder.Environment.ContentRootPath);

// LogEventBus is constructed here, before UseSerilog, because Serilog sinks are built inside
// the UseSerilog configuration lambda — which runs before builder.Build(), i.e. before the DI
// container exists. The same instance is registered into DI below so LogsEndpoints can inject it.
var logBus = new LogEventBus();
var logDirectory = builder.Configuration["Logs:Directory"]
                   ?? Path.Combine(dataDirectory, "logs");

// Publish the resolved directory back into configuration so LogsEndpoints' /download reads the
// same place the file sink writes to, even when it came from the DataPaths default.
builder.Configuration.AddInMemoryCollection([new KeyValuePair<string, string?>("Logs:Directory", logDirectory)]);

builder.Host.UseSerilog((ctx, lc) =>
{
    lc.ReadFrom.Configuration(ctx.Configuration)
        // OSDP.Net logs TimeoutException as "Unexpected exception in polling loop" at Error level
        // whenever the serial port read times out between panel polls. This is normal inter-poll
        // silence, not a real error. Filter it out so genuine OSDP errors remain visible.
        .Filter.ByExcluding(e =>
            e.Exception is TimeoutException &&
            e.Properties.TryGetValue("SourceContext", out var sc) &&
            sc.ToString().Contains("OSDP.Net"))
        .WriteTo.Console(outputTemplate: "{Timestamp:HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
        .WriteTo.Sink(new LogBroadcastSink(logBus))
        .WriteTo.File(
            Path.Combine(logDirectory, "doorsim-.log"),
            rollingInterval: RollingInterval.Day,
            fileSizeLimitBytes: 10 * 1024 * 1024,
            rollOnFileSizeLimit: true,
            retainedFileCountLimit: 7,
            outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}");

    var seqUrl = ctx.Configuration["Seq:ServerUrl"];
    if (!string.IsNullOrWhiteSpace(seqUrl))
        lc.WriteTo.Seq(seqUrl);
});

// -------------------------------------------------------------------------
// Services
// -------------------------------------------------------------------------

// Hardware — singleton to hold GPIO pins for app lifetime.
// Registered as GpioController? (nullable) so DI injects null when GPIO is unavailable.
#pragma warning disable CS8634 // nullable type arg doesn't match 'class' constraint — intentional for optional hardware
builder.Services.AddSingleton<GpioController?>(sp =>
#pragma warning restore CS8634
{
    var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("GPIO");
    if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
    {
        log.LogWarning("Not running on Linux — GPIO disabled (dev mode)");

        return null;
    }

    try
    {
        var gpio = new GpioController();
        log.LogInformation("GPIO controller initialized");

        return gpio;
    }
    catch (Exception ex)
    {
        log.LogWarning(ex, "Failed to open GPIO controller — simulation-only mode");

        return null;
    }
});

// Derived from the GPIO probe above so Wiegand / GPIO-contact features can be rejected up front
// on hosts without GPIO rather than silently doing nothing.
builder.Services.AddSingleton(sp => new HostCapabilities(
    sp.GetService<GpioController?>() is not null));

builder.Services.AddSingleton<ModbusRelayService>();
builder.Services.AddSingleton<ModbusTcpRelayService>();
builder.Services.AddSingleton<SimulationSettingsService>();
builder.Services.AddSingleton<DynamicSimulatorBank>();
builder.Services.AddSingleton<IReaderBank>(sp => sp.GetRequiredService<DynamicSimulatorBank>());
builder.Services.AddSingleton<SimulationMetricsService>();
builder.Services.AddSingleton<SimulationOrchestrator>();

// Registers the same LogEventBus instance the Serilog sink (constructed above, pre-DI) writes
// into, so LogsEndpoints.MapLogsEndpoints can inject it.
builder.Services.AddSingleton(logBus);

// Data
builder.Services.AddDbContext<DoorSimDbContext>(opt =>
    opt.UseSqlite(builder.Configuration.GetConnectionString("DoorSim")
                  ?? $"Data Source={Path.Combine(dataDirectory, "cards.db")}"));

builder.Services.AddScoped<CardLibraryService>();
builder.Services.AddScoped<CardFormatService>();
builder.Services.AddScoped<DoorConfigService>();

builder.Services.AddProblemDetails();

// MCP server — tools live in DoorSim.Mcp and call the same DI-registered services
// (SimulationOrchestrator, CardLibraryService, etc.) that the /api/* endpoints above use, so an
// LLM client can drive the exact same simulator through a single in-process host. Shares the
// enum-as-string convention ConfigureHttpJsonOptions sets for the REST API below, since the MCP
// SDK's tool schema/serialization pipeline is configured separately and doesn't inherit it.
var mcpJsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
};

mcpJsonOptions.Converters.Add(new JsonStringEnumConverter());

builder.Services.AddMcpServer(options =>
    {
        options.ServerInfo = new Implementation { Name = "doorsim", Version = AppVersion.Display };
    })
    .WithHttpTransport()
    .WithToolsFromAssembly(serializerOptions: mcpJsonOptions);

// Enums serialize as their string name (e.g. "Wiegand26") rather than the default integer —
// self-explanatory on the wire and in the generated OpenAPI schema. Keep in sync with the
// Blazor client, which uses the matching DoorSimJson.Options for the same reason.
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// API documentation — always available, not gated to Development.
builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer((document, context, ct) =>
    {
        document.Info = new OpenApiInfo
        {
            Title = "DoorSim API",
            Version = "v1",
            Description = "Access-control reader/door simulator API — "
                          + "card library, door configuration, and simulation control.",
        };

        return Task.CompletedTask;
    });

    options.AddSchemaTransformer<EnumDescriptionSchemaTransformer>();
});

// Honor forwarded headers from reverse proxies / Cloudflare Tunnel (X-Forwarded-Proto, X-Forwarded-Host)
// so generated URLs in OpenAPI / Scalar schema use HTTPS when hosted behind an SSL-terminating tunnel.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor
                               | ForwardedHeaders.XForwardedProto
                               | ForwardedHeaders.XForwardedHost;

    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

// -------------------------------------------------------------------------
// Build
// -------------------------------------------------------------------------

Log.Information("Building host");
var app = builder.Build();
Log.Information("Host built; initializing database");

// Initialize database schema
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<DoorSimDbContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>()
        .CreateLogger(nameof(DatabaseInitializer));

    await DatabaseInitializer.InitializeAsync(db, logger);
}

Log.Information("Database initialized; loading settings and doors");

// Load global simulation settings, then door configurations
await app.Services.GetRequiredService<SimulationSettingsService>().LoadAsync();
await app.Services.GetRequiredService<DynamicSimulatorBank>().LoadFromDbAsync();
await app.Services.GetRequiredService<SimulationMetricsService>().LoadAsync();
Log.Information("Settings and doors loaded");

// -------------------------------------------------------------------------
// Middleware
// -------------------------------------------------------------------------

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
    app.UseWebAssemblyDebugging();
}
else
    app.UseExceptionHandler();

app.UseForwardedHeaders();
app.UseBlazorFrameworkFiles();
app.UseStaticFiles();
app.UseRouting();

// -------------------------------------------------------------------------
// Endpoints
// -------------------------------------------------------------------------

app.MapCardsEndpoints();
app.MapCardFormatsEndpoints();
app.MapDoorsEndpoints();
app.MapSimulationEndpoints();
app.MapSettingsEndpoints();
app.MapMetricsEndpoints();
app.MapLogsEndpoints();
app.MapSystemEndpoints();

// MCP server — same DI services as the endpoints above, exposed as tools for LLM clients.
app.MapMcp("/mcp");

// API documentation — always available, not gated to Development.
// ScalarOptions.ProxyUrl defaults to null (no proxy), which is what we want for
// this local-network tool — "Try it" hits the API directly.
app.MapOpenApi(); // serves /openapi/v1.json
app.MapScalarApiReference(options => options.WithTitle("DoorSim API")); // UI at /scalar/v1

app.MapFallbackToFile("index.html");

Log.Information("Startup complete; calling app.Run()");
app.Run();
