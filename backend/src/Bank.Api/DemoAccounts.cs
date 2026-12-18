using System.Security.Claims;
using Microsoft.AspNetCore.Identity;

namespace Bank.Api;

/// <summary>
/// Fictional demo sign-ins (documented in the README; not secrets). They are created once as ASP.NET Core Identity
/// users in SQL Server (AspNetUsers, AspNetRoles, AspNetUserClaims); passwords are stored only as Identity hashes.
/// </summary>
public static class DemoAccounts
{
    public const string CustomerRole = "customer";
    public const string AdminRole = "admin";

    private static readonly (string User, string Name, string Role, string? Customer, string Password)[] Seed =
    {
        ("asha", "Asha Menon", CustomerRole, "asha", "asha-demo-2026"),
        ("ravi", "Ravi Kumar", CustomerRole, "ravi", "ravi-demo-2026"),
        ("meera", "Meera Shah", CustomerRole, "meera", "meera-demo-2026"),
        ("admin", "Bank operations (admin)", AdminRole, null, "admin-demo-2026"),
    };

    /// <summary>Creates the roles and demo users if they do not exist yet. Existing users (and changed passwords) are kept.</summary>
    public static async Task EnsureCreatedAsync(UserManager<AppUser> users, RoleManager<IdentityRole> roles)
    {
        foreach (var role in new[] { CustomerRole, AdminRole })
            if (!await roles.RoleExistsAsync(role)) Check(await roles.CreateAsync(new IdentityRole(role)));
        foreach (var s in Seed)
        {
            if (await users.FindByNameAsync(s.User) is not null) continue;
            var u = new AppUser { UserName = s.User, DisplayName = s.Name, CustomerId = s.Customer, LockoutEnabled = true };
            Check(await users.CreateAsync(u, s.Password));
            Check(await users.AddToRoleAsync(u, s.Role));
            var claims = new List<Claim> { new("display_name", s.Name) };
            if (s.Customer != null) claims.Add(new Claim(BankApp.CustomerClaim, s.Customer));
            Check(await users.AddClaimsAsync(u, claims));
        }
    }

    private static void Check(IdentityResult r)
    {
        if (!r.Succeeded) throw new InvalidOperationException("Identity seed failed: " + string.Join("; ", r.Errors.Select(e => e.Description)));
    }
}
