using ImapSmtpMcp.Accounts;
using ImapSmtpMcp.Storage;

namespace ImapSmtpMcp;

public class Program {
    public static async Task<int> Main(string[] args) {
        if (args.Any(a => a is "--help" or "-h" or "help")) {
            Console.WriteLine("""
                imap-smtp-mcp: an MCP server that gives AI agents access to one IMAP/SMTP mailbox,
                protected by OAuth 2.1.

                Usage:
                    ImapSmtpMcp                  run the server
                    ImapSmtpMcp reset-account    delete the local account and every issued token,
                                                 so it can be created again on the setup page

                Configuration: appsettings.json or environment variables, e.g. Mail__Imap__Host.
                See README.md.
                """);
            return 0;
        }

        if (args.Contains("--healthcheck")) {
            return await HealthCheckAsync();
        }

        var host = CreateHostBuilder(args.Where(a => a != "reset-account").ToArray()).Build();

        // Before anything else touches the database: DataProtection reads its key ring from it as
        // soon as the first component asks, which can be before any hosted service has started.
        await host.Services.GetRequiredService<AppDbInitializer>().InitializeAsync();

        if (args.Contains("reset-account")) {
            await host.Services.GetRequiredService<LocalAccountService>().ResetAsync();
            Console.WriteLine("The local account and all tokens were deleted. Start the server and open the setup page.");
            return 0;
        }

        await host.RunAsync();
        return 0;
    }

    /// <summary>
    /// For the container HEALTHCHECK, which has no curl: asks the running server's /healthz
    /// (served outside the path base as well) and exits 0 when it answers.
    /// </summary>
    private static async Task<int> HealthCheckAsync() {
        var urls = Environment.GetEnvironmentVariable("ASPNETCORE_URLS") ?? "http://+:8080";
        var match = System.Text.RegularExpressions.Regex.Match(urls.Split(';')[0], @":(\d+)/?$");
        var port = match.Success ? match.Groups[1].Value : "8080";
        try {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
            using var response = await client.GetAsync($"http://127.0.0.1:{port}/healthz");
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception) {
            return 1;
        }
    }

    public static IHostBuilder CreateHostBuilder(string[] args) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureWebHostDefaults(webBuilder => webBuilder.UseStartup<Startup>());
}
