using FluentAssertions;
using Moq;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiConfig.Commands.CreateAiProviderCredential;
using PanelForge.Application.Features.AiConfig.Commands.DeleteAiProviderCredential;
using PanelForge.Application.Features.AiConfig.Commands.UpdateAiProviderCredential;
using PanelForge.Application.Features.AiConfig.Commands.SetAiRouteEnabled;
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

    private static AiProviderCredential OpenAi() =>
        AiProviderCredential.Create("OA", AiProviderCredential.OpenAi, null, "enc:oa-key", "gpt-5-mini", "gpt-image-2");

    /// <summary>Bản ghi Cloudflare còn trong DB từ trước khi bỏ Cloudflare (plan 24).</summary>
    private static AiProviderCredential LegacyCloudflare() =>
        AiProviderCredential.Create("CF", "Cloudflare", "acc-1", "enc:cf-token", "@cf/meta/llama", "@cf/flux");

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
    public async Task Resolve_UsesPrimaryAndFallback_WithTheirOwnModelAndKey()
    {
        var gemini = Gemini();
        var oa = OpenAi();
        Credentials(gemini, oa);
        Route(AiCapability.Text, gemini, oa);

        var r = (await AiRoutes.ResolveAsync(_db.Object, _protector.Object, AiCapability.Text, default)).Value!;

        r.Primary.CredentialId.Should().Be(gemini.Id);
        r.Primary.ApiKey.Should().Be("g-key");
        r.Primary.IsRouteFallback.Should().BeFalse();
        r.Fallback!.Provider.Should().Be(AiProviderCredential.OpenAi);
        r.Fallback.ApiKey.Should().Be("oa-key");
        r.Fallback.IsRouteFallback.Should().BeTrue();
        r.Answered(usedFallback: true).CredentialId.Should().Be(oa.Id);
    }

    [Fact]
    public async Task Resolve_PrimaryDisabledOrUndecryptable_PromotesFallback()
    {
        var off = Gemini(enabled: false);
        var oa = OpenAi();
        Credentials(off, oa);
        Route(AiCapability.Text, off, oa);

        var r = (await AiRoutes.ResolveAsync(_db.Object, _protector.Object, AiCapability.Text, default)).Value!;
        r.Primary.CredentialId.Should().Be(oa.Id);
        r.Fallback.Should().BeNull();
        r.Primary.IsRouteFallback.Should().BeTrue("dự phòng được đôn lên vẫn tính là lượt dự phòng");
        (await AiRoutes.AnsweredAsync(_db.Object, AiCapability.Text, usedFallback: false, default))
            .Should().Be(((Guid?)oa.Id, true), "callback workflow không có tuyến đã giải mã vẫn ghi đúng API dự phòng");

        var broken = Gemini("corrupted");
        Credentials(broken);
        _routes.Clear();
        Route(AiCapability.Text, broken);
        (await AiRoutes.ResolveAsync(_db.Object, _protector.Object, AiCapability.Text, default)).ErrorCode
            .Should().Be(ResultErrorCodes.AiNotConfigured);
    }

    [Fact]
    public async Task Resolve_ImageSkipsApiWithoutImageModel_LegacyCloudflareSkipped()
    {
        var textOnly = Gemini();
        var oa = OpenAi();
        var cf = LegacyCloudflare();
        Credentials(textOnly, oa, cf);
        Route(AiCapability.Image, textOnly, oa);
        Route(AiCapability.Text, cf);

        var image = (await AiRoutes.ResolveAsync(_db.Object, _protector.Object, AiCapability.Image, default)).Value!;
        image.Primary.CredentialId.Should().Be(oa.Id);
        (await AiRoutes.ResolveAsync(_db.Object, _protector.Object, AiCapability.Text, default)).ErrorCode
            .Should().Be(ResultErrorCodes.AiNotConfigured);
    }

    [Fact]
    public async Task AdminDisablesImage_ResolveIsAiDisabled_KeepsApis_AndEnablingRestores()
    {
        var oa = OpenAi();
        Credentials(oa);
        Route(AiCapability.Image, oa);
        Route(AiCapability.Text, oa);
        var handler = new SetAiRouteEnabledCommandHandler(_db.Object);
        Task<Result<AiRouteDto>> Send(bool enabled) =>
            handler.Handle(new(AiCapability.Image, new SetAiRouteEnabledRequest(enabled, null), Guid.NewGuid()), default);

        var off = await Send(false);

        off.Value!.IsEnabled.Should().BeFalse();
        off.Value.Primary!.Id.Should().Be(oa.Id, "tắt không bỏ API đã chọn");
        var image = await AiRoutes.ResolveAsync(_db.Object, _protector.Object, AiCapability.Image, default);
        image.ErrorCode.Should().Be(ResultErrorCodes.AiDisabled);
        image.ErrorMessage.Should().Contain("tắt sinh ảnh");
        (await AiRoutes.IsDisabledAsync(_db.Object, AiCapability.Image, default)).Should().BeTrue();
        (await AiRoutes.ResolveAsync(_db.Object, _protector.Object, AiCapability.Text, default)).IsSuccess
            .Should().BeTrue("chỉ tắt tuyến Ảnh");
        _audit.Should().ContainSingle(a => a.Action == "AI_ROUTE_DISABLED");

        (await Send(true)).Value!.IsEnabled.Should().BeTrue();
        (await AiRoutes.ResolveAsync(_db.Object, _protector.Object, AiCapability.Image, default)).IsSuccess.Should().BeTrue();
        _audit.Should().Contain(a => a.Action == "AI_ROUTE_ENABLED");
    }

    [Fact]
    public async Task SetEnabled_WithoutRoute_IsValidation_StaleVersion_IsConflict()
    {
        var handler = new SetAiRouteEnabledCommandHandler(_db.Object);
        (await handler.Handle(new(AiCapability.Image, new SetAiRouteEnabledRequest(false, null), Guid.NewGuid()), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await AiRoutes.IsDisabledAsync(_db.Object, AiCapability.Image, default)).Should().BeFalse("chưa có tuyến là chưa đặt, không phải tắt");

        var oa = OpenAi();
        Credentials(oa);
        Route(AiCapability.Image, oa);
        (await handler.Handle(new(AiCapability.Image, new SetAiRouteEnabledRequest(false, Version: 42), Guid.NewGuid()), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _routes.Single().IsEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task Delete_ApiInRoute_ReturnsConflict()
    {
        var cred = OpenAi();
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
        var cred = OpenAi();
        Credentials(cred);
        Route(AiCapability.Image, cred);
        var handler = new UpdateAiProviderCredentialCommandHandler(_db.Object, _protector.Object, _validator.Object);

        var keep = await handler.Handle(new(cred.Id, new UpdateAiProviderCredentialRequest(
            "OA đổi tên", null, "   ", "gpt-5-mini-new", "gpt-image-2", true)), default);
        keep.IsSuccess.Should().BeTrue();
        cred.ApiKeyEncrypted.Should().Be("enc:oa-key");
        keep.Value!.RouteUses.Should().ContainSingle(u => u.Capability == AiCapability.Image && !u.IsFallback);
        _validator.VerifyNoOtherCalls();

        (await handler.Handle(new(cred.Id, new UpdateAiProviderCredentialRequest(
            "OA", null, "••••token", "gpt-5-mini-new", "gpt-image-2", true)), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await handler.Handle(new(cred.Id, new UpdateAiProviderCredentialRequest(
            "OA", null, null, "gpt-5-mini-new", "gpt-image-2", false)), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await handler.Handle(new(cred.Id, new UpdateAiProviderCredentialRequest(
            "OA", null, null, "gpt-5-mini-new", null, true)), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task UpdateRoute_ValidatesApis_ThenSavesRouteWithAudit()
    {
        var gemini = Gemini();
        var textOnly = Gemini("enc:t");
        var off = Gemini(enabled: false);
        var oa = OpenAi();
        var cf = LegacyCloudflare();
        Credentials(gemini, textOnly, off, oa, cf);
        var handler = new UpdateAiRouteCommandHandler(_db.Object);
        Task<Result<AiRouteDto>> Send(AiCapability cap, Guid primary, Guid? fallback) =>
            handler.Handle(new(cap, new UpdateAiRouteRequest(primary, fallback, null), Guid.NewGuid()), default);

        (await Send(AiCapability.Text, gemini.Id, gemini.Id)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await Send(AiCapability.Text, off.Id, null)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await Send(AiCapability.Image, textOnly.Id, null)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await Send(AiCapability.Text, cf.Id, null)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        // Plan 28: tuyến Dịch đã gộp vào AI, kể cả API hợp lệ cũng không đặt được
        (await Send(AiCapability.Translation, gemini.Id, null)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        _routes.Should().BeEmpty();

        var ok = await Send(AiCapability.Text, gemini.Id, oa.Id);

        ok.IsSuccess.Should().BeTrue();
        _routes.Should().ContainSingle(r => r.Capability == AiCapability.Text && r.PrimaryCredentialId == gemini.Id
            && r.FallbackCredentialId == oa.Id);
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
    public async Task Create_Cloudflare_IsRejected_WithoutCallingProvider()
    {
        var handler = new CreateAiProviderCredentialCommandHandler(_db.Object, _protector.Object, _validator.Object);

        var result = await handler.Handle(new CreateAiProviderCredentialCommand(
            new CreateAiProviderCredentialRequest("CF", "Cloudflare", null, "token", "@cf/meta/llama", null)), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        _validator.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Create_ValidOpenAiWithImageModel_StoresEncryptedKey_AndReturnsOnlyHint()
    {
        var store = new List<AiProviderCredential>();
        var set = DbSetMockHelper.CreateDbSetMock(store);
        _db.Setup(d => d.AiProviderCredentials).Returns(set);
        _validator.Setup(v => v.ValidateCredentialsAsync("OpenAI", "secret-token-9876", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<bool>.Success(true));
        var handler = new CreateAiProviderCredentialCommandHandler(_db.Object, _protector.Object, _validator.Object);

        var result = await handler.Handle(new CreateAiProviderCredentialCommand(
            new CreateAiProviderCredentialRequest("OA", "OpenAI", null, "secret-token-9876", "gpt-5-mini", "gpt-image-2")), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.KeyHint.Should().Be("••••9876");
        result.Value.ImageModel.Should().Be("gpt-image-2");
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
        _validator.Setup(v => v.ValidateCredentialsAsync("OpenAI", "secret-token-9876", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<bool>.Success(true));
        var handler = new CreateAiProviderCredentialCommandHandler(_db.Object, _protector.Object, _validator.Object);
        CreateAiProviderCredentialRequest Req(int? days) => new("OA", "OpenAI", null, "secret-token-9876", "gpt-5-mini", null,
            AiKeyDataUse.PaidNoTraining, days);

        var bad = await handler.Handle(new CreateAiProviderCredentialCommand(Req(-1)), default);
        bad.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        _validator.Verify(v => v.ValidateCredentialsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

        var ok = await handler.Handle(new CreateAiProviderCredentialCommand(Req(30)), default);
        ok.Value!.DataUse.Should().Be(AiKeyDataUse.PaidNoTraining);
        ok.Value.LogRetentionDays.Should().Be(30);
    }
}
