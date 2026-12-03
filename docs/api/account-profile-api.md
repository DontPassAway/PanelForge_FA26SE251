# API trang hồ sơ & bảo mật tài khoản

Dùng chung cho mọi vai trò (User, Publisher, Admin). Tài khoản luôn lấy từ phiên đăng nhập, không gửi `userId`.
Schema đầy đủ: [`openapi.json`](openapi.json).

## Quy ước

- Xác thực: cookie `pf_access` / `pf_refresh` (web) hoặc `Authorization: Bearer` (app). Request đổi dữ liệu bằng cookie phải có header `X-Requested-With`.
- Enum trả về dạng chuỗi. Thời gian là UTC ISO 8601; giá trị không có dữ liệu là `null`, không có giá trị mặc định giả.
- Lỗi: `{ "message": "…" }`. Danh sách phân trang: `{ items, totalCount, pageIndex, pageSize, totalPages }`, `pageSize` tối đa 100.
- **401 có hai nghĩa.** Ở `change-password`, `disable-2fa`, `verify-2fa`, `2fa/recovery-codes`, 401 có `message` nghĩa là sai mật khẩu / mã, không phải hết phiên: hiện lỗi ở form, đừng chuyển về màn đăng nhập.
- Các endpoint mật khẩu / 2FA giới hạn 10 request/phút/IP; vượt quá trả 429.

## Phần giao diện → API

| Phần | API | Trường chính | Ghi chú |
|---|---|---|---|
| Profile Hero | `GET /api/account/me` | `displayName`, `avatarUrl`, `profileCoverPresetId`, `systemRole`, `createdAt` | Đổi ảnh: `PUT /api/users/me/avatar` (multipart `file`), ảnh bìa: `PUT /api/users/me/profile-cover` |
| Personal Information | `GET /api/account/me`, `PUT /api/users/{id}` | `displayName`, `email`, `phoneNumber`, `canEditProfile` | PUT gửi `{ username, phoneNumber, avatar }`; `canEditProfile = false` (Admin) thì ẩn nút sửa |
| Security Overview | `GET /api/account/me` → `security` | `lastSuccessfulLoginAt`, `lastPasswordChangedAt`, `twoFactorEnabled`, `activeSessionCount`, `lastSecurityEventAt` | Không cần gọi thêm API |
| Account Security | `/api/auth/*` (dưới) | `hasPassword`, `twoFactorEnabled`, `twoFactorRecoveryCodesLeft` | `hasPassword = false`: ẩn đổi mật khẩu |
| Device Management | `GET /api/auth/sessions` và các API thu hồi | `sessions[].sessionId`, `deviceName`, `isCurrent`, `lastActiveAt` | Xem "Phiên" |
| Login History | `GET /api/account/login-history` | `occurredAt`, `success`, `method`, `failureReason` | Lọc `success`, `from`, `to` |
| Activity Timeline | `GET /api/account/security-activities` | `eventType`, `occurredAt` | FE tự dịch `eventType` |
| Roles & Permissions | `GET /api/account/roles` | `systemRole`, `workspaces[].role`, `seriesRoles[]` | Không có danh sách quyền (xem Giới hạn) |
| My Studios | `GET /api/workspaces` | API sẵn có | Có ảnh bìa, số lượng, vai trò |
| Recent Projects | `GET /api/account/projects/recent?limit=6` | `title`, `coverUrl`, `myRole`, `lastUpdatedAt` | `limit` tối đa 50 |
| Role Statistics | `GET /api/account/statistics?workspaceId=` | `producer`, `writer`, `tasks[]`, `reviews` | Bỏ `workspaceId` = mọi Studio |

## Tài khoản

### `GET /api/account/me`

```json
{
  "userId": "…", "displayName": "Chloe Artist", "email": "artist@example.com", "isEmailConfirmed": true,
  "phoneNumber": null, "avatarUrl": null, "profileCoverPresetId": null, "preferredReadingLanguage": null,
  "systemRole": "User", "isActive": true, "canEditProfile": true, "createdAt": "2026-12-03T12:07:01Z",
  "security": {
    "lastSuccessfulLoginAt": "2026-12-03T12:07:41Z",
    "hasPassword": true, "lastPasswordChangedAt": null,
    "twoFactorEnabled": false, "twoFactorRecoveryCodesLeft": 0,
    "activeSessionCount": 2, "maxConcurrentSessions": 3,
    "currentSession": { "sessionId": "…", "deviceName": "Chrome (Windows)", "isCurrent": true },
    "lastSecurityEventAt": "2026-12-03T12:07:41Z"
  }
}
```

`lastPasswordChangedAt = null`: chưa đổi mật khẩu kể từ khi hệ thống bắt đầu ghi nhận → hiện "Chưa có dữ liệu". Tài khoản mới lấy thời điểm đặt mật khẩu đầu tiên.

### `GET /api/account/login-history?page=1&pageSize=20&success=&from=&to=`

Mục: `{ id, occurredAt, success, method, failureReason, deviceType, browser, operatingSystem, ipAddress }`. `from` bao gồm, `to` không bao gồm; `from >= to` trả 400.

- `method`: `Password`, `TrustedDevice`, `TwoFactor`, `RecoveryCode`, `ExternalProvider`, `EmailVerification`
- `failureReason`: `InvalidCredentials`, `EmailNotConfirmed`, `InvalidTwoFactorCode`
- `deviceType`: `Desktop`, `Mobile`, `Tablet`
- Đúng mật khẩu nhưng chưa nhập mã 2FA không tính là đăng nhập. Mỗi tài khoản ghi tối đa 20 lần sai mật khẩu mỗi giờ.

### `GET /api/account/security-activities?page=1&pageSize=20`

Mục: `{ id, eventType, occurredAt, success, deviceType, browser, operatingSystem, ipAddress }`.

`eventType`: `LoginSucceeded`, `LoginFailed`, `LoggedOut`, `PasswordChanged`, `PasswordReset`, `PasswordResetByAdmin`, `TwoFactorEnabled`, `TwoFactorDisabled`, `RecoveryCodesRegenerated`, `SessionRevoked`, `SessionRevokedByStudio`, `OtherSessionsRevoked`, `AllSessionsRevoked`, `SessionsRevokedBySystem`, `ProfileUpdated`. Việc do Admin / Producer làm không kèm IP.

### `GET /api/account/roles`

`{ systemRole, canCreateStudio, workspaces: [{ workspaceId, workspaceName, isOwner, role, joinedAt, seriesRoles: [{ seriesId, seriesTitle, role }] }] }`

### `GET /api/account/statistics`

403 nếu không thuộc `workspaceId`. Phần không áp dụng cho người dùng là 0 hoặc mảng rỗng.

- `producer`: `managedStudios`, `managedSeries`, `chaptersInProduction`, `completedChapters`
- `writer`: `submittedScripts`, `pendingReview`, `approved`
- `tasks[]` (một mục mỗi vai trò): `role`, `assigned`, `inReview`, `approved`, `completedPages`, `contributedChapters`
- `reviews`: `pending`, `completed`, `approved`, `changesRequested`

## Phiên

| API | Kết quả |
|---|---|
| `GET /api/auth/sessions` | `{ maxConcurrentSessions, sessions: [{ sessionId, deviceName, deviceType, browser, operatingSystem, ipAddress, sessionStartedAt, lastActiveAt, expiresAt, isCurrent }] }` |
| `DELETE /api/auth/sessions/{sessionId}` | 200; 404 nếu đã đăng xuất hoặc không phải phiên của mình (làm mới danh sách) |
| `POST /api/auth/sessions/revoke-others` | `{ revokedCount, currentSessionRevoked: false }` |
| `POST /api/auth/sessions/revoke-all` | `{ revokedCount, currentSessionRevoked: true }`; xoá cookie, quên thiết bị tin cậy → chuyển về đăng nhập |

Thu hồi **có hiệu lực ngay**: access token đã phát của phiên đó nhận 401 ở request kế tiếp, vì server kiểm tra phiên trong DB mỗi request. Ngoại lệ: kết nối SignalR đang mở vẫn sống tới khi ngắt.

## Mật khẩu và 2FA (API sẵn có)

| Việc | API và body |
|---|---|
| Đổi mật khẩu | 1. `POST /api/auth/send-change-password-otp` → 2. `POST /api/auth/change-password` `{ currentPassword, newPassword, confirmPassword, emailOtp, otpCode }`. `otpCode` bắt buộc khi bật 2FA. Thiết bị khác bị đăng xuất |
| Bật 2FA | 1. `POST /api/auth/enable-2fa` → `{ sharedKey, authenticatorUri, formattedKey }` → 2. `POST /api/auth/verify-2fa` `{ code }` → `recoveryCodes` (chỉ hiện một lần) |
| Tắt 2FA | `POST /api/auth/disable-2fa` `{ code, currentPassword }` (`code`: Authenticator hoặc mã khôi phục) |
| Tạo lại mã khôi phục | `POST /api/auth/2fa/recovery-codes` `{ code }` → `{ recoveryCodes }` |

Khi đăng nhập, sai mã 2FA 10 lần trong 15 phút thì mọi mã bị từ chối cho tới khi hết 15 phút.

## Giới hạn

- Hệ thống phân quyền theo vai trò, không có mô hình quyền chi tiết nên không trả danh sách quyền.
- `method` và thông tin thiết bị là `null` với sự kiện ghi trước bản này.
- Vị trí địa lý theo IP: chưa có.
