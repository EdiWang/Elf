#nullable enable
using Elf.App.Auth;
using Elf.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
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
    private const string Management = "/Account/Oidc";
    private const string EditProvider = Management + "?editProvider=true";
    private const string SignIn = "/auth/signin";
    private const string OidcChallenge = SignIn + "?handler=Oidc";
    private const string SignInFailure = SignIn + "?oidcFailed=True";
    private const string IdentityEndpoint = "/auth/me";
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
        Assert.Contains("https://elf.example/signin-oidc", initial);
        Assert.Contains("Unconfigured", initial);
        Assert.Contains("""aria-current="step">Configure provider""", initial);
        Assert.DoesNotContain("handler=Bind", initial);
        Assert.DoesNotContain("name=\"CurrentPassword\"", initial);
        Assert.DoesNotContain("name=\"AuthenticatorCode\"", initial);
        Assert.Equal(HttpStatusCode.Redirect, (await fixture.SaveAsync(client, initial)).StatusCode);

        var bind = await client.GetStringAsync(Management, Ct);
        Assert.Contains("""aria-current="step">Bind account""", bind);
        Assert.DoesNotContain("handler=Save", bind);
        Assert.Contains("id=\"oidc-bind-password\"", bind);
        Assert.Contains("id=\"oidc-bind-code\"", bind);
        var edit = await client.GetStringAsync(EditProvider, Ct);
        Assert.Contains("""aria-current="step">Configure provider""", edit);
        Assert.Contains("Continue with saved settings", edit);
        Assert.DoesNotContain(ClientSecret, edit);
        Assert.DoesNotContain("name=\"CurrentPassword\"", edit);
        Assert.DoesNotContain("name=\"AuthenticatorCode\"", edit);

        var (callbackUrl, revision) = await fixture.StartAsync(client);
        var callback = await client.GetAsync(callbackUrl, Ct);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal(Management, callback.Headers.Location?.OriginalString);
        Assert.DoesNotContain(callback.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies : [],
            value => value.StartsWith(".AspNetCore.ElfLocalAccount=", StringComparison.Ordinal));
        Assert.Null((await fixture.ReadSettingsAsync())!.AccountLabel);

        var review = await client.GetStringAsync(Management, Ct);
        Assert.Contains("Review external account", review);
        Assert.Contains("""aria-current="step">Confirm account""", review);
        Assert.DoesNotContain("handler=Save", review);
        Assert.DoesNotContain("handler=Bind", review);
        Assert.DoesNotContain("name=\"CurrentPassword\"", review);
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
        Assert.Contains("Bound account", bound);
        Assert.Contains("Edit provider", bound);
        Assert.Contains("data-oidc-dialog=\"oidc-unbind-dialog\"", bound);
        Assert.Contains("id=\"oidc-unbind-dialog\" type=\"modal\"", bound);
        Assert.Contains("id=\"oidc-delete-dialog\" type=\"modal\"", bound);
        Assert.Contains("name=\"AuthenticatorCode\"", bound);
        Assert.DoesNotContain("name=\"CurrentPassword\"", bound);
        Assert.DoesNotContain("Setup progress", bound);
        Assert.DoesNotContain("handler=Save", bound);
        var boundEdit = await client.GetStringAsync(EditProvider, Ct);
        Assert.Contains("id=\"oidc-save-password\"", boundEdit);
        Assert.Contains("id=\"oidc-save-code\"", boundEdit);
        Assert.Equal(HttpStatusCode.Redirect,
            (await fixture.SaveAsync(client, boundEdit, "replacement-secret", includeProof: true)).StatusCode);
        Assert.Equal("Synthetic identity", (await fixture.ReadSettingsAsync())!.AccountLabel);
        var rotated = await client.GetStringAsync(Management, Ct);
        Assert.DoesNotContain("replacement-secret", rotated);
        Assert.DoesNotContain(ClientSecret, rotated);
        Assert.Equal(HttpStatusCode.Redirect,
            (await PostAsync(client, "Unbind", rotated, fixture.AuthenticatorFields(rotated))).StatusCode);
        Assert.Null((await fixture.ReadSettingsAsync())!.AccountLabel);

        var unbound = await client.GetStringAsync(Management, Ct);
        var delete = fixture.AuthenticatorFields(unbound);
        var missingConfirmation = await PostAsync(client, "Delete", unbound, delete);
        var deleteError = await missingConfirmation.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Confirm deletion", deleteError);
        Assert.Contains("id=\"oidc-delete-dialog\" type=\"modal\" aria-label=\"Delete provider\" data-oidc-reopen=\"true\"", deleteError);
        Assert.NotNull(await fixture.ReadSettingsAsync());
        delete["ConfirmDelete"] = "true";
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(client, "Delete", unbound, delete)).StatusCode);
        Assert.Null(await fixture.ReadSettingsAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Account_OnlyOffersResetForEnabledConfiguredAuthenticator(bool enabled, bool configured)
    {
        await using var fixture = await Fixture.CreateAsync(configured, enabled);
        using var client = fixture.CreateClient();
        var page = await client.GetStringAsync("/Account", Ct);

        Assert.Equal(enabled, page.Contains(">Authenticator</dt>"));
        Assert.Equal(enabled && configured, page.Contains("Reset and sign out"));
        Assert.Equal(enabled && !configured, page.Contains("Setup required"));
        Assert.Contains("Edit username", page);
        Assert.Contains("Change password", page);
    }

    [Fact]
    public async Task Account_ShowsExternalSignInStatusAndBoundIdentity()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var client = fixture.CreateClient();
        var page = await client.GetStringAsync("/Account", Ct);
        Assert.Contains("Not configured", page);
        Assert.Contains(">Set up</fluent-button>", page);

        await fixture.ConfigureAsync();
        page = await client.GetStringAsync("/Account", Ct);
        Assert.Contains("Not linked", page);
        Assert.Contains(">Link account</fluent-button>", page);

        await fixture.BindAsync();
        page = await client.GetStringAsync("/Account", Ct);
        Assert.Contains("Linked", page);
        Assert.Contains("Test provider", page);
        Assert.Contains("Display only", page);
        Assert.Contains(">Manage</fluent-button>", page);
        Assert.DoesNotContain(ClientSecret, page);
    }

    [Theory]
    [InlineData("Unbind", "oidc-unbind-dialog", "Unbind account", false)]
    [InlineData("Unbind", "oidc-unbind-dialog", "Unbind account", true)]
    [InlineData("Delete", "oidc-delete-dialog", "Delete provider", false)]
    [InlineData("Delete", "oidc-delete-dialog", "Delete provider", true)]
    public async Task ProviderActions_InvalidOrMissingTotpReopensTheRequestedDialog(
        string handler, string dialogId, string title, bool missingCode)
    {
        await using var fixture = await Fixture.CreateAsync();
        using var client = fixture.CreateClient();
        await fixture.ConfigureAsync();
        await fixture.BindAsync();
        var page = await client.GetStringAsync(Management, Ct);
        var fields = fixture.ProofFields(page);
        fields["ConfirmDelete"] = "true";
        const string invalidCode = "invalid-code";
        if (missingCode)
            fields.Remove("AuthenticatorCode");
        else
            fields["AuthenticatorCode"] = invalidCode;

        var response = await PostAsync(client, handler, page, fields);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var error = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains($"id=\"{dialogId}\" type=\"modal\" aria-label=\"{title}\" data-oidc-reopen=\"true\"", error);
        Assert.Contains("Enter a valid authenticator code.", error);
        Assert.DoesNotContain(invalidCode, error);
        Assert.NotNull((await fixture.ReadSettingsAsync())!.AccountLabel);
    }

    [Theory]
    [InlineData("Unbind")]
    [InlineData("Delete")]
    public async Task ProviderActions_UseTheLocalPasswordWhenTotpIsNotConfigured(string handler)
    {
        await using var fixture = await Fixture.CreateAsync(totpConfigured: false);
        using var client = fixture.CreateClient();
        await fixture.ConfigureAsync();
        await fixture.BindAsync();
        var page = await client.GetStringAsync(Management, Ct);
        Assert.Contains("name=\"CurrentPassword\"", page);
        Assert.DoesNotContain("name=\"AuthenticatorCode\"", page);
        var fields = fixture.AuthenticatorFields(page);
        fields["ConfirmDelete"] = "true";

        var rejected = await PostAsync(client, handler, page, fields);
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        Assert.Contains("Enter your current local password.", await rejected.Content.ReadAsStringAsync(Ct));
        Assert.NotNull((await fixture.ReadSettingsAsync())!.AccountLabel);

        fields.Remove("AuthenticatorCode");
        fields["CurrentPassword"] = Password;
        var completed = await PostAsync(client, handler, page, fields);
        Assert.Equal(HttpStatusCode.Redirect, completed.StatusCode);
        var provider = await fixture.ReadSettingsAsync();
        if (handler == "Unbind")
            Assert.Null(Assert.IsType<OidcProviderSettings>(provider).AccountLabel);
        else
            Assert.Null(provider);
    }

    [Theory]
    [InlineData("password")]
    [InlineData("totp")]
    [InlineData("missing")]
    [InlineData("antiforgery")]
    public async Task BoundProviderSave_RequiresCurrentProofAndAntiforgery(string invalidField)
    {
        await using var fixture = await Fixture.CreateAsync();
        using var client = fixture.CreateClient();
        await fixture.ConfigureAsync();
        await fixture.BindAsync();
        var original = await fixture.ReadSettingsAsync();
        var page = await client.GetStringAsync(EditProvider, Ct);
        var fields = fixture.ProviderFields(page, includeProof: invalidField != "missing");
        fields["DisplayName"] = "Changed provider";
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
        Assert.Equal(original, await fixture.ReadSettingsAsync());
    }

    [Fact]
    public async Task WizardSave_RequiresAntiforgeryAndRejectsAnEditAfterBindingChangesTheRevision()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var client = fixture.CreateClient();
        var initial = await client.GetStringAsync(Management, Ct);
        var forged = await PostAsync(client, "Save", initial, fixture.ProviderFields(initial), includeToken: false);
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Null(await fixture.ReadSettingsAsync());

        Assert.Equal(HttpStatusCode.Redirect, (await fixture.SaveAsync(client, initial)).StatusCode);
        var edit = await client.GetStringAsync(EditProvider, Ct);
        var fields = fixture.ProviderFields(edit);
        fields["DisplayName"] = "Stale provider";
        await fixture.BindAsync();
        var bound = await fixture.ReadSettingsAsync();

        var stale = await PostAsync(client, "Save", edit, fields);
        Assert.Equal(HttpStatusCode.OK, stale.StatusCode);
        Assert.Contains("The provider settings changed.", await stale.Content.ReadAsStringAsync(Ct));
        Assert.Equal(bound, await fixture.ReadSettingsAsync());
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
            var inProgress = await other.GetStringAsync(EditProvider, Ct);
            Assert.Equal(HttpStatusCode.Redirect, (await fixture.SaveAsync(other, inProgress, "rotated-secret")).StatusCode);
        }
        if (fault == "sign-out")
            Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/auth/signout", Ct)).StatusCode);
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

    [Fact]
    public async Task Wizard_CancelFromReviewReturnsToBindingAndDiscardsTheExternalIdentity()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var client = fixture.CreateClient();
        await fixture.ConfigureAsync();
        var (callback, revision) = await fixture.StartAsync(client);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync(callback, Ct)).StatusCode);
        var review = await client.GetStringAsync(Management, Ct);
        var confirmation = new Dictionary<string, string> { ["AttemptId"] = ReadValue(review, "AttemptId") };

        var cancel = await PostAsync(client, "Cancel", review, confirmation);
        Assert.Equal(Management, cancel.Headers.Location?.OriginalString);
        var bind = await client.GetStringAsync(Management, Ct);
        Assert.Contains("""aria-current="step">Bind account""", bind);
        Assert.DoesNotContain("Synthetic identity", bind);
        Assert.DoesNotContain("handler=Confirm", bind);

        confirmation["Revision"] = revision;
        var stale = await PostAsync(client, "Confirm", review, confirmation);
        Assert.Contains("The binding request expired or changed.", await stale.Content.ReadAsStringAsync(Ct));
        Assert.Null((await fixture.ReadSettingsAsync())!.AccountLabel);
    }

    [Theory]
    [InlineData("CurrentPassword")]
    [InlineData("AuthenticatorCode")]
    public async Task Wizard_BindingProofFailureStaysOnTheBindingStep(string invalidField)
    {
        await using var fixture = await Fixture.CreateAsync();
        using var client = fixture.CreateClient();
        await fixture.ConfigureAsync();
        var bind = await client.GetStringAsync(Management, Ct);
        var fields = fixture.ProofFields(bind);
        fields[invalidField] = "invalid-synthetic-proof";

        var response = await PostAsync(client, "Bind", bind, fields);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var error = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("""aria-current="step">Bind account""", error);
        Assert.Contains("Verify your local password and applicable authenticator code.", error);
        Assert.DoesNotContain(fields[invalidField], error);
        Assert.DoesNotContain("handler=Confirm", error);
    }

    [Fact]
    public async Task OidcSignIn_RequiresBindingAndAnAntiforgeryProtectedPost()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var client = fixture.CreateClient(signedIn: false);
        await fixture.ConfigureAsync();
        var unbound = await client.GetStringAsync(SignIn, Ct);
        Assert.DoesNotContain("Sign in with Test provider", unbound);
        Assert.Equal(SignInFailure, (await PostSignInAsync(client, unbound)).Headers.Location?.OriginalString);

        await fixture.BindAsync();
        var bound = await client.GetStringAsync(OidcChallenge, Ct);
        Assert.Contains("Sign in with Test provider", bound);
        Assert.Contains("name=\"Password\"", bound);
        var missingToken = await client.PostAsync(OidcChallenge, new FormUrlEncodedContent([]), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, missingToken.StatusCode);
        Assert.Null(missingToken.Headers.Location);
        await fixture.StartSignInAsync(client);
    }

    [Fact]
    public async Task OidcSignIn_PostUsesTheSharedAuthenticationRateLimit()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var client = fixture.CreateClient(signedIn: false);
        var page = await client.GetStringAsync(SignIn, Ct);
        for (var request = 0; request < 8; request++)
            Assert.Equal(HttpStatusCode.Redirect, (await PostSignInAsync(client, page)).StatusCode);

        var limited = await PostSignInAsync(client, page);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);
    }

    [Fact]
    public async Task OidcSignIn_IssuesTheLocalAdminSessionAndChallengesAgainAfterSignOut()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var client = fixture.CreateClient(signedIn: false);
        await fixture.ConfigureAsync();
        await fixture.BindAsync();

        var firstCallback = await fixture.StartSignInAsync(client);
        var first = await client.GetAsync(firstCallback, Ct);
        Assert.Equal("/", first.Headers.Location?.OriginalString);
        Assert.Equal("admin", await ReadUsernameAsync(client));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/admin/auth/me", Ct)).StatusCode);
        await client.GetAsync("/auth/signout", Ct);
        await AssertSignedOutAsync(client);
        Assert.Equal(SignInFailure, (await client.GetAsync(firstCallback, Ct)).Headers.Location?.OriginalString);
        await AssertSignedOutAsync(client);

        var secondCallback = await fixture.StartSignInAsync(client);
        Assert.NotEqual(firstCallback, secondCallback);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync(secondCallback, Ct)).StatusCode);
        Assert.Equal("admin", await ReadUsernameAsync(client));
    }

    [Theory]
    [InlineData("issuer")]
    [InlineData("subject")]
    [InlineData("bound-issuer")]
    [InlineData("provider-cancel")]
    [InlineData("provider-error")]
    [InlineData("expired")]
    [InlineData("state")]
    [InlineData("other-browser")]
    [InlineData("before-callback")]
    [InlineData("during-callback")]
    public async Task OidcSignIn_RejectsAnInvalidCallbackWithoutIssuingAnAdminCookie(string fault)
    {
        await using var fixture = await Fixture.CreateAsync();
        using var client = fixture.CreateClient(signedIn: false);
        using var other = fixture.CreateClient(signedIn: false);
        await fixture.ConfigureAsync();
        await fixture.BindAsync(fault == "bound-issuer" ? "https://PROVIDER.example" : Authority);
        var callback = await fixture.StartSignInAsync(client, fault);
        if (fault == "expired") fixture.Clock.Advance(TimeSpan.FromMinutes(11));
        if (fault == "before-callback") await fixture.ReviseAsync();
        if (fault == "during-callback") fixture.OnTokenRequest(fixture.ReviseAsync);

        var callbackClient = fault == "other-browser" ? other : client;
        var failed = await callbackClient.GetAsync(callback, Ct);
        Assert.Equal(SignInFailure, failed.Headers.Location?.OriginalString);
        var page = await callbackClient.GetStringAsync(failed.Headers.Location, Ct);
        Assert.Contains("Third-party sign-in was unsuccessful.", page);
        Assert.Contains("name=\"Password\"", page);
        Assert.DoesNotContain("synthetic-provider-error", page);
        await AssertSignedOutAsync(callbackClient);
    }

    [Theory]
    [InlineData("Unbind")]
    [InlineData("Delete")]
    [InlineData("Rebind")]
    public async Task OidcSession_AccountRefreshKeepsProvenanceAndBindingChangesRevokeIt(string change)
    {
        await using var fixture = await Fixture.CreateAsync();
        using var external = fixture.CreateClient(signedIn: false);
        using var local = fixture.CreateClient();
        await fixture.ConfigureAsync();
        await fixture.BindAsync();
        await external.GetAsync(await fixture.StartSignInAsync(external), Ct);
        Assert.Equal("admin", await ReadUsernameAsync(external));

        var accountPage = await external.GetStringAsync("/Account", Ct);
        using var update = new HttpRequestMessage(HttpMethod.Put, "/api/account")
        {
            Content = JsonContent.Create(new { Username = "owner", CurrentPassword = Password })
        };
        update.Headers.Add("RequestVerificationToken", ReadValue(accountPage, "__RequestVerificationToken"));
        Assert.Equal(HttpStatusCode.NoContent, (await external.SendAsync(update, Ct)).StatusCode);
        Assert.Equal("owner", await ReadUsernameAsync(external));

        var settings = await local.GetStringAsync(EditProvider, Ct);
        Assert.Equal(HttpStatusCode.Redirect, (await fixture.SaveAsync(local, settings, "rotated-secret", includeProof: true)).StatusCode);
        Assert.Equal("owner", await ReadUsernameAsync(external));

        settings = await local.GetStringAsync(Management, Ct);
        var fields = fixture.AuthenticatorFields(settings);
        fields["ConfirmDelete"] = "true";
        var handler = change == "Delete" ? "Delete" : "Unbind";
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(local, handler, settings, fields)).StatusCode);
        if (change == "Rebind") await fixture.BindAsync();

        await AssertSignedOutAsync(external);
        Assert.Equal(HttpStatusCode.OK, (await local.GetAsync("/api/account", Ct)).StatusCode);
        var signInPage = await external.GetStringAsync(SignIn, Ct);
        if (change != "Rebind") Assert.DoesNotContain("Sign in with Test provider", signInPage);
    }

    [Fact]
    public async Task RemovedLocalAccount_RevokesBothSessionTypesEvenWhenTheUsernameIsReused()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var external = fixture.CreateClient(signedIn: false);
        using var local = fixture.CreateClient();
        await fixture.ConfigureAsync();
        await fixture.BindAsync();
        await external.GetAsync(await fixture.StartSignInAsync(external), Ct);
        Assert.Equal("admin", await ReadUsernameAsync(external));
        Assert.Equal("admin", await ReadUsernameAsync(local));

        await fixture.RecreateAccountAsync();

        await AssertSignedOutAsync(external);
        await AssertSignedOutAsync(local);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovedLocalAccount_RevokesPendingAuthenticatorSessions(bool totpConfigured)
    {
        await using var fixture = await Fixture.CreateAsync(totpConfigured);
        using var client = fixture.CreateClient(signedIn: false);
        var signInPage = await client.GetStringAsync(SignIn, Ct);
        var passwordResponse = await client.PostAsync(SignIn, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Username"] = "admin",
            ["Password"] = Password,
            ["__RequestVerificationToken"] = ReadValue(signInPage, "__RequestVerificationToken")
        }), Ct);
        Assert.Equal(HttpStatusCode.Redirect, passwordResponse.StatusCode);
        var pendingPath = passwordResponse.Headers.Location!;
        Assert.Contains(totpConfigured ? "verify-authenticator" : "setup-authenticator", pendingPath.OriginalString);
        var pendingPage = await client.GetStringAsync(pendingPath, Ct);

        await fixture.RecreateAccountAsync(totpConfigured);

        var rejected = await client.PostAsync(pendingPath, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["AuthenticatorCode"] = new Totp(Base32Encoding.ToBytes(TotpSecret)).ComputeTotp(),
            ["__RequestVerificationToken"] = ReadValue(pendingPage, "__RequestVerificationToken")
        }), Ct);
        Assert.Equal(SignIn, rejected.Headers.Location?.OriginalString);
        Assert.Equal(SignIn, (await client.GetAsync(pendingPath, Ct)).Headers.Location?.OriginalString);
        await AssertSignedOutAsync(client);
    }

    private static async Task<string> ReadUsernameAsync(HttpClient client)
    {
        var account = await client.GetFromJsonAsync<Dictionary<string, string>>(IdentityEndpoint, Ct);
        return account!["userName"];
    }

    private static async Task AssertSignedOutAsync(HttpClient client) =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/account", Ct)).StatusCode);

    private static Task<HttpResponseMessage> PostSignInAsync(HttpClient client, string page) =>
        client.PostAsync(OidcChallenge, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ReadValue(page, "__RequestVerificationToken")
        }), Ct);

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

        public static async Task<Fixture> CreateAsync(bool totpConfigured = true, bool totpEnabled = true)
        {
            var provider = new SyntheticProvider();
            var factory = AdminAuthorizationIntegrationTests.CreateFactory(
                settings: new Dictionary<string, string> { ["Authentication:Totp:Enabled"] = totpEnabled.ToString() },
                configureTestServices: services =>
                {
                    services.AddSingleton<TestClock>();
                    services.AddSingleton<TimeProvider>(sp => sp.GetRequiredService<TestClock>());
                    services.AddSingleton<OidcPublicEndpoints, TestPublicEndpoints>();
                    services.AddHttpClient(OidcProtocol.BackchannelClient)
                        .ConfigurePrimaryHttpMessageHandler(() => provider);
                }, setupComplete: false);
            using var scope = factory.Services.CreateScope();
            var services = scope.ServiceProvider;
            var account = new LocalAccountSettings
            {
                Username = "admin",
                TotpSecret = TotpSecret,
                IsTotpEnabled = totpConfigured,
                SetupRevision = Guid.NewGuid()
            };
            account.PasswordHash = services.GetRequiredService<ILocalAccountPasswordService>().HashPassword(account, Password);
            await services.GetRequiredService<ILocalAccountStore>().SaveAsync(account, Ct);
            return new Fixture(factory, provider, account);
        }

        public HttpClient CreateClient(bool signedIn = true)
        {
            var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                BaseAddress = new Uri(Origin)
            });
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Elf-Oidc-Test/1.0");
            if (!signedIn) return client;

            var cookie = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(ElfAuthSchemes.Local);
            var principal = LocalAccountPrincipalFactory.CreateSession(account);
            var ticket = cookie.TicketDataFormat.Protect(new AuthenticationTicket(principal, ElfAuthSchemes.Local));
            client.DefaultRequestHeaders.Add("Cookie", $"{cookie.Cookie.Name}={ticket}");
            return client;
        }

        public Dictionary<string, string> AuthenticatorFields(string page) => new()
        {
            ["Revision"] = ReadValue(page, "Revision"),
            ["AuthenticatorCode"] = new Totp(Base32Encoding.ToBytes(TotpSecret)).ComputeTotp()
        };

        public Dictionary<string, string> ProofFields(string page)
        {
            var fields = AuthenticatorFields(page);
            fields["CurrentPassword"] = Password;
            return fields;
        }

        public Dictionary<string, string> ProviderFields(string page, string? secret = null, bool includeProof = false)
        {
            Dictionary<string, string> fields = includeProof ? ProofFields(page) : new() { ["Revision"] = ReadValue(page, "Revision") };
            fields["DisplayName"] = "Test provider";
            fields["Authority"] = Authority;
            fields["ClientId"] = ClientId;
            fields["ClientSecret"] = secret ?? ClientSecret;
            return fields;
        }

        public Task<HttpResponseMessage> SaveAsync(HttpClient client, string page, string? secret = null, bool includeProof = false) =>
            PostAsync(client, "Save", page, ProviderFields(page, secret, includeProof));

        public async Task ConfigureAsync()
        {
            using var scope = factory.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<OidcProviderStore>()
                .SaveAsync(account.Id, null, "Test provider", Authority, ClientId, ClientSecret, Ct);
        }

        public async Task BindAsync(string issuer = Authority)
        {
            using var scope = factory.Services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<OidcProviderStore>();
            var settings = (await store.ReadAsync(account.Id, Ct))!;
            await store.BindAsync(account.Id, settings.Revision, issuer, "synthetic-identity", "Display only", Ct);
        }

        public async Task ReviseAsync()
        {
            using var scope = factory.Services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<OidcProviderStore>();
            var settings = (await store.ReadAsync(account.Id, Ct))!;
            await store.SaveAsync(account.Id, settings.Revision, "Renamed test provider", Authority, ClientId, null, Ct);
        }

        public async Task RecreateAccountAsync(bool totpConfigured = false)
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ElfDbContext>();
            var accountRow = await db.ElfConfiguration.SingleAsync(Ct);
            await db.OidcProvider.LoadAsync(Ct);
            db.ElfConfiguration.Remove(accountRow);
            await db.SaveChangesAsync(Ct);
            var replacement = new LocalAccountSettings
            {
                Username = account.Username,
                PasswordHash = account.PasswordHash,
                SetupRevision = Guid.NewGuid(),
                TotpSecret = TotpSecret,
                IsTotpEnabled = totpConfigured
            };
            await scope.ServiceProvider.GetRequiredService<ILocalAccountStore>().SaveAsync(replacement, Ct);
            Assert.NotEqual(account.Id, replacement.Id);
        }

        public void OnTokenRequest(Func<Task> callback) => provider.OnTokenRequest = callback;

        public async Task<Uri> StartSignInAsync(HttpClient client, string fault = "")
        {
            var page = await client.GetStringAsync(SignIn, Ct);
            var challenge = await PostSignInAsync(client, page);
            Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
            var redirect = challenge.Headers.Location!;
            Assert.Equal($"{Authority}/authorize", redirect.GetLeftPart(UriPartial.Path));
            Assert.Equal("login", QueryHelpers.ParseQuery(redirect.Query)["prompt"].ToString());
            return provider.CreateCallback(redirect, fault);
        }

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

        public Func<Task>? OnTokenRequest { get; set; }

        public Uri CreateCallback(Uri challenge, string fault)
        {
            var parameters = QueryHelpers.ParseQuery(challenge.Query);
            Assert.Equal("code", parameters["response_type"].ToString());
            Assert.Equal("S256", parameters["code_challenge_method"].ToString());
            Assert.Equal($"{Origin}/signin-oidc", parameters["redirect_uri"].ToString());
            Assert.False(string.IsNullOrWhiteSpace(parameters["nonce"]));
            var state = fault == "state" ? "invalid" : parameters["state"].ToString();
            if (fault is "provider-cancel" or "provider-error")
            {
                return new Uri(QueryHelpers.AddQueryString(parameters["redirect_uri"].ToString(),
                    new Dictionary<string, string?>
                    {
                        ["error"] = fault == "provider-cancel" ? "access_denied" : "server_error",
                        ["error_description"] = "synthetic-provider-error",
                        ["state"] = state
                    }));
            }
            var code = Guid.NewGuid().ToString("N");
            _codes[code] = new(parameters["nonce"].ToString(), parameters["code_challenge"].ToString(), fault);
            return new Uri(QueryHelpers.AddQueryString(parameters["redirect_uri"].ToString(),
                new Dictionary<string, string?> { ["code"] = code, ["state"] = state }));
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
                return Json(new
                {
                    keys = new[] { new { kty = "RSA", kid = "fixture", alg = "RS256",
                    n = Base64UrlEncoder.Encode(parameters.Modulus!), e = Base64UrlEncoder.Encode(parameters.Exponent!) } }
                });
            }

            Assert.Equal("/token", endpoint);
            Assert.Equal(HttpMethod.Post, request.Method);
            var fields = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
            if (!_codes.TryRemove(fields["code"].ToString(), out var authorization))
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "invalid_grant" }) };

            Assert.Equal(ClientId, fields["client_id"].ToString());
            Assert.Equal(ClientSecret, fields["client_secret"].ToString());
            Assert.Equal($"{Origin}/signin-oidc", fields["redirect_uri"].ToString());
            Assert.Equal(authorization.Challenge, Base64UrlEncoder.Encode(SHA256.HashData(
                Encoding.ASCII.GetBytes(fields["code_verifier"].ToString()))));
            if (OnTokenRequest is { } callback) await callback();
            using var wrongKey = authorization.Fault == "signature" ? RSA.Create(2048) : null;
            var key = new RsaSecurityKey(wrongKey ?? _signingKey) { KeyId = "fixture" };
            var now = DateTime.UtcNow;
            var jwt = new JwtSecurityToken(
                authorization.Fault == "issuer" ? "https://different.example" : Authority,
                authorization.Fault == "audience" ? "another-client" : ClientId,
                [
                    new Claim("sub", authorization.Fault == "subject" ? "Synthetic-identity" : "synthetic-identity"),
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
