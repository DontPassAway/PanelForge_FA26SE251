#!/usr/bin/env bash
# Cài BE PanelForge trên VM Ubuntu 24.04 (Azure x64 hoặc Oracle Ampere A1 ARM): 2 môi trường main (chính thức, nhánh main)
# + dev (test, nhánh DEV_BRANCH trong .env, mặc định deploy).
# Chạy bằng root; chạy lại được, cũng là cách cập nhật cấu hình server khi file trong deploy/staging đổi.
# Dùng: bash bootstrap.sh [ref chứa deploy/staging, mặc định main]
set -euxo pipefail
APP=/opt/panelforge
REPO=https://github.com/DontPassAway/PanelForge_FA26SE251.git
DEPLOY_REF="${1:-main}"
ENVS="main dev"

# 1) Chỉ Ubuntu image của Oracle chặn mọi cổng vào trừ 22 (có netfilter-persistent); Azure mở cổng bằng NSG ngoài VM.
#    Mở cổng và lưu lại TRƯỚC khi cài Docker (lưu sau khi có Docker sẽ ghi cả rule của Docker, khởi động lại bị trùng rule).
if command -v netfilter-persistent > /dev/null && ! command -v docker > /dev/null; then
  for port in 80 443 8443; do
    if ! iptables -C INPUT -p tcp --dport "$port" -m state --state NEW -j ACCEPT 2>/dev/null; then
      n=$(iptables -L INPUT --line-numbers -n | awk '$2=="REJECT" {print $1; exit}')
      iptables -I INPUT "${n:-1}" -p tcp --dport "$port" -m state --state NEW -j ACCEPT
    fi
  done
  netfilter-persistent save
fi

# 2) Swap 4 GB đỡ lúc build .NET.
if ! swapon --show | grep -q /swapfile; then
  fallocate -l 4G /swapfile && chmod 600 /swapfile && mkswap /swapfile && swapon /swapfile
  echo '/swapfile none swap sw 0 0' >> /etc/fstab
fi

# 3) Docker (gói của Ubuntu).
export DEBIAN_FRONTEND=noninteractive
apt-get update -q
apt-get install -y -q docker.io docker-compose-v2 docker-buildx git curl openssl
systemctl enable --now docker
for u in ubuntu azureuser; do usermod -aG docker "$u" 2>/dev/null || true; done # user SSH mặc định của Oracle / Azure

# 4) Mã nguồn: mỗi môi trường một bản clone; deploy.sh tự checkout nhánh môi trường đó theo dõi.
mkdir -p "$APP"
systemctl stop panelforge-deploy.timer panelforge-deploy.service 2>/dev/null || true
# Bản cài 1 môi trường trước đây (project panelforge-stg, ./src): dừng nó, dùng lại bản clone làm src-main.
if [ -d "$APP/src/.git" ] && [ ! -d "$APP/src-main" ]; then
  (cd "$APP" && docker compose -p panelforge-stg down) || true
  docker image rm panelforge-api:stg panelforge-ai:stg 2>/dev/null || true
  mv "$APP/src" "$APP/src-main"
  rm -f "$APP/.deployed"
fi
for env in $ENVS; do
  [ -d "$APP/src-$env/.git" ] || git clone --branch "$env" "$REPO" "$APP/src-$env"
done
git -C "$APP/src-main" fetch --quiet origin "$DEPLOY_REF"
for f in docker-compose.yml Caddyfile Dockerfile.ai deploy.sh backup-offsite.sh; do
  git -C "$APP/src-main" show "FETCH_HEAD:deploy/staging/$f" > "$APP/$f.new"
  mv "$APP/$f.new" "$APP/$f"
done
chmod 755 "$APP/deploy.sh" "$APP/backup-offsite.sh"

# 5) Secret sinh ngẫu nhiên ngay trên VM, không rời máy; chỉ thêm biến còn thiếu, giữ nguyên giá trị đã có.
#    Biến trống: điền sau (xem README) rồi chạy deploy.sh --force.
(umask 077 && touch "$APP/.env")
add_env() { grep -q "^$1=" "$APP/.env" || echo "$1=$2" >> "$APP/.env"; }
add_env MAIN_SITE ":80"
add_env DEV_SITE ":8443"
# Nhánh bản test theo dõi (đổi được, chạy deploy.sh --force sau khi đổi).
add_env DEV_BRANCH "deploy"
for env in MAIN DEV; do
  add_env "${env}_POSTGRES_PASSWORD" "$(openssl rand -hex 24)"
  add_env "${env}_JWT_SECRET" "$(openssl rand -hex 48)"
  add_env "${env}_AI_SERVICE_KEY" "$(openssl rand -hex 32)"
done
add_env MAIN_SEPAY_WEBHOOK_API_KEY ""
add_env SMTP_SENDER_EMAIL ""
add_env SMTP_APP_PASSWORD ""
add_env FIREBASE_PROJECT_ID ""
# FE dự phòng (Netlify) gọi bản chính thức: origin thứ hai cho CORS. Trống = chỉ origin Cloudflare.
add_env MAIN_FE_ORIGIN_2 ""
add_env DEV_FE_ORIGIN_2 ""
# Backup ra ngoài VM (backup-offsite.sh): token R2 chỉ có quyền trên 2 bucket dưới. Trống = không backup ra ngoài.
add_env R2_ACCOUNT_ID ""
add_env R2_ACCESS_KEY_ID ""
add_env R2_SECRET_ACCESS_KEY ""
add_env R2_BACKUP_BUCKET "panelforge-backup"
add_env R2_ASSETS_BUCKET "panelforge-assets-standby"
add_env OFFSITE_KEEP_DAYS "14"

# 6) Tự deploy: timer kiểm tra nhánh main và DEV_BRANCH mỗi 2 phút.
cat > /etc/systemd/system/panelforge-deploy.service <<EOF
[Unit]
Description=PanelForge deploy (main + ban test)
After=docker.service network-online.target
Wants=network-online.target

[Service]
Type=oneshot
ExecStart=$APP/deploy.sh
TimeoutStartSec=60min
EOF
cat > /etc/systemd/system/panelforge-deploy.timer <<EOF
[Unit]
Description=Kiem tra nhanh main va DEV_BRANCH moi 2 phut

[Timer]
OnBootSec=2min
OnUnitActiveSec=2min

[Install]
WantedBy=timers.target
EOF
# 7) Backup ra ngoài VM mỗi đêm 02:00 giờ Việt Nam (19:00 UTC); máy tắt lúc đó thì chạy bù khi bật lại.
cat > /etc/systemd/system/panelforge-backup.service <<EOF
[Unit]
Description=PanelForge backup ban chinh thuc len R2
After=docker.service network-online.target
Wants=network-online.target

[Service]
Type=oneshot
ExecStart=$APP/backup-offsite.sh
TimeoutStartSec=3h
EOF
cat > /etc/systemd/system/panelforge-backup.timer <<EOF
[Unit]
Description=Backup PanelForge len R2 moi dem

[Timer]
OnCalendar=*-*-* 19:00:00 UTC
Persistent=true

[Install]
WantedBy=timers.target
EOF
systemctl daemon-reload
systemctl enable --now panelforge-backup.timer
systemctl enable panelforge-deploy.timer
systemctl start --no-block panelforge-deploy.service
systemctl start panelforge-deploy.timer
echo "Bootstrap xong. Theo dõi deploy: journalctl -fu panelforge-deploy"
