using Elf.App.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Elf.App.Controllers;

public class OidcBindingController(OidcBindingProtocol binding) : ControllerBase
{
    [AllowAnonymous]
    [HttpGet(OidcBindingFlow.CallbackPath)]
    [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> ReturnAsync()
    {
        var completed = await binding.CompleteAsync(HttpContext);
        return RedirectToPage("/AccountOidc", new { bindingFailed = completed ? (bool?)null : true });
    }
}
