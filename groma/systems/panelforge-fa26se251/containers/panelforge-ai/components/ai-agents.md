---
type: C4 Component
title: Các agent
status: stable
groma:
  id: ai-agents
  parent: panelforge-ai
  code:
    - scanner: csharp
      file: src/PanelForge.AI/Agents/AgentModels.cs
    - scanner: csharp
      file: src/PanelForge.AI/Agents/AgentRunner.cs
    - scanner: csharp
      file: src/PanelForge.AI/Agents/ArtistAgent.cs
      symbol: ArtistAgent
    - scanner: csharp
      file: src/PanelForge.AI/Agents/ContinuityAgent.cs
      symbol: ContinuityAgent
    - scanner: csharp
      file: src/PanelForge.AI/Evaluation/ContinuityEval.cs
    - scanner: csharp
      file: src/PanelForge.AI/Agents/CopilotAgent.cs
    - scanner: csharp
      file: src/PanelForge.AI/Agents/EditorAgent.cs
      symbol: EditorAgent
    - scanner: csharp
      file: src/PanelForge.AI/Validators/OutputParser.cs
      symbol: OutputParser
    - scanner: csharp
      file: src/PanelForge.AI/Agents/StoryboardAgent.cs
      symbol: StoryboardAgent
    - scanner: csharp
      file: src/PanelForge.AI/Agents/SupervisorAgent.cs
    - scanner: csharp
      file: src/PanelForge.AI/Agents/VisionAgent.cs
    - scanner: csharp
      file: src/PanelForge.AI/Agents/WriterAgent.cs
      symbol: WriterAgent
description: Agent Writer, Artist, Editor, Storyboard, Continuity, Vision, Copilot và Supervisor.
---

Mỗi agent dựng prompt từ thư mục `Prompts/`, gọi LLM và kiểm tra JSON trả về. Có bộ đánh giá continuity.

## Relationships

| Source | Target | Description | Technology |
| --- | --- | --- | --- |
| [src/PanelForge.AI/Agents/AgentRunner.cs](../../../../../../src/PanelForge.AI/Agents/AgentRunner.cs) | [src/PanelForge.AI/Gateway/ChatClientFactory.cs](../../../../../../src/PanelForge.AI/Gateway/ChatClientFactory.cs) | Gọi LLM | In-process |
