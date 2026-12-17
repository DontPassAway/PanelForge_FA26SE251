using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Content;

public class Chapter : BaseEntity
{
    public Guid SeriesId { get; private set; }
    public decimal ChapterNumber { get; private set; }
    public string? Title { get; private set; }
    public DateOnly? TargetReleaseDate { get; private set; }
    /// <summary>V1.2: outline của chương (Producer/Writer ghi), đưa vào input Writer Agent.</summary>
    public string? Outline { get; private set; }

    /// <summary>SHA-256 ảnh bìa chương hiện tại (null = chưa có bìa); file lưu theo hash nên không ghi đè bìa cũ.</summary>
    public string? CoverImageSha256 { get; private set; }
    public long VersionVector { get; private set; } = 0;

    /// <summary>PG-2 (spec V3 §14): trần số trang một chương.</summary>
    public const int MaxPageCount = 100;
    public const int DefaultTargetPageCount = 20;
    /// <summary>PG-3: số trang mục tiêu, 1–100, sửa được tới Gate 1. Dùng cho tiến độ viết "x trên y trang" và cảnh báo PG-4.</summary>
    public int TargetPageCount { get; private set; } = DefaultTargetPageCount;

    /// <summary>T1 (spec V3 §7.7): thứ tự trong dòng thời gian truyện, khác số chương khi có hồi tưởng. Null = chưa đặt.</summary>
    public int? InStoryOrder { get; private set; }
    public const int StoryTimeLabelMaxLength = 100;
    /// <summary>T1: nhãn thời gian tự do, vd "Mùa đông năm thứ 3".</summary>
    public string? StoryTimeLabel { get; private set; }
    /// <summary>COL-04: chương nguồn trong Series viết riêng mà chương này được nhập từ đó; null = chương của Studio.</summary>
    public Guid? SourceChapterId { get; private set; }
    /// <summary>xmin, chỉ đọc: token cho các lệnh lớp cốt truyện trên chương. Không phải concurrency token của EF.</summary>
    public uint RowVersion { get; private set; }

    /// <summary>E-02: chương mới là PreProduction (đang viết kịch bản); Gate 1 chuyển sang InProduction.</summary>
    public ChapterStatus Status { get; private set; } = ChapterStatus.PreProduction;
    public DateTime? PublishedAt { get; private set; }

    // REL-11 (D3): lưu trữ thay cho xoá cứng khi chương đã có dữ liệu
    public DateTime? ArchivedAt { get; private set; }
    public Guid? ArchivedById { get; private set; }
    public ChapterStatus? StatusBeforeArchive { get; private set; }

    /// <summary>Producer đã nghiệm thu Gate 3 và kích hoạt bàn giao cho Publisher.</summary>
    public bool IsHandedOff { get; private set; } = false;
    public DateTime? HandedOffAt { get; private set; }
    public Guid? HandedOffById { get; private set; }


    /// <summary>D12: vòng đời kịch bản Draft ↔ InReview → Frozen.</summary>
    public ScriptStatus ScriptStatus { get; private set; } = ScriptStatus.Draft;
    public DateTime? ScriptSubmittedAt { get; private set; }
    public Guid? ScriptSubmittedById { get; private set; }
    /// <summary>Phiên bản kịch bản (ScriptVersion) của lần gửi duyệt gần nhất (giữ cả khi Writer hủy gửi duyệt).</summary>
    public Guid? LastSubmittedVersionId { get; private set; }
    /// <summary>Phiên bản của lần gửi duyệt trước đó, để Editor so sánh thay đổi giữa hai lần gửi.</summary>
    public Guid? PreviousSubmittedVersionId { get; private set; }

    /// <summary>Kịch bản đã đóng băng (= ScriptStatus.Frozen), giữ cột riêng cho các truy vấn cũ.</summary>
    public bool IsScriptFrozen { get; private set; } = false;
    public DateTime? ScriptFrozenAt { get; private set; }
    public Guid? ScriptFrozenById { get; private set; }
    /// <summary>V2.6 (Q26, SCR-41, BIB-14): Phiên bản kịch bản (ScriptVersion) được chốt khi Bắt đầu sản xuất.</summary>
    public Guid? FrozenScriptVersionId { get; private set; }
    // SHA-256 của toàn bộ script-lines lúc đóng băng; null khi chưa đóng băng
    public string? ScriptContentHash { get; private set; }

    public Series Series { get; private set; } = default!;
    public ICollection<ScriptLine> ScriptLines { get; private set; } = [];
    public ICollection<Page> Pages { get; private set; } = [];
    public ICollection<ChapterEdition> Editions { get; private set; } = [];

    private Chapter() { }

    public static Chapter Create(
        Guid seriesId,
        decimal chapterNumber,
        string? title = null,
        DateOnly? targetReleaseDate = null,
        int targetPageCount = DefaultTargetPageCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chapterNumber);
        ValidateTargetPageCount(targetPageCount);

        return new Chapter
        {
            SeriesId = seriesId,
            ChapterNumber = chapterNumber,
            Title = title?.Trim(),
            TargetReleaseDate = targetReleaseDate,
            TargetPageCount = targetPageCount
        };
    }

    /// <summary>COL-04: chép chương sang Series khác (Draft, PreProduction), giữ dấu chương nguồn.</summary>
    public Chapter CopyTo(Guid seriesId)
    {
        var copy = Create(seriesId, ChapterNumber, Title, targetPageCount: TargetPageCount);
        copy.Outline = Outline;
        copy.InStoryOrder = InStoryOrder;
        copy.StoryTimeLabel = StoryTimeLabel;
        copy.SourceChapterId = Id;
        return copy;
    }

    /// <summary>PG-3: đổi số trang mục tiêu, chỉ khi chưa qua Gate 1.</summary>
    public void SetTargetPageCount(int targetPageCount)
    {
        ValidateTargetPageCount(targetPageCount);
        if (targetPageCount == TargetPageCount) return;
        RequireStatus(ChapterStatus.PreProduction, "đổi số trang mục tiêu");
        TargetPageCount = targetPageCount;
    }

    /// <summary>T1: đặt thứ tự và nhãn thời gian trong truyện; nhãn rỗng = bỏ nhãn.</summary>
    public void SetStoryTime(int? inStoryOrder, string? storyTimeLabel)
    {
        storyTimeLabel = string.IsNullOrWhiteSpace(storyTimeLabel) ? null : storyTimeLabel.Trim();
        if (storyTimeLabel?.Length > StoryTimeLabelMaxLength)
            throw new ArgumentException($"Nhãn thời gian tối đa {StoryTimeLabelMaxLength} ký tự.", nameof(storyTimeLabel));
        InStoryOrder = inStoryOrder;
        StoryTimeLabel = storyTimeLabel;
    }

    private static void ValidateTargetPageCount(int targetPageCount)
    {
        if (targetPageCount is < 1 or > MaxPageCount)
            throw new ArgumentOutOfRangeException(nameof(targetPageCount), targetPageCount,
                $"Số trang mục tiêu phải từ 1 đến {MaxPageCount}.");
    }

    /// <summary>PG-2: lỗi khi chương sẽ có quá <see cref="MaxPageCount"/> trang; null nếu hợp lệ.</summary>
    public static string? PageLimitError(int pageCount) =>
        pageCount > MaxPageCount ? $"Chương tối đa {MaxPageCount} trang, không thêm được trang thứ {pageCount}." : null;

    /// <summary>PG-4: cảnh báo mềm khi số trang lệch quá ±20% mục tiêu (mục tiêu 20 → ngoài 16–24); null nếu trong biên.</summary>
    public string? PageCountWarning(int pageCount) =>
        pageCount * 5 < TargetPageCount * 4 || pageCount * 5 > TargetPageCount * 6
            ? $"Chương có {pageCount} trang, mục tiêu {TargetPageCount} trang."
            : null;

    /// <summary>X1 / D3: Producer xoá mọi chương trống chưa qua Gate 1; Writer chỉ xoá chương do mình tạo.</summary>
    public bool CanBeDeletedBy(Guid userId, bool isProducer) => isProducer || CreatedBy == userId.ToString();

    public void UpdateDetails(string? title, DateOnly? targetReleaseDate, string? outline = null)
    {
        Title = title?.Trim();
        TargetReleaseDate = targetReleaseDate;
        if (outline != null) Outline = string.IsNullOrWhiteSpace(outline) ? null : outline.Trim();
    }

    /// <summary>SCR-43 (D9a): chỉ đổi số chương khi còn PreProduction; từ InProduction trở đi số chương khoá cứng.</summary>
    public void Renumber(decimal chapterNumber)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chapterNumber);
        RequireStatus(ChapterStatus.PreProduction, "đổi số chương");
        ChapterNumber = chapterNumber;
    }

    /// <summary>REL-11: ẩn chương khỏi danh sách làm việc; lịch sử, audit và provenance giữ nguyên.</summary>
    public void Archive(Guid userId, DateTime nowUtc)
    {
        if (Status == ChapterStatus.Archived)
            throw new InvalidOperationException("Chương đã được lưu trữ.");
        if (Status == ChapterStatus.HandedOffAndPublished)
            throw new InvalidOperationException("Chương đã phát hành, không lưu trữ được.");
        StatusBeforeArchive = Status;
        Status = ChapterStatus.Archived;
        ArchivedAt = nowUtc;
        ArchivedById = userId;
    }

    /// <summary>REL-11: đưa chương về đúng trạng thái trước khi lưu trữ.</summary>
    public void RestoreFromArchive()
    {
        RequireStatus(ChapterStatus.Archived, "khôi phục");
        Status = StatusBeforeArchive ?? ChapterStatus.PreProduction;
        StatusBeforeArchive = null;
        ArchivedAt = null;
        ArchivedById = null;
    }

    /// <summary>Producer/Writer ghi outline chương; chuỗi rỗng = xoá.</summary>
    public void SetOutline(string? outline) => Outline = string.IsNullOrWhiteSpace(outline) ? null : outline.Trim();

    public void IncrementVersion() => VersionVector++;

    public void SetCover(string? sha256) => CoverImageSha256 = sha256;

    /// <summary>Chương còn sửa được nội dung (chưa Approved/Locked/Published).</summary>
    public bool IsContentEditable => Status is ChapterStatus.PreProduction or ChapterStatus.InProduction;

    /// <summary>
    /// Lý do kịch bản đang khoá sửa; chỉ Frozen khoá. Lưu = commit, Nộp = push: khi InReview Editor đọc bản đã nộp
    /// (<see cref="LastSubmittedVersionId"/>) nên Writer vẫn sửa và lưu tiếp, tới lần nộp sau mới đổi bản Editor thấy.
    /// </summary>
    public string? ScriptLockReason => ScriptStatus switch
    {
        ScriptStatus.Frozen => "Kịch bản đã được chốt để sản xuất hình ảnh.",
        _ => null
    };

    /// <summary>D12: Writer nộp (push) kịch bản: Draft → InReview, hoặc nộp lại khi đang InReview để Editor thấy bản mới.</summary>
    public void SubmitScript(Guid writerUserId, Guid? scriptVersionId = null)
    {
        RequireEditable("gửi duyệt kịch bản");
        if (ScriptStatus == ScriptStatus.Frozen)
            throw new InvalidOperationException("Kịch bản đã được chốt để sản xuất, không gửi duyệt lại được.");
        ScriptStatus = ScriptStatus.InReview;
        ScriptSubmittedAt = DateTime.UtcNow;
        ScriptSubmittedById = writerUserId;
        // Chụp phiên bản đã gửi; lần gửi trước lùi xuống để so sánh (bỏ qua khi gửi lại đúng bản cũ)
        if (scriptVersionId is { } rev && rev != LastSubmittedVersionId)
        {
            PreviousSubmittedVersionId = LastSubmittedVersionId;
            LastSubmittedVersionId = rev;
        }
        IncrementVersion();
    }

    /// <summary>D12: chỉ Writer rút kịch bản về sửa (InReview → Draft).</summary>
    public void RecallScript(Guid writerUserId)
    {
        RequireEditable("rút kịch bản về sửa");
        RequireScriptStatus(ScriptStatus.InReview, "rút về sửa");
        ScriptStatus = ScriptStatus.Draft;
        ScriptSubmittedAt = null;
        ScriptSubmittedById = null;
        IncrementVersion();
    }

    /// <summary>
    /// D12 / Gate 1: Producer bấm Start Production (InReview → Frozen). Chương PreProduction chuyển sang InProduction.
    /// </summary>
    public void StartProduction(Guid producerUserId, string? scriptContentHash, Guid? frozenScriptVersionId = null)
    {
        RequireStatus(ChapterStatus.PreProduction, "bắt đầu sản xuất");
        RequireScriptStatus(ScriptStatus.InReview, "bắt đầu sản xuất");
        ScriptStatus = ScriptStatus.Frozen;
        IsScriptFrozen = true;
        ScriptFrozenAt = DateTime.UtcNow;
        ScriptFrozenById = producerUserId;
        FrozenScriptVersionId = frozenScriptVersionId ?? LastSubmittedVersionId;
        ScriptContentHash = scriptContentHash;
        Status = ChapterStatus.InProduction;
        IncrementVersion();
    }

    /// <summary>Producer duyệt bản hoàn chỉnh (InProduction → ChapterApproved), sẵn sàng bàn giao cho Publisher.</summary>
    public void Approve()
    {
        RequireStatus(ChapterStatus.InProduction, "duyệt");
        Status = ChapterStatus.ChapterApproved;
        IsHandedOff = false;
        HandedOffAt = null;
        HandedOffById = null;
        IncrementVersion();
    }

    /// <summary>Producer kích hoạt bàn giao chương đã nghiệm thu cho Publisher phát hành.</summary>
    public void HandOff(Guid producerUserId)
    {
        RequireStatus(ChapterStatus.ChapterApproved, "bàn giao");
        IsHandedOff = true;
        HandedOffAt = DateTime.UtcNow;
        HandedOffById = producerUserId;
        IncrementVersion();
    }

    /// <summary>Publisher trả lại chương đã bàn giao, chưa phát hành (trả lại ấn bản gốc).</summary>
    public void RevokeHandOff()
    {
        RequireStatus(ChapterStatus.ChapterApproved, "trả lại");
        IsHandedOff = false;
        HandedOffAt = null;
        HandedOffById = null;
        IncrementVersion();
    }

    /// <summary>Mở lại để sản xuất (ChapterApproved → InProduction). Chương đã HandedOffAndPublished là bản cuối nên không mở lại.</summary>
    public void Reopen()
    {
        RequireStatus(ChapterStatus.ChapterApproved, "mở lại");
        Status = ChapterStatus.InProduction;
        IsHandedOff = false;
        HandedOffAt = null;
        HandedOffById = null;
        IncrementVersion();
    }

    /// <summary>Publisher duyệt xuất bản (ChapterApproved → HandedOffAndPublished sau khi bàn giao). <paramref name="publishAt"/> ở tương lai = lên lịch; Reader chỉ thấy từ lúc đó.</summary>
    public void Publish(DateTime publishAt)
    {
        RequireStatus(ChapterStatus.ChapterApproved, "phát hành");
        if (!IsHandedOff)
            throw new InvalidOperationException("Chương chưa được Producer bàn giao cho Publisher.");
        Status = ChapterStatus.HandedOffAndPublished;
        PublishedAt = publishAt;
        IncrementVersion();
    }

    /// <summary>Reader chỉ thấy chương HandedOffAndPublished đã đến giờ phát hành.</summary>
    public bool IsVisibleToReaders(DateTime utcNow) => Status == ChapterStatus.HandedOffAndPublished && PublishedAt <= utcNow;

    private void RequireStatus(ChapterStatus expected, string action)
    {
        if (Status != expected)
            throw new InvalidOperationException($"Chỉ {action} được chương ở trạng thái {expected}, hiện là {Status}.");
    }

    private void RequireEditable(string action)
    {
        if (!IsContentEditable)
            throw new InvalidOperationException($"Không thể {action}: chương đang ở trạng thái {Status}.");
    }

    private void RequireScriptStatus(ScriptStatus expected, string action)
    {
        if (ScriptStatus != expected)
            throw new InvalidOperationException($"Chỉ {action} được kịch bản ở trạng thái {expected}, hiện là {ScriptStatus}.");
    }
}
