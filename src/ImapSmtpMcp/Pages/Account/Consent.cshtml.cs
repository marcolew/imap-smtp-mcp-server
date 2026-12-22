using ImapSmtpMcp.Mail;
using ImapSmtpMcp.OAuth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;

namespace ImapSmtpMcp.Pages.Account;

[Authorize(Policy = OAuthConfiguration.InteractiveUserPolicy)]
public sealed class ConsentModel : PageModel {
    private readonly IOpenIddictApplicationManager _applications;

    public ConsentModel(IOpenIddictApplicationManager applications, IOptions<MailOptions> mail) {
        _applications = applications;
        MailboxAddress = mail.Value.Address;
    }

    public string MailboxAddress { get; }
    public string ClientName { get; private set; } = "An application";
    public string UserName { get; private set; } = "";
    public List<string> Scopes { get; } = [];
    public bool SendsMail { get; private set; }
    public string RedirectHost { get; private set; } = "";
    public bool IsLoopbackRedirect { get; private set; }

    /// <summary>The original authorization request, re-posted with the approval.</summary>
    public Dictionary<string, string> RequestParameters { get; } = [];

    public async Task<IActionResult> OnGetAsync(string? returnUrl) {
        // returnUrl comes from this server's own authorization endpoint, so it must be local.
        if (!Url.IsLocalUrl(returnUrl)) {
            return BadRequest("Invalid consent request.");
        }

        UserName = User.Identity?.Name ?? "";

        var query = QueryHelpers.ParseQuery(returnUrl!.Contains('?') ? returnUrl[returnUrl.IndexOf('?')..] : string.Empty);
        foreach (var (key, values) in query) {
            RequestParameters[key] = values.ToString();
        }

        if (RequestParameters.TryGetValue(OpenIddictConstants.Parameters.Scope, out var scope)) {
            foreach (var value in scope.Split(' ', StringSplitOptions.RemoveEmptyEntries)) {
                Scopes.Add(Describe(value));
                SendsMail |= value == OAuthConfiguration.SendScope;
            }
        }

        if (RequestParameters.TryGetValue(OpenIddictConstants.Parameters.RedirectUri, out var redirectUri)
            && Uri.TryCreate(redirectUri, UriKind.Absolute, out var parsed)) {
            RedirectHost = parsed.IsDefaultPort ? parsed.Host : $"{parsed.Host}:{parsed.Port}";
            IsLoopbackRedirect = parsed.IsLoopback;
        }
        else {
            RedirectHost = "an unknown address";
        }

        if (RequestParameters.TryGetValue(OpenIddictConstants.Parameters.ClientId, out var clientId)) {
            var application = await _applications.FindByClientIdAsync(clientId);
            ClientName = application is null ? clientId : await _applications.GetDisplayNameAsync(application) ?? clientId;
        }

        return Page();
    }

    private static string Describe(string scope) => scope switch {
        OAuthConfiguration.ReadScope => "Read mail — list folders, search and read messages, download attachments.",
        OAuthConfiguration.WriteScope => "Organise mail — mark messages, move them or put them in the trash, create folders, save drafts.",
        OAuthConfiguration.SendScope => "Send mail — new messages, replies and forwards, in your name.",
        OpenIddictConstants.Scopes.OfflineAccess => "Stay connected without asking you to sign in again.",
        _ => scope,
    };
}
