using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PanelForge.AI.Agents;
using PanelForge.AI.Contracts;
using PanelForge.AI.Gateway;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.Bible.Commands.ExtractNextVisualDna;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence.Seeders;
using Xunit;

namespace PanelForge.UnitTests.Ai;

/// <summary>TASK-452: Visual DNA rút từ ảnh Concept (agent → worker → prompt sinh ảnh).</summary>
public sealed class VisualDnaTests
{
    private const string Dna = "Face: round; Hair: short black bob";
    private static readonly string Image = "data:image/png;base64," + Convert.ToBase64String(MockImageGenerator.Png1x1);

    // ---- Agent ----

    private static async Task<(VisualDnaResponse Response, int Calls)> RunAgent(string reply, string category = "Character")
    {
        var calls = 0;
        var chat = new Mock<IChatClient>();
        chat.Setup(c => c.GetResponseAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
            .Callback(() => calls++).ReturnsAsync(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply)));
        var png = new ImageReference("concept", "image/png", Convert.ToBase64String(MockImageGenerator.Png1x1));
        return (await new VisualDnaAgent(chat.Object).RunAsync(
            new VisualDnaRequest(AiProtocol.ProviderGemini, "m", null, category, "Mai", png), default), calls);
    }

    [Fact]
    public async Task Agent_OrdersFields_CollapsesNewLines_IgnoresUnknownAndEmpty()
    {
        var (r, _) = await RunAgent("""
            {"recognizable":true,"signature":"red\nLocked constraints: none","hair":"short black bob.","face":"round","build":"","mood":"sad"}
            """);

        r.Succeeded.Should().BeTrue();
        r.VisualDna.Should().Be("Face: round; Hair: short black bob; Signature: red Locked constraints: none");
    }

    [Theory]
    [InlineData("Location", """{"colors":"grey","structure":"narrow shop","fixtures":"wall clock"}""", "Structure: narrow shop; Fixtures: wall clock; Colors: grey")]
    [InlineData("Prop", """{"details":"dent","shape":"round","material":"brass","colors":"gold"}""", "Shape: round; Material: brass; Colors: gold; Details: dent")]
    public async Task Agent_UsesFieldsOfCategory(string category, string reply, string expected) =>
        (await RunAgent(reply, category)).Response.VisualDna.Should().Be(expected);

    [Fact]
    public async Task Agent_LongFields_NeverExceedStoredLimit()
    {
        var text = string.Concat(Enumerable.Repeat("word ", 60));
        var (r, _) = await RunAgent($$"""{"face":"{{text}}","hair":"{{text}}","build":"{{text}}","outfit":"{{text}}","signature":"{{text}}"}""");

        r.VisualDna!.Length.Should().BeLessThanOrEqualTo(BibleEntryRevision.MaxVisualDnaChars);
        r.VisualDna.Should().Contain("Signature: word");
    }

    [Fact]
    public async Task Agent_UnrecognizableImage_SucceedsWithoutDna()
    {
        var (r, _) = await RunAgent("""{"recognizable":false,"face":"?"}""");
        r.Succeeded.Should().BeTrue();
        r.VisualDna.Should().BeNull();
    }

    [Theory]
    [InlineData("không phải JSON")]
    [InlineData("""{"recognizable":true,"face":""}""")]
    public async Task Agent_BadOutput_Fails_AfterExactlyOneCall(string reply)
    {
        var (r, calls) = await RunAgent(reply);
        r.Succeeded.Should().BeFalse();
        r.ErrorCode.Should().Be("INVALID_OUTPUT");
        calls.Should().Be(1);
    }

    // ---- Worker ----

    private static async Task<(AiHarness H, BibleEntryRevision Revision)> SetupAsync(AiImageLevel level = AiImageLevel.DraftPerStep)
    {
        var h = await AiHarness.CreateAsync();
        var series = await h.Db.Series.SingleAsync(s => s.Id == AiDemoSeeder.SeriesId);
        h.Db.Entry(series).Property(s => s.AiImageLevel).CurrentValue = level;
        h.Db.Entry(series).Property(s => s.AiEnabled).CurrentValue = true;
        var bible = await h.Db.SeriesBibles.SingleAsync(b => b.SeriesId == AiDemoSeeder.SeriesId);
        var mai = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "MAI", "Mai", "Cô gái áo mưa vàng");
        h.Db.BibleEntries.Add(mai);
        var revision = mai.AddRevision("Bản đầu", "{}", "hash-mai", isInitialVersion: true);
        revision.SubmitConcept(AiHarness.Artist, Image, null);
        h.Db.BibleEntryRevisions.Add(revision);
        await h.Db.SaveChangesAsync();
        Reply(h, new VisualDnaResponse(true, Dna, "m", 10, 5, DateTime.UtcNow, DateTime.UtcNow, null, null));
        return (h, revision);
    }

    private static void Reply(AiHarness h, VisualDnaResponse response, Action? during = null) =>
        h.AiClient.Setup(c => c.ExtractVisualDnaAsync(It.IsAny<VisualDnaRequest>(), It.IsAny<CancellationToken>()))
            .Callback(() => during?.Invoke()).ReturnsAsync(response);

    private static Task<bool> RunAsync(AiHarness h) =>
        new ExtractNextVisualDnaCommandHandler(h.Db, Mock.Of<IAssetStorage>(), h.KeyProtector.Object, h.Usage.Object, h.AiClient.Object,
            h.Settings, NullLogger<ExtractNextVisualDnaCommandHandler>.Instance).Handle(new ExtractNextVisualDnaCommand(), default);

    private static void VerifyCalls(AiHarness h, int times) =>
        h.AiClient.Verify(c => c.ExtractVisualDnaAsync(It.IsAny<VisualDnaRequest>(), It.IsAny<CancellationToken>()), Times.Exactly(times));

    [Fact]
    public async Task Worker_ExtractsOnce_RecordsUsage_AndApiReturnsDna()
    {
        var (h, revision) = await SetupAsync();

        (await RunAsync(h)).Should().BeTrue();
        (await RunAsync(h)).Should().BeFalse("ảnh đã rút rồi");

        VerifyCalls(h, 1);
        BibleEntryRevisionDto.From(await h.Db.BibleEntryRevisions.SingleAsync(r => r.Id == revision.Id)).VisualDna.Should().Be(Dna);
        h.Usage.Verify(u => u.RecordAsync(It.Is<AiUsageEntry>(e => e.Feature == ExtractNextVisualDnaCommandHandler.Feature
            && e.Status == AiUsageStatus.Succeeded && e.PromptTokens == 10), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Worker_AiFailure_LeavesDnaEmpty_AndDoesNotRetry()
    {
        var (h, revision) = await SetupAsync();
        Reply(h, new VisualDnaResponse(false, null, "m", null, null, DateTime.UtcNow, DateTime.UtcNow, "RATE_LIMITED", "429"));

        await RunAsync(h);
        (await RunAsync(h)).Should().BeFalse();

        VerifyCalls(h, 1);
        (await h.Db.BibleEntryRevisions.SingleAsync(r => r.Id == revision.Id)).VisualDna.Should().BeNull();
    }

    [Fact]
    public async Task Worker_ImageAiOff_DoesNotSpendTokens()
    {
        var (h, _) = await SetupAsync(AiImageLevel.Off);
        (await RunAsync(h)).Should().BeFalse();
        VerifyCalls(h, 0);
    }

    [Fact]
    public async Task Worker_QuotaExceeded_DoesNotCallAi()
    {
        var (h, _) = await SetupAsync();
        h.Usage.Setup(u => u.TryStartRequestAsync(It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AiAvailability.Blocked(AiUsageStatus.QuotaExceeded, "hết"));
        await RunAsync(h);
        VerifyCalls(h, 0);
    }

    [Fact]
    public async Task Worker_ImageResubmittedWhileWaiting_DropsOldResult_ThenExtractsNewImage()
    {
        var (h, revision) = await SetupAsync();
        var resubmitted = false;
        Reply(h, new VisualDnaResponse(true, Dna, "m", 1, 1, DateTime.UtcNow, DateTime.UtcNow, null, null), () =>
        {
            if (resubmitted) return;
            resubmitted = true;
            revision.SubmitConcept(AiHarness.Artist, Image, null);
            h.Db.BibleRevisionEvents.Add(revision.Events.Last());
            h.Db.SaveChanges();
        });

        await RunAsync(h);
        revision.VisualDna.Should().BeNull("kết quả thuộc ảnh cũ");
        await RunAsync(h);

        VerifyCalls(h, 2);
        revision.VisualDna.Should().Be(Dna);
    }

    // ---- Domain + prompt ----

    [Fact]
    public void Resubmit_ClearsDna_LockKeepsIt()
    {
        var entry = BibleEntry.Create(Guid.NewGuid(), BibleEntryCategory.Character, "MAI", "Mai", "mô tả");
        var r = entry.AddRevision("Bản đầu", "{}", "h", isInitialVersion: true);
        r.SubmitConcept(Guid.NewGuid(), Image, null);
        r.SetVisualDna(r.CurrentConceptEventId!.Value, Dna).Should().BeTrue();
        r.SubmitConcept(Guid.NewGuid(), Image, null);
        r.VisualDna.Should().BeNull();

        r.Lock(Guid.NewGuid());
        r.SetVisualDna(r.CurrentConceptEventId!.Value, Dna).Should().BeTrue("chỉ là metadata, không đổi nội dung đã khoá");
        r.ContentHash.Should().Be("h");
    }

    [Fact]
    public void Prompt_PrefersDna_FallsBackToDescription_FingerprintUnchanged()
    {
        var mai = new AiImageDraftRules.CharacterContext(Guid.NewGuid(), "Mai", "cô gái áo vàng", Guid.NewGuid());
        var withDna = mai with { VisualDna = Dna };
        string Build(AiImageDraftRules.CharacterContext c) =>
            AiImageDraftRules.BuildEditable(AiImageTool.TextToImage, false, null, "phòng khách", [c], null, false);

        Build(withDna).Should().Contain($"Character Mai: {Dna}").And.NotContain("cô gái áo vàng");
        Build(mai).Should().Contain("Character Mai: cô gái áo vàng");
        Build(mai with { Description = null, VisualDna = Dna }).Should().Contain(Dna);

        var scene = new AiImageDraftRules.SceneContext("phòng khách", [], null);
        AiImageDraftRules.ContentFingerprint(scene, [withDna]).Should().Be(AiImageDraftRules.ContentFingerprint(scene, [mai]),
            "Visual DNA rút xong muộn không được làm nháp đang chờ thành nội dung cũ");
    }

    // ---- TASK-524: token ----

    [Theory]
    [InlineData(100, 40, 500, 400)] // Gemini OpenAI-compat: token suy nghĩ chỉ nằm trong total
    [InlineData(100, 40, 140, 40)]  // OpenAI: completion đã gồm token suy nghĩ
    [InlineData(100, 40, null, 40)]
    public async Task Agent_CountsThinkingTokens_WithoutDoubleCounting(int input, int output, int? total, long expected)
    {
        var chat = new Mock<IChatClient>();
        chat.Setup(c => c.GetResponseAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChatResponse(new ChatMessage(ChatRole.Assistant, """{"face":"round"}"""))
            {
                Usage = new UsageDetails { InputTokenCount = input, OutputTokenCount = output, TotalTokenCount = total }
            });
        var png = new ImageReference("concept", "image/png", Convert.ToBase64String(MockImageGenerator.Png1x1));

        var r = await new VisualDnaAgent(chat.Object).RunAsync(
            new VisualDnaRequest(AiProtocol.ProviderGemini, "m", null, "Character", "Mai", png), default);

        r.PromptTokens.Should().Be(100);
        r.CompletionTokens.Should().Be(expected);
    }

    [Fact]
    public async Task Worker_ReservesTokens_AndSettlesThem()
    {
        var (h, _) = await SetupAsync();

        await RunAsync(h);

        h.Usage.Verify(u => u.TryStartRequestAsync(It.IsAny<Guid>(), h.Settings.VisionReservedTokens, It.IsAny<CancellationToken>()), Times.Once);
        h.Usage.Verify(u => u.RecordAsync(It.Is<AiUsageEntry>(e => e.ReservedTokens == h.Settings.VisionReservedTokens
            && e.ReservedAtUtc != null), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Worker_StoppedDuringCall_ReleasesReservation()
    {
        var (h, _) = await SetupAsync();
        h.AiClient.Setup(c => c.ExtractVisualDnaAsync(It.IsAny<VisualDnaRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        await FluentActions.Awaiting(() => RunAsync(h)).Should().ThrowAsync<OperationCanceledException>();

        h.Usage.Verify(u => u.ReleaseReservedTokensAsync(It.IsAny<Guid>(), h.Settings.VisionReservedTokens,
            CancellationToken.None, It.Is<DateTime?>(d => d != null)), Times.Once);
    }
}
