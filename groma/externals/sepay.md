---
type: C4 System
title: SePay
status: stable
groma:
  id: sepay
  technology: HTTPS webhook
---

Cổng báo chuyển khoản ngân hàng, gọi webhook khi có tiền vào.

## Relationships

| Source | Target | Description | Technology |
| --- | --- | --- | --- |
| [SePay](sepay.md "sepay") | [src/PanelForge.API/Controllers/SePayWebhookController.cs](../../src/PanelForge.API/Controllers/SePayWebhookController.cs) | Báo chuyển khoản | HTTPS webhook |
