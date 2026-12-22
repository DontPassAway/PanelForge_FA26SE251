using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using PanelForge.Infrastructure.ExternalServices.SePay;
using Xunit;

namespace PanelForge.UnitTests.Application.Payments;

public class SepayTransactionsClientTests
{
    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task Statement_UsesProviderIdAndReturnsOnlyIncoming(HttpStatusCode status)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SePay:BaseUrl"] = "https://example.test/userapi/",
            ["SePay:ApiKey"] = "test-token"
        }).Build();
        using var http = new HttpClient(new StatementHandler(status));
        var result = await new SepayTransactionsClient(http, config).FetchIncomingAsync(new(2026, 12, 18), default);
        result.IsSuccess.Should().Be(status == HttpStatusCode.OK);
        if (result.IsSuccess)
        {
            var row = result.Value!.Single();
            row.Id.Should().Be(123);
            row.ReferenceCode.Should().Be("FT456");
            row.AmountVnd.Should().Be(20000);
        }
    }

    private sealed class StatementHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            request.RequestUri!.AbsolutePath.Should().Be("/userapi/transactions/list");
            request.Headers.Authorization!.ToString().Should().Be("Bearer test-token");
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent("""
                    {"status":200,"transactions":[
                      {"id":"123","reference_number":"FT456","amount_in":"20000.00"},
                      {"id":"124","amount_in":"0.00"}]}
                    """, Encoding.UTF8, "application/json")
            });
        }
    }
}
