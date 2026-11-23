using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Bods;

/// <summary>
/// Streaming <see cref="System.Xml.XmlReader"/> parser for SIRI-VM. Reads only: RecordedAtTime, OperatorRef, VehicleRef,
/// LineRef, PublishedLineName, DirectionRef, OriginRef, OriginAimedDepartureTime, VehicleJourneyRef, BlockRef,
/// VehicleLocation, Bearing.
/// </summary>
public static class SiriVmParser
{
    public static IReadOnlyList<VehiclePing> Parse(Stream xml) =>
        throw new NotImplementedException("Build order block 1: skeleton, poller and raw archive.");
}
