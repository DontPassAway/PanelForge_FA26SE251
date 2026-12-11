# Catalog Ranking API — hợp đồng cho FE (`/catalog?tab=ranking`)

TASK-35. Tất cả endpoint dưới đây **công khai (anonymous)**, chỉ đọc, chỉ trả dữ liệu đã phát hành. Không có dữ liệu giả:
mọi con số đếm từ bảng sự kiện `chapter_views`. Khi không đủ dữ liệu, API nói rõ (xem §7) thay vì trả 0.

Base: `/api/catalog`. JSON camelCase. Mốc thời gian là UTC ISO-8601 (`...Z`).

## 1. Nguồn dữ liệu và quy tắc tính

| Khái niệm | Định nghĩa |
|---|---|
| Lượt đọc (`views`) | Một dòng `chapter_views`. Ghi khi Reader mở chương (`POST /chapters/{id}/views`). Cùng người xem + cùng chương trong 30 phút chỉ tính 1 lần. Người xem = `u:{userId}` nếu đăng nhập, `a:{sha256(ip)}` nếu khách (không lưu IP thô). |
| Chương công khai | `status = HandedOffAndPublished`, `publishedAt <= now`, chưa xoá mềm, Series chưa xoá mềm. Nháp, chương hẹn giờ chưa tới, Archived, đã xoá → không tính, không hiện. |
| Lịch sử | Bắt đầu từ lượt đọc đầu tiên được ghi nhận (`historyStartsAt`). Không backfill. |
| Múi giờ kỳ | `Asia/Ho_Chi_Minh` (UTC+7), tuần bắt đầu thứ Hai. Kỳ là khoảng nửa mở `[periodStart, periodEnd)` theo lịch, lưu/so sánh ở UTC. |
| Kỳ | `day` = hôm nay (giờ VN), `week` = tuần này, `month` = tháng này, `all` = toàn bộ. Kỳ hiện tại đang chạy dở (tính tới `generatedAt`). |
| Xếp hạng | Lọc (chương công khai, thể loại) → gom nhóm trên DB → sắp xếp toàn bộ → gán hạng 1..N → **phân trang sau cùng**. Chỉ mục có ≥ 1 lượt đọc trong kỳ mới được xếp hạng. |
| Hoà điểm | Series: lượt đọc ↓, tên (không phân biệt hoa thường) ↑, id ↑. Chương: lượt đọc ↓, tên Series ↑, số chương ↑, id ↑. Hạng luôn liên tiếp, không trùng → ổn định giữa các trang. |

## 2. `GET /api/catalog/rankings`

| Query | Kiểu | Mặc định | Ghi chú |
|---|---|---|---|
| `rankingType` | `series` \| `chapter` | `series` | không phân biệt hoa thường |
| `period` | `day` \| `week` \| `month` \| `all` | `week` | |
| `metric` | `views` | `views` | `likes`, `follows`, `ratings` → 400 `METRIC_UNSUPPORTED` |
| `genre` (alias `genreId`) | string | — | so khớp chính xác với `id` từ `GET /genres`. Không khớp → danh sách rỗng (200) |
| `pageIndex` (alias `page`) | int ≥ 1 | 1 | < 1 → 400 |
| `pageSize` | int ≥ 1 | 20 | > 50 bị cắt về 50; < 1 → 400 |

Response `RankingPageDto` (cùng các trường của `PagedResult` + metadata):

```jsonc
{
  "items": [RankingEntryDto],
  "totalCount": 4,          // tổng số mục được xếp hạng trong toàn phạm vi lọc
  "pageIndex": 1, "pageSize": 20, "totalPages": 1,
  "rankingType": "series", "period": "week", "metric": "views",
  "genre": null,            // genre đã áp dụng (null = không lọc)
  "periodStart": "2026-12-06T17:00:00Z", "periodEnd": "2026-12-13T17:00:00Z",          // null khi all
  "previousPeriodStart": "2026-11-29T17:00:00Z", "previousPeriodEnd": "2026-12-06T17:00:00Z", // null khi all
  "movementAvailable": true,
  "movementUnavailableReason": null, // "ALL_TIME_NO_SNAPSHOT" | "INSUFFICIENT_HISTORY"
  "historyStartsAt": "2026-11-13T02:45:55Z", // null = chưa có lượt đọc nào
  "timeZone": "Asia/Ho_Chi_Minh",
  "generatedAt": "2026-12-10T07:30:00Z"
}
```

`RankingEntryDto`:

| Trường | Kiểu | Null? | Ghi chú |
|---|---|---|---|
| `entryType` | `"series"` \| `"chapter"` | | |
| `rank` | int | | 1..N trên toàn phạm vi |
| `metric` | string | | `"views"` |
| `metricValue` | long | | = `readCount` khi metric là views |
| `readCount` | long | | lượt đọc trong kỳ (luôn ≥ 1) |
| `movement` | `{ state, previousRank, delta }` | | xem §6 |
| `seriesId` | uuid | | route: `/series/{seriesId}` |
| `seriesTitle` | string | | tiêu đề gốc |
| `seriesCoverUrl` | string | **có** | null = Series chưa có bìa → FE dùng placeholder |
| `studioName` | string | | tác giả/Studio (catalog hiện dùng tên Studio) |
| `genres` | string[] | | hiện luôn 1 phần tử (Series có 1 thể loại) |
| `publicationStatus` | `"ONGOING"` \| `"COMPLETED"` | | |
| `latestChapter` | `{ chapterId, chapterNumber, title, publishedAt }` | **có** | chỉ có ở `entryType = series` (chương công khai mới nhất) |
| `chapterId` | uuid | **có** | chỉ ở `entryType = chapter`; route đọc chương |
| `chapterNumber` | decimal | **có** | chỉ ở chapter |
| `chapterTitle` | string | **có** | null nếu chương không đặt tên |
| `chapterCoverUrl` | string | **có** | null = chương chưa có bìa (có thể fallback `seriesCoverUrl`) |
| `chapterPublishedAt` | datetime | **có** | chỉ ở chapter |

## 3. `GET /api/catalog/rankings/top`

Top N **cùng logic và cùng giá trị** với trang 1 của `/rankings`. Query: `rankingType`, `period`, `metric`, `genre`/`genreId`,
`limit` (mặc định 3, tối đa 10, < 1 → 400). Response: `RankingPageDto`. Có ít hơn 3 mục → trả ít hơn (không độn).

## 4. `GET /api/catalog/rankings/overview`

Query: `period`, `metric`, `genre`/`genreId`. Số liệu của **toàn phạm vi lọc**, không phải của trang đang xem.

```jsonc
{
  "period": "week", "metric": "views", "genre": null,
  "isPlatformWide": true,      // false khi có genre → không được ghi là "toàn nền tảng"
  "periodStart": "...", "periodEnd": "...", "timeZone": "Asia/Ho_Chi_Minh",
  "totalReads": 17,            // tổng lượt đọc trong kỳ
  "eligibleSeriesCount": 7,    // Series có ≥ 1 chương công khai (trong phạm vi lọc)
  "eligibleChapterCount": 26,
  "rankedSeriesCount": 2,      // có ≥ 1 lượt đọc trong kỳ
  "rankedChapterCount": 6,
  "seriesMovingUpCount": 1,    // null khi movement không khả dụng
  "seriesNewCount": 0,         // null khi movement không khả dụng
  "chapterMovingUpCount": 3,   // null khi movement không khả dụng
  "chapterNewCount": 2,        // null khi movement không khả dụng
  "movementAvailable": true, "movementUnavailableReason": null,
  "historyStartsAt": "...", "generatedAt": "..."
}
```

## 5. `GET /api/catalog/rankings/trending`

Query: `limit` (mặc định 10, tối đa 50), `genre`/`genreId`. Chỉ Series công khai, mỗi Series một dòng.

Công thức (cửa sổ trượt, không theo lịch):
- `currentReads` = lượt đọc trong `[now − 7d, now)`; `previousReads` = trong `[now − 14d, now − 7d)`.
- `growth = currentReads − previousReads`.
- `growthPercent = round(growth / previousReads × 100, 1)` **chỉ khi `previousReads > 0`**, ngược lại `null` và `zeroBaseline = true`.
- Điều kiện vào danh sách: `currentReads ≥ 3` (`minCurrentReads`, chống 0→1 thành "tăng vô hạn") **và** `growth > 0`.
- Thứ tự: `growth` ↓, `currentReads` ↓, tên ↑, id ↑.
- Lịch sử chưa phủ đủ 14 ngày (`historyStartsAt > now − 14d`) → `available = false`, `unavailableReason = "INSUFFICIENT_HISTORY"`, `items = []`.

```jsonc
{
  "available": true, "unavailableReason": null,
  "currentWindowStart": "...", "currentWindowEnd": "...", "previousWindowStart": "...", "previousWindowEnd": "...",
  "minCurrentReads": 3, "genre": null, "historyStartsAt": "...",
  "items": [{
    "rank": 1, "seriesId": "uuid", "seriesTitle": "...", "seriesCoverUrl": null, "studioName": "...",
    "genres": ["..."], "publicationStatus": "ONGOING", "latestChapter": { ... } /* nullable */,
    "currentReads": 16, "previousReads": 3, "growth": 13, "growthPercent": 433.3, "zeroBaseline": false
  }]
}
```

## 6. Movement

`movement.state`:

| State | Khi nào | `previousRank` | `delta` |
|---|---|---|---|
| `UP` | hạng kỳ trước > hạng hiện tại | int | > 0 |
| `DOWN` | hạng kỳ trước < hạng hiện tại | int | < 0 |
| `UNCHANGED` | bằng nhau | int | 0 |
| `NEW` | kỳ trước hợp lệ nhưng mục này không có lượt đọc nào (không có hạng) | null | null |
| `UNAVAILABLE` | không so sánh được: `all`, hoặc kỳ trước chưa phủ đủ lịch sử | null | null |

- `delta = previousRank − currentRank`.
- Kỳ trước tương đương = ngày/tuần/tháng lịch liền trước, **cùng** `rankingType`, `metric`, `genre`.
- Kỳ trước hợp lệ khi `historyStartsAt <= previousPeriodStart`. Ngược lại toàn bộ mục là `UNAVAILABLE` và
  `movementUnavailableReason = "INSUFFICIENT_HISTORY"`. `all` luôn `UNAVAILABLE` (`ALL_TIME_NO_SNAPSHOT`, chưa có snapshot).
- `UNAVAILABLE` **không bao giờ** là `delta = 0`.
- So sánh kỳ hiện tại (đang chạy dở) với kỳ trước (trọn vẹn) theo hạng, không theo số lượt.

## 7. Phân biệt các trạng thái ở FE

| Trường hợp | Nhận biết |
|---|---|
| **Zero** (có, bằng 0) | Chỉ có ở `previousReads = 0` (trending, kèm `zeroBaseline = true`) và các số đếm của overview (`totalReads: 0`, `rankedSeriesCount: 0`…). Mục xếp hạng luôn có `readCount ≥ 1`. |
| **Missing** (thuộc tính không có giá trị) | Trường nullable là `null`: `seriesCoverUrl`, `chapterCoverUrl`, `chapterTitle`, `latestChapter`. |
| **Unsupported** | 400 `code = "METRIC_UNSUPPORTED"`; danh sách metric ở `/rankings/capabilities` (`supported: false` + `reason`). |
| **Empty** | 200, `items: []`, `totalCount: 0` (kỳ chưa ai đọc, thể loại không tồn tại, trang vượt quá). |
| **Unavailable** | `movementAvailable: false` + `movementUnavailableReason`; `movement.state = "UNAVAILABLE"`; overview `*MovingUpCount`/`*NewCount = null`; trending `available: false`. |

## 8. Endpoint phụ

### `GET /api/catalog/rankings/capabilities`
```jsonc
{
  "rankingTypes": ["series","chapter"], "periods": ["day","week","month","all"],
  "defaultRankingType": "series", "defaultPeriod": "week", "defaultMetric": "views",
  "metrics": [
    { "metric": "views", "supported": true, "reason": null },
    { "metric": "likes", "supported": false, "reason": "..." },
    { "metric": "follows", "supported": false, "reason": "..." },
    { "metric": "ratings", "supported": false, "reason": "..." }
  ],
  "timeZone": "Asia/Ho_Chi_Minh", "weekStartsOn": "MONDAY",
  "defaultPageSize": 20, "maxPageSize": 50, "maxTopLimit": 10,
  "allTimeMovementSupported": false, "trendingWindowDays": 7, "trendingMinCurrentReads": 3,
  "historyStartsAt": "2026-11-13T02:45:55Z", "genreFilterParameter": "genre"
}
```

### `GET /api/catalog/recently-released`
Query: `limit` (mặc định 20, tối đa 50), `genre`/`genreId`. Mỗi Series **một** dòng, kèm chương công khai mới nhất theo
`Chapter.PublishedAt` (mốc phát hành thật, không phải giờ sửa nháp; chương hẹn giờ chưa tới không tính). Thứ tự `publishedAt` ↓.

```jsonc
[{ "seriesId": "uuid", "seriesTitle": "...", "seriesCoverUrl": null, "studioName": "...", "genres": ["..."],
   "publicationStatus": "ONGOING",
   "latestChapter": { "chapterId": "uuid", "chapterNumber": 7, "title": "...", "publishedAt": "..." },
   "latestChapterCoverUrl": null }]
```

### `GET /api/catalog/genres`
Thể loại đang có ít nhất một Series công khai. Chưa có bảng thể loại riêng: `id` = tên thể loại lưu trên Series, dùng nguyên
văn cho tham số `genre`.

```jsonc
[{ "id": "Fantasy", "name": "Fantasy", "seriesCount": 1 }]
```

## 9. Lỗi

400 cùng dạng với `GET /api/catalog/series`:

```json
{ "error": "period 'year' không hợp lệ. Giá trị hợp lệ: day, week, month, all.", "code": "VALIDATION_FAILED" }
```

| code | Khi nào |
|---|---|
| `VALIDATION_FAILED` | `rankingType`/`period`/`metric` không nhận ra, `pageIndex < 1`, `pageSize < 1`, `limit < 1` |
| `METRIC_UNSUPPORTED` | `metric` là `likes`, `follows`, `ratings` |

`POST /api/catalog/chapters/{id}/views` giờ có rate limit 60 request/phút/IP → 429 (FE gọi kiểu fire-and-forget, bỏ qua 429).

## 10. Chưa hỗ trợ / giới hạn

- Likes: không có hệ thống like (Yêu thích là danh sách cá nhân, không phải like).
- Follows: chỉ có trạng thái Theo dõi hiện tại, không có lịch sử sự kiện theo kỳ → không xếp hạng theo follow.
- Ratings: điểm có thể sửa/xoá, không có lịch sử theo kỳ → chưa dùng để xếp hạng.
- Movement cho `all`: chưa có snapshot.
- Tiêu đề/bìa trả theo bản gốc (chưa nhận `lang`).
- Không có cache ở server (API chưa có cache dùng chung); mỗi request tính lại từ DB.
- Chống trùng lượt xem đồng thời dùng khoá trong tiến trình — đúng khi chạy một instance API.

## 11. Tương thích

Không đổi endpoint cũ. `GET /api/catalog/series` vẫn trả `viewCount`, `viewsLast1Day/7Days/30Days` (cửa sổ trượt) như trước;
bảng xếp hạng mới dùng kỳ lịch nên số có thể khác các trường này — FE trang Ranking nên dùng `/rankings`.
