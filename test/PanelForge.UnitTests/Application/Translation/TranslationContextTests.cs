using FluentAssertions;
using Moq;
using PanelForge.Application.Features.Bible.Commands.Glossary;
using PanelForge.Application.Features.Quotas.Common;
using PanelForge.Application.Features.Translation;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Translation;

/// <summary>Plan 16 LTD-21: lô dịch gửi kèm các câu khác của trang và (khi bật) cách viết tên đã chốt trong Bible.</summary>
public sealed class TranslationContextTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<ITranslationUsageLedger> _ledger = new();
    private readonly Mock<ITranslationProvider> _provider = new();
    private readonly Series _series = Series.Create(Guid.NewGuid(), "Đốm Lửa", ReadingDirection.RightToLeft);
    private readonly TranslationText _line = new(Guid.NewGuid(), "Lam ơi, về Làng Lá thôi!");
    private TranslationBatch? _sent;

    public TranslationContextTests()
    {
        var bible = SeriesBible.Create(_series.Id, Guid.NewGuid(), "Master Bible");
        var village = bible.AddEntry(BibleEntryCategory.Location, "LANG_LA", "Làng Lá", "Ngôi làng");
        bible.AddEntry(BibleEntryCategory.Character, "LAM", "Lam", "Nhân vật chính");
        bible.AddEntry(BibleEntryCategory.Prop, "KIEM", "Kiếm Gió", "Không xuất hiện trong trang");
        _db.Series.Add(_series);
        _db.SeriesBibles.Add(bible);
        _db.SaveChanges();
        new UpsertBibleGlossaryTermCommandHandler(_db)
            .Handle(new UpsertBibleGlossaryTermCommand(_series.Id, village.Id, "en", "Leaf Village"), default)
            .GetAwaiter().GetResult();

        _ledger.Setup(l => l.ReserveAsync(It.IsAny<TranslationReservation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(TranslationReservationResult.Acquired);
        _ledger.Setup(l => l.CompleteAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<int>(),
                It.IsAny<TranslationUsageStatus>(), It.IsAny<long>(), It.IsAny<long>(), It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _provider.SetupGet(p => p.Provider).Returns(TranslationProvider.OpenAI);
        _provider.SetupGet(p => p.Meter).Returns(QuotaResourceType.TranslationTokens);
        _provider.SetupGet(p => p.IsEnabled).Returns(true);
        _provider.Setup(p => p.ReserveUnits(It.IsAny<TranslationBatch>(), It.IsAny<long>())).Returns(500);
        _provider.Setup(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<CancellationToken>()))
            .Callback((TranslationBatch batch, CancellationToken _) => _sent = batch)
            .ReturnsAsync(new TranslationProviderResult(TranslationProviderOutcome.Success,
                [_line with { Text = "Lam, back to Leaf Village!" }], Tokens: 40));
    }

    private Task Translate(bool useBible, params string[] pageContext) =>
        new TranslationOrchestrator(_db, _ledger.Object, [_provider.Object]).TranslateAsync(
            new TranslateBatchRequest(Guid.NewGuid(), _series.Id, Guid.NewGuid(), Guid.NewGuid(),
                new TranslationBatch("vi", "en", [_line], PageContext: pageContext)),
            new TranslationSettings(TranslationStrategy.Ai, TranslationProvider.OpenAI, UseBibleContext: useBible),
            default);

    [Fact]
    public async Task UseBibleContext_SendsAgreedTermsForNamesOnThePage()
    {
        await Translate(true, "  Đi đâu vậy?  ", "", "Nhanh lên!");

        _sent!.Glossary.Should().BeEquivalentTo(
            [new TranslationTerm("Làng Lá", "Leaf Village"), new TranslationTerm("Lam", "Lam")],
            "nhân vật chưa chốt giữ nguyên tên; mục không có trong trang thì không gửi");
        _sent.PageContext.Should().Equal("Đi đâu vậy?", "Nhanh lên!");
    }

    [Fact]
    public async Task BibleContextOff_SendsNoGlossary()
    {
        await Translate(false);

        _sent!.Glossary.Should().BeNull();
        _sent.PageContext.Should().BeNull();
    }

    [Fact]
    public async Task PageContext_IsCappedAt40Lines()
    {
        await Translate(false, Enumerable.Range(1, 60).Select(i => $"Câu {i}").ToArray());

        _sent!.PageContext.Should().HaveCount(40).And.StartWith("Câu 1");
    }
}
