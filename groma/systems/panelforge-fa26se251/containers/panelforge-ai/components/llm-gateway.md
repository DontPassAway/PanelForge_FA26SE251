---
type: C4 Component
title: LLM gateway
status: stable
groma:
  id: llm-gateway
  parent: panelforge-ai
  code:
    - scanner: csharp
      file: src/PanelForge.AI/Gateway/ChatClientFactory.cs
      symbol: ChatClientFactory
    - scanner: csharp
      file: src/PanelForge.AI/Gateway/ImageGenerators.cs
    - scanner: csharp
      file: src/PanelForge.AI/Gateway/LlmGateway.cs
    - scanner: csharp
      file: src/PanelForge.AI/Gateway/ProviderOptions.cs
      symbol: ProviderOptions
description: Tạo client chat và sinh ảnh cho nhà cung cấp AI.
---

Chat và vision qua Gemini (API tương thích OpenAI); sinh ảnh qua Gemini hoặc Cloudflare Workers AI.

## Relationships

| Source | Target | Description | Technology |
| --- | --- | --- | --- |
| [src/PanelForge.AI/Gateway/ChatClientFactory.cs](../../../../../../src/PanelForge.AI/Gateway/ChatClientFactory.cs) | [Google Gemini API](../../../../../externals/google-gemini-api.md "google-gemini-api") | Chat và vision | HTTPS (OpenAI-compatible) |
| [src/PanelForge.AI/Gateway/ImageGenerators.cs](../../../../../../src/PanelForge.AI/Gateway/ImageGenerators.cs) | [Google Gemini API](../../../../../externals/google-gemini-api.md "google-gemini-api") | Sinh ảnh | HTTPS |
| [src/PanelForge.AI/Gateway/ImageGenerators.cs](../../../../../../src/PanelForge.AI/Gateway/ImageGenerators.cs) | [Cloudflare Workers AI](../../../../../externals/cloudflare-workers-ai.md "cloudflare-workers-ai") | Sinh ảnh | HTTPS |
