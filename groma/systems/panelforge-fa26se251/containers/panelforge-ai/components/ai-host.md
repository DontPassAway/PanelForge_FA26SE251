---
type: C4 Component
title: AI host & endpoint
status: stable
groma:
  id: ai-host
  parent: panelforge-ai
  code:
    - scanner: csharp
      file: src/PanelForge.AI/Program.cs
  technology: ASP.NET Core Minimal API
description: Khởi động dịch vụ AI và các endpoint copilot, ảnh, vision, run.
---

Mỗi request tạo client cho nhà cung cấp mà workspace đã cấu hình.

## Relationships

| Source | Target | Description | Technology |
| --- | --- | --- | --- |
| [src/PanelForge.AI/Program.cs](../../../../../../src/PanelForge.AI/Program.cs) | [src/PanelForge.AI/Workflows/RunQueue.cs](../../../../../../src/PanelForge.AI/Workflows/RunQueue.cs) | Xếp hàng run | In-process |
