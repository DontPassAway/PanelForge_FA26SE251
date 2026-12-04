---
type: C4 System
title: PanelForge Web (Frontend)
status: stable
groma:
  id: panelforge-web-frontend
  technology: React, Vite
---

Ứng dụng React/Vite ở repo `panelforge-fe`; mọi vai trò dùng nó để làm việc với PanelForge.

## Relationships

| Source | Target | Description | Technology |
| --- | --- | --- | --- |
| [PanelForge Web (Frontend)](panelforge-web-frontend.md "panelforge-web-frontend") | [src/PanelForge.API/Program.cs](../../src/PanelForge.API/Program.cs) | Gọi REST API | HTTPS/JSON, JWT cookie |
| [PanelForge Web (Frontend)](panelforge-web-frontend.md "panelforge-web-frontend") | [src/PanelForge.API/Hubs/NotificationHub.cs](../../src/PanelForge.API/Hubs/NotificationHub.cs) | Nhận thông báo realtime | SignalR |
| [PanelForge Web (Frontend)](panelforge-web-frontend.md "panelforge-web-frontend") | [src/PanelForge.API/Hubs/AiStreamHub.cs](../../src/PanelForge.API/Hubs/AiStreamHub.cs) | Theo dõi tiến trình AI | SignalR |
