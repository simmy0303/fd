using Microsoft.EntityFrameworkCore;
using System.Net.Mail;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;

namespace Bank.Api;

/// <summary>
/// Self-service accounts on ASP.NET Core Identity: opening an account (registration), forgotten-password reset by
/// e-mailed link, and password change. Every reply to a reset request is the same, so it never reveals which e-mail
/// addresses have accounts.
/// </summary>
public static class Accounts
{
    private static readonly Regex UserName = new("^[a-z0-9._-]{3,32}$");

    /// <summary>Creates an Identity user in a role, with the display-name (and customer) claims the API authorises on.</summary>
    public static async Task<IdentityResult> CreateUserAsync(UserManager<AppUser> users, string userName, string? email, string displayName, string role, string? customerId, string password)
    {
        var u = new AppUser { UserName = userName, Email = email, DisplayName = displayName, CustomerId = customerId, LockoutEnabled = true };
        var r = await users.CreateAsync(u, password);
        if (!r.Succeeded) return r;
        await users.AddToRoleAsync(u, role);
        var claims = new List<Claim> { new("display_name", displayName) };
        if (customerId != null) claims.Add(new Claim(BankApp.CustomerClaim, customerId));
        await users.AddClaimsAsync(u, claims);
        return r;
    }

    /// <summary>Live mode: the first admin comes from configuration (Bank:AdminPassword, e.g. env Bank__AdminPassword), never from a published default.</summary>
    public static async Task EnsureAdminAsync(UserManager<AppUser> users, RoleManager<IdentityRole> roles, IConfiguration cfg, ILogger log)
    {
        foreach (var role in new[] { DemoAccounts.CustomerRole, DemoAccounts.AdminRole })
            if (!await roles.RoleExistsAsync(role)) await roles.CreateAsync(new IdentityRole(role));
        if ((await users.GetUsersInRoleAsync(DemoAccounts.AdminRole)).Count > 0) return;
        var name = cfg["Bank:AdminUser"] ?? "admin";
        var pw = cfg["Bank:AdminPassword"];
        if (string.IsNullOrEmpty(pw))
            throw new InvalidOperationException("No admin account exists yet. Set Bank:AdminPassword (env Bank__AdminPassword, or .env) to create the first admin, then restart.");
        var r = await CreateUserAsync(users, name, cfg["Bank:AdminEmail"] ?? $"{name}@bank.localhost", "Bank operations", DemoAccounts.AdminRole, null, pw);
        if (!r.Succeeded) throw new InvalidOperationException("Creating the admin failed: " + Errors(r));
        var admin = (await users.FindByNameAsync(name))!;
        admin.EmailConfirmed = true;
        await users.UpdateAsync(admin);
        log.LogInformation("Created admin account '{Admin}' from configuration.", name);
    }

    public static string Errors(IdentityResult r) => string.Join(" ", r.Errors.Select(e => e.Description));

    public const string Issuer = "FD Planner Bank";

    public static async Task<object> MeAsync(UserManager<AppUser> users, AppUser u) => new
    {
        username = u.UserName, displayName = u.DisplayName, role = (await users.GetRolesAsync(u)).FirstOrDefault() ?? "", customerId = u.CustomerId,
        email = u.Email, emailConfirmed = u.EmailConfirmed, twoFactorEnabled = u.TwoFactorEnabled,
    };

    private static string Origin(HttpContext http, IConfiguration cfg) => (cfg["Email:PublicBaseUrl"] is { Length: > 0 } u ? u : $"{http.Request.Scheme}://{http.Request.Host}").TrimEnd('/');
    private static string Encode(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
    private static string Decode(string? token)
    {
        try { return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(token ?? "")); } catch (FormatException) { return ""; }
    }

    private static async Task SendConfirmation(UserManager<AppUser> users, IEmailSender<AppUser> mail, HttpContext http, IConfiguration cfg, AppUser u)
    {
        if (u.Email == null) return;
        var token = Encode(await users.GenerateEmailConfirmationTokenAsync(u));
        await mail.SendConfirmationLinkAsync(u, u.Email, $"{Origin(http, cfg)}/confirm-email?userId={Uri.EscapeDataString(u.Id)}&token={token}");
    }

    /// <summary>A bank block (an admin lock, LockoutEnd far in the future) reads differently from the 5-minute lockout.</summary>
    private static IResult LockedOut(AppUser? u, BankService bank) => Results.Json(new
    {
        error = u?.CustomerId is { } cid && bank.IsClosed(cid) ? "This account is closed. Contact the bank for statements or to reopen."
            : u?.LockoutEnd > DateTimeOffset.UtcNow.AddDays(1) ? "Sign-in to this account is blocked by the bank. Contact the bank to restore access."
            : "Too many failed attempts. This account is locked for 5 minutes.",
    }, statusCode: 423);

    /// <summary>Alerts a customer when they sign in from an address not used for a successful sign-in in the last 180 days.</summary>
    private static void AlertIfNewAddress(BankService bank, AuditLog audit, HttpContext http, AppUser u)
    {
        if (u.CustomerId == null) return;
        var ip = http.Connection.RemoteIpAddress?.ToString();
        if (audit.SeenFrom(u.UserName!, ip, TimeSpan.FromDays(180))) return;
        var at = BankService.IndiaTime(DateTimeOffset.UtcNow);
        bank.QueueAlert(u.CustomerId, "new_sign_in", "New sign-in to your account",
            $"Your account was signed in to on {at:dd MMM yyyy} at {at:HH:mm} IST from address {ip ?? "unknown"}, which we have not seen before.\n\n"
            + "If this was you, no action is needed. If not, reset your password now, turn on two-step sign-in and use 'Sign out everywhere' on the Security page.");
    }

    /// <summary>Admin: block or restore a customer's sign-in. Blocking also ends their open sessions (security stamp).</summary>
    public static void MapAdmin(RouteGroupBuilder admin, BankService bank)
    {
        admin.MapGet("/customers/{id}/account", async (string id, UserManager<AppUser> users) =>
        {
            var profile = bank.Profile(id);
            var u = await users.Users.SingleOrDefaultAsync(x => x.CustomerId == id);
            return Results.Ok(new
            {
                profile,
                user = u == null ? null : new
                {
                    username = u.UserName, email = u.Email, emailConfirmed = u.EmailConfirmed, twoFactorEnabled = u.TwoFactorEnabled,
                    blocked = u.LockoutEnd > DateTimeOffset.UtcNow.AddDays(1), lockedUntil = u.LockoutEnd > DateTimeOffset.UtcNow ? u.LockoutEnd : null,
                },
            });
        });
        admin.MapPost("/customers/{id}/block", async (string id, BlockRequest r, UserManager<AppUser> users) =>
        {
            var u = await users.Users.SingleOrDefaultAsync(x => x.CustomerId == id);
            if (u == null) return Results.Json(new { error = $"Customer '{id}' has no sign-in." }, statusCode: 404);
            if (r.Blocked)
            {
                if (string.IsNullOrWhiteSpace(r.Reason) || r.Reason.Trim().Length < 5) return Bad("Give a reason for blocking (at least 5 characters); it is kept in the audit log.");
                await users.SetLockoutEnabledAsync(u, true);
                await users.SetLockoutEndDateAsync(u, DateTimeOffset.MaxValue);
                await users.UpdateSecurityStampAsync(u); // ends open sessions within a minute
            }
            else
            {
                if (bank.IsClosed(id)) return Results.Json(new { error = "This account is closed; sign-in cannot be restored." }, statusCode: 409);
                await users.SetLockoutEndDateAsync(u, null);
                await users.ResetAccessFailedCountAsync(u);
            }
            return Results.Ok(new { blocked = r.Blocked });
        });
    }

    public static void Map(RouteGroupBuilder api, BankService bank, bool registrationOpen)
    {
        // ---------------------------------------------------------------- sign-in, with an authenticator code when 2FA is on
        api.MapPost("/auth/login", async (LoginRequest r, HttpContext http, SignInManager<AppUser> signIn, AuditLog audit) =>
        {
            var name = (r.Username ?? "").Trim();
            var result = await signIn.PasswordSignInAsync(name, r.Password ?? "", isPersistent: false, lockoutOnFailure: true);
            if (result.IsLockedOut) { audit.Record(http, "sign-in", name, false, "locked out", name); return LockedOut(await signIn.UserManager.FindByNameAsync(name), bank); }
            if (result.RequiresTwoFactor) { audit.Record(http, "sign-in password ok, code required", name, true, null, name); return Results.Ok(new { twoFactorRequired = true }); }
            if (!result.Succeeded) { audit.Record(http, "sign-in", name, false, "wrong username or password", name); return Results.Json(new { error = "Unknown username or wrong password." }, statusCode: 401); }
            var u = (await signIn.UserManager.FindByNameAsync(name))!;
            AlertIfNewAddress(bank, audit, http, u);
            audit.Record(http, "sign-in", name, true, null, u.UserName);
            return Results.Ok(await MeAsync(signIn.UserManager, u));
        }).RequireRateLimiting("login");

        api.MapPost("/auth/login/2fa", async (TwoFactorLoginRequest r, HttpContext http, SignInManager<AppUser> signIn, AuditLog audit) =>
        {
            var u = await signIn.GetTwoFactorAuthenticationUserAsync();
            if (u == null) return Results.Json(new { error = "Sign in with your password first." }, statusCode: 401);
            var recovery = !string.IsNullOrWhiteSpace(r.RecoveryCode);
            var result = recovery
                ? await signIn.TwoFactorRecoveryCodeSignInAsync(r.RecoveryCode!.Replace(" ", ""))
                : await signIn.TwoFactorAuthenticatorSignInAsync((r.Code ?? "").Replace(" ", "").Replace("-", ""), isPersistent: false, rememberClient: false);
            if (result.IsLockedOut) { audit.Record(http, "sign-in code", u.UserName, false, "locked out", u.UserName); return LockedOut(u, bank); }
            if (!result.Succeeded) { audit.Record(http, "sign-in code", u.UserName, false, recovery ? "bad recovery code" : "bad authenticator code", u.UserName); return Results.Json(new { error = recovery ? "That recovery code is not valid." : "That code is not valid. Check the time on your phone and try the next code." }, statusCode: 401); }
            AlertIfNewAddress(bank, audit, http, u);
            audit.Record(http, recovery ? "sign-in with recovery code" : "sign-in with authenticator", u.UserName, true, null, u.UserName);
            return Results.Ok(await MeAsync(signIn.UserManager, u));
        }).RequireRateLimiting("login");

        api.MapPost("/auth/logout", async (HttpContext http, SignInManager<AppUser> signIn, AuditLog audit) =>
        {
            if (http.User.Identity?.IsAuthenticated == true) audit.Record(http, "sign-out", http.User.Identity.Name, true);
            await signIn.SignOutAsync();
            return Results.Ok(new { ok = true });
        });
        api.MapGet("/auth/me", async (ClaimsPrincipal p, UserManager<AppUser> users) =>
            await users.GetUserAsync(p) is { } u ? Results.Ok(await MeAsync(users, u)) : Results.Unauthorized()).RequireAuthorization();
        // The signed-in user's own recent security activity (sign-ins, password and 2FA changes).
        api.MapGet("/auth/activity", (ClaimsPrincipal p, AuditLog audit) => audit.Recent(p.Identity!.Name, 20)).RequireAuthorization();

        // Ends every session of this user, including other devices (within a minute), and keeps this one.
        api.MapPost("/auth/sign-out-everywhere", async (HttpContext http, ClaimsPrincipal p, UserManager<AppUser> users, SignInManager<AppUser> signIn, AuditLog audit) =>
        {
            var u = await users.GetUserAsync(p);
            if (u == null) return Results.Unauthorized();
            await users.UpdateSecurityStampAsync(u);
            await signIn.RefreshSignInAsync(u);
            audit.Record(http, "signed out everywhere", u.UserName, true);
            return Results.Ok(new { ok = true });
        }).RequireAuthorization();

        // Customer closes their own account: password re-check, zero balance and no active FD (BankService.CloseAccount), then sign-in blocked.
        api.MapPost("/customers/{id}/close", async (string id, CloseAccountRequest r, HttpContext http, ClaimsPrincipal p, UserManager<AppUser> users, SignInManager<AppUser> signIn, AuditLog audit) =>
        {
            var u = await users.GetUserAsync(p);
            if (u == null || u.CustomerId != id) return Results.Json(new { error = "You can only close your own account." }, statusCode: 403);
            if (!r.Confirm) return Bad("Closing the account needs explicit confirmation (confirm = true).");
            if (!await users.CheckPasswordAsync(u, r.Password ?? "")) { audit.Record(http, "account close", id, false, "wrong password"); return Bad("The password is wrong."); }
            var profile = bank.CloseAccount(id);
            await users.SetLockoutEnabledAsync(u, true);
            await users.SetLockoutEndDateAsync(u, DateTimeOffset.MaxValue);
            await users.UpdateSecurityStampAsync(u);
            await signIn.SignOutAsync();
            audit.Record(http, "account closed", id, true, null, u.UserName);
            return Results.Ok(profile);
        }).RequireAuthorization("customer").RequireRateLimiting("login");

        // ---------------------------------------------------------------- two-factor authentication (TOTP authenticator app)
        api.MapPost("/auth/2fa/setup", async (ClaimsPrincipal p, UserManager<AppUser> users) =>
        {
            var u = await users.GetUserAsync(p);
            if (u == null) return Results.Unauthorized();
            if (u.TwoFactorEnabled) return Results.Json(new { error = "Two-factor sign-in is already on." }, statusCode: 409);
            await users.ResetAuthenticatorKeyAsync(u); // a fresh key every time setup starts
            var key = (await users.GetAuthenticatorKeyAsync(u))!;
            var uri = $"otpauth://totp/{Uri.EscapeDataString(Issuer)}:{Uri.EscapeDataString(u.UserName!)}?secret={key}&issuer={Uri.EscapeDataString(Issuer)}&digits=6&period=30";
            return Results.Ok(new { sharedKey = string.Join(' ', key.Chunk(4).Select(c => new string(c))).ToLowerInvariant(), authenticatorUri = uri });
        }).RequireAuthorization();

        api.MapPost("/auth/2fa/enable", async (TwoFactorCodeRequest r, HttpContext http, ClaimsPrincipal p, UserManager<AppUser> users, SignInManager<AppUser> signIn, AuditLog audit) =>
        {
            var u = await users.GetUserAsync(p);
            if (u == null) return Results.Unauthorized();
            var code = (r.Code ?? "").Replace(" ", "").Replace("-", "");
            if (!await users.VerifyTwoFactorTokenAsync(u, users.Options.Tokens.AuthenticatorTokenProvider, code))
                return Results.Json(new { error = "That code is not valid. Scan the key again and enter the current 6-digit code." }, statusCode: 400);
            await users.SetTwoFactorEnabledAsync(u, true);
            var codes = await users.GenerateNewTwoFactorRecoveryCodesAsync(u, 10);
            await signIn.RefreshSignInAsync(u);
            audit.Record(http, "two-factor on", u.UserName, true);
            return Results.Ok(new { enabled = true, recoveryCodes = codes });
        }).RequireAuthorization().RequireRateLimiting("login");

        api.MapPost("/auth/2fa/disable", async (PasswordConfirmRequest r, HttpContext http, ClaimsPrincipal p, UserManager<AppUser> users, SignInManager<AppUser> signIn, AuditLog audit) =>
        {
            var u = await users.GetUserAsync(p);
            if (u == null) return Results.Unauthorized();
            if (!await users.CheckPasswordAsync(u, r.Password ?? "")) { audit.Record(http, "two-factor off", u.UserName, false, "wrong password"); return Bad("The password is wrong."); }
            await users.SetTwoFactorEnabledAsync(u, false);
            await users.ResetAuthenticatorKeyAsync(u);
            await signIn.RefreshSignInAsync(u);
            audit.Record(http, "two-factor off", u.UserName, true);
            return Results.Ok(new { enabled = false });
        }).RequireAuthorization().RequireRateLimiting("login");

        api.MapPost("/auth/2fa/recovery-codes", async (PasswordConfirmRequest r, HttpContext http, ClaimsPrincipal p, UserManager<AppUser> users, AuditLog audit) =>
        {
            var u = await users.GetUserAsync(p);
            if (u == null) return Results.Unauthorized();
            if (!u.TwoFactorEnabled) return Bad("Turn on two-factor sign-in first.");
            if (!await users.CheckPasswordAsync(u, r.Password ?? "")) return Bad("The password is wrong.");
            audit.Record(http, "new recovery codes", u.UserName, true);
            return Results.Ok(new { recoveryCodes = await users.GenerateNewTwoFactorRecoveryCodesAsync(u, 10) });
        }).RequireAuthorization().RequireRateLimiting("login");

        // ---------------------------------------------------------------- e-mail confirmation
        api.MapPost("/auth/confirm-email", async (ConfirmEmailRequest r, HttpContext http, UserManager<AppUser> users, AuditLog audit) =>
        {
            var u = string.IsNullOrEmpty(r.UserId) ? null : await users.FindByIdAsync(r.UserId);
            var token = Decode(r.Token);
            if (u == null || token == "" || !(await users.ConfirmEmailAsync(u, token)).Succeeded)
                return Bad("This confirmation link is invalid or has expired (a password or two-step sign-in change also cancels earlier links). Sign in and send a new one.");
            audit.Record(http, "e-mail confirmed", u.UserName, true, u.Email, u.UserName);
            return Results.Ok(new { ok = true });
        }).RequireRateLimiting("login");

        api.MapPost("/auth/resend-confirmation", async (HttpContext http, ClaimsPrincipal p, UserManager<AppUser> users, IEmailSender<AppUser> mail, IConfiguration cfg) =>
        {
            var u = await users.GetUserAsync(p);
            if (u == null) return Results.Unauthorized();
            if (u.EmailConfirmed) return Results.Ok(new { ok = true, message = "Your e-mail address is already confirmed." });
            await SendConfirmation(users, mail, http, cfg, u);
            return Results.Ok(new { ok = true, message = $"A confirmation link is on its way to {u.Email}." });
        }).RequireAuthorization().RequireRateLimiting("login");

        api.MapPost("/auth/register", async (RegisterRequest r, HttpContext http, UserManager<AppUser> users, SignInManager<AppUser> signIn, IEmailSender<AppUser> mail, IConfiguration cfg, AuditLog audit) =>
        {
            if (!registrationOpen) return Results.Json(new { error = "Registration is closed." }, statusCode: 403);
            var userName = (r.Username ?? "").Trim().ToLowerInvariant();
            var email = (r.Email ?? "").Trim();
            if (!UserName.IsMatch(userName)) return Bad("Username: 3 to 32 characters, lower-case letters, digits, '.', '_' or '-'.");
            if (!MailAddress.TryCreate(email, out _) || email.Length > 200) return Bad("Enter a valid e-mail address.");
            if (r.DateOfBirth is null) return Bad("Date of birth is required.");
            if (await users.FindByNameAsync(userName) != null) return Results.Json(new { error = "That username is taken." }, statusCode: 409);
            if (await users.FindByEmailAsync(email) != null) return Results.Json(new { error = "An account with this e-mail already exists. Use 'Forgot password' to sign in." }, statusCode: 409);
            foreach (var v in users.PasswordValidators)
            {
                var check = await v.ValidateAsync(users, new AppUser { UserName = userName }, r.Password ?? "");
                if (!check.Succeeded) return Bad(Errors(check));
            }
            var customerId = bank.OpenCustomer(r.DisplayName ?? "", r.DateOfBirth.Value, r.Pan);
            var created = await CreateUserAsync(users, userName, email, (r.DisplayName ?? "").Trim(), DemoAccounts.CustomerRole, customerId, r.Password!);
            if (!created.Succeeded) { bank.DeleteEmptyCustomer(customerId); return Bad(Errors(created)); }
            var user = (await users.FindByNameAsync(userName))!;
            await SendConfirmation(users, mail, http, cfg, user);
            await signIn.SignInAsync(user, isPersistent: false);
            audit.Record(http, "account opened", customerId, true, email, userName);
            return Results.Json(await MeAsync(users, user), statusCode: 201);
        }).RequireRateLimiting("login");

        api.MapPost("/auth/forgot-password", async (ForgotRequest r, HttpContext http, UserManager<AppUser> users, IEmailSender<AppUser> mail, IConfiguration cfg, AuditLog audit) =>
        {
            var u = string.IsNullOrWhiteSpace(r.Email) ? null : await users.FindByEmailAsync(r.Email.Trim());
            if (u?.Email != null)
            {
                var token = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(await users.GeneratePasswordResetTokenAsync(u)));
                var origin = cfg["Email:PublicBaseUrl"] is { Length: > 0 } baseUrl ? baseUrl : $"{http.Request.Scheme}://{http.Request.Host}";
                var link = $"{origin.TrimEnd('/')}/reset-password?email={Uri.EscapeDataString(u.Email)}&token={token}";
                await mail.SendPasswordResetLinkAsync(u, u.Email, link);
                audit.Record(http, "password reset requested", u.UserName, true, null, u.UserName);
            }
            return Results.Accepted(value: new { ok = true, message = "If an account uses that e-mail address, a reset link is on its way. It is valid for one day." });
        }).RequireRateLimiting("login");

        api.MapPost("/auth/reset-password", async (ResetRequest r, HttpContext http, UserManager<AppUser> users, AuditLog audit) =>
        {
            var u = string.IsNullOrWhiteSpace(r.Email) ? null : await users.FindByEmailAsync(r.Email.Trim());
            string token;
            try { token = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(r.Token ?? "")); } catch (FormatException) { token = ""; }
            if (u == null || token == "") return Bad("This reset link is invalid or has expired. Request a new one.");
            var res = await users.ResetPasswordAsync(u, token, r.NewPassword ?? "");
            if (!res.Succeeded)
                return Bad(res.Errors.Any(e => e.Code == "InvalidToken") ? "This reset link is invalid or has expired. Request a new one." : Errors(res));
            await users.ResetAccessFailedCountAsync(u);
            await users.SetLockoutEndDateAsync(u, null);
            if (!u.EmailConfirmed) { u.EmailConfirmed = true; await users.UpdateAsync(u); } // the link proved the address
            audit.Record(http, "password reset", u.UserName, true, null, u.UserName);
            return Results.Ok(new { ok = true });
        }).RequireRateLimiting("login");

        api.MapPost("/auth/change-password", async (ChangePasswordRequest r, HttpContext http, ClaimsPrincipal p, UserManager<AppUser> users, SignInManager<AppUser> signIn, AuditLog audit) =>
        {
            var u = await users.GetUserAsync(p);
            if (u == null) return Results.Unauthorized();
            var res = await users.ChangePasswordAsync(u, r.CurrentPassword ?? "", r.NewPassword ?? "");
            if (!res.Succeeded) { audit.Record(http, "password change", u.UserName, false); return Bad(res.Errors.Any(e => e.Code == "PasswordMismatch") ? "The current password is wrong." : Errors(res)); }
            await signIn.RefreshSignInAsync(u);
            audit.Record(http, "password change", u.UserName, true);
            return Results.Ok(new { ok = true });
        }).RequireAuthorization().RequireRateLimiting("login");
    }

    private static IResult Bad(string message) => Results.Json(new { error = message }, statusCode: 400);
}

public sealed record RegisterRequest(string? Username, string? Email, string? DisplayName, string? Password, DateOnly? DateOfBirth, string? Pan);
public sealed record ForgotRequest(string? Email);
public sealed record BlockRequest(bool Blocked, string? Reason);
public sealed record CloseAccountRequest(bool Confirm, string? Password);
public sealed record NomineeRequest(string? Name, string? Relation, DateOnly? DateOfBirth, string? Guardian);
public sealed record InstructionRequest(string? Instruction);
public sealed record LoginRequest(string? Username, string? Password);
public sealed record TwoFactorLoginRequest(string? Code, string? RecoveryCode);
public sealed record TwoFactorCodeRequest(string? Code);
public sealed record PasswordConfirmRequest(string? Password);
public sealed record ConfirmEmailRequest(string? UserId, string? Token);
public sealed record ResetRequest(string? Email, string? Token, string? NewPassword);
public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);
public sealed record ProfileRequest(string? Pan, DateOnly? DateOfBirth, bool? Declaration15GH);

/// <summary>
/// Sends Identity e-mails over SMTP (System.Net.Mail). Configure Email:Smtp:Host/Port/User/Password/EnableSsl and
/// Email:From for a real mail server. Without a host, messages are written as .eml files to Email:PickupDirectory
/// (default data/mail) so a local install works without one.
/// </summary>
public sealed class SmtpEmailSender(IConfiguration cfg, string defaultPickup, ILogger<SmtpEmailSender> log) : IEmailSender<AppUser>
{
    public Task SendConfirmationLinkAsync(AppUser user, string email, string confirmationLink) =>
        Send(email, "Confirm your e-mail address", $"Hello {user.DisplayName},\n\nWelcome to {Accounts.Issuer}. Confirm this e-mail address for '{user.UserName}' by opening:\n\n{confirmationLink}\n\nIf you did not open an account, ignore this message.\n");

    public Task SendPasswordResetLinkAsync(AppUser user, string email, string resetLink) =>
        Send(email, "Reset your password",
             $"Hello {user.DisplayName},\n\nSomeone asked to reset the password for '{user.UserName}'. If it was you, open this link within one day:\n\n{resetLink}\n\nIf it was not you, ignore this message; your password is unchanged.\n");

    public Task SendPasswordResetCodeAsync(AppUser user, string email, string resetCode) =>
        Send(email, "Your password reset code", $"Hello {user.DisplayName},\n\nYour reset code: {resetCode}\n");

    private Task Send(string to, string subject, string body) => SendAsync(to, subject, body);

    public async Task SendAsync(string to, string subject, string body)
    {
        // Blank values (e.g. unset variables passed through docker compose) count as not set.
        using var msg = new MailMessage(cfg["Email:From"] is { Length: > 0 } from ? from : "no-reply@bank.localhost", to, subject, body);
        using var smtp = new SmtpClient();
        var host = cfg["Email:Smtp:Host"];
        if (string.IsNullOrEmpty(host))
        {
            var dir = cfg["Email:PickupDirectory"] is { Length: > 0 } pickup ? pickup : defaultPickup;
            Directory.CreateDirectory(dir);
            smtp.DeliveryMethod = SmtpDeliveryMethod.SpecifiedPickupDirectory;
            smtp.PickupDirectoryLocation = Path.GetFullPath(dir);
            log.LogInformation("No SMTP host configured: wrote '{Subject}' for {To} to {Dir}", subject, to, smtp.PickupDirectoryLocation);
        }
        else
        {
            smtp.Host = host;
            smtp.Port = cfg.GetValue("Email:Smtp:Port", 587);
            smtp.EnableSsl = cfg.GetValue("Email:Smtp:EnableSsl", true);
            if (cfg["Email:Smtp:User"] is { Length: > 0 } user) smtp.Credentials = new System.Net.NetworkCredential(user, cfg["Email:Smtp:Password"]);
        }
        await smtp.SendMailAsync(msg);
    }
}

/// <summary>Loads KEY=VALUE lines from a .env file into environment variables that are not already set (12-factor style local secrets).</summary>
public static class DotEnv
{
    public static void Load(string path)
    {
        if (!File.Exists(path)) return;
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || !line.Contains('=')) continue;
            var key = line[..line.IndexOf('=')].Trim();
            var value = line[(line.IndexOf('=') + 1)..].Trim().Trim('"');
            if (Environment.GetEnvironmentVariable(key) == null) Environment.SetEnvironmentVariable(key, value);
        }
    }
}
