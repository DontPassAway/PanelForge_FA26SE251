using System.Text;
using System.Text.Json;
using PanelForge.AI.Contracts;

namespace PanelForge.AI.Validators;

/// <summary>Bóc JSON từ text của model (chịu được ```json fence / văn bản thừa) rồi parse. Không tin cấu trúc: lỗi → thông điệp cho lần sửa.</summary>
public static class OutputParser
{
    public static T? Parse<T>(string? text, out string? error) where T : class
    {
        error = null;
        var json = ExtractObject(text);
        if (json is null) { error = "Không tìm thấy đối tượng JSON trong output."; return null; }
        try
        {
            var value = JsonSerializer.Deserialize<T>(Repair(json), AiJson.Options);
            if (value is null) error = "JSON rỗng.";
            return value;
        }
        catch (JsonException ex)
        {
            error = $"JSON không hợp lệ: {ex.Message}";
            return null;
        }
    }

    /// <summary>true nếu có property tên <paramref name="name"/> ở bất kỳ cấp nào (dùng chặn trường lettering do Storyboard tự tạo).</summary>
    public static bool HasProperty(string? text, string name)
    {
        var json = ExtractObject(text);
        if (json is null) return false;
        try { using var doc = JsonDocument.Parse(Repair(json)); return Walk(doc.RootElement, name); }
        catch (JsonException) { return false; }
    }

    private static bool Walk(JsonElement e, string name) => e.ValueKind switch
    {
        JsonValueKind.Object => e.EnumerateObject().Any(p =>
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) || Walk(p.Value, name)),
        JsonValueKind.Array => e.EnumerateArray().Any(x => Walk(x, name)),
        _ => false
    };

    /// <summary>
    /// Bỏ dấu đóng ngoặc thừa ("}]}],\"summary\"") mà model nhỏ hay sinh. Chỉ đụng tới JSON đang hỏng và chỉ bỏ dấu } hoặc ]
    /// nằm ngoài chuỗi; không đoán giá trị, không thêm phần thiếu. Sửa không được thì trả nguyên bản để báo đúng lỗi gốc.
    /// </summary>
    private static string Repair(string json)
    {
        if (IsValid(json)) return json;
        var sb = new StringBuilder(json.Length);
        var open = new Stack<char>();
        var inString = false;
        for (var i = 0; i < json.Length; i++)
        {
            var c = json[i];
            if (inString)
            {
                sb.Append(c);
                if (c == '\\' && i + 1 < json.Length) sb.Append(json[++i]);
                else if (c == '"') inString = false;
                continue;
            }
            if (c == '"') inString = true;
            else if (c is '{' or '[') open.Push(c);
            else if (c is '}' or ']')
            {
                var matches = open.TryPeek(out var top) && top == (c == '}' ? '{' : '[');
                // Đóng đối tượng gốc khi phía sau vẫn còn nội dung cũng là dấu thừa
                if (!matches || (open.Count == 1 && i < json.Length - 1)) continue;
                open.Pop();
            }
            sb.Append(c);
        }
        var repaired = sb.ToString();
        return IsValid(repaired) ? repaired : json;
    }

    private static bool IsValid(string json)
    {
        try { using var _ = JsonDocument.Parse(json); return true; }
        catch (JsonException) { return false; }
    }

    internal static string? ExtractObject(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        return start >= 0 && end > start ? text[start..(end + 1)] : null;
    }
}