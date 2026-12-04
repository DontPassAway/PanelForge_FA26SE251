---
type: C4 Component
title: Giao việc & bảng công việc
status: stable
groma:
  id: assignments
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Commands/AcknowledgeBalloonCheck/AcknowledgeBalloonCheckCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/ApproveAssignment/ApproveAssignmentCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Commands/ApproveStageTask/ApproveStageTaskCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Commands/ApproveStageTasks/ApproveStageTasksCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Common/AssignmentBatchPlanner.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Models/AssignmentDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Common/AssignmentNotifications.cs
      symbol: AssignmentNotifications
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Common/AssignmentRules.cs
      symbol: AssignmentRules
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Commands/AssignStageTaskLots/AssignStageTaskLotsCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Common/ChangeRequestRules.cs
      symbol: ChangeRequestRules
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Commands/ClaimStageTaskReview/ClaimStageTaskReviewCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/CreateAssignment/CreateAssignmentCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/CreateAssignmentPlan/CreateAssignmentPlanCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/CreateBulkAssignment/CreateBulkAssignmentCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/DeleteAssignment/DeleteAssignmentCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Commands/GenerateStageTasks/GenerateStageTasksCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Queries/GetAssigneeSuggestions/GetAssigneeSuggestionsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Queries/GetAssignmentPlanTemplate/GetAssignmentPlanTemplateQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Queries/GetAssignmentsByChapter/GetAssignmentsByChapterQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Queries/GetAssignmentSubmissions/GetAssignmentSubmissionsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Queries/GetAutoAssignPlan/GetAutoAssignPlanQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Queries/GetChangeRequestsByChapter/GetChangeRequestsByChapterQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Queries/GetChapterTaskGrid/GetChapterTaskGridQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Queries/GetEditorReviewQueue/GetEditorReviewQueueQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Queries/GetMyTaskLots/GetMyTaskLotsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Queries/GetMyWork/GetMyWorkQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Queries/GetMyWorkspaceAssignments/GetMyWorkspaceAssignmentsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Queries/GetSeriesActiveTasks/GetSeriesActiveTasksQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Queries/GetStageTaskSubmissions/GetStageTaskSubmissionsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Queries/GetTaskGridReviewQueue/GetTaskGridReviewQueueQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Commands/MigrateAssignmentsToGrid/MigrateAssignmentsToGridCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/ObjectChangeRequest/ObjectChangeRequestCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/OpenAssignmentReview/OpenAssignmentReviewCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/RejectChangeRequest/RejectChangeRequestCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/ReopenChangeRequest/ReopenChangeRequestCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Commands/ReopenStageTask/ReopenStageTaskCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/RequestAssignmentChanges/RequestAssignmentChangesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Commands/RequestStageTaskChanges/RequestStageTaskChangesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/ResolveChangeRequest/ResolveChangeRequestCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/ResolveImpactReview/ResolveImpactReviewCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Commands/ResolveStageTaskImpact/ResolveStageTaskImpactCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/ReturnWorkFromReview/ReturnWorkFromReviewCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Common/ReviewRules.cs
      symbol: ReviewRules
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Commands/RollbackToPencil/RollbackToPencilCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Common/StageProgressRules.cs
      symbol: StageProgressRules
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/StartAssignment/StartAssignmentCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/StartChapterProduction/StartChapterProductionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Commands/StartStageTask/StartStageTaskCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/SubmitAssignment/SubmitAssignmentCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Commands/SubmitStageTasks/SubmitStageTasksCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Common/TaskGridAutomation.cs
      symbol: TaskGridAutomation
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Models/TaskGridDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Common/TaskGridNotifications.cs
      symbol: TaskGridNotifications
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Common/TaskGridRules.cs
      symbol: TaskGridRules
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/TransferAssignmentScope/TransferAssignmentScopeCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Commands/UnassignStageTasks/UnassignStageTasksCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/UpdateAssignment/UpdateAssignmentCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Commands/UpdateStageTaskLot/UpdateStageTaskLotCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Commands/VerifyChangeRequest/VerifyChangeRequestCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/TaskGrid/Commands/WithdrawStageTask/WithdrawStageTaskCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Assignments/Common/WorkScopeGuard.cs
      symbol: WorkScopeGuard
    - scanner: csharp
      file: src/PanelForge.API/Common/AssignmentReminderWorker.cs
      symbol: AssignmentReminderWorker
    - scanner: csharp
      file: src/PanelForge.API/Controllers/AssignmentsController.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/TaskGridController.cs
      symbol: TaskGridController
description: Giao việc theo công đoạn, phụ thuộc giữa việc, TaskGrid và nhắc hạn.
---

Bắt đầu sản xuất chương sinh ra việc cho từng công đoạn; worker nền nhắc việc sắp tới hạn.
