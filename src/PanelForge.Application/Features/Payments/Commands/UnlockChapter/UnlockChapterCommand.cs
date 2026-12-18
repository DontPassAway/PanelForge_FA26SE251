using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Catalog;
using PanelForge.Application.Features.Payments.Common;
using PanelForge.Application.Features.Payments.Models;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Payments.Commands.UnlockChapter;

public sealed record UnlockChapterCommand(
    Guid UserId,
    UnlockChapterRequest Request
) : IRequest<Result<UnlockChapterResponse>>;

public sealed class UnlockChapterCommandHandler : IRequestHandler<UnlockChapterCommand, Result<UnlockChapterResponse>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly DefaultBankSettings _defaultBank;

    public UnlockChapterCommandHandler(IPanelForgeDbContext db, DefaultBankSettings defaultBank)
    {
        _db = db;
        _defaultBank = defaultBank;
    }

    private static Result<UnlockChapterResponse> PriceChanged(int expected, int current) =>
        Result<UnlockChapterResponse>.Failure(
            $"Giá ấn bản đã thay đổi (kỳ vọng {expected:N0}đ, hiện tại {current:N0}đ). Vui lòng tải lại.",
            ResultErrorCodes.PriceChanged);

    private const int MaxAttempts = 3;

    /// <summary>
    /// RDR-13: mở khóa idempotent theo (độc giả, chương, ngôn ngữ). Hai request mở khóa cùng lúc cùng qua bước
    /// "đã mở khóa chưa?": request về sau đụng unique index của quyền đọc hoặc xmin của Ví khi lưu → đọc lại từ đầu,
    /// lúc đó thấy đã mở khóa và trả 200 mà không trừ tiền lần hai.
    /// </summary>
    public async Task<Result<UnlockChapterResponse>> Handle(UnlockChapterCommand command, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await HandleOnceAsync(command, ct);
            }
            catch (DbUpdateException) when (attempt < MaxAttempts && _db is DbContext efDb)
            {
                efDb.ChangeTracker.Clear();
            }
            catch (DbUpdateException)
            {
                return Result<UnlockChapterResponse>.Failure(
                    "Ví đang được cập nhật bởi một giao dịch khác. Vui lòng thử lại.", ResultErrorCodes.Conflict);
            }
        }
    }

    private async Task<Result<UnlockChapterResponse>> HandleOnceAsync(UnlockChapterCommand command, CancellationToken ct)
    {
        var req = command.Request;
        var language = ContentLanguages.Normalize(req.Language);
        if (language is null)
            return Result<UnlockChapterResponse>.Failure("Ngôn ngữ không được hỗ trợ.", ResultErrorCodes.Validation);
        var chapter = await _db.Chapters
            .Include(c => c.Series)
            .FirstOrDefaultAsync(c => c.Id == req.ChapterId && !c.IsDeleted, ct);

        if (chapter == null)
            return Result<UnlockChapterResponse>.Failure("Không tìm thấy chương truyện.", ResultErrorCodes.NotFound);

        var now = DateTime.UtcNow;
        if (!chapter.IsVisibleToReaders(now))
            return Result<UnlockChapterResponse>.Failure("Chương truyện chưa được phát hành.", ResultErrorCodes.NotFound);

        if (!(await ChapterReadAccess.AvailableLanguagesAsync(_db, chapter.Id, ct, now)).Contains(language))
            return Result<UnlockChapterResponse>.Failure(ChapterReadAccess.LanguageUnavailableMessage, ResultErrorCodes.EditionNotPublished);

        var wallet = await _db.ReaderWallets
            .FirstOrDefaultAsync(w => w.UserId == command.UserId && !w.IsDeleted, ct);

        if (wallet == null)
        {
            wallet = ReaderWallet.Create(command.UserId, 0m);
            _db.ReaderWallets.Add(wallet);
        }

        var terms = await ChapterReadAccess.EditionTermsAsync(_db, chapter.Id, language, ct);
        int currentPriceVnd = terms.IsPaid ? (int)terms.PriceVnd : 0;
        if (terms.IsConfigured && terms.IsPaid)
        {
            if (req.ExpectedPriceVnd is null)
                return Result<UnlockChapterResponse>.Failure("Vui lòng gửi giá ấn bản đã hiển thị (expectedPriceVnd) để xác nhận mở khóa.", ResultErrorCodes.Validation);
            if (req.ExpectedPriceVnd != currentPriceVnd)
                return PriceChanged(req.ExpectedPriceVnd.Value, currentPriceVnd);
        }

        // Đã mở khóa trước đó
        var alreadyUnlocked = await _db.ChapterEntitlements
            .AnyAsync(e => e.UserId == command.UserId && e.ChapterId == chapter.Id && e.Language == language && !e.IsDeleted, ct);

        if (alreadyUnlocked)
        {
            var balVnd = (int)wallet.BalanceVnd;
            return Result<UnlockChapterResponse>.Success(new UnlockChapterResponse(
                ChapterId: chapter.Id.ToString(),
                Success: true,
                RemainingCoins: balVnd / 100,
                RemainingBalanceVnd: balVnd,
                Message: "Chương này đã được mở khóa trước đó.",
                IsPermanent: true
            ));
        }

        // Ấn bản miễn phí: cấp quyền đọc 0đ. Không còn gói VIP (spec Q4, OPS-11): trả phí là phải mua đúng ấn bản.
        // BR-33: loại & giá theo ấn bản ngôn ngữ đang mở khóa; ấn bản chưa cấu hình (D4) không mở khóa được.
        if (!terms.IsConfigured)
            return Result<UnlockChapterResponse>.Failure("Ấn bản này chưa được Publisher đặt giá.", ResultErrorCodes.Validation);

        if (!terms.IsPaid)
        {
            if (req.ExpectedPriceVnd is { } expected && expected != 0)
                return PriceChanged(expected, 0);
            var freeEntitlement = ChapterEntitlement.Create(
                userId: command.UserId,
                chapterId: chapter.Id,
                seriesId: chapter.SeriesId,
                workspaceId: chapter.Series.WorkspaceId,
                pricePaidVnd: 0m,
                language: language
            );
            _db.ChapterEntitlements.Add(freeEntitlement);
            await _db.SaveChangesAsync(ct);

            var balVnd = (int)wallet.BalanceVnd;
            const string msg = "Chương truyện miễn phí, đã mở khóa thành công!";

            return Result<UnlockChapterResponse>.Success(new UnlockChapterResponse(
                ChapterId: chapter.Id.ToString(),
                Success: true,
                RemainingCoins: balVnd / 100,
                RemainingBalanceVnd: balVnd,
                Message: msg,
                IsPermanent: true
            ));
        }

        // Ấn bản trả phí: trừ đúng price_vnd hiện hành của ấn bản (BR-33.4) — không tin giá client gửi lên.
        int priceVnd = (int)terms.PriceVnd;

        if (wallet.BalanceVnd < priceVnd)
        {
            int missing = priceVnd - (int)wallet.BalanceVnd;
            return Result<UnlockChapterResponse>.Failure(
                $"Số dư trong Ví không đủ để mở khóa chương (thiếu {missing:N0}đ). Vui lòng nạp thêm.",
                ResultErrorCodes.Validation
            );
        }

        wallet.DeductBalance(priceVnd);

        string orderCode = await OrderCodeGenerator.GenerateUniqueAsync(_db, ct);
        var bank = await PlatformBank.CurrentAsync(_db, _defaultBank, ct);
        var transaction = PaymentTransaction.Create(
            userId: command.UserId,
            orderCode: orderCode,
            type: PaymentTransactionType.ChapterUnlock,
            amountVnd: priceVnd,
            qrImageUrl: "",
            bankBin: bank.Bin,
            bankAccountNo: bank.AccountNo,
            bankAccountName: bank.AccountName,
            workspaceId: chapter.Series.WorkspaceId,
            seriesId: chapter.SeriesId,
            chapterId: chapter.Id,
            language: language
        );
        transaction.Approve(command.UserId, DateTime.UtcNow);
        _db.PaymentTransactions.Add(transaction);

        var entitlement = ChapterEntitlement.Create(
            userId: command.UserId,
            chapterId: chapter.Id,
            seriesId: chapter.SeriesId,
            workspaceId: chapter.Series.WorkspaceId,
            pricePaidVnd: priceVnd,
            transactionId: transaction.Id,
            language: language
        );
        _db.ChapterEntitlements.Add(entitlement);

        await _db.SaveChangesAsync(ct);

        var remainingBalance = (int)wallet.BalanceVnd;
        return Result<UnlockChapterResponse>.Success(new UnlockChapterResponse(
            ChapterId: chapter.Id.ToString(),
            Success: true,
            RemainingCoins: remainingBalance / 100,
            RemainingBalanceVnd: remainingBalance,
            Message: $"Đã trừ {priceVnd:N0}đ trong Ví. Mở khóa vĩnh viễn thành công!",
            IsPermanent: true
        ));
    }
}
