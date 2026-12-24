using Xunit;

namespace PanelForge.UnitTests.Integration;

/// <summary>
/// Mỗi lớp tự tạo database và chạy toàn bộ migration trong một transaction; nhiều lớp chạy cùng lúc làm Postgres
/// hết bảng khóa (53200: out of shared memory). Gom chung một collection để chúng chạy lần lượt.
/// </summary>
[CollectionDefinition(Name)]
public sealed class PostgresCollection
{
    public const string Name = "Integration.Postgres";
}
