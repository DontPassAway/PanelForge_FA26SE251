using Microsoft.Extensions.AI;

namespace PanelForge.AI.Gateway;

internal static class UsageTokens
{
    /// <summary>
    /// Token đầu ra tính phí, gồm cả token suy nghĩ (TASK-524). Endpoint OpenAI-compat của Gemini chỉ cộng token suy nghĩ vào total,
    /// không vào completion; OpenAI đã gộp sẵn nên hiệu total − input bằng đúng completion, không cộng đúp.
    /// </summary>
    public static long BilledOutput(this UsageDetails usage) =>
        Math.Max(usage.OutputTokenCount ?? 0, (usage.TotalTokenCount ?? 0) - (usage.InputTokenCount ?? 0));
}
