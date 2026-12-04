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
description: 'Màn hình quản trị: người dùng, thống kê, nhật ký audit.'
---

Dành cho Admin hệ thống: quản lý tài khoản và xem audit log ghi lại thay đổi dữ liệu.
