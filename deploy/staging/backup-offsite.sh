#!/usr/bin/env bash
# Backup bản chính thức (main) ra ngoài VM, lên Cloudflare R2. systemd timer panelforge-backup.timer chạy mỗi đêm.
# Log: journalctl -u panelforge-backup
#
#   1. pg_dump postgres-main  -> r2:$R2_BACKUP_BUCKET/db/main-<UTC>.dump
#   2. Khoá Data Protection   -> r2:$R2_BACKUP_BUCKET/dp/main-<UTC>.tar.gz (mất khoá = không giải mã được AI key của Studio)
#   3. Ảnh upload (volume)    -> r2:$R2_ASSETS_BUCKET, cùng khoá object với AssetStorage R2 (rclone copy, không xoá),
#                                nên host dự phòng đặt AssetStorage__Provider=R2 trỏ vào bucket này là đọc được ảnh ngay.
#   4. Xoá dump / khoá cũ hơn $OFFSITE_KEEP_DAYS ngày (bucket ảnh không xoá gì).
# Thiếu biến R2_* trong .env thì bỏ qua (exit 0). Biến: xem README mục "Backup ra ngoài VM (R2)".
set -euo pipefail
cd /opt/panelforge

env_val() { grep -E "^$1=" .env 2>/dev/null | tail -1 | cut -d= -f2- || true; }
R2_ACCOUNT_ID=$(env_val R2_ACCOUNT_ID)
R2_ACCESS_KEY_ID=$(env_val R2_ACCESS_KEY_ID)
R2_SECRET_ACCESS_KEY=$(env_val R2_SECRET_ACCESS_KEY)
R2_BACKUP_BUCKET=$(env_val R2_BACKUP_BUCKET)
R2_ASSETS_BUCKET=$(env_val R2_ASSETS_BUCKET)
OFFSITE_KEEP_DAYS=$(env_val OFFSITE_KEEP_DAYS)
R2_BACKUP_BUCKET=${R2_BACKUP_BUCKET:-panelforge-backup}
R2_ASSETS_BUCKET=${R2_ASSETS_BUCKET:-panelforge-assets-standby}
OFFSITE_KEEP_DAYS=${OFFSITE_KEEP_DAYS:-14}
RCLONE_IMAGE=rclone/rclone:1.68.2
PROJECT=panelforge # tên project compose: volume là panelforge_<tên>

if [ -z "$R2_ACCOUNT_ID" ] || [ -z "$R2_ACCESS_KEY_ID" ] || [ -z "$R2_SECRET_ACCESS_KEY" ]; then
  echo "Chưa có R2_ACCOUNT_ID / R2_ACCESS_KEY_ID / R2_SECRET_ACCESS_KEY trong .env: bỏ qua backup ra ngoài VM."
  exit 0
fi

# Không chạy cùng lúc với deploy.sh (deploy có thể đang thay container / chạy migration).
exec 9>/run/panelforge-deploy.lock
flock -w 3600 9

work=$(mktemp -d /opt/panelforge/.offsite.XXXXXX)
chmod 700 "$work"
trap 'rm -rf "$work"' EXIT
ts=$(date -u +%Y%m%dT%H%M%SZ)

# Remote "r2" khai qua biến môi trường, không ghi file cấu hình chứa secret.
rclone() {
  docker run --rm \
    -e RCLONE_CONFIG_R2_TYPE=s3 \
    -e RCLONE_CONFIG_R2_PROVIDER=Cloudflare \
    -e RCLONE_CONFIG_R2_ACCESS_KEY_ID="$R2_ACCESS_KEY_ID" \
    -e RCLONE_CONFIG_R2_SECRET_ACCESS_KEY="$R2_SECRET_ACCESS_KEY" \
    -e RCLONE_CONFIG_R2_ENDPOINT="https://$R2_ACCOUNT_ID.r2.cloudflarestorage.com" \
    -e RCLONE_CONFIG_R2_NO_CHECK_BUCKET=true \
    -v "$work:/work" "$@"
}

echo "[backup] pg_dump postgres-main"
docker compose exec -T postgres-main pg_dump -U panelforge -d panelforge -Fc > "$work/main-$ts.dump"
[ -s "$work/main-$ts.dump" ] || { echo "[backup] LỖI: dump rỗng"; exit 1; }

echo "[backup] khoá Data Protection"
docker run --rm -v "${PROJECT}_dp_main:/dp:ro" alpine:3.20 tar czf - -C /dp . > "$work/main-$ts.tar.gz"

rclone "$RCLONE_IMAGE" copyto "/work/main-$ts.dump" "r2:$R2_BACKUP_BUCKET/db/main-$ts.dump"
rclone "$RCLONE_IMAGE" copyto "/work/main-$ts.tar.gz" "r2:$R2_BACKUP_BUCKET/dp/main-$ts.tar.gz"
echo "[backup] đã đẩy db/main-$ts.dump ($(du -h "$work/main-$ts.dump" | cut -f1)) và dp/main-$ts.tar.gz"

echo "[backup] chép ảnh mới lên r2:$R2_ASSETS_BUCKET"
rclone -v "${PROJECT}_assets_main:/assets:ro" "$RCLONE_IMAGE" copy /assets "r2:$R2_ASSETS_BUCKET" --stats-one-line --stats=0

rclone "$RCLONE_IMAGE" delete --min-age "${OFFSITE_KEEP_DAYS}d" "r2:$R2_BACKUP_BUCKET/db"
rclone "$RCLONE_IMAGE" delete --min-age "${OFFSITE_KEEP_DAYS}d" "r2:$R2_BACKUP_BUCKET/dp"
echo "[backup] OK ($ts)"
