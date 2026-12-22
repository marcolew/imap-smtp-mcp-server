using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace ImapSmtpMcp.Tests;

/// <summary>
/// The host below a path base, as a reverse proxy would serve it: what a client finds at each
/// discovery URL, how an unauthenticated call is answered, and the one-time setup. The database is
/// a SQLite file in a temporary directory; no mail server is involved.
/// </summary>
public sealed class McpHostFactory : WebApplicationFactory<Program> {
    public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "imap-smtp-mcp-tests-" + Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(IWebHostBuilder builder) {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?> {
                ["Mcp:PublicBaseUrl"] = "http://localhost/mcp",
                ["Mcp:DevAllowAnonymous"] = "false",
                ["Storage:DataDirectory"] = DataDirectory,
                ["Account:SetupToken"] = "the-setup-token",
                ["Mail:Address"] = "office@example.com",
            }));
    }

    protected override void Dispose(bool disposing) {
        base.Dispose(disposing);
        try {
            Directory.Delete(DataDirectory, recursive: true);
        }
        catch (IOException) {
        }
    }
}

public class HostTests : IClassFixture<McpHostFactory> {
    private const string Resource = "http://localhost/mcp";
    private readonly HttpClient _client;

    public HostTests(McpHostFactory factory) {
        _client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    [Fact]
    public async Task The_protected_resource_metadata_names_the_path_and_the_scopes() {
        using var json = await GetJson("/.well-known/oauth-protected-resource/mcp");
        Assert.Equal(Resource, json.RootElement.GetProperty("resource").GetString());
        var scopes = json.RootElement.GetProperty("scopes_supported").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(["mail:read", "mail:write", "mail:send"], scopes);
    }

    [Theory]
    [InlineData("/.well-known/oauth-authorization-server/mcp")]
    [InlineData("/.well-known/openid-configuration/mcp")]
    [InlineData("/mcp/.well-known/openid-configuration")]
    public async Task Every_discovery_form_finds_the_authorization_server(string path) {
        using var json = await GetJson(path);
        var root = json.RootElement;
        Assert.Equal(Resource, root.GetProperty("issuer").GetString()?.TrimEnd('/'));
        Assert.Equal($"{Resource}/connect/authorize", root.GetProperty("authorization_endpoint").GetString());
        Assert.Equal($"{Resource}/connect/token", root.GetProperty("token_endpoint").GetString());
        Assert.Equal($"{Resource}/connect/register", root.GetProperty("registration_endpoint").GetString());
        Assert.Equal(["S256"], root.GetProperty("code_challenge_methods_supported").EnumerateArray().Select(e => e.GetString()));
        Assert.Contains("none", root.GetProperty("token_endpoint_auth_methods_supported").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task An_unauthenticated_call_is_pointed_at_the_resource_metadata() {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");

        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var challenge = response.Headers.WwwAuthenticate.ToString();
        Assert.Contains("resource_metadata=\"http://localhost/.well-known/oauth-protected-resource/mcp\"", challenge);
        Assert.Contains("mail:send", challenge);
    }

    [Fact]
    public async Task A_garbage_token_is_refused() {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new("Bearer", "not-a-token");
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Registration_refuses_redirects_outside_the_allowlist() {
        using var response = await _client.PostAsync("/mcp/connect/register", JsonContent("""{"client_name":"x","redirect_uris":["https://evil.example/cb"]}"""));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("invalid_redirect_uri", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Registration_accepts_a_loopback_client_and_drops_its_port() {
        using var response = await _client.PostAsync("/mcp/connect/register", JsonContent("""{"client_name":"cli","redirect_uris":["http://127.0.0.1:49152/callback"]}"""));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("dcr-", json.RootElement.GetProperty("client_id").GetString());
        Assert.Equal("http://127.0.0.1/callback", json.RootElement.GetProperty("redirect_uris")[0].GetString());
    }

    [Fact]
    public async Task The_setup_page_refuses_a_wrong_token() {
        // Whichever test runs first, the account may exist already; then the page is gone (404).
        using var page = await _client.GetAsync("/mcp/Setup");
        if (page.StatusCode == HttpStatusCode.NotFound) {
            return;
        }
        var html = await page.Content.ReadAsStringAsync();
        var antiforgery = System.Text.RegularExpressions.Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        using var post = new HttpRequestMessage(HttpMethod.Post, "/mcp/Setup") {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> {
                ["__RequestVerificationToken"] = antiforgery,
                ["SetupToken"] = "wrong",
                ["UserName"] = "admin",
                ["Password"] = "a-very-long-password",
                ["Confirm"] = "a-very-long-password",
            }),
        };
        foreach (var cookie in page.Headers.GetValues("Set-Cookie")) {
            post.Headers.Add("Cookie", cookie.Split(';')[0]);
        }
        using var response = await _client.SendAsync(post);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("The setup token is wrong.", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_health_endpoint_answers() {
        using var response = await _client.GetAsync("/mcp/healthz");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<JsonDocument> GetJson(string path) {
        using var response = await _client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static StringContent JsonContent(string json) => new(json, System.Text.Encoding.UTF8, "application/json");
}
