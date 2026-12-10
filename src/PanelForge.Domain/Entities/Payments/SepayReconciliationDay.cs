using PanelForge.Domain.Common;

namespace PanelForge.Domain.Entities.Payments;

public enum SepayReconciliationStatus
{
    Matched = 1,
    Mismatch = 2,
    FetchError = 3
}

/// <summary>
/// Kết quả đối soát tiền nạp Ví giữa hệ thống và SePay theo ngày (ADM-19).
/// </summary>
public class SepayReconciliationDay : BaseEntity
{
    public DateOnly Date { get; private set; }
    public decimal SystemTotalVnd { get; private set; }
    public decimal SepayTotalVnd { get; private set; }
    public decimal DifferenceVnd { get; private set; }
    public SepayReconciliationStatus Status { get; private set; }
    public string? ErrorMessage { get; private set; }
    public string DiscrepanciesJson { get; private set; } = "[]";
    public DateTime CheckedAtUtc { get; private set; }

    private SepayReconciliationDay() { }

    public static SepayReconciliationDay Create(
        DateOnly date,
        decimal systemTotalVnd,
        decimal sepayTotalVnd,
        SepayReconciliationStatus status,
        string discrepanciesJson,
        string? errorMessage = null)
    {
        var now = DateTime.UtcNow;
        return new SepayReconciliationDay
        {
            Date = date,
            SystemTotalVnd = systemTotalVnd,
            SepayTotalVnd = sepayTotalVnd,
            DifferenceVnd = sepayTotalVnd - systemTotalVnd,
            Status = status,
            DiscrepanciesJson = discrepanciesJson,
            ErrorMessage = errorMessage,
            CheckedAtUtc = now,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void UpdateResult(
        decimal systemTotalVnd,
        decimal sepayTotalVnd,
        SepayReconciliationStatus status,
        string discrepanciesJson,
        string? errorMessage = null)
    {
        var now = DateTime.UtcNow;
        SystemTotalVnd = systemTotalVnd;
        SepayTotalVnd = sepayTotalVnd;
        DifferenceVnd = sepayTotalVnd - systemTotalVnd;
        Status = status;
        DiscrepanciesJson = discrepanciesJson;
        ErrorMessage = errorMessage;
        CheckedAtUtc = now;
        UpdatedAt = now;
    }
}
