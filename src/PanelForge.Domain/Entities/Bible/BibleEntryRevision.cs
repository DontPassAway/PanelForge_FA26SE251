using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Bible;

/// <summary>
/// Lưu trữ lịch sử phiên bản bất biến (append-only provenance) của từng mục trong Series Bible.
/// Đảm bảo tính toàn vẹn (Integrity of the Revision Record) và truy vết nguồn gốc (Full Revision Provenance).
/// </summary>
public class BibleEntryRevision : BaseEntity
{
    /// <summary>Concurrency token ánh xạ cột hệ thống <c>xmin</c> của PostgreSQL (BR-11): hai lần ghi chồng nhau → 409.</summary>
    public uint RowVersion { get; private set; }

    public Guid BibleEntryId { get; private set; }
    public int VersionNumber { get; private set; }
    public string Summary { get; private set; } = default!;
    public string SnapshotJson { get; private set; } = "{}";
    public Guid? AuthorId { get; private set; }
    public string ContentHash { get; private set; } = default!;
    public Guid? AssociatedChapterId { get; private set; }

    /// <summary>Tên biến thể tạo hình do người dùng đặt, vd. "Mặc định", "Lúc nhỏ", "Trưởng thành". Không phải số phiên bản.</summary>
    public string StageName { get; private set; } = "Mặc định";

    public bool IsInitialVersion { get; private set; } = false;

    /// <summary>V2.5: Provenance của Artist vẽ bản thiết kế/Model Sheet (P0 1.10 & 1.11).</summary>
    public Guid? ArtistUserId { get; private set; }

    /// <summary>V2.5: Vòng đời kiểm duyệt cho Series Bible (V2.6: Draft -> ConceptSubmitted -> CanonLocked, hoặc ReworkRequired).</summary>
    public BibleRevisionStatus ReviewStatus { get; private set; } = BibleRevisionStatus.Draft;

    /// <summary>V2.5: Nhận xét/yêu cầu sửa của Writer, Editor hoặc Producer khi chuyển sang trạng thái ReworkRequired.</summary>
    public string? ReworkFeedback { get; private set; }
    public int ReworkRound { get; private set; }

    /// <summary>
    /// Ảnh Concept hiện hành của phiên bản (ảnh của sự kiện ConceptSubmitted mới nhất). Là trạng thái chiếu từ Events,
    /// không thuộc nội dung đã băm: nộp/nộp lại Concept không đổi SnapshotJson/ContentHash và không tăng VersionNumber.
    /// </summary>
    public string? ConceptImageUrl { get; private set; }

    /// <summary>V2.6 (Q20): ID của sự kiện ConceptSubmitted đang nộp mới nhất.</summary>
    public Guid? CurrentConceptEventId { get; private set; }
    public BibleRevisionEvent? CurrentConceptEvent { get; private set; }

    public const int MaxVisualDnaChars = 500;

    /// <summary>
    /// TASK-452: mô tả ngoại hình (tiếng Anh) do Vision rút từ ảnh Concept hiện hành, để ghép vào prompt sinh ảnh. Là metadata suy ra
    /// từ ảnh, không thuộc nội dung đã băm; null = chưa rút hoặc rút lỗi (prompt dùng Description).
    /// </summary>
    public string? VisualDna { get; private set; }

    /// <summary>Sự kiện ConceptSubmitted đã được đem đi rút (kể cả rút lỗi). Khác <see cref="CurrentConceptEventId"/> = còn chờ rút.</summary>
    public Guid? VisualDnaConceptEventId { get; private set; }

    /// <summary>Soft endorsement (non-blocking) của Writer cho phiên bản Concept hiện hành.</summary>
    public Guid? WriterEndorsedByUserId { get; private set; }
    public DateTime? WriterEndorsedAt { get; private set; }
    public int? WriterEndorsedConceptVersion { get; private set; }

    /// <summary>Người vẽ Editor giao riêng cho thời kỳ này; ưu tiên hơn người giao cho cả mục (BibleEntry).</summary>
    public Guid? AssignedArtistUserId { get; private set; }
    public Guid? AssignedById { get; private set; }
    public DateTime? AssignedAt { get; private set; }
    public DateOnly? AssignmentDueDate { get; private set; }

    public int? CurrentConceptVersionNumber =>
        CurrentConceptEventId.HasValue
            ? Events.FirstOrDefault(e => e.Id == CurrentConceptEventId.Value)?.ConceptVersionNumber
            : null;

    public bool IsWriterEndorsedForCurrentConcept =>
        WriterEndorsedAt.HasValue
        && WriterEndorsedConceptVersion.HasValue
        && CurrentConceptVersionNumber.HasValue
        && WriterEndorsedConceptVersion.Value == CurrentConceptVersionNumber.Value;

    /// <summary>Dòng thời gian duyệt append-only của phiên bản này.</summary>
    public ICollection<BibleRevisionEvent> Events { get; private set; } = [];

    /// <summary>Đã qua ít nhất một bước kiểm duyệt (ngoài sự kiện Created): xoá đi sẽ mất provenance.</summary>
    public bool HasReviewHistory => Events.Any(e => e.Type is not (
        BibleRevisionEventType.Created or BibleRevisionEventType.DraftOverwritten or BibleRevisionEventType.DesignStarted));

    /// <summary>Editor đã xác nhận và khoá revision này làm Canon tham chiếu. Chỉ thêm metadata, nội dung vẫn bất biến; không có thao tác mở khoá.</summary>
    public DateTime? LockedAt { get; private set; }
    public Guid? LockedById { get; private set; }
    public bool IsLocked => ReviewStatus == BibleRevisionStatus.CanonLocked;

    public BibleEntry BibleEntry { get; internal set; } = default!;

    private BibleEntryRevision() { }

    public void Lock(Guid userId)
    {
        if (IsLocked) throw new InvalidOperationException("Thiết kế này đã khoá Canon.");
        LockedAt = DateTime.UtcNow;
        LockedById = userId;
        ReviewStatus = BibleRevisionStatus.CanonLocked;
        var currentEvt = CurrentConceptEventId.HasValue ? Events.FirstOrDefault(e => e.Id == CurrentConceptEventId.Value) : null;
        Events.Add(BibleRevisionEvent.Create(
            Id,
            BibleRevisionEventType.Locked,
            userId,
            imageUrl: ConceptImageUrl,
            conceptVersionNumber: currentEvt?.ConceptVersionNumber,
            assetSha256: currentEvt?.AssetSha256));
    }

    /// <summary>
    /// V2.6 (Q20): Editor xác nhận = khoá Canon. Chỉ từ ConceptSubmitted, conceptEventId phải là phiên bản đang nộp.
    /// Editor phải khác Artist đã nộp phiên bản đó (BR-06), trừ khi Series bật AllowSoloCreatorReview.
    /// </summary>
    public void ConfirmCanon(Guid editorId, Guid conceptEventId, bool allowSoloCreatorReview = false)
    {
        if (IsLocked) throw new InvalidOperationException("Thiết kế này đã khoá Canon.");
        if (ReviewStatus != BibleRevisionStatus.ConceptSubmitted)
            throw new InvalidOperationException(ReviewStatus switch
            {
                BibleRevisionStatus.ReworkRequired => "Đang chờ Artist vẽ lại; chỉ xác nhận được sau khi Artist nộp lại Concept.",
                _ => "Artist chưa nộp Concept cho phiên bản này."
            });

        if (!CurrentConceptEventId.HasValue || CurrentConceptEventId.Value != conceptEventId)
            throw new InvalidOperationException("Phiên bản concept xác nhận không phải phiên bản đang nộp.");

        var currentEvt = Events.FirstOrDefault(e => e.Id == conceptEventId);
        var isSelfApproval = (currentEvt?.ActorId.HasValue == true && currentEvt.ActorId.Value == editorId)
            || (ArtistUserId.HasValue && ArtistUserId.Value == editorId);
        if (isSelfApproval && !allowSoloCreatorReview)
        {
            throw new UnauthorizedAccessException("Editor không thể tự xác nhận bản vẽ do chính mình nộp.");
        }

        LockedAt = DateTime.UtcNow;
        LockedById = editorId;
        ReviewStatus = BibleRevisionStatus.CanonLocked;
        Events.Add(BibleRevisionEvent.Create(
            Id,
            BibleRevisionEventType.Locked,
            editorId,
            imageUrl: ConceptImageUrl,
            conceptVersionNumber: currentEvt?.ConceptVersionNumber,
            assetSha256: currentEvt?.AssetSha256));
    }

    public void ClearWriterEndorsement()
    {
        WriterEndorsedByUserId = null;
        WriterEndorsedAt = null;
        WriterEndorsedConceptVersion = null;
    }

    /// <summary>
    /// Soft endorsement (non-blocking) của Writer cho phiên bản ConceptSubmitted hiện tại.
    /// </summary>
    public void SetWriterEndorsement(Guid writerId, bool? endorse = null)
    {
        if (IsLocked)
            throw new InvalidOperationException("Thiết kế này đã khoá Canon.");
        if (ReviewStatus != BibleRevisionStatus.ConceptSubmitted)
            throw new InvalidOperationException("Chỉ xác nhận tạo hình được khi phiên bản đang ở trạng thái ConceptSubmitted.");

        var currentEvt = CurrentConceptEventId.HasValue
            ? Events.FirstOrDefault(e => e.Id == CurrentConceptEventId.Value)
            : null;
        if (currentEvt is null || !currentEvt.ConceptVersionNumber.HasValue)
            throw new InvalidOperationException("Revision chưa có bản vẽ Concept đang nộp.");

        var currentVersion = currentEvt.ConceptVersionNumber.Value;
        var shouldEndorse = endorse ?? !IsWriterEndorsedForCurrentConcept;

        if (!shouldEndorse)
        {
            ClearWriterEndorsement();
            return;
        }

        if (IsWriterEndorsedForCurrentConcept && WriterEndorsedByUserId == writerId)
        {
            return;
        }

        WriterEndorsedByUserId = writerId;
        WriterEndorsedAt = DateTime.UtcNow;
        WriterEndorsedConceptVersion = currentVersion;
        Events.Add(BibleRevisionEvent.Create(
            Id,
            BibleRevisionEventType.Endorsed,
            writerId,
            comment: $"Writer xác nhận tạo hình v{currentVersion}",
            imageUrl: ConceptImageUrl,
            conceptVersionNumber: currentVersion,
            assetSha256: currentEvt.AssetSha256));
    }

    /// <summary>
    /// Artist nộp bản vẽ Concept (v1, v2, ...). Trạng thái chuyển thành ConceptSubmitted, tăng ConceptVersionNumber.
    /// Cho phép nộp từ Draft, ReworkRequired hoặc ConceptSubmitted (nộp đè phiên bản mới khi chưa duyệt).
    /// Luôn xoá soft endorsement cũ để không áp dụng nhầm sang bản vẽ mới.
    /// </summary>
    public void SubmitConcept(Guid artistId, string imageUrl, string? note, string? assetSha256 = null)
    {
        if (IsLocked) throw new InvalidOperationException("Thiết kế này đã khoá Canon nên không sửa được. Muốn đổi, Writer tạo thời kỳ mới.");
        ArgumentException.ThrowIfNullOrWhiteSpace(imageUrl);
        ArtistUserId = artistId;
        ConceptImageUrl = imageUrl.Trim();
        ReviewStatus = BibleRevisionStatus.ConceptSubmitted;
        ReworkFeedback = null;
        ClearWriterEndorsement();

        var nextVersion = (Events
            .Where(e => e.Type == BibleRevisionEventType.ConceptSubmitted && e.ConceptVersionNumber.HasValue)
            .Select(e => e.ConceptVersionNumber!.Value)
            .DefaultIfEmpty(0)
            .Max()) + 1;

        var ev = BibleRevisionEvent.Create(
            Id,
            BibleRevisionEventType.ConceptSubmitted,
            artistId,
            note,
            ConceptImageUrl,
            conceptVersionNumber: nextVersion,
            assetSha256: assetSha256);

        CurrentConceptEventId = ev.Id;
        VisualDna = null; // của ảnh cũ
        Events.Add(ev);
    }

    /// <summary>Nhận việc rút Visual DNA cho ảnh hiện hành. Đánh dấu trước khi gọi AI nên mỗi ảnh chỉ được gọi một lần, kể cả khi lỗi.</summary>
    public void ClaimVisualDna() => VisualDnaConceptEventId = CurrentConceptEventId;

    /// <summary>Ghi kết quả rút. Ảnh đã được nộp lại trong lúc chờ AI thì bỏ kết quả cũ (trả false). Bản đã khoá Canon vẫn ghi được: chỉ là metadata.</summary>
    public bool SetVisualDna(Guid conceptEventId, string visualDna)
    {
        if (CurrentConceptEventId != conceptEventId || string.IsNullOrWhiteSpace(visualDna)) return false;
        visualDna = visualDna.Trim();
        VisualDna = visualDna.Length <= MaxVisualDnaChars ? visualDna : visualDna[..MaxVisualDnaChars];
        return true;
    }

    /// <summary>
    /// Giao (hoặc bỏ giao khi artistUserId = null) người vẽ cho riêng thời kỳ này. Chỉ giao bản đang chờ vẽ
    /// (Draft / ReworkRequired); bản đã khoá Canon không giao hay bỏ giao được nữa. Yêu cầu vẽ lại giữ nguyên người được giao.
    /// </summary>
    public void SetDesignAssignee(Guid? artistUserId, DateOnly? dueDate, Guid byUserId)
    {
        if (IsLocked)
            throw new InvalidOperationException("Thiết kế này đã khoá Canon nên không giao người vẽ được nữa.");
        if (artistUserId is not null && ReviewStatus is not (BibleRevisionStatus.Draft or BibleRevisionStatus.ReworkRequired))
            throw new InvalidOperationException("Chỉ giao người vẽ cho bản đang chờ vẽ (Nháp hoặc Cần vẽ lại).");

        if (AssignedArtistUserId != artistUserId)
            AssignedAt = artistUserId is null ? null : DateTime.UtcNow;
        AssignedArtistUserId = artistUserId;
        AssignmentDueDate = artistUserId is null ? null : dueDate;
        AssignedById = artistUserId is null ? null : byUserId;
    }

    public bool HasStartedDesign(Guid artistId, DateTime? assignedAt)
        => Events.Any(e => e.Type == BibleRevisionEventType.DesignStarted && e.ActorId == artistId
            && (assignedAt is null || e.CreatedAt >= assignedAt));

    public void StartDesign(Guid artistId, DateTime? assignedAt)
    {
        if (IsLocked || ReviewStatus is not (BibleRevisionStatus.Draft or BibleRevisionStatus.ReworkRequired))
            throw new InvalidOperationException("Chỉ bắt đầu thiết kế khi bản đang chờ vẽ.");

        if (!HasStartedDesign(artistId, assignedAt))
            Events.Add(BibleRevisionEvent.Create(Id, BibleRevisionEventType.DesignStarted, artistId));
    }

    internal void CarryDesignAssigneeFrom(BibleEntryRevision previous)
    {
        if (previous.AssignedArtistUserId is null || IsLocked) return;
        AssignedArtistUserId = previous.AssignedArtistUserId;
        AssignmentDueDate = previous.AssignmentDueDate;
        AssignedById = previous.AssignedById;
        AssignedAt = previous.AssignedAt;
    }

    public void RequestRework(Guid reviewerId, string feedback)
    {
        if (IsLocked) throw new InvalidOperationException("Thiết kế này đã khoá Canon nên không yêu cầu vẽ lại được. Muốn đổi, Writer tạo thời kỳ mới.");
        ArgumentException.ThrowIfNullOrWhiteSpace(feedback);
        if (ReviewStatus != BibleRevisionStatus.ConceptSubmitted)
            throw new InvalidOperationException(ReviewStatus == BibleRevisionStatus.ReworkRequired
                ? "Phiên bản này đang chờ vẽ lại."
                : "Chưa có Concept để yêu cầu vẽ lại; muốn sửa nội dung hãy tạo bản sửa mới.");
        ReviewStatus = BibleRevisionStatus.ReworkRequired;
        ReworkRound++;
        ReworkFeedback = feedback.Trim();
        ClearWriterEndorsement();
        var currentEvt = CurrentConceptEventId.HasValue ? Events.FirstOrDefault(e => e.Id == CurrentConceptEventId.Value) : null;
        Events.Add(BibleRevisionEvent.Create(
            Id,
            BibleRevisionEventType.ReworkRequested,
            reviewerId,
            ReworkFeedback,
            ConceptImageUrl,
            conceptVersionNumber: currentEvt?.ConceptVersionNumber,
            assetSha256: currentEvt?.AssetSha256));
    }

    public void AssignArtist(Guid artistId)
    {
        ArtistUserId = artistId;
    }

    /// <summary>
    /// BIB-13 & 4A: Ghi đè revision v1 Draft khi Writer định nghĩa mục nháp (DefineBibleEntryCommand).
    /// Giữ nguyên versionNumber và ID, chỉ cập nhật nội dung văn bản đặc tả đã hoàn chỉnh.
    /// </summary>
    public void OverwriteDraft(string summary, string snapshotJson, string contentHash, Guid authorId, string? stageName = null)
    {
        if (IsLocked) throw new InvalidOperationException("Thiết kế này đã khoá Canon nên không ghi đè được. Muốn đổi, Writer tạo thời kỳ mới.");
        if (HasReviewHistory) throw new InvalidOperationException("Không thể ghi đè revision đã có lịch sử kiểm duyệt.");
        Summary = summary;
        SnapshotJson = snapshotJson;
        ContentHash = contentHash;
        AuthorId = authorId;
        if (!string.IsNullOrWhiteSpace(stageName)) StageName = stageName.Trim();
        // BR-01: ghi lại nội dung mới thành event, để lịch sử không chỉ còn event Created mang nội dung stub cũ
        Events.Add(BibleRevisionEvent.Create(Id, BibleRevisionEventType.DraftOverwritten, authorId, summary));
    }

    /// <summary>
    /// Sửa nội dung nháp Draft: cập nhật nội dung văn bản đặc tả, giữ nguyên VersionNumber và RevisionId.
    /// Không áp dụng cho bản đã khóa Canon (đổi thiết kế thì tạo thời kỳ mới).
    /// </summary>
    public void UpdateDraft(string summary, string snapshotJson, string contentHash, Guid authorId, string? stageName = null)
    {
        if (IsLocked) throw new InvalidOperationException("Thiết kế này đã khoá Canon nên không sửa được. Muốn đổi, Writer tạo thời kỳ mới.");
        if (HasReviewHistory) throw new InvalidOperationException("Không thể sửa nháp đã có lịch sử kiểm duyệt; hãy tạo revision mới.");
        Summary = summary.Trim();
        SnapshotJson = string.IsNullOrWhiteSpace(snapshotJson) ? "{}" : snapshotJson.Trim();
        ContentHash = contentHash.Trim();
        AuthorId = authorId;
        if (!string.IsNullOrWhiteSpace(stageName)) StageName = stageName.Trim();
        Events.Add(BibleRevisionEvent.Create(Id, BibleRevisionEventType.DraftOverwritten, authorId, Summary));
    }

    public static BibleEntryRevision Create(
        Guid bibleEntryId,
        int versionNumber,
        string summary,
        string snapshotJson,
        string contentHash,
        Guid? authorId = null,
        Guid? associatedChapterId = null,
        bool isInitialVersion = false,
        string? stageName = null,
        Guid? artistUserId = null,
        BibleRevisionStatus reviewStatus = BibleRevisionStatus.Draft,
        string? reworkFeedback = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(versionNumber);
        ArgumentException.ThrowIfNullOrWhiteSpace(summary);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentHash);
        var effectiveStage = string.IsNullOrWhiteSpace(stageName) ? "Mặc định" : stageName.Trim();
        if (effectiveStage.Length > 100)
            throw new ArgumentException("Tên giai đoạn tối đa 100 ký tự.");

        var revision = new BibleEntryRevision
        {
            BibleEntryId = bibleEntryId,
            VersionNumber = versionNumber,
            Summary = summary.Trim(),
            SnapshotJson = string.IsNullOrWhiteSpace(snapshotJson) ? "{}" : snapshotJson.Trim(),
            ContentHash = contentHash.Trim(),
            AuthorId = authorId,
            AssociatedChapterId = associatedChapterId,
            StageName = effectiveStage,
            IsInitialVersion = isInitialVersion,
            ArtistUserId = artistUserId,
            ReviewStatus = reviewStatus,
            ReworkFeedback = reworkFeedback?.Trim(),
            CreatedAt = DateTime.UtcNow
        };
        revision.Events.Add(BibleRevisionEvent.Create(revision.Id, BibleRevisionEventType.Created, authorId, revision.Summary));
        return revision;
    }
}
