using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Bible;

/// <summary>
/// Đại diện cho một thực thể cấu trúc trong Series Bible (Nhân vật, Địa điểm, Đạo cụ, Thuật ngữ, Quy tắc phong cách, Sự kiện cốt truyện).
/// </summary>
public class BibleEntry : BaseEntity
{
    /// <summary>Concurrency token ánh xạ cột hệ thống <c>xmin</c> của PostgreSQL (BR-11): hai lần ghi chồng nhau → 409.</summary>
    public uint RowVersion { get; private set; }

    public Guid SeriesBibleId { get; private set; }
    public BibleEntryCategory Category { get; private set; }
    public string Name { get; private set; } = default!;
    public string NormalizedName { get; private set; } = default!;
    public string Description { get; private set; } = default!;
    public string DetailsJson { get; private set; } = "{}";
    public string? ReferenceImageUrl { get; private set; }
    /// <summary>V2.5: Đánh dấu thực thể được tạo tạm thời từ kịch bản (Write First, Bible Later).</summary>
    public bool IsStub { get; private set; } = false;
    /// <summary>BIB-11 & 7A: Cờ Quần chúng; mục quần chúng không bắt buộc khoá Canon ở Gate 1.</summary>
    public bool IsCrowd { get; private set; } = false;
    /// <summary>Q53: thời kỳ Mặc định Writer chọn; null = thời kỳ tạo đầu tiên.</summary>
    public string? DefaultStageName { get; private set; }

    /// <summary>
    /// Người vẽ Editor giao cho cả mục: áp dụng cho mọi thời kỳ chưa có người riêng (BibleEntryRevision.AssignedArtistUserId).
    /// Chỉ là giao việc vẽ concept, không phải phân công lưới V3; Gate 1 không đổi.
    /// </summary>
    public Guid? AssignedArtistUserId { get; private set; }
    public Guid? AssignedById { get; private set; }
    public DateTime? AssignedAt { get; private set; }
    public DateOnly? AssignmentDueDate { get; private set; }

    public bool HasLockedRevision => Revisions.Any(r => r.IsLocked);

    public SeriesBible SeriesBible { get; private set; } = default!;
    public ICollection<BibleEntryRevision> Revisions { get; private set; } = [];

    private BibleEntry() { }

    public static BibleEntry Create(
        Guid seriesBibleId,
        BibleEntryCategory category,
        string code,
        string name,
        string description,
        string? detailsJson = null,
        string? referenceImageUrl = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);

        return new BibleEntry
        {
            SeriesBibleId = seriesBibleId,
            Category = category,
            Name = name.Trim(),
            NormalizedName = BibleNameNormalizer.Normalize(name),
            Description = description.Trim(),
            DetailsJson = string.IsNullOrWhiteSpace(detailsJson) ? "{}" : detailsJson.Trim(),
            ReferenceImageUrl = referenceImageUrl?.Trim(),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
    }

    public static BibleEntry Create(
        Guid seriesBibleId,
        BibleEntryCategory category,
        string name,
        string description)
    {
        return Create(seriesBibleId, category, string.Empty, name, description);
    }

    /// <summary>
    /// V2.5: Tạo nhanh thực thể tạm (Stub) khi Writer đề cập trong kịch bản.
    /// Cho phép Writer viết tự do (Write First, Bible Later).
    /// </summary>
    public static BibleEntry CreateStub(
        Guid seriesBibleId,
        BibleEntryCategory category,
        string name,
        string? description = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var trimmedName = name.Trim();

        return new BibleEntry
        {
            SeriesBibleId = seriesBibleId,
            Category = category,
            Name = trimmedName,
            NormalizedName = BibleNameNormalizer.Normalize(trimmedName),
            Description = description?.Trim() ?? string.Empty,
            DetailsJson = "{}",
            IsStub = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
    }

    /// <summary>
    /// COL-04: chép phần chữ của mục sang Bible khác, bỏ ảnh tham chiếu và người vẽ. Mọi bản về Draft: Canon cần concept do
    /// Artist của Studio vẽ và Editor khoá.
    /// </summary>
    public BibleEntry CopyTextTo(Guid seriesBibleId)
    {
        var copy = new BibleEntry
        {
            SeriesBibleId = seriesBibleId,
            Category = Category,
            Name = Name,
            NormalizedName = NormalizedName,
            Description = Description,
            DetailsJson = DetailsJson,
            IsStub = IsStub,
            IsCrowd = IsCrowd,
            DefaultStageName = DefaultStageName,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        foreach (var r in Revisions.OrderBy(r => r.CreatedAt).ThenBy(r => r.VersionNumber))
            copy.AddRevision(r.Summary, r.SnapshotJson, r.ContentHash, r.AuthorId, isInitialVersion: r.IsInitialVersion, stageName: r.StageName);
        return copy;
    }

    public void SetCrowd(bool isCrowd)
    {
        IsCrowd = isCrowd;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Giao (hoặc bỏ giao khi artistUserId = null) người vẽ cho cả mục.</summary>
    public void SetDesignAssignee(Guid? artistUserId, DateOnly? dueDate, Guid byUserId)
    {
        if (artistUserId is not null && (IsStub || IsCrowd || !IsVisualDesign))
            throw new InvalidOperationException(
                "Chỉ giao người vẽ cho mục có hình (Nhân vật, Bối cảnh, Đạo cụ) đã được Writer định nghĩa, không phải mục quần chúng.");

        if (AssignedArtistUserId != artistUserId)
            AssignedAt = artistUserId is null ? null : DateTime.UtcNow;
        AssignedArtistUserId = artistUserId;
        AssignmentDueDate = artistUserId is null ? null : dueDate;
        AssignedById = artistUserId is null ? null : byUserId;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Người vẽ được giao cho bản này: người riêng của thời kỳ, nếu không có thì người của cả mục.</summary>
    public Guid? AssignedArtistFor(BibleEntryRevision? revision)
        => revision?.AssignedArtistUserId ?? AssignedArtistUserId;

    /// <summary>Hạn đi cùng người được giao ở <see cref="AssignedArtistFor"/>.</summary>
    public DateOnly? AssignmentDueDateFor(BibleEntryRevision? revision)
        => revision?.AssignedArtistUserId is not null ? revision.AssignmentDueDate : AssignmentDueDate;

    public void UpdateDetails(
        string description,
        string? detailsJson,
        string? referenceImageUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);

        Description = description.Trim();
        DetailsJson = string.IsNullOrWhiteSpace(detailsJson) ? "{}" : detailsJson.Trim();
        ReferenceImageUrl = referenceImageUrl?.Trim();
        UpdatedAt = DateTime.UtcNow;
    }

    public void MarkAsStub(bool isStub = true)
    {
        IsStub = isStub;
        UpdatedAt = DateTime.UtcNow;
    }

    public void PromoteFromStub(
        string name,
        string description,
        string? detailsJson = null,
        string? referenceImageUrl = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);

        Name = name.Trim();
        NormalizedName = BibleNameNormalizer.Normalize(name);
        Description = description.Trim();
        DetailsJson = string.IsNullOrWhiteSpace(detailsJson) ? "{}" : detailsJson.Trim();
        ReferenceImageUrl = referenceImageUrl?.Trim();
        IsStub = false;
        UpdatedAt = DateTime.UtcNow;
    }

    public void RenameBeforeFirstLock(string newName)
    {
        if (HasLockedRevision)
            throw new InvalidOperationException("Mục Bible này đã có thiết kế khoá Canon nên không đổi tên được.");
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);

        Name = newName.Trim();
        NormalizedName = BibleNameNormalizer.Normalize(Name);
        UpdatedAt = DateTime.UtcNow;
    }

    public bool MatchesNormalizedName(string normalizedKey)
    {
        if (string.IsNullOrWhiteSpace(normalizedKey)) return false;
        return string.Equals(NormalizedName, normalizedKey, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Danh mục có thiết kế hình (Nhân vật, Địa điểm, Đạo cụ): Artist nộp Concept → Writer đồng ý (không bắt buộc) → Editor xác nhận = khoá Canon,
    /// và AI chỉ dùng bản đã khoá. Thuật ngữ/Quy tắc/Sự kiện chỉ là văn bản, có hiệu lực ngay không cần khoá.
    /// </summary>
    public bool IsVisualDesign
        => Category is BibleEntryCategory.Character or BibleEntryCategory.Location or BibleEntryCategory.Prop;

    /// <summary>Bản mới nhất của từng biến thể / giai đoạn.</summary>
    public IEnumerable<BibleEntryRevision> LatestRevisionPerStage()
        => Revisions
            .GroupBy(r => BibleNameNormalizer.Normalize(r.StageName))
            .Where(g => !string.IsNullOrEmpty(g.Key))
            .Select(g => g.MaxBy(r => r.VersionNumber)!);

    public BibleEntryRevision AddRevision(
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
        var effectiveStage = string.IsNullOrWhiteSpace(stageName) ? "Mặc định" : stageName.Trim();
        var normalizedStage = BibleNameNormalizer.Normalize(effectiveStage);

        var existingVersions = Revisions
            .Where(r => string.Equals(BibleNameNormalizer.Normalize(r.StageName), normalizedStage, StringComparison.OrdinalIgnoreCase))
            .Select(r => r.VersionNumber)
            .ToList();
        var nextVersion = existingVersions.Count > 0 ? existingVersions.Max() + 1 : 1;
        var previousOfStage = Revisions
            .Where(r => string.Equals(BibleNameNormalizer.Normalize(r.StageName), normalizedStage, StringComparison.OrdinalIgnoreCase))
            .MaxBy(r => r.VersionNumber);

        var revision = BibleEntryRevision.Create(
            Id,
            nextVersion,
            summary,
            snapshotJson,
            contentHash,
            authorId,
            associatedChapterId,
            isInitialVersion,
            effectiveStage,
            artistUserId,
            reviewStatus,
            reworkFeedback);

        // Bản mới của cùng thời kỳ giữ người vẽ đã giao cho thời kỳ đó.
        if (previousOfStage is not null)
            revision.CarryDesignAssigneeFrom(previousOfStage);

        Revisions.Add(revision);
        UpdatedAt = DateTime.UtcNow;
        return revision;
    }

    /// <summary>
    /// Q53: xoá một bản (kể cả đã khoá Canon). Handler kiểm trước là chưa chương/Panel nào dùng; mục phải còn ít nhất một bản.
    /// </summary>
    public void RemoveRevision(BibleEntryRevision revision)
    {
        ArgumentNullException.ThrowIfNull(revision);

        if (Revisions.Count <= 1)
            throw new InvalidOperationException("Không xoá được bản cuối cùng của mục Bible.");

        Revisions.Remove(revision);
        if (DefaultStageName is not null && !Revisions.Any(r => SameStage(r.StageName, DefaultStageName)))
            DefaultStageName = null;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Q53: Writer chọn thời kỳ Mặc định của mục (thời kỳ phải đang có).</summary>
    public void SetDefaultStage(string stageName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stageName);
        var existing = Revisions.FirstOrDefault(r => SameStage(r.StageName, stageName))
            ?? throw new InvalidOperationException($"Mục không có thời kỳ '{stageName.Trim()}'.");
        DefaultStageName = existing.StageName;
        UpdatedAt = DateTime.UtcNow;
    }

    private static bool SameStage(string? a, string? b) =>
        string.Equals(BibleNameNormalizer.Normalize(a ?? ""), BibleNameNormalizer.Normalize(b ?? ""), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Revision dùng để hiển thị ở cấp mục Bible: ưu tiên CanonLocked mới nhất của thời kỳ Mặc định; nếu chưa có thì tìm CanonLocked mới nhất của biến thể bất kỳ;
    /// nếu chưa có Canon nào thì dùng version mới nhất. Tuyệt đối không để bản nháp Draft ghi đè khi đã có bản Canon.
    /// </summary>
    public BibleEntryRevision? GetDisplayRevision()
    {
        if (Revisions.Count == 0) return null;

        var defaultStageName = GetDefaultVariantStageName() ?? "Mặc định";
        var normDefault = BibleNameNormalizer.Normalize(defaultStageName);

        // 1. Ưu tiên bản CanonLocked mới nhất của thời kỳ Mặc định
        var defaultCanon = Revisions
            .Where(r => string.Equals(BibleNameNormalizer.Normalize(r.StageName), normDefault, StringComparison.OrdinalIgnoreCase))
            .Where(r => r.ReviewStatus == BibleRevisionStatus.CanonLocked)
            .OrderByDescending(r => r.VersionNumber)
            .FirstOrDefault();

        if (defaultCanon != null) return defaultCanon;

        // 2. Nếu biến thể mặc định chưa có Canon, tìm bản CanonLocked mới nhất của biến thể khác
        var anyCanon = Revisions
            .Where(r => r.ReviewStatus == BibleRevisionStatus.CanonLocked)
            .OrderByDescending(r => r.VersionNumber)
            .FirstOrDefault();

        if (anyCanon != null) return anyCanon;

        // 3. Fallback khi hoàn toàn chưa có bản Canon nào: lấy bản mới nhất của biến thể mặc định, hoặc bản mới nhất bất kỳ
        var defaultLatest = Revisions
            .Where(r => string.Equals(BibleNameNormalizer.Normalize(r.StageName), normDefault, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.VersionNumber)
            .FirstOrDefault();

        return defaultLatest ?? GetLatestRevision();
    }

    public BibleEntryRevision? GetCurrentRevision() => GetDisplayRevision();

    /// <summary>Revision mới nhất theo VersionNumber, bất kể trạng thái duyệt.</summary>
    public BibleEntryRevision? GetLatestRevision()
        => Revisions.OrderByDescending(r => r.VersionNumber).FirstOrDefault();

    /// <summary>
    /// Q53: thời kỳ Mặc định = thời kỳ Writer chọn (DefaultStageName), không có thì thời kỳ tạo đầu tiên.
    /// </summary>
    public string? GetDefaultVariantStageName()
    {
        if (DefaultStageName is not null)
        {
            var chosen = Revisions.FirstOrDefault(r => SameStage(r.StageName, DefaultStageName));
            if (chosen != null) return chosen.StageName;
        }

        return Revisions.OrderBy(r => r.CreatedAt).ThenBy(r => r.VersionNumber).FirstOrDefault()?.StageName ?? "Mặc định";
    }

    /// <summary>
    /// Lấy bản của biến thể mặc định (Q23, Q24):
    /// Ưu tiên bản CanonLocked mới nhất chưa bị thay thế; nếu chưa có bản khoá thì lấy bản mới nhất
    /// (nếu canonOnly = true và IsVisualDesign thì trả về null).
    /// </summary>
    public BibleEntryRevision? GetDefaultVariantRevision(bool canonOnly = false)
    {
        if (Revisions.Count == 0) return null;

        var defaultStageName = GetDefaultVariantStageName() ?? "Mặc định";
        var normDefault = BibleNameNormalizer.Normalize(defaultStageName);

        var defaultVariantRevisions = Revisions
            .Where(r => string.Equals(BibleNameNormalizer.Normalize(r.StageName), normDefault, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (defaultVariantRevisions.Count == 0)
        {
            var firstRev = Revisions.OrderBy(r => r.CreatedAt).FirstOrDefault();
            if (canonOnly && IsVisualDesign)
                return (firstRev != null && firstRev.IsLocked) ? firstRev : null;
            return firstRev;
        }

        if (canonOnly && IsVisualDesign)
        {
            return defaultVariantRevisions
                .Where(r => r.IsLocked)
                .OrderByDescending(r => r.VersionNumber)
                .FirstOrDefault();
        }

        return defaultVariantRevisions
            .OrderByDescending(r => r.VersionNumber)
            .FirstOrDefault();
    }

    /// <summary>
    /// Kiểm tra xem mục đã có biến thể mang nhãn này (so sánh chuẩn hoá không phân biệt hoa thường/dấu).
    /// </summary>
    public bool HasVariant(string variantLabel)
    {
        if (string.IsNullOrWhiteSpace(variantLabel)) return false;
        var normalized = BibleNameNormalizer.Normalize(variantLabel);
        if (string.IsNullOrEmpty(normalized)) return false;

        return Revisions
            .Any(r => !r.IsDeleted &&
                      string.Equals(BibleNameNormalizer.Normalize(r.StageName), normalized, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Kiểm tra xem mục đã có biến thể mang nhãn này (so sánh sau khi chuẩn hoá BibleNameNormalizer)
    /// hay không.
    /// </summary>
    public bool HasActiveVariant(string variantLabel)
    {
        if (string.IsNullOrWhiteSpace(variantLabel)) return false;
        var normalized = BibleNameNormalizer.Normalize(variantLabel);
        if (string.IsNullOrEmpty(normalized)) return false;

        return Revisions
            .GroupBy(r => BibleNameNormalizer.Normalize(r.StageName))
            .Where(g => !string.IsNullOrEmpty(g.Key))
            .Any(g => g.Key == normalized);
    }
}
