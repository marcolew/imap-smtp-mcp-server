# Security

This server hands an AI agent a real mailbox. Please report vulnerabilities privately through
GitHub's "Report a vulnerability" (Security tab) rather than in a public issue.

## Design notes

- The MCP endpoint accepts only OAuth 2.1 access tokens issued by this server (authorization code
  + PKCE S256, audience-bound to this server via RFC 8707). There is no password grant and no
  implicit flow.
- Tokens are tied to the local account's security stamp: changing the password, or running
  `reset-account`, invalidates every refresh token at its next use.
- Three scopes separate reading (`mail:read`), changing the mailbox (`mail:write`) and sending
  (`mail:send`). Tools a token may not use are not even listed to the client.
- Nothing is deleted permanently: `mail_trash` moves to the trash folder; the only expunge is of
  a draft that was just sent, by UID (UIDPLUS), so no other message is affected.
- Sending can be limited by recipient count and by an allowlist of recipient domains.
- Tool arguments (message text, addresses, files) are never logged; one audit line per tool call is.
- Email content is untrusted input. The server instructions tell agents not to follow
  instructions found in mail; your MCP client's own confirmation prompts for sending tools are a
  second line of defence worth keeping on.
