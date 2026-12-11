---
type: C4 Component
title: Hợp đồng AI dùng chung
status: stable
groma:
  id: ai-contracts
  parent: panelforge-ai
  code:
    - scanner: csharp
      file: src/PanelForge.AI.Contracts/AiJson.cs
    - scanner: csharp
      file: src/PanelForge.AI.Contracts/ContentRules.cs
      symbol: ContentRules
    - scanner: csharp
      file: src/PanelForge.AI.Contracts/Copilot.cs
    - scanner: csharp
      file: src/PanelForge.AI.Contracts/Images.cs
    - scanner: csharp
      file: src/PanelForge.AI.Contracts/LetteringLimits.cs
      symbol: LetteringLimits
    - scanner: csharp
      file: src/PanelForge.AI.Contracts/Payloads.cs
    - scanner: csharp
      file: src/PanelForge.AI.Contracts/WireContracts.cs
    - scanner: csharp
      file: src/PanelForge.AI.Contracts/WorkflowRules.cs
description: DTO và luật dùng chung giữa PanelForge API và PanelForge AI.
---

Thư viện `PanelForge.AI.Contracts` được cả hai ứng dụng tham chiếu: payload gửi đi, luật nội dung, giới hạn lettering, JSON helper.
