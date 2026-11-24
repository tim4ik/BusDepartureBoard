using System.IO.Compression;
using System.Text;
using BusDepartureBoard.Bods.Gtfs;
using BusDepartureBoard.Domain;
using Microsoft.Extensions.Logging.Abstractions;

namespace BusDepartureBoard.Bods.Tests;

/// <summary>A small GTFS feed written to a temp zip, so loader tests control every row.</summary>
internal sealed class MiniGtfs : IDisposable
{
    public static readonly DateOnly Monday = new(2026, 11, 23);
    public static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");

    public static ScopeOptions York { get; } = new()
    {
        BoundingBox = new BoundingBox { MinLat = 53.90, MaxLat = 54.02, MinLon = -1.20, MaxLon = -0.98 },
    };

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gtfs-test-" + Guid.NewGuid().ToString("N"));

    public string ZipPath { get; }

    /// <summary>The files by name; replace an entry to vary a test. <paramref name="bomFiles"/> get a UTF-8 BOM.</summary>
    public MiniGtfs(Dictionary<string, string>? overrides = null, params string[] bomFiles)
    {
        Directory.CreateDirectory(_dir);
        ZipPath = Path.Combine(_dir, "yorkshire.zip");
        var files = Default();
        if (overrides is not null)
        {
            foreach (var (name, content) in overrides)
            {
                files[name] = content;
            }
        }

        using var zip = ZipFile.Open(ZipPath, ZipArchiveMode.Create);
        foreach (var (name, content) in files)
        {
            var entry = zip.CreateEntry(name);
            using var stream = entry.Open();
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: bomFiles.Contains(name)).GetPreamble();
            stream.Write(bytes);
            stream.Write(Encoding.UTF8.GetBytes(content.Replace("\r\n", "\n")));
        }
    }

    public Network Load(DateOnly? date = null, ScopeOptions? scope = null) =>
        GtfsNetworkLoader.Load(ZipPath, date ?? Monday, scope ?? York, London, NullLogger.Instance);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>
    /// Stops: A (Leeds, outside the box), B and C (inside), D (outside). Shape s1 runs A-B-C-D.
    /// Monday 2026-11-23 is the service date; Sunday 22nd is D-1.
    /// </summary>
    private static Dictionary<string, string> Default() => new()
    {
        ["agency.txt"] = """
            agency_id,agency_name,agency_url,agency_timezone,agency_noc
            OP1,First York,https://example.org,Europe/London,FYOR
            OP2,Coach Co,https://example.org,Europe/London,CCCC
            """,
        ["stops.txt"] = """
            stop_id,stop_code,stop_name,stop_lat,stop_lon,location_type
            450A,,Leeds Origin,53.80,-1.50,0
            450B,,Rougier Street,53.9590,-1.0850,0
            450C,,Station,53.9580,-1.0930,0
            450D,,Far End,54.10,-1.00,0
            450X,,Station Hall,53.9585,-1.0925,1
            """,
        ["routes.txt"] = """
            route_id,agency_id,route_short_name,route_long_name,route_type
            r1,OP1,4,,3
            r2,OP2,X1,Express,3
            """,
        ["calendar.txt"] = """
            service_id,monday,tuesday,wednesday,thursday,friday,saturday,sunday,start_date,end_date
            wd,1,1,1,1,1,0,0,20261101,20271231
            sat,0,0,0,0,0,1,0,20261101,20271231
            sun,0,0,0,0,0,0,1,20261101,20271231
            old,1,1,1,1,1,0,0,20260101,20261120
            """,
        ["calendar_dates.txt"] = """
            service_id,date,exception_type
            wd,20261124,2
            sat,20261123,1
            """,
        ["trips.txt"] = """
            route_id,service_id,trip_id,trip_headsign,direction_id,block_id,shape_id,vehicle_journey_code
            r1,wd,t1,City Centre,0,blk1,s1,VJ1
            r1,wd,t2,City Centre,0,blk2,s1,VJ2
            r1,sun,tail,Tail Town,1,,,VJ3
            r1,wd,blank,,0,,,VJ4
            r1,wd,nopickup,Nopickup,0,,,VJ5
            r1,wd,outside,Nowhere,0,,,VJ6
            r1,old,expired,Old,0,,,VJ7
            r2,sat,satcoach,Coach Dest,0,,,VJ8
            """,
        ["stop_times.txt"] = """
            trip_id,arrival_time,departure_time,stop_id,stop_sequence,pickup_type,drop_off_type,timepoint
            t1,08:00:00,08:00:00,450A,1,0,1,1
            t1,08:20:00,08:20:00,450B,2,0,0,1
            t1,08:30:00,08:30:00,450C,3,0,0,1
            t1,08:50:00,08:50:00,450D,4,1,0,1
            t2,09:00:00,09:00:00,450A,1,0,1,1
            t2,09:20:00,09:20:00,450B,2,0,0,1
            t2,09:30:00,09:30:00,450C,3,0,0,1
            t2,09:50:00,09:50:00,450D,4,1,0,1
            tail,23:50:00,23:50:00,450B,1,0,0,1
            tail,25:10:00,25:10:00,450C,2,0,0,1
            blank,10:00:00,10:00:00,450B,1,0,0,1
            blank,,,450C,2,0,0,0
            blank,10:20:00,10:20:00,450D,3,0,0,1
            nopickup,11:00:00,11:00:00,450B,1,0,0,1
            nopickup,11:05:00,11:05:00,450C,2,1,0,1
            nopickup,11:10:00,11:10:00,450D,3,0,0,1
            outside,12:00:00,12:00:00,450A,1,0,0,1
            outside,12:30:00,12:30:00,450D,2,0,0,1
            expired,13:00:00,13:00:00,450B,1,0,0,1
            expired,13:10:00,13:10:00,450C,2,0,0,1
            satcoach,14:00:00,14:00:00,450B,1,0,0,1
            satcoach,14:10:00,14:10:00,450C,2,0,0,1
            """,
        ["shapes.txt"] = """
            shape_id,shape_pt_lat,shape_pt_lon,shape_pt_sequence
            s1,53.80,-1.50,1
            s1,53.8,-1.5,2
            s1,53.9590,-1.0850,3
            s1,53.9580,-1.0930,4
            s1,54.10,-1.00,5
            """,
        ["feed_info.txt"] = """
            feed_publisher_name,feed_publisher_url,feed_lang,feed_start_date,feed_end_date,feed_version
            BODS,https://example.org,EN,20261123,20271004,20261123_045124
            """,
    };
}
