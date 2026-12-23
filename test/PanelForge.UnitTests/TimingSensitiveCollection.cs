using Xunit;

namespace PanelForge.UnitTests;

/// <summary>Test phụ thuộc đồng hồ thật (cửa sổ ngắt mạch, hạn token): chạy riêng sau các test song song để máy CI ít nhân không làm trễ.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TimingSensitiveCollection
{
    public const string Name = "Timing sensitive";
}
