---
type: C4 Container
title: PanelForge AI
status: stable
groma:
  id: panelforge-ai
  parent: panelforge-fa26se251
  technology: ASP.NET Core 9 Minimal API, Microsoft.Extensions.AI
description: 'Dịch vụ AI riêng: copilot, sinh ảnh, so sánh hình và chạy multi-agent.'
---

Minimal API nhận việc từ PanelForge API (`/copilot/{task}`, `/images/generate`, `/vision/compare`, `/runs`). Run multi-agent chạy nền qua hàng đợi, lấy ngữ cảnh và ghi từng bước ngược về PanelForge API qua các endpoint `internal/ai/...`. Không có database riêng.
