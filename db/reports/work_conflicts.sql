-- Plan 41 §4 bước 4: người vừa giữ việc sản xuất (Vẽ/Chữ/Dịch) vừa có dấu Duyệt trong cùng Series.
-- Chạy TRƯỚC migration AddSeriesWorkSlots (đọc series_members và lịch sử giao việc), chỉ SELECT.
-- Sau M1 những người này giữ cả hai loại dòng; họ không nhận thêm Vẽ/Chữ/Dịch lẫn Duyệt cho tới khi Producer xử lý tay.
WITH work AS (
    SELECT series_id, user_id,
           CASE role WHEN 'Artist' THEN 'Artwork' WHEN 'Letterer' THEN 'Lettering' WHEN 'Editor' THEN 'Review' END AS work_type
    FROM series_members WHERE is_deleted = false AND role IN ('Artist', 'Letterer', 'Editor')
    UNION
    SELECT series_id, assignee_user_id,
           CASE assigned_role WHEN 'Artist' THEN 'Artwork' WHEN 'Letterer' THEN 'Lettering' WHEN 'Editor' THEN 'Review' END
    FROM stage_task_lots WHERE is_deleted = false AND assigned_role IN ('Artist', 'Letterer', 'Editor')
    UNION
    SELECT series_id, reviewer_user_id, 'Review' FROM stage_tasks WHERE reviewer_user_id IS NOT NULL AND is_deleted = false
    UNION
    SELECT c.series_id, e.assignee_user_id, 'Translation'
    FROM chapter_editions e JOIN chapters c ON c.id = e.chapter_id
    WHERE e.is_deleted = false AND e.assignee_user_id IS NOT NULL AND e.opened_at IS NOT NULL AND e.status IN ('Draft', 'InReview')
)
SELECT s.title AS series, u.full_name, u.email, string_agg(DISTINCT w.work_type, ', ' ORDER BY w.work_type) AS work_types
FROM work w
JOIN series s ON s.id = w.series_id
JOIN users u ON u.id = w.user_id
GROUP BY s.title, u.full_name, u.email
HAVING bool_or(w.work_type = 'Review') AND bool_or(w.work_type IN ('Artwork', 'Lettering', 'Translation'))
ORDER BY s.title, u.full_name;
