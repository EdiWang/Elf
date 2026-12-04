using Elf.App.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace Elf.App.Tests;

public class ElfAdminAuthenticationRegistrationTests
{
    [Fact]
    public async Task AddElfAdminAuthentication_RegistersCookieSchemesAndLocalServices()
    {
        using var serviceProvider = BuildServiceProvider();

        var authenticationOptions = serviceProvider.GetRequiredService<IOptions<AuthenticationOptions>>().Value;
        Assert.Equal(ElfAuthSchemes.Local, authenticationOptions.DefaultScheme);

        var schemeProvider = serviceProvider.GetRequiredService<IAuthenticationSchemeProvider>();
        Assert.NotNull(await schemeProvider.GetSchemeAsync(ElfAuthSchemes.Local));
        Assert.NotNull(await schemeProvider.GetSchemeAsync(ElfAuthSchemes.InitialAccountSetup));
        Assert.NotNull(await schemeProvider.GetSchemeAsync(ElfAuthSchemes.LocalAccountSetup));
        Assert.NotNull(await schemeProvider.GetSchemeAsync(ElfAuthSchemes.LocalAccountTwoFactor));

        Assert.IsType<LocalAccountPasswordService>(serviceProvider.GetRequiredService<ILocalAccountPasswordService>());
        Assert.IsType<LocalAccountTotpService>(serviceProvider.GetRequiredService<ILocalAccountTotpService>());
    }

    [Fact]
    public async Task AdminPolicy_RequiresAdministratorRole()
    {
        using var serviceProvider = BuildServiceProvider();
        var authorizationService = serviceProvider.GetRequiredService<IAuthorizationService>();

        var nonAdmin = CreatePrincipal("owner", roles: []);
        var admin = CreatePrincipal("owner", roles: ["Administrator"]);

        Assert.False((await authorizationService.AuthorizeAsync(
            nonAdmin,
            null,
            ElfAuthorizationPolicies.Admin)).Succeeded);
        Assert.True((await authorizationService.AuthorizeAsync(
            admin,
            null,
            ElfAuthorizationPolicies.Admin)).Succeeded);
    }

    private static ServiceProvider BuildServiceProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions();
        services.AddElfAdminAuthentication(new ConfigurationBuilder().Build());

        return services.BuildServiceProvider();
    }

    private static ClaimsPrincipal CreatePrincipal(string userName, string[] roles)
    {
        var claims = new List<Claim> { new(ClaimTypes.Name, userName) };
        claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, ElfAuthSchemes.Local));
    }
}
