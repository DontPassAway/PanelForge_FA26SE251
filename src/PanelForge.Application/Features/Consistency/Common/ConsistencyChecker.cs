using PanelForge.Domain.Entities.Story;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Consistency.Common;

public sealed record CheckLine(
    Guid Id, int LineOrder, string? Dialogue, string? StageDirection,
    Guid? SpeakerId, IReadOnlyList<Guid> LinkedEntryIds,
    Guid? PanelId = null, int? PanelReadingOrder = null, int? PageNumber = null,
    NarrationMode NarrationMode = NarrationMode.Present,
    /// <summary>Tên người nói Writer ghi (chưa chuẩn hoá); có tên mà không khớp mục Bible nào → SPEAKER_UNKNOWN.</summary>
    string? SpeakerLabel = null);

public sealed record CheckKnownBy(string? Character, Guid? CharacterId, int FromChapter);

/// <param name="FirstEffectiveChapter">Chương nhỏ nhất mà mục có revision hiệu lực (BR-15); null = chưa có revision.</param>
/// <param name="FirstLockedChapter">Chương nhỏ nhất mà mục có revision đã khoá (V1.2 character sheet); null = chưa khoá bản nào.</param>
public sealed record CheckEntry
{
    public Guid Id { get; init; }
    public string Name { get; init; }
    public BibleEntryCategory Category { get; init; }
    public bool IsCrowd { get; init; }
    public int? FirstEffectiveChapter { get; init; }
    public int? FirstLockedChapter { get; init; }
    public string? DetailsJson { get; init; }
    public int? DiesAtChapter { get; init; }
    public int? RevivesAtChapter { get; init; }
    public int? AvailableFromChapter { get; init; }
    public IReadOnlyList<CheckKnownBy>? KnownBy { get; init; }
    public string? Code { get; init; }
    public int? RevealedFromChapter { get; init; }

    public CheckEntry(
        Guid id, string name, BibleEntryCategory category,
        int? firstEffectiveChapter, int? firstLockedChapter = null,
        string? detailsJson = null, int? diesAtChapter = null, int? revivesAtChapter = null,
        int? availableFromChapter = null, IReadOnlyList<CheckKnownBy>? knownBy = null,
        string? code = null, int? revealedFromChapter = null, bool isCrowd = false)
    {
        Id = id;
        Name = name;
        Category = category;
        IsCrowd = isCrowd;
        FirstEffectiveChapter = firstEffectiveChapter;
        FirstLockedChapter = firstLockedChapter;
        DetailsJson = detailsJson;
        Code = code;

        int? parsedDies = diesAtChapter;
        int? parsedRevives = revivesAtChapter;
        int? parsedAvailable = availableFromChapter;
        int? parsedRevealed = revealedFromChapter;
        List<CheckKnownBy>? parsedKnownBy = knownBy != null ? new List<CheckKnownBy>(knownBy) : null;

        if (!string.IsNullOrWhiteSpace(detailsJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(detailsJson);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (parsedDies == null)
                    {
                        if (TryGetInt(root, "diesAtChapter", out var d) ||
                            TryGetInt(root, "deathChapter", out d) ||
                            TryGetInt(root, "diesAt", out d))
                            parsedDies = d;
                    }
                    if (parsedRevives == null)
                    {
                        if (TryGetInt(root, "revivesAtChapter", out var r) ||
                            TryGetInt(root, "revivalChapter", out r) ||
                            TryGetInt(root, "revivesAt", out r))
                            parsedRevives = r;
                    }
                    if (parsedAvailable == null)
                    {
                        if (TryGetInt(root, "availableFromChapter", out var a) ||
                            TryGetInt(root, "notBeforeChapter", out a) ||
                            TryGetInt(root, "availableFrom", out a))
                            parsedAvailable = a;
                    }
                    if (parsedRevealed == null)
                    {
                        if (TryGetInt(root, "revealedToReaderFromChapter", out var rev) ||
                            TryGetInt(root, "revealedFromChapter", out rev) ||
                            TryGetInt(root, "knownFromChapter", out rev))
                            parsedRevealed = rev;
                    }
                    if (parsedKnownBy == null && (root.TryGetProperty("knownBy", out var kb) || root.TryGetProperty("KnownBy", out kb)) && kb.ValueKind == JsonValueKind.Array)
                    {
                        parsedKnownBy = new List<CheckKnownBy>();
                        foreach (var item in kb.EnumerateArray())
                        {
                            if (item.ValueKind == JsonValueKind.Object)
                            {
                                string? charName = null;
                                Guid? charId = null;
                                int fromCh = 1;
                                if (item.TryGetProperty("character", out var c) || item.TryGetProperty("Character", out c))
                                    charName = c.GetString();
                                if ((item.TryGetProperty("characterId", out var ci) || item.TryGetProperty("CharacterId", out ci)) && ci.TryGetGuid(out var g))
                                    charId = g;
                                if (TryGetInt(item, "fromChapter", out var fc) || TryGetInt(item, "FromChapter", out fc))
                                    fromCh = fc;
                                parsedKnownBy.Add(new CheckKnownBy(charName, charId, fromCh));
                            }
                        }
                    }
                }
            }
            catch (JsonException) { }
        }

        DiesAtChapter = parsedDies;
        RevivesAtChapter = parsedRevives;
        AvailableFromChapter = parsedAvailable;
        RevealedFromChapter = parsedRevealed;
        KnownBy = parsedKnownBy;
    }

    private static bool TryGetInt(JsonElement el, string propName, out int value)
    {
        value = 0;
        return (el.TryGetProperty(propName, out var p) ||
                (propName.Length > 0 && el.TryGetProperty(char.ToUpperInvariant(propName[0]) + propName[1..], out p)))
               && p.TryGetInt32(out value);
    }
}

public sealed record CheckBeat(Guid Id, Guid ThreadId, PlotBeatKind Kind, decimal Chapter, int? LineOrder, Guid? LineId);
public sealed record CheckThread(Guid Id, string Title, PlotThreadStatus Status, decimal? PlannedPayoffChapter);

public sealed record DetectedFinding(
    string RuleCode, ConsistencyFindingSeverity Severity, string Message, string? Evidence,
    Guid? ScriptLineId, Guid? BibleEntryId, Guid? StoryAnchorId = null)
{
    /// <summary>
    /// Định danh "cùng một lỗi" qua các lần chạy = luật + dòng + mục Bible. KHÔNG băm câu chữ: sửa chữ trong dòng mà lỗi
    /// vẫn còn thì vẫn là lỗi cũ (giữ triage Ignored/Rejected, BR-21), không thành lỗi mới kèm "đã sửa" giả cho lỗi cũ.
    /// </summary>
    public string Fingerprint => FingerprintOf(RuleCode, ScriptLineId, StoryAnchorId ?? BibleEntryId);

    // Ô giữa từng là mã luật tự tạo (đã bỏ, Q56); giữ ô trống để vân tay của lỗi cũ không đổi.
    public static string FingerprintOf(string ruleCode, Guid? scriptLineId, Guid? bibleEntryId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{ruleCode}||{scriptLineId}|{bibleEntryId}"))).ToLowerInvariant();
}

/// <summary>
/// Tầng 1 của kiểm tra nhất quán (CF3): luật tất định bằng code trên script của một chương, so với Series Bible
/// có hiệu lực ở chương đó. Không đọc hiểu văn bản tự do (việc của tầng LLM).
/// </summary>
public static class ConsistencyChecker
{
    public const string SpeakerMissing = "SPEAKER_MISSING";
    public const string SpeakerUnknown = "SPEAKER_UNKNOWN";
    public const string SpeakerNotCharacter = "SPEAKER_NOT_CHARACTER";
    public const string EntryNotYetEffective = "ENTRY_NOT_YET_EFFECTIVE";
    public const string CharacterNotLocked = "CHARACTER_NOT_LOCKED";
    public const string RulePattern = "RULE_PATTERN";
    public const string DialogueTooLong = "DIALOGUE_TOO_LONG";
    public const string CharacterAfterDeath = "CHARACTER_AFTER_DEATH";
    public const string PropNotBefore = "PROP_NOT_BEFORE";
    public const string KnowledgeBeforeReveal = "KNOWLEDGE_BEFORE_REVEAL";
    public const string CharacterTwoPlaces = "CHARACTER_TWO_PLACES";
    public const string ThreadPayoffBeforeSetup = "THREAD_PAYOFF_BEFORE_SETUP";
    public const string ThreadOverdue = "THREAD_OVERDUE";
    public const string ReadingOrderWrong = "READING_ORDER_WRONG";
    public const string VisualCharacterDeviation = "VISUAL_CHARACTER_DEVIATION";
    public const string ImageInconsistency = "IMAGE_INCONSISTENCY";
    public const string AiContinuityPrefix = "AI_CONTINUITY";
    public const decimal DefaultVisualSimilarityThreshold = 0.75m;
    /// <summary>Tên tính năng trong sổ token của mỗi lượt AI so ảnh.</summary>
    public const string ImageCheckFeature = "Consistency.ImageConsistencyCheck";

    public static bool IsAiOrVisualFinding(string ruleCode) =>
        ruleCode == VisualCharacterDeviation || ruleCode == ImageInconsistency ||
        ruleCode.StartsWith(AiContinuityPrefix, StringComparison.Ordinal);

    public static List<DetectedFinding> Check(
        decimal chapterNumber, IReadOnlyList<CheckLine> lines, IReadOnlyDictionary<Guid, CheckEntry> entries,
        IReadOnlyList<StoryFact>? facts = null, IReadOnlyDictionary<decimal, int?>? chapterOrders = null,
        IReadOnlyList<CheckThread>? threads = null, IReadOnlyList<CheckBeat>? beats = null)
    {
        var found = new List<DetectedFinding>();
        var notLockedReported = new HashSet<Guid>();
        var useFacts = facts is { Count: > 0 };
        int CompareBoundary(decimal boundary)
        {
            if (chapterOrders?.GetValueOrDefault(chapterNumber) is int current &&
                chapterOrders.GetValueOrDefault(boundary) is int other)
                return current.CompareTo(other);
            return chapterNumber.CompareTo(boundary);
        }

        facts ??= [];
        var active = facts.Where(f => CompareBoundary(f.FromChapter) >= 0 &&
            (f.ToChapter is not decimal end || CompareBoundary(end) < 0)).ToList();
        var knowledgeTargets = facts.Where(f => f.Predicate == "Knows").Select(f => f.ObjectEntryId).ToHashSet();
        var known = active.Where(f => f.Predicate == "Knows").Select(f => (f.SubjectEntryId, f.ObjectEntryId)).ToHashSet();
        var status = active.Where(f => f.Predicate == "Status").Select(f => (f.SubjectEntryId, f.Value)).ToHashSet();
        var props = facts.Where(f => f.Predicate == "Status" && f.Value == "Available").Select(f => f.SubjectEntryId).ToHashSet();
        var places = new Dictionary<Guid, Guid>();
        CheckThreads(chapterNumber, threads, beats, found);
        CheckLine? prevPanelLine = null;

        foreach (var line in lines.OrderBy(l => l.LineOrder))
        {
            var where = $"Dòng {line.LineOrder}";
            var text = Quote(line);

            if (!string.IsNullOrWhiteSpace(line.Dialogue) && line.SpeakerId is null)
            {
                // Có ghi tên người nói nhưng không khớp mục Bible nào (gõ sai tên, nhân vật chưa thêm vào Bible) khác hẳn
                // việc chưa ghi người nói: phải sửa tên hoặc thêm nhân vật, nên chặn duyệt như người nói lạ.
                if (!string.IsNullOrWhiteSpace(line.SpeakerLabel))
                    found.Add(new(SpeakerUnknown, ConsistencyFindingSeverity.Blocking,
                        $"{where}: người nói \"{line.SpeakerLabel.Trim()}\" không có trong Series Bible.",
                        text, line.Id, null));
                else
                    found.Add(new(SpeakerMissing, ConsistencyFindingSeverity.Warning,
                        $"{where}: lời thoại chưa có nhân vật nói.", text, line.Id, null));
            }

            if (line.SpeakerId is { } speakerId)
            {
                if (!entries.TryGetValue(speakerId, out var speaker))
                    found.Add(new(SpeakerUnknown, ConsistencyFindingSeverity.Blocking,
                        $"{where}: nhân vật nói không có trong Series Bible.", text, line.Id, speakerId));
                else if (speaker.Category != BibleEntryCategory.Character)
                    found.Add(new(SpeakerNotCharacter, ConsistencyFindingSeverity.Blocking,
                        $"{where}: \"{speaker.Name}\" là {speaker.Category}, không phải nhân vật nên không thể nói.",
                        text, line.Id, speakerId));
                else
                {
                    // CHARACTER_AFTER_DEATH: nhân vật đã chết từ chương X vẫn xuất hiện hay nói
                    // Ngoại lệ có chủ ý (Flashback / Dream / Imagination): không phạt vì là hồi tưởng quá khứ hoặc giấc mơ
                    if (!useFacts && line.NarrationMode is not (NarrationMode.Flashback or NarrationMode.Dream or NarrationMode.Imagination))
                    {
                        if (speaker.DiesAtChapter is { } diesAt && chapterNumber > diesAt
                            && !(speaker.RevivesAtChapter is { } revives && chapterNumber >= revives))
                        {
                            var sev = line.NarrationMode == NarrationMode.UnreliableNarrator
                                ? ConsistencyFindingSeverity.Warning
                                : ConsistencyFindingSeverity.Blocking;

                            found.Add(new(CharacterAfterDeath, sev,
                                $"{where}: nhân vật \"{speaker.Name}\" đã chết từ chương {diesAt}, không thể xuất hiện hay nói ở chương {chapterNumber}.",
                                text, line.Id, speakerId));
                        }
                    }
                }
            }

            // Mục Bible được dòng nhắc tới (người nói + liên kết): phải còn dùng và đã có hiệu lực ở chương này
            var mentioned = line.SpeakerId is { } s ? line.LinkedEntryIds.Append(s) : line.LinkedEntryIds;
            if (line.NarrationMode == NarrationMode.Present)
            {
                var locations = line.LinkedEntryIds.Distinct().Where(id => entries.GetValueOrDefault(id)?.Category == BibleEntryCategory.Location).ToList();
                foreach (var character in mentioned.Distinct().Where(id => entries.GetValueOrDefault(id)?.Category == BibleEntryCategory.Character))
                {
                    if (useFacts && status.Contains((character, "Dead")) && !status.Contains((character, "Alive")))
                        found.Add(new(CharacterAfterDeath, ConsistencyFindingSeverity.Blocking,
                            $"{where}: {entries[character].Name} đã chết ở chương này.", text, line.Id, character));
                    // A stage direction explicitly linking character and destination records a move.
                    if (locations.Count != 1) continue;
                    var destination = locations[0];
                    var moving = !string.IsNullOrWhiteSpace(line.StageDirection) && line.LinkedEntryIds.Contains(character);
                    if (!moving && places.TryGetValue(character, out var previous) && previous != destination)
                        found.Add(new(CharacterTwoPlaces, ConsistencyFindingSeverity.Warning,
                            $"{entries[character].Name}: từ {entries[previous].Name} đến {entries[destination].Name} nhưng thiếu chỉ dẫn di chuyển.", text, line.Id, character));
                    places[character] = destination;
                }
            }
            foreach (var entryId in mentioned.Distinct())
            {
                if (!entries.TryGetValue(entryId, out var entry)) continue;
                if (entry.FirstEffectiveChapter is { } first && first > chapterNumber)
                    found.Add(new(EntryNotYetEffective, ConsistencyFindingSeverity.Blocking,
                        $"{where}: \"{entry.Name}\" chỉ có hiệu lực từ chương {first}, chưa xuất hiện ở chương {chapterNumber}.",
                        text, line.Id, entryId));
                // Mục có thiết kế hình đã có hiệu lực nhưng chưa có bản khoá: AI không dùng làm tham chiếu. Báo một lần mỗi mục/chương (quần chúng được miễn).
                if (entry.Category is BibleEntryCategory.Character or BibleEntryCategory.Location or BibleEntryCategory.Prop
                    && entry.FirstEffectiveChapter <= chapterNumber
                    && !entry.IsCrowd
                    && !(entry.FirstLockedChapter <= chapterNumber) && notLockedReported.Add(entryId))
                    found.Add(new(CharacterNotLocked, ConsistencyFindingSeverity.Warning,
                        $"\"{entry.Name}\" chưa có bản thiết kế được Editor khoá canon ở chương {chapterNumber}: AI sẽ không dùng mục này làm tham chiếu.",
                        entry.Name, null, entryId));
            }

            // PROP_NOT_BEFORE & KNOWLEDGE_BEFORE_REVEAL trên các liên kết kịch bản (LinkedEntryIds)
            foreach (var entryId in line.LinkedEntryIds.Distinct())
            {
                if (!entries.TryGetValue(entryId, out var entry)) continue;

                if (useFacts && line.NarrationMode == NarrationMode.Present)
                {
                    if (entry.Category == BibleEntryCategory.Prop && props.Contains(entryId) && !status.Contains((entryId, "Available")))
                        found.Add(new(PropNotBefore, ConsistencyFindingSeverity.Blocking,
                            $"{where}: đạo cụ {entry.Name} chưa có ở chương này.", text, line.Id, entryId));
                    if (line.SpeakerId is Guid speaker && entries.GetValueOrDefault(speaker)?.Category == BibleEntryCategory.Character &&
                        knowledgeTargets.Contains(entryId) && !known.Contains((speaker, entryId)))
                        found.Add(new(KnowledgeBeforeReveal, ConsistencyFindingSeverity.Blocking,
                            $"{where}: {entries[speaker].Name} chưa biết về {entry.Name}.", text, line.Id, entryId));
                }

                // PROP_NOT_BEFORE: Đạo cụ/sự kiện không được xuất hiện trước chương X
                // Ngoại lệ có chủ ý (Dream / Imagination): giấc mơ không làm đạo cụ thực sự xuất hiện trong mạch truyện
                if (!useFacts && line.NarrationMode is not (NarrationMode.Dream or NarrationMode.Imagination))
                {
                    if (entry.AvailableFromChapter is { } notBefore && chapterNumber < notBefore)
                    {
                        var sev = line.NarrationMode == NarrationMode.UnreliableNarrator
                            ? ConsistencyFindingSeverity.Warning
                            : ConsistencyFindingSeverity.Blocking;

                        found.Add(new(PropNotBefore, sev,
                            $"{where}: đạo cụ/sự kiện \"{entry.Name}\" không được xuất hiện trước chương {notBefore} (chương hiện tại: {chapterNumber}).",
                            text, line.Id, entryId));
                    }
                }

                // KNOWLEDGE_BEFORE_REVEAL: Nhân vật nhắc điều chưa được biết
                // Ngoại lệ có chủ ý (Dream / Imagination / Lie / Rumor):
                // Giấc mơ không làm nhân vật biết thật; Lời nói dối hoặc tin đồn là tuyên bố của nhân vật, không phải sự thật thế giới
                if (line.NarrationMode is not (NarrationMode.Dream or NarrationMode.Imagination or NarrationMode.Lie or NarrationMode.Rumor))
                {
                    if (line.SpeakerId is { } spkId && entries.TryGetValue(spkId, out var speaker))
                    {
                        var sev = line.NarrationMode == NarrationMode.UnreliableNarrator
                            ? ConsistencyFindingSeverity.Warning
                            : ConsistencyFindingSeverity.Blocking;

                        if (!useFacts && entry.KnownBy is { Count: > 0 } knownList)
                        {
                            var ruleForSpeaker = knownList.FirstOrDefault(k =>
                                (k.CharacterId.HasValue && k.CharacterId == speaker.Id) ||
                                (!string.IsNullOrWhiteSpace(k.Character) &&
                                 (string.Equals(k.Character, speaker.Name, StringComparison.OrdinalIgnoreCase) ||
                                  (!string.IsNullOrWhiteSpace(speaker.Code) && string.Equals(k.Character, speaker.Code, StringComparison.OrdinalIgnoreCase)))));

                            if (ruleForSpeaker is null)
                            {
                                found.Add(new(KnowledgeBeforeReveal, sev,
                                    $"{where}: nhân vật \"{speaker.Name}\" chưa từng được biết về \"{entry.Name}\" theo Series Bible.",
                                    text, line.Id, entryId));
                            }
                            else if (chapterNumber < ruleForSpeaker.FromChapter)
                            {
                                found.Add(new(KnowledgeBeforeReveal, sev,
                                    $"{where}: nhân vật \"{speaker.Name}\" chỉ được biết về \"{entry.Name}\" từ chương {ruleForSpeaker.FromChapter}, chưa biết ở chương {chapterNumber}.",
                                    text, line.Id, entryId));
                            }
                        }
                        else if (!knowledgeTargets.Contains(entryId) && entry.RevealedFromChapter is { } revFrom && chapterNumber < revFrom)
                        {
                            found.Add(new(KnowledgeBeforeReveal, sev,
                                $"{where}: nhân vật \"{speaker.Name}\" nhắc tới \"{entry.Name}\" trước khi được tiết lộ (từ chương {revFrom}).",
                                text, line.Id, entryId));
                        }
                    }
                }
            }

            // READING_ORDER_WRONG: kiểm tra thứ tự panel gắn với dòng thoại so với thứ tự kịch bản
            if (line.PanelId.HasValue && (line.PanelReadingOrder.HasValue || line.PageNumber.HasValue))
            {
                if (prevPanelLine is not null && prevPanelLine.PanelId != line.PanelId)
                {
                    var prevPage = prevPanelLine.PageNumber ?? 1;
                    var currPage = line.PageNumber ?? 1;
                    var prevOrder = prevPanelLine.PanelReadingOrder ?? 0;
                    var currOrder = line.PanelReadingOrder ?? 0;

                    if (currPage < prevPage || (currPage == prevPage && currOrder < prevOrder))
                    {
                        found.Add(new(ReadingOrderWrong, ConsistencyFindingSeverity.Warning,
                            $"{where}: thứ tự đọc của panel (Trang {currPage}, thứ tự {currOrder}) đứng trước panel của dòng kịch bản trước (Trang {prevPage}, thứ tự {prevOrder}).",
                            text, line.Id, null));
                    }
                }
                prevPanelLine = line;
            }
        }
        return found;
    }

    private static void CheckThreads(decimal chapterNumber, IReadOnlyList<CheckThread>? threads,
        IReadOnlyList<CheckBeat>? beats, List<DetectedFinding> found)
    {
        var beatsByThread = (beats ?? []).ToLookup(b => b.ThreadId);
        foreach (var thread in threads ?? [])
        {
            if (thread.Status == PlotThreadStatus.Open && thread.PlannedPayoffChapter < chapterNumber)
                found.Add(new(ThreadOverdue, ConsistencyFindingSeverity.Warning,
                    $"Tuyến truyện '{thread.Title}' đã quá hạn trả ở chương {thread.PlannedPayoffChapter}.", null, null, null, thread.Id));
            var live = beatsByThread[thread.Id];
            var setup = live.Where(b => b.Kind == PlotBeatKind.Setup)
                .OrderBy(b => new ReadingPosition(b.Chapter, b.LineOrder)).FirstOrDefault();
            if (setup is null) continue;
            foreach (var payoff in live.Where(b => b.Kind == PlotBeatKind.Payoff && b.Chapter == chapterNumber))
                if (new ReadingPosition(payoff.Chapter, payoff.LineOrder).CompareTo(new(setup.Chapter, setup.LineOrder)) < 0)
                    found.Add(new(ThreadPayoffBeforeSetup, ConsistencyFindingSeverity.Warning,
                        $"Tuyến truyện '{thread.Title}' có dấu mốc Payoff đứng trước Setup.", null, payoff.LineId, null, payoff.Id));
        }
    }

    private static string Quote(CheckLine l) =>
        string.Join(" / ", new[] { l.Dialogue, l.StageDirection }.Where(s => !string.IsNullOrWhiteSpace(s)));
}
