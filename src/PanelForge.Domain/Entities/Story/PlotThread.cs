using System.Text;
using System.Text.RegularExpressions;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Story;

/// <summary>Chỗ neo của một dấu mốc: chương, dòng kịch bản đã lưu (tuỳ chọn) và đoạn trích (tuỳ chọn, cần dòng).</summary>
public sealed record BeatAnchor(Chapter Chapter, ScriptLine? Line = null, string? QuotedText = null);

/// <summary>
/// Tuyến truyện (spec V3 §7.2–7.5). Ngữ pháp <c>S (H|E|R)* P?</c> và luật L1, L3–L7, L9–L11, B1–B4 nằm ở đây; dấu mốc đã rút
/// bị loại khỏi mọi luật (§11-A1). Quyền (chỉ Writer, STY-Q2) do handler kiểm.
/// Lỗi dữ liệu: <see cref="ArgumentException"/> (400); sai ngữ pháp, trạng thái: <see cref="InvalidOperationException"/> (409).
/// </summary>
public class PlotThread : BaseEntity
{
    public const int TitleMaxLength = 150;
    public const int ReasonMaxLength = 500;

    public Guid SeriesId { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public PlotThreadKind Kind { get; private set; }
    public PlotThreadStatus Status { get; private set; } = PlotThreadStatus.Open;
    /// <summary>Chương của S còn hiệu lực gần nhất.</summary>
    public Guid OpenedInChapterId { get; private set; }
    /// <summary>N1, N2: lưu theo số chương, decimal(5,1).</summary>
    public decimal? PlannedPayoffChapter { get; private set; }
    public Guid? ResolvedInChapterId { get; private set; }
    /// <summary>P đã đưa tuyến sang Resolved; rút đúng P này thì tuyến về Open (§11-A2).</summary>
    public Guid? ResolvedByBeatId { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public string? AbandonReason { get; private set; }
    public string? ReopenReason { get; private set; }
    public uint RowVersion { get; private set; }

    public ICollection<PlotThreadBeat> Beats { get; private set; } = [];

    private PlotThread() { }

    /// <summary>L5: tuyến mở bằng đúng một S.</summary>
    public static PlotThread Create(
        Guid seriesId, string title, PlotThreadKind kind, Guid ownerUserId, BeatAnchor setup, decimal? plannedPayoffChapter)
    {
        var thread = new PlotThread { SeriesId = seriesId, Kind = kind, OwnerUserId = ownerUserId };
        thread.UpdateDetails(title, kind);
        thread.AddBeat(PlotBeatKind.Setup, setup, ownerUserId, _ => default);
        if (plannedPayoffChapter is { } planned)
            thread.MovePlannedPayoff(planned, _ => new ReadingPosition(setup.Chapter.ChapterNumber, null));
        return thread;
    }

    /// <summary>
    /// COL-04: chép tuyến sang Series khác với các dấu mốc còn hiệu lực có chương trong <paramref name="chapterMap"/>.
    /// Null khi chương của S không được chép. P không được chép thì tuyến về Open.
    /// </summary>
    public PlotThread? CopyTo(Guid seriesId, IReadOnlyDictionary<Guid, Guid> chapterMap, IReadOnlyDictionary<Guid, Guid> lineMap)
    {
        if (!chapterMap.TryGetValue(OpenedInChapterId, out var openedIn)) return null;
        var copy = new PlotThread
        {
            SeriesId = seriesId,
            Title = Title,
            Kind = Kind,
            Status = Status,
            OpenedInChapterId = openedIn,
            PlannedPayoffChapter = PlannedPayoffChapter,
            OwnerUserId = OwnerUserId,
            AbandonReason = AbandonReason,
            ReopenReason = ReopenReason
        };
        foreach (var beat in LiveBeats.Where(b => chapterMap.ContainsKey(b.ChapterId)))
        {
            var lineId = beat.ScriptLineId is { } l && lineMap.TryGetValue(l, out var mapped) ? mapped : (Guid?)null;
            var beatCopy = new PlotThreadBeat(copy.Id, beat.BeatKind, chapterMap[beat.ChapterId], lineId,
                lineId is null ? null : beat.QuotedText, beat.CreatedBy);
            copy.Beats.Add(beatCopy);
            if (beat.Id == ResolvedByBeatId)
            {
                copy.ResolvedByBeatId = beatCopy.Id;
                copy.ResolvedInChapterId = beatCopy.ChapterId;
            }
        }
        if (copy.Status == PlotThreadStatus.Resolved && copy.ResolvedByBeatId is null) copy.ClearResolution();
        return copy;
    }

    public IEnumerable<PlotThreadBeat> LiveBeats => Beats.Where(b => b.IsLive);

    public void UpdateDetails(string title, PlotThreadKind kind)
    {
        title = title?.Trim() ?? string.Empty;
        if (title.Length == 0) throw new ArgumentException("Tên tuyến không được để trống.", nameof(title));
        if (title.Length > TitleMaxLength) throw new ArgumentException($"Tên tuyến tối đa {TitleMaxLength} ký tự.", nameof(title));
        if (!Enum.IsDefined(kind)) throw new ArgumentException("Loại tuyến không hợp lệ.", nameof(kind));
        Title = title;
        Kind = kind;
    }

    /// <summary>
    /// Thêm dấu mốc. <paramref name="positionOf"/> trả vị trí đọc của dấu mốc đã có (N3). Trả cảnh báo L1, L9, L10 (không chặn).
    /// </summary>
    public IReadOnlyList<StoryWarning> AddBeat(
        PlotBeatKind kind, BeatAnchor anchor, Guid userId, Func<PlotThreadBeat, ReadingPosition> positionOf)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentException("Loại dấu mốc không hợp lệ.", nameof(kind));
        if (anchor.Chapter.SeriesId != SeriesId) throw new ArgumentException("Chương không thuộc Series của tuyến.", nameof(anchor));
        if (Status == PlotThreadStatus.Abandoned) throw new InvalidOperationException("Tuyến đã bỏ, không thêm dấu mốc.");
        if (Status == PlotThreadStatus.Resolved)
            throw new InvalidOperationException("L4: tuyến đã có P; mở lại tuyến trước khi thêm dấu mốc.");

        var live = LiveBeats.ToList();
        var setup = live.FirstOrDefault(b => b.BeatKind == PlotBeatKind.Setup);
        if (kind == PlotBeatKind.Setup && setup is not null)
            throw new InvalidOperationException("L5: tuyến đã có S, không thêm S thứ hai.");
        if (kind != PlotBeatKind.Setup && setup is null)
            throw new InvalidOperationException("L5: dấu mốc đầu của tuyến phải là S.");

        var quote = NormalizeQuote(anchor.QuotedText);
        if (anchor.Line is { } line)
        {
            if (line.ChapterId != anchor.Chapter.Id)
                throw new ArgumentException("L7: dòng được neo thuộc chương khác.", nameof(anchor));
            if (quote is not null && !Normalize(line.Text ?? line.DialogueText ?? line.StageDirection ?? "").Contains(quote, StringComparison.Ordinal))
                throw new ArgumentException("L6: đoạn trích không có trong dòng được neo.", nameof(anchor));
            if (live.Any(b => b.ScriptLineId == line.Id))
                throw new InvalidOperationException("B3: tuyến đã có dấu mốc còn hiệu lực trên dòng này.");
        }
        else if (quote is not null)
        {
            throw new ArgumentException("Đoạn trích cần neo vào một dòng kịch bản.", nameof(anchor));
        }

        var beat = new PlotThreadBeat(Id, kind, anchor.Chapter.Id, anchor.Line?.Id, quote, userId);
        Beats.Add(beat);
        var position = new ReadingPosition(anchor.Chapter.ChapterNumber, anchor.Line?.LineOrder);
        var warnings = new List<StoryWarning>();

        if (kind == PlotBeatKind.Setup)
        {
            OpenedInChapterId = anchor.Chapter.Id;
        }
        else if (kind == PlotBeatKind.Payoff)
        {
            // L3 thoả: có P mới chuyển Resolved
            Status = PlotThreadStatus.Resolved;
            ResolvedInChapterId = anchor.Chapter.Id;
            ResolvedByBeatId = beat.Id;
            if (position.CompareTo(positionOf(setup!)) < 0)
                warnings.Add(new("L1", "P đứng trước S theo thứ tự đọc."));
            // L9: không có dữ liệu "R đã giải"; R đặt sau P thì chắc chắn chưa được P giải
            if (Kind == PlotThreadKind.Mystery
                && live.Any(b => b.BeatKind == PlotBeatKind.RedHerring && positionOf(b).CompareTo(position) > 0))
                warnings.Add(new("L9", "Tuyến bí ẩn được trả trong khi còn R đứng sau P chưa được giải."));
            if (Kind == PlotThreadKind.Foreshadowing && live.All(b => b.BeatKind != PlotBeatKind.Hint))
                warnings.Add(new("L10", "Tuyến báo trước có P nhưng chưa có H; P có thể đến đột ngột."));
        }
        return warnings;
    }

    /// <summary>§11-A1: rút dấu mốc, lý do bắt buộc. Rút P đang giữ tuyến Resolved thì tuyến về Open (§11-A2).</summary>
    public void RetractBeat(Guid beatId, Guid userId, string reason)
    {
        reason = RequireReason(reason, "rút dấu mốc");
        var beat = Beats.FirstOrDefault(b => b.Id == beatId)
                   ?? throw new ArgumentException("Không tìm thấy dấu mốc của tuyến.", nameof(beatId));
        if (!beat.IsLive) throw new InvalidOperationException("Dấu mốc đã được rút.");
        beat.Retract(userId, reason);
        if (Status == PlotThreadStatus.Resolved && ResolvedByBeatId == beat.Id) ClearResolution();
    }

    /// <summary>L11: bỏ tuyến đang Open, lý do bắt buộc.</summary>
    public void Abandon(string reason)
    {
        reason = RequireReason(reason, "bỏ tuyến");
        if (Status != PlotThreadStatus.Open) throw new InvalidOperationException("Chỉ bỏ được tuyến đang mở.");
        Status = PlotThreadStatus.Abandoned;
        AbandonReason = reason;
    }

    /// <summary>§11-A2: cú lật, mở lại tuyến đã trả (Resolved → Open), lý do bắt buộc. Tuyến đã bỏ là trạng thái cuối (§7.3).</summary>
    public void Reopen(string reason)
    {
        reason = RequireReason(reason, "mở lại tuyến");
        if (Status != PlotThreadStatus.Resolved)
            throw new InvalidOperationException(Status == PlotThreadStatus.Abandoned
                ? "Tuyến đã bỏ là trạng thái cuối, không mở lại được."
                : "Tuyến đang mở.");
        ClearResolution();
        ReopenReason = reason;
    }

    /// <summary>B4: chương trả dự kiến không trước chương của mọi dấu mốc còn hiệu lực. Null = bỏ chương dự kiến.</summary>
    public void MovePlannedPayoff(decimal? chapterNumber, Func<PlotThreadBeat, ReadingPosition> positionOf)
    {
        if (chapterNumber is { } n)
        {
            if (n <= 0 || n >= 10000 || decimal.Round(n, 1) != n)
                throw new ArgumentException("Chương dự kiến phải là số dương, tối đa một chữ số thập phân (decimal(5,1)).", nameof(chapterNumber));
            var latest = LiveBeats.Select(b => positionOf(b).ChapterNumber).DefaultIfEmpty(0).Max();
            if (n < latest)
                throw new ArgumentException($"B4: chương dự kiến phải từ chương {latest} trở đi (chương của dấu mốc muộn nhất).", nameof(chapterNumber));
        }
        PlannedPayoffChapter = chapterNumber;
    }

    public bool HasLivePayoff => LiveBeats.Any(b => b.BeatKind == PlotBeatKind.Payoff);

    /// <summary>L13: tuyến đến hạn trong arc = Open, chương dự kiến là một chương của arc, chưa có P còn hiệu lực.</summary>
    public bool IsDueIn(IReadOnlySet<decimal> arcChapterNumbers) =>
        Status == PlotThreadStatus.Open && PlannedPayoffChapter is { } planned
        && arcChapterNumbers.Contains(planned) && !HasLivePayoff;

    private void ClearResolution()
    {
        Status = PlotThreadStatus.Open;
        ResolvedInChapterId = null;
        ResolvedByBeatId = null;
    }

    private static string RequireReason(string? reason, string action)
    {
        reason = reason?.Trim() ?? string.Empty;
        if (reason.Length == 0) throw new ArgumentException($"Cần lý do để {action}.", nameof(reason));
        if (reason.Length > ReasonMaxLength) throw new ArgumentException($"Lý do tối đa {ReasonMaxLength} ký tự.", nameof(reason));
        return reason;
    }

    /// <summary>B1: NFC, trim, gộp khoảng trắng. B2: 1–300 ký tự. Null nếu trống.</summary>
    public static string? NormalizeQuote(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var normalized = Normalize(text);
        if (normalized.Length > PlotThreadBeat.QuoteMaxLength)
            throw new ArgumentException($"B2: đoạn trích tối đa {PlotThreadBeat.QuoteMaxLength} ký tự.", nameof(text));
        return normalized;
    }

    private static string Normalize(string text) =>
        Regex.Replace(text.Normalize(NormalizationForm.FormC).Trim(), @"\s+", " ");
}
