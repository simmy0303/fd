using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Bank.Api;

/// <summary>Writes the audit trail. A failure to audit is logged, never allowed to break the request it describes.</summary>
public sealed class AuditLog(BankService bank, ILogger<AuditLog> log)
{
    public void Record(HttpContext http, string action, string? target, bool success, string? detail = null, string? actor = null)
    {
        try
        {
            using var db = bank.NewDb();
            db.AuditEvents.Add(new AuditEventRow
            {
                Utc = DateTime.UtcNow, Actor = Trim(actor ?? http.User.Identity?.Name ?? "anonymous", 64)!, Ip = http.Connection.RemoteIpAddress?.ToString(),
                Action = Trim(action, 80)!, Target = Trim(target, 80), Success = success, Detail = Trim(detail, 500),
            });
            db.SaveChanges();
        }
        catch (Exception e) { log.LogError(e, "Audit write failed for {Action}", action); }
    }

    public List<AuditEventRow> Recent(string? actor, int take) => bank.ReadAudit(db =>
        db.AuditEvents.Where(a => actor == null || a.Actor == actor).OrderByDescending(a => a.Id).Take(Math.Clamp(take, 1, 500)).ToList());

    /// <summary>True when the user signed in successfully (or opened the account) from this address within the window.</summary>
    public bool SeenFrom(string actor, string? ip, TimeSpan window)
    {
        var since = DateTime.UtcNow - window;
        return bank.ReadAudit(db => db.AuditEvents.Any(a => a.Actor == actor && a.Ip == ip && a.Success && a.Utc >= since
            && (a.Action == "sign-in" || a.Action == "sign-in with authenticator" || a.Action == "sign-in with recovery code" || a.Action == "account opened")));
    }

    private static string? Trim(string? s, int n) => s == null ? null : s.Length <= n ? s : s[..n];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Endpoint filter for customer and admin groups: every non-GET request is recorded with its route, the customer id,
    /// its outcome and its (password-free) request body.
    /// </summary>
    public static async ValueTask<object?> Filter(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var http = ctx.HttpContext;
        // Reads and the advisory planner change nothing, so they are not audited.
        if (HttpMethods.IsGet(http.Request.Method) || http.Request.Path.Value?.EndsWith("/plan", StringComparison.Ordinal) == true) return await next(ctx);
        var audit = http.RequestServices.GetRequiredService<AuditLog>();
        var action = $"{http.Request.Method} {(http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? http.Request.Path}";
        var target = http.GetRouteValue("fdId") as string ?? http.GetRouteValue("id") as string;
        string? body = null;
        // Only the request DTOs (records named *Request), never injected services. No audited route takes a password.
        var dtos = ctx.Arguments.Where(a => a != null && a.GetType().Name.EndsWith("Request", StringComparison.Ordinal)).ToList();
        if (dtos.Count > 0) try { body = JsonSerializer.Serialize(dtos.Count == 1 ? dtos[0] : dtos, Json); } catch (NotSupportedException) { }
        try
        {
            var result = await next(ctx);
            var status = (result as IStatusCodeHttpResult)?.StatusCode ?? 200;
            audit.Record(http, action, target, status < 400, body);
            return result;
        }
        catch (BankException e) { audit.Record(http, action, target, false, $"{e.Status}: {e.Message} {body}"); throw; }
    }
}
