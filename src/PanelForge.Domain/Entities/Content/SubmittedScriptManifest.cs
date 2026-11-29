using PanelForge.Domain.Common;

namespace PanelForge.Domain.Entities.Content;

/// <summary>
/// D2 (Quyết định 2026-11-15): ảnh chụp bất biến lúc Writer gửi duyệt kịch bản — phiên bản kịch bản đã gửi và các phiên bản
/// Series Bible mà chương đang dùng lúc đó (bản kế thừa / chọn cho chương và bản biến thể theo Panel). Gate 1 (Bắt đầu sản
/// xuất) so manifest này với chuỗi kế thừa hiện tại; khác thì 409, Writer gửi duyệt lại. Append-only (BR-01): mỗi lần gửi
/// thêm một bản, không sửa/xoá.
/// </summary>
public class SubmittedScriptManifest : BaseEntity
{
    public Guid ChapterId { get; private set; }
    public Guid ScriptVersionId { get; private set; }
    /// <summary><c>ScriptVersion.ContentHash</c> lúc gửi.</summary>
    public string ScriptContentHash { get; private set; } = default!;
    public Guid SubmittedByUserId { get; private set; }
    /// <summary>JSON mảng các phiên bản Bible đã giải (mục, Panel nếu là biến thể, phiên bản), sắp xếp ổn định.</summary>
    public string BibleManifestJson { get; private set; } = "[]";
    /// <summary>SHA-256 của danh sách phiên bản Bible (chỉ các Id, không gồm tên hiển thị) để so nhanh ở Gate 1.</summary>
    public string ManifestHash { get; private set; } = default!;

    private SubmittedScriptManifest() { }

    public static SubmittedScriptManifest Create(
        Guid chapterId, Guid scriptVersionId, string scriptContentHash, Guid submittedByUserId,
        string bibleManifestJson, string manifestHash)
    {
        if (chapterId == Guid.Empty) throw new ArgumentException("Thiếu ChapterId.", nameof(chapterId));
        if (scriptVersionId == Guid.Empty) throw new ArgumentException("Thiếu ScriptVersionId.", nameof(scriptVersionId));
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptContentHash);
        ArgumentException.ThrowIfNullOrWhiteSpace(bibleManifestJson);
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestHash);

        return new SubmittedScriptManifest
        {
            ChapterId = chapterId,
            ScriptVersionId = scriptVersionId,
            ScriptContentHash = scriptContentHash,
            SubmittedByUserId = submittedByUserId,
            BibleManifestJson = bibleManifestJson,
            ManifestHash = manifestHash,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = submittedByUserId.ToString()
        };
    }
}
