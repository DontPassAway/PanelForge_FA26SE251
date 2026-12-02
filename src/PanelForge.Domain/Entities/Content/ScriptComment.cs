using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Content;

/// <summary>
/// D12 / BR-37: góp ý theo dòng trên kịch bản của một chương (Editor / Producer), không đổi trạng thái kịch bản và không
/// đi qua Assignment. Writer đọc rồi tự quyết định sửa (Fixed) hoặc giữ nguyên (Kept); tác giả có thể rút góp ý (Withdraw).
/// </summary>
public class ScriptComment : BaseEntity
{
    public const int MaxBodyLength = 2000;
    public const int MaxReplyLength = 500;

    public Guid ChapterId { get; private set; }
    public Guid? SceneId { get; private set; }
    /// <summary>Dòng được góp ý; null = góp ý chung cho cả cảnh / chương.</summary>
    public Guid? ScriptLineId { get; private set; }
    /// <summary>Nguyên văn đoạn kịch bản lúc góp ý (dòng có thể bị sửa sau đó).</summary>
    public string? QuotedText { get; private set; }
    public string Body { get; private set; } = string.Empty;
    public Guid AuthorUserId { get; private set; }
    public DateTime? ResolvedAt { get; private set; }
    public Guid? ResolvedById { get; private set; }
    public ScriptCommentResolution? Resolution { get; private set; }
    public string? ResolutionReply { get; private set; }
    public DateTime? WithdrawnAt { get; private set; }

    private ScriptComment() { }

    public static ScriptComment Create(
        Guid chapterId, Guid? sceneId, Guid? scriptLineId, string? quotedText, string body, Guid authorUserId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(body);
        var trimmed = body.Trim();
        if (trimmed.Length > MaxBodyLength)
            throw new ArgumentException($"Góp ý tối đa {MaxBodyLength} ký tự.", nameof(body));

        return new ScriptComment
        {
            ChapterId = chapterId,
            SceneId = sceneId,
            ScriptLineId = scriptLineId,
            QuotedText = string.IsNullOrWhiteSpace(quotedText) ? null : quotedText.Trim(),
            Body = trimmed,
            AuthorUserId = authorUserId,
            CreatedBy = authorUserId.ToString()
        };
    }

    public bool IsResolved => ResolvedAt.HasValue;
    public bool IsClosed => ResolvedAt.HasValue;
    public bool IsWithdrawn => WithdrawnAt.HasValue;

    public void Close(Guid userId, ScriptCommentResolution resolution, string? reply = null)
    {
        if (WithdrawnAt.HasValue)
            throw new InvalidOperationException("Góp ý đã được rút, không thể đóng.");
        if (ResolvedAt.HasValue)
            throw new InvalidOperationException("Góp ý đã được đóng trước đó.");

        var trimmedReply = string.IsNullOrWhiteSpace(reply) ? null : reply.Trim();
        if (trimmedReply?.Length > MaxReplyLength)
            throw new ArgumentException($"Phản hồi đóng góp ý tối đa {MaxReplyLength} ký tự.", nameof(reply));

        ResolvedAt = DateTime.UtcNow;
        ResolvedById = userId;
        Resolution = resolution;
        ResolutionReply = trimmedReply;
    }

    public void Withdraw(Guid userId)
    {
        if (userId != AuthorUserId)
            throw new InvalidOperationException("Chỉ tác giả mới có quyền rút góp ý.");
        if (ResolvedAt.HasValue)
            throw new InvalidOperationException("Góp ý đã đóng, không thể rút.");
        if (WithdrawnAt.HasValue)
            return;

        WithdrawnAt = DateTime.UtcNow;
    }
}
