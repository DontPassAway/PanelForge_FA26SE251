using FluentAssertions;
using Moq;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiConfig.Commands.CreateAiProviderCredential;
using PanelForge.Application.Features.AiConfig.Commands.DeleteAiProviderCredential;
using PanelForge.Application.Features.AiConfig.Commands.UpdateAiProviderCredential;
using PanelForge.Application.Features.AiConfig.Commands.UpdateAiRoute;
using PanelForge.Application.Features.AiConfig.Common;
using PanelForge.Application.Features.AiConfig.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.AiConfig;

/// <summary>Plan 24: một bảng API, mỗi loại việc một tuyến chính + dự phòng do Admin đặt.</summary>
public class AiProviderCredentialTests
{
    private readonly Mock<IPanelForgeDbContext> _db = new();
    private readonly Mock<IAiKeyProtector> _protector = new();
    private readonly Mock<IAiProviderValidator> _validator = new();
    private readonly List<AiRoute> _routes = [];
    private readonly List<AuditLog> _audit = [];

    public AiProviderCredentialTests()
    {
        _protector.Setup(p => p.Protect(It.IsAny<string>())).Returns<string>(k => "enc:" + k);
        _protector.Setup(p => p.Unprotect(It.IsAny<string>())).Returns<string>(k => k.StartsWith("enc:") ? k[4..] : "");
        _db.Setup(d => d.AiProviderCredentials).Returns(DbSetMockHelper.CreateDbSetMock(new List<AiProviderCredential>()));
        // DbSet giả dựng mới mỗi lần đọc: enumerator của mock chỉ duyệt được một lần, handler đọc tuyến nhiều lần
        _db.Setup(d => d.AiRoutes).Returns(() => DbSetMockHelper.CreateDbSetMock(_routes));
        _db.Setup(d => d.AuditLogs).Returns(DbSetMockHelper.CreateDbSetMock(_audit));
        _db.Setup(d => d.AiUsageRecords).Returns(DbSetMockHelper.CreateDbSetMock(new List<AiUsageRecord>()));
        _db.Setup(d => d.TranslationUsageEntries).Returns(DbSetMockHelper.CreateDbSetMock(new List<TranslationUsageEntry>()));
    }

    private void Credentials(params AiProviderCredential[] creds) =>
        _db.Setup(d => d.AiProviderCredentials).Returns(DbSetMockHelper.CreateDbSetMock(creds.ToList()));

    private void Route(AiCapability capability, AiProviderCredential primary, AiProviderCredential? fallback = null) =>
        _routes.Add(AiRoute.Create(capability, primary.Id, fallback?.Id, null, DateTime.UtcNow));

    private static AiProviderCredential Cloudflare(bool enabled = true)
    {
        var c = AiProviderCredential.Create("CF", AiProviderCredential.Cloudflare, "acc-1", "enc:cf-token", "@cf/meta/llama", "@cf/flux");
        if (!enabled) c.Update("CF", "acc-1", null, "@cf/meta/llama", "@cf/flux", isEnabled: false);
        return c;
    }

    private static AiProviderCredential Gemini(string key = "enc:g-key", bool enabled = true)
    {
        var c = AiProviderCredential.Create("G", AiProviderCredential.Gemini, null, key, "gemini-2.5-flash", null);
        if (!enabled) c.Update("G", null, null, "gemini-2.5-flash", null, isEnabled: false);
        return c;
    }

    [Fact]
    public async Task Resolve_WithoutRoute_IsNotConfigured()
    {
        var r = await AiRoutes.ResolveAsync(_db.Object, _protector.Object, AiCapability.Text, default);

        r.ErrorCode.Should().Be(ResultErrorCodes.AiNotConfigured);
    }

    [Fact]
    public async Task Resolve_UsesPrimaryAndFallback_WithTheirOwnModelKeyAndAccount()
    {
        var gemini = Gemini();
        var cf = Cloudflare();
        Credentials(gemini, cf);
        Route(AiCapability.Text, gemini, cf);

        var r = (await AiRoutes.ResolveAsync(_db.Object, _protector.Object, AiCapability.Text, default)).Value!;

        r.Primary.CredentialId.Should().Be(gemini.Id);
        r.Primary.ApiKey.Should().Be("g-key");
        r.Fallback!.Provider.Should().Be(AiProviderCredential.Cloudflare);
        r.Fallback.ApiKey.Should().Be("cf-token");
        r.Fallback.AccountId.Should().Be("acc-1");
        r.Answered(usedFallback: true).CredentialId.Should().Be(cf.Id);
    }

    [Fact]
    public async Task Resolve_PrimaryDisabledOrUndecryptable_PromotesFallback()
    {
        var off = Gemini(enabled: false);
        var cf = Cloudflare();
        Credentials(off, cf);
        Route(AiCapability.Text, off, cf);

        var r = (await AiRoutes.ResolveAsync(_db.Object, _protector.Object, AiCapability.Text, default)).Value!;
        r.Primary.CredentialId.Should().Be(cf.Id);
        r.Fallback.Should().BeNull();

        var broken = Gemini("corrupted");
        Credentials(broken);
        _routes.Clear();
        Route(AiCapability.Text, broken);
        (await AiRoutes.ResolveAsync(_db.Object, _protector.Object, AiCapability.Text, default)).ErrorCode
            .Should().Be(ResultErrorCodes.AiNotConfigured);
    }

    [Fact]
    public async Task Resolve_ImageSkipsApiWithoutImageModel_TranslationSkipsCloudflare()
    {
        var textOnly = Gemini();
        var cf = Cloudflare();
        Credentials(textOnly, cf);
        Route(AiCapability.Image, textOnly, cf);
        Route(AiCapability.Translation, cf);

        var image = (await AiRoutes.ResolveAsync(_db.Object, _protector.Object, AiCapability.Image, default)).Value!;
        image.Primary.CredentialId.Should().Be(cf.Id);
        (await AiRoutes.ResolveAsync(_db.Object, _protector.Object, AiCapability.Translation, default)).ErrorCode
            .Should().Be(ResultErrorCodes.AiNotConfigured);
    }

    [Fact]
    public async Task Delete_ApiInRoute_ReturnsConflict()
    {
        var cred = Cloudflare();
        Credentials(cred);
        Route(AiCapability.Image, Gemini(), cred);

        var result = await new DeleteAiProviderCredentialCommandHandler(_db.Object)
            .Handle(new DeleteAiProviderCredentialCommand(cred.Id), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("Ảnh (dự phòng)");
        _db.Verify(d => d.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Update_EmptyKeyKeepsOldKey_RejectsMaskedKey_AndBlocksDisablingOrClearingImageModelInRoute()
    {
        var cred = Cloudflare();
        Credentials(cred);
        Route(AiCapability.Image, cred);
        var handler = new UpdateAiProviderCredentialCommandHandler(_db.Object, _protector.Object, _validator.Object);

        var keep = await handler.Handle(new(cred.Id, new UpdateAiProviderCredentialRequest(
            "CF đổi tên", "acc-1", "   ", "@cf/meta/llama-new", "@cf/flux", true)), default);
        keep.IsSuccess.Should().BeTrue();
        cred.ApiKeyEncrypted.Should().Be("enc:cf-token");
        keep.Value!.RouteUses.Should().ContainSingle(u => u.Capability == AiCapability.Image && !u.IsFallback);
        _validator.VerifyNoOtherCalls();

        (await handler.Handle(new(cred.Id, new UpdateAiProviderCredentialRequest(
            "CF", "acc-1", "••••token", "@cf/meta/llama-new", "@cf/flux", true)), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await handler.Handle(new(cred.Id, new UpdateAiProviderCredentialRequest(
            "CF", "acc-1", null, "@cf/meta/llama-new", "@cf/flux", false)), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await handler.Handle(new(cred.Id, new UpdateAiProviderCredentialRequest(
            "CF", "acc-1", null, "@cf/meta/llama-new", null, true)), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task UpdateRoute_ValidatesApis_ThenSavesRouteWithAudit()
    {
        var gemini = Gemini();
        var textOnly = Gemini("enc:t");
        var off = Gemini(enabled: false);
        var cf = Cloudflare();
        Credentials(gemini, textOnly, off, cf);
        var handler = new UpdateAiRouteCommandHandler(_db.Object);
        Task<Result<AiRouteDto>> Send(AiCapability cap, Guid primary, Guid? fallback) =>
            handler.Handle(new(cap, new UpdateAiRouteRequest(primary, fallback, null), Guid.NewGuid()), default);

        (await Send(AiCapability.Text, gemini.Id, gemini.Id)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await Send(AiCapability.Text, off.Id, null)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await Send(AiCapability.Image, textOnly.Id, null)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await Send(AiCapability.Translation, cf.Id, null)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        _routes.Should().BeEmpty();

        var ok = await Send(AiCapability.Text, gemini.Id, cf.Id);

        ok.IsSuccess.Should().BeTrue();
        _routes.Should().ContainSingle(r => r.Capability == AiCapability.Text && r.PrimaryCredentialId == gemini.Id
            && r.FallbackCredentialId == cf.Id);
        _audit.Should().ContainSingle(a => a.Action == "AI_ROUTE_CHANGED");
        _db.Verify(d => d.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UpdateRoute_StaleVersion_ReturnsConflict()
    {
        var gemini = Gemini();
        Credentials(gemini);
        Route(AiCapability.Text, gemini);

        var result = await new UpdateAiRouteCommandHandler(_db.Object)
            .Handle(new(AiCapability.Text, new UpdateAiRouteRequest(gemini.Id, null, Version: 42), Guid.NewGuid()), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _db.Verify(d => d.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_Cloudflare_WithoutAccountId_IsRejected_WithoutCallingProvider()
    {
        var handler = new CreateAiProviderCredentialCommandHandler(_db.Object, _protector.Object, _validator.Object);

        var result = await handler.Handle(new CreateAiProviderCredentialCommand(
            new CreateAiProviderCredentialRequest("CF", "Cloudflare", null, "token", "@cf/meta/llama", null)), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        _validator.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Create_ValidCloudflare_StoresEncryptedKey_AndReturnsOnlyHint()
    {
        var store = new List<AiProviderCredential>();
        var set = DbSetMockHelper.CreateDbSetMock(store);
        _db.Setup(d => d.AiProviderCredentials).Returns(set);
        _validator.Setup(v => v.ValidateCloudflareAsync("acc-1", "secret-token-9876", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<bool>.Success(true));
        var handler = new CreateAiProviderCredentialCommandHandler(_db.Object, _protector.Object, _validator.Object);

        var result = await handler.Handle(new CreateAiProviderCredentialCommand(
            new CreateAiProviderCredentialRequest("CF", "Cloudflare", " acc-1 ", "secret-token-9876", "@cf/meta/llama", null)), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.KeyHint.Should().Be("••••9876");
        result.Value.AccountId.Should().Be("acc-1");
        _db.Verify(d => d.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Create_WhenProviderRejectsKey_DoesNotSave()
    {
        _validator.Setup(v => v.ValidateCredentialsAsync("Gemini", "bad", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<bool>.Failure("Google từ chối API key này."));
        var handler = new CreateAiProviderCredentialCommandHandler(_db.Object, _protector.Object, _validator.Object);

        var result = await handler.Handle(new CreateAiProviderCredentialCommand(
            new CreateAiProviderCredentialRequest("G", "Gemini", null, "bad", "gemini-x", null)), default);

        result.IsSuccess.Should().BeFalse();
        _db.Verify(d => d.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Test_UsesStrictProbe_AndReportsUndecryptableKey()
    {
        var ok = Gemini("enc:good");
        var broken = Gemini("corrupted-ciphertext");
        _db.Setup(d => d.AiProviderCredentials).Returns(DbSetMockHelper.CreateDbSetMock(new List<AiProviderCredential> { ok, broken }));
        _validator.Setup(v => v.ProbeAsync("Gemini", null, "good", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<bool>.Failure("API key hợp lệ nhưng đang bị giới hạn tần suất (HTTP 429)."));
        var handler = new PanelForge.Application.Features.AiConfig.Commands.TestAiProviderCredential.TestAiProviderCredentialCommandHandler(
            _db.Object, _protector.Object, _validator.Object);

        var brokenRes = await handler.Handle(new(broken.Id), default);
        brokenRes.IsSuccess.Should().BeFalse();
        brokenRes.ErrorMessage.Should().Contain("không giải mã được");

        var rateLimited = await handler.Handle(new(ok.Id), default);
        rateLimited.IsSuccess.Should().BeFalse();
        rateLimited.ErrorMessage.Should().Contain("429");

        AiCredentials.ToDto(broken, _protector.Object, []).KeyDecryptable.Should().BeFalse();
        AiCredentials.ToDto(ok, _protector.Object, []).KeyDecryptable.Should().BeTrue();
    }

    [Fact]
    public async Task Create_WithDataPolicy_StoresIt_AndRejectsOutOfRangeRetention()
    {
        _db.Setup(d => d.AiProviderCredentials).Returns(DbSetMockHelper.CreateDbSetMock(new List<AiProviderCredential>()));
        _validator.Setup(v => v.ValidateCloudflareAsync("acc-1", "secret-token-9876", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<bool>.Success(true));
        var handler = new CreateAiProviderCredentialCommandHandler(_db.Object, _protector.Object, _validator.Object);
        CreateAiProviderCredentialRequest Req(int? days) => new("CF", "Cloudflare", "acc-1", "secret-token-9876", "@cf/meta/llama", null,
            AiKeyDataUse.PaidNoTraining, days);

        var bad = await handler.Handle(new CreateAiProviderCredentialCommand(Req(-1)), default);
        bad.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        _validator.Verify(v => v.ValidateCloudflareAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

        var ok = await handler.Handle(new CreateAiProviderCredentialCommand(Req(30)), default);
        ok.Value!.DataUse.Should().Be(AiKeyDataUse.PaidNoTraining);
        ok.Value.LogRetentionDays.Should().Be(30);
    }
}
