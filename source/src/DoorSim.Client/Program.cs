using DoorSim.Client;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using MudBlazor.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddScoped(sp =>
    new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });

builder.Services.AddScoped<CardApiClient>();
builder.Services.AddScoped<SimulationApiClient>();
builder.Services.AddScoped<CardFormatApiClient>();
builder.Services.AddScoped<DoorApiClient>();
builder.Services.AddScoped<SettingsApiClient>();
builder.Services.AddScoped<MetricsApiClient>();
builder.Services.AddScoped<LogsApiClient>();
builder.Services.AddScoped<SystemApiClient>();
builder.Services.AddScoped<ReaderViewPreferences>();

builder.Services.AddMudServices();

await builder.Build().RunAsync();
