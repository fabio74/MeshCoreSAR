namespace MeshCoreTracker.Models;

public sealed record ChatMessage(
    string ContactKey,
    string ContactName,
    bool IsOutgoing,
    DateTimeOffset Timestamp,
    string Text,
    double? Snr);
