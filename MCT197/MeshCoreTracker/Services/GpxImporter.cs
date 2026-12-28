using System.Globalization;
using System.Xml.Linq;
using Microsoft.Maui.Storage;
using MeshCoreTracker.Models;

namespace MeshCoreTracker.Services;

public static class GpxImporter
{
    // Imported GPX files are reference overlays only. Keeping a hard visual cap
    // prevents WebView2/Leaflet memory growth while preserving the whole route shape.
    private const int MaxRenderedPointsPerFile = 12000;

    public static async Task<ImportedGpxOverlay> ImportAsync(FileResult file, CancellationToken cancellationToken = default)
    {
        await using var stream = await file.OpenReadAsync();
        var document = await XDocument.LoadAsync(stream, LoadOptions.None, cancellationToken);

        var sourceSegments = new List<List<TrackPoint>>();

        foreach (var segmentElement in document.Descendants().Where(e => e.Name.LocalName == "trkseg"))
        {
            var segment = ParsePoints(segmentElement.Elements().Where(e => e.Name.LocalName == "trkpt"));
            if (segment.Count > 0)
                sourceSegments.Add(segment);
        }

        foreach (var routeElement in document.Descendants().Where(e => e.Name.LocalName == "rte"))
        {
            var segment = ParsePoints(routeElement.Elements().Where(e => e.Name.LocalName == "rtept"));
            if (segment.Count > 0)
                sourceSegments.Add(segment);
        }

        if (sourceSegments.Count == 0)
        {
            var waypoints = ParsePoints(document.Descendants().Where(e => e.Name.LocalName == "wpt"));
            if (waypoints.Count > 0)
                sourceSegments.Add(waypoints);
        }

        if (sourceSegments.Count == 0 || sourceSegments.All(s => s.Count == 0))
            throw new InvalidDataException("Il file GPX non contiene punti trkpt, rtept o wpt validi.");

        var originalPointCount = sourceSegments.Sum(s => s.Count);
        var displaySegments = DownsampleForMap(sourceSegments, MaxRenderedPointsPerFile);

        var displayName = Path.GetFileNameWithoutExtension(file.FileName);
        if (string.IsNullOrWhiteSpace(displayName))
            displayName = file.FileName;

        return new ImportedGpxOverlay
        {
            FileName = file.FileName,
            DisplayName = displayName,
            Segments = displaySegments,
            OriginalPointCount = originalPointCount
        };
    }

    private static List<List<TrackPoint>> DownsampleForMap(List<List<TrackPoint>> segments, int maxTotalPoints)
    {
        var total = segments.Sum(s => s.Count);
        if (total <= maxTotalPoints)
            return segments;

        var result = new List<List<TrackPoint>>(segments.Count);
        foreach (var segment in segments)
        {
            if (segment.Count <= 2)
            {
                result.Add(new List<TrackPoint>(segment));
                continue;
            }

            // Proportional allocation across segments. Always keep first and last point.
            var target = Math.Max(2, (int)Math.Floor(segment.Count * (double)maxTotalPoints / total));
            if (target >= segment.Count)
            {
                result.Add(new List<TrackPoint>(segment));
                continue;
            }

            var sampled = new List<TrackPoint>(target);
            var step = (segment.Count - 1d) / (target - 1d);
            var lastIndex = -1;
            for (var i = 0; i < target; i++)
            {
                var index = i == target - 1
                    ? segment.Count - 1
                    : (int)Math.Round(i * step, MidpointRounding.AwayFromZero);
                index = Math.Clamp(index, 0, segment.Count - 1);
                if (index == lastIndex)
                    continue;
                sampled.Add(segment[index]);
                lastIndex = index;
            }
            if (sampled[^1] != segment[^1])
                sampled.Add(segment[^1]);
            result.Add(sampled);
        }

        return result;
    }

    private static List<TrackPoint> ParsePoints(IEnumerable<XElement> pointElements)
    {
        var points = new List<TrackPoint>();
        foreach (var element in pointElements)
        {
            var latText = element.Attribute("lat")?.Value;
            var lonText = element.Attribute("lon")?.Value;
            if (!double.TryParse(latText, NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) ||
                !double.TryParse(lonText, NumberStyles.Float, CultureInfo.InvariantCulture, out var lon))
                continue;

            double? altitude = null;
            var eleText = element.Elements().FirstOrDefault(e => e.Name.LocalName == "ele")?.Value;
            if (double.TryParse(eleText, NumberStyles.Float, CultureInfo.InvariantCulture, out var ele))
                altitude = ele;

            var timestamp = DateTimeOffset.MinValue;
            var timeText = element.Elements().FirstOrDefault(e => e.Name.LocalName == "time")?.Value;
            if (!DateTimeOffset.TryParse(timeText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out timestamp))
                timestamp = DateTimeOffset.MinValue;

            points.Add(new TrackPoint(lat, lon, altitude, timestamp));
        }
        return points;
    }
}
