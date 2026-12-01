using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Commands.KeepChangeRequest;
using PanelForge.Application.Features.Assignments.Commands.ObjectChangeRequest;
using PanelForge.Application.Features.Assignments.Commands.RejectChangeRequest;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;
using Series = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Assignments;

/// <summary>
/// TASK-11.9 (C2b, BR-39, BR-40): Phản đối / giữ yêu cầu sửa trên ô lưới V3 và V2.
/// </summary>
public class ChangeRequestDisputeTests
{
    private sealed class Fixture
    {
        public readonly Guid WorkspaceId = Guid.NewGuid();
        public readonly Guid ProducerId = Guid.NewGuid();
        public readonly Guid EditorId = Guid.NewGuid();
        public readonly Guid ArtistId = Guid.NewGuid();
        public readonly Guid OtherUserId = Guid.NewGuid();
        public readonly Series Series;
        public readonly Chapter Chapter;
        public readonly List<ChangeRequest> ChangeRequests = [];
        public readonly List<Notification> Notifications = [];
        public readonly List<SeriesMember> SeriesMembers = [];
        public readonly List<WorkspaceMember> WorkspaceMembers = [];
        public readonly Mock<IPanelForgeDbContext> Db = new();

        public Fixture()
        {
            Series = Series.Create(WorkspaceId, "Test Series", ReadingDirection.RightToLeft);
            Chapter = Chapter.Create(Series.Id, 1);

            WorkspaceMembers.Add(WorkspaceMember.Create(WorkspaceId, ProducerId, WorkspaceRole.Producer));
            WorkspaceMembers.Add(WorkspaceMember.Create(WorkspaceId, EditorId, WorkspaceRole.Member));
            WorkspaceMembers.Add(WorkspaceMember.Create(WorkspaceId, ArtistId, WorkspaceRole.Member));
            WorkspaceMembers.Add(WorkspaceMember.Create(WorkspaceId, OtherUserId, WorkspaceRole.Member));

            SeriesMembers.Add(SeriesMember.Create(Series.Id, ProducerId, WorkspaceRole.Producer));
            SeriesMembers.Add(SeriesMember.Create(Series.Id, EditorId, WorkspaceRole.Editor));
            SeriesMembers.Add(SeriesMember.Create(Series.Id, ArtistId, WorkspaceRole.Artist));

            Db.Setup(d => d.Series).Returns(DbSetMockHelper.CreateDbSetMock(new List<Series> { Series }));
            Db.Setup(d => d.Chapters).Returns(DbSetMockHelper.CreateDbSetMock(new List<Chapter> { Chapter }));
            Db.Setup(d => d.WorkspaceMembers).Returns(DbSetMockHelper.CreateDbSetMock(WorkspaceMembers));
            Db.Setup(d => d.SeriesMembers).Returns(DbSetMockHelper.CreateDbSetMock(SeriesMembers));
            Db.Setup(d => d.ChangeRequests).Returns(DbSetMockHelper.CreateDbSetMock(ChangeRequests));
            Db.Setup(d => d.Notifications).Returns(DbSetMockHelper.CreateDbSetMock(Notifications));
        }

        public ChangeRequest CreateV3ChangeRequest(Guid? responsibleUserId = null, Guid? createdByUserId = null)
        {
            var cr = ChangeRequest.CreateForStageTask(
                Guid.NewGuid(), Chapter.Id, responsibleUserId ?? ArtistId, createdByUserId ?? EditorId, "Sửa màu panel 1");
            ChangeRequests.Add(cr);
            return cr;
        }

        public ChangeRequest CreateV2ChangeRequest(Guid? responsibleUserId = null, Guid? createdByUserId = null)
        {
            var cr = ChangeRequest.Create(
                Guid.NewGuid(), Chapter.Id, null, responsibleUserId ?? ArtistId, createdByUserId ?? EditorId, "Sửa nét vẽ trang 1");
            ChangeRequests.Add(cr);
            return cr;
        }
    }

    [Fact]
    public async Task ObjectChangeRequest_V3_ResponsibleUser_Succeeds_AndIncrementsDisputeRound()
    {
        var f = new Fixture();
        var cr = f.CreateV3ChangeRequest();

        var handler = new ObjectChangeRequestCommandHandler(f.Db.Object);
        var result = await handler.Handle(
            new ObjectChangeRequestCommand(f.Chapter.Id, cr.Id, f.ArtistId, "Màu này đúng concept Ch.12"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.Status.Should().Be(ChangeRequestStatus.Open);
        result.Value.ObjectionReason.Should().Be("Màu này đúng concept Ch.12");
        result.Value.ObjectedAt.Should().NotBeNull();
        result.Value.DisputeRound.Should().Be(1);
        result.Value.StageTaskId.Should().Be(cr.StageTaskId);

        cr.DisputeRound.Should().Be(1);
        cr.ObjectionReason.Should().Be("Màu này đúng concept Ch.12");
        cr.ObjectedAt.Should().NotBeNull();

        var notification = f.Notifications.Should().ContainSingle().Subject;
        notification.UserId.Should().Be(f.EditorId);
        notification.Type.Should().Be(NotificationType.ChangeRequestObjected);
    }

    [Fact]
    public async Task ObjectChangeRequest_ByAnotherUser_IsForbidden()
    {
        var f = new Fixture();
        var cr = f.CreateV3ChangeRequest();

        var handler = new ObjectChangeRequestCommandHandler(f.Db.Object);
        var result = await handler.Handle(
            new ObjectChangeRequestCommand(f.Chapter.Id, cr.Id, f.OtherUserId, "Tôi không liên quan"), CancellationToken.None);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        cr.ObjectedAt.Should().BeNull();
        cr.DisputeRound.Should().Be(0);
    }

    [Fact]
    public async Task ObjectChangeRequest_EmptyReason_IsValidationFailure()
    {
        var f = new Fixture();
        var cr = f.CreateV3ChangeRequest();

        var handler = new ObjectChangeRequestCommandHandler(f.Db.Object);
        var result = await handler.Handle(
            new ObjectChangeRequestCommand(f.Chapter.Id, cr.Id, f.ArtistId, "   "), CancellationToken.None);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        cr.ObjectedAt.Should().BeNull();
    }

    [Fact]
    public async Task ObjectChangeRequest_WhenNotOpen_IsConflict()
    {
        var f = new Fixture();
        var cr = f.CreateV3ChangeRequest();
        cr.Resolve("Đã sửa");

        var handler = new ObjectChangeRequestCommandHandler(f.Db.Object);
        var result = await handler.Handle(
            new ObjectChangeRequestCommand(f.Chapter.Id, cr.Id, f.ArtistId, "Phản đối khi đã Resolved"), CancellationToken.None);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task KeepChangeRequest_Success_ClearsObjectionState_KeepsHistory_AndNotifiesResponsible()
    {
        var f = new Fixture();
        var cr = f.CreateV3ChangeRequest();

        // 1. Phản đối lần đầu
        await new ObjectChangeRequestCommandHandler(f.Db.Object).Handle(
            new ObjectChangeRequestCommand(f.Chapter.Id, cr.Id, f.ArtistId, "Màu đúng concept"), CancellationToken.None);
        cr.DisputeRound.Should().Be(1);
        cr.ObjectedAt.Should().NotBeNull();
        f.Notifications.Clear();

        // 2. Editor (người tạo) giữ yêu cầu
        var keepHandler = new KeepChangeRequestCommandHandler(f.Db.Object);
        var keepResult = await keepHandler.Handle(
            new KeepChangeRequestCommand(f.Chapter.Id, cr.Id, f.EditorId, "Chương 12 đổi lại theo chỉ đạo Art Director"), CancellationToken.None);

        keepResult.IsSuccess.Should().BeTrue();
        keepResult.Value.Should().NotBeNull();
        keepResult.Value!.Status.Should().Be(ChangeRequestStatus.Open);
        keepResult.Value.ObjectedAt.Should().BeNull();
        keepResult.Value.ObjectionReason.Should().BeNull();
        keepResult.Value.KeptAt.Should().NotBeNull();
        keepResult.Value.KeepReason.Should().Be("Chương 12 đổi lại theo chỉ đạo Art Director");
        keepResult.Value.DisputeRound.Should().Be(1);

        cr.ObjectedAt.Should().BeNull();
        cr.ObjectionReason.Should().BeNull();
        cr.KeptAt.Should().NotBeNull();
        cr.KeepReason.Should().Be("Chương 12 đổi lại theo chỉ đạo Art Director");
        cr.DisputeRound.Should().Be(1);

        // Báo cho Artist
        var n = f.Notifications.Should().ContainSingle().Subject;
        n.UserId.Should().Be(f.ArtistId);

        // 3. Artist phản đối tiếp vòng 2
        var objResult2 = await new ObjectChangeRequestCommandHandler(f.Db.Object).Handle(
            new ObjectChangeRequestCommand(f.Chapter.Id, cr.Id, f.ArtistId, "Vẫn thấy không khớp mood"), CancellationToken.None);
        objResult2.IsSuccess.Should().BeTrue();
        cr.DisputeRound.Should().Be(2);
        cr.ObjectedAt.Should().NotBeNull();

        // 4. Producer giữ yêu cầu vòng 2
        var keepResult2 = await keepHandler.Handle(
            new KeepChangeRequestCommand(f.Chapter.Id, cr.Id, f.ProducerId, "Producer chốt: làm theo Editor"), CancellationToken.None);
        keepResult2.IsSuccess.Should().BeTrue();
        keepResult2.Value!.DisputeRound.Should().Be(2);
        keepResult2.Value.KeepReason.Should().Be("Producer chốt: làm theo Editor");
    }

    [Fact]
    public async Task KeepChangeRequest_WhenNotObjected_IsConflict()
    {
        var f = new Fixture();
        var cr = f.CreateV3ChangeRequest(); // Open nhưng chưa phản đối

        var handler = new KeepChangeRequestCommandHandler(f.Db.Object);
        var result = await handler.Handle(
            new KeepChangeRequestCommand(f.Chapter.Id, cr.Id, f.EditorId, "Giữ yêu cầu"), CancellationToken.None);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task KeepChangeRequest_ByUnauthorizedUser_IsForbidden()
    {
        var f = new Fixture();
        var cr = f.CreateV3ChangeRequest();
        cr.Object(f.ArtistId, "Phản đối");

        var handler = new KeepChangeRequestCommandHandler(f.Db.Object);
        var result = await handler.Handle(
            new KeepChangeRequestCommand(f.Chapter.Id, cr.Id, f.OtherUserId, "Tôi giữ"), CancellationToken.None);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task KeepChangeRequest_EmptyReason_IsValidationFailure()
    {
        var f = new Fixture();
        var cr = f.CreateV3ChangeRequest();
        cr.Object(f.ArtistId, "Phản đối");

        var handler = new KeepChangeRequestCommandHandler(f.Db.Object);
        var result = await handler.Handle(
            new KeepChangeRequestCommand(f.Chapter.Id, cr.Id, f.EditorId, "  "), CancellationToken.None);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task RejectChangeRequest_OnObjectedCr_ClosesWithRejected()
    {
        var f = new Fixture();
        var cr = f.CreateV3ChangeRequest();
        cr.Object(f.ArtistId, "Khung này đã được duyệt từ bản phác");

        var handler = new RejectChangeRequestCommandHandler(f.Db.Object);
        var result = await handler.Handle(
            new RejectChangeRequestCommand(f.Chapter.Id, cr.Id, f.EditorId, "Đồng ý với Artist, đóng yêu cầu"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Status.Should().Be(ChangeRequestStatus.Rejected);
        cr.Status.Should().Be(ChangeRequestStatus.Rejected);
        cr.ClosedByUserId.Should().Be(f.EditorId);
        cr.ReviewerComment.Should().Be("Đồng ý với Artist, đóng yêu cầu");
        cr.IsClosed.Should().BeTrue();
    }

    [Fact]
    public async Task DisputeFlow_V2ChangeRequest_MaintainsIdenticalBehavior()
    {
        var f = new Fixture();
        var cr = f.CreateV2ChangeRequest(); // CR gắn AssignmentId

        cr.AssignmentId.Should().NotBeNull();
        cr.StageTaskId.Should().BeNull();

        // 1. Phản đối
        var objResult = await new ObjectChangeRequestCommandHandler(f.Db.Object).Handle(
            new ObjectChangeRequestCommand(f.Chapter.Id, cr.Id, f.ArtistId, "Nét này chuẩn"), CancellationToken.None);
        objResult.IsSuccess.Should().BeTrue();
        cr.DisputeRound.Should().Be(1);

        // 2. Giữ yêu cầu
        var keepResult = await new KeepChangeRequestCommandHandler(f.Db.Object).Handle(
            new KeepChangeRequestCommand(f.Chapter.Id, cr.Id, f.EditorId, "Cần sửa lại"), CancellationToken.None);
        keepResult.IsSuccess.Should().BeTrue();
        cr.Status.Should().Be(ChangeRequestStatus.Open);
        cr.ObjectedAt.Should().BeNull();
        cr.KeepReason.Should().Be("Cần sửa lại");

        // 3. Phản đối lại rồi đóng Rejected
        await new ObjectChangeRequestCommandHandler(f.Db.Object).Handle(
            new ObjectChangeRequestCommand(f.Chapter.Id, cr.Id, f.ArtistId, "Xem lại nhé"), CancellationToken.None);
        var rejResult = await new RejectChangeRequestCommandHandler(f.Db.Object).Handle(
            new RejectChangeRequestCommand(f.Chapter.Id, cr.Id, f.ProducerId, "Producer đồng ý bỏ qua"), CancellationToken.None);
        rejResult.IsSuccess.Should().BeTrue();
        cr.Status.Should().Be(ChangeRequestStatus.Rejected);
    }
}
