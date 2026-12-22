using ImapSmtpMcp.OAuth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ImapSmtpMcp.Pages.Account;

[Authorize(Policy = OAuthConfiguration.InteractiveUserPolicy)]
public sealed class SignedInModel : PageModel {
    public string UserName => User.Identity?.Name ?? "";
}
