# Deploy BE lên VM (bản test + bản chính thức)

Một VM Ubuntu 24.04 chạy **2 môi trường**, mỗi môi trường có API, AI service và **Postgres riêng**:

| Môi trường | Nhánh | Địa chỉ (Azure hiện tại) | DB |
|---|---|---|---|
| **Bản chính thức** | `main` | `https://panelforge.koreacentral.cloudapp.azure.com` | volume `pg_main` |
| **Bản test** | `deploy` (biến `DEV_BRANCH`) | `https://panelforge.koreacentral.cloudapp.azure.com:8443` | volume `pg_dev` |

Quy trình: push code lên nhánh `deploy` → tự lên bản test → test ổn thì promote vào `main` (qua `dev` như nhóm đang làm) → tự lên bản chính thức. Môi trường tên `dev` (container `api-dev`, DB `pg_dev`) chỉ là tên bản test; nhánh nó theo dõi đặt ở `DEV_BRANCH` trong `/opt/panelforge/.env` (mặc định `deploy`). Hai DB tách hẳn: dữ liệu thử trên bản test không lẫn vào bản chính thức.

VM tự build từ mã nguồn, không dùng image GHCR (image do `ci.yml` build chỉ có x64 và có thể private).

## Luồng CI/CD

1. Push lên `deploy`/`dev`/`main` → GitHub Actions (`.github/workflows/ci.yml`) chạy build + test như cũ.
2. Trên VM, `panelforge-deploy.timer` chạy `deploy.sh` mỗi 2 phút. Với từng môi trường: nhánh có commit mới (`main` cho bản chính thức, `DEV_BRANCH` trong `.env` cho bản test, mặc định `deploy`) thì `git reset` về commit đó, gắn tag `:<env>-previous` cho image đang chạy, build lại API + AI, **pg_dump DB** của môi trường đó, `up -d`, rồi đợi `/api/catalog/studio-plans` trả 200 (swagger đã tắt ngoài Development) (tối đa 120 giây).
3. Build lỗi thì giữ bản cũ đang chạy, ghi log, không build lại cho tới commit sau. pg_dump lỗi thì không chạy bản mới. API bản mới không lên thì tự chạy lại image trước (xem [Backup và rollback](#backup-và-rollback)). Hai môi trường build lần lượt (chung một khoá), không chạy song song.

VM không giữ secret nào của GitHub và GitHub không cần SSH key vào VM.

## Thành phần (`docker-compose.yml`, project `panelforge`)

| Service | Vai trò |
|---|---|
| `caddy` | Reverse proxy: `MAIN_SITE` → `api-main`, `DEV_SITE` → `api-dev`; tự cấp HTTPS khi dùng tên miền |
| `translate` | LibreTranslate (model en/vi), dùng chung |
| `api-main`, `ai-main`, `postgres-main` | Bản chính thức, mã nguồn `./src-main` |
| `api-dev`, `ai-dev`, `postgres-dev` | Bản test, mã nguồn `./src-dev` (nhánh `DEV_BRANCH`) |

Volume quan trọng của mỗi môi trường: `pg_*` (DB), `assets_*` (ảnh upload), `dp_*` (khoá mã hoá AI key của Studio; mất là phải nhập lại key).

## Cài VM mới

**Azure for Students** (đang dùng): Ubuntu Server 24.04 x64, cỡ `Standard_B2ls_v2` (2 vCPU, 4 GB) ở region được phép, ổ OS 64 GB Premium SSD (P6, miễn phí 12 tháng), user `azureuser` + SSH key, inbound ports 22/80/443 và thêm rule **8443** trong Networking. Dán vào ô *Custom data* (tab Advanced):

```bash
#!/bin/bash
exec > /var/log/panelforge-bootstrap.log 2>&1
set -eux
git clone --branch main https://github.com/DontPassAway/PanelForge_FA26SE251.git /opt/panelforge/src-main
git -C /opt/panelforge/src-main fetch origin main
git -C /opt/panelforge/src-main show FETCH_HEAD:deploy/staging/bootstrap.sh > /root/panelforge-bootstrap.sh
bash /root/panelforge-bootstrap.sh main
```

Tham số của `bootstrap.sh` là ref lấy thư mục `deploy/staging` (dùng nhánh có bản mới nhất của thư mục này). Sau khi tạo VM, đặt *DNS name label* cho Public IP để có tên `<label>.<region>.cloudapp.azure.com`, rồi ghi tên đó vào `.env` (xem dưới).

**Oracle Always Free** (ARM): như trên, user `ubuntu`; `bootstrap.sh` tự mở 80/443/8443 trong iptables của image Oracle, còn Security List của subnet phải thêm Ingress TCP 80, 443, 8443.

## Vận hành

```bash
ssh -i ~/.ssh/panelforge_oracle azureuser@<IP>
sudo tail -f /var/log/panelforge-bootstrap.log      # lần cài đầu
journalctl -fu panelforge-deploy                     # các lần deploy
cd /opt/panelforge && sudo docker compose ps
sudo docker compose logs -f --tail 100 api-dev       # hoặc api-main
sudo ./deploy.sh --force                             # deploy lại ngay cả 2 môi trường
sudo ENVS=dev ./deploy.sh --force                    # chỉ bản test
```

Cập nhật cấu hình server khi file trong `deploy/staging` đổi: chạy lại `bootstrap.sh <ref>` (giữ nguyên `.env`, DB và volume).

### Biến trong `/opt/panelforge/.env`

| Biến | Ghi chú |
|---|---|
| `DEV_BRANCH` | Nhánh bản test theo dõi, mặc định `deploy`. Đổi xong chạy `sudo ENVS=dev ./deploy.sh --force` |
| `MAIN_SITE`, `DEV_SITE` | Không có tên miền: `:80` và `:8443` (HTTP). Có tên miền: `ten.mien` và `ten.mien:8443` (HTTPS) |
| `MAIN_*`, `DEV_*` (`POSTGRES_PASSWORD`, `JWT_SECRET`, `AI_SERVICE_KEY`) | Sinh tự động, riêng từng môi trường. Không đổi `*_POSTGRES_PASSWORD` sau khi DB đã tạo |
| `MAIN_SEPAY_WEBHOOK_API_KEY` | API key webhook SePay, dùng cho cả 2 môi trường. Trên SePay tạo 2 webhook cùng key: bản chính `https://<host>/api/payments/sepay/webhook` và bản test `https://<host>:8443/api/payments/sepay/webhook`, xem `docs/setup/SEPAY_SETUP.md` |
| `SMTP_SENDER_EMAIL`, `SMTP_APP_PASSWORD` | Tuỳ chọn: SMTP mặc định khi Admin chưa lưu cấu hình trong app (Gmail App Password, dùng chung 2 môi trường) |
| `FIREBASE_PROJECT_ID` | Đăng nhập Google; file key chưa được mount |
| `MAIN_FE_ORIGIN_2` | Origin FE dự phòng (Netlify) được gọi bản chính thức; trống = không có |
| `DEV_FE_ORIGIN_2` | Origin FE dự phòng (Netlify, nhánh `deploy`) được gọi bản test; trống = không có |
| `R2_*`, `OFFSITE_KEEP_DAYS` | Backup ra ngoài VM, xem mục "Backup ra ngoài VM (R2)" |

Sửa xong: `sudo docker compose up -d` (chỉ đổi biến) hoặc `sudo ./deploy.sh --force`.

### Backup và rollback

API tự chạy migration EF khi khởi động, nên mỗi lần deploy `deploy.sh` sao lưu DB trước khi chạy bản mới:

- **Backup:** `pg_dump -Fc` của `postgres-<env>` vào `/opt/panelforge/backups/<env>-<UTC>.dump` (quyền 600), giữ 10 bản mới nhất mỗi môi trường. Đổi bằng biến `BACKUP_DIR`, `BACKUP_KEEP`. Dump lỗi (hoặc file rỗng) thì môi trường đó **không** deploy, bản đang chạy giữ nguyên.
- **Rollback image:** trước khi build, image đang chạy được gắn tag `panelforge-api:<env>-previous` và `panelforge-ai:<env>-previous`. Nếu API bản mới không trả lời sau `HEALTH_TIMEOUT` giây (mặc định 120), script đưa hai image đó về tag `:<env>`, `up -d` lại, rồi thoát với mã lỗi. Lần deploy đầu chưa có bản trước nên không rollback được.
- **DB không tự khôi phục.** Nếu bản mới đã chạy migration làm bản cũ không chạy được, khôi phục tay từ bản dump mà log in ra (`journalctl -u panelforge-deploy`):

```bash
cd /opt/panelforge
ls -lt backups/                                        # chọn bản dump, ví dụ backups/dev-20261128T140000Z.dump
sudo docker compose stop api-dev ai-dev                # dừng API để không ghi vào DB khi đang khôi phục
sudo docker compose exec -T postgres-dev pg_restore -U panelforge -d panelforge --clean --if-exists --no-owner \
  < backups/dev-20261128T140000Z.dump
sudo docker compose up -d api-dev ai-dev               # bản test; bản chính thức thay dev bằng main
```

Sau khi khôi phục, sửa lỗi rồi push commit mới (hoặc `sudo ENVS=dev ./deploy.sh --force`). Bản dump có dữ liệu thật: không copy ra khỏi VM nếu không cần.

### Backup ra ngoài VM (R2)

Bản dump ở trên nằm cùng đĩa với DB nên mất VM là mất cả backup. `backup-offsite.sh` (timer `panelforge-backup`, 02:00 giờ VN) đẩy bản chính thức lên Cloudflare R2: dump DB (`db/`), khoá Data Protection (`dp/`), và chép ảnh mới sang bucket ảnh. Biến trong `.env`: `R2_ACCOUNT_ID`, `R2_ACCESS_KEY_ID`, `R2_SECRET_ACCESS_KEY` (trống = bỏ qua), `R2_BACKUP_BUCKET`, `R2_ASSETS_BUCKET`, `OFFSITE_KEEP_DAYS`. Cài đặt, khôi phục và host dự phòng: `deploy/standby/README.md`.

```bash
sudo systemctl start panelforge-backup.service   # chạy ngay
journalctl -u panelforge-backup -n 50            # log
systemctl list-timers panelforge-backup.timer    # lần chạy tới
```

### Tạo tài khoản Admin đầu tiên (mỗi môi trường làm riêng)

Server không chạy `DevUserSeeder` (mật khẩu mặc định nằm trong repo public). Admin đầu tiên tạo thẳng trong DB
(mật khẩu băm bằng bcrypt của `pgcrypto`, cùng định dạng Backend dùng), không qua `register` vì đăng ký cần gửi được email OTP:

```bash
cd /opt/panelforge && sudo docker compose exec postgres-main psql -U panelforge -d panelforge -c "
  CREATE EXTENSION IF NOT EXISTS pgcrypto;
  INSERT INTO users (id, email, full_name, password_hash, role, is_email_confirmed, created_at)
  VALUES (gen_random_uuid(), '<email>', '<tên>', crypt('<mật khẩu>', gen_salt('bf', 11)), 'Admin', true, now());"
# postgres-dev cho bản test
```

### Backup DB

```bash
cd /opt/panelforge
sudo docker compose exec -T postgres-main pg_dump -U panelforge -Fc panelforge > ~/pg_main_$(date +%F_%H%M).dump   # postgres-dev cho bản test
# Khôi phục (dừng api-main trước):
# sudo docker compose exec -T postgres-main pg_restore -U panelforge -d panelforge --clean --if-exists < ~/pg_main_<ngày>.dump
```

### Cấu hình email hệ thống

Admin đăng nhập → **Cấu hình email** (`/admin?tab=email-settings`): nhập máy chủ SMTP, cổng, email gửi đi và mật khẩu
(Gmail: `smtp.gmail.com`, `587`, App Password), lưu rồi bấm **Gửi email thử**. Cấu hình lưu trong DB (bảng
`platform_email_settings`, append-only, mật khẩu mã hoá bằng Data Protection) và được ưu tiên hơn `SMTP_SENDER_EMAIL` /
`SMTP_APP_PASSWORD` trong `.env`. Khoá Data Protection nằm ở volume `dp_main` / `dp_dev`; xoá volume này thì Admin phải
nhập lại mật khẩu SMTP. Chưa cấu hình email thì đăng ký tài khoản, gửi lại mã xác thực và OTP đổi mật khẩu báo lỗi
503 `EMAIL_DELIVERY_FAILED`.

## Giới hạn đã biết

- VM 4 GB chạy cả 2 môi trường khá sát RAM; thiếu thì nâng cỡ VM (Azure: Size → `B2s_v2` 8 GB) hoặc tạm dừng bản test (`sudo docker compose stop api-dev ai-dev postgres-dev`).
- OpenCV chỉ có native x64 (`OpenCvSharp4.official.runtime.linux-x64.slim`): tách khung tranh (`SplitArtwork`) lỗi nếu chạy trên VM ARM (Oracle).
- CORS lấy từ `Cors__AllowedOrigins__*` trong `docker-compose.yml`: bản chính thức `MAIN_FE_ORIGIN` (mặc định `https://panelforge-dx3.pages.dev`) và `MAIN_FE_ORIGIN_2` (FE dự phòng), bản test `DEV_FE_ORIGIN` (mặc định `https://deploy.panelforge-dx3.pages.dev`), `https://dev.panelforge-dx3.pages.dev` và `http://localhost:3000`. FE ở domain khác thì đặt biến tương ứng trong `.env`.
- **Cookie đăng nhập khác site:** FE chạy ở `*.pages.dev`, API ở `*.cloudapp.azure.com`, là hai site khác nhau. Cookie refresh token vì vậy phải là `SameSite=None; Secure`, và bị chặn trên Safari (ITP) cũng như ở chế độ ẩn danh hoặc khi trình duyệt chặn cookie bên thứ ba: người dùng sẽ bị đăng xuất khi access token hết hạn. Cách sửa lâu dài là dùng chung một tên miền gốc, ví dụ `app.<domain>` cho FE và `api.<domain>` cho API, để cookie là same-site. Việc này chưa đổi code cookie.
- Oracle thu hồi VM Always Free nhàn rỗi (CPU < 20% suốt 7 ngày) với tài khoản Free Tier.
