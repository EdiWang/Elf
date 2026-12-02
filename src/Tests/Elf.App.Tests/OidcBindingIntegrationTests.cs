#nullable enable
using Elf.App.Auth;
using Elf.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OtpNet;
using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Elf.App.Tests;

public class OidcBindingIntegrationTests
{
    private const string Management = "/admin/Account/Oidc";
    private const string Origin = "https://elf.example";
    private const string Authority = "https://provider.example";
    private const string ClientId = "elf-test";
    private const string ClientSecret = "synthetic-oidc-secret";
    private const string Password = "Synthetic-Local-Password!";
    private const string TotpSecret = "JBSWY3DPEHPK3PXP";

    [Fact]
    public async Task Binding_RequiresConfirmationAndSupportsRotationUnbindingAndDeletion()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var client = fixture.CreateClient();
        var initial = await client.GetStringAsync(Management, Ct);
        Assert.Contains("https://elf.example/admin/signin-oidc", initial);
        Assert.Contains("Unconfigured", initial);
        Assert.Equal(HttpStatusCode.Redirect, (await fixture.SaveAsync(client, initial)).StatusCode);

        var (callbackUrl, revision) = await fixture.StartAsync(client);
        var callback = await client.GetAsync(callbackUrl, Ct);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal(Management, callback.Headers.Location?.OriginalString);
        Assert.DoesNotContain(callback.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies : [],
            value => value.StartsWith(".AspNetCore.ElfLocalAccount=", StringComparison.Ordinal));
        Assert.Null((await fixture.ReadSettingsAsync())!.AccountLabel);

        var review = await client.GetStringAsync(Management, Ct);
        Assert.Contains("Review external account", review);
        Assert.Contains("Synthetic identity", review);
        Assert.Contains("synthetic-identity", review);
        var confirm = new Dictionary<string, string>
        {
            ["Revision"] = revision,
            ["AttemptId"] = ReadValue(review, "AttemptId")
        };
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(client, "Confirm", review, confirm)).StatusCode);
        Assert.Equal("Synthetic identity", (await fixture.ReadSettingsAsync())!.AccountLabel);

        var bound = await client.GetStringAsync(Management, Ct);
        Assert.Equal(HttpStatusCode.Redirect,
            (await fixture.SaveAsync(client, bound, "replacement-secret")).StatusCode);
        Assert.Equal("Synthetic identity", (await fixture.ReadSettingsAsync())!.AccountLabel);
        var rotated = await client.GetStringAsync(Management, Ct);
        Assert.DoesNotContain("replacement-secret", rotated);
        Assert.DoesNotContain(ClientSecret, rotated);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(client, "Unbind", rotated, fixture.ProofFields(rotated))).StatusCode);
        Assert.Null((await fixture.ReadSettingsAsync())!.AccountLabel);

        var unbound = await client.GetStringAsync(Management, Ct);
        var delete = fixture.ProofFields(unbound);
        var missingConfirmation = await PostAsync(client, "Delete", unbound, delete);
        Assert.Contains("Confirm deletion", await missingConfirmation.Content.ReadAsStringAsync(Ct));
        Assert.NotNull(await fixture.ReadSettingsAsync());
        delete["ConfirmDelete"] = "true";
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(client, "Delete", unbound, delete)).StatusCode);
        Assert.Null(await fixture.ReadSettingsAsync());
    }

    [Theory]
    [InlineData("password")]
    [InlineData("totp")]
    [InlineData("antiforgery")]
    public async Task Save_RequiresCurrentProofAndAntiforgery(string invalidField)
    {
        await using var fixture = await Fixture.CreateAsync();
        using var client = fixture.CreateClient();
        var page = await client.GetStringAsync(Management, Ct);
        var fields = fixture.ProviderFields(page);
        if (invalidField == "password") fields["CurrentPassword"] = "wrong-synthetic-password";
        if (invalidField == "totp") fields["AuthenticatorCode"] = "invalid";

        var response = await PostAsync(client, "Save", page, fields, includeToken: invalidField != "antiforgery");
        if (invalidField == "antiforgery")
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        else
        {
            var error = await response.Content.ReadAsStringAsync(Ct);
            Assert.Contains("Verify your local password and applicable authenticator code.", error);
            Assert.DoesNotContain(ClientSecret, error);
            Assert.DoesNotContain(Password, error);
        }
        Assert.Null(await fixture.ReadSettingsAsync());
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("expired")]
    [InlineData("other-session")]
    [InlineData("sign-out")]
    [InlineData("configuration")]
    [InlineData("state")]
    [InlineData("issuer")]
    [InlineData("audience")]
    [InlineData("nonce")]
    [InlineData("signature")]
    [InlineData("unsigned")]
    public async Task Callback_RejectsAnInvalidAttemptOrToken(string fault)
    {
        await using var fixture = await Fixture.CreateAsync();
        using var client = fixture.CreateClient();
        using var other = fixture.CreateClient();
        var initial = await client.GetStringAsync(Management, Ct);
        Assert.Equal(HttpStatusCode.Redirect, (await fixture.SaveAsync(client, initial)).StatusCode);
        var (callbackUrl, _) = await fixture.StartAsync(client, fault);
        if (fault == "cancel")
        {
            var inProgress = await client.GetStringAsync(Management, Ct);
            Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(client, "Cancel", inProgress,
                new Dictionary<string, string> { ["AttemptId"] = ReadValue(inProgress, "AttemptId") })).StatusCode);
        }
        if (fault == "configuration")
        {
            var inProgress = await other.GetStringAsync(Management, Ct);
            Assert.Equal(HttpStatusCode.Redirect, (await fixture.SaveAsync(other, inProgress, "rotated-secret")).StatusCode);
        }
        if (fault == "sign-out")
            Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/admin/auth/signout", Ct)).StatusCode);
        if (fault == "expired") fixture.Clock.Advance(TimeSpan.FromMinutes(11));
        var callbackClient = fault == "other-session" ? other : client;
        var callback = await callbackClient.GetAsync(callbackUrl, Ct);

        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Contains("bindingFailed", callback.Headers.Location?.OriginalString);
        Assert.DoesNotContain("Review external account", await client.GetStringAsync(Management, Ct));
        Assert.Null((await fixture.ReadSettingsAsync())!.AccountLabel);
    }

    [Fact]
    public async Task Confirm_CannotReplayTheCompletedBinding()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var client = fixture.CreateClient();
        var initial = await client.GetStringAsync(Management, Ct);
        await fixture.SaveAsync(client, initial);
        var (callback, revision) = await fixture.StartAsync(client);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync(callback, Ct)).StatusCode);
        var review = await client.GetStringAsync(Management, Ct);
        var confirm = new Dictionary<string, string>
        {
            ["Revision"] = revision,
            ["AttemptId"] = ReadValue(review, "AttemptId")
        };
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(client, "Confirm", review, confirm)).StatusCode);
        var replay = await PostAsync(client, "Confirm", review, confirm);
        Assert.Contains("The binding request expired or changed.", await replay.Content.ReadAsStringAsync(Ct));
        Assert.Equal("Synthetic identity", (await fixture.ReadSettingsAsync())!.AccountLabel);
    }

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("169.254.10.1", false)]
    [InlineData("192.0.2.7", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("fc00::1", false)]
    [InlineData("2001:db8::1", false)]
    [InlineData("8.8.8.8", true)]
    [InlineData("2606:4700::1111", true)]
    public void ProviderNetworkPolicy_RecognizesPublicAddresses(string address, bool expected) =>
        Assert.Equal(expected, OidcPublicEndpoints.IsPublicAddress(IPAddress.Parse(address)));

    [Theory]
    [InlineData("http://127.0.0.1")]
    [InlineData("https://127.0.0.1")]
    [InlineData("https://[::ffff:127.0.0.1]")]
    [InlineData("https://192.0.2.1")]
    public async Task ProviderEndpoints_RejectUnsafeDestinations(string endpoint)
    {
        using var client = new HttpClient(new OidcPublicBackchannel());
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(endpoint, Ct));
        await Assert.ThrowsAsync<HttpRequestException>(() => new OidcPublicEndpoints().ValidateAuthorizationAsync(endpoint, Ct));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> PostAsync(
        HttpClient client, string handler, string page, Dictionary<string, string> fields, bool includeToken = true)
    {
        if (includeToken) fields["__RequestVerificationToken"] = ReadValue(page, "__RequestVerificationToken");
        return client.PostAsync($"{Management}?handler={handler}", new FormUrlEncodedContent(fields), Ct);
    }

    private static string ReadValue(string page, string name) => WebUtility.HtmlDecode(
        Regex.Match(page, $"""name="{name}"[^>]*value="([^"]*)" """.TrimEnd()).Groups[1].Value);

    private sealed class Fixture(WebApplicationFactory<Program> factory, SyntheticProvider provider, LocalAccountSettings account) : IAsyncDisposable
    {
        public TestClock Clock { get; } = factory.Services.GetRequiredService<TestClock>();

        public static async Task<Fixture> CreateAsync()
        {
            var provider = new SyntheticProvider();
            var name = Guid.NewGuid().ToString();
            var factory = AdminAuthorizationIntegrationTests.CreateFactory(
                settings: new Dictionary<string, string> { ["Authentication:Totp:Enabled"] = "true" },
                configureTestServices: services =>
                {
                    services.RemoveAll<DbContextOptions<ElfDbContext>>();
                    services.RemoveAll<IDbContextOptionsConfiguration<ElfDbContext>>();
                    services.AddDbContext<ElfDbContext>(options => options.UseInMemoryDatabase(name));
                    services.AddSingleton<TestClock>();
                    services.AddSingleton<TimeProvider>(sp => sp.GetRequiredService<TestClock>());
                    services.AddSingleton<OidcPublicEndpoints, TestPublicEndpoints>();
                    services.AddHttpClient(OidcBindingProtocol.BackchannelClient)
                        .ConfigurePrimaryHttpMessageHandler(() => provider);
                });
            using var scope = factory.Services.CreateScope();
            var services = scope.ServiceProvider;
            var account = new LocalAccountSettings { Username = "admin", TotpSecret = TotpSecret, IsTotpEnabled = true };
            account.PasswordHash = services.GetRequiredService<ILocalAccountPasswordService>().HashPassword(account, Password);
            await services.GetRequiredService<ILocalAccountStore>().SaveAsync(account, Ct);
            return new Fixture(factory, provider, account);
        }

        public HttpClient CreateClient()
        {
            var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                BaseAddress = new Uri(Origin)
            });
            var cookie = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(ElfAuthSchemes.Local);
            var principal = LocalAccountPrincipalFactory.CreateSession(account);
            var ticket = cookie.TicketDataFormat.Protect(new AuthenticationTicket(principal, ElfAuthSchemes.Local));
            client.DefaultRequestHeaders.Add("Cookie", $"{cookie.Cookie.Name}={ticket}");
            return client;
        }

        public Dictionary<string, string> ProofFields(string page) => new()
        {
            ["Revision"] = ReadValue(page, "Revision"),
            ["CurrentPassword"] = Password,
            ["AuthenticatorCode"] = new Totp(Base32Encoding.ToBytes(TotpSecret)).ComputeTotp()
        };

        public Dictionary<string, string> ProviderFields(string page, string? secret = null)
        {
            var fields = ProofFields(page);
            fields["DisplayName"] = "Test provider";
            fields["Authority"] = Authority;
            fields["ClientId"] = ClientId;
            fields["ClientSecret"] = secret ?? ClientSecret;
            return fields;
        }

        public Task<HttpResponseMessage> SaveAsync(HttpClient client, string page, string? secret = null) =>
            PostAsync(client, "Save", page, ProviderFields(page, secret));

        public async Task<(Uri Callback, string Revision)> StartAsync(HttpClient client, string fault = "")
        {
            var page = await client.GetStringAsync(Management, Ct);
            var challenge = await PostAsync(client, "Bind", page, ProofFields(page));
            Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
            var redirect = challenge.Headers.Location!;
            Assert.Equal($"{Authority}/authorize", redirect.GetLeftPart(UriPartial.Path));
            return (provider.CreateCallback(redirect, fault), ReadValue(page, "Revision"));
        }

        public async Task<OidcProviderSettings?> ReadSettingsAsync()
        {
            using var scope = factory.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<OidcProviderStore>().ReadAsync(account.Id, Ct);
        }

        public async ValueTask DisposeAsync()
        {
            await factory.DisposeAsync();
            provider.Dispose();
        }
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now += duration;
    }

    private sealed class TestPublicEndpoints : OidcPublicEndpoints
    {
        public override Task ValidateAuthorizationAsync(string endpoint, CancellationToken ct)
        {
            Assert.Equal($"{Authority}/authorize", endpoint);
            return Task.CompletedTask;
        }
    }

    private sealed class SyntheticProvider : HttpMessageHandler
    {
        private readonly RSA _signingKey = RSA.Create(2048);
        private readonly ConcurrentDictionary<string, Authorization> _codes = [];

        public Uri CreateCallback(Uri challenge, string fault)
        {
            var parameters = QueryHelpers.ParseQuery(challenge.Query);
            Assert.Equal("code", parameters["response_type"].ToString());
            Assert.Equal("S256", parameters["code_challenge_method"].ToString());
            Assert.Equal($"{Origin}/admin/signin-oidc", parameters["redirect_uri"].ToString());
            Assert.False(string.IsNullOrWhiteSpace(parameters["nonce"]));
            var code = Guid.NewGuid().ToString("N");
            _codes[code] = new(parameters["nonce"].ToString(), parameters["code_challenge"].ToString(), fault);
            return new Uri(QueryHelpers.AddQueryString(parameters["redirect_uri"].ToString(),
                new Dictionary<string, string?> { ["code"] = code, ["state"] = fault == "state" ? "invalid" : parameters["state"].ToString() }));
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var endpoint = request.RequestUri!.AbsolutePath;
            if (endpoint == "/.well-known/openid-configuration")
                return Json(new
                {
                    issuer = Authority,
                    authorization_endpoint = $"{Authority}/authorize",
                    token_endpoint = $"{Authority}/token",
                    jwks_uri = $"{Authority}/keys",
                    response_types_supported = new[] { "code" },
                    subject_types_supported = new[] { "public" },
                    id_token_signing_alg_values_supported = new[] { "RS256" }
                });

            if (endpoint == "/keys")
            {
                var parameters = _signingKey.ExportParameters(false);
                return Json(new { keys = new[] { new { kty = "RSA", kid = "fixture", alg = "RS256",
                    n = Base64UrlEncoder.Encode(parameters.Modulus!), e = Base64UrlEncoder.Encode(parameters.Exponent!) } } });
            }

            Assert.Equal("/token", endpoint);
            Assert.Equal(HttpMethod.Post, request.Method);
            var fields = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
            if (!_codes.TryRemove(fields["code"].ToString(), out var authorization))
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "invalid_grant" }) };

            Assert.Equal(ClientId, fields["client_id"].ToString());
            Assert.Equal(ClientSecret, fields["client_secret"].ToString());
            Assert.Equal($"{Origin}/admin/signin-oidc", fields["redirect_uri"].ToString());
            Assert.Equal(authorization.Challenge, Base64UrlEncoder.Encode(SHA256.HashData(
                Encoding.ASCII.GetBytes(fields["code_verifier"].ToString()))));
            using var wrongKey = authorization.Fault == "signature" ? RSA.Create(2048) : null;
            var key = new RsaSecurityKey(wrongKey ?? _signingKey) { KeyId = "fixture" };
            var now = DateTime.UtcNow;
            var jwt = new JwtSecurityToken(
                authorization.Fault == "issuer" ? "https://different.example" : Authority,
                authorization.Fault == "audience" ? "another-client" : ClientId,
                [
                    new Claim("sub", "synthetic-identity"),
                    new Claim("preferred_username", "Synthetic identity"),
                    new Claim("nonce", authorization.Fault == "nonce" ? "invalid" : authorization.Nonce),
                    new Claim("iat", new DateTimeOffset(now).ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64)
                ], now.AddMinutes(-1), now.AddMinutes(5),
                authorization.Fault == "unsigned" ? null : new SigningCredentials(key, SecurityAlgorithms.RsaSha256));
            return Json(new { id_token = new JwtSecurityTokenHandler().WriteToken(jwt), access_token = "fixture-token", token_type = "Bearer" });
        }

        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

        protected override void Dispose(bool disposing)
        {
            if (disposing) _signingKey.Dispose();
            base.Dispose(disposing);
        }

        private sealed record Authorization(string Nonce, string Challenge, string Fault);
    }
}
