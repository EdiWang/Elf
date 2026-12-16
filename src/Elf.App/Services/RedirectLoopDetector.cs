using Elf.Shared;
using Microsoft.Extensions.Options;

namespace Elf.App.Services;

public sealed class RedirectLoopOptions
{
    public int WindowSeconds { get; init; } = 10;
    public int MaxTokenOccurrences { get; init; } = 2;
    public int MaxHops { get; init; } = 10;
}

public interface IRedirectLoopDetector
{
    bool TryRecordHop(HttpContext context, string token);
}

public sealed class RedirectLoopDetector(IOptions<RedirectLoopOptions> options) : IRedirectLoopDetector
{
    private const string CookieName = "__Host-Elf-RC";

    public bool TryRecordHop(HttpContext context, string token)
    {
        var limits = options.Value;
        var history = context.Request.Cookies[CookieName];
        var nextHistory = token;

        // Only accept a bounded list of valid tokens from the client.
        if (!string.IsNullOrEmpty(history) && history.Length <= (token.Length + 1) * limits.MaxHops - 1)
        {
            var hops = history.Split('.');
            if (hops.All(ShortGuidTokenGenerator.IsValidToken))
            {
                if (hops.Length >= limits.MaxHops || hops.Count(hop => hop == token) >= limits.MaxTokenOccurrences)
                    return false;

                nextHistory = $"{history}.{token}";
            }
        }

        context.Response.Cookies.Append(CookieName, nextHistory, new CookieOptions
        {
            Path = "/",
            Secure = true,
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            MaxAge = TimeSpan.FromSeconds(limits.WindowSeconds)
        });
        return true;
    }
}
