using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using PanelForge.API.Controllers;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Application.Features.AiImages.Queries.GetAiImageDraft;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.AiImages;

public class DraftSheetTests
{
    private const string Png = "data:image/png;base64,iVBORw0KGgo=";
    private const string Jpeg = "data:image/jpeg;base64,/9j/";
    private readonly Mock<IPanelForgeDbContext> _db = new();
    private readonly Mock<IAssetStorage> _storage = new();
    private readonly SeriesBible _bible = SeriesBible.Create(Guid.NewGuid(), Guid.NewGuid(), "Bible");
    private readonly BibleEntry _entry;
    private readonly List<BibleEntryRevision> _revisions = [];

    public DraftSheetTests()
    {
        _entry = BibleEntry.Create(_bible.Id, BibleEntryCategory.Character, "MAI", "Mai", "Mô tả", referenceImageUrl: Jpeg);
        _db.Setup(d => d.SeriesBibles).Returns(DbSetMockHelper.CreateDbSetMock(new List<SeriesBible> { _bible }));
        _db.Setup(d => d.BibleEntries).Returns(DbSetMockHelper.CreateDbSetMock(new List<BibleEntry> { _entry }));
        _db.Setup(d => d.BibleEntryRevisions).Returns(DbSetMockHelper.CreateDbSetMock(_revisions));
    }

    private Guid Revision(string stage, string? url, bool locked = true, Guid? entryId = null)
    {
        var revision = BibleEntryRevision.Create(entryId ?? _entry.Id, _revisions.Count + 1, "V", "{}", "hash", stageName: stage);
        if (url != null) revision.SubmitConcept(Guid.NewGuid(), url, null);
        if (locked) revision.Lock(Guid.NewGuid());
        _revisions.Add(revision);
        return revision.Id;
    }

    private Task<AiImageDraftRules.SheetResult> Load(bool canon, int max, params AiImageDraftRules.SheetSource[] sources) =>
        AiImageDraftRules.LoadSheetsAsync(_db.Object, _storage.Object, _bible.SeriesId, sources, max, canon, default);

    [Fact]
    public async Task Separate_variants_share_only_their_own_panel_numbers()
    {
        var child = Revision("Lúc nhỏ", Png);
        var adult = Revision("Trưởng thành", Jpeg);
        var result = await Load(true, 2, new(_entry.Id, child, [3]), new(_entry.Id, adult, [2]), new(_entry.Id, child, [1, 3]));
        result.Missing.Should().BeEmpty();
        result.References.Select(r => r.Label).Should().Equal("Mai (Lúc nhỏ) – khung 1, 3", "Mai (Trưởng thành) – khung 2");
        result.References.Select(r => r.MimeType).Should().Equal("image/png", "image/jpeg");
    }

    [Fact]
    public async Task Canon_reports_each_invalid_pair_without_using_the_entry_image()
    {
        var missing = await Load(true, 10,
            new(_entry.Id, null, [1]),
            new(_entry.Id, Revision("Mới", Png, false), [2]),
            new(_entry.Id, Revision("Rỗng", null), [3]),
            new(_entry.Id, Revision("Hỏng", "data:image/png;base64,???"), [4]),
            new(_entry.Id, Revision("Khác", Png, entryId: Guid.NewGuid()), [5]),
            new(Guid.NewGuid(), null, [6]));
        missing.References.Should().BeEmpty();
        missing.Missing.Should().HaveCount(6).And.OnlyContain(m => m.Reason.Length > 0);
        missing.Missing.SelectMany(m => m.Source.PanelNumbers).Should().Equal(1, 2, 3, 4, 5, 6);
    }

    [Fact]
    public async Task Canon_reports_unavailable_storage_and_reference_limits()
    {
        var url = $"/api/series/{_bible.SeriesId}/bible/assets/{new string('a', 64)}";
        var source = new AiImageDraftRules.SheetSource(_entry.Id, Revision("Mai", url), []);
        _storage.Setup(s => s.OpenReadAsync(It.IsAny<string>(), default)).ThrowsAsync(new IOException());
        (await Load(true, 1, source)).Missing.Should().ContainSingle().Which.Reason.Should().Contain("kho ảnh");
        (await Load(true, 0, source)).Missing.Should().ContainSingle().Which.Reason.Should().Contain("giới hạn");
    }

    [Fact]
    public async Task Legacy_loader_keeps_entry_fallback_unlocked_concepts_and_limit()
    {
        var fallback = new AiImageDraftRules.SheetSource(_entry.Id, null, []);
        var concept = new AiImageDraftRules.SheetSource(_entry.Id, Revision("Mai", Png, false), []);
        var result = await Load(false, 1, fallback);
        result.References.Should().ContainSingle().Which.Label.Should().Be("Mai");
        result.References.Single().MimeType.Should().Be("image/jpeg");
        (await Load(false, 1, concept, fallback)).References.Should().ContainSingle().Which.MimeType.Should().Be("image/png");
        (await Load(false, 0, fallback)).References.Should().BeEmpty();
        var bad = new AiImageDraftRules.SheetSource(_entry.Id, Revision("Hỏng", "bad"), []);
        var skipped = await Load(false, 1, new(Guid.NewGuid(), null, []), bad);
        skipped.References.Should().BeEmpty();
        skipped.Missing.Should().BeEmpty();
    }

    [Fact]
    public async Task Regenerate_page_returns_validation_error_without_queueing_a_panel()
    {
        var draft = AiImageDraft.Create(Guid.NewGuid(), _bible.SeriesId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), AiImageTool.LineArt, AiImageDraftPurpose.Draft, false, Guid.NewGuid(), null,
            "prompt", "tpl", "[]", "[]", null, null, "p", "m");
        var dto = AiImageDraftDto.From(draft) with { PanelId = null };
        var mediator = new Mock<IMediator>(MockBehavior.Strict);
        mediator.Setup(m => m.Send(It.IsAny<GetAiImageDraftQuery>(), default)).ReturnsAsync(Result<AiImageDraftDto>.Success(dto));
        var controller = new AiImageDraftsController(mediator.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        var response = await controller.Regenerate(draft.SeriesId, draft.Id, null, default);
        var error = response.Should().BeOfType<BadRequestObjectResult>().Subject;
        error.Value.Should().BeEquivalentTo(new { code = ResultErrorCodes.Validation, error = "Chưa hỗ trợ sinh lại nháp ảnh cả trang." });
    }
}
