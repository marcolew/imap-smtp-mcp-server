using System.Diagnostics;
using ModelContextProtocol.Server;

namespace ImapSmtpMcp.Tools;

/// <summary>Logs one line per tool call: which tool, for whom, how long, and how it ended.</summary>
/// <remarks>
/// An agent acts on the mailbox without anyone watching, so the log is the only record of what it
/// did. Arguments are deliberately not logged: they hold message text, addresses and whole files.
/// </remarks>
internal static class ToolAuditFilter {
    public static IMcpServerBuilder WithToolAuditLog(this IMcpServerBuilder builder) =>
        builder.WithRequestFilters(filters => filters.AddCallToolFilter(next => async (context, cancellationToken) => {
            var services = context.Services;
            var logger = services?.GetService<ILoggerFactory>()?.CreateLogger("ImapSmtpMcp.ToolCalls");
            if (logger is null) {
                return await next(context, cancellationToken);
            }

            var tool = context.Params?.Name ?? "(unknown)";
            var user = services?.GetService<IHttpContextAccessor>()?.HttpContext?.User.Identity?.Name ?? "(anonymous)";
            var started = Stopwatch.GetTimestamp();
            try {
                var result = await next(context, cancellationToken);
                logger.LogInformation("MCP tool {Tool} by {User} {Outcome} in {ElapsedMs:0} ms.",
                    tool, user, result.IsError is true ? "returned an error" : "succeeded",
                    Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                return result;
            }
            catch (Exception ex) {
                logger.LogWarning(ex, "MCP tool {Tool} by {User} threw after {ElapsedMs:0} ms.",
                    tool, user, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                throw;
            }
        }));
}
