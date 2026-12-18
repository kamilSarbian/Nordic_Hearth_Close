using NordicHearthClose.Api.SafT;
using NordicHearthClose.Tests.Infrastructure;

namespace NordicHearthClose.Tests;

/// <summary>Exported files against the official XSD. Needs network once, then uses the cache.</summary>
[Collection(PostgresCollection.Name)]
public sealed class SafTSchemaTests(PostgresFixture database, CashRegisterSchema schema)
    : IClassFixture<CashRegisterSchema>, IAsyncLifetime
{
    private SafTHost _host = null!;

    public async Task InitializeAsync()
    {
        await database.ResetAsync();
        _host = new SafTHost(database.ConnectionString);
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task One_day_is_valid()
    {
        await _host.Sell("2026-12-10T12:00:00+01:00");
        await _host.Close("2026-12-10");

        await AssertValid("2026-12-10", "2026-12-10", reports: 1, transactions: 1);
    }

    [Fact]
    public async Task Three_days_are_valid()
    {
        foreach (var day in new[] { "2026-12-10", "2026-12-11", "2026-12-12" })
        {
            await _host.Sell($"{day}T12:00:00+01:00");
            await _host.Close(day);
        }

        await AssertValid("2026-12-10", "2026-12-12", reports: 3, transactions: 3);
    }

    [Fact]
    public async Task Day_with_a_late_transaction_from_the_day_before_is_valid()
    {
        await _host.Sell("2026-12-10T12:00:00+01:00");
        await _host.Close("2026-12-10");
        await _host.Sell("2026-12-10T21:00:00+01:00");
        await _host.Sell("2026-12-11T12:00:00+01:00");
        await _host.Close("2026-12-11");

        await AssertValid("2026-12-11", "2026-12-11", reports: 1, transactions: 2);
    }

    [Fact]
    public async Task Mixed_order_types_providers_and_categories_are_valid()
    {
        await _host.Sell("2026-12-10T12:00:00+01:00", "dine_in", "demo", ("Burgers", 2, 10900), ("Drinks", 1, 5900));
        await _host.Sell("2026-12-10T12:05:00+01:00", "takeaway", "stripe_test", ("Desserts", 1, 12900), ("Gift & <Shop>", 1, 4999));
        await _host.Close("2026-12-10");

        await AssertValid("2026-12-10", "2026-12-10", reports: 1, transactions: 2);
    }

    [Fact]
    public async Task Zero_report_of_an_empty_day_is_valid()
    {
        await _host.Close("2026-12-10");

        await AssertValid("2026-12-10", "2026-12-10", reports: 1, transactions: 0);
    }

    [Fact]
    public async Task Long_category_and_control_characters_in_text_are_valid()
    {
        await _host.Sell("2026-12-10T12:00:00+01:00", "dine_in", "demo", (new string('K', 100), 1, 10000), ("Bell\u0007", 1, 10000));
        await _host.Close("2026-12-10");

        await AssertValid("2026-12-10", "2026-12-10", reports: 1, transactions: 1);
    }

    /// <summary>Proves the schema is really applied, so "no problems" above means something.</summary>
    [Fact]
    public async Task Schema_rejects_a_file_without_the_signature_element()
    {
        await _host.Sell("2026-12-10T12:00:00+01:00");
        await _host.Close("2026-12-10");
        var document = await _host.ExportXml("2026-12-10", "2026-12-10");

        Assert.Single(document.All("signature")).Remove();

        Assert.Contains("signature", Assert.Single(schema.Validate(document)));
    }

    private async Task AssertValid(string from, string to, int reports, int transactions)
    {
        var xml = await _host.Export(from, to);

        Assert.Empty(schema.Validate(xml));
        var document = System.Xml.Linq.XDocument.Load(new MemoryStream(xml));
        Assert.Empty(SafTCodeValidator.Validate(document));
        Assert.Equal(reports, document.All("eventReport").Count);
        Assert.Equal(transactions, document.All("cashtransaction").Count);
    }
}
