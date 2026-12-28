using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.SignalR;
using PanelForge.API.Common.Attributes;
using Xunit;

namespace PanelForge.UnitTests.API;

/// <summary>
/// Luồng kiểm tra bảo mật API (chạy trong CI cùng bộ xUnit). Bổ sung cho <see cref="ControllerAuthorizationCoverageTests"/>:
/// - Endpoint công khai phải nằm trong danh sách đã duyệt: thêm [AllowAnonymous] mới làm test đỏ cho tới khi người review thêm vào đây.
/// - Endpoint nhận ID tài nguyên (workspace, series, chương, trang...) mà chỉ có [Authorize] (không có bộ lọc vai trò Workspace)
///   phải nằm trong danh sách đã duyệt, vì handler phải tự kiểm phạm vi; endpoint mới loại này phải được review chống IDOR.
/// - Controller quản trị chỉ cho vai trò Admin; mọi SignalR hub phải [Authorize].
/// - Bổ sung sau TASK-63: endpoint theo ID bất kỳ ({id}, {runId}...) hoặc chỉ khoá vai hệ thống; endpoint có từ 2 ID trên route
///   (bộ lọc vai trò Workspace chỉ kiểm 1 ID); {id} dưới [RequireWorkspaceRole] phải là workspaceId; câu lệnh đọc WorkspaceMembers
///   không lọc Status (gồm người chỉ mới được mời) phải nằm trong danh sách đã duyệt.
/// Danh sách là "chốt chặn một chiều": thêm mới phải review; gỡ bớt thì xoá dòng tương ứng.
/// </summary>
public class ApiSecurityRatchetTests
{
    private static readonly Assembly Api = typeof(RequireWorkspaceRoleAttribute).Assembly;

    // Endpoint công khai đã duyệt. Mỗi dòng: "Controller.Action".
    private static readonly HashSet<string> ReviewedAnonymousEndpoints =
    [
        // Đăng nhập/đăng ký: người dùng chưa có token
        "AuthController.CheckEmail", "AuthController.ExternalLogin", "AuthController.ForgetDevice", "AuthController.ForgotPassword",
        "AuthController.Login", "AuthController.Refresh", "AuthController.Register", "AuthController.ResendVerification",
        "AuthController.ResetPassword", "AuthController.VerifyEmail", "AuthController.VerifyTwoFactor",
        // Catalog công khai: chỉ chương đã phát hành; trang khoá trả 403 (ChapterReadAccess)
        "CatalogController.GetChapterCover", "CatalogController.GetPageImage", "CatalogController.GetSeries",
        "CatalogController.GetSeriesCover", "CatalogController.GetSeriesDetail", "CatalogController.GetStudioPlans",
        "CatalogController.ReadChapter", "CatalogController.ReadHeartbeat", "CatalogController.RecordChapterView",
        // TASK-35: bảng xếp hạng công khai, chỉ đọc dữ liệu đã phát hành.
        "CatalogController.GetRankings", "CatalogController.GetRankingTop", "CatalogController.GetRankingOverview",
        "CatalogController.GetTrending", "CatalogController.GetRankingCapabilities", "CatalogController.GetRecentlyReleased",
        "CatalogController.GetGenres",
        "ChapterRatingsController.Get", "UsersController.GetAvatar", "AppConfigController.GetMobileConfig",
        "LanguagesController.Get", // danh mục ngôn ngữ nội dung (Q49), không có dữ liệu riêng
        // Bảo vệ bằng token ký trong URL thay cho JWT
        "AssetsController.Download", "PreviewLinksController.Image", "PreviewLinksController.Open", "PreviewLinksController.SubmitFeedback",
        // Dịch vụ-với-dịch vụ: X-Service-Key + loopback ([ServiceKeyAuth]) và khoá webhook SePay
        "InternalAiController.GetContext", "InternalAiController.RecordStep", "SePayWebhookController.Receive",
    ];

    // Endpoint theo ID tài nguyên chỉ có [Authorize]; handler tự kiểm thành viên/chủ sở hữu. Mỗi dòng: "Controller.Action".
    private static readonly HashSet<string> ReviewedResourceEndpointsWithoutWorkspaceRole =
    [
        // Rà 2026-12-09: StudioLedgerAccess kiểm quyền theo Studio trong handler (chỉ xem)
        "WorkspacePaymentsController.GetWorkspacePayments", // handler: Producer/Owner hoặc Publisher của Studio
        // Rà 2026-12-07: handler kiểm AiSeriesAccess.CanView/LoadForEditor hoặc IsOwnerOrProducer, và BR-06 (không tự duyệt)
        "AiImageDraftsController.AiSubmission", "AiImageDraftsController.ApproveAllAiPages", "AiImageDraftsController.ChapterAiReview",
        "AiImageDraftsController.ReopenAiChapter", "AiImageDraftsController.ReviewAiPage", "AiImageDraftsController.SeriesAiProgress",
        "AiImageDraftsController.SubmitAiChapter",
        // Đọc: IsSeriesMember; sửa: IsOwnerOrProducer
        // Plan 41: assignable-members và PUT work-slots chỉ Owner/Producer; GET work-slots: IsSeriesMember
        "SeriesWorkController.GetAssignableMembers", "SeriesWorkController.GetWorkSlots", "SeriesWorkController.SetWorkSlot",
        "SeriesWorkController.GetMemberOpenWork", // handler: IsOwnerOrProducerAsync theo studio của series
        // Hành động của người đọc trên truyện đã phát hành (handler trả 404 nếu chưa phát hành)
        "ChapterRatingsController.Rate", "SeriesRatingsController.Rate", "ReaderLibraryController.Add", "ReaderLibraryController.Remove",
        // Rà 2026-12-19, hợp tác Writer–Studio
        "SeriesCollaborationsController.Inbox",               // IsProducerOfAsync(workspaceId)
        "SeriesCollaborationsController.Propose",             // chỉ chủ không gian viết riêng của series
        "SeriesCollaborationsController.Sample",              // người gửi, hoặc Producer của Studio nhận khi còn Pending; chương phải là mẫu
        "SeriesCollaborationsController.SendChapterToStudio", // OwnedActiveStudioSeriesAsync: chủ nguyên tác; chương lọc SeriesId
    ];

    // Tham số route trỏ tới tài nguyên thuộc một studio (dễ bị IDOR nếu chỉ kiểm đăng nhập).
    private static readonly string[] ScopedRouteParams =
    [
        "workspaceId", "seriesId", "chapterId", "pageId", "panelId", "editionId", "assignmentId", "taskId",
        "lineId", "commentId", "elementId", "assetId", "exportId", "entityId", "bibleId", "memberId",
    ];

    // Endpoint theo ID không nằm trong ScopedRouteParams ({id}, {runId}, {userId}...), chỉ có [Authorize]. Mỗi dòng: "Controller.Action".
    // Rà 2026-12-08 (TASK-63).
    private static readonly HashSet<string> ReviewedGenericIdEndpointsWithoutWorkspaceRole =
    [
        "AuthController.RevokeSession",            // lọc t.UserId == người gọi && t.SessionId
        "NotificationsController.MarkRead",        // lọc n.UserId == người gọi; của người khác coi như không tồn tại
        "NotificationsController.MarkUnread",      // lọc n.UserId == người gọi; của người khác coi như không tồn tại
        "NotificationsController.Restore",         // TrashNotificationCommand lọc x.UserId == người gọi
        "NotificationsController.Trash",           // TrashNotificationCommand lọc x.UserId == người gọi
        "UsersController.GetById",                 // controller: chỉ chính mình hoặc Admin, còn lại 403
        "UsersController.GetByFirebaseUid",        // controller: firebaseUid phải trùng claim người gọi hoặc Admin
        "UsersController.UpdateProfile",           // handler: isOwner (firebaseUid/userId) hoặc Admin, còn lại 403
        "UsersController.UpdateProfileByFirebaseUid", // như UpdateProfile
        "UsersController.SoftDelete",              // handler: chính mình hoặc Admin
        "UsersController.SoftDeleteByFirebaseUid", // như SoftDelete
        "WalletController.PurchaseStudioPlan",     // {id} là gói bán công khai (IsActive); trừ ví của chính người gọi
        "WorkspacesController.AcceptInvitation",   // lọc m.UserId == người gọi: chỉ nhận lời mời của chính mình
        "WorkspacesController.RejectInvitation",   // lọc m.UserId == người gọi
        "WorkspacesController.AllocateResources",  // handler: workspace.OwnerId == người gọi
        "WorkspacesController.DeleteWorkspace",    // handler: IsOwnerAsync
        "WorkspacesController.GetMembers",         // handler: IsMemberAsync (Owner hoặc thành viên Active); ẩn liên hệ người chưa tham gia
        "WorkspacesController.GetWorkspaceById",   // handler: IsMemberAsync (Owner hoặc thành viên Active)
        "WorkspacesController.RemoveMember",       // handler: tự rời hoặc IsOwnerOrProducerAsync(id); lọc m.WorkspaceId == id
        "SeriesCollaborationsController.Accept",         // Producer của Studio nhận đề nghị, còn lại 404
        "SeriesCollaborationsController.Decline",        // như Accept
        "SeriesCollaborationsController.StudioChapters", // OwnedActiveStudioSeriesAsync: chủ nguyên tác
        "SeriesCollaborationsController.Withdraw",       // chỉ người gửi đề nghị
    ];

    // Endpoint có từ 2 ID trên route: [RequireWorkspaceRole] chỉ kiểm 1 ID, ID còn lại handler phải tự kiểm thuộc cùng phạm vi.
    // Endpoint theo ID chỉ khoá bằng vai hệ thống khác Admin (Publisher...). Mỗi dòng: "Controller.Action".
    private static readonly HashSet<string> ReviewedSystemRoleIdEndpoints =
    [
    ];

    // Rà 2026-12-08 (TASK-63): lý do = cách handler ràng ID còn lại; "CÒN MỞ" = lỗ hổng chờ sửa, sửa xong giữ dòng và đổi lý do.
    private static readonly HashSet<string> ReviewedMultiIdEndpoints =
    [
        "AiAgentsController.Accept",                          // lọc s.Id == suggestionId && s.SeriesId == seriesId
        "AiAgentsController.CompareRevisions",                // chương phải thuộc seriesId; revision lọc ChapterId
        "AiAgentsController.GetProvenanceReport",             // lọc c.Id == chapterId && c.SeriesId == seriesId
        "AiAgentsController.GetRun",                          // lọc r.Id == runId && r.SeriesId == seriesId
        "AiAgentsController.GetChapterRevisions",             // chương lọc SeriesId == seriesId; revision lọc ChapterId
        "AiAgentsController.Reject",                          // ReviewSuggestionCommand lọc suggestion.SeriesId == seriesId
        "AiAgentsController.RequestChanges",                  // ReviewSuggestionCommand lọc suggestion.SeriesId == seriesId
        "AiAgentsController.DraftSummary",                   // chapter lookup checks seriesId before loading the frozen version
        "StoryController.SaveSummary",                       // chapter lookup checks seriesId before updating its summary
        "SeriesCollaborationsController.Sample",              // chương phải nằm trong Samples của đề nghị
        "SeriesCollaborationsController.SendChapterToStudio", // lọc c.Id == chapterId && c.SeriesId == sourceSeriesId
        "StoryController.DeleteFact",                         // lọc f.SeriesId == seriesId && f.Id == factId
        "StoryController.EndFact",                            // như DeleteFact
        "StoryController.UpdateFact",                         // như DeleteFact; mục Bible trong body cũng lọc theo series
        "StoryController.Reply",                              // lọc x.Id == commentId && x.SeriesId == seriesId
        "StoryController.Resolve",                            // như Reply
        "StoryController.Revert",                             // lọc r.Id == revisionId && r.SeriesId == seriesId
        "AiAgentsController.RunBibleStubDraft",               // entry join bible, lọc b.SeriesId == seriesId
        "AiImageDraftsController.CheckConsistency",           // lọc d.Id == draftId && d.SeriesId == seriesId
        "AiImageDraftsController.Create",                     // panel -> page -> chương có SeriesId == seriesId, không thì 404
        "AiImageDraftsController.CreateForBibleEntry",        // entry lọc theo bible của seriesId
        "AiImageDraftsController.CreatePage",                 // TargetAsync: page.ChapterId và pipeline của series, AssignmentAsync kiểm Artist
        "AiImageDraftsController.CreatePatch",                // EvaluatePatchAsync: kiểm page.ChapterId, panel.PageId, cr.ChapterId, StageTask thuộc page và series, AssignmentAsync kiểm Artist
        "AiImageDraftsController.Estimate",                   // cùng TargetAsync và AssignmentAsync với CreatePage
        "AiImageDraftsController.ListPage",                   // TargetAsync rồi lọc theo series, chapter, page, stage
        "AiImageDraftsController.Discard",                    // lọc d.Id == draftId && d.SeriesId == seriesId
        "AiImageDraftsController.Download",                   // lọc d.Id == draftId && d.SeriesId == seriesId
        "AiImageDraftsController.DownloadPage",               // mỗi draft lọc SeriesId == seriesId và PageId == pageId
        "AiImageDraftsController.Get",                        // lọc d.Id == draftId && d.SeriesId == seriesId
        "AiImageDraftsController.Image",                      // lọc d.Id == draftId && d.SeriesId == seriesId
        "AiImageDraftsController.List",                       // lọc d.SeriesId == seriesId && d.PanelId == panelId
        "AiImageDraftsController.ListForBibleEntry",          // lọc d.SeriesId == seriesId && d.BibleEntryId == entryId
        "AiImageDraftsController.Preview",                    // như Create: panel -> chương có SeriesId == seriesId
        "AiImageDraftsController.Regenerate",                 // draft lọc SeriesId == seriesId; panel/entry lấy từ draft
        "AiImageDraftsController.ReviewAiPage",               // kiểm Producer theo studio của chương; page lọc theo chương
        "AiImageDraftsController.Use",                        // lọc d.Id == draftId && d.SeriesId == seriesId
        "AiImageDraftsController.UseInBible",                 // draft lọc SeriesId; entry lọc theo bible của draft.SeriesId
        "AiImageDraftsController.VersionGraph",               // panel -> page -> chương lọc SeriesId == seriesId
        "AssetsController.GetPageArtwork",                    // lọc p.Id == pageId && p.ChapterId == chapterId
        "AssetsController.IssueAccessLink",                   // lọc r.Id == assetRefId && r.ChapterId == chapterId
        "AssetsController.RestoreVersion",                    // lọc r.Id == assetRefId && r.ChapterId == chapterId
        "AssetsController.Upload",                            // page lọc ChapterId == chapterId, panel lọc PageId == pageId
        "AssignmentsController.KeepChangeRequest",            // ChangeRequestRules.LoadAsync lọc cr.ChapterId == chapterId
        "AssignmentsController.ObjectChangeRequest",          // ChangeRequestRules.LoadAsync lọc cr.ChapterId == chapterId
        "AssignmentsController.RejectChangeRequest",          // ChangeRequestRules.LoadAsync lọc cr.ChapterId == chapterId
        "AssignmentsController.ReopenChangeRequest",          // ChangeRequestRules.LoadAsync lọc cr.ChapterId == chapterId
        "AssignmentsController.ResolveChangeRequest",         // ChangeRequestRules.LoadAsync lọc cr.ChapterId == chapterId
        "AssignmentsController.VerifyChangeRequest",          // ChangeRequestRules.LoadAsync lọc cr.ChapterId == chapterId
        "BibleController.AddBibleEntryRevision",              // entry thuộc bible của seriesId; revision lấy từ entry.Revisions
        "BibleController.AssignEntryDesign",                  // entry lọc SeriesBibleId == bible của seriesId
        "BibleController.AssignRevisionDesign",               // entry thuộc bible của seriesId; revision lấy từ entry.Revisions
        "BibleController.ConfirmBibleEntryRevision",          // entry lọc SeriesBibleId; revision từ entry.Revisions
        "BibleController.CreateBibleVariant",                 // entry thuộc bible của seriesId; chương lọc SeriesId == seriesId
        "BibleController.CreateConceptComment",               // entry thuộc bible của seriesId; revision từ entry.Revisions
        "BibleController.DefineBibleEntry",                   // lọc e.Id == entryId && e.SeriesBibleId == bible của seriesId
        "BibleController.DeleteGlossaryTerm",                 // GlossaryGuard lọc entry theo bible của seriesId
        "BibleController.DeleteRevision",                     // entry lọc SeriesBible.SeriesId == seriesId; revision từ entry.Revisions
        "BibleController.EndorseBibleRevision",               // entry lọc SeriesBibleId && Revisions.Any(revisionId)
        "BibleController.GetBibleEntryHistory",               // entry thuộc bible của seriesId; revision lọc theo entryId
        "BibleController.GetBibleEntryUsages",                // entry lọc SeriesBibleId; chương lọc SeriesId == seriesId
        "BibleController.GetConceptComments",                 // entry thuộc bible của seriesId và entry.Revisions chứa revisionId (TASK-63)
        "BibleController.PreviewChapterCastRevision",         // cần ChapterBibleBinding(chapterId, entryId); revision từ entry
        "BibleController.ReplyConceptComment",                // entry.Revisions chứa revisionId; comment lọc Id + RevisionId (TASK-63)
        "BibleController.RequestReworkBibleEntryRevision",    // entry lọc SeriesBibleId; revision từ entry.Revisions
        "BibleController.ResolveConceptComment",              // entry.Revisions chứa revisionId; comment lọc Id + RevisionId (TASK-63)
        "BibleController.StartBibleDesign",                    // entry thuộc Bible của seriesId; thời kỳ lấy từ entry; kiểm Artist và phân công
        "BibleController.SetBibleEntryCrowd",                 // lọc e.Id == entryId && e.SeriesBibleId == bible của seriesId
        "BibleController.SetChapterCastRevision",             // cần ChapterBibleBinding(chapterId, entryId); revision từ entry
        "BibleController.SetDefaultStage",                    // entry lọc SeriesBible.SeriesId == seriesId
        "BibleController.SubmitConceptArt",                   // entry lọc SeriesBibleId; revisionId lấy từ entry.Revisions
        "BibleController.UpsertGlossaryTerm",                 // GlossaryGuard lọc entry theo bible của seriesId
        "ChapterEditionsController.GetEditionPageArt",        // kiểm p.Id == pageId && p.ChapterId == chapterId
        "ChapterEditionsController.RecallPageTranslation",    // edition theo chapterId; review lọc EditionId && PageId
        "ChapterEditionsController.RemoveTranslationElement", // filter theo pageId; element tra trong lớp dịch của page đó
        "ChapterEditionsController.ReviewPageTranslation",    // review lọc EditionId của chương; page lọc ChapterId == chapterId
        "ChapterEditionsController.SubmitPageTranslation",    // lọc p.Id == pageId && p.ChapterId == chapterId
        "ChapterEditionsController.SuggestSfx",               // page.ChapterId khác chapterId thì 404; element tra trong page
        "ChapterEditionsController.SuggestTranslation",       // kiểm page.ChapterId == chapterId; element thuộc page
        "ChapterEditionsController.UpdateTranslationElement", // filter theo pageId; element sửa trong lớp dịch của page đó
        "ChapterScriptController.CloseScriptComment",         // lọc c.Id == commentId && c.ChapterId == chapterId
        "ChapterScriptController.GetScriptVersion",           // lọc x.Id == versionId && x.ChapterId == chapterId
        "ChapterScriptController.ReopenScriptComment",        // lọc c.Id == commentId && c.ChapterId == chapterId
        "ChapterScriptController.RestoreScriptVersion",       // lọc v.Id == versionId && v.ChapterId == chapterId
        "ChapterScriptController.WithdrawScriptComment",      // lọc c.Id == commentId && c.ChapterId == chapterId
        "ChaptersController.GetChapterSnapshot",              // lọc s.Id == snapshotId && s.ChapterId == chapterId
        "ChaptersController.TriageConsistencyFinding",        // lọc f.Id == findingId && f.ChapterId == chapterId
        "ElementsController.AcknowledgeOverflow",             // filter theo pageId; element tra trong page aggregate đó
        "ElementsController.MoveElement",                     // filter theo pageId; element tra trong page aggregate đó
        "ElementsController.RemoveElement",                   // filter theo pageId; element tra trong page aggregate đó
        "ElementsController.SetReadingOrder",                 // filter theo pageId; chỉ trên Elements của page đó
        "ElementsController.UpdateElementText",               // filter theo pageId; element tra trong page aggregate đó
        "ElementsController.UpdateStyle",                     // filter theo pageId; element tra trong page aggregate đó
        "ExportsController.Cancel",                           // lọc j.Id == jobId && j.ChapterId == chapterId
        "ExportsController.Download",                         // lọc j.ChapterId == chapterId và HasWorkspaceRole(job.WorkspaceId)
        "FrameTemplatesController.Delete",                    // lọc t.Id == templateId && t.WorkspaceId == workspaceId
        "PageCommentsController.ConvertToRework",             // comment và StageTask lọc ChapterId == chapterId
        "PageCommentsController.Reopen",                      // lọc c.Id == commentId && c.ChapterId == chapterId
        "PageCommentsController.Resolve",                     // lọc c.Id == commentId && c.ChapterId == chapterId
        "PagesController.MarkContentReady",                   // kiểm vai theo chương; page lọc ChapterId == chapterId
        "PagesController.UnmarkContentReady",                 // kiểm vai theo chương; page lọc ChapterId == chapterId
        "PreviewLinksController.CreateChangeRequest",         // feedback và StageTask lọc ChapterId == chapterId
        "PreviewLinksController.Revoke",                      // lọc l.Id == linkId && l.ChapterId == chapterId
        "PreviewLinksController.Triage",                      // lọc f.Id == feedbackId && f.ChapterId == chapterId
        "PublisherMonetizationController.GetPageImage",       // [RequireStudioPublisher] kiểm studio của chapterId (Q44); page lọc theo chapterId
        "SeriesWorkController.GetMemberOpenWork",             // kiểm Owner/Producer studio của series; việc lọc theo series đó
        "StoryController.AbandonThread",                      // lọc t.Id == threadId && t.SeriesId == seriesId
        "StoryController.AddBeat",                            // tuyến lọc SeriesId; chương lọc SeriesId; dòng phải cùng chương (L7)
        "StoryController.LinkEntry",                          // tuyến lọc SeriesId; mục lọc SeriesBible.SeriesId == seriesId
        "StoryController.MovePlannedPayoff",                  // lọc t.Id == threadId && t.SeriesId == seriesId
        "StoryController.ReopenThread",                       // lọc t.Id == threadId && t.SeriesId == seriesId
        "StoryController.RetractBeat",                        // tuyến lọc SeriesId; dấu mốc lấy từ thread.Beats
        "StoryController.UnlinkEntry",                        // tuyến lọc SeriesId; mục lọc SeriesBible.SeriesId == seriesId
        "StoryController.UpdateThread",                       // lọc t.Id == threadId && t.SeriesId == seriesId
        "StoryController.AssignChapterArcs",                  // chương lọc SeriesId == seriesId; arc lọc SeriesId == seriesId
        "StoryController.CloseArc",                           // lọc a.Id == arcId && a.SeriesId == seriesId
        "StoryController.ReopenArc",                          // lọc a.Id == arcId && a.SeriesId == seriesId
        "StoryController.UpdateArc",                          // lọc a.Id == arcId && a.SeriesId == seriesId
        "StoryController.UpdateChapterStoryTime",             // chương lọc SeriesId == seriesId
        "TaskGridController.AcknowledgeBalloonCheck",         // kiểm Page.ChapterId == chapterId
        "TaskGridController.Approve",                         // task lọc ChapterId == chapterId
        "TaskGridController.OpenReview",                      // lọc t.Id == taskId && t.ChapterId == chapterId
        "TaskGridController.PreviewLotDueChange",             // lọc lot.Id == lotId && lot.ChapterId == chapterId
        "TaskGridController.ReleaseReview",                   // lọc t.Id == taskId && t.ChapterId == chapterId
        "TaskGridController.Reopen",                          // task lọc ChapterId; panel phải thuộc page của task
        "TaskGridController.RequestChanges",                  // task lọc ChapterId; panel phải thuộc page của task
        "TaskGridController.ResolveImpact",                   // task lọc ChapterId == chapterId
        "TaskGridController.ReworkCandidates",                // task lọc ChapterId == chapterId
        "TaskGridController.RollbackToPencil",                // task lọc ChapterId == chapterId
        "TaskGridController.Start",                           // task lọc ChapterId == chapterId
        "TaskGridController.Submissions",                     // kiểm t.Id == taskId && t.ChapterId == chapterId
        "TaskGridController.UpdateLot",                       // lọc lot.Id == lotId && lot.ChapterId == chapterId
        "TaskGridController.Withdraw",                        // lọc t.Id == taskId && t.ChapterId == chapterId
        "WorkspacesController.DeleteHoliday",                 // Owner/Producer(id); lọc h.Id == holidayId && h.WorkspaceId == id
        "WorkspacesController.GetMemberOpenWork",             // Owner/Producer(id); việc và series lọc WorkspaceId == id
        "WorkspacesController.ReassignMemberWork",            // Owner/Producer(id); mỗi việc phải thuộc danh sách việc của userId trong studio id
        "WorkspacesController.RemoveMember",                  // tự rời hoặc Owner/Producer(id); lọc m.WorkspaceId == id
        "WorkspacesController.ResendInvitation",              // Owner/Producer(id); lọc m.WorkspaceId == id && m.UserId
        "WorkspacesController.RevokeSession",                 // chủ phiên phải là thành viên Active của studio id (20e04790)
        "WorkspacesController.UpdateMemberRole",              // Owner/Producer(id); lọc m.WorkspaceId == id && m.UserId
    ];

    // File có câu lệnh .WorkspaceMembers không nhắc Status: hàng này gồm cả người chỉ mới được mời (Pending, chưa đồng ý).
    // Đường dẫn tính từ src/. Rà 2026-12-08 (TASK-63); "CÒN MỞ" = lỗ hổng đã ghi ở TASK-63, chờ Kiên quyết rồi sửa và xoá dòng.
    private static readonly HashSet<string> ReviewedUnfilteredWorkspaceMemberReads =
    [
        "PanelForge.Application/Features/SeriesWork/Common/SeriesCapabilities.cs", // chỉ kiểm DbSet null (mock); mọi truy vấn đều lọc Active
        // Quản lý lời mời/thành viên: cố ý thao tác trên mọi trạng thái
        "PanelForge.Application/Features/Workspaces/Commands/AcceptInvitation/AcceptWorkspaceInvitationCommand.cs", // lời mời của chính người gọi
        "PanelForge.Application/Features/Workspaces/Commands/RejectInvitation/RejectWorkspaceInvitationCommand.cs", // lời mời của chính người gọi
        "PanelForge.Application/Features/Workspaces/Commands/AddMember/AddWorkspaceMemberCommand.cs",       // tìm hàng cũ để mời lại; Add
        "PanelForge.Application/Features/Workspaces/Commands/CreateWorkspace/CreateWorkspaceCommand.cs",    // chỉ Add chủ studio
        "PanelForge.Application/Features/Workspaces/Commands/CreatePersonalWorkspace/CreatePersonalWorkspaceCommand.cs", // chỉ Add chủ không gian
        "PanelForge.Application/Features/SeriesCollaborations/SeriesImportCommands.cs", // tìm hàng cũ của tác giả để thêm hoặc kích hoạt lại; không kiểm quyền
        "PanelForge.Application/Features/Workspaces/Commands/DeleteWorkspace/DeleteWorkspaceCommand.cs",    // RemoveRange khi Owner xoá studio
        "PanelForge.Application/Features/Workspaces/Commands/RemoveMember/RemoveWorkspaceMemberCommand.cs", // gỡ cả lời mời đang chờ; quyền kiểm qua IsOwnerOrProducerAsync
        "PanelForge.Application/Features/Workspaces/Commands/ResendInvitation/ResendWorkspaceInvitationCommand.cs", // mục tiêu là người đang chờ
        "PanelForge.Application/Features/Workspaces/Commands/UpdateMemberRole/UpdateMemberRoleCommand.cs",  // mục tiêu; quyền kiểm qua IsOwnerOrProducerAsync
        "PanelForge.Application/Features/Workspaces/Queries/GetWorkspaceMembers/GetWorkspaceMembersQuery.cs", // liệt kê cả lời mời; quyền IsMemberAsync, ẩn liên hệ (20e04790)
        // Kiểm quyền: đọc hàng rồi so Status ngay sau, hoặc endpoint đã qua [RequireWorkspaceRole] (lọc Active)
        "PanelForge.Infrastructure/Services/WorkspaceAuthorizationService.cs", // member is { Status: Active } / Status != Active ngay sau khi đọc
        "PanelForge.Application/Features/Assignments/Commands/KeepChangeRequest/KeepChangeRequestCommand.cs",     // chỉ "WorkspaceMembers is not null"; truy vấn thật lọc Active
        "PanelForge.Application/Features/Assignments/Commands/RejectChangeRequest/RejectChangeRequestCommand.cs", // như trên
        "PanelForge.Application/Features/Bible/Common/BibleNotifications.cs",  // chỉ "WorkspaceMembers is not null"; danh sách lấy qua SeriesRoles
        "PanelForge.Application/Features/Chapters/Commands/ReopenChapter/ReopenChapterCommand.cs", // [RequireWorkspaceRole(Producer)] đã đòi Active
        "PanelForge.Application/Features/Series/Commands/CreateSeries/CreateSeriesCommand.cs",     // [RequireWorkspaceRole(Producer)] đã đòi Active
        // Thống kê/chặn của Admin: đếm cả lời mời là cố ý (thận trọng hơn)
        "PanelForge.Application/Features/Admin/Common/AdminUserMapper.cs",                  // chặn nâng Admin khi còn hàng thành viên (BR-07)
        "PanelForge.Application/Features/Admin/Queries/GetSystemStats/GetSystemStatsQuery.cs", // đếm tổng số hàng
    ];

    private sealed record Endpoint(string Name, string Route, bool Anonymous, bool HasAuthorize, bool HasWorkspaceRole, string[] Roles);

    private static IEnumerable<Endpoint> Endpoints()
    {
        foreach (var controller in Api.GetTypes().Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract))
        {
            var classRoute = (controller.GetCustomAttribute<RouteAttribute>(true)?.Template ?? "")
                .Replace("[controller]", controller.Name[..^"Controller".Length]);
            var classAuth = controller.GetCustomAttributes<AuthorizeAttribute>(true).ToArray();
            var classAnon = controller.GetCustomAttributes<AllowAnonymousAttribute>(true).Any();
            var classWs = controller.GetCustomAttributes<RequireWorkspaceRoleAttribute>(true).Any()
                          || controller.GetCustomAttributes<RequireStudioPublisherAttribute>(true).Any();

            foreach (var action in controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                var http = action.GetCustomAttributes<HttpMethodAttribute>(true).ToArray();
                if (http.Length == 0) continue;
                var actionAuth = action.GetCustomAttributes<AuthorizeAttribute>(true).ToArray();
                var routes = http.Select(h => h.Template ?? "")
                    .Select(t => t.StartsWith("~/") ? t[2..]
                        : t.StartsWith('/') || t.StartsWith("api/") || classRoute.Length == 0 ? t : $"{classRoute}/{t}");
                yield return new Endpoint(
                    $"{controller.Name}.{action.Name}",
                    string.Join(" | ", routes),
                    classAnon || action.GetCustomAttributes<AllowAnonymousAttribute>(true).Any(),
                    classAuth.Length + actionAuth.Length > 0,
                    classWs || action.GetCustomAttributes<RequireWorkspaceRoleAttribute>(true).Any()
                            || action.GetCustomAttributes<RequireStudioPublisherAttribute>(true).Any(),
                    classAuth.Concat(actionAuth).Select(a => a.Roles).Where(r => !string.IsNullOrEmpty(r)).Cast<string>().ToArray());
            }
        }
    }

    private static string Diff(IEnumerable<string> actual, IReadOnlySet<string> reviewed)
    {
        var a = actual.ToHashSet();
        var added = a.Except(reviewed).OrderBy(x => x).ToList();
        var stale = reviewed.Except(a).OrderBy(x => x).ToList();
        if (added.Count == 0 && stale.Count == 0) return "";
        return "\nMới, cần review rồi thêm vào danh sách:\n  \"" + string.Join("\",\n  \"", added) + "\","
               + "\nKhông còn, xoá khỏi danh sách:\n  " + string.Join("\n  ", stale);
    }

    [Fact]
    public void AnonymousEndpoints_AreReviewed()
    {
        var anonymous = Endpoints().Where(e => e.Anonymous || (!e.HasAuthorize && !e.HasWorkspaceRole)).Select(e => e.Name);
        Diff(anonymous, ReviewedAnonymousEndpoints).Should().BeEmpty(
            "endpoint công khai mở dữ liệu cho người chưa đăng nhập; mỗi endpoint phải được review (rate limit, không lộ dữ liệu riêng)");
    }

    [Fact]
    public void ResourceEndpointsWithoutWorkspaceRole_AreReviewed()
    {
        var risky = Endpoints()
            .Where(e => !e.Anonymous && !e.HasWorkspaceRole && e.Roles.Length == 0)
            .Where(e => ScopedRouteParams.Any(p => e.Route.Contains("{" + p, StringComparison.OrdinalIgnoreCase)))
            .Select(e => e.Name);
        Diff(risky, ReviewedResourceEndpointsWithoutWorkspaceRole).Should().BeEmpty(
            "endpoint theo ID tài nguyên chỉ kiểm đăng nhập; handler phải tự kiểm người gọi thuộc studio/series đó (chống IDOR), "
            + "hoặc dùng [RequireWorkspaceRole]");
    }

    [Fact]
    public void AdminEndpoints_RequireAdminRole()
    {
        var notAdmin = Endpoints()
            .Where(e => e.Name.StartsWith("Admin", StringComparison.Ordinal) || e.Route.StartsWith("api/admin", StringComparison.OrdinalIgnoreCase))
            .Where(e => e.Anonymous || !e.Roles.Any(r => r.Split(',').Select(x => x.Trim()).Contains("Admin")))
            .Select(e => $"{e.Name} ({e.Route})");
        notAdmin.Should().BeEmpty("endpoint quản trị chỉ dành cho vai trò Admin");
    }

    [Fact]
    public void EveryHub_RequiresAuthentication()
    {
        var hubs = Api.GetTypes().Where(t => typeof(Hub).IsAssignableFrom(t) && !t.IsAbstract);
        hubs.Where(h => !h.GetCustomAttributes<AuthorizeAttribute>(true).Any()).Select(h => h.Name)
            .Should().BeEmpty("SignalR hub không [Authorize] cho phép kết nối ẩn danh");
    }

    private static readonly Regex RouteIdParam = new(@"\{(?<name>[A-Za-z]*[Ii]d)(?=[:}?])", RegexOptions.Compiled);

    private static string[] IdParams(Endpoint e)
        => e.Route.Split(" | ").Select(r => RouteIdParam.Matches(r).Select(m => m.Groups["name"].Value).ToArray())
            .OrderByDescending(x => x.Length).FirstOrDefault() ?? [];

    [Fact]
    public void GenericIdEndpointsWithoutWorkspaceRole_AreReviewed()
    {
        var risky = Endpoints()
            .Where(e => !e.Anonymous && !e.HasWorkspaceRole && e.Roles.Length == 0)
            .Where(e => !ScopedRouteParams.Any(p => e.Route.Contains("{" + p, StringComparison.OrdinalIgnoreCase)))
            .Where(e => IdParams(e).Length > 0)
            .Select(e => e.Name);
        Diff(risky, ReviewedGenericIdEndpointsWithoutWorkspaceRole).Should().BeEmpty(
            "endpoint nhận ID (kể cả {id}, {runId}, {userId}) chỉ kiểm đăng nhập; handler phải tự kiểm người gọi sở hữu/thuộc phạm vi "
            + "của tài nguyên đó (chống IDOR)");
    }

    [Fact]
    public void SystemRoleIdEndpoints_AreReviewed()
    {
        // Vai hệ thống không phải Admin (vd Publisher) là vai toàn nền tảng; phạm vi studio (Q44) chỉ handler kiểm được.
        var risky = Endpoints()
            .Where(e => !e.Anonymous && !e.HasWorkspaceRole && e.Roles.Length > 0)
            .Where(e => !e.Roles.Any(r => r.Split(',').Select(x => x.Trim()).Contains("Admin")))
            .Where(e => IdParams(e).Length > 0)
            .Select(e => e.Name);
        Diff(risky, ReviewedSystemRoleIdEndpoints).Should().BeEmpty(
            "endpoint theo ID chỉ khoá vai hệ thống (không phải Admin); handler phải kiểm người gọi thuộc studio/series của tài nguyên");
    }

    [Fact]
    public void MultiIdEndpoints_AreReviewed()
    {
        var multi = Endpoints().Where(e => !e.Anonymous && IdParams(e).Length >= 2).Select(e => e.Name);
        Diff(multi, ReviewedMultiIdEndpoints).Should().BeEmpty(
            "RequireWorkspaceRole chỉ xác định phạm vi theo 1 ID (workspaceId > id > seriesId > chapterId > pageId > panelId); "
            + "handler phải kiểm ID còn lại thuộc cùng studio/series/chương, nếu không có thể trỏ sang tài nguyên studio khác");
    }

    [Fact]
    public void WorkspaceRoleFilter_IdParamMeansWorkspace()
    {
        // Bộ lọc coi {id} là workspaceId khi route không có {workspaceId}. Route kiểu api/series/{id} sẽ bị kiểm nhầm thực thể.
        var wrong = Endpoints()
            .Where(e => e.HasWorkspaceRole && IdParams(e).Contains("id") && !IdParams(e).Contains("workspaceId"))
            .Where(e => !e.Route.Split(" | ").All(r => r.StartsWith("api/workspaces/{id", StringComparison.OrdinalIgnoreCase)))
            .Select(e => $"{e.Name} ({e.Route})");
        wrong.Should().BeEmpty("RequireWorkspaceRole đọc {id} như workspaceId; đặt tên tham số đúng thực thể (seriesId, chapterId...)");
    }

    [Fact]
    public void WorkspaceMemberReads_FilterStatusOrAreReviewed()
    {
        var src = SourceRoot();
        var flagged = new List<string>();
        foreach (var dir in new[] { "PanelForge.Application", "PanelForge.API", "PanelForge.Infrastructure/Services" })
        foreach (var file in Directory.EnumerateFiles(Path.Combine(src, dir), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            var code = File.ReadAllText(file);
            if (UnfilteredMemberStatements(code).Any())
                flagged.Add(Path.GetRelativePath(src, file).Replace('\\', '/'));
        }
        Diff(flagged, ReviewedUnfilteredWorkspaceMemberReads).Should().BeEmpty(
            "hàng WorkspaceMembers gồm cả người chỉ mới được mời (Pending) và đã từ chối; kiểm quyền/đếm thành viên phải lọc "
            + "Status == WorkspaceMemberStatus.Active (lỗi TASK-63: Producer đọc/thu hồi phiên của người chỉ mới được mời)");
    }

    // Câu lệnh (tới dấu ';') bắt đầu từ .WorkspaceMembers mà không nhắc tới Status.
    private static IEnumerable<string> UnfilteredMemberStatements(string code)
    {
        for (var i = code.IndexOf(".WorkspaceMembers", StringComparison.Ordinal); i >= 0;
             i = code.IndexOf(".WorkspaceMembers", i + 1, StringComparison.Ordinal))
        {
            var end = code.IndexOf(';', i);
            var stmt = end < 0 ? code[i..] : code[i..end];
            if (!stmt.Contains("Status", StringComparison.Ordinal)) yield return stmt;
        }
    }

    private static string SourceRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "PanelForge.slnx")))
                return Path.Combine(dir.FullName, "src");
        throw new DirectoryNotFoundException("Không tìm thấy PanelForge.slnx từ thư mục chạy test");
    }
}
