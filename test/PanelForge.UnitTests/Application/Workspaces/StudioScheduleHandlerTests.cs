using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Workspaces.Schedule;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Workspaces;

/// <summary>Plan 43 D4: lịch làm việc của Studio.</summary>
public class StudioScheduleHandlerTests
{
    private readonly Mock<IPanelForgeDbContext> _db = new();
    private readonly Mock<IWorkspaceAuthorizationService> _auth = new();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly StudioWorkspace _workspace = StudioWorkspace.Create("Studio", Guid.NewGuid());
    private readonly List<StudioHoliday> _holidays = [];

    public StudioScheduleHandlerTests()
    {
        _db.Setup(d => d.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(new List<StudioWorkspace> { _workspace }));
        _db.Setup(d => d.StudioHolidays).Returns(() => DbSetMockHelper.CreateDbSetMock(_holidays));
    }

    private void Allow(bool allowed = true)
        => _auth.Setup(a => a.IsOwnerOrProducerAsync(_userId, _workspace.Id, It.IsAny<CancellationToken>())).ReturnsAsync(allowed);

    [Fact]
    public async Task UpdateSchedule_SavesAllThreeFields()
    {
        Allow();
        var result = await new UpdateWorkspaceScheduleCommandHandler(_db.Object, _auth.Object)
            .Handle(new UpdateWorkspaceScheduleCommand(_userId, _workspace.Id, "Asia/Tokyo", 6, false), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(new WorkspaceScheduleDto("Asia/Tokyo", 6, false));
        _workspace.TimeZone.Should().Be("Asia/Tokyo");
        _workspace.DigestHour.Should().Be(6);
        _workspace.SkipWeekends.Should().BeFalse();
        _db.Verify(d => d.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UpdateSchedule_InvalidHour_IsValidationError()
    {
        Allow();
        var result = await new UpdateWorkspaceScheduleCommandHandler(_db.Object, _auth.Object)
            .Handle(new UpdateWorkspaceScheduleCommand(_userId, _workspace.Id, "Asia/Tokyo", 24, true), CancellationToken.None);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task UpdateSchedule_NonProducer_IsForbidden()
    {
        Allow(false);
        var result = await new UpdateWorkspaceScheduleCommandHandler(_db.Object, _auth.Object)
            .Handle(new UpdateWorkspaceScheduleCommand(_userId, _workspace.Id, "Asia/Tokyo", 6, false), CancellationToken.None);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        _workspace.TimeZone.Should().Be(StudioWorkspace.DefaultTimeZone);
    }

    [Fact]
    public async Task AddHoliday_DuplicateDate_IsConflict()
    {
        Allow();
        var date = new DateOnly(2027, 5, 1);
        _holidays.Add(StudioHoliday.Create(_workspace.Id, date, "Quốc tế Lao động"));

        var result = await new AddStudioHolidayCommandHandler(_db.Object, _auth.Object)
            .Handle(new AddStudioHolidayCommand(_userId, _workspace.Id, date, null), CancellationToken.None);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _holidays.Should().HaveCount(1);
    }

    [Fact]
    public async Task AddHoliday_BlankName_UsesDefault()
    {
        Allow();
        var result = await new AddStudioHolidayCommandHandler(_db.Object, _auth.Object)
            .Handle(new AddStudioHolidayCommand(_userId, _workspace.Id, new DateOnly(2027, 3, 8), " "), CancellationToken.None);

        result.Value.Name.Should().Be("Ngày nghỉ");
        _holidays.Should().ContainSingle(h => h.Date == new DateOnly(2027, 3, 8));
    }

    [Fact]
    public async Task HolidayEndpoints_NonProducer_AreForbidden()
    {
        Allow(false);
        var add = await new AddStudioHolidayCommandHandler(_db.Object, _auth.Object)
            .Handle(new AddStudioHolidayCommand(_userId, _workspace.Id, new DateOnly(2027, 3, 8), null), CancellationToken.None);
        var list = await new GetStudioHolidaysQueryHandler(_db.Object, _auth.Object)
            .Handle(new GetStudioHolidaysQuery(_userId, _workspace.Id), CancellationToken.None);
        var fill = await new FillVietnamHolidaysCommandHandler(_db.Object, _auth.Object)
            .Handle(new FillVietnamHolidaysCommand(_userId, _workspace.Id, 2027), CancellationToken.None);
        var delete = await new DeleteStudioHolidayCommandHandler(_db.Object, _auth.Object)
            .Handle(new DeleteStudioHolidayCommand(_userId, _workspace.Id, Guid.NewGuid()), CancellationToken.None);

        new[] { add.ErrorCode, list.ErrorCode, fill.ErrorCode, delete.ErrorCode }
            .Should().AllBe(ResultErrorCodes.Forbidden);
        _holidays.Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteHoliday_OtherStudio_IsNotFound()
    {
        Allow();
        var other = StudioHoliday.Create(Guid.NewGuid(), new DateOnly(2027, 1, 1), "Khác");
        _holidays.Add(other);

        var result = await new DeleteStudioHolidayCommandHandler(_db.Object, _auth.Object)
            .Handle(new DeleteStudioHolidayCommand(_userId, _workspace.Id, other.Id), CancellationToken.None);

        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        _holidays.Should().Contain(other);
    }

    [Fact]
    public async Task FillVietnam_AddsFixedAndLunarDays_SkipsExisting()
    {
        Allow();
        _holidays.Add(StudioHoliday.Create(_workspace.Id, new DateOnly(2027, 1, 1), "Đã có"));

        var result = await new FillVietnamHolidaysCommandHandler(_db.Object, _auth.Object)
            .Handle(new FillVietnamHolidaysCommand(_userId, _workspace.Id, 2027), CancellationToken.None);

        // 1/1, 5 ngày Tết, Giỗ Tổ, 30/4, 1/5, 2/9
        result.Value.Should().HaveCount(10);
        result.Value.Select(h => h.Date).Should().BeInAscendingOrder()
            .And.Contain([new DateOnly(2027, 2, 6), new DateOnly(2027, 4, 16), new DateOnly(2027, 9, 2)]);
        result.Value.Single(h => h.Date == new DateOnly(2027, 1, 1)).Name.Should().Be("Đã có");
    }
}
