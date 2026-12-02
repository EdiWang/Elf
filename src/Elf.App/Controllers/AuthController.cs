using Elf.App.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Elf.App.Controllers;

[Route("auth")]
public class AuthController : ControllerBase
{
    [HttpGet("signout")]
    public async Task<IActionResult> SignOutAsync()
    {
        await HttpContext.SignOutAsync(ElfAuthSchemes.Local);
        await HttpContext.SignOutAsync(ElfAuthSchemes.LocalAccountSetup);
        await HttpContext.SignOutAsync(ElfAuthSchemes.LocalAccountTwoFactor);
        return RedirectToPage("/Index");
    }

    [AllowAnonymous]
    [HttpGet("accessdenied")]
    [HttpGet("/account/accessdenied")]
    public IActionResult AccessDenied()
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        return Content("Access Denied");
    }

    [Authorize(Policy = ElfAuthorizationPolicies.Admin)]
    [HttpGet("me")]
    public IActionResult Me()
    {
        return Ok(new { UserName = User.Identity?.Name ?? "Anonymous" });
    }
}
