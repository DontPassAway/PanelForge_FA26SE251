using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Domain.Events;

namespace PanelForge.Domain.Entities.Content;

public sealed class CanvasEditException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Aggregate Root cho Page — điểm kiểm soát toàn bộ Element.
///
/// Luồng Event Sourcing:
///   Command Handler → page.AddElement(...)
///   → Page.RaiseEvent(new ElementAddedEvent(...))
///   → Page.Apply(ElementAddedEvent) cập nhật _elements dict in-memory
///   → Repository.SaveAsync() append event vào Marten (PostgreSQL)
/// </summary>
public sealed class Page : AggregateRoot
{
    // ── Internal state rebuilt from events ──────────────────────────────────
    public const string MissingElementCode = "ELEMENT_NOT_FOUND";
    public const string DuplicateBindingCode = "ELEMENT_DUPLICATE_BINDING";
    public const string ElementVersionConflictCode = "ELEMENT_VERSION_CONFLICT";

    /// <summary>ElementType (E-30) được phép gắn ScriptLine: balloon, caption, SFX.</summary>
    public static readonly IReadOnlySet<string> TextElementTypes = new HashSet<string>
    {
        "SPEECH_BALLOON", "THOUGHT_BALLOON", "NARRATION_BOX", "SOUND_EFFECT"
    };

    private readonly Dictionary<Guid, ElementState> _elements = new();

    /// <summary>Read-only view của tất cả Elements (kể cả đã removed).</summary>
    public IReadOnlyDictionary<Guid, ElementState> Elements => _elements;

    // BR-34: lớp bóng chữ riêng của từng ấn bản dịch (key = mã ngôn ngữ). Tách khỏi _elements để mọi luật sản xuất bản gốc
    // (gắn ScriptLine, WorkScope, nộp Letter, so sánh version) không thấy bóng của bản dịch.
    private readonly Dictionary<string, Dictionary<Guid, ElementState>> _translationLayers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Lớp bóng của các ấn bản dịch (kể cả bóng đã xóa). Ngôn ngữ chưa rẽ nhánh thì không có key.</summary>
    public IReadOnlyDictionary<string, Dictionary<Guid, ElementState>> TranslationLayers => _translationLayers;

    // ── Canvas metadata ─────────────────────────────────────────────────────
    public Guid ChapterId { get; private set; }
    public int PageNumber { get; private set; }
    public LayoutFormat LayoutFormat { get; private set; }
    public int WidthPx { get; private set; }
    public int HeightPx { get; private set; }
    public int Dpi { get; private set; }
    public Guid? CurrentStageId { get; private set; }

    /// <summary>V2.5: Đánh dấu kịch bản phân trang đã sẵn sàng cho Artist tiến hành vẽ Layout/Thumbnail song song.</summary>
    public bool IsContentReady { get; private set; } = false;
    public DateTime? ContentReadyAt { get; private set; }
    public Guid? ContentReadyById { get; private set; }


    // ── EF Core Navigation Properties (cho relational queries) ───────────────
    public Chapter Chapter { get; private set; } = default!;
    public PipelineStage? CurrentStage { get; private set; }
    public ICollection<Panel> Panels { get; private set; } = [];

    public void AdvanceToStage(Guid? stageId) => CurrentStageId = stageId;

    public void MarkContentReady(Guid userId)
    {
        IsContentReady = true;
        ContentReadyAt = DateTime.UtcNow;
        ContentReadyById = userId;
    }

    public void UnmarkContentReady()
    {
        IsContentReady = false;
        ContentReadyAt = null;
        ContentReadyById = null;
    }

    // Constructor rỗng bắt buộc để Marten instantiate khi replay stream
    internal Page() { }

    // ── Factory method ──────────────────────────────────────────────────────
    public static Page CreateNew(
        Guid chapterId,
        int pageNumber,
        LayoutFormat layoutFormat,
        int widthPx,
        int heightPx,
        int dpi)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageNumber);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(widthPx);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(heightPx);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dpi);

        var page = new Page();
        page.RaiseEvent(new PageCreatedEvent(
            EventId:      Guid.NewGuid(),
            OccurredAt:   DateTimeOffset.UtcNow,
            PageId:       Guid.NewGuid(),
            ChapterId:    chapterId,
            PageNumber:   pageNumber,
            LayoutFormat: layoutFormat,
            WidthPx:      widthPx,
            HeightPx:     heightPx,
            Dpi:          dpi
        ));
        return page;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // DOMAIN COMMANDS
    // ══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Thêm một Element mới vào Page.
    /// → Raises: ElementAddedEvent (APPEND vào stream, KHÔNG INSERT SQL thông thường)
    /// </summary>
    public void AddElement(
        string elementType,
        double x, double y,
        double width, double height,
        int zIndex,
        Guid addedByUserId,
        string? content = null,
        string? assetId = null,
        Guid? scriptLineId = null,
        Guid? speakerId = null,
        string? sourceLineText = null,
        Guid? elementId = null,
        Guid? panelId = null,
        double rotation = 0,
        Guid? bibleEntryId = null)
    {
        if (string.IsNullOrWhiteSpace(elementType))
            throw new ArgumentException("ElementType không được rỗng.", nameof(elementType));
        if (width <= 0 || height <= 0)
            throw new ArgumentException("Width và Height phải > 0.");

        // BR-05: mỗi ScriptLine chỉ gắn tối đa một element đang hoạt động (element đã xóa mềm nhả dòng)
        if (scriptLineId is { } lineId
            && _elements.Values.Any(e => !e.IsRemoved && e.ScriptLineId == lineId))
            throw new CanvasEditException(DuplicateBindingCode,
                $"{DuplicateBindingCode}: ScriptLine {lineId} đã được gắn vào một element khác trên Page {Id}.");

        if (elementId is { } requested && (requested == Guid.Empty || _elements.ContainsKey(requested)))
            throw new InvalidOperationException($"ElementId {requested} không hợp lệ hoặc đã tồn tại trên Page {Id}.");

        RaiseEvent(new ElementAddedEvent(
            EventId:       Guid.NewGuid(),
            OccurredAt:    DateTimeOffset.UtcNow,
            PageId:        Id,
            ElementId:     elementId ?? Guid.NewGuid(),
            ElementType:   elementType,
            ZIndex:        zIndex,
            X:             x,
            Y:             y,
            Width:         width,
            Height:        height,
            Content:       content?.Trim(),
            AssetId:       assetId,
            AddedByUserId: addedByUserId,
            ScriptLineId:  scriptLineId,
            SpeakerId:     speakerId,
            RenderedText:  scriptLineId is null ? null : content?.Trim(),
            SourceLineText: sourceLineText,
            PanelId:       panelId,
            Rotation:      rotation == 0 ? null : rotation,
            BibleEntryId:  bibleEntryId
        ));
    }

    /// <summary>
    /// Di chuyển hoặc resize một Element đã tồn tại.
    /// → Raises: ElementMovedEvent (lưu cả vị trí CŨ cho Undo/Diff)
    /// </summary>
    public void MoveElement(
        Guid elementId,
        double newX, double newY,
        double newWidth, double newHeight,
        Guid movedByUserId,
        double? newRotation = null,
        int? newZIndex = null)
    {
        var element = GetActiveElementOrThrow(elementId);

        // Idempotent: không raise event nếu không có gì thay đổi
        if (element.X == newX && element.Y == newY
            && element.Width == newWidth && element.Height == newHeight
            && (newRotation is null || newRotation == element.Rotation)
            && (newZIndex is null || newZIndex == element.ZIndex))
            return;

        RaiseEvent(new ElementMovedEvent(
            EventId:       Guid.NewGuid(),
            OccurredAt:    DateTimeOffset.UtcNow,
            PageId:        Id,
            ElementId:     elementId,
            PreviousX:     element.X,
            PreviousY:     element.Y,
            NewX:          newX,
            NewY:          newY,
            NewWidth:      newWidth,
            NewHeight:     newHeight,
            MovedByUserId: movedByUserId,
            NewRotation:   newRotation,
            NewZIndex:     newZIndex
        ));
    }

    /// <summary>
    /// Xóa mềm (Soft Delete) một Element.
    /// → Raises: ElementRemovedEvent (APPEND vào stream, KHÔNG xóa row nào)
    /// </summary>
    public void RemoveElement(Guid elementId, string reason, Guid removedByUserId)
    {
        GetActiveElementOrThrow(elementId);

        if (string.IsNullOrWhiteSpace(reason))
            reason = "USER_DELETE";

        RaiseEvent(new ElementRemovedEvent(
            EventId:         Guid.NewGuid(),
            OccurredAt:      DateTimeOffset.UtcNow,
            PageId:          Id,
            ElementId:       elementId,
            Reason:          reason,
            RemovedByUserId: removedByUserId
        ));
    }

    public void ReassignElementPanel(Guid elementId, Guid? panelId, Guid reassignedByUserId)
    {
        var element = GetActiveElementOrThrow(elementId);
        if (element.PanelId == panelId) return;

        RaiseEvent(new ElementPanelReassignedEvent(
            Guid.NewGuid(), DateTimeOffset.UtcNow, Id, elementId, panelId, element.PanelId, reassignedByUserId));
    }

    /// <summary>
    /// Sửa chữ / làm mới sau khi Writer sửa thoại / gắn lại sang ScriptLine khác (BR-05).
    /// scriptLineId = null nghĩa là element không gắn dòng nào. Giữ unique: một dòng chỉ gắn một element đang hoạt động.
    /// → Raises: ElementTextUpdatedEvent
    /// </summary>
    public void UpdateElementText(
        Guid elementId, string? content, Guid updatedByUserId,
        Guid? scriptLineId = null, Guid? speakerId = null, string? sourceLineText = null)
    {
        var element = GetActiveElementOrThrow(elementId);

        if (scriptLineId is { } lineId)
        {
            if (!TextElementTypes.Contains(element.ElementType))
                throw new InvalidOperationException($"Element loại {element.ElementType} không gắn được ScriptLine.");
            if (_elements.Values.Any(e => !e.IsRemoved && e.ElementId != elementId && e.ScriptLineId == lineId))
                throw new CanvasEditException(DuplicateBindingCode,
                    $"{DuplicateBindingCode}: ScriptLine {lineId} đã được gắn vào một element khác trên Page {Id}.");
        }

        RaiseEvent(new ElementTextUpdatedEvent(
            EventId:              Guid.NewGuid(),
            OccurredAt:           DateTimeOffset.UtcNow,
            PageId:               Id,
            ElementId:            elementId,
            Content:              content?.Trim(),
            ScriptLineId:         scriptLineId,
            SpeakerId:            speakerId,
            SourceLineText:       sourceLineText,
            PreviousContent:      element.Content,
            PreviousScriptLineId: element.ScriptLineId,
            UpdatedByUserId:      updatedByUserId));
    }

    /// <summary>
    /// BR-34: Cập nhật bản dịch của bóng thoại cho một ngôn ngữ phát hành.
    /// → Raises: ElementTranslationUpdatedEvent
    /// </summary>
    public void UpdateElementTranslation(
        Guid elementId, string languageCode, string? text, Guid updatedByUserId)
    {
        var element = GetActiveElementOrThrow(elementId);
        if (!TextElementTypes.Contains(element.ElementType))
            throw new InvalidOperationException($"Element loại {element.ElementType} không thể chứa bản dịch.");

        var lang = Enums.ContentLanguages.Normalize(languageCode)
            ?? throw new ArgumentException($"Mã ngôn ngữ '{languageCode}' không hợp lệ.", nameof(languageCode));

        element.Texts.TryGetValue(lang, out var prevText);

        RaiseEvent(new ElementTranslationUpdatedEvent(
            EventId:         Guid.NewGuid(),
            OccurredAt:      DateTimeOffset.UtcNow,
            PageId:          Id,
            ElementId:       elementId,
            LanguageCode:    lang,
            Text:            text?.Trim(),
            PreviousText:    prevText,
            UpdatedByUserId: updatedByUserId));
    }

    // ── BR-34: lớp bóng của ấn bản dịch (rẽ nhánh từ bản gốc) ──────────────────

    /// <summary>Bóng đang hoạt động trên lớp bản dịch <paramref name="languageCode"/> (rỗng nếu chưa rẽ nhánh).</summary>
    public IReadOnlyList<ElementState> ActiveTranslationLayer(string languageCode) =>
        _translationLayers.TryGetValue(languageCode, out var layer)
            ? layer.Values.Where(e => !e.IsRemoved).ToList()
            : [];

    /// <summary>
    /// Rẽ nhánh lớp bản dịch: chép mọi bóng chữ gốc đang hoạt động sang lớp <paramref name="languageCode"/> làm điểm bắt đầu
    /// (giữ vị trí, kiểu, chữ dịch cũ trong <see cref="ElementState.Texts"/> nếu có). Lớp đã có thì không làm gì. Trả số bóng đã chép.
    /// </summary>
    public int BranchTranslationLayer(string languageCode, Guid userId)
    {
        var lang = TranslationLanguageOrThrow(languageCode);
        if (_translationLayers.ContainsKey(lang)) return 0;

        var sources = _elements.Values
            .Where(e => !e.IsRemoved && TextElementTypes.Contains(e.ElementType))
            .OrderBy(e => e.ZIndex).ToList();
        foreach (var e in sources)
        {
            e.Texts.TryGetValue(lang, out var legacy);
            RaiseEvent(new TranslationElementUpsertedEvent(
                Guid.NewGuid(), DateTimeOffset.UtcNow, Id, lang, Guid.NewGuid(), e.ElementId, e.ElementType, e.ZIndex,
                e.X, e.Y, e.Width, e.Height, e.Rotation, string.IsNullOrWhiteSpace(legacy) ? null : legacy.Trim(),
                e.Style?.ForLanguage(lang), e.PanelId, e.ScriptLineId, e.RenderedText ?? e.Content, null, userId));
        }
        return sources.Count;
    }

    /// <summary>
    /// Thêm (<paramref name="elementId"/> null) hoặc sửa toàn bộ trạng thái một bóng trên lớp bản dịch. Xác nhận tràn chữ (BR-20)
    /// giữ nguyên khi chữ, cỡ hộp và kiểu không đổi; đổi thì mất hiệu lực trừ khi gửi lý do mới. Trả id bóng.
    /// </summary>
    public const int MaxGlossLength = 40;

    public Guid UpsertTranslationElement(
        string languageCode, Guid? elementId, string elementType,
        double x, double y, double width, double height, double rotation, int zIndex,
        string? text, TextStyle? style, string? overflowAckReason, Guid userId,
        TranslationDisposition? disposition = null, string? dispositionReason = null,
        TranslationProvider? providerUsed = null, bool? isFallbackUsed = null, bool? isHumanEdited = null,
        string? gloss = null, double? glossX = null, double? glossY = null)
    {
        var lang = TranslationLanguageOrThrow(languageCode);
        if (width <= 0 || height <= 0)
            throw new ArgumentException("Width và Height phải > 0.");

        ElementState? current = null;
        ElementState? source = null;
        if (elementId is { } id)
        {
            current = FindTranslationElement(lang, id);
            // Bóng gốc thêm sau khi rẽ nhánh chưa có trên lớp dịch: lần ghi đầu theo id bóng gốc tạo bóng dịch gắn nguồn.
            source = current is null ? UntranslatedSourceElement(lang, id) : null;
            elementType = (current ?? source
                ?? throw new InvalidOperationException($"Bóng {id} không tồn tại trên lớp bản dịch [{lang}] của Page {Id}."))
                .ElementType; // loại bóng cố định sau khi tạo
        }
        else if (!TextElementTypes.Contains(elementType))
        {
            throw new InvalidOperationException($"Element loại {elementType} không phải bóng chữ.");
        }

        var newText = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        var sourceId = current?.SourceElementId ?? source?.ElementId;
        var sourceText = current is not null ? current.SourceText : source?.RenderedText ?? source?.Content;
        if (providerUsed is not null && sourceId is { } originalId && _elements.TryGetValue(originalId, out var original))
            sourceText = original.RenderedText ?? original.Content;
        var preserveDisposition = disposition is null && current is not null && newText == current.Content;
        var effectiveDisposition = disposition ?? (preserveDisposition ? current!.EffectiveDisposition
            : newText is null ? TranslationDisposition.Pending : TranslationDisposition.Translated);
        if (!Enum.IsDefined(effectiveDisposition))
            throw new ArgumentException("Trạng thái xử lý bản dịch không hợp lệ.", nameof(disposition));
        var reason = preserveDisposition ? current!.DispositionReason : dispositionReason?.Trim();
        if (effectiveDisposition is TranslationDisposition.KeepOriginal or TranslationDisposition.NotApplicable)
        {
            if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
                throw new ArgumentException("Cần lý do từ 1 đến 500 ký tự khi giữ nguyên hoặc bỏ qua bóng.", nameof(dispositionReason));
            if (effectiveDisposition == TranslationDisposition.KeepOriginal
                && (sourceId is null || string.IsNullOrWhiteSpace(sourceText)))
                throw new ArgumentException("Chỉ giữ nguyên được bóng có chữ gốc.", nameof(disposition));
            newText = effectiveDisposition == TranslationDisposition.KeepOriginal ? sourceText : null;
        }
        else
        {
            reason = null;
            if (effectiveDisposition == TranslationDisposition.Translated && newText is null)
                throw new ArgumentException("Bóng đã dịch phải có chữ.", nameof(text));
        }
        // Gloss null = giữ chú thích cũ (kể cả vị trí); chuỗi rỗng = xoá. Chỉ SFX giữ gốc mới có chú thích.
        var newGloss = gloss is null ? current?.Gloss : string.IsNullOrWhiteSpace(gloss) ? null : gloss.Trim();
        var newGlossX = gloss is null ? current?.GlossX : glossX;
        var newGlossY = gloss is null ? current?.GlossY : glossY;
        if (effectiveDisposition != TranslationDisposition.KeepOriginal)
        {
            if (gloss is not null && newGloss is not null)
                throw new ArgumentException("Chỉ SFX giữ gốc mới có chú thích (Gloss).", nameof(gloss));
            newGloss = null;
        }
        if (newGloss is not null && !elementType.Contains("SOUND", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Chú thích (Gloss) chỉ dùng cho SFX.", nameof(gloss));
        if (newGloss is { Length: > MaxGlossLength })
            throw new ArgumentException($"Chú thích SFX tối đa {MaxGlossLength} ký tự.", nameof(gloss));
        if (newGloss is null) newGlossX = newGlossY = null;
        // Kiểu chép từ bóng gốc có thể dùng font không viết được ngôn ngữ dịch (vd. Mali cho ja): đổi sang font viết được.
        var newStyle = style?.ForLanguage(lang).Validated(lang);
        var effectiveProvider = providerUsed ?? current?.ProviderUsed;
        var effectiveFallback = isFallbackUsed ?? current?.IsFallbackUsed;
        var humanEdited = isHumanEdited ?? (newText == current?.Content ? current?.IsHumanEdited : true);
        var ack = string.IsNullOrWhiteSpace(overflowAckReason) ? null : overflowAckReason.Trim();
        if (ack is null && current is not null && current.Content == newText && current.Style == newStyle
            && current.Width == width && current.Height == height)
            ack = current.OverflowAckReason;

        if (current is not null && current.X == x && current.Y == y && current.Width == width && current.Height == height
            && current.Rotation == rotation && current.ZIndex == zIndex && current.Content == newText
            && current.Style == newStyle && current.OverflowAckReason == ack
            && current.EffectiveDisposition == effectiveDisposition && current.DispositionReason == reason
            && current.SourceText == sourceText && current.ProviderUsed == effectiveProvider
            && current.IsFallbackUsed == effectiveFallback && current.IsHumanEdited == humanEdited
            && current.Gloss == newGloss && current.GlossX == newGlossX && current.GlossY == newGlossY)
            return current.ElementId;

        var targetId = current?.ElementId ?? Guid.NewGuid();
        RaiseEvent(new TranslationElementUpsertedEvent(
            Guid.NewGuid(), DateTimeOffset.UtcNow, Id, lang, targetId, sourceId,
            elementType, zIndex, x, y, width, height, rotation, newText, newStyle,
            current?.PanelId ?? source?.PanelId, current?.ScriptLineId ?? source?.ScriptLineId,
            sourceText, ack, userId, effectiveDisposition, reason, effectiveProvider, effectiveFallback, humanEdited,
            newGloss, newGlossX, newGlossY));
        return targetId;
    }

    /// <summary>Xóa mềm một bóng khỏi lớp bản dịch.</summary>
    public void RemoveTranslationElement(string languageCode, Guid elementId, Guid userId)
    {
        var lang = TranslationLanguageOrThrow(languageCode);
        var current = FindTranslationElement(lang, elementId)
            ?? throw new InvalidOperationException($"Bóng {elementId} không tồn tại trên lớp bản dịch [{lang}] của Page {Id}.");
        RaiseEvent(new TranslationElementRemovedEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, Id, lang, current.ElementId, userId));
    }

    /// <summary>
    /// Bóng còn hiệu lực trên lớp bản dịch theo id bóng dịch, hoặc theo id bóng gốc (khoá của "lớp ảo" mà
    /// màn dịch nhận được khi trang chưa rẽ nhánh lớp dịch).
    /// </summary>
    private ElementState? FindTranslationElement(string languageCode, Guid id)
    {
        if (!_translationLayers.TryGetValue(languageCode, out var layer)) return null;
        if (layer.TryGetValue(id, out var byId) && !byId.IsRemoved) return byId;
        return layer.Values.FirstOrDefault(x => !x.IsRemoved && x.SourceElementId == id);
    }

    private ElementState? UntranslatedSourceElement(string languageCode, Guid sourceElementId) =>
        _translationLayers.ContainsKey(languageCode)
        && _elements.TryGetValue(sourceElementId, out var src) && !src.IsRemoved
        && TextElementTypes.Contains(src.ElementType)
            ? src
            : null;

    /// <summary>BR-11 cho bóng của lớp bản dịch (null = không kiểm).</summary>
    public void EnsureTranslationElementVersion(string languageCode, Guid elementId, int? expectedVersion)
    {
        if (expectedVersion is not { } expected) return;
        if (FindTranslationElement(languageCode, elementId) is not { } element) return;
        if (element.Version != expected)
            throw new InvalidOperationException(
                $"{ElementVersionConflictCode}: Xung đột phiên bản: bóng {elementId} đã được người khác sửa " +
                $"(expected={expected}, actual={element.Version}). Vui lòng tải lại.");
    }

    private static string TranslationLanguageOrThrow(string languageCode) =>
        Enums.ContentLanguages.Normalize(languageCode) is { } lang && !string.IsNullOrWhiteSpace(languageCode)
            ? lang
            : throw new ArgumentException($"Mã ngôn ngữ '{languageCode}' không hợp lệ.", nameof(languageCode));

    /// <summary>BR-20: xác nhận cảnh báo tràn chữ kèm lý do (bắt buộc). → Raises: ElementOverflowAcknowledgedEvent</summary>
    public void AcknowledgeOverflow(Guid elementId, string reason, Guid userId)
    {
        var element = GetActiveElementOrThrow(elementId);
        if (!TextElementTypes.Contains(element.ElementType))
            throw new InvalidOperationException($"Element loại {element.ElementType} không phải element chữ.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("Phải ghi lý do khi xác nhận cảnh báo tràn chữ.", nameof(reason));
        if (reason.Trim().Length > 500)
            throw new ArgumentException("Lý do tối đa 500 ký tự.", nameof(reason));

        RaiseEvent(new ElementOverflowAcknowledgedEvent(
            Guid.NewGuid(), DateTimeOffset.UtcNow, Id, elementId, reason.Trim(), userId));
    }

    /// <summary>Ghi đè thứ tự đọc (≥ 1) hoặc bỏ ghi đè (null). → Raises: ElementReadingOrderSetEvent</summary>
    public void SetReadingOrder(Guid elementId, int? readingOrder, Guid userId)
    {
        var element = GetActiveElementOrThrow(elementId);
        if (!TextElementTypes.Contains(element.ElementType))
            throw new InvalidOperationException($"Element loại {element.ElementType} không phải element chữ.");
        if (readingOrder is < 1)
            throw new ArgumentException("Thứ tự đọc phải ≥ 1.", nameof(readingOrder));
        if (element.ReadingOrder == readingOrder) return;

        RaiseEvent(new ElementReadingOrderSetEvent(
            Guid.NewGuid(), DateTimeOffset.UtcNow, Id, elementId, readingOrder, element.ReadingOrder, userId));
    }

    /// <summary>Đổi kiểu chữ (null = về mặc định). → Raises: ElementStyleUpdatedEvent</summary>
    public void UpdateElementStyle(Guid elementId, TextStyle? style, Guid userId)
    {
        var element = GetActiveElementOrThrow(elementId);
        if (!TextElementTypes.Contains(element.ElementType))
            throw new InvalidOperationException($"Element loại {element.ElementType} không phải element chữ.");
        var validated = style?.Validated(Enums.ContentLanguages.Original);
        if (element.Style == validated) return;

        RaiseEvent(new ElementStyleUpdatedEvent(
            Guid.NewGuid(), DateTimeOffset.UtcNow, Id, elementId, validated, element.Style, userId));
    }

    /// <summary>
    /// CF4 4.3 / US-12 (BR-01, BR-08): đưa canvas về trạng thái của <paramref name="target"/> (Page dựng lại tới version cũ)
    /// bằng event mới; không xoá event nào. Element đang có mà bản cũ không có → xoá mềm; element khác bản cũ → ElementRestoredEvent.
    /// Xoá trước rồi mới dựng lại nên ràng buộc một ScriptLine – một element (BR-05) giữ như ở bản cũ. Trả số thay đổi.
    /// </summary>
    public int RestoreTo(Page target, Guid restoredByUserId)
    {
        if (target.Id != Id)
            throw new InvalidOperationException("Bản cần khôi phục không thuộc Page này.");
        if (target.Version < 1 || target.Version >= Version)
            throw new InvalidOperationException($"Chỉ khôi phục được về version cũ hơn version hiện tại ({Version}).");
        if (target.IsDeleted)
            throw new InvalidOperationException($"Page đã bị xoá ở version {target.Version}, không khôi phục về bản đó được.");

        var before = UncommittedEvents.Count;
        UpdateCanvasSettings(target.WidthPx, target.HeightPx, target.Dpi, target.LayoutFormat);

        var keep = target.Elements.Values.Where(e => !e.IsRemoved).ToDictionary(e => e.ElementId);
        foreach (var current in _elements.Values.Where(e => !e.IsRemoved && !keep.ContainsKey(e.ElementId)).ToList())
            RemoveElement(current.ElementId, $"RESTORE_TO_VERSION_{target.Version}", restoredByUserId);

        foreach (var old in keep.Values)
        {
            if (_elements.TryGetValue(old.ElementId, out var current) && !current.IsRemoved && SameState(current, old))
                continue;
            RaiseEvent(new ElementRestoredEvent(
                Guid.NewGuid(), DateTimeOffset.UtcNow, Id, old.ElementId, target.Version,
                old.ElementType, old.ZIndex, old.X, old.Y, old.Width, old.Height, old.Rotation,
                old.Content, old.AssetId, old.PanelId, old.BibleEntryId,
                old.ScriptLineId, old.SpeakerId, old.RenderedText, old.SourceLineText,
                old.OverflowAckReason, old.ReadingOrder, old.Style, restoredByUserId));
        }

        return UncommittedEvents.Count - before;
    }

    /// <summary>Hai trạng thái element giống nhau (bỏ qua version và cờ xoá).</summary>
    public static bool SameState(ElementState a, ElementState b) =>
        a.ElementType == b.ElementType && a.ZIndex == b.ZIndex
        && a.X == b.X && a.Y == b.Y && a.Width == b.Width && a.Height == b.Height && a.Rotation == b.Rotation
        && a.Content == b.Content && a.AssetId == b.AssetId && a.PanelId == b.PanelId && a.BibleEntryId == b.BibleEntryId
        && a.ScriptLineId == b.ScriptLineId && a.SpeakerId == b.SpeakerId
        && a.RenderedText == b.RenderedText && a.SourceLineText == b.SourceLineText
        && a.OverflowAckReason == b.OverflowAckReason && a.ReadingOrder == b.ReadingOrder && a.Style == b.Style
        && DictionariesEqual(a.Texts, b.Texts);

    private static bool DictionariesEqual(Dictionary<string, string>? a, Dictionary<string, string>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null) return (a?.Count ?? 0) == 0 && (b?.Count ?? 0) == 0;
        if (a.Count != b.Count) return false;
        foreach (var (k, v) in a)
        {
            if (!b.TryGetValue(k, out var bv) || bv != v) return false;
        }
        return true;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // APPLY — Rebuild state từ events (pure, không có side effects)
    // ══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Dispatcher: Marten gọi method này khi replay toàn bộ event stream.
    /// </summary>
    public override void Apply(IDomainEvent domainEvent)
    {
        switch (domainEvent)
        {
            case PageCreatedEvent e:       Apply(e); break;
            case PageCanvasUpdatedEvent e: Apply(e); break;
            case PageReorderedEvent e:     Apply(e); break;
            case ElementAddedEvent e:      Apply(e); break;
            case ElementMovedEvent e:      Apply(e); break;
            case ElementRemovedEvent e:    Apply(e); break;
            case ElementTextUpdatedEvent e:           Apply(e); break;
            case ElementTranslationUpdatedEvent e:    Apply(e); break;
            case ElementOverflowAcknowledgedEvent e:  Apply(e); break;
            case ElementReadingOrderSetEvent e:       Apply(e); break;
            case ElementStyleUpdatedEvent e:          Apply(e); break;
            case ElementRestoredEvent e:              Apply(e); break;
            case ElementPanelReassignedEvent e:       Apply(e); break;
            case TranslationElementUpsertedEvent e:   Apply(e); break;
            case TranslationElementRemovedEvent e:    Apply(e); break;
            case PageDeletedEvent e:       Apply(e); break;
            // Ignore events không nhận ra (schema evolution / forward compatibility)
        }
    }

    internal void Apply(PageCreatedEvent e)
    {
        Id           = e.PageId;
        ChapterId    = e.ChapterId;
        PageNumber   = e.PageNumber;
        LayoutFormat = e.LayoutFormat;
        WidthPx      = e.WidthPx;
        HeightPx     = e.HeightPx;
        Dpi          = e.Dpi;
    }

    internal void Apply(PageCanvasUpdatedEvent e)
    {
        WidthPx      = e.WidthPx;
        HeightPx     = e.HeightPx;
        Dpi          = e.Dpi;
        LayoutFormat = e.LayoutFormat;
    }

    internal void Apply(PageReorderedEvent e)
    {
        PageNumber = e.NewPageNumber;
    }

    internal void Apply(ElementAddedEvent e)
    {
        _elements[e.ElementId] = new ElementState
        {
            ElementId   = e.ElementId,
            ElementType = e.ElementType,
            ZIndex      = e.ZIndex,
            X           = e.X,
            Y           = e.Y,
            Width       = e.Width,
            Height      = e.Height,
            Content     = e.Content,
            AssetId     = e.AssetId,
            ScriptLineId   = e.ScriptLineId,
            SpeakerId      = e.SpeakerId,
            RenderedText   = e.RenderedText,
            SourceLineText = e.SourceLineText,
            PanelId        = e.PanelId,
            Rotation       = e.Rotation ?? 0,
            BibleEntryId   = e.BibleEntryId,
            IsRemoved   = false,
            Version     = 1
        };
    }

    internal void Apply(ElementMovedEvent e)
    {
        if (!_elements.TryGetValue(e.ElementId, out var element)) return;
        // Đổi kích thước hộp làm xác nhận tràn chữ cũ hết hiệu lực
        if (element.Width != e.NewWidth || element.Height != e.NewHeight) element.OverflowAckReason = null;
        element.X      = e.NewX;
        element.Y      = e.NewY;
        element.Width  = e.NewWidth;
        element.Height = e.NewHeight;
        if (e.NewRotation is { } r) element.Rotation = r;
        if (e.NewZIndex is { } z) element.ZIndex = z;
        element.Version++;
    }

    internal void Apply(ElementPanelReassignedEvent e)
    {
        if (!_elements.TryGetValue(e.ElementId, out var element)) return;
        element.PanelId = e.PanelId;
        element.Version++;
    }

    internal void Apply(ElementRemovedEvent e)
    {
        if (!_elements.TryGetValue(e.ElementId, out var element)) return;
        element.IsRemoved = true; // Soft Delete — record vẫn tồn tại trong stream
        element.Version++;
    }

    internal void Apply(ElementTextUpdatedEvent e)
    {
        if (!_elements.TryGetValue(e.ElementId, out var element)) return;
        element.Content           = e.Content;
        element.ScriptLineId      = e.ScriptLineId;
        element.SpeakerId         = e.SpeakerId;
        element.RenderedText      = e.ScriptLineId is null ? null : e.Content;
        element.SourceLineText    = e.SourceLineText;
        element.OverflowAckReason = null; // chữ đổi thì xác nhận cũ hết hiệu lực
        element.Version++;
    }

    internal void Apply(ElementTranslationUpdatedEvent e)
    {
        if (!_elements.TryGetValue(e.ElementId, out var element)) return;
        if (string.IsNullOrWhiteSpace(e.Text))
        {
            element.Texts.Remove(e.LanguageCode);
        }
        else
        {
            element.Texts[e.LanguageCode] = e.Text.Trim();
        }
        element.Version++;
    }

    internal void Apply(TranslationElementUpsertedEvent e)
    {
        if (!_translationLayers.TryGetValue(e.LanguageCode, out var layer))
            _translationLayers[e.LanguageCode] = layer = new Dictionary<Guid, ElementState>();
        var version = layer.TryGetValue(e.ElementId, out var existing) ? existing.Version : 0;
        layer[e.ElementId] = new ElementState
        {
            ElementId         = e.ElementId,
            ElementType       = e.ElementType,
            ZIndex            = e.ZIndex,
            X                 = e.X,
            Y                 = e.Y,
            Width             = e.Width,
            Height            = e.Height,
            Rotation          = e.Rotation,
            Content           = e.Text,
            RenderedText      = e.Text,
            Style             = e.Style,
            PanelId           = e.PanelId,
            ScriptLineId      = e.ScriptLineId,
            SourceElementId   = e.SourceElementId,
            SourceText        = e.SourceText,
            Disposition       = e.Disposition,
            DispositionReason = e.DispositionReason,
            ProviderUsed      = e.ProviderUsed,
            IsFallbackUsed    = e.IsFallbackUsed,
            IsHumanEdited     = e.IsHumanEdited,
            Gloss             = e.Gloss,
            GlossX            = e.GlossX,
            GlossY            = e.GlossY,
            OverflowAckReason = e.OverflowAckReason,
            Version           = version + 1
        };
    }

    internal void Apply(TranslationElementRemovedEvent e)
    {
        if (!_translationLayers.TryGetValue(e.LanguageCode, out var layer) || !layer.TryGetValue(e.ElementId, out var element)) return;
        element.IsRemoved = true;
        element.Version++;
    }

    internal void Apply(ElementOverflowAcknowledgedEvent e)
    {
        if (!_elements.TryGetValue(e.ElementId, out var element)) return;
        element.OverflowAckReason = e.Reason;
        element.Version++;
    }

    internal void Apply(ElementReadingOrderSetEvent e)
    {
        if (!_elements.TryGetValue(e.ElementId, out var element)) return;
        element.ReadingOrder = e.ReadingOrder;
        element.Version++;
    }

    internal void Apply(ElementStyleUpdatedEvent e)
    {
        if (!_elements.TryGetValue(e.ElementId, out var element)) return;
        element.Style = e.Style;
        element.OverflowAckReason = null; // đổi cỡ/font làm chữ vừa hộp khác đi
        element.Version++;
    }

    internal void Apply(ElementRestoredEvent e)
    {
        var version = _elements.TryGetValue(e.ElementId, out var existing) ? existing.Version : 0;
        _elements[e.ElementId] = new ElementState
        {
            ElementId         = e.ElementId,
            ElementType       = e.ElementType,
            ZIndex            = e.ZIndex,
            X                 = e.X,
            Y                 = e.Y,
            Width             = e.Width,
            Height            = e.Height,
            Rotation          = e.Rotation,
            Content           = e.Content,
            AssetId           = e.AssetId,
            PanelId           = e.PanelId,
            BibleEntryId      = e.BibleEntryId,
            ScriptLineId      = e.ScriptLineId,
            SpeakerId         = e.SpeakerId,
            RenderedText      = e.RenderedText,
            SourceLineText    = e.SourceLineText,
            OverflowAckReason = e.OverflowAckReason,
            ReadingOrder      = e.ReadingOrder,
            Style             = e.Style,
            Texts             = existing?.Texts != null ? new Dictionary<string, string>(existing.Texts, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase),
            IsRemoved         = false,
            Version           = version + 1
        };
    }

    internal void Apply(PageDeletedEvent e)
    {
        IsDeleted = true;
        DeletedAt = e.OccurredAt.UtcDateTime;
        DeletedBy = e.DeletedByUserId?.ToString();
    }

    // ── Delete ───────────────────────────────────────────────────────────────
    /// <summary>
    /// Xóa mềm Page.
    /// → Raises: PageDeletedEvent (stream được giữ lại để truy vết lịch sử)
    /// </summary>
    public void Delete(Guid? deletedByUserId)
    {
        if (IsDeleted)
            throw new InvalidOperationException($"Page {Id} đã bị xóa.");

        RaiseEvent(new PageDeletedEvent(
            EventId:         Guid.NewGuid(),
            OccurredAt:      DateTimeOffset.UtcNow,
            PageId:          Id,
            DeletedByUserId: deletedByUserId
        ));
    }

    // ── Canvas settings ──────────────────────────────────────────────────────
    public void UpdateCanvasSettings(int widthPx, int heightPx, int dpi, LayoutFormat layoutFormat)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(widthPx);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(heightPx);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dpi);

        if (WidthPx == widthPx && HeightPx == heightPx && Dpi == dpi && LayoutFormat == layoutFormat)
            return;

        RaiseEvent(new PageCanvasUpdatedEvent(
            EventId:      Guid.NewGuid(),
            OccurredAt:   DateTimeOffset.UtcNow,
            PageId:       Id,
            WidthPx:      widthPx,
            HeightPx:     heightPx,
            Dpi:          dpi,
            LayoutFormat: layoutFormat
        ));
    }

    public void Reorder(int newPageNumber)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(newPageNumber);
        if (PageNumber == newPageNumber) return;

        RaiseEvent(new PageReorderedEvent(
            EventId:       Guid.NewGuid(),
            OccurredAt:    DateTimeOffset.UtcNow,
            PageId:        Id,
            NewPageNumber: newPageNumber
        ));
    }

    // ── Helper ───────────────────────────────────────────────────────────────
    /// <summary>
    /// BR-11: từ chối lệnh nếu element đã bị người khác sửa kể từ lúc client tải (expectedVersion lệch).
    /// expectedVersion = null: không kiểm (client cũ). Sửa element khác trên cùng Page không gây xung đột.
    /// </summary>
    public void EnsureElementVersion(Guid elementId, int? expectedVersion)
    {
        if (expectedVersion is not { } expected) return;
        if (!_elements.TryGetValue(elementId, out var element)) return; // để lệnh chính báo "không tồn tại"
        if (element.Version != expected)
            throw new CanvasEditException(ElementVersionConflictCode,
                $"{ElementVersionConflictCode}: Xung đột phiên bản: element {elementId} đã được người khác sửa " +
                $"(expected={expected}, actual={element.Version}). Vui lòng tải lại element và chọn giữ bản nào.");
    }

    private ElementState GetActiveElementOrThrow(Guid elementId)
    {
        if (!_elements.TryGetValue(elementId, out var element))
            throw new CanvasEditException(MissingElementCode,
                $"Element {elementId} không tồn tại trên Page {Id}.");

        if (element.IsRemoved)
            throw new CanvasEditException(MissingElementCode,
                $"Element {elementId} đã bị xóa và không thể thay đổi.");

        return element;
    }
}
