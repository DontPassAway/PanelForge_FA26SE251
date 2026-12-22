using FluentAssertions;
using PanelForge.Application.Common;
using Moq;
using PanelForge.Application.Features.Series.Commands.CreateSeries;
using PanelForge.Application.Features.Series.Commands.DeleteSeries;
using PanelForge.Application.Features.Series.Commands.UpdateSeries;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.SeriesTests;

public class SeriesCommandTests
{
    private readonly Mock<IPanelForgeDbContext> _dbContextMock;
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly StudioWorkspace _studio;

    public SeriesCommandTests()
    {
        _dbContextMock = new Mock<IPanelForgeDbContext>();
        // COL-16: UpdateSeries kiểm người gọi là Producer của Studio
        _studio = StudioWorkspace.Create("Studio", _producerId);
        _dbContextMock.Setup(db => db.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(new List<StudioWorkspace> { _studio }));
    }

    [Fact]
    public async Task CreateSeries_WhenWorkspaceExists_ShouldCreateSeriesAndBible()
    {
        // Arrange
        var workspaceId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var workspace = StudioWorkspace.Create("Test Studio", Guid.NewGuid());
        typeof(StudioWorkspace).GetProperty("Id")!.SetValue(workspace, workspaceId);

        var member = WorkspaceMember.Create(workspaceId, userId, WorkspaceRole.Producer);

        var template = PanelForge.Domain.Entities.MasterData.PipelineTemplate.Create("STANDARD_MANGA", "Standard Manga", isDefault: true);
        var stage = PanelForge.Domain.Entities.MasterData.PipelineTemplateStage.Create(template.Id, "SCRIPT", "Script", 1, WorkspaceRole.Writer);
        template.Stages.Add(stage);

        var workspacesDbSet = DbSetMockHelper.CreateDbSetMock(new List<StudioWorkspace> { workspace });
        var membersDbSet = DbSetMockHelper.CreateDbSetMock(new List<WorkspaceMember> { member });
        var templatesDbSet = DbSetMockHelper.CreateDbSetMock(new List<PanelForge.Domain.Entities.MasterData.PipelineTemplate> { template });
        var pipelinesDbSet = DbSetMockHelper.CreateDbSetMock(new List<PanelForge.Domain.Entities.Workflow.PipelineDefinition>());
        var seriesList = new List<Series>();
        var seriesDbSet = DbSetMockHelper.CreateDbSetMock(seriesList);
        var biblesDbSet = DbSetMockHelper.CreateDbSetMock(new List<SeriesBible>());

        _dbContextMock.Setup(db => db.StudioWorkspaces).Returns(workspacesDbSet);
        _dbContextMock.Setup(db => db.WorkspaceMembers).Returns(membersDbSet);
        _dbContextMock.Setup(db => db.PipelineTemplates).Returns(templatesDbSet);
        _dbContextMock.Setup(db => db.PipelineDefinitions).Returns(pipelinesDbSet);
        _dbContextMock.Setup(db => db.Series).Returns(seriesDbSet);
        _dbContextMock.Setup(db => db.SeriesBibles).Returns(biblesDbSet);
        _dbContextMock.Setup(db => db.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var handler = new CreateSeriesCommandHandler(_dbContextMock.Object);
        var command = new CreateSeriesCommand(
            WorkspaceId: workspaceId,
            UserId: userId,
            Title: "Naruto"
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.Title.Should().Be("Naruto");
        result.Value.WorkspaceId.Should().Be(workspaceId);
    }

    /// <summary>Q45 (Plan 19): Producer bật AI sinh ảnh ngay trong modal tạo Series, chỉ khi Studio đã bật AI.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task CreateSeries_WithAiImageOn_RequiresStudioAi(bool studioAiEnabled, bool expectSuccess)
    {
        var workspaceId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var workspace = StudioWorkspace.Create("Test Studio", Guid.NewGuid());
        typeof(StudioWorkspace).GetProperty("Id")!.SetValue(workspace, workspaceId);
        var configs = new List<WorkspaceAiConfig>();
        if (studioAiEnabled) configs.Add(WorkspaceAiConfig.Create(workspaceId));

        _dbContextMock.Setup(db => db.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(new List<StudioWorkspace> { workspace }));
        _dbContextMock.Setup(db => db.WorkspaceMembers).Returns(DbSetMockHelper.CreateDbSetMock(
            new List<WorkspaceMember> { WorkspaceMember.Create(workspaceId, userId, WorkspaceRole.Producer) }));
        _dbContextMock.Setup(db => db.WorkspaceAiConfigs).Returns(DbSetMockHelper.CreateDbSetMock(configs));
        _dbContextMock.Setup(db => db.PipelineTemplates).Returns(
            DbSetMockHelper.CreateDbSetMock(new List<PanelForge.Domain.Entities.MasterData.PipelineTemplate>()));
        _dbContextMock.Setup(db => db.PipelineDefinitions).Returns(
            DbSetMockHelper.CreateDbSetMock(new List<PanelForge.Domain.Entities.Workflow.PipelineDefinition>()));
        _dbContextMock.Setup(db => db.Series).Returns(DbSetMockHelper.CreateDbSetMock(new List<Series>()));
        _dbContextMock.Setup(db => db.SeriesBibles).Returns(DbSetMockHelper.CreateDbSetMock(new List<SeriesBible>()));
        _dbContextMock.Setup(db => db.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var result = await new CreateSeriesCommandHandler(_dbContextMock.Object).Handle(
            new CreateSeriesCommand(workspaceId, userId, "AI Series", AiImageLevel: AiImageLevel.SuggestOnly), CancellationToken.None);

        result.IsSuccess.Should().Be(expectSuccess, result.ErrorMessage);
        if (expectSuccess) result.Value!.AiImageLevel.Should().Be(AiImageLevel.SuggestOnly);
        else result.ErrorCode.Should().Be(PanelForge.Application.Common.ResultErrorCodes.AiDisabled);
    }

    /// <summary>
    /// TASK-53: kiểu màu Producer chọn quyết định Color bật hay tắt; không chọn thì theo định dạng (F-02 / RF-11: Manga trắng đen).
    /// Quyết định 2026-11-29: cổng Editor theo trang là Pencil và Letter ở mọi định dạng; nhánh tranh (Ink/Color) không có cổng.
    /// </summary>
    [Theory]
    [InlineData("MANGA", null, null, false, SeriesColorMode.Monochrome)]
    [InlineData("WEBTOON", null, null, true, SeriesColorMode.FullColor)]
    [InlineData("MANGA", SeriesColorMode.FullColor, null, true, SeriesColorMode.FullColor)]
    [InlineData("WEBTOON", SeriesColorMode.Monochrome, null, false, SeriesColorMode.Monochrome)]
    [InlineData("MANGA", SeriesColorMode.ColorFirstPages, 4, true, SeriesColorMode.ColorFirstPages)]
    public async Task CreateSeries_FromTemplate_ColorEnabledFollowsColorMode(
        string format, SeriesColorMode? colorMode, int? firstPages, bool colorEnabled, SeriesColorMode expectedMode)
    {
        var workspaceId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var workspace = StudioWorkspace.Create("Test Studio", Guid.NewGuid());
        typeof(StudioWorkspace).GetProperty("Id")!.SetValue(workspace, workspaceId);
        var template = PanelForge.Domain.Entities.MasterData.PipelineTemplate.Create("STANDARD_MANGA", "Standard Manga", isDefault: true);
        foreach (var (code, name, order, role, gate) in new[]
                 {
                     ("PENCIL", "Pencil", 1, WorkspaceRole.Artist, (string?)"Approval"), ("INK", "Ink", 2, WorkspaceRole.Artist, null),
                     ("COLOR", "Color", 3, WorkspaceRole.Artist, null), ("LETTER", "Letter", 4, WorkspaceRole.Letterer, "Approval")
                 })
            template.Stages.Add(PanelForge.Domain.Entities.MasterData.PipelineTemplateStage.Create(template.Id, code, name, order, role, gate));
        var pipelines = new List<PanelForge.Domain.Entities.Workflow.PipelineDefinition>();

        _dbContextMock.Setup(db => db.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(new List<StudioWorkspace> { workspace }));
        _dbContextMock.Setup(db => db.WorkspaceMembers).Returns(DbSetMockHelper.CreateDbSetMock(
            new List<WorkspaceMember> { WorkspaceMember.Create(workspaceId, userId, WorkspaceRole.Producer) }));
        _dbContextMock.Setup(db => db.PipelineTemplates).Returns(DbSetMockHelper.CreateDbSetMock(
            new List<PanelForge.Domain.Entities.MasterData.PipelineTemplate> { template }));
        _dbContextMock.Setup(db => db.PipelineDefinitions).Returns(DbSetMockHelper.CreateDbSetMock(pipelines));
        _dbContextMock.Setup(db => db.Series).Returns(DbSetMockHelper.CreateDbSetMock(new List<Series>()));
        _dbContextMock.Setup(db => db.SeriesBibles).Returns(DbSetMockHelper.CreateDbSetMock(new List<SeriesBible>()));
        _dbContextMock.Setup(db => db.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var result = await new CreateSeriesCommandHandler(_dbContextMock.Object).Handle(
            new CreateSeriesCommand(WorkspaceId: workspaceId, UserId: userId, Title: "Series", Format: format,
                ColorMode: colorMode, ColorFirstPageCount: firstPages), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.ColorMode.Should().Be(expectedMode);
        result.Value.ColorFirstPageCount.Should().Be(firstPages);
        var stages = pipelines.Should().ContainSingle().Which.Stages;
        stages.Single(s => s.Slug == "color").IsEnabled.Should().Be(colorEnabled);
        stages.Single(s => s.Slug == "pencil").IsApprovalGate.Should().BeTrue();
        stages.Where(s => s.Slug is "ink" or "color").Should().OnlyContain(s => !s.IsApprovalGate);
        stages.Single(s => s.Slug == "letter").IsApprovalGate.Should().BeTrue();
    }

    /// <summary>Quyết định 2026-12-09: series mới luôn có hướng trái/phải; cuộn dọc chỉ là kiểu hiển thị.</summary>
    [Theory]
    [InlineData("MANGA", null, null, ReadingDirection.RightToLeft, ReaderLayout.Paged)]
    [InlineData("WEBTOON", null, null, ReadingDirection.LeftToRight, ReaderLayout.VerticalScroll)]
    [InlineData("COMIC", null, null, ReadingDirection.LeftToRight, ReaderLayout.Paged)]
    [InlineData("WEBTOON", ReadingDirection.RightToLeft, ReaderLayout.Paged, ReadingDirection.RightToLeft, ReaderLayout.Paged)]
    public async Task CreateSeries_AlwaysHasProductionDirection_AndSeparateReaderLayout(
        string format, ReadingDirection? direction, ReaderLayout? layout, ReadingDirection expectedDirection, ReaderLayout expectedLayout)
    {
        var workspaceId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var workspace = StudioWorkspace.Create("Test Studio", Guid.NewGuid());
        typeof(StudioWorkspace).GetProperty("Id")!.SetValue(workspace, workspaceId);
        var template = PanelForge.Domain.Entities.MasterData.PipelineTemplate.Create("STANDARD_MANGA", "Standard Manga", isDefault: true);
        template.Stages.Add(PanelForge.Domain.Entities.MasterData.PipelineTemplateStage.Create(template.Id, "PENCIL", "Pencil", 1, WorkspaceRole.Artist));
        _dbContextMock.Setup(db => db.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(new List<StudioWorkspace> { workspace }));
        _dbContextMock.Setup(db => db.WorkspaceMembers).Returns(DbSetMockHelper.CreateDbSetMock(
            new List<WorkspaceMember> { WorkspaceMember.Create(workspaceId, userId, WorkspaceRole.Producer) }));
        _dbContextMock.Setup(db => db.PipelineTemplates).Returns(DbSetMockHelper.CreateDbSetMock(
            new List<PanelForge.Domain.Entities.MasterData.PipelineTemplate> { template }));
        _dbContextMock.Setup(db => db.PipelineDefinitions).Returns(DbSetMockHelper.CreateDbSetMock(
            new List<PanelForge.Domain.Entities.Workflow.PipelineDefinition>()));
        _dbContextMock.Setup(db => db.Series).Returns(DbSetMockHelper.CreateDbSetMock(new List<Series>()));
        _dbContextMock.Setup(db => db.SeriesBibles).Returns(DbSetMockHelper.CreateDbSetMock(new List<SeriesBible>()));
        _dbContextMock.Setup(db => db.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var result = await new CreateSeriesCommandHandler(_dbContextMock.Object).Handle(
            new CreateSeriesCommand(workspaceId, userId, "Series", format, direction, ReaderLayout: layout), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.ReadingDirection.Should().Be(expectedDirection);
        result.Value.ReaderLayout.Should().Be(expectedLayout);
    }

    /// <summary>TASK-53: "màu vài trang đầu" cần số trang 1..100, sai thì báo lỗi (400) và không tạo gì.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(101)]
    public async Task CreateSeries_ColorFirstPages_WithoutValidPageCount_Fails(int? firstPages)
    {
        var workspaceId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var workspace = StudioWorkspace.Create("Test Studio", Guid.NewGuid());
        typeof(StudioWorkspace).GetProperty("Id")!.SetValue(workspace, workspaceId);
        var series = new List<Series>();
        _dbContextMock.Setup(db => db.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(new List<StudioWorkspace> { workspace }));
        _dbContextMock.Setup(db => db.WorkspaceMembers).Returns(DbSetMockHelper.CreateDbSetMock(
            new List<WorkspaceMember> { WorkspaceMember.Create(workspaceId, userId, WorkspaceRole.Producer) }));
        _dbContextMock.Setup(db => db.Series).Returns(DbSetMockHelper.CreateDbSetMock(series));

        var result = await new CreateSeriesCommandHandler(_dbContextMock.Object).Handle(
            new CreateSeriesCommand(WorkspaceId: workspaceId, UserId: userId, Title: "Series",
                ColorMode: SeriesColorMode.ColorFirstPages, ColorFirstPageCount: firstPages), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("số trang màu");
        series.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateSeries_WithoutTemplate_FallbackPipelineAssignsReviewAndApprovedToEditor()
    {
        // Arrange: không có PipelineTemplate nào → dùng nhánh dự phòng, phải khớp seed STANDARD_MANGA (Review/Approved do Editor)
        var workspaceId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var workspace = StudioWorkspace.Create("Test Studio", Guid.NewGuid());
        typeof(StudioWorkspace).GetProperty("Id")!.SetValue(workspace, workspaceId);
        var member = WorkspaceMember.Create(workspaceId, userId, WorkspaceRole.Producer);

        var pipelines = new List<PanelForge.Domain.Entities.Workflow.PipelineDefinition>();

        _dbContextMock.Setup(db => db.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(new List<StudioWorkspace> { workspace }));
        _dbContextMock.Setup(db => db.WorkspaceMembers).Returns(DbSetMockHelper.CreateDbSetMock(new List<WorkspaceMember> { member }));
        _dbContextMock.Setup(db => db.PipelineTemplates).Returns(DbSetMockHelper.CreateDbSetMock(new List<PanelForge.Domain.Entities.MasterData.PipelineTemplate>()));
        _dbContextMock.Setup(db => db.PipelineDefinitions).Returns(DbSetMockHelper.CreateDbSetMock(pipelines));
        _dbContextMock.Setup(db => db.Series).Returns(DbSetMockHelper.CreateDbSetMock(new List<Series>()));
        _dbContextMock.Setup(db => db.SeriesBibles).Returns(DbSetMockHelper.CreateDbSetMock(new List<SeriesBible>()));
        _dbContextMock.Setup(db => db.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var handler = new CreateSeriesCommandHandler(_dbContextMock.Object);

        // Act
        var result = await handler.Handle(new CreateSeriesCommand(WorkspaceId: workspaceId, UserId: userId, Title: "Naruto"), CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var stages = pipelines.Single().GetOrderedStages();
        // SCR-12 (D1): kịch bản không còn là stage pipeline; nhóm bỏ Thumbnail → bắt đầu từ Pencil.
        // TASK-36: có Color sau Ink; Series mặc định Manga không màu nên Color tắt.
        stages.Select(s => s.Slug).Should().Equal("pencil", "ink", "color", "letter", "review", "approved");
        stages.Single(s => s.Slug == "ink").Track.Should().Be("A");
        stages.Single(s => s.Slug == "color").Track.Should().Be("A");
        stages.Single(s => s.Slug == "color").IsEnabled.Should().BeFalse();
        stages.Single(s => s.Slug == "letter").Track.Should().Be("B");
        stages.Single(s => s.Slug == "review").Track.Should().BeNull();
        stages.Single(s => s.Slug == "review").AllowedRole.Should().Be(WorkspaceRole.Editor);
        stages.Single(s => s.Slug == "review").IsApprovalGate.Should().BeTrue();
        // Quyết định 2026-11-28: chỉ Gate 2 theo trang + Gate 3 chốt chương; Review cấp chương tắt mặc định
        stages.Single(s => s.Slug == "review").IsEnabled.Should().BeFalse();
        // Quyết định 2026-11-29: Editor duyệt Pencil (trước Ink) và Letter (trang ghép, bước cuối); Ink không có cổng
        stages.Where(s => s.Slug is "pencil" or "letter").Should().OnlyContain(s => s.IsApprovalGate);
        stages.Single(s => s.Slug == "ink").IsApprovalGate.Should().BeFalse();
        stages.Single(s => s.Slug == "approved").AllowedRole.Should().Be(WorkspaceRole.Editor);
    }

    [Fact]
    public async Task CreateSeries_WhenUserIsNotProducer_ShouldReturnFailure()
    {
        // Arrange (UC-03: Writer cannot create Series)
        var workspaceId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var workspace = StudioWorkspace.Create("Test Studio", Guid.NewGuid());
        typeof(StudioWorkspace).GetProperty("Id")!.SetValue(workspace, workspaceId);

        var member = WorkspaceMember.Create(workspaceId, userId, WorkspaceRole.Writer);

        var workspacesDbSet = DbSetMockHelper.CreateDbSetMock(new List<StudioWorkspace> { workspace });
        var membersDbSet = DbSetMockHelper.CreateDbSetMock(new List<WorkspaceMember> { member });

        _dbContextMock.Setup(db => db.StudioWorkspaces).Returns(workspacesDbSet);
        _dbContextMock.Setup(db => db.WorkspaceMembers).Returns(membersDbSet);

        var handler = new CreateSeriesCommandHandler(_dbContextMock.Object);
        var command = new CreateSeriesCommand(
            WorkspaceId: workspaceId,
            UserId: userId,
            Title: "Naruto"
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Producer");
    }

    /// <summary>STY-15 (spec V3 §6.3 X12): DraftPerStep bị ẩn, tạo hay sửa Series với mức này trả Validation (400).</summary>
    [Fact]
    public async Task CreateSeries_WithDraftPerStep_IsRejected()
    {
        var result = await new CreateSeriesCommandHandler(_dbContextMock.Object).Handle(
            new CreateSeriesCommand(Guid.NewGuid(), Guid.NewGuid(), "AI Series", AiImageLevel: AiImageLevel.DraftPerStep),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PanelForge.Application.Common.ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task UpdateSeries_WithDraftPerStep_IsRejected_ButLegacySeriesStaysReadable()
    {
        var series = Series.Create(Guid.NewGuid(), "Legacy", ReadingDirection.LeftToRight);
        series.SetAiImageLevel(AiImageLevel.DraftPerStep);
        _dbContextMock.Setup(db => db.Series).Returns(DbSetMockHelper.CreateDbSetMock(new List<Series> { series }));

        var result = await new UpdateSeriesCommandHandler(_dbContextMock.Object).Handle(
            new UpdateSeriesCommand(series.Id, Guid.NewGuid(), "Legacy", null, ReadingDirection.LeftToRight,
                AiImageLevel: AiImageLevel.DraftPerStep),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PanelForge.Application.Common.ResultErrorCodes.Validation);
        series.AiImageLevel.Should().Be(AiImageLevel.DraftPerStep);
    }

    [Fact]
    public async Task UpdateSeries_WhenSeriesExists_ShouldUpdateDetails()
    {
        // Arrange
        var seriesId = Guid.NewGuid();
        var series = Series.Create(_studio.Id, "Old Title", ReadingDirection.LeftToRight);
        typeof(Series).GetProperty("Id")!.SetValue(series, seriesId);

        var seriesDbSet = DbSetMockHelper.CreateDbSetMock(new List<Series> { series });
        _dbContextMock.Setup(db => db.Series).Returns(seriesDbSet);
        _dbContextMock.Setup(db => db.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var handler = new UpdateSeriesCommandHandler(_dbContextMock.Object);
        var command = new UpdateSeriesCommand(
            SeriesId: seriesId,
            UserId: _producerId,
            Title: "New Title",
            Synopsis: "Updated Synopsis",
            ReadingDirection: ReadingDirection.RightToLeft,
            ReaderLayout: ReaderLayout.VerticalScroll
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.Title.Should().Be("New Title");
        result.Value.ReadingDirection.Should().Be(ReadingDirection.RightToLeft);
        result.Value.ReaderLayout.Should().Be(ReaderLayout.VerticalScroll);
    }

    [Fact]
    public async Task UpdateSeries_KeepsThePipelineOfTheSeries()
    {
        var series = Series.Create(_studio.Id, "Title", ReadingDirection.RightToLeft);
        var pipelineId = Guid.NewGuid();
        series.SetPipelineDefinition(pipelineId);
        _dbContextMock.Setup(db => db.Series).Returns(DbSetMockHelper.CreateDbSetMock(new List<Series> { series }));
        _dbContextMock.Setup(db => db.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var result = await new UpdateSeriesCommandHandler(_dbContextMock.Object).Handle(new UpdateSeriesCommand(
            series.Id, _producerId, "New title", null, ReadingDirection.RightToLeft), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        series.PipelineDefinitionId.Should().Be(pipelineId);
    }

    [Fact]
    public async Task UpdateSeries_WhenSeriesHasChapters_BlocksReadingDirectionChange()
    {
        var series = Series.Create(_studio.Id, "Title", ReadingDirection.RightToLeft);
        series.Chapters.Add(Chapter.Create(series.Id, 1m));
        _dbContextMock.Setup(db => db.Series).Returns(DbSetMockHelper.CreateDbSetMock(new List<Series> { series }));
        _dbContextMock.Setup(db => db.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        var handler = new UpdateSeriesCommandHandler(_dbContextMock.Object);

        var flipped = await handler.Handle(new UpdateSeriesCommand(
            series.Id, _producerId, "Title", null, ReadingDirection.LeftToRight), CancellationToken.None);
        var kept = await handler.Handle(new UpdateSeriesCommand(
            series.Id, _producerId, "New title", null, ReadingDirection.RightToLeft), CancellationToken.None);

        flipped.IsSuccess.Should().BeFalse();
        flipped.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        series.ReadingDirection.Should().Be(ReadingDirection.RightToLeft);
        kept.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task UpdateSeries_SetsCompleted_AndNullLeavesItUnchanged()
    {
        var series = Series.Create(_studio.Id, "Title", ReadingDirection.LeftToRight);
        _dbContextMock.Setup(db => db.Series).Returns(DbSetMockHelper.CreateDbSetMock(new List<Series> { series }));
        _dbContextMock.Setup(db => db.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        var handler = new UpdateSeriesCommandHandler(_dbContextMock.Object);

        var done = await handler.Handle(new UpdateSeriesCommand(
            series.Id, _producerId, "Title", null, ReadingDirection.LeftToRight, IsCompleted: true), CancellationToken.None);
        done.Value!.IsCompleted.Should().BeTrue();

        var untouched = await handler.Handle(new UpdateSeriesCommand(
            series.Id, _producerId, "Title 2", null, ReadingDirection.LeftToRight), CancellationToken.None);
        untouched.Value!.IsCompleted.Should().BeTrue();
    }

    [Fact]
    public async Task DeleteSeries_WhenSeriesExists_ShouldCallRemoveOnDbContext()
    {
        // Arrange
        var seriesId = Guid.NewGuid();
        var series = Series.Create(Guid.NewGuid(), "To Delete", ReadingDirection.RightToLeft);
        typeof(Series).GetProperty("Id")!.SetValue(series, seriesId);

        var seriesList = new List<Series> { series };
        var seriesDbSet = DbSetMockHelper.CreateDbSetMock(seriesList);
        _dbContextMock.Setup(db => db.Series).Returns(seriesDbSet);
        _dbContextMock.Setup(db => db.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var handler = new DeleteSeriesCommandHandler(_dbContextMock.Object);
        var command = new DeleteSeriesCommand(seriesId, Guid.NewGuid());

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        seriesList.Should().BeEmpty();
        _dbContextMock.Verify(m => m.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }
}
