namespace MeshCoreTracker.Models;

public sealed record MeshChannel(
    byte Index,
    string Name,
    bool IsConfigured,
    bool IsPublic)
{
    public string ConversationKey => $"channel:{Index}";

    public string DisplayName =>
        !string.IsNullOrWhiteSpace(Name)
            ? Name
            : IsPublic
                ? "Public"
                : $"Canale {Index}";
}
