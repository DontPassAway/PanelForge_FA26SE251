using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Collaboration;

/// <summary>
/// Spec V3 §15: Writer đề nghị một Studio sản xuất Series viết riêng. Quyền (chủ Series, Producer của Studio) do handler kiểm;
/// entity giữ luật trạng thái. Lỗi dữ liệu: <see cref="ArgumentException"/>; sai trạng thái: <see cref="InvalidOperationException"/>.
/// </summary>
public class SeriesCollaboration : BaseEntity
{
    public const int MessageMaxLength = 2000;
    public const int ReasonMaxLength = 1000;

    public Guid SourceSeriesId { get; private set; }
    public Guid StudioWorkspaceId { get; private set; }
    public Guid ProposedByUserId { get; private set; }
    public SeriesCollaborationStatus Status { get; private set; } = SeriesCollaborationStatus.Pending;
    public string? Message { get; private set; }
    /// <summary>COL-09: lúc Writer tick xác nhận Series sản xuất và hình ảnh thuộc Studio.</summary>
    public DateTime TermsAcceptedAt { get; private set; }
    public string? DeclineReason { get; private set; }
    public DateTime? RespondedAt { get; private set; }
    public Guid? RespondedByUserId { get; private set; }
    /// <summary>Series CoProduced tạo trong Studio lúc chấp nhận (COL-04).</summary>
    public Guid? StudioSeriesId { get; private set; }
    public uint RowVersion { get; private set; }

    /// <summary>Chương mẫu kèm phiên bản kịch bản lúc đề nghị: Producer đọc đúng bản này dù Writer sửa tiếp (COL-02).</summary>
    public List<SeriesCollaborationSample> Samples { get; private set; } = [];

    private SeriesCollaboration() { }

    public static SeriesCollaboration Propose(
        Guid sourceSeriesId, Guid studioWorkspaceId, Guid proposedByUserId, string? message, bool termsAccepted,
        IReadOnlyCollection<SeriesCollaborationSample> samples)
    {
        if (!termsAccepted)
            throw new ArgumentException("Cần xác nhận điều khoản: Series sản xuất và hình ảnh do Studio làm thuộc Studio (COL-09).", nameof(termsAccepted));
        if (samples.Count == 0)
            throw new ArgumentException("Chọn ít nhất một chương mẫu.", nameof(samples));
        message = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        if (message?.Length > MessageMaxLength)
            throw new ArgumentException($"Lời nhắn tối đa {MessageMaxLength} ký tự.", nameof(message));

        return new SeriesCollaboration
        {
            SourceSeriesId = sourceSeriesId,
            StudioWorkspaceId = studioWorkspaceId,
            ProposedByUserId = proposedByUserId,
            Message = message,
            TermsAcceptedAt = DateTime.UtcNow,
            Samples = samples.ToList()
        };
    }

    /// <summary>COL-15: chỉ rút khi còn Pending.</summary>
    public void Withdraw()
    {
        EnsurePending("Chỉ rút được đề nghị đang chờ (COL-15).");
        Status = SeriesCollaborationStatus.Withdrawn;
        RespondedAt = DateTime.UtcNow;
        RespondedByUserId = ProposedByUserId;
    }

    public void Decline(Guid producerId, string reason)
    {
        reason = reason?.Trim() ?? string.Empty;
        if (reason.Length == 0) throw new ArgumentException("Cần ghi lý do từ chối.", nameof(reason));
        if (reason.Length > ReasonMaxLength) throw new ArgumentException($"Lý do tối đa {ReasonMaxLength} ký tự.", nameof(reason));
        EnsurePending("Đề nghị không còn chờ xử lý.");
        Status = SeriesCollaborationStatus.Declined;
        DeclineReason = reason;
        RespondedAt = DateTime.UtcNow;
        RespondedByUserId = producerId;
    }

    public void Accept(Guid producerId, Guid studioSeriesId)
    {
        EnsurePending("Đề nghị không còn chờ xử lý.");
        Status = SeriesCollaborationStatus.Active;
        StudioSeriesId = studioSeriesId;
        RespondedAt = DateTime.UtcNow;
        RespondedByUserId = producerId;
    }

    private void EnsurePending(string message)
    {
        if (Status != SeriesCollaborationStatus.Pending) throw new InvalidOperationException(message);
    }
}

public sealed record SeriesCollaborationSample(Guid ChapterId, Guid ScriptVersionId);
