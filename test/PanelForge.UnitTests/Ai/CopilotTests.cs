using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Moq;
using PanelForge.AI.Agents;
using PanelForge.AI.Contracts;
using PanelForge.AI.Demo;
using PanelForge.AI.Gateway;
using PanelForge.Application.Common;
using PanelForge.Application.Features.AiAgents.Commands.RunCopilot;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence.Seeders;

namespace PanelForge.UnitTests.Ai;

/// <summary>Copilot sync: guard BR-07/BR-03/BR-12/assignment/quota trước khi gọi AI, output là AiSuggestion chờ người Accept (BR-02).</summary>
public sealed class CopilotTests
{
    private const string LongLine = "Bà Lan ơi, con đã dọn xong cả tiệm đồng hồ rồi mà vẫn chưa thấy chiếc chìa khóa đồng đâu cả.";

    private static async Task<(AiHarness H, Guid LineId)> SetupAsync()
    {
        var h = await AiHarness.CreateAsync();
        // AI service thật (CopilotAgent + MockChatClient) chạy in-process thay cho HTTP
        h.AiClient.Setup(c => c.RunCopilotAsync(It.IsAny<CopilotRequest>(), It.IsAny<CancellationToken>()))
            .Returns((CopilotRequest r, CancellationToken ct) =>
                new CopilotAgent(new AgentRunner(new MockChatClient(), Options.Create(new ProviderOptions()))).RunAsync(r, ct));
        var line = ScriptLine.Create(AiDemoSeeder.ChapterId, 99, LongLine);
        h.Db.ScriptLines.Add(line);
        await h.Db.SaveChangesAsync();
        return (h, line.Id);
    }

    private static RunCopilotCommandHandler Handler(AiHarness h) =>
        new(h.Db, h.Auth, h.Usage.Object, h.KeyProtector.Object, h.AiClient.Object, h.Settings, h.Pages.Object);

    private static RunCopilotCommand Shorten(Guid lineId, Guid? user = null, int maxChars = 40) =>
        new(AiDemoSeeder.SeriesId, user ?? AiHarness.Letterer, CopilotTasks.LettererShorten, lineId, null, maxChars);

    [Fact]
    public async Task Shorten_CreatesPendingSuggestion_ThenAcceptWritesNewScriptRevision()
    {
        var (h, lineId) = await SetupAsync();

        var result = await Handler(h).Handle(Shorten(lineId), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Kind.Should().Be(AiSuggestionKind.LineRewrite);
        result.Value.Status.Should().Be(AiSuggestionStatus.Pending);
        (await h.Db.ScriptLines.SingleAsync(l => l.Id == lineId)).DialogueText.Should().Be(LongLine, "AI không ghi thẳng vào script");
        (await h.RunAsync(result.Value.RunId)).Status.Should().Be(AiRunStatus.Completed);

        var accept = await h.ReviewAsync(result.Value.Id, AiSuggestionStatus.Accepted, AiHarness.Writer, chapterVersion: 0);

        accept.IsSuccess.Should().BeTrue(accept.ErrorMessage);
        var text = (await h.Db.ScriptLines.SingleAsync(l => l.Id == lineId)).DialogueText!;
        text.Length.Should().BeLessThanOrEqualTo(40);
        (await h.Db.ContentRevisions.CountAsync(r => r.ChapterId == AiDemoSeeder.ChapterId && r.Kind == ContentRevisionKind.Script))
            .Should().Be(2, "baseline + revision mới (append-only)");
    }

    [Fact]
    public async Task WriterRewrite_AllowedForWriter_ForbiddenForLetterer()
    {
        var (h, lineId) = await SetupAsync();
        var cmd = new RunCopilotCommand(AiDemoSeeder.SeriesId, AiHarness.Writer, CopilotTasks.WriterRewrite, lineId, "giọng thân mật", null);

        (await Handler(h).Handle(cmd, default)).IsSuccess.Should().BeTrue();
        (await Handler(h).Handle(cmd with { UserId = AiHarness.Letterer }, default)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task WrongRole_LockedChapter_AndOtherAssignee_AreBlockedBeforeCallingAi()
    {
        var (h, lineId) = await SetupAsync();

        (await Handler(h).Handle(Shorten(lineId, AiHarness.Writer), default)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        var stageId = Guid.NewGuid();
        var lot = StageTaskLot.Create(AiDemoSeeder.SeriesId, AiDemoSeeder.ChapterId, stageId, AiHarness.Editor, WorkspaceRole.Letterer,
            AiHarness.Producer, "Việc Letterer giao người khác", null);
        var cell = StageTask.Create(AiDemoSeeder.SeriesId, AiDemoSeeder.ChapterId, stageId, Guid.NewGuid());
        cell.AssignTo(lot.Id);
        h.Db.AddRange(lot, cell);
        await h.Db.SaveChangesAsync();
        (await Handler(h).Handle(Shorten(lineId), default)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        h.Db.RemoveRange(lot, cell);

        var chapter = await h.Db.Chapters.SingleAsync();
        typeof(Chapter).GetProperty(nameof(Chapter.Status))!.SetValue(chapter, ChapterStatus.ChapterApproved);
        await h.Db.SaveChangesAsync();
        (await Handler(h).Handle(Shorten(lineId), default)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        h.AiClient.Verify(c => c.RunCopilotAsync(It.IsAny<CopilotRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task LineFromAnotherSeries_IsNotFound_AndShortenRequiresMaxChars()
    {
        var (h, lineId) = await SetupAsync();

        (await Handler(h).Handle(Shorten(lineId) with { SeriesId = Guid.NewGuid() }, default)).ErrorCode
            .Should().Be(ResultErrorCodes.NotFound);
        (await Handler(h).Handle(Shorten(lineId) with { MaxChars = null }, default)).ErrorCode
            .Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task PerSeriesRateLimit_ReturnsQuotaExceeded()
    {
        var (h, lineId) = await SetupAsync();
        h.Settings.CopilotCallsPerMinutePerSeries = 1;

        (await Handler(h).Handle(Shorten(lineId), default)).IsSuccess.Should().BeTrue();
        (await Handler(h).Handle(Shorten(lineId), default)).ErrorCode.Should().Be(ResultErrorCodes.AiQuotaExceeded);
    }

    [Fact]
    public async Task AiOutputOverLimit_IsRejected_NoSuggestionStored()
    {
        var (h, lineId) = await SetupAsync();
        h.AiClient.Setup(c => c.RunCopilotAsync(It.IsAny<CopilotRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CopilotResponse(true, new string('x', 60), "", "p@1", "p", null, null, 0,
                DateTime.UtcNow, DateTime.UtcNow, null, null));

        var result = await Handler(h).Handle(Shorten(lineId), default);

        result.IsSuccess.Should().BeFalse();
        (await h.Db.AiSuggestions.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task LockGate_ListsBlockersAndPendingAiWarning_WithoutLlm()
    {
        var (h, lineId) = await SetupAsync();
        (await Handler(h).Handle(Shorten(lineId), default)).IsSuccess.Should().BeTrue();

        var gate = await new PanelForge.Application.Features.Chapters.Queries.GetChapterLockGate.GetChapterLockGateQueryHandler(h.Db)
            .Handle(new(AiDemoSeeder.ChapterId), default);

        gate.Value!.CanApprove.Should().BeFalse();
        gate.Value.Items.Should().Contain(i => i.Code == "NO_PAGES" && i.Blocking);
        gate.Value.Items.Should().Contain(i => i.Code == "PENDING_AI_SUGGESTIONS" && !i.Blocking && i.Count == 1);
    }

    private static PanelForge.Application.Features.AiAgents.Commands.RunPublisherMetadata.RunPublisherMetadataCommandHandler MetaHandler(AiHarness h) =>
        new(h.Db, h.Auth, h.Usage.Object, h.KeyProtector.Object, h.AiClient.Object, h.Settings);

    private static PanelForge.Application.Features.AiAgents.Commands.RunPublisherMetadata.RunPublisherMetadataCommand Meta(Guid user) =>
        new(AiDemoSeeder.SeriesId, AiDemoSeeder.ChapterId, user, null);

    [Fact]
    public async Task PublisherMetadata_ProducerAllowed_WriterForbidden_AcceptUpdatesSeriesSynopsisAndGenre()
    {
        var (h, _) = await SetupAsync();

        (await MetaHandler(h).Handle(Meta(AiHarness.Writer), default)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        var result = await MetaHandler(h).Handle(Meta(AiHarness.Producer), default);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Kind.Should().Be(AiSuggestionKind.SeriesMetadata);
        var before = await h.Db.Series.AsNoTracking().SingleAsync(s => s.Id == AiDemoSeeder.SeriesId);

        var accept = await h.ReviewAsync(result.Value.Id, AiSuggestionStatus.Accepted, AiHarness.Producer, chapterVersion: null);

        accept.IsSuccess.Should().BeTrue(accept.ErrorMessage);
        var after = await h.Db.Series.AsNoTracking().SingleAsync(s => s.Id == AiDemoSeeder.SeriesId);
        after.Genre.Should().Be("Mystery, Drama");
        after.Synopsis.Should().NotBe(before.Synopsis);
        before.Logline.Should().BeNull();
        var metadata = System.Text.Json.JsonDocument.Parse(
            (await h.Db.AiSuggestions.AsNoTracking().SingleAsync(s => s.Id == result.Value.Id)).PayloadJson)
            .RootElement.EnumerateObject().Single(p => p.Name.Equals("metadata", StringComparison.OrdinalIgnoreCase)).Value;
        string Field(string name) => metadata.EnumerateObject()
            .Single(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value.GetString()!;
        after.Logline.Should().Be(Field("logline"));
        after.Teaser.Should().Be(Field("teaser"));
        after.AgeRating.Should().Be(Field("ageRating"));
        (await h.Db.Chapters.SingleAsync()).VersionVector.Should().Be(0, "metadata Series không đổi nội dung chương");
    }

    [Fact]
    public async Task PublisherMetadata_Accept_ConflictsWhenSeriesEditedAfterAiRan()
    {
        var (h, _) = await SetupAsync();
        var result = await MetaHandler(h).Handle(Meta(AiHarness.Producer), default);
        var series = await h.Db.Series.SingleAsync(s => s.Id == AiDemoSeeder.SeriesId);
        series.UpdateDetails(series.Title, "Người dùng vừa sửa tay", series.ReadingDirection);
        await h.Db.SaveChangesAsync();

        var accept = await h.ReviewAsync(result.Value!.Id, AiSuggestionStatus.Accepted, AiHarness.Producer, chapterVersion: null);

        accept.ErrorCode.Should().Be(ResultErrorCodes.StaleData);
    }

    [Fact]
    public void Rules_MetadataAgeRatingAndLengths()
    {
        CopilotRules.ValidateMetadata(new ReleaseMetadata("Log", "Syn", "Drama", "Teaser", "13+")).Should().BeEmpty();
        CopilotRules.ValidateMetadata(new ReleaseMetadata("Log", "Syn", "Drama", "Teaser", "PG")).Should().NotBeEmpty();
        CopilotRules.ValidateMetadata(new ReleaseMetadata("Log", "Syn", new string('g', 101), "Teaser", "All")).Should().NotBeEmpty();
    }

    [Fact]
    public void Rules_ShortenMustBeShorterAndWithinLimit()
    {
        CopilotRules.Validate(CopilotTasks.LettererShorten, "abcdef", "abc", 5).Should().BeEmpty();
        CopilotRules.Validate(CopilotTasks.LettererShorten, "abcdef", "abcdefg", 10).Should().NotBeEmpty();
        CopilotRules.Validate(CopilotTasks.LettererShorten, "abcdef", "abcd", 3).Should().NotBeEmpty();
        CopilotRules.Validate(CopilotTasks.WriterRewrite, "abc", "abc", null).Should().NotBeEmpty();
    }

    private sealed class SequenceChat(params string[] replies) : IChatClient
    {
        private int _i;
        public int Calls => _i;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var text = replies[Math.Min(_i++, replies.Length - 1)];
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)));
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    [Fact]
    public async Task NextLine_LowercaseDialogueKind_NormalizesSpeakerCasing()
    {
        var chat = new SequenceChat("""{"speaker":"an","text":"Trời mưa rồi.","reason":"đúng giọng"}""");
        var agent = new CopilotAgent(new AgentRunner(chat, Options.Create(new ProviderOptions())));
        var req = new CopilotRequest(CopilotTasks.WriterNextLine, AiProtocol.ProviderGemini, "m", "k", null, [], null, null,
            NextLine: new NextLineContext("dialogue", ["An"], "Tiệm đồng hồ", [], []));

        var res = await agent.RunAsync(req, default);

        res.Succeeded.Should().BeTrue(res.ErrorMessage);
        res.Speaker.Should().Be("An");
    }

    [Fact]
    public async Task RunCopilot_MissingApiKey_ReleasesReservedTokens_AndTranslateReturnsValidation()
    {
        var (h, lineId) = await SetupAsync();

        var translate = await Handler(h).Handle(
            new RunCopilotCommand(AiDemoSeeder.SeriesId, AiHarness.Letterer, CopilotTasks.TranslationBatch, lineId, null, null), default);
        translate.ErrorCode.Should().Be(ResultErrorCodes.Validation);

        h.KeyProtector.Setup(k => k.Unprotect(It.IsAny<string>())).Returns("");
        var missingKey = await Handler(h).Handle(Shorten(lineId), default);

        // Plan 24 (AC #6): key không giải mã được thì tuyến coi như chưa đặt, không gọi provider với key rỗng
        missingKey.ErrorCode.Should().Be(ResultErrorCodes.AiNotConfigured);
        // Tuyến được kiểm trước khi giữ chỗ token: không giữ thì không có gì phải trả lại
        h.Usage.Verify(u => u.TryStartRequestAsync(It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Never);
        (await h.Db.AiWorkflowRuns.AnyAsync(r => r.ReservedTokens > 0)).Should().BeFalse();
    }

    [Fact]
    public async Task ContinuityAgent_NullLineKeyInArray_TriggersRepairInsteadOfProviderError()
    {
        var runId = Guid.NewGuid();
        var chapterId = Guid.NewGuid();
        var lineId = Guid.NewGuid();
        var bibleEntry = new BibleEntryContext(Guid.NewGuid(), "AN", "Character", "An", "Thợ học việc.", Guid.NewGuid(), 1, 1);
        var ctx = new AgentContext(runId, AiDemoSeeder.WorkspaceId, AiDemoSeeder.SeriesId, 1, "H", "b",
            "RightToLeft", 0, AiProtocol.ProviderGemini, "m", 2, [bibleEntry], [bibleEntry.RevisionId], []);
        var draft = new ScriptDraft(1, runId, chapterId, 0, [new ScriptDraftLine(lineId, 1, bibleEntry.EntryId, "Chào", null)],
            [bibleEntry.RevisionId], null);
        var chat = new SequenceChat(
            """{"findings":[{"severity":"Warning","category":"Character","description":"x","lineKeys":[null],"evidence":[{"bibleKey":"B1","quote":"Thợ học việc."}]}],"summary":"s"}""",
            """{"findings":[],"summary":"Ổn"}""");

        var (call, _) = await new ContinuityAgent(new AgentRunner(chat, Options.Create(new ProviderOptions())))
            .RunAsync(ctx, new KeyMaps(ctx), draft, default);

        call.Succeeded.Should().BeTrue(call.ErrorMessage);
        call.RepairAttempts.Should().Be(1);
        chat.Calls.Should().Be(2);
    }

    [Theory]
    [InlineData("PRP-DAY-DO", "không tạo năng lượng", true)]  // mã thật thay cho B1: lỗi gặp ở NFR-05 (6 mẫu bị loại)
    [InlineData("prp-day-do", "không tạo năng lượng", true)]
    [InlineData("PRP-DAY-DO", "tự phát ra linh lực", false)]  // mã đúng nhưng trích dẫn bịa: vẫn bị loại
    [InlineData("PRP-KHONG-CO", "không tạo năng lượng", false)]
    [InlineData("B1", "Dây đo | category=Item | name=Dây đo | description: Dùng để đo, không tạo năng lượng.", true)]  // chép cả nhãn (SMP-036)
    [InlineData("B1", "description: tự phát ra linh lực", false)]  // bỏ nhãn xong vẫn phải đúng nguyên văn
    [InlineData("B1", "description:", false)]
    [InlineData("DUP", "Bản một", false)]                     // mã trùng ở hai mục: mơ hồ
    public async Task ContinuityAgent_AcceptsRealBibleCode_ButStillVerifiesQuote(string bibleKey, string quote, bool accepted)
    {
        static BibleEntryContext Entry(string code, string text) =>
            new(Guid.NewGuid(), code, "Item", code, text, Guid.NewGuid(), 1, 1);
        BibleEntryContext[] bible = [Entry("PRP-DAY-DO", "Dùng để đo, không tạo năng lượng."), Entry("DUP", "Bản một"), Entry("DUP", "Bản hai")];
        var revisions = bible.Select(b => b.RevisionId).ToList();
        var ctx = new AgentContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, "H", "b",
            "RightToLeft", 0, AiProtocol.ProviderGemini, "m", 2, bible, revisions, []);
        var draft = new ScriptDraft(1, ctx.RunId, Guid.NewGuid(), 0, [new ScriptDraftLine(Guid.NewGuid(), 1, null, "Chào", null)], revisions, null);
        var output = $$"""{"findings":[{"severity":"Blocking","category":"WorldRule","description":"x","lineKeys":["L1"],"evidence":[{"bibleKey":"{{bibleKey}}","quote":"{{quote}}"}]}],"summary":"s"}""";
        var chat = new SequenceChat(output, output);

        var (call, _) = await new ContinuityAgent(new AgentRunner(chat, Options.Create(new ProviderOptions())))
            .RunAsync(ctx, new KeyMaps(ctx), draft, default);

        call.Succeeded.Should().Be(accepted, call.ErrorMessage);
        if (accepted) call.Payload!.Findings.Single().Evidence.Single().BibleEntryId.Should().Be(bible[0].EntryId);
        else call.ErrorCode.Should().Be("INVALID_OUTPUT");
    }
}
