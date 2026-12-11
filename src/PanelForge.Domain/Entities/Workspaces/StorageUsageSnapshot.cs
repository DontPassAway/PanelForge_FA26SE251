using PanelForge.Domain.Common;

namespace PanelForge.Domain.Entities.Workspaces;

/// <summary>
/// Bản đo dung lượng thật từ bucket R2 / LocalAssetStorage (ADM-18).
/// </summary>
public class StorageUsageSnapshot : BaseEntity
{
    public DateTime MeasuredAtUtc { get; private set; }
    public long TotalBytes { get; private set; }
    public int ObjectCount { get; private set; }
    public long OrphanBytes { get; private set; }
    public long UnattributedBytes { get; private set; }
    public string WorkspaceBreakdownJson { get; private set; } = "[]";
    public string? LastError { get; private set; }

    private StorageUsageSnapshot() { }

    public static StorageUsageSnapshot Create(
        DateTime measuredAtUtc,
        long totalBytes,
        int objectCount,
        long orphanBytes,
        long unattributedBytes,
        string workspaceBreakdownJson)
    {
        return new StorageUsageSnapshot
        {
            MeasuredAtUtc = measuredAtUtc,
            TotalBytes = totalBytes,
            ObjectCount = objectCount,
            OrphanBytes = orphanBytes,
            UnattributedBytes = unattributedBytes,
            WorkspaceBreakdownJson = workspaceBreakdownJson,
            CreatedAt = measuredAtUtc,
            UpdatedAt = measuredAtUtc
        };
    }

    public void RecordError(string error)
    {
        LastError = error;
        UpdatedAt = DateTime.UtcNow;
    }
}
