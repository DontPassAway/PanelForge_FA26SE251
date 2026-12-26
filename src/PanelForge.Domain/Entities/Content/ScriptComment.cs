using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Content;

/// <summary>
/// D12 / BR-37: góp ý theo dòng trên kịch bản của một chương (Editor / Producer), không đổi trạng thái kịch bản và không
/// đi qua lưới giao việc. Writer đọc rồi tự quyết định sửa (Fixed) hoặc giữ nguyên (Kept); tác giả có thể rút góp ý (Withdraw).
/// </summary>
public class ScriptComment : BaseEntity
{
    public const int MaxBodyLength = 2000;
    public const int MaxReplyLength = 500;

    public Guid ChapterId { get; private set; }
    /// <summary>Dòng được góp ý; null = góp ý chung cho cả chương.</summary>
    public Guid? ScriptLineId { get; private set; }
    /// <summary>Nguyên văn đoạn kịch bản lúc góp ý (dòng có thể bị sửa sau đó).</summary>
    public string? QuotedText { get; private set; }
    public string Body { get; private set; } = string.Empty;
    public Guid AuthorUserId { get; private set; }
    /// <summary>GY-2: bản gửi người góp ý đang đọc lúc góp ý (<c>Chapter.LastSubmittedVersionId</c>).</summary>
    public Guid ScriptVersionId { get; private set; }
    public DateTime? ResolvedAt { get; private set; }
    public Guid? ResolvedById { get; private set; }
    public ScriptCommentResolution? Resolution { get; private set; }
    public string? ResolutionReply { get; private set; }
    /// <summary>GY-2: bản gửi gần nhất lúc Writer đóng góp ý, để so dòng giữa bản lúc góp ý và bản sau.</summary>
    public Guid? ResolvedInVersionId { get; private set; }
    public DateTime? WithdrawnAt { get; private set; }

    /// <summary>GY-4: số lần người góp ý mở lại (tối đa 1).</summary>
    public int ReopenCount { get; private set; }
    public string? ReopenReason { get; private set; }
    public DateTime? ReopenedAt { get; private set; }
    /// <summary>Lần đóng trước khi mở lại, giữ để thẻ góp ý hiện đủ trao đổi.</summary>
    public Guid? PreviousResolvedById { get; private set; }
    public ScriptCommentResolution? PreviousResolution { get; private set; }
    public string? PreviousResolutionReply { get; private set; }

    /// <summary>GY-6: Gate 1 khoá kịch bản khi góp ý còn mở.</summary>
    public DateTime? UnresolvedAtFreezeAt { get; private set; }

    private ScriptComment() { }

    public static ScriptComment Create(
        Guid chapterId, Guid? scriptLineId, string? quotedText, string body, Guid authorUserId, Guid scriptVersionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(body);
        if (scriptVersionId == Guid.Empty)
            throw new ArgumentException("Góp ý phải gắn với bản kịch bản đã gửi.", nameof(scriptVersionId));
        var trimmed = body.Trim();
        if (trimmed.Length > MaxBodyLength)
            throw new ArgumentException($"Góp ý tối đa {MaxBodyLength} ký tự.", nameof(body));

        return new ScriptComment
        {
            ChapterId = chapterId,
            ScriptLineId = scriptLineId,
            QuotedText = string.IsNullOrWhiteSpace(quotedText) ? null : quotedText.Trim(),
            Body = trimmed,
            AuthorUserId = authorUserId,
            ScriptVersionId = scriptVersionId,
            CreatedBy = authorUserId.ToString()
        };
    }

    public bool IsResolved => ResolvedAt.HasValue;
    public bool IsClosed => ResolvedAt.HasValue;
    public bool IsWithdrawn => WithdrawnAt.HasValue;

    public ScriptCommentStatus Status =>
        WithdrawnAt.HasValue ? ScriptCommentStatus.Withdrawn
        : UnresolvedAtFreezeAt.HasValue ? ScriptCommentStatus.UnresolvedAtFreeze
        : ResolvedAt.HasValue ? ScriptCommentStatus.Resolved
        : ReopenCount > 0 ? ScriptCommentStatus.Reopened
        : ScriptCommentStatus.Open;

    public bool IsAwaitingWriter => Status is ScriptCommentStatus.Open or ScriptCommentStatus.Reopened;

    public void Close(Guid userId, ScriptCommentResolution resolution, string? reply = null, Guid? resolvedInVersionId = null)
    {
        if (WithdrawnAt.HasValue)
            throw new InvalidOperationException("Góp ý đã được rút, không thể đóng.");
        if (ResolvedAt.HasValue)
            throw new InvalidOperationException("Góp ý đã được đóng trước đó.");
        if (UnresolvedAtFreezeAt.HasValue)
            throw new InvalidOperationException("Kịch bản đã khoá khi bắt đầu sản xuất, góp ý chỉ còn xem được.");

        var trimmedReply = string.IsNullOrWhiteSpace(reply) ? null : reply.Trim();
        if (trimmedReply?.Length > MaxReplyLength)
            throw new ArgumentException($"Phản hồi đóng góp ý tối đa {MaxReplyLength} ký tự.", nameof(reply));

        ResolvedAt = DateTime.UtcNow;
        ResolvedById = userId;
        Resolution = resolution;
        ResolutionReply = trimmedReply;
        ResolvedInVersionId = resolvedInVersionId;
    }

    /// <summary>GY-4: chỉ người góp ý, một lần, kèm lý do; Writer vẫn quyết cuối (Q33).</summary>
    public void Reopen(Guid userId, string? reason)
    {
        if (userId != AuthorUserId)
            throw new InvalidOperationException("Chỉ người góp ý mới mở lại được góp ý.");
        if (ReopenCount > 0)
            throw new InvalidOperationException("Góp ý chỉ mở lại được một lần; hãy viết góp ý mới.");
        if (Status != ScriptCommentStatus.Resolved)
            throw new InvalidOperationException("Chỉ góp ý Writer đã đóng mới mở lại được.");

        var trimmed = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (trimmed is null)
            throw new ArgumentException("Cần nhập lý do mở lại góp ý.", nameof(reason));
        if (trimmed.Length > MaxReplyLength)
            throw new ArgumentException($"Lý do mở lại tối đa {MaxReplyLength} ký tự.", nameof(reason));

        PreviousResolvedById = ResolvedById;
        PreviousResolution = Resolution;
        PreviousResolutionReply = ResolutionReply;
        ResolvedAt = null;
        ResolvedById = null;
        Resolution = null;
        ResolutionReply = null;
        ResolvedInVersionId = null;
        ReopenCount++;
        ReopenReason = trimmed;
        ReopenedAt = DateTime.UtcNow;
    }

    public void Withdraw(Guid userId)
    {
        if (userId != AuthorUserId)
            throw new InvalidOperationException("Chỉ tác giả mới có quyền rút góp ý.");
        if (ResolvedAt.HasValue)
            throw new InvalidOperationException("Góp ý đã đóng, không thể rút.");
        if (UnresolvedAtFreezeAt.HasValue)
            throw new InvalidOperationException("Kịch bản đã khoá khi bắt đầu sản xuất, góp ý chỉ còn xem được.");
        if (WithdrawnAt.HasValue)
            return;

        WithdrawnAt = DateTime.UtcNow;
    }

    /// <summary>GY-6: Gate 1 ghi góp ý còn chờ Writer là "Không xử lý trước khi khoá". Trả false nếu góp ý đã xong.</summary>
    public bool MarkUnresolvedAtFreeze()
    {
        if (!IsAwaitingWriter) return false;
        UnresolvedAtFreezeAt = DateTime.UtcNow;
        return true;
    }
}
