using System.Net;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Publishing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BusDepartureBoard.ApiService.Tests;

/// <summary><see cref="PredictionOptions"/> as the host binds it from configuration.</summary>
public class PredictionConfigTests
{
    private static PredictionOptions Bind(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build()
            .GetSection(PredictionOptions.Section).Get<PredictionOptions>() ?? new PredictionOptions();

    [Fact]
    public void Inference_is_on_for_every_operator_unless_configured()
    {
        var options = new PredictionOptions();

        Assert.Null(options.InferNextTripOperators);
        Assert.True(options.InfersFor("FYOR"));
    }

    [Fact]
    public void A_configured_operator_list_replaces_the_default_rather_than_adding_to_it()
    {
        var options = Bind(new() { [$"{PredictionOptions.Section}:InferNextTripOperators:0"] = "FBRI" });

        Assert.Equal(["FBRI"], options.InferNextTripOperators!);
        Assert.True(options.InfersFor("FBRI"));
        Assert.False(options.InfersFor("FYOR"));
    }

    [Fact]
    public async Task A_board_horizon_under_a_minute_still_serves_departures()
    {
        using var api = new ApiFactory();
        // Program reads the options before the test host's configuration applies, so replace the bound instance.
        using var factory = api.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.AddSingleton(new PredictionOptions { BoardHorizon = TimeSpan.FromSeconds(30) })));
        Assert.Equal(TimeSpan.FromSeconds(30), factory.Services.GetRequiredService<PredictionOptions>().BoardHorizon);
        factory.Services.GetRequiredService<NetworkHolder>().Publish(Fixtures.Network());
        factory.Services.GetRequiredService<SnapshotHolder>().Publish(Fixtures.Snapshot());
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/v1/stops/{Fixtures.Rougier}/departures");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
