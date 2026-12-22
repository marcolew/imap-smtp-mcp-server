using System.Security.Claims;
using ImapSmtpMcp.Accounts;
using ImapSmtpMcp.Mail;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace ImapSmtpMcp.Pages.Account;

public sealed class LoginModel : PageModel {
    private readonly LocalAccountService _accounts;

    public LoginModel(LocalAccountService accounts, IOptions<MailOptions> mail) {
        _accounts = accounts;
        MailboxAddress = mail.Value.Address;
    }

    public string MailboxAddress { get; }

    [BindProperty]
    public string UserName { get; set; } = "";

    [BindProperty]
    public string Password { get; set; } = "";

    public string? Error { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? returnUrl) {
        // Nothing to sign in to yet: send the operator to the one-time setup.
        if (!await _accounts.ExistsAsync()) {
            return RedirectToPage("/Setup", new { returnUrl });
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl) {
        var client = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var result = await _accounts.ValidateCredentialsAsync(UserName, Password, client);
        if (!result.Succeeded || result.Account is null) {
            Error = result.Error ?? "Sign-in failed.";
            Password = "";
            return Page();
        }

        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

        var identity = new ClaimsIdentity(CookieAuthenticationDefaults.AuthenticationScheme);
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, result.Account.SecurityStamp.ToString()));
        identity.AddClaim(new Claim(ClaimTypes.Name, result.Account.UserName));
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = false });

        // Only ever to a local URL: anything else would make this page an open redirect.
        return Url.IsLocalUrl(returnUrl) ? Redirect(returnUrl!) : RedirectToPage("/Account/SignedIn");
    }
}
