---
type: C4 Component
title: Thanh toán & ví
status: stable
groma:
  id: payments
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Features/Payments/Commands/AdminRefundWallet/AdminRefundWalletCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Payments/Commands/ApprovePayment/ApprovePaymentCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Payments/Commands/CreateTopup/CreateTopupCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Payments/Models/DefaultBankSettings.cs
      symbol: DefaultBankSettings
    - scanner: csharp
      file: src/PanelForge.Application/Features/Payments/Queries/GetMyWallet/GetMyWalletQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Payments/Queries/GetTransactionStatus/GetTransactionStatusQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Payments/Queries/GetWorkspacePayments/GetWorkspacePaymentsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/ExternalServices/GooglePlay/GooglePlayPurchaseVerifier.cs
      symbol: GooglePlayPurchaseVerifier
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/IGooglePlayPurchaseVerifier.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Payments/Common/OrderCodeGenerator.cs
      symbol: OrderCodeGenerator
    - scanner: csharp
      file: src/PanelForge.Application/Features/Payments/Models/PaymentDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Payments/Common/PaymentFulfillment.cs
      symbol: PaymentFulfillment
    - scanner: csharp
      file: src/PanelForge.Application/Features/Payments/Commands/ProcessSePayWebhook/ProcessSePayWebhookCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Payments/Commands/RejectPayment/RejectPaymentCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Payments/Commands/ReportTransactionIssue/ReportTransactionIssueCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Payments/Commands/UnlockChapter/UnlockChapterCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Payments/Commands/VerifyGooglePlayPurchase/VerifyGooglePlayPurchaseCommand.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/SePayWebhookController.cs
      symbol: SePayWebhookController
    - scanner: csharp
      file: src/PanelForge.API/Controllers/WalletController.cs
      symbol: WalletController
    - scanner: csharp
      file: src/PanelForge.API/Controllers/WorkspacePaymentsController.cs
      symbol: WorkspacePaymentsController
    - scanner: csharp
      file: src/PanelForge.Application/Features/StudioResources/Commands/AllocateStudioResources/AllocateStudioResourcesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/StudioPlans/Queries/GetAdminStudioPlans/GetAdminStudioPlansQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/StudioResources/Queries/GetAdminStudioResourcePrice/GetAdminStudioResourcePriceQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/StudioResources/Queries/GetMyStudioResources/GetMyStudioResourcesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Payments/Queries/GetPlatformBankAccount/GetPlatformBankAccountQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/StudioPlans/Queries/GetStudioPlans/GetStudioPlansQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Payments/Common/PlatformBank.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/PlatformPaymentsController.cs
      symbol: PlatformPaymentsController
    - scanner: csharp
      file: src/PanelForge.Application/Features/StudioPlans/Commands/PurchaseStudioPlan/PurchaseStudioPlanCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/StudioResources/Commands/PurchaseStudioResources/PurchaseStudioResourcesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/StudioPlans/Commands/SaveStudioPlan/SaveStudioPlanCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/StudioResources/Commands/SetStudioResourcePrice/SetStudioResourcePriceCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/StudioPlans/Models/StudioPlanDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/StudioResources/Models/StudioResourceDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/StudioResources/Common/StudioResourceLedger.cs
      symbol: StudioResourceLedger
    - scanner: csharp
      file: src/PanelForge.Application/Features/Payments/Commands/UpdatePlatformBankAccount/UpdatePlatformBankAccountCommand.cs
description: Ví, nạp tiền, mua chương và đối soát thanh toán.
---

Nhận webhook chuyển khoản từ SePay và xác minh giao dịch mua trên Google Play.

## Relationships

| Source | Target | Description | Technology |
| --- | --- | --- | --- |
| [src/PanelForge.Infrastructure/ExternalServices/GooglePlay/GooglePlayPurchaseVerifier.cs](../../../../../../src/PanelForge.Infrastructure/ExternalServices/GooglePlay/GooglePlayPurchaseVerifier.cs) | [Google Play](../../../../../externals/google-play.md "google-play") | Xác minh giao dịch mua | HTTPS |
