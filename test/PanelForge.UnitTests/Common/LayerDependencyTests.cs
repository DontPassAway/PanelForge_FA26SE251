using System.Reflection;
using FluentAssertions;

namespace PanelForge.UnitTests.Common;

/// <summary>
/// Giữ ranh giới Clean Architecture bằng tham chiếu assembly đã biên dịch (chỉ những assembly thực sự được dùng):
/// Domain không phụ thuộc tầng nào; Application chỉ dùng Domain + AI.Contracts; Infrastructure không gọi ngược API.
/// </summary>
public class LayerDependencyTests
{
    private static readonly Assembly Domain = typeof(PanelForge.Domain.Entities.Identity.User).Assembly;
    private static readonly Assembly Application = typeof(PanelForge.Application.Common.Interfaces.Persistence.IPanelForgeDbContext).Assembly;
    private static readonly Assembly Infrastructure = typeof(PanelForge.Infrastructure.Persistence.PanelForgeDbContext).Assembly;
    private static readonly Assembly AiContracts = typeof(PanelForge.AI.Contracts.CopilotRequest).Assembly;

    public static TheoryData<string, string[]> Rules => new()
    {
        { "PanelForge.Domain", ["PanelForge.Application", "PanelForge.Infrastructure", "PanelForge.API", "PanelForge.AI", "PanelForge.AI.Contracts"] },
        { "PanelForge.AI.Contracts", ["PanelForge.Domain", "PanelForge.Application", "PanelForge.Infrastructure", "PanelForge.API", "PanelForge.AI"] },
        { "PanelForge.Application", ["PanelForge.Infrastructure", "PanelForge.API", "PanelForge.AI"] },
        { "PanelForge.Infrastructure", ["PanelForge.API", "PanelForge.AI"] },
    };

    [Theory]
    [MemberData(nameof(Rules))]
    public void Layer_DoesNotReferenceForbiddenLayers(string layer, string[] forbidden)
    {
        var assembly = new[] { Domain, Application, Infrastructure, AiContracts }.Single(a => a.GetName().Name == layer);

        var references = assembly.GetReferencedAssemblies().Select(r => r.Name);

        references.Should().NotContain(forbidden, $"{layer} không được phụ thuộc tầng ngoài (Clean Architecture)");
    }

    // Đối chứng: tham chiếu hợp lệ phải đọc được, nếu không thì test trên xanh vô nghĩa.
    [Fact]
    public void ReferenceScan_SeesAllowedDependencies()
    {
        Infrastructure.GetReferencedAssemblies().Select(r => r.Name)
            .Should().Contain(["PanelForge.Domain", "PanelForge.Application"]);
    }
}
