namespace MeshCoreTracker.Models;

public sealed class ImportedGpxOverlay
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public required string FileName { get; init; }
    public required string DisplayName { get; init; }
    public required List<List<TrackPoint>> Segments { get; init; }
    public required int OriginalPointCount { get; init; }

    public int PointCount => Segments.Sum(s => s.Count);
    public bool WasSimplified => PointCount < OriginalPointCount;
}
