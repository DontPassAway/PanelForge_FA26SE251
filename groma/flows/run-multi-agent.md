---
type: Groma Flow
title: Run multi-agent
groma:
  id: run-multi-agent
---

Một run AI multi-agent đi từ PanelForge API qua dịch vụ AI tới Gemini, rồi ghi từng bước ngược về API. Gợi ý tạo ra chờ người dùng duyệt.

## Steps

| From | To | Action |
| --- | --- | --- |
| [Điều phối AI](../systems/panelforge-fa26se251/containers/panelforge-api/components/ai-orchestration.md "ai-orchestration") | [AI host & endpoint](../systems/panelforge-fa26se251/containers/panelforge-ai/components/ai-host.md "ai-host") | Gửi run qua POST /runs |
| [AI host & endpoint](../systems/panelforge-fa26se251/containers/panelforge-ai/components/ai-host.md "ai-host") | [Hàng đợi run multi-agent](../systems/panelforge-fa26se251/containers/panelforge-ai/components/ai-run-pipeline.md "ai-run-pipeline") | Xếp run vào hàng đợi |
| [Hàng đợi run multi-agent](../systems/panelforge-fa26se251/containers/panelforge-ai/components/ai-run-pipeline.md "ai-run-pipeline") | [Các agent](../systems/panelforge-fa26se251/containers/panelforge-ai/components/ai-agents.md "ai-agents") | Chạy lần lượt các agent |
| [Các agent](../systems/panelforge-fa26se251/containers/panelforge-ai/components/ai-agents.md "ai-agents") | [LLM gateway](../systems/panelforge-fa26se251/containers/panelforge-ai/components/llm-gateway.md "llm-gateway") | Gọi mô hình |
| [LLM gateway](../systems/panelforge-fa26se251/containers/panelforge-ai/components/llm-gateway.md "llm-gateway") | [Google Gemini API](../externals/google-gemini-api.md "google-gemini-api") | Chat/vision |
| [Hàng đợi run multi-agent](../systems/panelforge-fa26se251/containers/panelforge-ai/components/ai-run-pipeline.md "ai-run-pipeline") | [Điều phối AI](../systems/panelforge-fa26se251/containers/panelforge-api/components/ai-orchestration.md "ai-orchestration") | Ghi từng bước về API |
