using BusDepartureBoard.Web;
using BusDepartureBoard.Web.Components;

var builder = WebApplication.CreateBuilder(args);

// Add service defaults & Aspire client integrations.
builder.AddServiceDefaults();

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddOutputCache();

builder.Services.AddHttpClient<DeparturesApiClient>(client => client.BaseAddress = new("http://apiservice"));

// Clock times are shown in the timetable's zone, never the server's: a container usually runs on UTC.
var zoneId = builder.Configuration["Board:TimeZone"]
    ?? throw new InvalidOperationException("Board:TimeZone is not set; it must name the timetable's time zone.");
builder.Services.AddSingleton(TimeZoneInfo.FindSystemTimeZoneById(zoneId));

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseAntiforgery();

app.UseOutputCache();

app.MapStaticAssets();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapDefaultEndpoints();

app.Run();
