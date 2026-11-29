namespace PanelForge.Domain.Entities.Content;

/// <summary>
/// SCR-42 (D9c): bản nháp khả biến cho tự động lưu (autosave) kịch bản của Writer — một bản mỗi chương. Không phải lịch sử:
/// ghi đè liên tục, không tạo <see cref="ScriptVersion"/>. Bị xoá khi Writer bấm Lưu (commit), Gửi duyệt từ trình soạn thảo,
/// khôi phục phiên bản hoặc chốt lại kịch bản; Writer cũng tự bỏ được.
/// </summary>
public class ChapterScriptWorkingCopy
{
    public const int MaxContentLength = 2 * 1024 * 1024;

    public Guid ChapterId { get; private set; }
    public Guid WriterUserId { get; private set; }
    /// <summary>Phiên bản kịch bản mà bản nháp được sửa tiếp từ đó; null = chương chưa có phiên bản nào.</summary>
    public Guid? BaseVersionId { get; private set; }
    public string ContentJson { get; private set; } = "{}";
    public string ContentHash { get; private set; } = string.Empty;
    public int LineCount { get; private set; }
    public DateTime UpdatedAt { get; private set; } = DateTime.UtcNow;

    private ChapterScriptWorkingCopy() { }

    public static ChapterScriptWorkingCopy Create(
        Guid chapterId,
        Guid writerUserId,
        Guid? baseVersionId,
        string contentJson,
        string contentHash,
        int lineCount)
    {
        if (chapterId == Guid.Empty) throw new ArgumentException("ChapterId không hợp lệ.", nameof(chapterId));
        var copy = new ChapterScriptWorkingCopy { ChapterId = chapterId };
        copy.Update(writerUserId, baseVersionId, contentJson, contentHash, lineCount);
        return copy;
    }

    public void Update(Guid writerUserId, Guid? baseVersionId, string contentJson, string contentHash, int lineCount)
    {
        if (writerUserId == Guid.Empty) throw new ArgumentException("WriterUserId không hợp lệ.", nameof(writerUserId));
        if (baseVersionId == Guid.Empty) throw new ArgumentException("BaseVersionId không hợp lệ.", nameof(baseVersionId));
        ArgumentException.ThrowIfNullOrWhiteSpace(contentJson);
        if (contentJson.Length > MaxContentLength)
            throw new ArgumentException($"Bản nháp vượt {MaxContentLength / (1024 * 1024)} MB.", nameof(contentJson));

        WriterUserId = writerUserId;
        BaseVersionId = baseVersionId;
        ContentJson = contentJson;
        ContentHash = contentHash ?? string.Empty;
        LineCount = Math.Max(0, lineCount);
        UpdatedAt = DateTime.UtcNow;
    }
}
