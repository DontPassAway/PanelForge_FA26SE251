using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Content;

public class ScriptLine : BaseEntity
{
    public Guid ChapterId { get; private set; }
    public int LineOrder { get; private set; }
    public ScriptLineKind Kind { get; private set; } = ScriptLineKind.Action;
    public string? Text { get; private set; }
    public string? SpeakerLabel { get; private set; }

    // Tương thích ngược: chỉ giữ để code cũ biên dịch tới khi chuyển xong, xoá ở SCR-23
    public string? DialogueText { get; private set; }
    public string? StageDirection { get; private set; }
    public NarrationMode NarrationMode { get; private set; } = NarrationMode.Present;

    /// <summary>Panel mà dòng được neo vào sau breakdown (tối đa một). Phân trang lại chỉ đổi giá trị này, dòng giữ nguyên.</summary>
    public Guid? PanelId { get; private set; }

    /// <summary>Gợi ý SFX của Writer (plan 14, TASK-14.11): chỉ dòng Sfx mới có; Letterer dùng làm mặc định khi đặt chữ.</summary>
    public string? SfxFontFamily { get; private set; }
    public SfxSizeLevel? SfxSizeLevel { get; private set; }

    public Chapter Chapter { get; private set; } = default!;
    public Panel? Panel { get; private set; }
    public ICollection<ScriptLineBibleLink> BibleLinks { get; private set; } = [];

    private ScriptLine() { }

    public static ScriptLine Create(
        Guid chapterId,
        int lineOrder,
        string? dialogueText = null,
        string? stageDirection = null,
        Guid? id = null,
        NarrationMode narrationMode = NarrationMode.Present,
        ScriptLineKind? kind = null,
        string? speakerLabel = null,
        string? text = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lineOrder);

        var resolvedText = text?.Trim() ?? (!string.IsNullOrWhiteSpace(dialogueText) ? dialogueText.Trim() : stageDirection?.Trim());
        if (string.IsNullOrWhiteSpace(resolvedText))
            throw new ArgumentException("ScriptLine phải có nội dung văn bản (Text, DialogueText hoặc StageDirection).");

        var resolvedKind = kind ?? (!string.IsNullOrWhiteSpace(dialogueText)
            ? ScriptLineKind.Dialogue
            : ScriptLineKind.Action);

        var trimmedSpeakerLabel = speakerLabel?.Trim();
        if (trimmedSpeakerLabel?.Length > 100)
            throw new ArgumentException("SpeakerLabel không được vượt quá 100 ký tự.");

        // SCR-04 Luật domain: Action không có speaker; Thought bắt buộc có speaker
        if (resolvedKind == ScriptLineKind.Action && !string.IsNullOrWhiteSpace(trimmedSpeakerLabel))
            throw new InvalidOperationException("Dòng Action không được có người nói (SpeakerLabel).");
        if (resolvedKind == ScriptLineKind.Thought && string.IsNullOrWhiteSpace(trimmedSpeakerLabel))
            throw new InvalidOperationException("Dòng suy nghĩ (Thought) bắt buộc phải có nhân vật phát biểu (SpeakerLabel).");

        return new ScriptLine
        {
            Id = id ?? Guid.NewGuid(),
            ChapterId = chapterId,
            LineOrder = lineOrder,
            Kind = resolvedKind,
            Text = resolvedText,
            SpeakerLabel = trimmedSpeakerLabel,
            DialogueText = resolvedKind == ScriptLineKind.Dialogue || resolvedKind == ScriptLineKind.Thought ? resolvedText : dialogueText?.Trim(),
            StageDirection = resolvedKind != ScriptLineKind.Dialogue && resolvedKind != ScriptLineKind.Thought ? resolvedText : stageDirection?.Trim(),
            NarrationMode = narrationMode
        };
    }

    public void UpdateContent(
        string? dialogueText,
        string? stageDirection,
        NarrationMode narrationMode = NarrationMode.Present,
        ScriptLineKind? kind = null,
        string? speakerLabel = null,
        string? text = null)
    {
        var resolvedText = text?.Trim() ?? (!string.IsNullOrWhiteSpace(dialogueText) ? dialogueText.Trim() : stageDirection?.Trim());
        if (string.IsNullOrWhiteSpace(resolvedText))
            throw new ArgumentException("ScriptLine phải có nội dung văn bản.");

        var resolvedKind = kind ?? Kind;
        var trimmedSpeakerLabel = speakerLabel?.Trim();
        if (trimmedSpeakerLabel?.Length > 100)
            throw new ArgumentException("SpeakerLabel không được vượt quá 100 ký tự.");

        if (resolvedKind == ScriptLineKind.Action && !string.IsNullOrWhiteSpace(trimmedSpeakerLabel))
            throw new InvalidOperationException("Dòng Action không được có người nói.");
        if (resolvedKind == ScriptLineKind.Thought && string.IsNullOrWhiteSpace(trimmedSpeakerLabel))
            throw new InvalidOperationException("Dòng suy nghĩ (Thought) bắt buộc phải có nhân vật phát biểu (SpeakerLabel).");

        Kind = resolvedKind;
        Text = resolvedText;
        SpeakerLabel = trimmedSpeakerLabel;
        DialogueText = resolvedKind == ScriptLineKind.Dialogue || resolvedKind == ScriptLineKind.Thought ? resolvedText : dialogueText?.Trim();
        StageDirection = resolvedKind != ScriptLineKind.Dialogue && resolvedKind != ScriptLineKind.Thought ? resolvedText : stageDirection?.Trim();
        NarrationMode = narrationMode;
        if (resolvedKind != ScriptLineKind.Sfx) SetSfxHint(null, null);
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Đặt gợi ý SFX. Dòng không phải Sfx luôn bị xoá gợi ý; font phải là font SFX của <see cref="FontCatalog"/>.</summary>
    public void SetSfxHint(string? fontFamily, SfxSizeLevel? sizeLevel)
    {
        if (Kind != ScriptLineKind.Sfx)
        {
            SfxFontFamily = null;
            SfxSizeLevel = null;
            return;
        }

        var font = string.IsNullOrWhiteSpace(fontFamily) ? null : fontFamily.Trim();
        if (font is not null && !FontCatalog.IsSfxFont(font))
            throw new ArgumentException($"Font '{font}' không phải font SFX trong danh mục.");
        if (sizeLevel is { } level && !Enum.IsDefined(level))
            throw new ArgumentException("Bậc cỡ SFX không hợp lệ.");

        SfxFontFamily = font;
        SfxSizeLevel = sizeLevel;
    }

    public void UpdateNarrationMode(NarrationMode narrationMode) => NarrationMode = narrationMode;

    public void AssignToPanel(Guid? panelId) => PanelId = panelId;

    /// <summary>COL-04: chép dòng sang chương khác, neo vào <paramref name="panelId"/>.</summary>
    public ScriptLine CopyTo(Guid chapterId, Guid? panelId) => new()
    {
        ChapterId = chapterId,
        PanelId = panelId,
        LineOrder = LineOrder,
        Kind = Kind,
        Text = Text,
        SpeakerLabel = SpeakerLabel,
        DialogueText = DialogueText,
        StageDirection = StageDirection,
        NarrationMode = NarrationMode,
        SfxFontFamily = SfxFontFamily,
        SfxSizeLevel = SfxSizeLevel
    };


    public void Reorder(int newOrder)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(newOrder);
        LineOrder = newOrder;
    }
}
