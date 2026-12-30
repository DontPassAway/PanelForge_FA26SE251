using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Domain.Events;

namespace PanelForge.Application.Features.AiAgents.Queries.GetProvenanceReport;

/// <summary>
/// Phần "người làm" của Provenance Report (CF4, BR-10): phiên bản artwork của Artist (AssetReferences), lịch sử chèn chữ
/// của Letterer (event stream của Page) và các lần nộp / duyệt / trả về (Submissions, Editor). Chỉ đọc dữ liệu
/// append-only có sẵn, không tạo bảng. Mỗi mục là node <c>Revision</c> với <c>kind</c> = Artwork | Lettering | Review
/// để màn truy vết dùng chung bộ chọn và dòng thời gian với revision kịch bản.
/// Artwork không còn dấu AI (cũng không khai giữ nền AI) dùng <c>origin</c> &amp; <c>aiSource</c> = <c>Unassessed</c> (AiDraftHashChecked = false) hoặc
/// <c>NoAiDetected</c> (AiDraftHashChecked = true); Artwork chỉ có lượt tải nháp (<c>AiDownloadDraftIds</c>, chưa từ chối, chưa bị gỡ, không có
/// bằng chứng AI khác) mang <c>origin</c> = <c>AiCandidate</c> và <c>isAiCandidate</c> = true (ứng viên, không khẳng định là AI);
/// Lettering và Review vẫn là <c>Human</c>. Mọi nút Revision đều mang <c>evidenceLevel</c> = <c>System | SelfDeclared | EditorApproved</c> (TASK-455).
/// Nháp ảnh AI (TASK-431) là node <c>Suggestion</c> với <c>Kind</c> = AiImage (nhận biết đã ra ảnh bằng <c>Sha256 != null</c>),
/// nối vào version artwork bằng cùng từ vựng với kịch bản (originatedFrom, dependsOn, basedOn) cộng <c>aiDownload</c>.
/// </summary>
internal sealed class ProductionHistory
{
    private const string MoveAction = "đổi vị trí/kích thước";

    /// <param name="Details">Object chi tiết, hoặc <c>Func&lt;Func&lt;Guid, string&gt;, object&gt;</c> khi cần tên người (dựng lúc AppendTo).</param>
    private sealed record Item(
        Guid Id, DateTime At, string Kind, string Role, int VersionNumber, string Summary, Guid ByUserId, object Details,
        Guid? PreviousId, string TimelineType, string Origin = ProvenanceOrigin.Human,
        string EvidenceLevel = ProvenanceEvidenceLevel.System);

    private sealed record LetteringDetails(Guid PageId, int PageNumber, Guid ElementId, string Action, int Count);

    private sealed record Draft(
        AiImageDraft D, int PageNumber, int? PanelNumber, int? PatchPanelNumber, string? Stage,
        IReadOnlyList<Guid> InputSourceReferenceIds);

    private readonly List<Item> _items = [];
    private readonly List<Draft> _drafts = [];
    private readonly List<ProvenanceEdge> _edges = [];
    private readonly List<Guid> _otherUserIds = [];

    public static readonly ProductionHistory Empty = new();

    public IEnumerable<Guid> UserIds => _items.Select(i => i.ByUserId)
        .Concat(_drafts.Select(d => d.D.RequestedByUserId))
        .Concat(_drafts.Where(d => d.D.DecidedByUserId is not null).Select(d => d.D.DecidedByUserId!.Value))
        .Concat(_otherUserIds);

    public int AiImageDrafts => _drafts.Count;
    public int UsedAiImageDrafts => _drafts.Count(d => d.D.Status == AiImageDraftStatus.Used);
    public int AiArtworkVersions => _items.Count(i => i.Kind == "Artwork" && i.Origin == ProvenanceOrigin.Ai);
    public int AiCandidateArtworkVersions => _items.Count(i => i.Kind == "Artwork" && i.Origin == ProvenanceOrigin.AiCandidate);

    private static string AiImageToolLabel(AiImageTool tool) => tool switch
    {
        AiImageTool.TextToImage => "Tạo ảnh từ chữ",
        AiImageTool.LineArt => "Lên nét",
        AiImageTool.FlatColor => "Tô phẳng",
        _ => tool.ToString()
    };

    public static async Task<ProductionHistory> LoadAsync(
        IPanelForgeDbContext db, IPageRepository pages, Guid chapterId, CancellationToken ct)
    {
        var history = new ProductionHistory();
        var pageNumbers = await db.Pages.AsNoTracking().Where(p => p.ChapterId == chapterId)
            .ToDictionaryAsync(p => p.Id, p => p.PageNumber, ct);
        string PageLabel(Guid pageId) => pageNumbers.TryGetValue(pageId, out var n) ? $"Trang {n}" : "Trang ?";

        var artworks = await db.AssetReferences.AsNoTracking().Where(r => r.ChapterId == chapterId)
            .OrderBy(r => r.VersionNumber).ThenBy(r => r.CreatedAt).ToListAsync(ct); // nối phiên bản theo số v
        // Ô lưới (công đoạn × trang) kèm vai của lô đã giao, để ghi lần nộp thuộc việc nào
        var cells = await (from t in db.StageTasks.AsNoTracking()
                           join l in db.StageTaskLots.AsNoTracking() on t.LotId equals (Guid?)l.Id into lots
                           from l in lots.DefaultIfEmpty()
                           where t.ChapterId == chapterId
                           select new { t.Id, t.PipelineStageId, t.PageId, Role = l == null ? (WorkspaceRole?)null : l.AssignedRole })
                          .ToListAsync(ct);
        // Nháp ảnh AI đã ra ảnh (nhận biết bằng Sha256 != null, vì Asset có thể đã bị dọn sau phát hành);
        // nháp lỗi hoặc huỷ khi còn trong hàng đợi không có gì để truy.
        var drafts = await db.AiImageDrafts.AsNoTracking()
            .Where(d => d.ChapterId == chapterId && d.Sha256 != null && d.Sha256 != "")
            .OrderBy(d => d.CreatedAt)
            .ToListAsync(ct);
        var draftById = drafts.ToDictionary(d => d.Id);
        var missingSourceDraftIds = artworks
            .Where(a => a.SourceAiImageDraftId.HasValue && !draftById.ContainsKey(a.SourceAiImageDraftId.Value))
            .Select(a => a.SourceAiImageDraftId!.Value)
            .Distinct()
            .ToList();
        if (missingSourceDraftIds.Count > 0)
        {
            foreach (var extra in await db.AiImageDrafts.AsNoTracking()
                         .Where(d => missingSourceDraftIds.Contains(d.Id))
                         .ToListAsync(ct))
            {
                draftById[extra.Id] = extra;
            }
        }

        var stageIds = artworks.Select(a => a.PipelineStageId).Concat(cells.Select(c => c.PipelineStageId))
            .Concat(drafts.Where(d => d.PipelineStageId != null).Select(d => d.PipelineStageId!.Value))
            .Distinct().ToList();
        var stageInfos = await db.PipelineStages.AsNoTracking().Where(s => stageIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => new { s.Name, s.StageOrder }, ct);
        var stageNames = stageInfos.ToDictionary(s => s.Key, s => s.Value.Name);
        string Stage(Guid id) => stageNames.GetValueOrDefault(id) ?? "?";
        var pageIds = pageNumbers.Keys.ToList();
        var panelNumbers = await db.Panels.AsNoTracking().Where(p => pageIds.Contains(p.PageId))
            .ToDictionaryAsync(p => p.Id, p => p.PanelNumber, ct);
        string Target(Guid pageId, Guid? panelId) => panelId is { } p
            ? $"{PageLabel(pageId)} · khung {(panelNumbers.TryGetValue(p, out var n) ? n.ToString() : "?")}"
            : PageLabel(pageId);

        var selectedStageArtworks = await AiImageProvenanceRules.SelectStageArtworksAsync(
            db, pageIds, AiImageProvenanceRules.StageArtworkScope.Current, ct);
        var selectedArtworkIds = selectedStageArtworks.SelectMany(x => x.Artworks).Select(x => x.Id).ToHashSet();
        var inputFreshnessByArtwork = await AiImageProvenanceRules.ComputeInputFreshnessAsync(db, artworks, ct);

        // Nạp lần nộp trước để xác định mức bằng chứng EditorApproved cho từng version artwork (không tăng số truy vấn)
        var submissions = await db.StageTaskSubmissions.AsNoTracking().Where(s => s.ChapterId == chapterId)
            .OrderBy(s => s.SubmittedAt).ToListAsync(ct);
        var latestDecidedSubmissionByArtwork = BuildLatestDecidedSubmissionByArtwork(submissions);

        // ── Artist: mỗi bản artwork tải lên là một phiên bản (theo trang/khung/stage) ──
        var lastArtwork = new Dictionary<(Guid Page, Guid? Panel, Guid Stage), Guid>();
        foreach (var a in artworks)
        {
            var key = (a.PageId, a.PanelId, a.PipelineStageId);
            // TASK-455: chỉ có lượt tải nháp (chưa từ chối, chưa bị Editor gỡ) và không có bằng chứng AI khác → "ứng viên", không khẳng định là AI
            var isAiCandidate = !a.IsAiSourced && a.AiBackgroundKept != true
                && a.AiDownloadDraftIds.Count > 0 && !a.AiDownloadDeclined && a.AiMarkClearedAt is null;
            var aiSource = a.SourceAiImageDraftId is not null ? "AiDraft"
                : a.SourceAiSuggestionId is not null ? "AiThumbnail"
                : a.AiBackgroundKept == true ? "AiBackground"
                : isAiCandidate ? "AiDownload"
                : a.AiDraftHashChecked ? ProvenanceOrigin.NoAiDetected
                : ProvenanceOrigin.Unassessed;
            var origin = a.IsAiSourced || a.AiBackgroundKept == true ? ProvenanceOrigin.Ai
                : isAiCandidate ? ProvenanceOrigin.AiCandidate
                : a.AiDraftHashChecked ? ProvenanceOrigin.NoAiDetected
                : ProvenanceOrigin.Unassessed;
            var evidenceLevel = ResolveArtworkEvidenceLevel(a, latestDecidedSubmissionByArtwork.GetValueOrDefault(a.Id));
            var aiNote = aiSource switch
            {
                "AiDraft" => " (dùng nguyên nháp ảnh AI)",
                "AiThumbnail" => " (dùng nguyên ảnh gợi ý AI)",
                "AiDownload" => " (ứng viên — tải lên sau khi tải ảnh AI gốc)",
                "AiBackground" => " (giữ nền AI)",
                _ => ""
            };
            var sourceDraft = a.SourceAiImageDraftId is { } sdId ? draftById.GetValueOrDefault(sdId) : null;
            var sourceInputIds = sourceDraft is null ? null : AiRunHelpers.ReadGuidList(sourceDraft.InputSourceReferenceIdsJson);
            int? artworkPanelNumber = a.PanelId is { } ap && panelNumbers.TryGetValue(ap, out var apn) ? apn : null;
            int? sourcePatchPanelNumber = sourceDraft?.PatchPanelId is { } spp && panelNumbers.TryGetValue(spp, out var spn) ? spn : null;
            var inputFreshness = inputFreshnessByArtwork.GetValueOrDefault(a.Id);
            var isSelected = selectedArtworkIds.Contains(a.Id);

            if (a.AiMarkClearedByUserId is { } cleared) history._otherUserIds.Add(cleared);
            if (a.AiBackgroundAnsweredByUserId is { } answered) history._otherUserIds.Add(answered);
            history._items.Add(new Item(a.Id, a.CreatedAt, "Artwork", "Artist", a.VersionNumber,
                $"Artwork {Stage(a.PipelineStageId)} — {Target(a.PageId, a.PanelId)}: {a.FileName}{aiNote}", a.UploadedByUserId,
                (Func<Func<Guid, string>, object>)(name => new
                {
                    a.PageId, pageNumber = pageNumbers.GetValueOrDefault(a.PageId), a.PanelId, panelNumber = artworkPanelNumber,
                    a.PipelineStageId, stage = Stage(a.PipelineStageId),
                    stageOrder = stageInfos.TryGetValue(a.PipelineStageId, out var si) ? si.StageOrder : (int?)null, a.FileName, a.LayerType,
                    aiSource, evidenceLevel, isAiCandidate, a.AiDraftHashChecked, isSelected, inputFreshness,
                    a.SourceAiImageDraftId, a.SourceAiSuggestionId, a.AiDownloadDraftIds, a.AiDownloadDeclined,
                    inputAssetReferenceId = sourceDraft?.InputAssetReferenceId,
                    inputSourceReferenceIds = sourceInputIds,
                    baseReferenceId = sourceDraft?.BaseReferenceId,
                    patchPanelId = sourceDraft?.PatchPanelId,
                    patchPanelNumber = sourcePatchPanelNumber,
                    a.AiMarkClearedAt, a.AiMarkClearedByUserId,
                    aiMarkClearedBy = a.AiMarkClearedByUserId is { } c ? name(c) : null,
                    a.AiBackgroundKept, a.AiBackgroundAnsweredByUserId,
                    aiBackgroundAnsweredBy = a.AiBackgroundAnsweredByUserId is { } b ? name(b) : null
                }),
                lastArtwork.TryGetValue(key, out var prev) ? prev : null, "ArtworkUploaded", origin, evidenceLevel));
            lastArtwork[key] = a.Id;

            // Nguồn AI của version (khôi phục bản cũ chép nguồn theo, nên bản khôi phục cũng nối về nháp gốc)
            if (a.SourceAiImageDraftId is { } draftId) history._edges.Add(new ProvenanceEdge(draftId, a.Id, "originatedFrom"));
            if (a.SourceAiSuggestionId is { } suggestionId) history._edges.Add(new ProvenanceEdge(suggestionId, a.Id, "originatedFrom"));
            foreach (var downloaded in a.AiDownloadDraftIds) history._edges.Add(new ProvenanceEdge(downloaded, a.Id, "aiDownload"));
        }

        // ── Nháp ảnh AI: đầu vào (ảnh bước trước, InputSourceReferenceIds, BaseReferenceId, khung liền trước), sinh lại từ nháp cũ ──
        foreach (var d in drafts)
        {
            var inputSourceIds = AiRunHelpers.ReadGuidList(d.InputSourceReferenceIdsJson);
            // Nháp Model Sheet Bible không có trang/khung (PageId/PanelId null) nhưng đã bị lọc theo ChapterId ở trên.
            history._drafts.Add(new Draft(
                d,
                d.PageId is { } pg ? pageNumbers.GetValueOrDefault(pg) : 0,
                d.PanelId is { } pn && panelNumbers.TryGetValue(pn, out var n) ? n : null,
                d.PatchPanelId is { } pp && panelNumbers.TryGetValue(pp, out var ppn) ? ppn : null,
                d.PipelineStageId is { } s ? Stage(s) : null,
                inputSourceIds));
            if (d.ParentDraftId is { } parent) history._edges.Add(new ProvenanceEdge(parent, d.Id, "dependsOn"));
            var basedOnSeen = new HashSet<Guid>();
            if (d.InputAssetReferenceId is { } input && basedOnSeen.Add(input))
                history._edges.Add(new ProvenanceEdge(input, d.Id, "basedOn"));
            if (d.PreviousPanelAssetReferenceId is { } previous && basedOnSeen.Add(previous))
                history._edges.Add(new ProvenanceEdge(previous, d.Id, "basedOn"));
            if (d.BaseReferenceId is { } baseRef && basedOnSeen.Add(baseRef))
                history._edges.Add(new ProvenanceEdge(baseRef, d.Id, "basedOn"));
            foreach (var srcId in inputSourceIds)
            {
                if (basedOnSeen.Add(srcId))
                    history._edges.Add(new ProvenanceEdge(srcId, d.Id, "basedOn"));
            }
        }

        // ── Letterer: event chữ trên từng trang; chuỗi kéo/đổi cỡ liên tiếp của cùng bóng gộp thành một mục ──
        foreach (var (pageId, pageNumber) in pageNumbers.OrderBy(p => p.Value))
        {
            var events = await pages.GetEventsAsync(pageId, ct) ?? [];
            var textIds = new HashSet<Guid>();
            var lastByElement = new Dictionary<Guid, int>(); // elementId → vị trí mục cuối trong _items
            var versions = new Dictionary<Guid, int>();
            foreach (var e in events)
            {
                if (e is ElementAddedEvent added && Page.TextElementTypes.Contains(added.ElementType))
                    textIds.Add(added.ElementId);
                var (elementId, by, action) = Describe(e);
                if (elementId is not { } id || !textIds.Contains(id)) continue;

                var version = versions[id] = versions.GetValueOrDefault(id) + 1;
                var hasLast = lastByElement.TryGetValue(id, out var lastIndex);
                if (e is ElementMovedEvent && hasLast && lastIndex == history._items.Count - 1
                    && history._items[lastIndex] is { Details: LetteringDetails { Action: MoveAction } d } last
                    && last.ByUserId == by)
                {
                    var count = d.Count + 1;
                    history._items[lastIndex] = last with
                    {
                        At = e.OccurredAt.UtcDateTime, VersionNumber = version, Details = d with { Count = count },
                        Summary = $"{PageLabel(pageId)} · bóng {Short(id)}: {MoveAction} ({count} lần)"
                    };
                    continue;
                }

                history._items.Add(new Item(e.EventId, e.OccurredAt.UtcDateTime, "Lettering", "Letterer", version,
                    $"{PageLabel(pageId)} · bóng {Short(id)}: {action}", by,
                    new LetteringDetails(pageId, pageNumber, id, action, 1),
                    hasLast ? history._items[lastIndex].Id : null, "LetteringChanged"));
                lastByElement[id] = history._items.Count - 1;
            }
        }

        // ── Editor: mỗi lần nộp và quyết định duyệt / trả về ──
        var byCell = cells.ToDictionary(c => c.Id);
        var lastSubmission = new Dictionary<Guid, Guid>();
        foreach (var s in submissions)
        {
            var a = byCell.GetValueOrDefault(s.StageTaskId);
            var work = a is null ? "việc"
                : $"{a.Role?.ToString() ?? "?"} · {Stage(a.PipelineStageId)} ({(a.PageId is { } pg ? PageLabel(pg) : "cả chương")})";
            var decision = s.Status switch
            {
                SubmissionStatus.Approved => "đã duyệt",
                SubmissionStatus.Rejected => "trả về",
                SubmissionStatus.Superseded => "bị thay bằng lần nộp sau",
                _ => "chờ duyệt"
            };
            var comment = string.IsNullOrWhiteSpace(s.DecisionComment) ? "" : $" — \"{s.DecisionComment}\"";
            var reviewEvidence = IsEditorApprovedSubmission(s)
                ? ProvenanceEvidenceLevel.EditorApproved
                : ProvenanceEvidenceLevel.System;
            history._items.Add(new Item(s.Id, s.DecidedAt ?? s.SubmittedAt, "Review", "Editor", s.AttemptNumber,
                $"Nộp lần {s.AttemptNumber} — {work}: {decision}{comment}", s.DecidedByUserId ?? s.SubmittedByUserId,
                new
                {
                    s.StageTaskId, a?.PageId, role = a?.Role?.ToString(), stage = a is null ? null : Stage(a.PipelineStageId),
                    s.AttemptNumber, status = s.Status.ToString(), s.SubmittedAt, s.SubmittedByUserId,
                    s.DecidedAt, s.DecidedByUserId, s.DecisionComment, s.ArtworkReferenceIds
                },
                lastSubmission.TryGetValue(s.StageTaskId, out var prev) ? prev : null,
                s.DecidedAt is null ? "WorkSubmitted" : "ReviewDecided",
                ProvenanceOrigin.Human, reviewEvidence));
            lastSubmission[s.StageTaskId] = s.Id;
        }

        return history;
    }

    private static Dictionary<Guid, StageTaskSubmission> BuildLatestDecidedSubmissionByArtwork(
        IReadOnlyList<StageTaskSubmission> submissions)
    {
        var result = new Dictionary<Guid, StageTaskSubmission>();
        foreach (var s in submissions)
        {
            if (s.Status is not (SubmissionStatus.Approved or SubmissionStatus.Rejected)) continue;
            var sortAt = s.DecidedAt ?? s.SubmittedAt;
            foreach (var artId in s.ArtworkReferenceIds)
            {
                if (!result.TryGetValue(artId, out var existing))
                {
                    result[artId] = s;
                    continue;
                }
                var existingAt = existing.DecidedAt ?? existing.SubmittedAt;
                if (sortAt > existingAt || (sortAt == existingAt && s.AttemptNumber >= existing.AttemptNumber))
                    result[artId] = s;
            }
        }
        return result;
    }

    /// <summary>
    /// Lần nộp được Editor/Producer thật sự duyệt (khác người nộp theo BR-06) hoặc đã xác nhận dấu AI;
    /// loại trừ tự duyệt ở bước không cổng (<c>DecidedByUserId == SubmittedByUserId</c>).
    /// </summary>
    private static bool IsEditorApprovedSubmission(StageTaskSubmission s) =>
        s.Status == SubmissionStatus.Approved
        && ((s.DecidedByUserId is { } decider && decider != s.SubmittedByUserId)
            || (s.AiReviewedAt is not null && s.AiReviewedByUserId is { } reviewer && reviewer != s.SubmittedByUserId));

    private static string ResolveArtworkEvidenceLevel(AssetReference a, StageTaskSubmission? latestDecided)
    {
        if ((latestDecided is not null && IsEditorApprovedSubmission(latestDecided))
            || (a.AiMarkClearedAt is not null && a.AiMarkClearedByUserId is not null))
            return ProvenanceEvidenceLevel.EditorApproved;
        if (!a.IsAiSourced && (a.AiBackgroundKept is not null || a.AiDownloadDeclined))
            return ProvenanceEvidenceLevel.SelfDeclared;
        return ProvenanceEvidenceLevel.System;
    }

    private static string Short(Guid id) => id.ToString()[..8];

    private static (Guid? ElementId, Guid By, string Action) Describe(IDomainEvent e) => e switch
    {
        ElementAddedEvent x => (x.ElementId, x.AddedByUserId, $"đặt bóng \"{Clip(x.RenderedText ?? x.Content)}\""),
        ElementTextUpdatedEvent x => (x.ElementId, x.UpdatedByUserId, $"sửa chữ \"{Clip(x.Content)}\""),
        ElementTranslationUpdatedEvent x => (x.ElementId, x.UpdatedByUserId, $"dịch [{x.LanguageCode}] \"{Clip(x.Text)}\""),
        ElementStyleUpdatedEvent x => (x.ElementId, x.UpdatedByUserId, x.Style is null
            ? "về kiểu mặc định"
            : $"đổi kiểu {x.Style.FontFamily} {x.Style.FontSize}px{(x.Style.BalloonShape is { } s ? $", bóng {s}" : "")}"),
        ElementMovedEvent x => (x.ElementId, x.MovedByUserId, MoveAction),
        ElementReadingOrderSetEvent x => (x.ElementId, x.SetByUserId, $"thứ tự đọc {x.ReadingOrder?.ToString() ?? "bỏ"}"),
        ElementOverflowAcknowledgedEvent x => (x.ElementId, x.AcknowledgedByUserId, $"xác nhận tràn chữ: {x.Reason}"),
        ElementRemovedEvent x => (x.ElementId, x.RemovedByUserId, $"xoá bóng ({x.Reason})"),
        ElementRestoredEvent x => (x.ElementId, x.RestoredByUserId, $"khôi phục về bản v{x.RestoredFromVersion} của trang"),
        _ => (null, Guid.Empty, "")
    };

    private static string Clip(string? text) =>
        string.IsNullOrEmpty(text) ? "" : text.Length <= 40 ? text : text[..40] + "…";

    public void AppendTo(
        List<ProvenanceNode> nodes, List<ProvenanceEdge> edges, List<ProvenanceTimelineEntry> timeline, Func<Guid, string> name)
    {
        foreach (var i in _items)
        {
            var details = i.Details is Func<Func<Guid, string>, object> build ? build(name) : i.Details;
            nodes.Add(new ProvenanceNode("Revision", i.Id, i.At, $"v{i.VersionNumber} [{i.Kind}] {i.Summary}", new
            {
                kind = i.Kind, role = i.Role, versionNumber = i.VersionNumber, origin = i.Origin,
                evidenceLevel = i.EvidenceLevel,
                createdBy = name(i.ByUserId), createdByUserId = i.ByUserId, production = details
            }));
            if (i.PreviousId is { } prev) edges.Add(new ProvenanceEdge(prev, i.Id, "previousVersion"));
            timeline.Add(new ProvenanceTimelineEntry(i.At, i.TimelineType, $"{name(i.ByUserId)} ({i.Role}): {i.Summary}", i.Id, null));
        }

        foreach (var (d, pageNumber, panelNumber, patchPanelNumber, stage, inputSourceReferenceIds) in _drafts)
        {
            var target = d.Kind switch
            {
                AiImageDraftKind.Page => $"Trang {pageNumber} · cả trang",
                AiImageDraftKind.Patch => $"Trang {pageNumber} · khung {patchPanelNumber?.ToString() ?? "?"}",
                _ => $"Trang {pageNumber} · khung {panelNumber?.ToString() ?? "?"}"
            };
            var what = $"{AiImageToolLabel(d.Tool)}{(d.BackgroundOnly ? " (chỉ nền)" : "")}"
                       + $"{(d.Purpose == AiImageDraftPurpose.Reference ? " — ảnh tham khảo" : stage is null ? "" : $" — bước {stage}")}";
            var at = d.CompletedAt ?? d.CreatedAt;
            nodes.Add(new ProvenanceNode("Suggestion", d.Id, at, $"[AiImage] {what} — {target}", new
            {
                Kind = "AiImage", DraftKind = d.Kind, d.Status, d.Tool, d.Purpose, d.BackgroundOnly, d.PageId, pageNumber,
                d.PanelId, panelNumber = d.Kind == AiImageDraftKind.Patch ? patchPanelNumber : panelNumber,
                d.PatchPanelId, patchPanelNumber, stage,
                d.Provider, d.Model, d.Seed, d.Instruction, d.Prompt, d.PromptTemplate, d.Sha256, d.ContentFingerprint,
                bibleRevisionIds = AiRunHelpers.ReadGuidList(d.BibleRevisionIdsJson),
                referenceEntryIds = AiRunHelpers.ReadGuidList(d.ReferenceEntryIdsJson),
                d.InputAssetReferenceId, inputSourceReferenceIds, d.BaseReferenceId, d.PreviousPanelAssetReferenceId,
                d.ParentDraftId, d.UsedAssetReferenceId,
                requestedByUserId = d.RequestedByUserId, requestedBy = name(d.RequestedByUserId),
                decidedByUserId = d.DecidedByUserId, decidedBy = d.DecidedByUserId is { } u ? name(u) : null, d.DecidedAt
            }));
            timeline.Add(new ProvenanceTimelineEntry(at, "SuggestionCreated",
                $"{name(d.RequestedByUserId)} sinh ảnh AI {what} cho {target} ({d.Model})", d.Id, null));

            if (d.DecidedAt is not { } decidedAt) continue;
            var decision = d.Status switch
            {
                AiImageDraftStatus.Used => $"{Who(d)} dùng nháp ảnh AI làm version mới cho {target}",
                _ when d.DecidedByUserId is null => $"Hệ thống tự bỏ nháp ảnh AI chờ quá hạn ở {target}",
                _ => $"{Who(d)} bỏ nháp ảnh AI ở {target}"
            };
            timeline.Add(new ProvenanceTimelineEntry(decidedAt, "DecisionMade", decision, d.Id, null));
        }

        // Cạnh tới node ngoài báo cáo (vd version đã xoá khỏi chương) vẫn giữ: FE chỉ nối những node có mặt
        edges.AddRange(_edges);

        string Who(AiImageDraft d) => d.DecidedByUserId is { } u ? name(u) : "?";
    }
}
