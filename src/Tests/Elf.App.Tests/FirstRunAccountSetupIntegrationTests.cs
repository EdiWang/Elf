#nullable enable
using Elf.App.Auth;
using Elf.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore;
using OtpNet;
using System.Net;
using System.Text.RegularExpressions;

namespace Elf.App.Tests;

public class FirstRunAccountSetupIntegrationTests
{
    private const string Setup = "/admin/auth/setup-account";
    private const string SignIn = "/admin/auth/signin";
    private const string Verify = Setup + "?handler=Verify";
    private const string AuthCookie = ".Elf.InitialAccountSetup";
    private const string Password = "new-local-password";
    private const string LegacyPassword = "previous-local-password";
    private const string Destination = "https://example.com/first-run";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PendingSetup_RedirectsPagesAndPausesBusinessEndpoints()
    {
        using var factory = CreateFactory(requireTotp: true);
        using var client = CreateClient(factory);

        foreach (var path in new[] { "/", "/health", "/admin/health", "/admin/css/site.css", "/admin/js/main.mjs" })
        {
            using var response = await client.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        foreach (var path in new[] { "/admin", "/admin/", SignIn, "/admin/Account/Oidc" })
        {
            using var response = await client.GetAsync(path, Ct);
            Assert.Equal(Setup, response.Headers.Location?.OriginalString);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
        }

        using var headRequest = new HttpRequestMessage(HttpMethod.Head, "/admin/Report");
        using var head = await client.SendAsync(headRequest, Ct);
        Assert.Equal(Setup, head.Headers.Location?.OriginalString);

        foreach (var path in new[] { "/fw/a1b2c3d4", "/aka/good-name", "/admin/api/tag/list", "/admin/signin-oidc" })
        {
            using var response = await client.GetAsync(path, Ct);
            await AssertSetupUnavailableAsync(response);
        }
        using var legacySignIn = await PostAsync(client, SignIn, [("Username", "bootstrap"), ("Password", LegacyPassword)]);
        await AssertSetupUnavailableAsync(legacySignIn);

        Assert.Equal(0, factory.Services.GetRequiredService<AdminAuthorizationIntegrationTests.TestQueryMediator>().AkaQueryCount);
        await AssertAccountCountAsync(factory, 0);
    }

    [Fact]
    public async Task SetupWithoutTotp_AutomaticallySignsInAndRestoresForwarding()
    {
        using var factory = CreateFactory(requireTotp: false);
        using var client = CreateClient(factory);
        SeedForwarder(factory);
        using var setupPage = await client.GetAsync(Setup, Ct);
        Assert.Equal(HttpStatusCode.OK, setupPage.StatusCode);
        Assert.True(setupPage.Headers.CacheControl?.NoStore);
        var page = await setupPage.Content.ReadAsStringAsync(Ct);

        using var missingAntiforgery = await PostAsync(client, Setup, Credentials());
        Assert.Equal(HttpStatusCode.BadRequest, missingAntiforgery.StatusCode);
        using var queryCredentials = await PostAsync(client,
            Setup + "?Username=owner&Password=query-only-password&ConfirmPassword=query-only-password", [], page);
        Assert.Equal(HttpStatusCode.BadRequest, queryCredentials.StatusCode);
        using var mismatch = await PostAsync(client, Setup, Credentials(confirm: "different-password"), page);
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
        var mismatchPage = await mismatch.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Passwords must match.", mismatchPage);
        Assert.DoesNotContain(Password, mismatchPage);
        await AssertAccountCountAsync(factory, 0);

        using var otherBrowser = CreateClient(factory);
        var replayPage = await otherBrowser.GetStringAsync(Setup, Ct);

        using var result = await PostAsync(client, Setup, Credentials(), mismatchPage);
        AssertHomeRedirect(result);
        using var profile = await client.GetAsync("/admin/api/account", Ct);
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        Assert.Contains("owner", await profile.Content.ReadAsStringAsync(Ct));
        foreach (var path in new[] { "/fw/a1b2c3d4", "/aka/good-name" })
        {
            using var forward = await client.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.Redirect, forward.StatusCode);
            Assert.Equal(Destination, forward.Headers.Location?.OriginalString);
            Assert.True(forward.Headers.CacheControl?.NoStore);
        }

        using var replay = await PostAsync(otherBrowser, Setup, Credentials(password: "replacement-password"), replayPage);
        AssertHomeRedirect(replay);
        using var visitCompleted = await otherBrowser.GetAsync(Setup, Ct);
        AssertHomeRedirect(visitCompleted);
        using var ownProfile = await otherBrowser.GetAsync("/admin/api/account", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, ownProfile.StatusCode);
        var signInPage = await otherBrowser.GetStringAsync(SignIn, Ct);
        using var signIn = await PostAsync(otherBrowser, SignIn, [("Username", "owner"), ("Password", Password)], signInPage);
        AssertHomeRedirect(signIn);
        await AssertAccountCountAsync(factory, 1);
    }

    [Fact]
    public async Task SetupWithTotp_PersistsOnlyAfterValidProofFromProtectedState()
    {
        using var factory = CreateFactory(requireTotp: true);
        using var client = CreateClient(factory);
        var (form, code, cookie) = await PrepareTotpAsync(client);
        await AssertAccountCountAsync(factory, 0);
        using var paused = await client.GetAsync("/admin/api/account", Ct);
        await AssertSetupUnavailableAsync(paused);

        using var wrongCode = await PostAsync(client, Verify, [("AuthenticatorCode", "invalid")], form);
        Assert.Equal(HttpStatusCode.BadRequest, wrongCode.StatusCode);
        var retryForm = await wrongCode.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Invalid authenticator code.", retryForm);

        using var tamperedClient = CreateClient(factory);
        var tamperedPage = await tamperedClient.GetStringAsync(Setup, Ct);
        var invalidCookie = (cookie[0] == 'A' ? "B" : "A") + cookie[1..];
        tamperedClient.DefaultRequestHeaders.Add("Cookie", $"{AuthCookie}={invalidCookie}");
        using var tampered = await PostAsync(tamperedClient, Verify, [("AuthenticatorCode", code)], tamperedPage);
        Assert.Equal(HttpStatusCode.BadRequest, tampered.StatusCode);
        await AssertAccountCountAsync(factory, 0);

        using var verified = await PostAsync(client, Verify,
            [("AuthenticatorCode", code), ("Username", "forged-owner"), ("Password", "forged-password")], retryForm);
        AssertHomeRedirect(verified);
        using var profile = await client.GetAsync("/admin/api/account", Ct);
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var account = await scope.ServiceProvider.GetRequiredService<ILocalAccountStore>().GetAsync(Ct);
        Assert.True(account.IsTotpConfigured);
        Assert.Equal("owner", account.Username);
        Assert.True(scope.ServiceProvider.GetRequiredService<ILocalAccountPasswordService>().VerifyPassword(account, Password));

        using var anonymous = CreateClient(factory);
        var signInPage = await anonymous.GetStringAsync(SignIn, Ct);
        using var signIn = await PostAsync(anonymous, SignIn, [("Username", "owner"), ("Password", Password)], signInPage);
        Assert.Equal("/admin/auth/verify-authenticator", signIn.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task ExpiredSetupCookie_CannotComplete()
    {
        var clock = new SetupClock();
        using var factory = CreateFactory(requireTotp: true, clock);
        using var client = CreateClient(factory);
        var (form, code, _) = await PrepareTotpAsync(client);

        clock.Now = clock.Now.AddMinutes(11);

        using var response = await PostAsync(client, Verify, [("AuthenticatorCode", code)], form);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var page = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Account setup has expired.", page);
        Assert.Contains("Confirm password", page);
        Assert.DoesNotContain("Manual setup key", page);
        await AssertAccountCountAsync(factory, 0);
    }

    [Fact]
    public async Task SetupPosts_UseTheAuthenticationSubmissionLimit()
    {
        using var factory = CreateFactory(requireTotp: false);
        using var client = CreateClient(factory);
        var page = await client.GetStringAsync(Setup, Ct);

        for (var attempt = 0; attempt < 8; attempt++)
        {
            using var failed = await PostAsync(client, Setup, Credentials(confirm: "mismatch"), page);
            Assert.Equal(HttpStatusCode.BadRequest, failed.StatusCode);
        }

        using var limited = await PostAsync(client, Setup, Credentials(), page);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        await AssertAccountCountAsync(factory, 0);
    }

    [Fact]
    public async Task LegacyAccount_RequiresSetupAndDoesNotRestoreOldSessionsOrBinding()
    {
        using var factory = CreateFactory(requireTotp: false);
        using var owner = CreateClient(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<ILocalAccountStore>();
        var providers = services.GetRequiredService<OidcProviderStore>();
        var passwords = services.GetRequiredService<ILocalAccountPasswordService>();
        var legacy = new LocalAccountSettings { Username = "owner" };
        legacy.PasswordHash = passwords.HashPassword(legacy, LegacyPassword);
        await store.SaveAsync(legacy, Ct);
        const string authority = "https://identity.example.test";
        var revision = await providers.SaveAsync(legacy.Id, null, "Existing provider", authority, "elf", "secret", Ct);
        await providers.BindAsync(legacy.Id, revision, authority, "legacy-subject", "Legacy owner", Ct);
        var binding = (await providers.ReadSignInBindingAsync(Ct))!;
        using var legacyCookieClient = CreateClient(factory);
        AddOldCookie(legacyCookieClient, factory, ElfAuthSchemes.Local,
            LocalAccountPrincipalFactory.CreateSession(legacy, binding.SessionRevision));
        using var legacyPendingClient = CreateClient(factory);
        AddOldCookie(legacyPendingClient, factory, ElfAuthSchemes.LocalAccountTwoFactor,
            LocalAccountPrincipalFactory.CreatePendingSession(legacy, ElfAuthSchemes.LocalAccountTwoFactor));

        using var blocked = await legacyCookieClient.GetAsync("/admin/api/account", Ct);
        await AssertSetupUnavailableAsync(blocked);
        var page = await owner.GetStringAsync(Setup, Ct);
        using var result = await PostAsync(owner, Setup, Credentials(), page);
        AssertHomeRedirect(result);
        var current = await store.GetAsync(Ct);
        Assert.Equal(legacy.Id, current.Id);
        Assert.Null(await providers.ReadSignInBindingAsync(Ct));
        Assert.Equal("Existing provider", (await providers.ReadAsync(current.Id, Ct))?.DisplayName);

        using var replayedCookie = await legacyCookieClient.GetAsync("/admin/api/account", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, replayedCookie.StatusCode);
        using var replayedPending = await legacyPendingClient.GetAsync("/admin/auth/verify-authenticator", Ct);
        Assert.Equal(SignIn, replayedPending.Headers.Location?.OriginalString);
        using var anonymous = CreateClient(factory);
        var signInPage = await anonymous.GetStringAsync(SignIn, Ct);
        Assert.DoesNotContain("Sign in with Existing provider", signInPage);
        using var oldSignIn = await PostAsync(anonymous, SignIn, [("Username", "owner"), ("Password", LegacyPassword)], signInPage);
        Assert.Contains("Invalid login attempt.", await oldSignIn.Content.ReadAsStringAsync(Ct));
    }

    private static WebApplicationFactory<Program> CreateFactory(bool requireTotp, SetupClock? clock = null) =>
        AdminAuthorizationIntegrationTests.CreateFactory(
            new Dictionary<string, string>
            {
                ["Authentication:Totp:Enabled"] = requireTotp.ToString(),
                ["Authentication:Local:BootstrapUsername"] = "bootstrap",
                ["Authentication:Local:BootstrapPassword"] = LegacyPassword
            },
            services =>
            {
                if (clock is not null)
                    services.AddSingleton<TimeProvider>(clock);
            }, setupComplete: false);

    private static HttpClient CreateClient(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Elf-First-Run-Test/1.0");
        return client;
    }

    private static async Task<(string Form, string Code, string Cookie)> PrepareTotpAsync(HttpClient client)
    {
        var page = await client.GetStringAsync(Setup, Ct);
        using var prepared = await PostAsync(client, Setup, Credentials(), page);
        Assert.Equal(Setup, prepared.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, prepared.StatusCode);
        var headers = prepared.Headers.GetValues("Set-Cookie");
        var cookie = Regex.Match(string.Join("\n", headers), $@"{Regex.Escape(AuthCookie)}=([^;]+);").Groups[1].Value;
        Assert.NotEmpty(cookie);

        var form = await client.GetStringAsync(Setup, Ct);
        Assert.Contains("Authenticator QR code", form);
        Assert.Contains("data:image/png;base64,", form);
        var key = Regex.Match(form, """id="setup-key"[^>]*value="([^"]+)""").Groups[1].Value;
        Assert.NotEmpty(key);
        Assert.DoesNotContain(key, cookie);
        return (form, new Totp(Base32Encoding.ToBytes(key)).ComputeTotp(), cookie);
    }

    private static (string Key, string Value)[] Credentials(string password = Password, string? confirm = null) =>
        [("Username", "owner"), ("Password", password), ("ConfirmPassword", confirm ?? password)];

    private static async Task<HttpResponseMessage> PostAsync(
        HttpClient client, string path, (string Key, string Value)[] values, string? page = null)
    {
        var fields = values.ToDictionary(pair => pair.Key, pair => pair.Value);
        if (page is not null)
        {
            var token = Regex.Match(page, """name="__RequestVerificationToken"[^>]*value="([^"]+)""").Groups[1].Value;
            Assert.NotEmpty(token);
            fields["__RequestVerificationToken"] = WebUtility.HtmlDecode(token);
        }
        using var content = new FormUrlEncodedContent(fields);
        return await client.PostAsync(path, content, Ct);
    }

    private static void SeedForwarder(WebApplicationFactory<Program> factory)
    {
        var mediator = factory.Services.GetRequiredService<AdminAuthorizationIntegrationTests.TestQueryMediator>();
        mediator.AkaToken = "a1b2c3d4";
        mediator.Link = new LinkEntity
        {
            OriginUrl = Destination, FwToken = mediator.AkaToken, AkaName = "good-name", IsEnabled = true
        };
    }

    private static async Task AssertAccountCountAsync(WebApplicationFactory<Program> factory, int count)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ElfDbContext>();
        Assert.Equal(count, await db.ElfConfiguration.CountAsync(Ct));
    }

    private static async Task AssertSetupUnavailableAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Contains("Account setup is required.", await response.Content.ReadAsStringAsync(Ct));
    }

    private static void AssertHomeRedirect(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains(response.Headers.Location?.OriginalString, new[] { "/admin", "/admin/" });
    }

    private static void AddOldCookie(
        HttpClient client, WebApplicationFactory<Program> factory, string scheme, System.Security.Claims.ClaimsPrincipal principal)
    {
        var cookie = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
        var ticket = cookie.TicketDataFormat.Protect(new AuthenticationTicket(principal, scheme));
        client.DefaultRequestHeaders.Add("Cookie", $"{cookie.Cookie.Name}={ticket}");
    }

    private sealed class SetupClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
