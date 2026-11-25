using System.IO.Compression;

namespace BusDepartureBoard.Bods.Gtfs.Readers;

internal sealed record Agency(string Noc, string Name);

internal sealed record Route(string Operator, string Line);

/// <summary>agency.txt and routes.txt: who runs each route, under the code SIRI calls <c>OperatorRef</c>.</summary>
internal static class OperatorReader
{
    public static Dictionary<string, Agency> ReadAgencies(ZipArchive zip)
    {
        var agencies = new Dictionary<string, Agency>(StringComparer.Ordinal);
        using var table = GtfsTable.OpenRequired(zip, "agency.txt");
        var id = table.Column("agency_id");
        var name = table.Column("agency_name");
        var noc = table.Column("agency_noc");
        while (table.Read())
        {
            var agencyId = table.Text(id).Trim();
            // The NOC is what SIRI calls OperatorRef. BODS exports it as agency_noc; fall back to the agency id.
            var code = table.Text(noc).Trim();
            if (code.Length == 0)
            {
                code = agencyId;
            }

            var agencyName = table.Text(name).Trim();
            agencies[agencyId] = new Agency(code, agencyName.Length == 0 ? code : agencyName);
        }

        return agencies;
    }

    public static Dictionary<string, Route> ReadRoutes(ZipArchive zip, Dictionary<string, Agency> agencies)
    {
        var routes = new Dictionary<string, Route>(StringComparer.Ordinal);
        using var table = GtfsTable.OpenRequired(zip, "routes.txt");
        var id = table.RequiredColumn("route_id", "routes.txt");
        var agency = table.Column("agency_id");
        var shortName = table.Column("route_short_name");
        var longName = table.Column("route_long_name");
        var onlyAgency = agencies.Count == 1 ? agencies.Values.First() : null;
        while (table.Read())
        {
            var agencyId = table.Text(agency).Trim();
            var found = agencies.TryGetValue(agencyId, out var a) ? a : onlyAgency;
            if (found is null)
            {
                continue;
            }

            var line = table.Text(shortName).Trim();
            if (line.Length == 0)
            {
                line = table.Text(longName).Trim();
            }

            routes[table.Text(id)] = new Route(found.Noc, line);
        }

        return routes;
    }

    /// <summary>NOC to operator name; the first agency wins when several share a NOC.</summary>
    public static Dictionary<string, string> NamesByNoc(Dictionary<string, Agency> agencies) =>
        agencies.Values
            .GroupBy(a => a.Noc, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.Ordinal);
}
