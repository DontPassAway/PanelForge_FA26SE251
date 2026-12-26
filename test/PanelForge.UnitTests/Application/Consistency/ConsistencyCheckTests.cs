using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Consistency.Commands;
using PanelForge.Application.Features.Consistency.Common;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using PanelForge.Domain.Entities.Story;
using Xunit;

namespace PanelForge.UnitTests.Application.Consistency;

/// <summary>CF3 bước 4–5: kiểm tra nhất quán bằng code, ghép finding theo fingerprint, triage (BR-15, BR-21).</summary>
public class ConsistencyCheckTests
{
    private sealed class Fixture
    {
        public readonly PanelForgeDbContext Db = InMemoryDb.Create();
        public readonly Guid UserId = Guid.NewGuid();
        public readonly Chapter Chapter;
        public readonly BibleEntry Mira;
        public readonly BibleEntry Lighthouse;
        public readonly BibleEntry FutureVillain;

        public Fixture()
        {
            var seriesId = Guid.NewGuid();
            Chapter = Chapter.Create(seriesId, 1);
            var bible = SeriesBible.Create(seriesId, Guid.NewGuid(), "Bible");
            Mira = bible.AddEntry(BibleEntryCategory.Character, "MIRA", "Mira", "Nhân vật chính");
            Mira.AddRevision("v1", "{}", "h1", isInitialVersion: true).Lock(UserId);
            Lighthouse = bible.AddEntry(BibleEntryCategory.Location, "LIGHTHOUSE", "Hải đăng", "Bối cảnh");
            Lighthouse.AddRevision("v1", "{}", "hl1", isInitialVersion: true).Lock(UserId);
            FutureVillain = bible.AddEntry(BibleEntryCategory.Character, "VILLAIN", "Kẻ phản diện", "Xuất hiện từ chương 3", detailsJson: """{"availableFromChapter": 3}""");
            FutureVillain.AddRevision("v1", "{}", "h2", isInitialVersion: true).Lock(UserId);

            Db.Chapters.Add(Chapter);
            Db.SeriesBibles.Add(bible);
            Db.SaveChanges();
        }

        public ScriptLine Line(int order, string? dialogue, string? speaker = null, string? direction = null)
        {
            var line = ScriptLine.Create(Chapter.Id, order, dialogue, direction, speakerLabel: speaker);
            Db.ScriptLines.Add(line);
            Db.SaveChanges();
            return line;
        }

        public Task<Result<PanelForge.Application.Features.Consistency.Models.ConsistencyCheckResultDto>> Run() =>
            new RunConsistencyCheckCommandHandler(Db).Handle(new RunConsistencyCheckCommand(Chapter.Id, UserId), default);
    }

    [Fact]
    public async Task Check_FindsBuiltInViolations_WithEvidence()
    {
        var f = new Fixture();
        f.Line(1, "Chào chú!", "Mira");                 // hợp lệ
        f.Line(2, "Ai đó?");                                // SPEAKER_MISSING
        f.Line(3, "Ta là ngọn hải đăng.", "Hải đăng"); // SPEAKER_NOT_CHARACTER
        f.Line(4, "Ha ha ha.", "Kẻ phản diện");         // ENTRY_NOT_YET_EFFECTIVE (chương 3 > 1)

        var result = await f.Run();

        result.IsSuccess.Should().BeTrue();
        result.Value!.Findings.Select(x => x.RuleCode).Should().BeEquivalentTo(
            ConsistencyChecker.SpeakerMissing, ConsistencyChecker.SpeakerNotCharacter, ConsistencyChecker.EntryNotYetEffective);
        result.Value.NewCount.Should().Be(3);
        result.Value.BlockingOpenCount.Should().Be(2);
        result.Value.Findings.Should().OnlyContain(x => x.Status == ConsistencyFindingStatus.Open && x.Evidence != null);
    }

    [Fact]
    public async Task Check_LabeledSpeakerNotInBible_IsUnknownAndBlocking_NotMissing()
    {
        var f = new Fixture();
        f.Line(1, "Cháu chào bà!", "Bà lão");   // có ghi tên nhưng Bible không có mục "Bà lão"
        f.Line(2, "Ai đó?");                     // không ghi tên

        var result = await f.Run();

        var byCode = result.Value!.Findings.ToDictionary(x => x.RuleCode);
        byCode.Keys.Should().BeEquivalentTo([ConsistencyChecker.SpeakerUnknown, ConsistencyChecker.SpeakerMissing]);
        byCode[ConsistencyChecker.SpeakerUnknown].Severity.Should().Be(ConsistencyFindingSeverity.Blocking);
        byCode[ConsistencyChecker.SpeakerUnknown].Message.Should().Contain("\"Bà lão\"").And.Contain("không có trong Series Bible");
        byCode[ConsistencyChecker.SpeakerMissing].Severity.Should().Be(ConsistencyFindingSeverity.Warning);
    }

    [Fact]
    public async Task Check_CharacterWithoutLockedSheet_IsOneNonBlockingWarningPerChapter()
    {
        var f = new Fixture();
        var draft = f.Db.SeriesBibles.Local.Single().AddEntry(BibleEntryCategory.Character, "NAM", "Nam", "Bạn của Mira");
        draft.AddRevision("v1", "{}", "h3", isInitialVersion: true);
        f.Db.BibleEntries.Add(draft);
        await f.Db.SaveChangesAsync();
        f.Line(1, "Chào Mira!", "Mira");
        f.Line(2, "Đi đâu đấy?", "Mira");

        f.Db.ScriptLineBibleLinks.Add(ScriptLineBibleLink.Create(f.Db.ScriptLines.OrderBy(l => l.LineOrder).First().Id, draft.Id));
        f.Db.ScriptLineBibleLinks.Add(ScriptLineBibleLink.Create(f.Db.ScriptLines.OrderBy(l => l.LineOrder).Last().Id, draft.Id));
        await f.Db.SaveChangesAsync();

        var result = await f.Run();

        var finding = result.Value!.Findings.Should().ContainSingle().Which;
        finding.RuleCode.Should().Be(ConsistencyChecker.CharacterNotLocked);
        finding.Severity.Should().Be(ConsistencyFindingSeverity.Warning);
        finding.BibleEntryId.Should().Be(draft.Id);
        result.Value.BlockingOpenCount.Should().Be(0, "chưa khoá không chặn duyệt chương");
    }

    [Fact]
    public async Task Rerun_KeepsIgnored_ResolvesConfirmedFixed_AndStalesOpen()
    {
        var f = new Fixture();
        var missing = f.Line(1, "Ai đó?");
        f.Line(2, "Ta là ngọn hải đăng.", "Hải đăng");
        var villainLine = f.Line(3, "Ha ha ha.", "Kẻ phản diện");
        var first = await f.Run();
        var byCode = first.Value!.Findings.ToDictionary(x => x.RuleCode);

        var triage = new TriageConsistencyFindingCommandHandler(f.Db);
        (await triage.Handle(new(f.Chapter.Id, byCode[ConsistencyChecker.SpeakerNotCharacter].Id, f.UserId,
            ConsistencyFindingStatus.Ignored, "Hải đăng biết nói trong giấc mơ của Mira"), default)).IsSuccess.Should().BeTrue();
        (await triage.Handle(new(f.Chapter.Id, byCode[ConsistencyChecker.SpeakerMissing].Id, f.UserId,
            ConsistencyFindingStatus.Confirmed, null), default)).IsSuccess.Should().BeTrue();

        // Writer sửa: bỏ dòng thiếu người nói và dòng phản diện xuất hiện sớm
        f.Db.ScriptLines.Remove(missing);
        f.Db.ScriptLines.Remove(villainLine);
        await f.Db.SaveChangesAsync();

        var second = await f.Run();

        var after = second.Value!.Findings.ToDictionary(x => x.RuleCode, x => x.Status);
        after[ConsistencyChecker.SpeakerNotCharacter].Should().Be(ConsistencyFindingStatus.Ignored, "đã bỏ qua thì không báo lại");
        after[ConsistencyChecker.SpeakerMissing].Should().Be(ConsistencyFindingStatus.Resolved);
        after[ConsistencyChecker.EntryNotYetEffective].Should().Be(ConsistencyFindingStatus.Stale);
        second.Value.NewCount.Should().Be(0);
        second.Value.OpenCount.Should().Be(0);
    }

    /// <summary>Fingerprint = luật + dòng + mục Bible: sửa chữ mà lỗi vẫn còn thì vẫn là lỗi cũ, giữ triage và làm mới bằng chứng.</summary>
    [Fact]
    public async Task Rerun_AfterRewordingLine_KeepsSameFindingAndTriage_RefreshesEvidence()
    {
        var f = new Fixture();
        var line = f.Line(1, "Ta là ngọn hải đăng.", "Hải đăng");
        var first = await f.Run();
        var finding = first.Value!.Findings.Single();
        (await new TriageConsistencyFindingCommandHandler(f.Db).Handle(new(f.Chapter.Id, finding.Id, f.UserId,
            ConsistencyFindingStatus.Ignored, "Hải đăng biết nói trong giấc mơ"), default)).IsSuccess.Should().BeTrue();

        line.UpdateContent("Ta vẫn là ngọn hải đăng thôi.", null, speakerLabel: "Hải đăng");
        await f.Db.SaveChangesAsync();
        var second = await f.Run();

        second.Value!.NewCount.Should().Be(0, "sửa chữ không sinh lỗi mới");
        var same = second.Value.Findings.Should().ContainSingle().Which;
        same.Id.Should().Be(finding.Id);
        same.Status.Should().Be(ConsistencyFindingStatus.Ignored, "quyết định của Editor không bị mất (BR-21)");
        same.Evidence.Should().Contain("Ta vẫn là ngọn hải đăng thôi.");
    }

    /// <summary>
    /// Dữ kiện mạch truyện đọc từ bản chương đang gắn, không phải bản Canon mới nhất: v1 (chương này gắn) tiết lộ bí mật từ
    /// chương 1, v2 (mới nhất, chép lên cấp mục) đổi thành chương 5. Gắn v1 → không lỗi; gắn v2 → KNOWLEDGE_BEFORE_REVEAL.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Check_ReadsTimelineFactsFromChapterBoundRevision(bool bindLatest, bool expectFinding)
    {
        var f = new Fixture();
        var bible = f.Db.SeriesBibles.Local.Single();
        var sword = bible.AddEntry(BibleEntryCategory.Prop, "SWORD", "Kiếm cổ", "Thanh kiếm",
            detailsJson: """{"revealedFromChapter": 5}""");
        var v1 = sword.AddRevision("v1", """{"DetailsJson":"{\"revealedFromChapter\": 1}"}""", "hs1", isInitialVersion: true);
        v1.Lock(f.UserId);
        var v2 = sword.AddRevision("v2", """{"DetailsJson":"{\"revealedFromChapter\": 5}"}""", "hs2");
        v2.Lock(f.UserId);
        f.Db.BibleEntries.Add(sword);
        f.Db.ChapterBibleBindings.Add(ChapterBibleBinding.Create(f.Chapter.Id, sword.Id, bindLatest ? v2.Id : v1.Id,
            ChapterBibleBindingSource.Speaker, chosenByWriter: true));
        await f.Db.SaveChangesAsync();
        var line = f.Line(1, "Thanh kiếm cổ đây rồi.", "Mira");
        f.Db.ScriptLineBibleLinks.Add(ScriptLineBibleLink.Create(line.Id, sword.Id));
        await f.Db.SaveChangesAsync();

        var result = await f.Run();

        result.Value!.Findings.Any(x => x.RuleCode == ConsistencyChecker.KnowledgeBeforeReveal).Should().Be(expectFinding);
    }

    /// <summary>BR-01/BR-21: quyết định triage không mất khi lỗi đóng rồi mở lại; mọi lần đổi trạng thái là một sự kiện append-only.</summary>
    [Fact]
    public async Task TriageThenFixThenRegress_KeepsFullAppendOnlyHistory()
    {
        var f = new Fixture();
        var line = f.Line(1, "Ta là ngọn hải đăng.", "Hải đăng");
        var finding = (await f.Run()).Value!.Findings.Single();
        (await new TriageConsistencyFindingCommandHandler(f.Db).Handle(new(f.Chapter.Id, finding.Id, f.UserId,
            ConsistencyFindingStatus.Confirmed, "Lỗi thật, Writer sửa"), default)).IsSuccess.Should().BeTrue();

        line.UpdateContent("Ta là ngọn hải đăng.", null, speakerLabel: "Mira");   // Writer sửa → Resolved
        await f.Db.SaveChangesAsync();
        await f.Run();
        line.UpdateContent("Ta là ngọn hải đăng.", null, speakerLabel: "Hải đăng"); // sửa nhầm lại → mở lại
        await f.Db.SaveChangesAsync();
        var reopened = (await f.Run()).Value!.Findings.Single();

        reopened.Status.Should().Be(ConsistencyFindingStatus.Open);
        reopened.TriageNote.Should().BeNull("trạng thái hiện tại đã mở lại");
        var history = await f.Db.Set<ConsistencyFindingEvent>().Where(e => e.FindingId == finding.Id).OrderBy(e => e.At).ToListAsync();
        history.Select(e => (e.FromStatus, e.ToStatus)).Should().Equal(
            (ConsistencyFindingStatus.Open, ConsistencyFindingStatus.Confirmed),
            (ConsistencyFindingStatus.Confirmed, ConsistencyFindingStatus.Resolved),
            (ConsistencyFindingStatus.Resolved, ConsistencyFindingStatus.Open));
        history[0].Note.Should().Be("Lỗi thật, Writer sửa");
        history[0].ByUserId.Should().Be(f.UserId);
        history[1].ByUserId.Should().BeNull("lượt kiểm lại là hệ thống");
    }

    /// <summary>BR-15: bản đang được chương gắn không xoá được (trước đây vướng khoá ngoại Restrict → 500).</summary>
    [Fact]
    public async Task DeleteRevision_BoundToChapter_IsConflict_NotServerError()
    {
        var f = new Fixture();
        var draft = f.Mira.AddRevision("v2 nháp", "{}", "h-draft");
        f.Db.ChapterBibleBindings.Add(ChapterBibleBinding.Create(f.Chapter.Id, f.Mira.Id, draft.Id,
            ChapterBibleBindingSource.Speaker, chosenByWriter: true));
        await f.Db.SaveChangesAsync();

        var result = await new PanelForge.Application.Features.Bible.Commands.DeleteBibleEntryRevision.DeleteBibleEntryRevisionCommandHandler(f.Db)
            .Handle(new(f.Chapter.SeriesId, f.Mira.Id, draft.Id, f.UserId), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("chương 1");
        (await f.Db.BibleEntryRevisions.AnyAsync(r => r.Id == draft.Id)).Should().BeTrue();
    }

    /// <summary>Một định nghĩa "lỗi đang mở" cho mọi nơi đếm: biểu thức SQL và hàm trong bộ nhớ không được lệch nhau.</summary>
    [Fact]
    public void OpenFilter_MatchesIsOpenStatus_ForEveryStatus()
    {
        var sql = ConsistencyFinding.OpenFilter.Compile();
        foreach (var status in Enum.GetValues<ConsistencyFindingStatus>())
        {
            var finding = ConsistencyFinding.Create(Guid.NewGuid(), "R", ConsistencyFindingSeverity.Warning, "m", "fp");
            typeof(ConsistencyFinding).GetProperty(nameof(ConsistencyFinding.Status))!.SetValue(finding, status);
            sql(finding).Should().Be(ConsistencyFinding.IsOpenStatus(status), $"status {status}");
        }
        ConsistencyFinding.IsOpenStatus(ConsistencyFindingStatus.Confirmed).Should().BeTrue("lỗi thật chưa sửa vẫn là lỗi đang mở");
    }

    /// <summary>Finding tạo trước khi fingerprint bỏ câu chữ (khoá cũ) vẫn được ghép theo cột luật/dòng/mục Bible, không cần migration.</summary>
    [Fact]
    public async Task Rerun_MatchesLegacyFingerprintByColumns_NoDuplicate()
    {
        var f = new Fixture();
        var line = f.Line(1, "Ta là ngọn hải đăng.", "Hải đăng");
        var legacy = ConsistencyFinding.Create(f.Chapter.Id, ConsistencyChecker.SpeakerNotCharacter, ConsistencyFindingSeverity.Blocking,
            "msg cũ", "legacy-fingerprint-with-quote", "Ta là ngọn hải đăng.", line.Id, f.Lighthouse.Id);
        legacy.Triage(ConsistencyFindingStatus.Ignored, "Trong giấc mơ", f.UserId);
        f.Db.ConsistencyFindings.Add(legacy);
        await f.Db.SaveChangesAsync();

        var result = await f.Run();

        result.Value!.NewCount.Should().Be(0);
        result.Value.Findings.Should().ContainSingle().Which.Status.Should().Be(ConsistencyFindingStatus.Ignored);
    }

    [Fact]
    public async Task Triage_IgnoredWithoutReason_IsRejected_AndClosedFindingCannotBeTriagedAgain()
    {
        var f = new Fixture();
        f.Line(1, "Ai đó?");
        var finding = (await f.Run()).Value!.Findings.Single();
        var triage = new TriageConsistencyFindingCommandHandler(f.Db);

        var noReason = await triage.Handle(new(f.Chapter.Id, finding.Id, f.UserId, ConsistencyFindingStatus.Ignored, " "), default);
        noReason.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        noReason.ErrorMessage.Should().Contain("ghi lý do");

        (await triage.Handle(new(f.Chapter.Id, finding.Id, f.UserId, ConsistencyFindingStatus.Rejected, null), default))
            .IsSuccess.Should().BeTrue();
        (await triage.Handle(new(f.Chapter.Id, finding.Id, f.UserId, ConsistencyFindingStatus.Confirmed, null), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task Run_UnknownChapter_IsNotFound()
    {
        var f = new Fixture();
        var result = await new RunConsistencyCheckCommandHandler(f.Db)
            .Handle(new RunConsistencyCheckCommand(Guid.NewGuid(), f.UserId), default);
        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }

    [Fact]
    public async Task Check_CharacterAfterDeath_BlocksSpokenLinesAfterDeathChapter()
    {
        var f = new Fixture();
        // Tạo nhân vật chết ở chương 1, kiểm tra ở chương 2
        var bible = f.Db.SeriesBibles.Local.Single();
        var ghost = bible.AddEntry(BibleEntryCategory.Character, "GHOST", "Hồn Ma", "Đã chết",
            detailsJson: """{"diesAtChapter": 1}""");
        ghost.AddRevision("v1", "{}", "hg1", isInitialVersion: true).Lock(f.UserId);
        f.Db.BibleEntries.Add(ghost);

        var ch2 = Chapter.Create(f.Chapter.SeriesId, 2);
        f.Db.Chapters.Add(ch2);
        var line = ScriptLine.Create(ch2.Id, 1, "Tôi vẫn ở đây...", speakerLabel: "Hồn Ma");
        f.Db.ScriptLines.Add(line);
        f.Db.ScriptLineBibleLinks.Add(ScriptLineBibleLink.Create(line.Id, ghost.Id));
        await f.Db.SaveChangesAsync();

        var result = await new RunConsistencyCheckCommandHandler(f.Db)
            .Handle(new RunConsistencyCheckCommand(ch2.Id, f.UserId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Findings.Should().ContainSingle(x =>
            x.RuleCode == ConsistencyChecker.CharacterAfterDeath
            && x.Severity == ConsistencyFindingSeverity.Blocking
            && x.BibleEntryId == ghost.Id);
    }

    [Fact]
    public async Task Check_PropNotBefore_BlocksPropUsageBeforeAllowedChapter()
    {
        var f = new Fixture();
        // Chìa khóa bạc chỉ xuất hiện từ chương 5 (availableFromChapter: 5), dùng ở chương 1
        var bible = f.Db.SeriesBibles.Local.Single();
        var silverKey = bible.AddEntry(BibleEntryCategory.Prop, "CHIA_KHOA_BAC", "Chìa khóa bạc", "Đạo cụ bí mật",
            detailsJson: """{"availableFromChapter": 5}""");
        silverKey.AddRevision("v1", "{}", "hk1", isInitialVersion: true).Lock(f.UserId);
        f.Db.BibleEntries.Add(silverKey);

        var line = f.Line(1, "Tôi tìm thấy chiếc chìa khóa này.");
        f.Db.ScriptLineBibleLinks.Add(ScriptLineBibleLink.Create(line.Id, silverKey.Id));
        await f.Db.SaveChangesAsync();

        var result = await f.Run();

        result.IsSuccess.Should().BeTrue();
        result.Value!.Findings.Should().Contain(x =>
            x.RuleCode == ConsistencyChecker.PropNotBefore
            && x.Severity == ConsistencyFindingSeverity.Blocking
            && x.BibleEntryId == silverKey.Id);
    }

    [Fact]
    public async Task Check_KnowledgeBeforeReveal_BlocksCharacterSpeakingAboutUnknownSecret()
    {
        var f = new Fixture();
        // Bí mật chỉ An biết từ chương 5, Mira nói ở chương 1
        var bible = f.Db.SeriesBibles.Local.Single();
        var secret = bible.AddEntry(BibleEntryCategory.PlotFact, "SECRET", "Bí mật cổ đại", "Sự thật",
            detailsJson: """{"knownBy": [{"character": "AN", "fromChapter": 5}]}""");
        secret.AddRevision("v1", "{}", "hs1", isInitialVersion: true).Lock(f.UserId);
        f.Db.BibleEntries.Add(secret);

        var line = f.Line(1, "Tôi biết về bí mật cổ đại.", "Mira");
        f.Db.ScriptLineBibleLinks.Add(ScriptLineBibleLink.Create(line.Id, secret.Id));
        await f.Db.SaveChangesAsync();

        var result = await f.Run();

        result.IsSuccess.Should().BeTrue();
        result.Value!.Findings.Should().Contain(x =>
            x.RuleCode == ConsistencyChecker.KnowledgeBeforeReveal
            && x.Severity == ConsistencyFindingSeverity.Blocking
            && x.BibleEntryId == secret.Id);
    }

    [Fact]
    public async Task Check_ReadingOrderWrong_WarnsWhenPanelReadingOrderConflictsWithScript()
    {
        var f = new Fixture();
        var page = Page.CreateNew(f.Chapter.Id, 1, LayoutFormat.StandardPage, 800, 1200, 300);
        var p1 = Panel.Create(page.Id, 1, readingOrder: 2); // dòng 1 ở panel đọc thứ 2
        var p2 = Panel.Create(page.Id, 2, readingOrder: 1); // dòng 2 ở panel đọc thứ 1 (ngược thứ tự!)
        f.Db.Pages.Add(page);
        f.Db.Panels.AddRange(p1, p2);

        var line1 = f.Line(1, "Câu nói đầu tiên.", "Mira");
        var line2 = f.Line(2, "Câu trả lời sau.", "Mira");
        line1.AssignToPanel(p1.Id);
        line2.AssignToPanel(p2.Id);
        await f.Db.SaveChangesAsync();

        var result = await f.Run();

        result.IsSuccess.Should().BeTrue();
        result.Value!.Findings.Should().Contain(x =>
            x.RuleCode == ConsistencyChecker.ReadingOrderWrong
            && x.Severity == ConsistencyFindingSeverity.Warning);
    }

    [Fact]
    public void ConsistencyChecker_DirectCheck_DetectsAllNewRules()
    {
        var lineId1 = Guid.NewGuid();
        var lineId2 = Guid.NewGuid();
        var speakerId = Guid.NewGuid();
        var propId = Guid.NewGuid();

        var entries = new Dictionary<Guid, CheckEntry>
        {
            [speakerId] = new(speakerId, "Arthur", BibleEntryCategory.Character, 1, diesAtChapter: 2),
            [propId] = new(propId, "Holy Grail", BibleEntryCategory.Prop, 1, availableFromChapter: 5)
        };

        var lines = new List<CheckLine>
        {
            new(lineId1, 1, "Where is the grail?", null, speakerId, [propId],
                PanelId: Guid.NewGuid(), PanelReadingOrder: 2, PageNumber: 1),
            new(lineId2, 2, "I found it!", null, speakerId, [propId],
                PanelId: Guid.NewGuid(), PanelReadingOrder: 1, PageNumber: 1)
        };

        // Ở chương 3: Arthur đã chết (chương 2), Grail chỉ từ chương 5, và thứ tự panel ngược
        var findings = ConsistencyChecker.Check(3, lines, entries);

        findings.Should().Contain(x => x.RuleCode == ConsistencyChecker.CharacterAfterDeath);
        findings.Should().Contain(x => x.RuleCode == ConsistencyChecker.PropNotBefore);
        findings.Should().Contain(x => x.RuleCode == ConsistencyChecker.ReadingOrderWrong);
    }

    [Fact]
    public void ConsistencyChecker_Flashback_SuppressesCharacterAfterDeath()
    {
        var speakerId = Guid.NewGuid();
        var entries = new Dictionary<Guid, CheckEntry>
        {
            [speakerId] = new(speakerId, "Arthur", BibleEntryCategory.Character, 1, diesAtChapter: 2)
        };

        var lines = new List<CheckLine>
        {
            new(Guid.NewGuid(), 1, "Remembering old times", null, speakerId, [],
                NarrationMode: NarrationMode.Flashback)
        };

        var findings = ConsistencyChecker.Check(3, lines, entries);

        findings.Should().NotContain(x => x.RuleCode == ConsistencyChecker.CharacterAfterDeath);
    }

    [Fact]
    public void ConsistencyChecker_DreamAndImagination_SuppressDeathPropAndKnowledgeRules()
    {
        var speakerId = Guid.NewGuid();
        var propId = Guid.NewGuid();
        var secretId = Guid.NewGuid();

        var entries = new Dictionary<Guid, CheckEntry>
        {
            [speakerId] = new(speakerId, "Arthur", BibleEntryCategory.Character, 1, diesAtChapter: 2),
            [propId] = new(propId, "Holy Grail", BibleEntryCategory.Prop, 1, availableFromChapter: 5),
            [secretId] = new(secretId, "Dark Secret", BibleEntryCategory.PlotFact, 1, availableFromChapter: 10)
        };

        var dreamLines = new List<CheckLine>
        {
            new(Guid.NewGuid(), 1, "In my dream...", null, speakerId, [propId, secretId],
                NarrationMode: NarrationMode.Dream)
        };

        var dreamFindings = ConsistencyChecker.Check(3, dreamLines, entries);
        dreamFindings.Should().NotContain(x => x.RuleCode == ConsistencyChecker.CharacterAfterDeath);
        dreamFindings.Should().NotContain(x => x.RuleCode == ConsistencyChecker.PropNotBefore);
        dreamFindings.Should().NotContain(x => x.RuleCode == ConsistencyChecker.KnowledgeBeforeReveal);

        var imagineLines = new List<CheckLine>
        {
            new(Guid.NewGuid(), 1, "What if...", null, speakerId, [propId, secretId],
                NarrationMode: NarrationMode.Imagination)
        };

        var imagineFindings = ConsistencyChecker.Check(3, imagineLines, entries);
        imagineFindings.Should().NotContain(x => x.RuleCode == ConsistencyChecker.CharacterAfterDeath);
        imagineFindings.Should().NotContain(x => x.RuleCode == ConsistencyChecker.PropNotBefore);
        imagineFindings.Should().NotContain(x => x.RuleCode == ConsistencyChecker.KnowledgeBeforeReveal);
    }

    [Fact]
    public void ConsistencyChecker_LieAndRumor_SuppressKnowledgeBeforeRevealOnly()
    {
        var speakerId = Guid.NewGuid();
        var secretId = Guid.NewGuid();

        var entries = new Dictionary<Guid, CheckEntry>
        {
            [speakerId] = new(speakerId, "Arthur", BibleEntryCategory.Character, 1, diesAtChapter: 2),
            [secretId] = new(secretId, "Secret Identity", BibleEntryCategory.PlotFact, 1, availableFromChapter: 8)
        };

        var lieLines = new List<CheckLine>
        {
            new(Guid.NewGuid(), 1, "I'm lying about the secret", null, speakerId, [secretId],
                NarrationMode: NarrationMode.Lie)
        };

        var findings = ConsistencyChecker.Check(3, lieLines, entries);

        // Lie suppresses KNOWLEDGE_BEFORE_REVEAL
        findings.Should().NotContain(x => x.RuleCode == ConsistencyChecker.KnowledgeBeforeReveal);
        // But CHARACTER_AFTER_DEATH is NOT suppressed for Lie
        findings.Should().Contain(x => x.RuleCode == ConsistencyChecker.CharacterAfterDeath);
    }

    [Fact]
    public void ConsistencyChecker_UnreliableNarrator_DowngradesToWarning()
    {
        var speakerId = Guid.NewGuid();
        var entries = new Dictionary<Guid, CheckEntry>
        {
            [speakerId] = new(speakerId, "Arthur", BibleEntryCategory.Character, 1, diesAtChapter: 2)
        };

        var lines = new List<CheckLine>
        {
            new(Guid.NewGuid(), 1, "Or did he?", null, speakerId, [],
                NarrationMode: NarrationMode.UnreliableNarrator)
        };

        var findings = ConsistencyChecker.Check(3, lines, entries);

        var deathFinding = findings.FirstOrDefault(x => x.RuleCode == ConsistencyChecker.CharacterAfterDeath);
        deathFinding.Should().NotBeNull();
        deathFinding!.Severity.Should().Be(ConsistencyFindingSeverity.Warning);
    }

    [Theory]
    [InlineData(25, NarrationMode.Present, true, false)]
    [InlineData(30, NarrationMode.Present, false, true)]
    [InlineData(25, NarrationMode.Flashback, false, false)]
    [InlineData(30, NarrationMode.UnreliableNarrator, false, false)]
    public void Story_windows_include_start_exclude_end_and_require_present(int tenths, NarrationMode mode, bool death, bool unavailable)
    {
        var hero = Guid.NewGuid();
        var prop = Guid.NewGuid();
        var entries = new Dictionary<Guid, CheckEntry>
        {
            [hero] = new(hero, "Hero", BibleEntryCategory.Character, 1, 1),
            [prop] = new(prop, "Key", BibleEntryCategory.Prop, 1, 1)
        };
        StoryFact Fact(Guid subject, string predicate, Guid? target, string? value) =>
            new(Guid.NewGuid(), subject, predicate, target, value, 2.5m, 3, "Manual", Guid.NewGuid());
        var findings = ConsistencyChecker.Check(tenths / 10m,
            [new(Guid.NewGuid(), 1, "Key", null, hero, [prop], NarrationMode: mode)], entries,
            [Fact(hero, "Status", null, "Dead"), Fact(prop, "Status", null, "Available"), Fact(hero, "Knows", prop, null)]);
        Assert.Equal(death, findings.Any(f => f.RuleCode == ConsistencyChecker.CharacterAfterDeath));
        Assert.Equal(unavailable, findings.Any(f => f.RuleCode == ConsistencyChecker.PropNotBefore));
        Assert.Equal(unavailable, findings.Any(f => f.RuleCode == ConsistencyChecker.KnowledgeBeforeReveal));
        Assert.All(findings, f => Assert.Equal(ConsistencyFindingSeverity.Blocking, f.Severity));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Death_uses_story_order_only_when_both_chapters_have_it(bool hasOrder, bool expected)
    {
        var hero = Guid.NewGuid();
        var entries = new Dictionary<Guid, CheckEntry> { [hero] = new(hero, "Hero", BibleEntryCategory.Character, 1, 1) };
        var findings = ConsistencyChecker.Check(3, [new(Guid.NewGuid(), 1, null, null, hero, [])], entries,
            [new(Guid.NewGuid(), hero, "Status", null, "Dead", 2.5m, null, "Manual", Guid.NewGuid())],
            new Dictionary<decimal, int?> { [3] = 1, [2.5m] = hasOrder ? 2 : null });
        Assert.Equal(expected, findings.Any(f => f.RuleCode == ConsistencyChecker.CharacterAfterDeath));
    }

    [Theory]
    [InlineData(false, NarrationMode.Present, true)]
    [InlineData(true, NarrationMode.Present, false)]
    [InlineData(false, NarrationMode.Dream, false)]
    public void Location_change_requires_a_linked_move(bool moved, NarrationMode mode, bool expected)
    {
        var hero = Guid.NewGuid();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var entries = new Dictionary<Guid, CheckEntry>
        {
            [hero] = new(hero, "Hero", BibleEntryCategory.Character, 1, 1),
            [a] = new(a, "Home", BibleEntryCategory.Location, 1, 1),
            [b] = new(b, "Work", BibleEntryCategory.Location, 1, 1)
        };
        List<CheckLine> lines = [new(Guid.NewGuid(), 1, null, null, hero, [a])];
        if (moved) lines.Add(new(Guid.NewGuid(), 2, null, "Walks to work", null, [hero, b]));
        lines.Add(new(Guid.NewGuid(), 3, null, null, hero, [b], NarrationMode: mode));
        var findings = ConsistencyChecker.Check(2.5m, lines, entries);
        Assert.Equal(expected, findings.Any(f => f.RuleCode == ConsistencyChecker.CharacterTwoPlaces && f.Severity == ConsistencyFindingSeverity.Warning));
    }

    [Theory]
    [InlineData(2, PlotThreadStatus.Open, true, true)]
    [InlineData(4, PlotThreadStatus.Resolved, false, false)]
    public void Thread_rules_use_reading_order(int payoffLine, PlotThreadStatus status, bool early, bool overdue)
    {
        var id = Guid.NewGuid();
        var findings = ConsistencyChecker.Check(2.5m, [], new Dictionary<Guid, CheckEntry>(),
            threads: [new(id, "Mystery", status, 2)],
            beats: [new(Guid.NewGuid(), id, PlotBeatKind.Setup, 2.5m, 3, null),
                    new(Guid.NewGuid(), id, PlotBeatKind.Payoff, 2.5m, payoffLine, null)]);
        Assert.Equal(early, findings.Any(f => f.RuleCode == ConsistencyChecker.ThreadPayoffBeforeSetup));
        Assert.Equal(overdue, findings.Any(f => f.RuleCode == ConsistencyChecker.ThreadOverdue));
        Assert.All(findings, f => Assert.Equal(ConsistencyFindingSeverity.Warning, f.Severity));
    }

    [Fact]
    public async Task Check_persists_distinct_overdue_threads_and_uses_series_facts()
    {
        var f = new Fixture();
        var series = f.Chapter.SeriesId;
        var earlier = Chapter.Create(series, 0.5m);
        f.Db.Chapters.Add(earlier);
        foreach (var title in new[] { "Promise", "Mystery" })
            f.Db.PlotThreads.Add(PlotThread.Create(series, title, PlotThreadKind.Mystery, f.UserId, new(earlier), 0.5m));
        f.Db.StoryFacts.Add(new(series, f.Mira.Id, "Status", null, "Dead", 1, null, "Manual", f.UserId));
        f.Line(1, "Hello", f.Mira.Name);

        var first = await f.Run();
        var second = await f.Run();

        Assert.Equal(2, first.Value!.Findings.Count(f => f.RuleCode == ConsistencyChecker.ThreadOverdue));
        Assert.Contains(first.Value.Findings, f => f.RuleCode == ConsistencyChecker.CharacterAfterDeath);
        Assert.Equal(0, second.Value!.NewCount);
    }

    [Fact]
    public void Ordinary_location_and_character_links_do_not_require_knowledge()
    {
        var hero = Guid.NewGuid();
        var friend = Guid.NewGuid();
        var place = Guid.NewGuid();
        var entries = new Dictionary<Guid, CheckEntry>
        {
            [hero] = new(hero, "Hero", BibleEntryCategory.Character, 1, 1),
            [friend] = new(friend, "Friend", BibleEntryCategory.Character, 1, 1),
            [place] = new(place, "Home", BibleEntryCategory.Location, 1, 1)
        };
        var findings = ConsistencyChecker.Check(2, [new(Guid.NewGuid(), 1, "Hello", null, hero, [place, friend])],
            entries, [new(Guid.NewGuid(), friend, "Knows", hero, null, 1, null, "Manual", Guid.NewGuid())]);
        Assert.DoesNotContain(findings, f => f.RuleCode == ConsistencyChecker.KnowledgeBeforeReveal);
    }

    [Theory]
    [InlineData(NarrationMode.Present, ConsistencyFindingSeverity.Blocking)]
    [InlineData(NarrationMode.Flashback, ConsistencyFindingSeverity.Blocking)]
    [InlineData(NarrationMode.UnreliableNarrator, ConsistencyFindingSeverity.Warning)]
    [InlineData(NarrationMode.Dream, null)]
    [InlineData(NarrationMode.Lie, null)]
    public void Reader_reveal_keeps_legacy_narration_rules_in_a_series_with_facts(
        NarrationMode mode, ConsistencyFindingSeverity? expected)
    {
        var hero = Guid.NewGuid();
        var secret = Guid.NewGuid();
        var entries = new Dictionary<Guid, CheckEntry>
        {
            [hero] = new(hero, "Hero", BibleEntryCategory.Character, 1, 1),
            [secret] = new(secret, "Secret", BibleEntryCategory.PlotFact, 1, detailsJson: """{"revealedFromChapter":3}""")
        };
        var findings = ConsistencyChecker.Check(2.5m, [new(Guid.NewGuid(), 1, "Secret", null, hero, [secret], NarrationMode: mode)],
            entries, [new(Guid.NewGuid(), hero, "Status", null, "Alive", 1, null, "Manual", Guid.NewGuid())]);
        Assert.Equal(expected, findings.SingleOrDefault(f => f.RuleCode == ConsistencyChecker.KnowledgeBeforeReveal)?.Severity);
    }

    [Fact]
    public void Payoff_between_two_setups_uses_earliest_setup_regardless_of_input_order()
    {
        var id = Guid.NewGuid();
        var findings = ConsistencyChecker.Check(2.5m, [], new Dictionary<Guid, CheckEntry>(),
            threads: [new(id, "Mystery", PlotThreadStatus.Open, null)],
            beats: [new(Guid.NewGuid(), id, PlotBeatKind.Setup, 2.5m, 5, null),
                    new(Guid.NewGuid(), id, PlotBeatKind.Setup, 2.5m, 1, null),
                    new(Guid.NewGuid(), id, PlotBeatKind.Payoff, 2.5m, 3, null)]);
        Assert.DoesNotContain(findings, f => f.RuleCode == ConsistencyChecker.ThreadPayoffBeforeSetup);
    }
}

