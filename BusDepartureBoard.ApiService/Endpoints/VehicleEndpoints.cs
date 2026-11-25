using BusDepartureBoard.Engine.Publishing;

namespace BusDepartureBoard.ApiService.Endpoints;

internal static class VehicleEndpoints
{
    public static void Map(RouteGroupBuilder v1) =>
        v1.MapGet("/vehicles", GetVehicles).WithName("GetVehicles");

    // bbox is west,south,east,north (minLon,minLat,maxLon,maxLat), the GeoJSON convention.
    private static IResult GetVehicles(string? bbox, SnapshotHolder snapshots)
    {
        var vehicles = snapshots.Current.Vehicles.AsEnumerable();
        if (QueryParsing.TryParseBbox(bbox, out var west, out var south, out var east, out var north))
        {
            vehicles = vehicles.Where(v => v.Lon >= west && v.Lon <= east && v.Lat >= south && v.Lat <= north);
        }

        var features = vehicles.Select(v => new VehicleFeatureDto(
            "Feature",
            new PointDto("Point", [v.Lon, v.Lat]),
            new VehiclePropertiesDto(
                v.Vehicle.Operator, v.Vehicle.VehicleRef, v.Line, v.Bearing, v.State.ToString().ToLowerInvariant(),
                v.TripId, v.DistanceAlongMeters, v.DelaySeconds)));
        return Results.Ok(new VehicleCollectionDto("FeatureCollection", features));
    }
}
