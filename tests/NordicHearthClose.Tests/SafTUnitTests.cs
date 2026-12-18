using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using NordicHearthClose.Api.Configuration;
using NordicHearthClose.Api.SafT;
using NordicHearthClose.Tests.Infrastructure;

namespace NordicHearthClose.Tests;

public sealed class SafTFormatTests
{
    [Theory]
    [InlineData(0L, "0.00")]
    [InlineData(5L, "0.05")]
    [InlineData(10010L, "100.10")]
    [InlineData(123456789012L, "1234567890.12")]
    public void Amounts_have_two_decimals(long ore, string expected) => Assert.Equal(expected, SafTFormat.Amount(ore));

    [Fact]
    public void Formatting_ignores_the_current_culture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            // Decimal comma and "." as the time separator.
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fi-FI");
            var instant = new DateTimeOffset(2026, 6, 10, 22, 5, 9, TimeSpan.Zero);

            Assert.Equal("277.00", SafTFormat.Amount(27700));
            Assert.Equal("25.00", SafTFormat.Percent(2500));
            Assert.Equal("2026-06-11", SafTFormat.Date(instant));
            Assert.Equal("00:05:09", SafTFormat.Time(instant)); // CEST, UTC+2
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Article_group_ids_fit_35_characters_and_stay_distinct()
    {
        var longest = new string('K', 119);

        Assert.Equal("AG-Main Courses", SafTCodes.ArticleGroupIdFor("Main Courses"));
        Assert.Equal(35, SafTCodes.ArticleGroupIdFor(longest + "A").Length);
        Assert.NotEqual(SafTCodes.ArticleGroupIdFor(longest + "A"), SafTCodes.ArticleGroupIdFor(longest + "B"));
        Assert.NotEqual(SafTCodes.ArticleGroupIdFor("Bell\u0007"), SafTCodes.ArticleGroupIdFor("Bell\u0008"));
    }

    [Fact]
    public void Unmapped_vat_rate_is_an_error_not_a_guess() =>
        Assert.Throws<SafTExportException>(() => SafTCodes.VatCodeFor(1200));

    [Theory]
    [InlineData("04001", true)]
    [InlineData("04021", true)]
    [InlineData("04999", true)]
    [InlineData("04022", false)]
    [InlineData("4006", false)]
    [InlineData("", false)]
    public void Article_group_codes_must_be_on_the_official_list(string code, bool valid) =>
        Assert.Equal(valid, SafTOptions.IsArticleGroupCode(code));
}

/// <summary>The pinned XSD download, with a fake network.</summary>
public sealed class PinnedDownloadTests : IDisposable
{
    private const string Url = "https://example.test/schema.xsd";
    private static readonly byte[] Content = "<schema/>"u8.ToArray();
    private static readonly string ContentHash = Convert.ToHexStringLower(SHA256.HashData(Content));

    private readonly string _cache = Directory.CreateTempSubdirectory("nhc-xsd-").FullName;

    public void Dispose() => Directory.Delete(_cache, recursive: true);

    [Fact]
    public async Task Downloads_once_then_uses_the_cache()
    {
        var network = new FakeNetwork(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Content) });

        Assert.Equal(Content, await Download(network).GetAsync());
        Assert.Equal(Content, await Download(network).GetAsync());

        Assert.Equal(1, network.Requests);
    }

    [Fact]
    public async Task Replaces_a_corrupted_cache_entry()
    {
        await File.WriteAllTextAsync(Path.Combine(_cache, ContentHash + ".xsd"), "corrupted");
        var network = new FakeNetwork(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Content) });

        Assert.Equal(Content, await Download(network).GetAsync());
        Assert.Equal(1, network.Requests);
    }

    [Fact]
    public async Task Wrong_hash_is_a_clear_error_and_is_not_cached()
    {
        var network = new FakeNetwork(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("changed") });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Download(network).GetAsync());

        Assert.Contains(Url, error.Message);
        Assert.Contains($"expected {ContentHash}", error.Message);
        Assert.Empty(Directory.GetFiles(_cache));
    }

    [Fact]
    public async Task No_network_is_a_clear_error()
    {
        var network = new FakeNetwork(() => throw new HttpRequestException("No such host is known."));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Download(network).GetAsync());

        Assert.Contains($"Could not download the official SAF-T Cash Register XSD from {Url}", error.Message);
        Assert.Contains("No such host is known.", error.Message);
    }

    private PinnedDownload Download(FakeNetwork network) => new(new HttpClient(network), Url, ContentHash, _cache);

    private sealed class FakeNetwork(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(respond());
        }
    }
}
