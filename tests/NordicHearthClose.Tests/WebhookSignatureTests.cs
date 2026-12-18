using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NordicHearthClose.Tests.Infrastructure;
using static NordicHearthClose.Tests.Infrastructure.WebhookRequests;

namespace NordicHearthClose.Tests;

/// <summary>
/// Every authentication failure must look identical to the caller (401 invalid_signature);
/// the specific reason appears only in a Warning log without the secret or the signature.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class WebhookSignatureTests(PostgresFixture database) : IAsyncLifetime
{
    private const string WrongSecret = "a-different-secret-that-is-long-enough-xyz";
    // The server's clock stands still, so the tolerance boundary does not move while a request
    // is in flight. Started at real time because the other tests sign with the real clock.
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private ApiFactory _factory = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        await database.ResetAsync();
        _factory = new ApiFactory(database.ConnectionString, ApiFactory.ValidSecret, timeProvider: _clock);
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
        var request = Signed(ValidPayload(), secret: WrongSecret);

        await AssertRejected(request, "InvalidSignature");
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

        await AssertRejected(request, "InvalidSignature");
    }

    [Theory]
    [InlineData(-301)]
    [InlineData(301)]
    public async Task Timestamp_outside_300_seconds_returns_401(int offsetSeconds)
    {
        var timestamp = _clock.GetUtcNow().ToUnixTimeSeconds() + offsetSeconds;

        await AssertRejected(Signed(ValidPayload(), timestamp: timestamp), "TimestampOutOfTolerance");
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

        await AssertRejected(request, "MissingHeaders");
    }

    [Theory]
    [InlineData("not-a-number")]
    [InlineData("-1700000000")]
    [InlineData("1.5")]
    public async Task Non_numeric_timestamp_returns_401(string timestamp)
    {
        var request = Unsigned(Serialize(ValidPayload()), timestamp, "sha256=" + new string('0', 64));

        await AssertRejected(request, "InvalidTimestamp");
    }

    [Theory]
    [InlineData("md5=0123")]
    [InlineData("sha256=zz")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000")]
    public async Task Malformed_signature_returns_401(string signature)
    {
        var request = Unsigned(Serialize(ValidPayload()), DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), signature);

        await AssertRejected(request, "InvalidSignature");
    }

    private async Task AssertRejected(HttpRequestMessage request, string expectedLoggedReason)
    {
        var sentSignature = request.Headers.TryGetValues("X-NH-Signature", out var values) ? values.Single() : null;
        _factory.Logs.Clear();

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var body = await response.ReadJsonAsync();
        Assert.Equal("invalid_signature", body.GetProperty("error_code").GetString());
        Assert.Equal("Signature verification failed.", body.GetProperty("message").GetString());

        var logs = _factory.Logs.Entries;
        var warning = Assert.Single(logs, l => l.Level == LogLevel.Warning && l.Message.StartsWith("Rejected webhook signature", StringComparison.Ordinal));
        Assert.Equal($"Rejected webhook signature: {expectedLoggedReason}", warning.Message);

        foreach (var entry in logs)
        {
            Assert.DoesNotContain(ApiFactory.ValidSecret, entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(WrongSecret, entry.Message, StringComparison.Ordinal);
            if (sentSignature is { Length: > 8 })
            {
                Assert.DoesNotContain(sentSignature, entry.Message, StringComparison.Ordinal);
                Assert.DoesNotContain(sentSignature["sha256=".Length..], entry.Message, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
