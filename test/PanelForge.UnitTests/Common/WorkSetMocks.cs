using Moq;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;

namespace PanelForge.UnitTests.Common;

/// <summary>
/// Plan 41: luật xung đột đọc việc đang giữ ở mọi bảng giao việc (MemberWorkItems.HeldAsync).
/// Fixture dùng mock chỉ khai báo bảng mình cần; hàm này lấp các bảng còn thiếu bằng danh sách rỗng.
/// </summary>
public static class WorkSetMocks
{
    public static void EnsureWorkSets(this Mock<IPanelForgeDbContext> db)
    {
        var o = db.Object;
        if (o.SeriesWorkSlots is null) db.Setup(d => d.SeriesWorkSlots).Returns(DbSetMockHelper.CreateDbSetMock(new List<SeriesWorkSlot>()));
        if (o.StageTasks is null) db.Setup(d => d.StageTasks).Returns(DbSetMockHelper.CreateDbSetMock(new List<StageTask>()));
        if (o.StageTaskLots is null) db.Setup(d => d.StageTaskLots).Returns(DbSetMockHelper.CreateDbSetMock(new List<StageTaskLot>()));
        if (o.ChangeRequests is null) db.Setup(d => d.ChangeRequests).Returns(DbSetMockHelper.CreateDbSetMock(new List<ChangeRequest>()));
        if (o.ChapterEditions is null) db.Setup(d => d.ChapterEditions).Returns(DbSetMockHelper.CreateDbSetMock(new List<ChapterEdition>()));
        if (o.PageTranslationReviews is null) db.Setup(d => d.PageTranslationReviews).Returns(DbSetMockHelper.CreateDbSetMock(new List<PageTranslationReview>()));
        if (o.SeriesBibles is null) db.Setup(d => d.SeriesBibles).Returns(DbSetMockHelper.CreateDbSetMock(new List<SeriesBible>()));
        if (o.BibleEntries is null) db.Setup(d => d.BibleEntries).Returns(DbSetMockHelper.CreateDbSetMock(new List<BibleEntry>()));
        if (o.BibleEntryRevisions is null) db.Setup(d => d.BibleEntryRevisions).Returns(DbSetMockHelper.CreateDbSetMock(new List<BibleEntryRevision>()));
        if (o.Pages is null) db.Setup(d => d.Pages).Returns(DbSetMockHelper.CreateDbSetMock(new List<Page>()));
        if (o.PipelineStages is null) db.Setup(d => d.PipelineStages).Returns(DbSetMockHelper.CreateDbSetMock(new List<PipelineStage>()));
        if (o.Chapters is null) db.Setup(d => d.Chapters).Returns(DbSetMockHelper.CreateDbSetMock(new List<Chapter>()));
        // SWS-D18: lịch Studio đọc múi giờ và ngày nghỉ; thiếu Studio thì dùng mặc định.
        if (o.StudioWorkspaces is null) db.Setup(d => d.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(new List<StudioWorkspace>()));
        if (o.StudioHolidays is null) db.Setup(d => d.StudioHolidays).Returns(DbSetMockHelper.CreateDbSetMock(new List<StudioHoliday>()));
        if (o.AuditLogs is null) db.Setup(d => d.AuditLogs).Returns(DbSetMockHelper.CreateDbSetMock(new List<PanelForge.Domain.Entities.Audit.AuditLog>()));
    }
}
