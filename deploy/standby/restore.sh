#!/usr/bin/env bash
# Lấy bản backup mới nhất từ R2 (do deploy/staging/backup-offsite.sh đẩy lên) và khôi phục DB vào host dự phòng.
# Chạy trên máy bất kỳ có Docker + bash (Linux, WSL, Git Bash có Docker Desktop). Không cần VM Azure còn sống.
#
#   export R2_ACCOUNT_ID=... R2_ACCESS_KEY_ID=... R2_SECRET_ACCESS_KEY=...   # token đọc bucket backup
#   ./restore.sh fetch                     # tải dump + khoá Data Protection mới nhất vào ./restore-<UTC>/
#   ./restore.sh db 'postgres://...'       # fetch rồi pg_restore vào DB đích (External URL của Render)
#
# Bucket: R2_BACKUP_BUCKET (mặc định panelforge-backup). Có dữ liệu thật: xoá thư mục restore-* khi xong.
set -euo pipefail
cmd="${1:-}"
: "${R2_ACCOUNT_ID:?thiếu R2_ACCOUNT_ID}" "${R2_ACCESS_KEY_ID:?thiếu R2_ACCESS_KEY_ID}" "${R2_SECRET_ACCESS_KEY:?thiếu R2_SECRET_ACCESS_KEY}"
BUCKET="${R2_BACKUP_BUCKET:-panelforge-backup}"
RCLONE_IMAGE=rclone/rclone:1.68.2
PG_IMAGE=postgres:17-alpine

case "$cmd" in
  fetch | db) ;;
  *) echo "Dùng: $0 fetch | $0 db '<postgres url>'" >&2; exit 2 ;;
esac
if [ "$cmd" = db ] && [ -z "${2:-}" ]; then echo "Thiếu URL DB đích" >&2; exit 2; fi

out="$PWD/restore-$(date -u +%Y%m%dT%H%M%SZ)"
mkdir -p "$out"
chmod 700 "$out"

rclone() {
  docker run --rm \
    -e RCLONE_CONFIG_R2_TYPE=s3 \
    -e RCLONE_CONFIG_R2_PROVIDER=Cloudflare \
    -e RCLONE_CONFIG_R2_ACCESS_KEY_ID="$R2_ACCESS_KEY_ID" \
    -e RCLONE_CONFIG_R2_SECRET_ACCESS_KEY="$R2_SECRET_ACCESS_KEY" \
    -e RCLONE_CONFIG_R2_ENDPOINT="https://$R2_ACCOUNT_ID.r2.cloudflarestorage.com" \
    -e RCLONE_CONFIG_R2_NO_CHECK_BUCKET=true \
    -v "$out:/out" "$RCLONE_IMAGE" "$@"
}

# Tên file có thời điểm UTC nên sort theo tên = theo thời gian.
dump=$(rclone lsf "r2:$BUCKET/db" --include 'main-*.dump' | sort | tail -1)
keys=$(rclone lsf "r2:$BUCKET/dp" --include 'main-*.tar.gz' | sort | tail -1)
[ -n "$dump" ] || { echo "Không thấy dump nào trong r2:$BUCKET/db" >&2; exit 1; }
echo "Dump mới nhất: $dump"
rclone copyto "r2:$BUCKET/db/$dump" "/out/$dump"
if [ -n "$keys" ]; then
  rclone copyto "r2:$BUCKET/dp/$keys" "/out/$keys"
  mkdir -p "$out/dp-keys"
  tar xzf "$out/$keys" -C "$out/dp-keys"
  echo "Khoá Data Protection (upload từng file thành Secret File trên Render): $out/dp-keys"
  ls -1 "$out/dp-keys"
fi

if [ "$cmd" = db ]; then
  echo "pg_restore vào DB đích (ghi đè bảng trùng tên)..."
  docker run --rm -i "$PG_IMAGE" pg_restore --clean --if-exists --no-owner --no-acl -d "$2" < "$out/$dump"
  echo "Xong. Khởi động lại API dự phòng để nó chạy migration còn thiếu (nếu có)."
fi
