using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace NordicHearthClose.Tests.Infrastructure;

/// <summary>
/// Gets a file from a pinned URL, accepts only the pinned SHA-256 and caches it. The official
/// XSD has no license that allows redistribution, so it is downloaded and never committed.
/// </summary>
public sealed class PinnedDownload(HttpClient http, string url, string sha256, string cacheDirectory)
{
    private string CachePath => Path.Combine(cacheDirectory, sha256 + ".xsd");

    public async Task<byte[]> GetAsync()
    {
        if (File.Exists(CachePath))
        {
            var cached = await File.ReadAllBytesAsync(CachePath);
            if (Hash(cached) == sha256)
            {
                return cached;
            }
        }

        byte[] content;
        try
        {
            content = await http.GetByteArrayAsync(url);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException(
                $"Could not download the official SAF-T Cash Register XSD from {url}. These tests need network access "
                + $"unless {CachePath} is already cached. {exception.Message}",
                exception);
        }

        var actual = Hash(content);
        if (actual != sha256)
        {
            throw new InvalidOperationException(
                $"The SAF-T Cash Register XSD from {url} has SHA-256 {actual}, expected {sha256}. It was not used or cached.");
        }

        Directory.CreateDirectory(cacheDirectory);
        var temporary = Path.Combine(cacheDirectory, Path.GetRandomFileName());
        await File.WriteAllBytesAsync(temporary, content);
        File.Move(temporary, CachePath, overwrite: true);
        return content;
    }

    private static string Hash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));
}

/// <summary>The official Norwegian SAF-T Cash Register 1.00 schema, compiled for validation.</summary>
public sealed class CashRegisterSchema : IAsyncLifetime
{
    public const string Url =
        "https://raw.githubusercontent.com/Skatteetaten/saf-t/24088a0ce3d9359c4117aed5eefbdc590bec07d9/"
        + "Norwegian_SAF-T_Cash_Register_Schema_v_1.00.xsd";

    public const string Sha256 = "b89e2f153d4b1665de02923f6cd4b757cf681a3c77b5427f386328ead7893837";

    private readonly XmlSchemaSet _schemas = new() { XmlResolver = null };

    public async Task InitializeAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        // Under bin/, which git ignores.
        var cache = Path.Combine(AppContext.BaseDirectory, "saf-t-xsd-cache");
        var xsd = await new PinnedDownload(http, Url, Sha256, cache).GetAsync();

        using var reader = XmlReader.Create(new MemoryStream(xsd), SafeSettings());
        _schemas.Add(null, reader);
        _schemas.Compile();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>All schema errors and warnings; empty for a valid file.</summary>
    public IReadOnlyList<string> Validate(byte[] xml)
    {
        var problems = new List<string>();
        var settings = SafeSettings();
        settings.ValidationType = ValidationType.Schema;
        settings.Schemas = _schemas;
        // Without this, a document in an unknown namespace would silently pass.
        settings.ValidationFlags |= XmlSchemaValidationFlags.ReportValidationWarnings;
        settings.ValidationEventHandler += (_, e) => problems.Add($"{e.Severity} line {e.Exception.LineNumber}: {e.Message}");
        using var reader = XmlReader.Create(new MemoryStream(xml), settings);
        while (reader.Read())
        {
        }

        return problems;
    }

    public IReadOnlyList<string> Validate(XDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return Validate(stream.ToArray());
    }

    private static XmlReaderSettings SafeSettings() =>
        new() { XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit };
}
