using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Payments.Queries.GetSepayReconciliation;

namespace PanelForge.Infrastructure.ExternalServices.SePay;

// The v1 statement endpoint uses the same numeric transaction IDs as the webhook.
internal sealed class SepayTransactionsClient(HttpClient http, IConfiguration configuration) : ISepayTransactionsClient
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(configuration["SePay:ApiKey"]);

    public async Task<Result<IReadOnlyList<SepayExternalTx>>> FetchIncomingAsync(DateOnly date, CancellationToken ct)
    {
        var key = configuration["SePay:ApiKey"];
        if (string.IsNullOrWhiteSpace(key) || !Uri.TryCreate(configuration["SePay:BaseUrl"]?.TrimEnd('/') + "/",
                UriKind.Absolute, out var baseUri) || baseUri.Scheme != Uri.UriSchemeHttps)
            return Failure("Chưa cấu hình kết nối API SePay để lấy sao kê.");

        // Reconciliation uses UTC days. SePay statement timestamps use Vietnam time.
        var start = date.ToDateTime(new TimeOnly(7, 0));
        var end = start.AddDays(1).AddSeconds(-1);
        try
        {
            var incoming = new List<SepayExternalTx>();
            await ReadWindowAsync(baseUri, key, start, end, incoming, ct);
            return Result<IReadOnlyList<SepayExternalTx>>.Success(incoming);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidDataException ||
                                   ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return Failure("Không thể tải hoặc đọc sao kê SePay.");
        }
    }

    private async Task ReadWindowAsync(Uri baseUri, string key, DateTime start, DateTime end,
        List<SepayExternalTx> incoming, CancellationToken ct)
    {
        const int limit = 5000;
        var path = FormattableString.Invariant($"transactions/list?transaction_date_min={start:yyyy-MM-dd}%20{start:HH:mm:ss}&transaction_date_max={end:yyyy-MM-dd}%20{end:HH:mm:ss}&limit={limit}");
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var statement = await response.Content.ReadFromJsonAsync<Statement>(ct);
        if (statement is not { Status: 200, Transactions: { } rows })
            throw new InvalidDataException("Sao kê SePay thiếu dữ liệu.");

        if (rows.Count < limit)
        {
            incoming.AddRange(rows.Where(t => t.AmountIn > 0)
                .Select(t => new SepayExternalTx(t.Id, t.ReferenceNumber, t.Code ?? string.Empty, t.AmountIn)));
            return;
        }

        // A full v1 response can be truncated. Read disjoint, second-precision windows.
        if (start == end)
            throw new InvalidDataException("Số giao dịch trong một giây vượt giới hạn sao kê SePay.");
        var middle = start.AddSeconds((long)(end - start).TotalSeconds / 2);
        await ReadWindowAsync(baseUri, key, start, middle, incoming, ct);
        await ReadWindowAsync(baseUri, key, middle.AddSeconds(1), end, incoming, ct);
    }

    private static Result<IReadOnlyList<SepayExternalTx>> Failure(string message) =>
        Result<IReadOnlyList<SepayExternalTx>>.Failure(message);

    private sealed record Statement(int Status, List<Transaction>? Transactions);
    private sealed record Transaction([property: JsonRequired] long Id, string? Code,
        [property: JsonPropertyName("reference_number")] string? ReferenceNumber,
        [property: JsonRequired, JsonPropertyName("amount_in")] decimal AmountIn);
}
