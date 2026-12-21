using Elf.Shared;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

namespace Elf.App.Services;

public interface IIPLocationService
{
    Task<IPLocation> GetLocationAsync(string ip, CancellationToken ct = default);
}

public class IPLocationService(HttpClient httpClient, ILogger<IPLocationService> logger) : IIPLocationService
{
    public async Task<IPLocation> GetLocationAsync(string ip, CancellationToken ct = default)
    {
        if (!IPAddress.TryParse(ip, out var address) || Utils.IsPrivateIP(address))
        {
            return null;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        // IPInfo accepts bare addresses and does not support IPv6 scope IDs.
        var normalized = address.ToString().Split('%')[0];
        using var request = new HttpRequestMessage(HttpMethod.Get, $"ip/{Uri.EscapeDataString(normalized)}?lang=en");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        logger.LogDebug("Requesting IP location");
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) return null;

        var result = await response.Content.ReadFromJsonAsync<IPInfoResponse>(cancellationToken: ct);
        if (result is null) return null;

        return new IPLocation
        {
            Ip = normalized,
            City = LimitLength(result.City),
            Region = LimitLength(result.Region),
            Country = LimitLength(result.Country),
            ASN = result.Asn is { } asn ? "AS" + asn.ToString(CultureInfo.InvariantCulture) : null,
            Org = LimitLength(string.IsNullOrWhiteSpace(result.Isp) ? result.Organization : result.Isp)
        };
    }

    private static string LimitLength(string value)
    {
        if (value is null || value.Length <= 64) return value;
        var length = char.IsHighSurrogate(value[63]) ? 63 : 64;
        return value[..length];
    }

    private sealed class IPInfoResponse
    {
        public string City { get; set; }
        public string Region { get; set; }
        public string Country { get; set; }
        public string Isp { get; set; }
        public uint? Asn { get; set; }
        public string Organization { get; set; }
    }
}

public class IPLocation
{
    public string Ip { get; set; }
    public string City { get; set; }
    public string Region { get; set; }
    public string Country { get; set; }
    public string ASN { get; set; }
    public string Org { get; set; }
}
