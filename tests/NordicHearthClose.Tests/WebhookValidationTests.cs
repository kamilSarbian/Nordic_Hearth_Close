using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NordicHearthClose.Tests.Infrastructure;
using static NordicHearthClose.Tests.Infrastructure.WebhookRequests;

namespace NordicHearthClose.Tests;

[Collection(PostgresCollection.Name)]
public sealed class WebhookValidationTests(PostgresFixture database) : IAsyncLifetime
{
    private ApiFactory _factory = null!;
    private HttpClient _client = null!;

    public static TheoryData<string, string> InvalidPayloads => new()
    {
        { "lines_sum_differs_from_total", "order_total_mismatch" },
        { "total_differs_from_payment_amount", "payment_amount_mismatch" },
        { "line_total_not_price_times_quantity", "line_total_mismatch" },
        { "unsupported_event_type", "unsupported_event_type" },
        { "currency_sek", "unsupported_currency" },
        { "quantity_zero", "invalid_quantity" },
        { "quantity_100", "invalid_quantity" },
        { "no_lines", "no_lines" },
        { "bad_order_type", "invalid_order_type" },
        { "bad_public_order_number", "invalid_public_order_number" },
        { "occurred_at_without_offset", "invalid_timestamp" },
        { "missing_payment", "missing_field" },
        { "bad_event_id", "invalid_event_id" },
        { "unknown_provider", "unsupported_payment_provider" },
        { "duplicate_line_position", "duplicate_line_position" },
    };

    public async Task InitializeAsync()
    {
        await database.ResetAsync();
        _factory = new ApiFactory(database.ConnectionString, ApiFactory.ValidSecret);
        _client = _factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Theory]
    [MemberData(nameof(InvalidPayloads))]
    public async Task Invalid_payload_returns_422_with_stable_error_code_and_stores_nothing(string scenario, string expectedCode)
    {
        var payload = ValidPayload();
        Mutate(payload, scenario);

        var response = await _client.SendAsync(Signed(payload));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(expectedCode, (await response.ReadJsonAsync()).GetProperty("error_code").GetString());
        await using var db = database.CreateDbContext();
        Assert.Equal(0, await db.SalesTransactions.CountAsync());
    }

    [Theory]
    [InlineData("name", "Bell\u0007")]
    [InlineData("category", "Bell\u0007")]
    [InlineData("name", "Null\0")]
    [InlineData("name", "Delete\u007F")]
    [InlineData("name", "C1\u0080control")]
    [InlineData("category", "Not a character\uFFFE")]
    public async Task Control_and_non_xml_characters_return_422_and_store_nothing(string field, string value)
    {
        var payload = ValidPayload();
        payload.Lines()[1][field] = value;

        var response = await _client.SendAsync(Signed(payload));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.ReadJsonAsync();
        Assert.Equal("invalid_characters", body.GetProperty("error_code").GetString());
        Assert.Equal($"order.lines[1].{field}", body.GetProperty("field").GetString());
        await using var db = database.CreateDbContext();
        Assert.Equal(0, await db.SalesTransactions.CountAsync());
    }

    [Fact]
    public async Task Tab_line_breaks_and_emoji_in_text_are_accepted()
    {
        var payload = ValidPayload();
        payload.Lines()[0]["name"] = "Smørbrød\t1\r\n🍔";

        var response = await _client.SendAsync(Signed(payload));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Fractional_amount_is_rejected_as_malformed_json()
    {
        var payload = ValidPayload();
        payload.Order()["total_amount"] = 347.00m;

        var response = await _client.SendAsync(Signed(payload));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("malformed_json", (await response.ReadJsonAsync()).GetProperty("error_code").GetString());
    }

    [Fact]
    public async Task Signed_non_json_body_returns_400()
    {
        var response = await _client.SendAsync(Signed(Encoding.UTF8.GetBytes("not json")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static void Mutate(Dictionary<string, object?> payload, string scenario)
    {
        var order = payload.Order();
        var payment = payload.Payment();
        var lines = payload.Lines();
        switch (scenario)
        {
            case "lines_sum_differs_from_total":
                order["total_amount"] = 34800L;
                payment["amount"] = 34800L;
                break;
            case "total_differs_from_payment_amount":
                payment["amount"] = 34800L;
                break;
            case "line_total_not_price_times_quantity":
                lines[0]["line_total_amount"] = 21700L;
                order["total_amount"] = 34600L;
                payment["amount"] = 34600L;
                break;
            case "unsupported_event_type":
                payload["event_type"] = "payment.refunded";
                break;
            case "currency_sek":
                order["currency"] = "SEK";
                break;
            case "quantity_zero":
                lines[0]["quantity"] = 0;
                break;
            case "quantity_100":
                lines[0]["quantity"] = 100;
                break;
            case "no_lines":
                lines.Clear();
                break;
            case "bad_order_type":
                order["order_type"] = "delivery";
                break;
            case "bad_public_order_number":
                order["public_order_number"] = "ROA-123";
                break;
            case "occurred_at_without_offset":
                payload["occurred_at"] = "2026-12-17T12:00:00";
                break;
            case "missing_payment":
                payload.Remove("payment");
                break;
            case "bad_event_id":
                payload["event_id"] = "not-a-uuid";
                break;
            case "unknown_provider":
                payment["provider"] = "vipps";
                break;
            case "duplicate_line_position":
                lines[1]["position"] = 1;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null);
        }
    }
}
