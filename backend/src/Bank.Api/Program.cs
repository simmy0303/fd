using Bank.Api;

// Secrets and settings come from environment variables; a git-ignored .env at the repo root fills in any not set.
// Bank:Mode = live (default: real calendar date, registration, no demo data) or demo (simulated clock + demo customers).
var root = Paths.RepoRoot(Directory.GetCurrentDirectory());
DotEnv.Load(Path.Combine(root, ".env"));
var app = BankApp.Create(new BankAppOptions { RepoRoot = root }, args);
app.Run();
