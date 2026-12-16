using Elf.App.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Elf.App.Tests;

public class RedirectLoopDetectorTests
{
    private readonly RedirectLoopDetector _detector = new(Options.Create(new RedirectLoopOptions()));

    [Fact]
    public void TryRecordHop_AppendsTokenWithShortLivedHostOnlyCookie()
    {
        var context = RequestWithHistory("aaaaaaaa.bbbbbbbb");

        Assert.True(_detector.TryRecordHop(context, "aaaaaaaa"));

        var cookie = SetCookieHeaderValue.Parse(Assert.Single(context.Response.Headers.SetCookie));
        Assert.Equal("__Host-Elf-RC", cookie.Name.Value);
        Assert.Equal("aaaaaaaa.bbbbbbbb.aaaaaaaa", cookie.Value.Value);
        Assert.Equal(TimeSpan.FromSeconds(10), cookie.MaxAge);
        Assert.True(cookie.HttpOnly);
        Assert.True(cookie.Secure);
        Assert.Equal("/", cookie.Path.Value);
        Assert.False(cookie.Domain.HasValue);
        Assert.Equal(Microsoft.Net.Http.Headers.SameSiteMode.Lax, cookie.SameSite);
    }

    [Theory]
    [InlineData("aaaaaaaa.bbbbbbbb.aaaaaaaa.bbbbbbbb", "aaaaaaaa")]
    [InlineData("00000000.00000001.00000002.00000003.00000004.00000005.00000006.00000007.00000008.00000009", "aaaaaaaa")]
    public void TryRecordHop_WhenLimitReached_StopsWithoutExtendingCookie(string history, string token)
    {
        var context = RequestWithHistory(history);

        Assert.False(_detector.TryRecordHop(context, token));
        Assert.False(context.Response.Headers.ContainsKey("Set-Cookie"));
    }

    [Theory]
    [InlineData("aaaaaaaa..aaaaaaaa")]
    [InlineData("aaaaaaaa.zzzzzzzz.aaaaaaaa")]
    [InlineData("aaaaaaaa.aaaaaaaa.aaaaaaaa.aaaaaaaa.aaaaaaaa.aaaaaaaa.aaaaaaaa.aaaaaaaa.aaaaaaaa.aaaaaaaa.aaaaaaaa")]
    public void TryRecordHop_IgnoresMalformedOrOversizedHistory(string history)
    {
        var context = RequestWithHistory(history);

        Assert.True(_detector.TryRecordHop(context, "aaaaaaaa"));
        Assert.StartsWith("__Host-Elf-RC=aaaaaaaa;", Assert.Single(context.Response.Headers.SetCookie));
    }

    private static DefaultHttpContext RequestWithHistory(string history)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Cookie = $"__Host-Elf-RC={history}";
        return context;
    }
}
