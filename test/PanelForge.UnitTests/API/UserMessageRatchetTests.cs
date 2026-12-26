using System.Text.RegularExpressions;
using FluentAssertions;

namespace PanelForge.UnitTests.API;

/// <summary>Câu lỗi hiện thẳng cho người dùng nên không được chứa mã nội bộ, số phiên bản kỹ thuật hay ID.</summary>
public class UserMessageRatchetTests
{
    private static readonly Regex Literal = new("\"(?:[^\"\\\\]|\\\\.)*\"");
    private static readonly Regex Internal = new(@"\bBR-\d|\bGate [12]\b|\bQ\d{1,2}\b|(expected|actual)=|\{[\w.!?]*Id(\.\w+)?\}");
    private static readonly Regex UserFacing = new(@"(Fail|Failure|Exception)(<[^(]*>)?\(|ResultErrorCodes\.");
    private static readonly Regex OpensMessage = new(@"(Fail|Failure|Exception)(<[^(]*>)?\(\s*$");

    [Theory]
    [InlineData("BR-06: không được sửa", true)]
    [InlineData("Chưa qua Gate 1", true)]
    [InlineData("Trang {command.PageId} đã khoá", true)]
    [InlineData("Đã đổi (expected={x})", true)]
    [InlineData("Chương vừa được người khác cập nhật.", false)]
    public void Pattern_FlagsInternalCodes(string text, bool flagged) => Internal.IsMatch(text).Should().Be(flagged);

    [Fact]
    public void ErrorMessages_DoNotLeakInternalCodesOrIds()
    {
        var src = SourceRoot();
        var leaks = new[] { "PanelForge.Application", "PanelForge.API", "PanelForge.Domain" }
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(src, p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(f =>
            {
                var lines = File.ReadAllLines(f);
                return lines.Select((line, i) => (File: Path.GetFileName(f), Line: i + 1, Text: line, Previous: i > 0 ? lines[i - 1] : ""));
            })
            .Where(l => !l.Text.TrimStart().StartsWith('/') && (UserFacing.IsMatch(l.Text) || OpensMessage.IsMatch(l.Previous))
                && Literal.Matches(l.Text).Any(m => Internal.IsMatch(m.Value)))
            .Select(l => $"{l.File}:{l.Line} {l.Text.Trim()}")
            .ToList();

        leaks.Should().BeEmpty();
    }

    private static string SourceRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "PanelForge.API"))) return Path.Combine(dir.FullName, "src");
        throw new DirectoryNotFoundException("src");
    }
}
