using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PanelForge.Application.Features.Catalog;

/// <summary>
/// Lịch ra tập đã chuẩn hóa cho app độc giả (TASK-41).
/// </summary>
/// <param name="Days">Thứ trong tuần theo ISO-8601: 1 = Thứ Hai … 7 = Chủ nhật; rỗng khi không đọc được thứ từ lịch nhà phát hành nhập.</param>
/// <param name="Time">Giờ ra tập "HH:mm" theo <paramref name="TimeZone"/>; null khi lịch không ghi giờ.</param>
/// <param name="TimeZone">Múi giờ IANA của <paramref name="Time"/> (giờ Việt Nam, nơi studio nhập lịch).</param>
/// <param name="Text">Lịch nguyên văn nhà phát hành nhập, để hiển thị khi app cần câu chữ gốc.</param>
public sealed record PublicReleaseScheduleDto(
    IReadOnlyList<int> Days,
    string? Time,
    string TimeZone,
    string? Text);

/// <summary>
/// Đọc Series.ReleaseScheduleJson. Trường này là chữ tự do do studio nhập ("Hàng tuần vào Thứ 6", "T2–T6 20h",
/// "Every Friday 8pm") hoặc JSON {"days":[5],"time":"20:00"}; trả null khi chưa đặt lịch.
/// </summary>
public static class ReleaseScheduleParser
{
    public const string DefaultTimeZone = "Asia/Ho_Chi_Minh";

    private static readonly RegexOptions Opts = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;

    private static readonly Regex Daily = new(@"\b(hang ngay|moi ngay|daily|every ?day)\b", Opts);

    // Thứ tiếng Việt (đã bỏ dấu): "thu 2", "t2", "thu hai", "chu nhat", "cn".
    private static readonly Regex VietDay = new(
        @"\b(?:thu\s*(?<n>[2-7])|t(?<n>[2-7])|thu\s+(?<w>hai|ba|tu|nam|sau|bay)|(?<sun>chu\s*nhat|cn))\b", Opts);

    private static readonly Regex EnglishDay = new(
        @"\b(?<d>mon(?:day)?|tue(?:s(?:day)?)?|wed(?:nesday)?|thu(?:rs(?:day)?)?|fri(?:day)?|sat(?:urday)?|sun(?:day)?)\b", Opts);

    private static readonly Regex RangeJoiner = new(@"^\s*(?:-|–|—|~|den|toi|to|through|thru)\s*$", Opts);

    private static readonly Regex TimePattern = new(
        @"(?<!\d)(?<h>[01]?\d|2[0-3])\s*(?:(?::|h|gio|g)\s*(?<m>[0-5]\d)?|(?=\s*(?:am|pm)\b))\s*(?<ap>am|pm|sang|chieu|toi)?",
        Opts);

    public static PublicReleaseScheduleDto? Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw.Trim();

        if (text.StartsWith('{') && TryParseJson(text) is { } fromJson) return fromJson;

        var folded = Fold(text);
        return new PublicReleaseScheduleDto(ParseDays(folded), ParseTime(folded), DefaultTimeZone, text);
    }

    private static PublicReleaseScheduleDto? TryParseJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var days = new SortedSet<int>();
            if (TryGet(root, "days", out var daysEl) && daysEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in daysEl.EnumerateArray())
                {
                    if (d.ValueKind == JsonValueKind.Number && d.TryGetInt32(out var n) && n is >= 0 and <= 7)
                        days.Add(n == 0 ? 7 : n); // 0 = Chủ nhật kiểu JS
                    else if (d.ValueKind == JsonValueKind.String)
                        days.UnionWith(ParseDays(Fold(d.GetString() ?? "")));
                }
            }

            string? time = null;
            if (TryGet(root, "time", out var timeEl) && timeEl.ValueKind == JsonValueKind.String)
                time = ParseTime(Fold(timeEl.GetString() ?? ""));

            var zone = TryGet(root, "timezone", out var tzEl) && tzEl.ValueKind == JsonValueKind.String
                       && !string.IsNullOrWhiteSpace(tzEl.GetString())
                ? tzEl.GetString()!.Trim()
                : DefaultTimeZone;
            string? label = null;
            if (TryGet(root, "text", out var textEl) && textEl.ValueKind == JsonValueKind.String) label = textEl.GetString();

            return new PublicReleaseScheduleDto(days.ToList(), time, zone, label);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryGet(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var p in obj.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = p.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static IReadOnlyList<int> ParseDays(string folded)
    {
        if (Daily.IsMatch(folded)) return new[] { 1, 2, 3, 4, 5, 6, 7 };

        // Thứ tiếng Việt trước, xóa khỏi chuỗi để "thu" không bị đọc là Thursday.
        var hits = new List<(int Index, int End, int Day)>();
        var rest = VietDay.Replace(folded, m =>
        {
            hits.Add((m.Index, m.Index + m.Length, VietDayOf(m)));
            return new string(' ', m.Length);
        });
        foreach (Match m in EnglishDay.Matches(rest))
            hits.Add((m.Index, m.Index + m.Length, EnglishDayOf(m.Groups["d"].Value)));
        hits.Sort((a, b) => a.Index.CompareTo(b.Index));

        var days = new SortedSet<int>();
        for (var i = 0; i < hits.Count; i++)
        {
            days.Add(hits[i].Day);
            if (i + 1 < hits.Count && RangeJoiner.IsMatch(folded[hits[i].End..hits[i + 1].Index]))
            {
                // "T2 - T6", "Mon to Fri": lấy cả các ngày ở giữa (vòng qua Chủ nhật nếu cần).
                for (var d = hits[i].Day; d != hits[i + 1].Day; d = d % 7 + 1) days.Add(d);
            }
        }
        return days.ToList();
    }

    private static int VietDayOf(Match m)
    {
        if (m.Groups["sun"].Success) return 7;
        if (m.Groups["n"].Success) return int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture) - 1;
        return m.Groups["w"].Value.ToLowerInvariant() switch
        {
            "hai" => 1,
            "ba" => 2,
            "tu" => 3,
            "nam" => 4,
            "sau" => 5,
            _ => 6, // bay
        };
    }

    private static int EnglishDayOf(string token) => token.ToLowerInvariant()[..3] switch
    {
        "mon" => 1,
        "tue" => 2,
        "wed" => 3,
        "thu" => 4,
        "fri" => 5,
        "sat" => 6,
        _ => 7,
    };

    private static string? ParseTime(string folded)
    {
        var m = TimePattern.Match(folded);
        if (!m.Success) return null;
        var hour = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture);
        var minute = m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
        switch (m.Groups["ap"].Value.ToLowerInvariant())
        {
            case "pm" or "chieu" or "toi" when hour < 12:
                hour += 12;
                break;
            case "am" or "sang" when hour == 12:
                hour = 0;
                break;
        }
        return $"{hour:00}:{minute:00}";
    }

    /// <summary>Chữ thường, bỏ dấu tiếng Việt (đ → d) để so khớp.</summary>
    private static string Fold(string s)
    {
        var decomposed = s.ToLowerInvariant().Replace('đ', 'd').Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
