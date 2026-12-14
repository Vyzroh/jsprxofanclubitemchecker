using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using PoB2Overlay.Builds;
using Xunit;

namespace PoB2Overlay.Tests;

public sealed class BuildImporterTests
{
    private const string SamplePoB2Xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <PathOfBuilding2>
          <Build level="90" className="Monk" ascendClassName="Invoker"/>
        </PathOfBuilding2>
        """;

    private static string EncodeUrlSafe(string xml, bool gzip)
    {
        byte[] raw = Encoding.UTF8.GetBytes(xml);
        using var ms = new MemoryStream();
        if (gzip)
        {
            using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                gz.Write(raw, 0, raw.Length);
            }
        }
        else
        {
            using (var zl = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                zl.Write(raw, 0, raw.Length);
            }
        }
        return Convert.ToBase64String(ms.ToArray()).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public Uri? LastRequestUri { get; private set; }

        public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequestUri = request.RequestUri;
            return Task.FromResult(_responder(request));
        }
    }

    [Fact]
    public void DecodesZlibAndGzipUrlSafeShareCodes_ToValidPobXml()
    {
        string zlibCode = EncodeUrlSafe(SamplePoB2Xml, gzip: false);
        string gzipCode = EncodeUrlSafe(SamplePoB2Xml, gzip: true);

        string decodedZlib = BuildImporter.DecodeShareCodeToXml(zlibCode);
        string decodedGzip = BuildImporter.DecodeShareCodeToXml(gzipCode);

        Assert.Contains("<PathOfBuilding2>", decodedZlib);
        Assert.Contains("<PathOfBuilding2>", decodedGzip);
    }

    [Fact]
    public void RejectsNonPobDecodedPayload_WithDescriptiveException()
    {
        string badCode = EncodeUrlSafe("<NotABuild><Foo/></NotABuild>", gzip: false);
        var ex = Assert.Throws<InvalidDataException>(() => BuildImporter.DecodeShareCodeToXml(badCode));
        Assert.Contains("PathOfBuilding2", ex.Message);

        string poe1Code = EncodeUrlSafe("<PathOfBuilding><Build/></PathOfBuilding>", gzip: false);
        var ex1 = Assert.Throws<InvalidDataException>(() => BuildImporter.DecodeShareCodeToXml(poe1Code));
        Assert.Contains("PoE1", ex1.Message);
    }

    [Theory]
    [InlineData("https://pobb.in/abc123XYZ", "https://pobb.in/pob/abc123XYZ")]
    [InlineData("https://maxroll.gg/poe2/pob/m9x2q1", "https://maxroll.gg/poe/api/pob/m9x2q1")]
    [InlineData("https://maxroll.gg/poe/pob/k4p8z2", "https://maxroll.gg/poe/api/pob/k4p8z2")]
    [InlineData("https://poe.ninja/poe2/pob/99aabb", "https://poe.ninja/poe2/pob/raw/99aabb")]
    [InlineData("https://pob.codes/b/deadbeef", "https://api.pob.codes/deadbeef/raw")]
    public void ResolvesPobbinMaxrollPoeNinjaAndPobCodesUrls(string inputUrl, string expectedRawUrl)
    {
        Uri? resolved = BuildImporter.TryResolveBuildSiteRawUrl(inputUrl);
        Assert.NotNull(resolved);
        Assert.Equal(expectedRawUrl, resolved!.ToString());
    }

    [Fact]
    public async Task ImportsFromUrl_UsingInjectedHttpMessageHandler()
    {
        string code = EncodeUrlSafe(SamplePoB2Xml, gzip: false);
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(code, Encoding.UTF8, "text/plain")
        });
        var importer = new BuildImporter(new HttpClient(handler));

        var imported = await importer.ImportFromCodeOrUrlAsync("https://pobb.in/mybuild42");

        Assert.Equal("https://pobb.in/pob/mybuild42", handler.LastRequestUri?.ToString());
        Assert.Contains("<PathOfBuilding2>", imported.Xml);
        Assert.Contains("pobb.in", imported.BuildName);
    }
}
