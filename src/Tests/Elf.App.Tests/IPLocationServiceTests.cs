using Elf.App.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;

namespace Elf.App.Tests;

public class IPLocationServiceTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("fd00::1")]
    public async Task GetLocationAsync_SkipsInvalidAndPrivateAddresses(string ip)
    {
        var handler = new RecordingHandler("{}");
        using var client = CreateClient(handler);
        var service = new IPLocationService(client, NullLogger<IPLocationService>.Instance);

        Assert.Null(await service.GetLocationAsync(ip, TestContext.Current.CancellationToken));
        Assert.Null(handler.RequestUri);
    }

    [Theory]
    [InlineData("8.8.8.8", "8.8.8.8")]
    [InlineData("::ffff:8.8.8.8", "8.8.8.8")]
    [InlineData("2606:4700:4700::1111", "2606:4700:4700::1111")]
    public async Task GetLocationAsync_MapsIPInfoResponse(string ip, string normalized)
    {
        var handler = new RecordingHandler("""
            {"ip":"8.8.8.8","found":true,"country":"United States","region":"California",
             "city":"Mountain View","isp":"Example ISP","asn":15169,"organization":"Google LLC"}
            """);
        using var client = CreateClient(handler);
        var service = new IPLocationService(client, NullLogger<IPLocationService>.Instance);

        var location = await service.GetLocationAsync(ip, TestContext.Current.CancellationToken);

        Assert.Equal("https://ip.edi.wang/ip/" + normalized + "?lang=en",
            Uri.UnescapeDataString(handler.RequestUri.AbsoluteUri));
        Assert.Equal("application/json", handler.Accept);
        Assert.Null(handler.UserAgent);
        Assert.Equal(normalized, location.Ip);
        Assert.Equal("United States", location.Country);
        Assert.Equal("California", location.Region);
        Assert.Equal("Mountain View", location.City);
        Assert.Equal("AS15169", location.ASN);
        Assert.Equal("Example ISP", location.Org);
    }

    [Fact]
    public async Task GetLocationAsync_UsesIspWhenOrganizationIsMissingAndLimitsStoredValues()
    {
        var handler = new RecordingHandler(
            $$"""{"found":false,"isp":"{{new string('x', 70)}}","asn":4294967295}""");
        using var client = CreateClient(handler);
        var service = new IPLocationService(client, NullLogger<IPLocationService>.Instance);

        var location = await service.GetLocationAsync("8.8.8.8", TestContext.Current.CancellationToken);

        Assert.Null(location.Country);
        Assert.Equal("AS4294967295", location.ASN);
        Assert.Equal(new string('x', 64), location.Org);
    }

    [Fact]
    public async Task GetLocationAsync_ReturnsNullForUnavailableService()
    {
        var handler = new RecordingHandler("{}", HttpStatusCode.TooManyRequests);
        using var client = CreateClient(handler);
        var service = new IPLocationService(client, NullLogger<IPLocationService>.Instance);

        Assert.Null(await service.GetLocationAsync("8.8.8.8", TestContext.Current.CancellationToken));
    }

    private static HttpClient CreateClient(HttpMessageHandler handler) =>
        new(handler) { BaseAddress = new Uri("https://ip.edi.wang/") };

    private sealed class RecordingHandler(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public Uri RequestUri { get; private set; }
        public string Accept { get; private set; }
        public string UserAgent { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            Accept = request.Headers.Accept.ToString();
            UserAgent = request.Headers.UserAgent.ToString() is { Length: > 0 } agent ? agent : null;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}
