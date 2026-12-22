using ImapSmtpMcp.Accounts;
using ImapSmtpMcp.Mail;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace ImapSmtpMcp.Pages;

/// <summary>
/// Creates the single account, once. Offered only while there is none, and only to whoever holds
/// the setup token from the server log; afterwards it answers 404.
/// </summary>
public sealed class SetupModel : PageModel {
    private readonly LocalAccountService _accounts;
    private readonly SetupToken _token;
    private readonly SignInThrottle _throttle;

    public SetupModel(LocalAccountService accounts, SetupToken token, SignInThrottle throttle,
        IOptions<MailOptions> mail, IOptions<AccountOptions> accountOptions) {
        _accounts = accounts;
        _token = token;
        _throttle = throttle;
        MailboxAddress = mail.Value.Address;
        MinPasswordLength = accountOptions.Value.MinPasswordLength;
    }

    public string MailboxAddress { get; }
    public int MinPasswordLength { get; }

    [BindProperty] public string SetupToken { get; set; } = "";
    [BindProperty] public string UserName { get; set; } = "";
    [BindProperty] public string Password { get; set; } = "";
    [BindProperty] public string Confirm { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }

    public string? Error { get; private set; }
    public bool Done { get; private set; }

    public string ContinueUrl => Url.IsLocalUrl(ReturnUrl) ? ReturnUrl! : Url.Page("/Account/Login")!;

    public async Task<IActionResult> OnGetAsync() =>
        await _accounts.ExistsAsync() ? NotFound() : Page();

    public async Task<IActionResult> OnPostAsync() {
        if (await _accounts.ExistsAsync()) {
            return NotFound();
        }
        var client = "setup:" + (HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");
        if (_throttle.IsLockedOut(client)) {
            Error = "Too many failed attempts. Try again later.";
            return Page();
        }
        if (!_token.Matches(SetupToken)) {
            _throttle.RecordFailure(client);
            Error = "The setup token is wrong.";
            return Page();
        }
        if (Password != Confirm) {
            Error = "The passwords do not match.";
            return Page();
        }
        Error = await _accounts.CreateAsync(UserName, Password);
        Done = Error is null;
        Password = Confirm = SetupToken = "";
        return Page();
    }
}
