var builder = DistributedApplication.CreateBuilder(args);

// BODS API key: supplied as a secret parameter (Parameters:bods-api-key, user-secrets or the dashboard prompt) and passed
// to the service as BusEta__Bods__ApiKey. Without it the service starts but does not poll the feed.
var bodsApiKey = builder.AddParameter("bods-api-key", secret: true);

var apiService = builder.AddDotnetProject("apiservice", "../BusDepartureBoard.ApiService/BusDepartureBoard.ApiService.csproj")
    .WithEnvironment("BusEta__Bods__ApiKey", bodsApiKey)
    .WithHttpHealthCheck("/health");

builder.AddDotnetProject("webfrontend", "../BusDepartureBoard.Web/BusDepartureBoard.Web.csproj")
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health")
    .WithReference(apiService)
    .WaitFor(apiService);

builder.Build().Run();
