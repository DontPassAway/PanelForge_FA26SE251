---
type: C4 Component
title: Xác thực & phân quyền
status: stable
groma:
  id: identity-access
  parent: panelforge-api
  code:
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Models/AuthDtos.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Models/AuthResponse.cs
      symbol: AuthResponse
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Common/AuthResponseFactory.cs
      symbol: AuthResponseFactory
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Common/AuthSecrets.cs
      symbol: AuthSecrets
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Authentication/BcryptPasswordHasher.cs
      symbol: BcryptPasswordHasher
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Commands/ChangePassword/ChangePasswordCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Models/ChangePasswordRequest.cs
      symbol: ChangePasswordRequest
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Queries/CheckEmail/CheckEmailQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Models/CheckEmailRequest.cs
      symbol: CheckEmailRequest
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Library/ClearReadingHistoryCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Common/DeviceDetector.cs
      symbol: DeviceDetector
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Commands/DisableTwoFactor/DisableTwoFactorCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Models/DisableTwoFactorRequest.cs
      symbol: DisableTwoFactorRequest
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Commands/EnableTwoFactor/EnableTwoFactorCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Models/EnableTwoFactorResponse.cs
      symbol: EnableTwoFactorResponse
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Commands/ExternalLogin/ExternalLoginCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Models/ExternalLoginRequest.cs
      symbol: ExternalLoginRequest
    - scanner: csharp
      file: src/PanelForge.Infrastructure/ExternalServices/Firebase/FirebaseIdentityVerifier.cs
      symbol: FirebaseIdentityVerifier
    - scanner: csharp
      file: src/PanelForge.Infrastructure/ExternalServices/Firebase/FirebaseServiceExtensions.cs
      symbol: FirebaseServiceExtensions
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Commands/ForgetDevice/ForgetDeviceCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Commands/ForgotPassword/ForgotPasswordCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Models/ForgotPasswordRequest.cs
      symbol: ForgotPasswordRequest
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Queries/GetActiveSessions/GetActiveSessionsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Queries/GetLandingContext/GetLandingContextQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Library/GetMyLibraryQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Queries/GetUserProfile/GetUserProfileQuery.cs
      symbol: GetUserProfileQuery
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Queries/GetUserProfile/GetUserProfileQueryHandler.cs
      symbol: GetUserProfileQueryHandler
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Commands/GrantStudioPermission/GrantStudioCreationPermissionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Services/HttpCurrentUserService.cs
      symbol: HttpCurrentUserService
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/ICurrentUserService.cs
      symbol: ICurrentUserService
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Authentication/IExternalIdentityVerifier.cs
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Authentication/IJwtTokenGenerator.cs
      symbol: IJwtTokenGenerator
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Authentication/IPasswordHasher.cs
      symbol: IPasswordHasher
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Authentication/ITotpService.cs
      symbol: ITotpService
    - scanner: csharp
      file: src/PanelForge.Application/Common/Interfaces/Services/IWorkspaceAuthorizationService.cs
      symbol: IWorkspaceAuthorizationService
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Authentication/JwtSettings.cs
      symbol: JwtSettings
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Authentication/JwtTokenGenerator.cs
      symbol: JwtTokenGenerator
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Commands/Login/LoginCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Models/LoginRequest.cs
      symbol: LoginRequest
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Commands/Logout/LogoutCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Library/MergeMyLibraryCommand.cs
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Authentication/OtpNetTotpService.cs
      symbol: OtpNetTotpService
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Library/ReaderLibraryModels.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Commands/RefreshToken/RefreshTokenCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Models/RefreshTokenRequest.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Common/RefreshTokenRevocation.cs
      symbol: RefreshTokenRevocation
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Commands/RegenerateRecoveryCodes/RegenerateRecoveryCodesCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Commands/Register/RegisterCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Models/RegisterRequest.cs
      symbol: RegisterRequest
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Commands/ResendVerificationEmail/ResendVerificationEmailCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Models/ResendVerificationRequest.cs
      symbol: ResendVerificationRequest
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Commands/ResetPassword/ResetPasswordCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Models/ResetPasswordRequest.cs
      symbol: ResetPasswordRequest
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Commands/RevokeSession/RevokeSessionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Commands/RevokeStudioPermission/RevokeStudioCreationPermissionCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Library/SaveReadingProgressCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Common/SecondFactor.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Commands/SendChangePasswordOtp/SendChangePasswordOtpCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Common/SessionPolicy.cs
      symbol: SessionPolicy
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Library/SetLibraryItemCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Commands/SetMyProfileCover/SetMyProfileCoverCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Commands/SoftDeleteUser/SoftDeleteUserCommand.cs
      symbol: SoftDeleteUserCommand
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Commands/SoftDeleteUser/SoftDeleteUserCommandHandler.cs
      symbol: SoftDeleteUserCommandHandler
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Commands/UpdateReadingLanguage/UpdateReadingLanguageCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Commands/UpdateUserProfile/UpdateUserProfileCommand.cs
      symbol: UpdateUserProfileCommand
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Commands/UpdateUserProfile/UpdateUserProfileCommandHandler.cs
      symbol: UpdateUserProfileCommandHandler
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Models/UpdateUserProfileRequest.cs
      symbol: UpdateUserProfileRequest
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Models/UserDto.cs
      symbol: UserDto
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Models/UserProfileDto.cs
      symbol: UserProfileDto
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Commands/VerifyEmail/VerifyEmailCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Models/VerifyEmailRequest.cs
      symbol: VerifyEmailRequest
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Commands/VerifyTwoFactor/VerifyTwoFactorCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Models/VerifyTwoFactorRequest.cs
      symbol: VerifyTwoFactorRequest
    - scanner: csharp
      file: src/PanelForge.Infrastructure/Services/WorkspaceAuthorizationService.cs
      symbol: WorkspaceAuthorizationService
    - scanner: csharp
      file: src/PanelForge.API/Authentication/AccessTokenGuard.cs
      symbol: AccessTokenGuard
    - scanner: csharp
      file: src/PanelForge.API/Controllers/AuthController.cs
      symbol: AuthController
    - scanner: csharp
      file: src/PanelForge.API/Authentication/AuthCookies.cs
      symbol: AuthCookies
    - scanner: csharp
      file: src/PanelForge.API/Controllers/ReaderLibraryController.cs
      symbol: ReaderLibraryController
    - scanner: csharp
      file: src/PanelForge.API/Common/Attributes/RequireWorkspaceRoleAttribute.cs
    - scanner: csharp
      file: src/PanelForge.API/Authentication/TwoFactorChallengeCookie.cs
      symbol: TwoFactorChallengeCookie
    - scanner: csharp
      file: src/PanelForge.API/Controllers/UsersController.cs
    - scanner: csharp
      file: src/PanelForge.API/Controllers/AccountController.cs
      symbol: AccountController
    - scanner: csharp
      file: src/PanelForge.Application/Features/Account/Common/AccountScope.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Account/Common/AccountSecurityEvents.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Account/Queries/GetAccountOverview/GetAccountOverviewQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Account/Queries/GetAccountRoles/GetAccountRolesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Account/Queries/GetAccountStatistics/GetAccountStatisticsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Account/Queries/GetLoginHistory/GetLoginHistoryQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Account/Queries/GetMySeries/GetMySeriesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Account/Queries/GetRecentProjects/GetRecentProjectsQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Account/Queries/GetSecurityActivities/GetSecurityActivitiesQuery.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Queries/GetUserAvatar/GetUserAvatarQuery.cs
    - scanner: csharp
      file: src/PanelForge.API/Common/Attributes/RequireStudioPublisherAttribute.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Commands/RevokeSessions/RevokeSessionsCommand.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Auth/Common/SecurityAudit.cs
    - scanner: csharp
      file: src/PanelForge.Application/Features/Users/Commands/SetMyAvatar/SetMyAvatarCommand.cs
  technology: JWT, BCrypt, Otp.NET, Firebase Admin
description: Đăng ký, đăng nhập, 2FA, phiên, hồ sơ người dùng và kiểm tra quyền theo vai trò workspace.
---

JWT access token trong cookie cùng refresh token, OTP/TOTP và khoá khi nhập sai, đăng nhập Google qua Firebase. `WorkspaceAuthorizationService` và attribute `RequireWorkspaceRole` được hầu hết tính năng dùng để kiểm tra vai trò trong workspace. Kèm thư viện đọc của Reader (`ReaderLibraryController`).

## Relationships

| Source | Target | Description | Technology |
| --- | --- | --- | --- |
| [src/PanelForge.Infrastructure/ExternalServices/Firebase/FirebaseIdentityVerifier.cs](../../../../../../src/PanelForge.Infrastructure/ExternalServices/Firebase/FirebaseIdentityVerifier.cs) | [Firebase Authentication](../../../../../externals/firebase-authentication.md "firebase-authentication") | Xác minh token Google | Firebase Admin SDK |
