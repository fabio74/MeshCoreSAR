namespace MeshCoreTracker.Models;

public sealed record BleDeviceInfo(
    string Id,
    string Name)
{
    public override string ToString() => Name;
}
