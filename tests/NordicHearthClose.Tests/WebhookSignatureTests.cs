using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NordicHearthClose.Tests.Infrastructure;
using static NordicHearthClose.Tests.Infrastructure.WebhookRequests;

namespace NordicHearthClose.Tests;

[Collection(PostgresCollection.Name)]
public sealed class WebhookSignatureTests(PostgresFixture database) : IAsyncLifetime
{
    private ApiFactory _factory = null!;
    private HttpClient _client = null!;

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

        await using var db = database.CreateDbContext();
        Assert.Equal(0, await db.SalesTransactions.CountAsync());
    }

    [Fact]
    public async Task Signature_from_another_secret_returns_401()
    {
        var response = await _client.SendAsync(Signed(ValidPayload(), secret: "a-different-secret-that-is-long-enough-xyz"));

        await AssertUnauthorized(response, "invalid_signature");
    }

    [Fact]
    public async Task Body_changed_after_signing_returns_401()
    {
        var body = Serialize(ValidPayload());
        var signed = Signed(body);
        var tampered = Encoding.UTF8.GetBytes(Utf8(body).Replace("34700", "34800"));
        var request = Unsigned(
            tampered,
            signed.Headers.GetValues("X-NH-Timestamp").Single(),
            signed.Headers.GetValues("X-NH-Signature").Single());

        await AssertUnauthorized(await _client.SendAsync(request), "invalid_signature");
    }

    [Theory]
    [InlineData(-301)]
    [InlineData(301)]
    public async Task Timestamp_outside_300_seconds_returns_401(int offsetSeconds)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + offsetSeconds;

        var response = await _client.SendAsync(Signed(ValidPayload(), timestamp: timestamp));

        await AssertUnauthorized(response, "signature_timestamp_out_of_tolerance");
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Missing_signature_headers_return_401(bool withTimestamp, bool withSignature)
    {
        var request = Unsigned(
            Serialize(ValidPayload()),
            withTimestamp ? DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString() : null,
            withSignature ? "sha256=" + new string('0', 64) : null);

        await AssertUnauthorized(await _client.SendAsync(request), "missing_signature_headers");
    }

    [Theory]
    [InlineData("not-a-number")]
    [InlineData("-1700000000")]
    [InlineData("1.5")]
    public async Task Non_numeric_timestamp_returns_401(string timestamp)
    {
        var request = Unsigned(Serialize(ValidPayload()), timestamp, "sha256=" + new string('0', 64));

        await AssertUnauthorized(await _client.SendAsync(request), "invalid_signature_timestamp");
    }

    [Theory]
    [InlineData("md5=0123")]
    [InlineData("sha256=zz")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000")]
    public async Task Malformed_signature_returns_401(string signature)
    {
        var request = Unsigned(Serialize(ValidPayload()), DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), signature);

        await AssertUnauthorized(await _client.SendAsync(request), "invalid_signature");
    }

    private static async Task AssertUnauthorized(HttpResponseMessage response, string expectedCode)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(expectedCode, (await response.ReadJsonAsync()).GetProperty("error_code").GetString());
    }
}
