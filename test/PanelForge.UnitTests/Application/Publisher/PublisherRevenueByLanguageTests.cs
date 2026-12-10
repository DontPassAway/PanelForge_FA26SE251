using FluentAssertions;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Publisher.Queries.GetPublisherRevenue;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Publisher;

/// <summary>GAP-06 (REL-12): doanh thu Publisher lọc và tách theo ấn bản ngôn ngữ.</summary>
public class PublisherRevenueByLanguageTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly DomainSeries _series;

    public PublisherRevenueByLanguageTests()
    {
        var studio = StudioWorkspace.Create("Studio Moon", Guid.NewGuid());
        _db.StudioWorkspaces.Add(studio);
        _series = DomainSeries.Create(studio.Id, "Moon Blade", ReadingDirection.RightToLeft, genre: "Fantasy");
        _db.Series.Add(_series);
        var chapter = Chapter.Create(_series.Id, 1, "Khởi đầu");
        _db.Chapters.Add(chapter);

        void Unlock(string? language, decimal amount)
        {
            var reader = Guid.NewGuid();
            var tx = PaymentTransaction.Create(reader, $"ORD{Guid.NewGuid():N}"[..12], PaymentTransactionType.ChapterUnlock,
                amount, "", "970436", "0123", "PANELFORGE", studio.Id, _series.Id, chapter.Id, language);
            tx.Approve(null);
            _db.PaymentTransactions.Add(tx);
            _db.ChapterEntitlements.Add(ChapterEntitlement.Create(
                reader, chapter.Id, _series.Id, studio.Id, amount, tx.Id, language: language ?? ContentLanguages.Original));
        }

        Unlock("vi", 5_000);
        Unlock(null, 3_000); // giao dịch cũ không ghi ngôn ngữ = bản gốc
        Unlock("en", 7_000);
        _db.ChapterViews.AddRange(
            ChapterView.Create(chapter.Id, _series.Id, "a", DateTime.UtcNow, "vi"),
            ChapterView.Create(chapter.Id, _series.Id, "b", DateTime.UtcNow, "en"),
            ChapterView.Create(chapter.Id, _series.Id, "c", DateTime.UtcNow, "en"));
        _db.SaveChanges();
    }

    [Fact]
    public async Task Revenue_ReturnsByLanguageBreakdown()
    {
        var dto = (await new GetPublisherRevenueQueryHandler(_db).Handle(new GetPublisherRevenueQuery(), default)).Value!;

        dto.Language.Should().BeNull();
        dto.Summary.ChapterRevenueVnd.Should().Be(15_000);
        dto.ByLanguage.Should().BeEquivalentTo(new[]
        {
            new PublisherLanguageRevenueDto("vi", "VND", 8_000, 2, 1),
            new PublisherLanguageRevenueDto("en", "VND", 7_000, 1, 2),
            new PublisherLanguageRevenueDto("ja", "VND", 0, 0, 0)
        });
    }

    [Fact]
    public async Task Revenue_FilteredByLanguage_OnlyCountsThatEdition()
    {
        var dto = (await new GetPublisherRevenueQueryHandler(_db).Handle(new GetPublisherRevenueQuery(Language: "en"), default)).Value!;

        dto.Language.Should().Be("en");
        var row = dto.Series.Should().ContainSingle().Subject;
        row.ChapterRevenueVnd.Should().Be(7_000);
        row.ChapterUnlocks.Should().Be(1);
        row.TotalViews.Should().Be(2);
        dto.ByLanguage.Should().ContainSingle().Which.Language.Should().Be("en");
    }

    [Fact]
    public async Task Revenue_UnsupportedLanguage_ReturnsValidation()
    {
        var result = await new GetPublisherRevenueQueryHandler(_db).Handle(new GetPublisherRevenueQuery(Language: "xx"), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }
}
