---
type: C4 Component
title: Thông báo
status: stable
groma:
  id: notifications
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Infrastructure/ExternalServices/Email/EmailService.cs
      symbol: EmailService
    - scanner: csharp
      file: src/PanelForge.Application/Features/Notifications/Queries/GetMyNotifications/GetMyNotificationsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/IEmailService.cs
      symbol: IEmailService
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/INotificationSignal.cs
      symbol: INotificationSignal
    - scanner: csharp
      file: src/PanelForge.Application/Features/Notifications/Commands/MarkNotificationsRead/MarkNotificationsReadCommand.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Persistence/NotificationSignalInterceptor.cs
      symbol: NotificationSignalInterceptor
    - scanner: csharp
      file: src/PanelForge.Application/Features/Notifications/Commands/SendAssignmentReminders/SendAssignmentRemindersCommand.cs
    - scanner: csharp
      file: src/PanelForge.API/Hubs/NotificationHub.cs
      symbol: NotificationHub
    - scanner: csharp
      file: src/PanelForge.API/Controllers/NotificationsController.cs
      symbol: NotificationsController
    - scanner: csharp
      file: src/PanelForge.API/Services/NotificationSignalPublisher.cs
      symbol: NotificationSignalPublisher
    - scanner: csharp
      file: src/PanelForge.Application/Common/Email/EmailTemplateCatalog.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/ExternalServices/Email/SmtpFailureClassifier.cs
      symbol: SmtpFailureClassifier
  technology: SignalR, SMTP
description: Thông báo trong ứng dụng, đẩy realtime qua SignalR và gửi email.
---

Thông báo được tạo khi lưu dữ liệu và đẩy tới Frontend qua `NotificationHub`; email (OTP, lời mời) gửi qua SMTP.

## Relationships

| Source | Target | Description | Technology |
| --- | --- | --- | --- |
| [src/PanelForge.Infrastructure/ExternalServices/Email/EmailService.cs](../../../../../../src/PanelForge.Infrastructure/ExternalServices/Email/EmailService.cs) | [Máy chủ SMTP](../../../../../externals/smtp-server.md "smtp-server") | Gửi email | SMTP |
