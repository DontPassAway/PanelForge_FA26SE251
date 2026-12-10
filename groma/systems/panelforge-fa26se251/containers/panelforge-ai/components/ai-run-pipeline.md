---
type: C4 Component
title: Hàng đợi run multi-agent
status: stable
groma:
  id: ai-run-pipeline
  parent: panelforge-ai
  code:
    - scanner: csharp
      file: src/PanelForge.AI/Clients/BackendClient.cs
    - scanner: csharp
      file: src/PanelForge.AI/Caching/ContextMemoryCache.cs
      symbol: ContextMemoryCache
    - scanner: csharp
      file: src/PanelForge.AI/Caching/IContextMemoryCache.cs
    - scanner: csharp
      file: src/PanelForge.AI/Workflows/MultiAgentWorkflow.cs
    - scanner: csharp
      file: src/PanelForge.AI/Workflows/RunQueue.cs
    - scanner: csharp
      file: src/PanelForge.AI/Workflows/RunWorker.cs
      symbol: RunWorker
description: Hàng đợi và worker chạy run multi-agent, gọi ngược PanelForge API.
---

Run được đưa vào hàng đợi trong bộ nhớ; worker chạy workflow, lấy ngữ cảnh và ghi từng bước về PanelForge API, có cache ngữ cảnh.

## Derived relationships

| Source | Target | Description | Technology |
| --- | --- | --- | --- |
| [src/PanelForge.AI/Clients/BackendClient.cs](../../../../../../src/PanelForge.AI/Clients/BackendClient.cs) | [src/PanelForge.API/Controllers/InternalAiController.cs](../../../../../../src/PanelForge.API/Controllers/InternalAiController.cs) | Calls HTTP endpoints: GET /internal/ai/runs/:runId/context, POST /internal/ai/runs/:runId/steps | csharp |

## Relationships

| Source | Target | Description | Technology |
| --- | --- | --- | --- |
| [src/PanelForge.AI/Workflows/MultiAgentWorkflow.cs](../../../../../../src/PanelForge.AI/Workflows/MultiAgentWorkflow.cs) | [src/PanelForge.AI/Agents/AgentRunner.cs](../../../../../../src/PanelForge.AI/Agents/AgentRunner.cs) | Chạy các agent | In-process |
