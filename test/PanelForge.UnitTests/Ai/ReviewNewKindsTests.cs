using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiAgents.Queries.GetRun;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence.Seeders;
using Xunit;

namespace PanelForge.UnitTests.Ai;

/// <summary>
/// Đề xuất loại mới ngoài Script: layout từ workflow Storyboard và run chỉ báo cáo.
/// Workflow Artist (prompt ảnh) đã bỏ theo Q45; chặn 403 được kiểm ở WorkflowRoutingTests.
/// </summary>
public class ReviewNewKindsTests
{
    // ── Layout từ workflow Storyboard (không có Script cha) ──────────────────
    [Fact]
    public async Task StoryboardLayout_Accept_WhenTheScriptChangedAfterTheRun_Conflicts()
    {
        var h = await AiHarness.CreateAsync();
        var scriptRun = await h.RunMockAsync(AiWorkflowType.Script);
        var script = await h.SuggestionAsync(scriptRun, AiSuggestionKind.Script);
        (await h.ReviewAsync(script.Id, AiSuggestionStatus.Accepted, AiHarness.Writer, 0)).IsSuccess.Should().BeTrue();
        var runId = await h.RunMockAsync(AiWorkflowType.Storyboard);
        var layout = await h.SuggestionAsync(runId, AiSuggestionKind.Layout);
        var current = await h.Db.ContentRevisions.SingleAsync();
        h.Db.ContentRevisions.Add(ContentRevision.Create(current.ChapterId, current.SceneId, ContentRevisionKind.Script, 2, "Sửa tay",
            current.PayloadJson, "hash-manual", current.Id, null));
        await h.Db.SaveChangesAsync();

        var result = await h.ReviewAsync(layout.Id, AiSuggestionStatus.Accepted, AiHarness.Writer, 1);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("revision mới hơn");
        h.Db.Pages.Count().Should().Be(0);
    }

    [Fact]
    public async Task ReportOnlyRuns_ProduceNoSuggestion_SoThereIsNothingToAcceptOrReject()
    {
        var h = await AiHarness.CreateAsync();
        await h.AcceptScriptAndLayoutAsync();
        var editor = await h.RunMockAsync(AiWorkflowType.Editor);

        foreach (var runId in new[] { editor })
        {
            var dto = (await new GetRunQueryHandler(h.Db, h.Auth).Handle(new GetRunQuery(AiDemoSeeder.SeriesId, runId, AiHarness.Producer), default)).Value!;
            dto.Status.Should().Be(AiRunStatus.Completed);
            dto.Suggestions.Should().BeEmpty();
        }
        h.Db.AiSuggestions.Count(x => x.Status == AiSuggestionStatus.Pending).Should().Be(0);
    }
}
