namespace BusDepartureBoard.ApiService.Endpoints;

/// <summary>Read-only API over the current snapshot. Times are UTC ISO 8601; the client formats them.</summary>
public static class ApiEndpoints
{
    public static IEndpointRouteBuilder MapBusEtaApi(this IEndpointRouteBuilder app)
    {
        var v1 = app.MapGroup("/v1");
        StopEndpoints.Map(v1);
        VehicleEndpoints.Map(v1);
        HealthEndpoints.Map(app);

        if (app.ServiceProvider.GetRequiredService<IHostEnvironment>().IsDevelopment())
        {
            DevEndpoints.Map(v1);
        }

        return app;
    }
}
