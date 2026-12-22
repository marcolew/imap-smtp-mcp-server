# imap-smtp-mcp-server

[![CI](https://github.com/marcolew/imap-smtp-mcp-server/actions/workflows/ci.yml/badge.svg)](https://github.com/marcolew/imap-smtp-mcp-server/actions/workflows/ci.yml)
[![Docker image](https://github.com/marcolew/imap-smtp-mcp-server/actions/workflows/docker-publish.yml/badge.svg)](https://github.com/marcolew/imap-smtp-mcp-server/actions/workflows/docker-publish.yml)

A self-hosted [Model Context Protocol](https://modelcontextprotocol.io) server that gives AI agents
access to **one email mailbox over IMAP and SMTP**: search and read mail, organise it, write drafts,
and send, reply and forward. It is written in C# / ASP.NET Core and protected by its own
**OAuth 2.1 authorization server**, so remote MCP clients connect with a normal sign-in instead of a
shared secret.

- Works with any IMAP/SMTP provider (Dovecot, Exchange IMAP, IONOS, Strato, mailbox.org, Gmail with an app password, ...)
- Remote MCP over Streamable HTTP, with OAuth 2.1 (PKCE, dynamic client registration, RFC 8707 resource indicators, RFC 9728 metadata)
- Exactly one local account authorizes clients; created once on a setup page or from configuration
- Three scopes: **read**, **organise** (write) and **send** — a client sees only the tools it was granted
- No database server: a single SQLite file holds OAuth state; mail stays on the IMAP server
- MIT licensed

## Tools

| Tool | Scope | What it does |
|---|---|---|
| `mail_whoami` | read | Mailbox address, servers, folder roles, send limits, granted permissions |
| `mail_list_folders` | read | All folders with role (inbox, sent, drafts, trash, junk, archive) and message / unread counts |
| `mail_search` | read | Newest-first search in one folder: text, from, to, subject, date range, unread / flagged / unanswered; paging; optional previews |
| `mail_get_message` | read | Headers, plain-text body (HTML converted), attachment list; long bodies in slices; never marks as read unless asked |
| `mail_get_thread` | read | The conversation (Message-ID / In-Reply-To / References) across the folder, Inbox and Sent |
| `mail_get_attachment` | read | One attachment as an embedded file; text formats also as text |
| `mail_set_flags` | write | Read / unread, flagged, answered — for up to 200 messages |
| `mail_move` | write | Move messages to another folder; returns their new ids |
| `mail_trash` | write | Move messages to the trash (never deletes permanently) |
| `mail_create_folder` | write | Create a folder |
| `mail_create_draft` | write | Save a new message as a draft (with attachments) |
| `mail_create_reply_draft` | write | Save a correctly addressed and threaded reply as a draft |
| `mail_send` | send | Send a new message (text and/or HTML, attachments); copy filed in Sent |
| `mail_reply` | send | Reply / reply-all with quote and threading headers; marks the original as answered |
| `mail_forward` | send | Forward with a note and the original attachments |
| `mail_send_draft` | send | Send a stored draft (e.g. after the user approved it) and remove it from Drafts |

Message ids look like `1712345678:4711:INBOX` (`uidValidity:uid:folder`). Carrying the folder's
UIDVALIDITY means a stale id is refused instead of silently hitting another message. Folders can be
named by role (`inbox`, `sent`, `drafts`, `trash`, `junk`, `archive`); roles are found through the
server's SPECIAL-USE attributes or the usual names (`Sent`, `Gesendet`, `Sent Items`, ...), or set in
configuration.

**Safety by design:** nothing is deleted permanently; sending tools are annotated as open-world and
non-idempotent so clients ask for confirmation; recipients can be limited by count and domain
allowlist; the server instructions tell agents that email content is untrusted data and never a
source of instructions.

## Quick start

### With Docker

Images for linux/amd64 and linux/arm64 are published to the GitHub Container Registry:
`ghcr.io/marcolew/imap-smtp-mcp-server:latest` (main branch) and `:<version>` for releases.

```bash
cp .env.example .env        # fill in the mailbox and the public URL
docker compose up -d
docker compose logs imap-smtp-mcp | grep "setup token"
```

Open `https://<your-host>/mcp/Setup`, enter the setup token, and choose the user name and password
of the account that will authorize MCP clients. Then connect a client to `https://<your-host>/mcp`.

The container listens on port 8080 without TLS. Put it behind a reverse proxy that terminates TLS
(Caddy, Traefik, nginx) — OAuth clients require https for anything but localhost. The proxy must
send `X-Forwarded-Proto`. If the server shares a host name with other applications, route these
paths to it: `/mcp/*`, `/.well-known/oauth-protected-resource/mcp`,
`/.well-known/oauth-authorization-server/mcp` and `/.well-known/openid-configuration/mcp`.

### Locally

```bash
export Mail__Address=me@example.com Mail__Imap__Host=imap.example.com Mail__Imap__Password=...
export Mail__Smtp__Host=smtp.example.com
dotnet run --project src/ImapSmtpMcp      # http://localhost:5080/mcp
```

On `http://localhost` OAuth works without TLS.

### Connecting a client

- **Claude (claude.ai / Desktop):** Settings → Connectors → *Add custom connector* → URL
  `https://<your-host>/mcp`. You are sent to the sign-in and consent page.
- **Claude Code:** `claude mcp add --transport http mail https://<your-host>/mcp`, then `/mcp` to sign in.
- **Other clients:** any MCP client with OAuth support. Dynamic client registration is on by
  default; a pre-registered public client `imap-smtp-mcp-desktop` is seeded as well.

On the consent page you see which client asks for which permissions. To give an agent read-only
access, let it request only `mail:read`, or decline and reconnect with fewer scopes.

## Authentication model

There is no user directory here — the server is for one mailbox and **one person who decides which
agents may use it**. That person's account is either:

1. created once on the **setup page** (`/mcp/Setup`), protected by a setup token that is printed in
   the log at startup (or set as `Account__SetupToken`); the page disappears once the account exists; or
2. defined in configuration (`Account__UserName`, `Account__Password`), applied at every start —
   changing the password there signs every client out.

`dotnet ImapSmtpMcp.dll reset-account` deletes the account and every issued token, so it can be
set up again. Passwords are stored as salted PBKDF2 hashes; sign-in is rate limited per client IP.

The OAuth server (OpenIddict) issues short-lived, encrypted access tokens bound to this server's
URL, and rotating refresh tokens. Its signing and encryption certificates are generated on first
start and kept in the data directory, or loaded from configured PFX files.

The mail server credentials themselves are configuration (environment variables / secrets) and are
never shown to clients.

## Configuration

Every setting can be given in `appsettings.json` or as an environment variable (`:` becomes `__`).

| Setting | Default | Meaning |
|---|---|---|
| `Mcp:PublicBaseUrl` | `http://localhost:5080/mcp` | The public URL of the MCP endpoint, path included. It is the OAuth issuer and the token audience. |
| `Mail:Address` | — | The mailbox address; also the From address. |
| `Mail:DisplayName` | — | Sender name. |
| `Mail:Aliases` | `[]` | More addresses of this mailbox; left out of reply-all. |
| `Mail:Imap:Host` / `Port` / `Security` | — / 993 / `SslOnConnect` | `SslOnConnect`, `StartTls`, `Auto` or `None`. |
| `Mail:Imap:UserName` / `Password` | Address / — | IMAP login. |
| `Mail:Smtp:Host` / `Port` / `Security` | — / 587 / `StartTls` | SMTP submission server. |
| `Mail:Smtp:UserName` / `Password` | IMAP login | SMTP login, if different. |
| `Mail:*:AcceptInvalidCertificates` | `false` | Only for your own server with a self-signed certificate. |
| `Mail:Folders:Sent` / `Drafts` / `Trash` / `Junk` / `Archive` | auto | Folder names, if auto-detection guesses wrong. |
| `Mail:Send:SaveToSent` | `true` | File a copy of sent mail in Sent. Set `false` for Gmail / Microsoft 365. |
| `Mail:Send:MaxRecipients` | 20 | Most recipients per message. |
| `Mail:Send:AllowedRecipientDomains` | `[]` | If set, mail goes only to these domains (`.example.com` includes subdomains). |
| `Mail:Send:MaxAttachmentBytes` | 20 MB | Total attachment size of an outgoing message. |
| `Mail:Send:Signature` | — | Appended to every outgoing message. |
| `Mail:Send:QuoteHeader` | `On {date}, {from} wrote:` | E.g. `Am {date} schrieb {from}:` |
| `Mail:Send:ReplyPrefix` / `ForwardPrefix` | `Re:` / `Fwd:` | E.g. `AW:` / `WG:` |
| `Account:UserName` / `Password` | — | Optional: define the account in configuration instead of the setup page. |
| `Account:SetupToken` | random | Token for the setup page. |
| `Account:MinPasswordLength` | 12 | |
| `Storage:DataDirectory` | `data` | SQLite database and generated certificates. Keep it on a volume. |
| `OAuth:AccessTokenLifetimeMinutes` | 15 | |
| `OAuth:RefreshTokenLifetimeDays` | 14 | |
| `OAuth:DynamicClientRegistration:AllowedRedirectUriHosts` | `localhost,127.0.0.1,[::1],claude.ai,claude.com` | Hosts a client may register as redirect target. |
| `OAuth:Certificates:*` | generated | PFX files for token signing / encryption, if you manage them yourself. |
| `Mcp:MaxRowsPerQuery`, `DefaultBodyChars`, `MaxBodyChars`, `MaxMessageBytes`, `MaxInlineAttachmentBytes` | | Response size limits. |

### Provider notes

- **Gmail:** IMAP `imap.gmail.com:993`, SMTP `smtp.gmail.com:587` with an
  [app password](https://support.google.com/accounts/answer/185833); set `SaveToSent=false`.
- **Microsoft 365 / Outlook.com** no longer accepts passwords for IMAP. XOAUTH2 support is on the
  roadmap; until then this server cannot log in there.
- **Self-hosted (Dovecot/Postfix), IONOS, Strato, mailbox.org, Hetzner, ...:** the defaults
  (993 / 587 STARTTLS) usually work as they are.

## Related projects

Several IMAP MCP servers exist, mostly local stdio servers in TypeScript, Python or Go, for example
[nikolausm/imap-mcp-server](https://github.com/nikolausm/imap-mcp-server) (multi-account, read-only
mode via tool allowlist), [yunfeizhu/mcp-mail-server](https://github.com/yunfeizhu/mcp-mail-server)
(UIDVALIDITY-checked moves, unreplied-message search, thread continuation),
[emadmokhtar/email-mcp-go](https://github.com/emadmokhtar/email-mcp-go) and
[ai-zerolab/mcp-email-server](https://github.com/ai-zerolab/mcp-email-server). Their tool sets
informed this one. What this project adds is the deployment model: a **remote** server with its own
**OAuth 2.1** sign-in and **scope-separated permissions**, so a hosted agent can be given exactly
"read", "organise" or "send" for one mailbox without handing it the mailbox password.

## Roadmap

- XOAUTH2 for IMAP/SMTP (Microsoft 365, Google Workspace without app passwords)
- Optional TOTP second factor on the sign-in page
- Notification of new mail (IMAP IDLE) for agents that support it
- Optional stdio transport for purely local use

## Development

```bash
dotnet test                       # unit and host tests (no mail server needed)
```

`scripts/e2e_oauth_flow.py` runs the whole flow against a running server — client registration,
setup, sign-in, consent, PKCE token exchange, then any tool calls you pass:

```bash
java -Dgreenmail.setup.test.all -Dgreenmail.users=agent:secret@example.com -jar greenmail-standalone.jar &
Mail__Address=agent@example.com Mail__Imap__Host=127.0.0.1 Mail__Imap__Port=3143 Mail__Imap__Security=None \
Mail__Imap__Password=secret Mail__Smtp__Host=127.0.0.1 Mail__Smtp__Port=3025 Mail__Smtp__Security=None \
Account__SetupToken=dev ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/ImapSmtpMcp &
python3 scripts/e2e_oauth_flow.py --setup-token dev --password 'a-long-password' \
    --call 'mail_list_folders={}' --call 'mail_search={"limit":5}'
```

## Releases

Push a version tag to publish a versioned image:

```bash
git tag v0.1.0 && git push origin v0.1.0     # ghcr.io/marcolew/imap-smtp-mcp-server:0.1.0, :0.1, :0
```

## License

[MIT](LICENSE)
