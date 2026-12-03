using Microsoft.EntityFrameworkCore;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Seeders;

/// <summary>
/// Kho SFX khởi đầu (plan 14 §3.0): đội tự soạn, mỗi mục một cách viết vi và en. Thêm mục còn thiếu theo khoá,
/// không đụng mục Admin đã sửa.
/// </summary>
internal static class SfxLibrarySeeder
{
    private const string Bold = "Bangers";
    private const string Hand = "Patrick Hand";

    private sealed record Seed(
        string Key, SfxCategory Category, int Intensity, string Note,
        string Vi, string ViMeaning, string En, string EnMeaning,
        SfxSizeLevel Size, string Font = Bold);

    private static readonly Seed[] Entries =
    [
        // Va chạm
        new("punch", SfxCategory.Impact, 3, "Đấm trúng người", "BỤP", "đấm trúng", "POW", "punch lands", SfxSizeLevel.L),
        new("kick", SfxCategory.Impact, 3, "Đá mạnh", "BỐP", "đá trúng", "WHAM", "kick lands", SfxSizeLevel.L),
        new("slap", SfxCategory.Impact, 2, "Tát", "CHÁT", "cái tát", "SMACK", "slap", SfxSizeLevel.M),
        new("thud", SfxCategory.Impact, 2, "Vật nặng rơi xuống đất", "HUỴCH", "rơi nặng", "THUD", "heavy fall", SfxSizeLevel.M),
        new("crash", SfxCategory.Impact, 3, "Đổ vỡ, xe tông", "RẦM", "va đập lớn", "CRASH", "crash", SfxSizeLevel.XL),
        new("glass-break", SfxCategory.Impact, 2, "Kính vỡ", "XOẢNG", "kính vỡ", "SHATTER", "glass breaking", SfxSizeLevel.L),
        new("knock", SfxCategory.Impact, 1, "Gõ cửa", "CỐC CỐC", "gõ cửa", "KNOCK KNOCK", "knocking", SfxSizeLevel.S, Hand),
        new("sword-clash", SfxCategory.Impact, 3, "Kiếm chạm kiếm", "KENG", "kim loại va nhau", "CLANG", "blades clash", SfxSizeLevel.L),
        new("stab", SfxCategory.Impact, 2, "Đâm xuyên", "PHẬP", "đâm vào", "STAB", "piercing", SfxSizeLevel.M),
        // Nổ
        new("explosion", SfxCategory.Explosion, 3, "Vụ nổ lớn", "ẦM", "nổ lớn", "BOOM", "explosion", SfxSizeLevel.XL),
        new("blast", SfxCategory.Explosion, 3, "Nổ chát chúa", "ĐÙNG", "nổ đanh", "KABOOM", "big blast", SfxSizeLevel.XL),
        new("gunshot", SfxCategory.Explosion, 2, "Súng bắn", "ĐOÀNG", "tiếng súng", "BANG", "gunshot", SfxSizeLevel.L),
        new("pop", SfxCategory.Explosion, 1, "Bóng bay, nút chai", "BỤC", "nổ nhỏ", "POP", "small pop", SfxSizeLevel.S),
        // Chuyển động
        new("whoosh", SfxCategory.Motion, 2, "Lao vút qua", "VÙ", "lao nhanh", "WHOOSH", "rushing past", SfxSizeLevel.M),
        new("swish", SfxCategory.Motion, 2, "Vung tay, vung kiếm hụt", "VÚT", "vung nhanh", "SWISH", "swing", SfxSizeLevel.M),
        new("dash", SfxCategory.Motion, 2, "Chạy vụt đi", "VỤT", "phóng đi", "ZOOM", "dash away", SfxSizeLevel.M),
        new("footsteps", SfxCategory.Motion, 1, "Bước chân", "CỘP CỘP", "bước chân", "STEP STEP", "footsteps", SfxSizeLevel.S, Hand),
        new("rustle", SfxCategory.Motion, 1, "Lá, vải sột soạt", "SỘT SOẠT", "sột soạt", "RUSTLE", "rustling", SfxSizeLevel.S, Hand),
        new("jump", SfxCategory.Motion, 2, "Bật nhảy", "PHỐC", "bật lên", "BOING", "jump", SfxSizeLevel.M),
        new("splash", SfxCategory.Motion, 2, "Rơi xuống nước", "TÕM", "rơi xuống nước", "SPLASH", "splash", SfxSizeLevel.M),
        // Máy móc
        new("door-slam", SfxCategory.Mechanical, 2, "Đóng sập cửa", "SẦM", "đóng sập", "SLAM", "door slam", SfxSizeLevel.L),
        new("door-creak", SfxCategory.Mechanical, 1, "Cửa kẽo kẹt", "KẼO KẸT", "kẽo kẹt", "CREAK", "creak", SfxSizeLevel.S, Hand),
        new("click", SfxCategory.Mechanical, 1, "Công tắc, khoá", "TÁCH", "bấm", "CLICK", "click", SfxSizeLevel.S),
        new("phone-ring", SfxCategory.Mechanical, 1, "Điện thoại reo", "REN REN", "chuông reo", "RING RING", "phone ringing", SfxSizeLevel.M),
        new("engine", SfxCategory.Mechanical, 2, "Động cơ gầm", "BRỪM", "động cơ", "VROOM", "engine roar", SfxSizeLevel.L),
        new("brake", SfxCategory.Mechanical, 2, "Phanh gấp", "KÍTTT", "phanh gấp", "SCREECH", "brakes", SfxSizeLevel.L),
        new("clock", SfxCategory.Mechanical, 1, "Đồng hồ chạy", "TÍCH TẮC", "đồng hồ", "TICK TOCK", "clock ticking", SfxSizeLevel.S, Hand),
        // Thiên nhiên
        new("thunder", SfxCategory.Nature, 3, "Sấm sét", "ĐÌNH ĐOÀNG", "sấm", "KRAKOOM", "thunder", SfxSizeLevel.XL),
        new("rain", SfxCategory.Nature, 1, "Mưa rơi", "LỘP BỘP", "mưa rơi", "PITTER PATTER", "rain", SfxSizeLevel.S, Hand),
        new("wind", SfxCategory.Nature, 1, "Gió thổi", "VI VU", "gió thổi", "WHOOO", "wind", SfxSizeLevel.M, Hand),
        new("fire", SfxCategory.Nature, 2, "Lửa cháy", "PHỪNG", "lửa bùng", "FWOOSH", "flames", SfxSizeLevel.L),
        new("crackle", SfxCategory.Nature, 1, "Củi nổ lách tách", "LÁCH TÁCH", "lách tách", "CRACKLE", "crackling", SfxSizeLevel.S, Hand),
        // Cơ thể
        new("heartbeat", SfxCategory.Body, 2, "Tim đập mạnh", "THÌNH THỊCH", "tim đập", "BA-DUMP", "heartbeat", SfxSizeLevel.M),
        new("gulp", SfxCategory.Body, 1, "Nuốt nước bọt", "ỰC", "nuốt", "GULP", "gulp", SfxSizeLevel.S, Hand),
        new("sigh", SfxCategory.Body, 1, "Thở dài", "HAIZZ", "thở dài", "SIGH", "sigh", SfxSizeLevel.S, Hand),
        new("pant", SfxCategory.Body, 1, "Thở dốc", "HỘC HỘC", "thở dốc", "PANT PANT", "panting", SfxSizeLevel.S, Hand),
        new("sneeze", SfxCategory.Body, 1, "Hắt hơi", "HẮT XÌ", "hắt hơi", "ACHOO", "sneeze", SfxSizeLevel.M, Hand),
        new("stomach-growl", SfxCategory.Body, 1, "Bụng réo", "ỌT ỌT", "bụng đói", "GRUMBLE", "stomach growling", SfxSizeLevel.S, Hand),
        // Cảm xúc
        new("shock", SfxCategory.Emotion, 2, "Giật mình", "GIẬT MÌNH", "giật mình", "GASP", "shock", SfxSizeLevel.M),
        new("tension", SfxCategory.Emotion, 2, "Không khí căng thẳng", "ĐOÀNG ĐOÀNG", "căng thẳng", "RUMBLE", "menacing tension", SfxSizeLevel.L),
        new("blush", SfxCategory.Emotion, 1, "Đỏ mặt ngượng", "ỬNG", "đỏ mặt", "BLUSH", "blushing", SfxSizeLevel.S, Hand),
        new("sparkle", SfxCategory.Emotion, 1, "Lấp lánh, mắt sáng", "LẤP LÁNH", "lấp lánh", "SPARKLE", "sparkle", SfxSizeLevel.S, Hand),
        // Im lặng
        new("silence", SfxCategory.Silence, 1, "Im lặng ngượng ngùng", "...", "im lặng", "...", "silence", SfxSizeLevel.M, Hand),
        new("stare", SfxCategory.Silence, 1, "Nhìn chằm chằm", "NHÌN CHẰM CHẰM", "nhìn chằm chằm", "STARE", "staring", SfxSizeLevel.S, Hand),
        new("freeze", SfxCategory.Silence, 1, "Đứng hình", "ĐỨNG HÌNH", "đứng hình", "FREEZE", "frozen in place", SfxSizeLevel.M, Hand),
        // Giọng
        new("scream", SfxCategory.Voice, 3, "Hét lên", "AAA", "hét", "AAAH", "scream", SfxSizeLevel.XL),
        new("laugh", SfxCategory.Voice, 1, "Cười lớn", "HA HA", "cười", "HA HA", "laughter", SfxSizeLevel.M, Hand),
        new("giggle", SfxCategory.Voice, 1, "Cười khúc khích", "HÍ HÍ", "khúc khích", "HEE HEE", "giggle", SfxSizeLevel.S, Hand),
        new("roar", SfxCategory.Voice, 3, "Gầm như thú", "GÀO", "gầm", "ROAR", "roar", SfxSizeLevel.XL),
        new("cry", SfxCategory.Voice, 2, "Khóc oà", "HU HU", "khóc", "WAAAH", "crying", SfxSizeLevel.M, Hand),
        // Hài
        new("boing", SfxCategory.Comedic, 1, "Nảy tưng tưng", "TƯNG", "nảy", "BOING", "bounce", SfxSizeLevel.M, Hand),
        new("facepalm", SfxCategory.Comedic, 1, "Vỗ trán", "BỘP", "vỗ trán", "FACEPALM", "facepalm", SfxSizeLevel.S, Hand),
        new("ta-da", SfxCategory.Comedic, 1, "Xuất hiện hoành tráng", "TÈN TEN", "xuất hiện", "TA-DA", "grand entrance", SfxSizeLevel.M),
        new("sweat-drop", SfxCategory.Comedic, 1, "Giọt mồ hôi bối rối", "TOÁT", "bối rối", "SWEAT", "awkward sweat", SfxSizeLevel.S, Hand),
    ];

    public static async Task SeedAsync(PanelForgeDbContext dbContext, CancellationToken ct)
    {
        var existing = await dbContext.SfxEntries.IgnoreQueryFilters().Select(e => e.Key).ToListAsync(ct);
        foreach (var s in Entries.Where(s => !existing.Contains(s.Key)))
        {
            dbContext.SfxEntries.Add(SfxEntry.Create(s.Key, s.Category, s.Intensity, s.Note,
            [
                new SfxVariantInput(ContentLanguages.Vietnamese, s.Vi, null, s.ViMeaning, true, s.Font, s.Size),
                new SfxVariantInput(ContentLanguages.English, s.En, null, s.EnMeaning, true, s.Font, s.Size),
            ]));
        }
    }
}
