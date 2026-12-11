---
type: C4 Component
title: Workspace & thành viên
status: stable
groma:
  id: workspaces
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Commands/AcceptInvitation/AcceptWorkspaceInvitationCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Commands/AddMember/AddWorkspaceMemberCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Models/AddWorkspaceMemberRequest.cs
      symbol: AddWorkspaceMemberRequest
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Models/AutomationSettingsDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Commands/CreateWorkspace/CreateWorkspaceCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Models/CreateWorkspaceRequest.cs
      symbol: CreateWorkspaceRequest
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Commands/DeleteWorkspace/DeleteWorkspaceCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Queries/GetAutomationActivity/GetAutomationActivityQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Queries/GetAutomationSettings/GetAutomationSettingsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Queries/GetPendingInvitations/GetMyPendingInvitationsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Queries/GetMyWorkspaces/GetMyWorkspacesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Queries/GetReaderTimeseries/GetReaderTimeseriesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Queries/GetWorkspaceActiveSessions/GetWorkspaceActiveSessionsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Queries/GetWorkspaceById/GetWorkspaceByIdQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Queries/GetWorkspaceCover/GetWorkspaceCoverQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Queries/GetWorkspaceMembers/GetWorkspaceMembersQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Queries/GetWorkspaceReaderStats/GetWorkspaceReaderStatsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Queries/GetWorkspaceSessionPolicy/GetWorkspaceSessionPolicyQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Queries/GetWorkspaceUsage/GetWorkspaceUsageQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Models/PendingInvitationDto.cs
      symbol: PendingInvitationDto
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Commands/RejectInvitation/RejectWorkspaceInvitationCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Commands/RemoveMember/RemoveWorkspaceMemberCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Commands/ResendInvitation/ResendWorkspaceInvitationCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Commands/RevokeWorkspaceSession/RevokeWorkspaceSessionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Commands/SetWorkspaceCover/SetWorkspaceCoverCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Commands/UpdateAutomationSettings/UpdateAutomationSettingsCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Commands/UpdateMemberRole/UpdateMemberRoleCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Models/UpdateMemberRoleRequest.cs
      symbol: UpdateMemberRoleRequest
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Commands/UpdateWorkspace/UpdateWorkspaceCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Models/UpdateWorkspaceRequest.cs
      symbol: UpdateWorkspaceRequest
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Commands/UpdateWorkspaceSessionPolicy/UpdateWorkspaceSessionPolicyCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Models/WorkspaceDto.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Common/WorkspaceInvitation.cs
      symbol: WorkspaceInvitation
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Common/WorkspaceMapper.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Models/WorkspaceMemberDto.cs
      symbol: WorkspaceMemberDto
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Models/WorkspaceMemberPreviewDto.cs
      symbol: WorkspaceMemberPreviewDto
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Models/WorkspaceSessionPolicyDtos.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/WorkspacesController.cs
      symbol: WorkspacesController
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Commands/ApproveQuotaIncreaseRequest/ApproveQuotaIncreaseRequestCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Commands/DeleteOrphanFiles/DeleteOrphanFilesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Queries/GetAdminResources/GetAdminResourcesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Queries/GetQuotaIncreaseRequests/GetQuotaIncreaseRequestsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Queries/GetQuotaPolicy/GetQuotaPolicyQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Queries/GetUploadLimits/GetUploadLimitsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Models/QuotaDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Common/QuotaLabels.cs
      symbol: QuotaLabels
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Common/QuotaPolicies.cs
      symbol: QuotaPolicies
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Commands/ReconcileStorage/ReconcileStorageCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Commands/RejectQuotaIncreaseRequest/RejectQuotaIncreaseRequestCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Common/StorageScan.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Commands/SubmitQuotaIncreaseRequest/SubmitQuotaIncreaseRequestCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Common/TranslationUsageLedger.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Commands/UpdateQuotaPolicy/UpdateQuotaPolicyCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Commands/UpdateUploadLimits/UpdateUploadLimitsCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Commands/UpdateWorkspaceResources/UpdateWorkspaceResourcesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Common/UploadLimits.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Workspaces/Models/WorkspaceDefaultsSettings.cs
      symbol: WorkspaceDefaultsSettings
    - scanner: csharp
      file: src/PanelForge.Application/Features/Quotas/Common/WorkspaceQuotas.cs
      symbol: WorkspaceQuotas
description: Tạo workspace, mời thành viên, gán vai trò và chính sách phiên.
---

Workspace là đơn vị nhóm sản xuất; thành viên có vai trò Producer, Writer, Artist, Letterer, Editor. Lời mời gửi qua email.
