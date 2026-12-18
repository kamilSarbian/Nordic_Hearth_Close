using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NordicHearthClose.Api.SafT;
using NordicHearthClose.Tests.Infrastructure;

namespace NordicHearthClose.Tests;

/// <summary>The three validation results, with small schemas in place of the download. No network.</summary>
[Collection(PostgresCollection.Name)]
public sealed class XsdValidationTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly string Accepting = Schema("""<xs:any processContents="skip" maxOccurs="unbounded"/>""");
    private static readonly string Rejecting = Schema("""<xs:element name="somethingElse" type="xs:string"/>""");

    private readonly FakeTimeProvider _clock = new(DemoHost.Start);

    public Task InitializeAsync() => postgres.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Valid()
    {
        await using var demo = await StartAsync(() => Accepting);
        await WaitUntilAvailable(demo);

        Assert.Equal("valid", await Export(demo));
        Assert.Equal("available", (await demo.Get("status")).GetProperty("xsd_validation").GetString());
    }

    [Fact]
    public async Task Invalid_is_reported_and_logged_and_the_file_is_still_returned()
    {
        await using var demo = await StartAsync(() => Rejecting);
        await WaitUntilAvailable(demo);

        Assert.Equal("invalid", await Export(demo));
        Assert.Contains(demo.Factory.Logs.Entries, e => e.Level == LogLevel.Error
            && e.Message.StartsWith("A generated SAF-T file does not match the XSD", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unavailable_while_the_download_fails_then_valid_after_a_retry()
    {
        string? content = null;
        await using var demo = await StartAsync(() => content, Sha256Of(Accepting));
        var xsd = demo.Factory.Services.GetRequiredService<CashRegisterXsd>();
        await DemoHost.Eventually(() => xsd.FailedAttempts == 1, "the first download to fail");
        Assert.Equal("unavailable", await Export(demo));

        content = Accepting;
        _clock.Advance(CashRegisterXsd.RetryDelay);
        await WaitUntilAvailable(demo);

        Assert.Equal("valid", await Export(demo));
    }

    [Fact]
    public async Task A_schema_with_another_hash_is_never_used()
    {
        await using var demo = await StartAsync(() => Accepting, Sha256Of(Rejecting));
        var xsd = demo.Factory.Services.GetRequiredService<CashRegisterXsd>();
        await DemoHost.Eventually(() => xsd.FailedAttempts == 1, "the download to be refused");

        Assert.Equal("unavailable", await Export(demo));
        Assert.Contains(demo.Factory.Logs.Entries, e => e.Message.EndsWith("it was not used", StringComparison.Ordinal));
    }

    private Task<DemoHost> StartAsync(Func<string?> xsd, string? sha256 = null) =>
        DemoHost.StartAsync(postgres.ConnectionString, _clock, xsd: xsd, xsdSha256: sha256);

    private static Task WaitUntilAvailable(DemoHost demo)
    {
        var xsd = demo.Factory.Services.GetRequiredService<CashRegisterXsd>();
        return DemoHost.Eventually(() => xsd.IsAvailable, "the XSD to load");
    }

    private static async Task<string?> Export(DemoHost demo)
    {
        var export = await demo.Get("export");
        Assert.Contains("<auditfile", export.GetProperty("xml").GetString(), StringComparison.Ordinal);
        return export.GetProperty("xsd_validation").GetString();
    }

    private static string Sha256Of(string content) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)));

    private static string Schema(string content) =>
        $"""
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="{SafTCashRegisterBuilder.Ns}" elementFormDefault="qualified">
          <xs:element name="auditfile"><xs:complexType><xs:sequence>{content}</xs:sequence></xs:complexType></xs:element>
        </xs:schema>
        """;
}
