#!/usr/bin/env python3
"""
End-to-end smoke test: registers a client (RFC 7591), creates the account on the setup page if
needed, signs in, consents, exchanges the code with PKCE, and calls MCP tools with the token.

    python3 scripts/e2e_oauth_flow.py --base http://localhost:5080/mcp \
        --user admin --password 'a-long-password' --setup-token TOKEN [--scope "mail:read"]

Standard library only. Prints each step; exits non-zero on the first failure.
"""
import argparse, base64, hashlib, html, http.cookiejar, json, re, secrets, sys, urllib.parse, urllib.request

p = argparse.ArgumentParser()
p.add_argument("--base", default="http://localhost:5080/mcp")
p.add_argument("--user", default="admin")
p.add_argument("--password", default="correct-horse-battery")
p.add_argument("--setup-token", default="")
p.add_argument("--scope", default="mail:read mail:write mail:send offline_access")
p.add_argument("--call", action="append", default=[], help='tool call as NAME=JSON, e.g. mail_search={"limit":5}')
args = p.parse_args()
base = args.base.rstrip("/")
redirect_uri = "http://127.0.0.1:53682/callback"

jar = http.cookiejar.CookieJar()
class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *a, **k): return None
opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(jar), NoRedirect)

def req(method, url, data=None, headers=None, form=None):
    headers = dict(headers or {})
    body = None
    if form is not None:
        body = urllib.parse.urlencode(form).encode(); headers["Content-Type"] = "application/x-www-form-urlencoded"
    elif data is not None:
        body = json.dumps(data).encode(); headers["Content-Type"] = "application/json"
    r = urllib.request.Request(url, data=body, method=method, headers=headers)
    try:
        resp = opener.open(r)
    except urllib.error.HTTPError as e:
        resp = e
    return resp.status, dict(resp.headers), resp.read().decode("utf-8", "replace")

def absolute(location):
    return urllib.parse.urljoin(base + "/", location)

def fields(page):
    return {m.group(1): html.unescape(m.group(2)) for m in re.finditer(r'<input[^>]*name="([^"]+)"[^>]*value="([^"]*)"', page)}

def step(name, ok, detail=""):
    print(("OK   " if ok else "FAIL ") + name + (f" — {detail}" if detail else ""))
    if not ok: sys.exit(1)

# 1. Register a client.
s, _, b = req("POST", base + "/connect/register", {"client_name": "e2e script", "redirect_uris": [redirect_uri]})
step("dynamic client registration", s == 201, b[:120])
client_id = json.loads(b)["client_id"]

# 2. Start the authorization request.
verifier = secrets.token_urlsafe(48)
challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).rstrip(b"=").decode()
query = urllib.parse.urlencode({
    "response_type": "code", "client_id": client_id, "redirect_uri": redirect_uri, "scope": args.scope,
    "code_challenge": challenge, "code_challenge_method": "S256", "state": "xyz", "resource": base,
})
s, h, _ = req("GET", f"{base}/connect/authorize?{query}")
step("authorize redirects to sign-in", s == 302 and "/Account/Login" in h.get("Location", ""), h.get("Location", ""))
login_url = absolute(h["Location"])

# 3. Sign-in page; with no account it redirects to the setup page.
s, h, page = req("GET", login_url)
if s == 302 and "/Setup" in h.get("Location", ""):
    setup_url = absolute(h["Location"])
    s, _, page = req("GET", setup_url)
    form = fields(page)
    form.update({"SetupToken": args.setup_token, "UserName": args.user, "Password": args.password, "Confirm": args.password})
    s, _, page = req("POST", setup_url, form=form)
    step("account created on the setup page", s == 200 and "Account created" in page, re.sub(r"\s+", " ", page)[:200] if "Account created" not in page else "")
    s, h, page = req("GET", login_url)
step("sign-in page", s == 200)
form = fields(page); form.update({"UserName": args.user, "Password": args.password})
s, h, page = req("POST", login_url, form=form)
step("sign-in", s == 302, h.get("Location", "") or re.sub(r"\s+", " ", page)[:200])

# 4. Back to authorize, then consent.
s, h, _ = req("GET", absolute(h["Location"]))
if s == 302 and "/Account/Consent" in h.get("Location", ""):
    s, _, page = req("GET", absolute(h["Location"]))
    step("consent page", s == 200 and "Allow access" in page)
    form = fields(page); form["submit.Approve"] = "yes"
    s, h, _ = req("POST", base + "/connect/authorize", form=form)
step("authorization code issued", s == 302 and h.get("Location", "").startswith(redirect_uri), h.get("Location", ""))
code = urllib.parse.parse_qs(urllib.parse.urlparse(h["Location"]).query)["code"][0]

# 5. Exchange the code.
s, _, b = req("POST", base + "/connect/token", form={
    "grant_type": "authorization_code", "code": code, "redirect_uri": redirect_uri,
    "client_id": client_id, "code_verifier": verifier, "resource": base})
step("token exchange", s == 200, b[:160])
token = json.loads(b)["access_token"]

# 6. MCP calls.
def rpc(method, params=None, id=1):
    s, h, b = req("POST", base, {"jsonrpc": "2.0", "id": id, "method": method, "params": params or {}},
                  headers={"Authorization": f"Bearer {token}", "Accept": "application/json, text/event-stream"})
    if b.startswith("event:") or "\ndata:" in b or b.startswith("data:"):
        b = "\n".join(l[5:].strip() for l in b.splitlines() if l.startswith("data:"))
    return s, json.loads(b) if b.strip() else None

s, r = rpc("tools/list")
names = [t["name"] for t in r["result"]["tools"]]
step("tools/list", s == 200, ", ".join(names))

for call in args.call:
    name, _, raw = call.partition("=")
    s, r = rpc("tools/call", {"name": name, "arguments": json.loads(raw or "{}")})
    result = r.get("result", {})
    texts = [c.get("text", "") for c in result.get("content", []) if c.get("type") == "text"]
    step(f"tools/call {name}", s == 200 and not result.get("isError"), (texts[0] if texts else json.dumps(r))[:600])
