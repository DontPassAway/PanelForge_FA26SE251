# Deploy dự phòng (khi VM Azure sập)

Bản chính thức chạy trên 1 VM (`deploy/staging`). File ở đây dựng lại nó ở nơi khác từ bản backup trên Cloudflare R2.

| Lớp | Ở đâu | Bình thường | Khi VM sập |
|---|---|---|---|
| A. Backup ngoài VM | `deploy/staging/backup-offsite.sh`, timer `panelforge-backup` 02:00 giờ VN | Tự chạy mỗi đêm | Dùng để khôi phục |
| B. BE dự phòng | Render, Blueprint `deploy/standby/render.yaml` | Không tạo (0 đồng) | Tạo, khôi phục DB, trỏ FE sang |
| C. FE dự phòng | Netlify, `netlify.toml` trong `panelforge-fe` | Site build song song nhánh `main` | Dùng khi Cloudflare Pages lỗi |

Chi phí Render khi chạy: 2 service `starter` + Postgres `basic-256mb`, tính theo giờ chạy. Xem lại giá trên trang Render trước khi tạo.

## Cài một lần

### 1. R2 (lớp A)

1. Cloudflare → R2: tạo 2 bucket private `panelforge-backup` và `panelforge-assets-standby`.
2. R2 → Manage API tokens → tạo token **Object Read & Write**, chỉ áp cho 2 bucket trên. Ghi lại Access Key ID, Secret Access Key và Account ID.
3. Trên VM, điền vào `/opt/panelforge/.env`: `R2_ACCOUNT_ID`, `R2_ACCESS_KEY_ID`, `R2_SECRET_ACCESS_KEY` (2 biến tên bucket đã có mặc định).
4. Cập nhật script và timer trên VM (nhánh chứa bản mới, ví dụ `deploy`):

```bash
cd /opt/panelforge/src-main && sudo git fetch -q origin deploy \
  && sudo git show origin/deploy:deploy/staging/bootstrap.sh | sudo tee /root/panelforge-bootstrap.sh > /dev/null \
  && sudo bash /root/panelforge-bootstrap.sh deploy
sudo systemctl start panelforge-backup.service && journalctl -u panelforge-backup -n 30   # chạy thử ngay
```

Lần đầu chép toàn bộ ảnh nên lâu; các đêm sau chỉ chép ảnh mới. Dump và khoá giữ `OFFSITE_KEEP_DAYS` ngày (mặc định 14).

### 2. Netlify (lớp C)

1. Netlify → Add new site → Import from Git → `tkiennt/panelforge-fe`, nhánh `main`. Build lấy từ `netlify.toml`.
2. Site configuration → Environment variables: dán nội dung `panelforge-fe/.env.production.example`.
3. Thêm domain Netlify (vd `panelforge.netlify.app`) vào:
   - Firebase Console → Authentication → Settings → Authorized domains.
   - VM: `MAIN_FE_ORIGIN_2=https://panelforge.netlify.app` trong `.env`, rồi `sudo docker compose up -d api-main`.
4. Bản test: Branch deploys thêm nhánh `deploy` (domain `deploy--<site>.netlify.app`). Biến `VITE_API_URL` / `VITE_APP_URL` của context *Branch deploys* lấy từ `.env.staging.example` (cổng 8443). Thêm domain đó vào Firebase và `DEV_FE_ORIGIN_2` trên VM, rồi `sudo docker compose up -d api-dev`.

### 3. Thử Render một lần (lớp B)

Làm một lần để chắc Blueprint chạy được, rồi xoá. Render cần quyền đọc repo `DontPassAway/PanelForge_FA26SE251` (nối GitHub trong Render).

1. Render → New → Blueprint → chọn repo, nhánh `main`, Blueprint path `deploy/standby/render.yaml`.
2. Điền biến `sync: false`:
   - `ConnectionStrings__PostgreSQL`: trang DB `panelforge-db-standby` → Connect → Internal, đổi thành
     `Host=<hostname>;Port=5432;Database=panelforge;Username=panelforge;Password=<password>`.
   - `AiService__ServiceUrl`: `http://<Internal Address của panelforge-ai-standby>` (tab Connect, đã gồm cổng 5055).
   - `Backend__BaseUrl` (service AI): `http://<Internal Address của panelforge-api-standby>` với cổng 8080.
   - `AssetStorage__R2__AccountId` / `AccessKeyId` / `SecretAccessKey`: token R2 ở bước 1 (cần quyền ghi để nhận ảnh mới lúc dự phòng).
   - `Cors__AllowedOrigins__1`: domain Netlify. Email, Firebase, SePay: như `.env` trên VM nếu cần.
3. Khoá Data Protection: chạy `./restore.sh fetch` (mục dưới), rồi Render → `panelforge-api-standby` → Environment → Secret Files: thêm từng file trong `restore-*/dp-keys/` với đúng tên file. Không có khoá thì API vẫn chạy nhưng AI key Studio đã lưu không giải mã được (Studio phải nhập lại).
4. Mở `https://<api>.onrender.com/swagger` thấy 200 là được. Xoá các service và DB nếu chỉ thử.

## Khi VM sập (khoảng 30 phút)

1. Tạo Blueprint như bước 3 ở trên (bỏ qua nếu đã có, chỉ cần Resume).
2. Khôi phục DB từ dump mới nhất (máy có Docker; Windows dùng WSL):

```bash
export R2_ACCOUNT_ID=... R2_ACCESS_KEY_ID=... R2_SECRET_ACCESS_KEY=...
./deploy/standby/restore.sh db 'postgres://panelforge:<password>@<host>.singapore-postgres.render.com/panelforge'   # External URL của DB
```

3. Render → `panelforge-api-standby` → Manual Deploy → Restart, đợi swagger trả 200.
4. Cloudflare Pages (và Netlify) → biến Production: `VITE_API_URL=https://<api>.onrender.com/api`, `VITE_APP_URL=https://<api>.onrender.com` → Retry deployment.
5. Thử đăng nhập, mở một chương, mở một ảnh.

Dữ liệu mất tối đa từ bản backup đêm trước tới lúc sập. Dịch tự động (LibreTranslate) không có trên Render.

## Quay về VM

1. Dừng ghi: Render → Suspend `panelforge-api-standby`.
2. Dump DB Render và khôi phục vào VM:

```bash
docker run --rm postgres:17-alpine pg_dump -Fc -d '<External URL Render>' > render.dump
# chép render.dump lên VM, rồi trên VM:
cd /opt/panelforge && sudo docker compose stop api-main ai-main
sudo docker compose exec -T postgres-main pg_restore -U panelforge -d panelforge --clean --if-exists --no-owner < render.dump
```

3. Ảnh mới lúc dự phòng nằm trong bucket: chép về volume (`--ignore-existing` không ghi đè ảnh cũ):

```bash
sudo docker run --rm -v panelforge_assets_main:/assets \
  -e RCLONE_CONFIG_R2_TYPE=s3 -e RCLONE_CONFIG_R2_PROVIDER=Cloudflare \
  -e RCLONE_CONFIG_R2_ACCESS_KEY_ID=... -e RCLONE_CONFIG_R2_SECRET_ACCESS_KEY=... \
  -e RCLONE_CONFIG_R2_ENDPOINT=https://<account>.r2.cloudflarestorage.com \
  rclone/rclone:1.68.2 copy r2:panelforge-assets-standby /assets --ignore-existing
sudo docker compose up -d api-main ai-main
```

4. Trả `VITE_API_URL` / `VITE_APP_URL` về Azure, Retry deployment. Xoá service Render.

VM mới hoàn toàn: chạy `bootstrap.sh`, khôi phục `pg_main` bằng `restore.sh fetch` + `pg_restore` như trên, giải nén `dp-keys` vào volume `panelforge_dp_main`, chép ảnh như bước 3.
