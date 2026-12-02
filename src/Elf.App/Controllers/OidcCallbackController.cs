using Elf.App.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Elf.App.Controllers;

public class OidcCallbackController(OidcProtocol protocol) : ControllerBase
{
    [AllowAnonymous]
    [HttpGet(OidcBindingFlow.CallbackPath)]
    [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> ReturnAsync()
    {
        if (protocol.IsSignInCallback(Request))
        {
            return await protocol.CompleteSignInAsync(HttpContext)
                ? RedirectToPage("/Index")
                : RedirectToPage("/Auth/SignIn", new { oidcFailed = true });
        }

        if (User.Identity?.IsAuthenticated != true)
            return RedirectToPage("/Auth/SignIn", new { oidcFailed = true });

        var completed = await protocol.CompleteBindingAsync(HttpContext);
        return RedirectToPage("/AccountOidc", new { bindingFailed = completed ? (bool?)null : true });
    }
}
