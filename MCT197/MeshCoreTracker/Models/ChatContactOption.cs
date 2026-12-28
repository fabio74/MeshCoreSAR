namespace MeshCoreTracker.Models;

public sealed record ChatContactOption(
    string? KeyHex,
    string DisplayName,
    int UnreadCount = 0,
    byte? ChannelIndex = null)
{
    public bool IsAll => string.IsNullOrWhiteSpace(KeyHex) && !ChannelIndex.HasValue;
    public bool IsChannel => ChannelIndex.HasValue;
    public bool IsContact => !IsAll && !IsChannel;

    public string ConversationKey =>
        IsChannel
            ? $"channel:{ChannelIndex!.Value}"
            : IsContact
                ? $"contact:{KeyHex}"
                : "all";

    public override string ToString()
    {
        var label = IsChannel ? $"# {DisplayName}" : DisplayName;

        if (IsAll || UnreadCount <= 0)
            return label;

        return $"{label}  ({UnreadCount} non letti)";
    }
}
