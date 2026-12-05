---
type: C4 Component
title: Quản trị hệ thống
status: stable
groma:
  id: administration
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Models/AdminUserDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Common/AdminUserMapper.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Models/AdminUserRequests.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Models/AdminWorkspaceDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Models/AssignRoleRequest.cs
      symbol: AssignRoleRequest
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Commands/AssignUserRole/AssignUserRoleCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Audit/Models/AuditLogDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Audit/Common/AuditLogFiltering.cs
      symbol: AuditLogFiltering
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Commands/CreateUserByAdmin/CreateUserByAdminCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Commands/DeactivateUser/DeactivateUserCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Audit/Queries/ExportAuditLogs/ExportAuditLogsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Queries/GetAdminUsers/GetAdminUsersQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Queries/GetAdminWorkspaces/GetAdminWorkspacesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Audit/Queries/GetAuditLogs/GetAuditLogsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Queries/GetSystemStats/GetSystemStatsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Commands/ResetUserPasswordByAdmin/ResetUserPasswordByAdminCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Commands/ToggleUserStatus/ToggleUserStatusCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Commands/UpdateUserByAdmin/UpdateUserByAdminCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Commands/UpdateWorkspaceQuota/UpdateWorkspaceQuotaCommand.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/AdminController.cs
      symbol: AdminController
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Models/AdminDetailDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Models/AdminEmailSettingsDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Models/AdminEmailTemplateDtos.cs
    - scanner: csharp
      file: src/PanelForge.API/Common/Attributes/AllowAdminOversightAttribute.cs
      symbol: AllowAdminOversightAttribute
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Commands/ConfirmUserEmailByAdmin/ConfirmUserEmailByAdminCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Queries/GetAdminUserDetail/GetAdminUserDetailQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Queries/GetAdminWorkspaceDetail/GetAdminWorkspaceDetailQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Queries/GetEmailDeliveryLogs/GetEmailDeliveryLogsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Queries/GetEmailHealth/GetEmailHealthQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Queries/GetEmailSettingsHistory/GetEmailSettingsHistoryQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Queries/GetEmailSettings/GetEmailSettingsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Queries/GetEmailTemplates/GetEmailTemplatesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Queries/GetSystemHealth/GetSystemHealthQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/ISystemHealthProbe.cs
      symbol: ISystemHealthProbe
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Queries/PreviewEmailTemplate/PreviewEmailTemplateQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Commands/ResendUserVerificationByAdmin/ResendUserVerificationByAdminCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Commands/RestoreEmailSettings/RestoreEmailSettingsCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Commands/SendTestEmail/SendTestEmailCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Commands/SendTestEmailTemplate/SendTestEmailTemplateCommand.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Services/SystemHealthProbe.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Commands/UpdateEmailSettings/UpdateEmailSettingsCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Admin/Commands/UpdateEmailTemplate/UpdateEmailTemplateCommand.cs
description: 'Màn hình quản trị: người dùng, thống kê, nhật ký audit.'
---

Dành cho Admin hệ thống: quản lý tài khoản và xem audit log ghi lại thay đổi dữ liệu.

## Derived relationships

| Source | Target | Description | Technology |
| --- | --- | --- | --- |
| [src/PanelForge.Infrastructure/Services/SystemHealthProbe.cs](../../../../../../src/PanelForge.Infrastructure/Services/SystemHealthProbe.cs) | [src/PanelForge.AI/Program.cs](../../../../../../src/PanelForge.AI/Program.cs) | Calls HTTP endpoint: GET /health/ai | csharp |
