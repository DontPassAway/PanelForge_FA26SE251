using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Application.Features.Payments.Commands.ApprovePayment;
using PanelForge.Application.Features.Payments.Commands.CreateTopup;
using PanelForge.Application.Features.Payments.Commands.RejectPayment;
using PanelForge.Application.Features.Payments.Commands.UpdateStudioBankAccount;
using PanelForge.Application.Features.Payments.Models;
using PanelForge.Application.Features.Payments.Queries.GetStudioBankAccount;
using PanelForge.Application.Features.Payments.Queries.GetWorkspacePayments;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Payments;

/// <summary>
/// Q52 (Kiên chốt 2026-12-09): Studio có tài khoản ngân hàng riêng nhận tiền mở khoá chương, tách khỏi tài khoản nền tảng
/// của Admin. Producer/Owner cấu hình (2FA, append-only, audit) và đối soát; Publisher của Studio chỉ xem.
/// </summary>
public class StudioBankAccountTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly User _owner;
    private readonly User _producer;
    private readonly User _publisher;
    private readonly User _writer;
    private readonly Guid _readerId = Guid.NewGuid();
    private readonly StudioWorkspace _studio;
    private readonly Chapter _paidChapter;

    public StudioBankAccountTests()
    {
        _owner = NewUser("owner@studio.vn", twoFactor: true);
        _producer = NewUser("producer@studio.vn", twoFactor: true);
        _publisher = NewUser("publisher@studio.vn", twoFactor: true);
        _writer = NewUser("writer@studio.vn", twoFactor: true);

        _studio = StudioWorkspace.Create("Studio Moon", _owner.Id);
        _db.StudioWorkspaces.Add(_studio);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(_studio.Id, _producer.Id, WorkspaceRole.Producer),
            WorkspaceMember.Create(_studio.Id, _publisher.Id, WorkspaceRole.Publisher),
            WorkspaceMember.Create(_studio.Id, _writer.Id, WorkspaceRole.Writer));

        var series = DomainSeries.Create(_studio.Id, "Moon Blade", ReadingDirection.RightToLeft, "Synopsis", "Fantasy");
        _db.Series.Add(series);
        _paidChapter = Chapter.Create(series.Id, 1, "Trả phí");
        typeof(Chapter).GetProperty(nameof(Chapter.Status))!.SetValue(_paidChapter, ChapterStatus.HandedOffAndPublished);
        typeof(Chapter).GetProperty(nameof(Chapter.PublishedAt))!.SetValue(_paidChapter, DateTime.UtcNow.AddDays(-1));
        _db.Chapters.Add(_paidChapter);
        TestEditions.Monetize(_db, _paidChapter.Id, isPaid: true, priceVnd: 15000m);
        _db.SaveChanges();
    }

    private User NewUser(string email, bool twoFactor)
    {
        var user = User.Create(email, email.Split('@')[0]);
        if (twoFactor)
        {
            user.SetTwoFactorSecret("JBSWY3DPEHPK3PXP");
            user.EnableTwoFactor();
        }
        _db.Users.Add(user);
        _db.SaveChanges();
        return user;
    }

    private static ITotpService Totp(long step = 1000)
    {
        var mock = new Mock<ITotpService>();
        mock.Setup(t => t.MatchTimeStep(It.IsAny<string>(), "123456")).Returns(step);
        return mock.Object;
    }

    private Task<Result<PlatformBankAccountDto>> Update(Guid userId, string accountNo = "1122334455", long step = 1000) =>
        new UpdateStudioBankAccountCommandHandler(_db, Totp(step)).Handle(new UpdateStudioBankAccountCommand(
            userId, _studio.Id, "970422", "MB Bank", accountNo, "studio moon", "123456"), default);

    private Task<Result<TopupResponse>> UnlockOrder() =>
        new CreateTopupCommandHandler(_db, new DefaultBankSettings())
            .Handle(new CreateTopupCommand(_readerId, new TopupRequest(ChapterId: _paidChapter.Id, Purpose: "ChapterUnlock")), default);

    [Fact]
    public async Task Producer_And_Owner_UpdateAccount_AppendOnly_WithAudit()
    {
        (await Update(_producer.Id)).IsSuccess.Should().BeTrue();
        (await Update(_owner.Id, accountNo: "5566778899")).IsSuccess.Should().BeTrue();

        (await _db.StudioBankAccounts.CountAsync()).Should().Be(2, "append-only: đổi tài khoản thêm bản ghi mới");
        var dto = (await new GetStudioBankAccountQueryHandler(_db)
            .Handle(new GetStudioBankAccountQuery(_producer.Id, _studio.Id), default)).Value!;
        dto.Current!.AccountNo.Should().Be("5566778899");
        dto.History.Should().HaveCount(2);
        dto.CanEdit.Should().BeTrue();

        var audits = await _db.AuditLogs.Where(a => a.Action == UpdateStudioBankAccountCommandHandler.AuditAction).ToListAsync();
        audits.Should().HaveCount(2);
        audits.Should().OnlyContain(a => !a.Details!.Contains("1122334455"), "audit chỉ ghi 4 số cuối");
    }

    [Fact]
    public async Task Publisher_ReadsOnly_And_Writer_CannotRead()
    {
        (await Update(_producer.Id)).IsSuccess.Should().BeTrue();

        var publisherView = (await new GetStudioBankAccountQueryHandler(_db)
            .Handle(new GetStudioBankAccountQuery(_publisher.Id, _studio.Id), default)).Value!;
        publisherView.Current!.AccountNo.Should().Be("1122334455");
        publisherView.CanEdit.Should().BeFalse();

        var publisherUpdate = await Update(_publisher.Id, accountNo: "9999888877", step: 1001);
        publisherUpdate.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        (await new GetStudioBankAccountQueryHandler(_db).Handle(new GetStudioBankAccountQuery(_writer.Id, _studio.Id), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await new GetWorkspacePaymentsQueryHandler(_db).Handle(new GetWorkspacePaymentsQuery(_studio.Id, ViewerUserId: _writer.Id), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await new GetWorkspacePaymentsQueryHandler(_db).Handle(new GetWorkspacePaymentsQuery(_studio.Id, ViewerUserId: _publisher.Id), default))
            .IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task UpdateAccount_WithoutTwoFactor_IsForbidden()
    {
        var noTwoFactorProducer = NewUser("p2@studio.vn", twoFactor: false);
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_studio.Id, noTwoFactorProducer.Id, WorkspaceRole.Producer));
        await _db.SaveChangesAsync();

        (await Update(noTwoFactorProducer.Id)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await _db.StudioBankAccounts.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task UnlockOrder_WithoutStudioAccount_PaysPlatform_AndRequiresAutomaticConfirmation()
    {
        (await UnlockOrder()).IsSuccess.Should().BeTrue();
        var tx = await _db.PaymentTransactions.SingleAsync();
        tx.PaidToStudio.Should().BeFalse();
        tx.BankAccountNo.Should().Be(DefaultBankSettings.PlaceholderAccountNo);

        (await new ApprovePaymentCommandHandler(_db)
            .Handle(new ApprovePaymentCommand(_studio.Id, tx.Id, _producer.Id, CallerIsAdmin: false), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden, "tiền vào tài khoản nền tảng, Producer không thấy sao kê");
        (await new ApprovePaymentCommandHandler(_db)
            .Handle(new ApprovePaymentCommand(_studio.Id, tx.Id, Guid.NewGuid(), CallerIsAdmin: true), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task UnlockOrder_WithStudioAccount_PaysStudio_AndOnlyStudioProducerReviews()
    {
        (await Update(_producer.Id)).IsSuccess.Should().BeTrue();

        var order = (await UnlockOrder()).Value!;
        order.AccountNumber.Should().Be("1122334455");
        order.QrCodeUrl.Should().Contain("970422-1122334455");
        var tx = await _db.PaymentTransactions.SingleAsync();
        tx.PaidToStudio.Should().BeTrue();

        (await new ApprovePaymentCommandHandler(_db)
            .Handle(new ApprovePaymentCommand(_studio.Id, tx.Id, Guid.NewGuid(), CallerIsAdmin: true), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden, "Admin không thấy sao kê tài khoản Studio");
        (await new RejectPaymentCommandHandler(_db)
            .Handle(new RejectPaymentCommand(_studio.Id, tx.Id, _publisher.Id, "sai", CallerIsAdmin: false), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden, "Publisher chỉ xem");
        (await new ApprovePaymentCommandHandler(_db)
            .Handle(new ApprovePaymentCommand(_studio.Id, tx.Id, _producer.Id, CallerIsAdmin: false), default))
            .IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Summary_SplitsStudioAccountRevenue_AndRevenueByLanguage()
    {
        (await Update(_producer.Id)).IsSuccess.Should().BeTrue();
        (await UnlockOrder()).IsSuccess.Should().BeTrue();
        var studioTx = await _db.PaymentTransactions.SingleAsync();
        (await new ApprovePaymentCommandHandler(_db)
            .Handle(new ApprovePaymentCommand(_studio.Id, studioTx.Id, _producer.Id, CallerIsAdmin: false), default)).IsSuccess.Should().BeTrue();
        _db.PaymentTransactions.Add(ApprovedUnlock(20000, "en"));
        _db.PaymentTransactions.Add(ApprovedUnlock(5000, null));
        await _db.SaveChangesAsync();

        var summary = (await new GetWorkspacePaymentsQueryHandler(_db)
            .Handle(new GetWorkspacePaymentsQuery(_studio.Id, ViewerUserId: _producer.Id), default)).Value!.Summary;

        summary.TotalUnlockRevenueVnd.Should().Be(40000);
        summary.StudioAccountRevenueVnd.Should().Be(15000);
        summary.ByLanguage.Should().BeEquivalentTo(new[]
        {
            new PaymentLanguageRevenueDto("vi", 20000, 2),
            new PaymentLanguageRevenueDto("en", 20000, 1),
        }, "đơn cũ không ghi ngôn ngữ tính là bản gốc");
    }

    private PaymentTransaction ApprovedUnlock(decimal amount, string? language)
    {
        var tx = PaymentTransaction.Create(_readerId, $"PF{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}",
            PaymentTransactionType.ChapterUnlock, amount, "", "970436", "1", "X", workspaceId: _studio.Id,
            chapterId: _paidChapter.Id, language: language);
        tx.Approve(Guid.NewGuid());
        return tx;
    }

    [Fact]
    public async Task ChangingStudioAccount_DoesNotReuseOrderPrintedWithOldAccount()
    {
        (await Update(_producer.Id)).IsSuccess.Should().BeTrue();
        var first = (await UnlockOrder()).Value!;
        (await Update(_producer.Id, accountNo: "5566778899", step: 1001)).IsSuccess.Should().BeTrue();

        var second = (await UnlockOrder()).Value!;

        second.OrderId.Should().NotBe(first.OrderId);
        second.AccountNumber.Should().Be("5566778899");
    }
}
