using System.Globalization;
using System.Net;
using System.Text;

namespace Bank.Api;

/// <summary>Data for a customer's interest and TDS certificate for one financial year (April to March).</summary>
public sealed record InterestCertificate(string CustomerId, string Name, string? Pan, int FinancialYear, string FinancialYearLabel,
    DateOnly From, DateOnly To, DateOnly IssuedOn, IReadOnlyList<CertificateFdLine> FdLines, IReadOnlyList<CertificateSavingsLine> SavingsLines)
{
    public decimal FdInterest => FdLines.Sum(l => l.Interest);
    public decimal Tds => FdLines.Sum(l => l.Tds);
    public decimal SavingsInterest => SavingsLines.Sum(l => l.Amount);
}
public sealed record CertificateFdLine(DateOnly Date, string DepositId, string ProductCode, decimal Principal, decimal Interest, decimal Rate, decimal Tds, string Basis);
public sealed record CertificateSavingsLine(DateOnly Date, string Description, decimal Amount);

/// <summary>Printable HTML certificate (the customer prints or saves it as PDF from the browser). All text is HTML-encoded.</summary>
public static class CertificateHtml
{
    private static readonly CultureInfo India = new("en-IN");
    private static string E(string s) => WebUtility.HtmlEncode(s);
    private static string Inr(decimal x) => "₹" + x.ToString("#,##,##0.00", India);

    public static string Render(InterestCertificate c, string bank)
    {
        var sb = new StringBuilder();
        sb.Append($$"""
            <!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><title>Interest certificate {{E(c.FinancialYearLabel)}} · {{E(c.CustomerId)}}</title>
            <style>
              body { font: 14px/1.45 Georgia, serif; color: #18231f; max-width: 780px; margin: 2rem auto; padding: 0 1.5rem; }
              h1 { font-size: 1.5rem; margin: 0; } .bank { color: #123d33; font-weight: bold; letter-spacing: .02em; }
              table { width: 100%; border-collapse: collapse; margin: .75rem 0 1.25rem; font: 13px/1.4 system-ui, sans-serif; }
              th, td { text-align: left; padding: .35rem .5rem; border-bottom: 1px solid #ddd3c0; } td.n, th.n { text-align: right; font-variant-numeric: tabular-nums; }
              tfoot td { font-weight: bold; border-top: 2px solid #18231f; } dl { display: grid; grid-template-columns: 11rem 1fr; gap: .2rem 1rem; }
              dt { color: #6f7468; } dd { margin: 0; } .fine { color: #6f7468; font-size: 12px; } header { border-bottom: 3px double #18231f; padding-bottom: .75rem; margin-bottom: 1rem; }
              @media print { .noprint { display: none; } body { margin: 0 auto; } }
            </style></head><body>
            <p class="noprint fine">To keep a copy, use your browser's Print (Ctrl+P or ⌘P) and choose Save as PDF.</p>
            <header><div class="bank">{{E(bank)}}</div><h1>Interest and TDS certificate · {{E(c.FinancialYearLabel)}}</h1></header>
            <dl><dt>Customer</dt><dd>{{E(c.Name)}}</dd><dt>Customer ID</dt><dd>{{E(c.CustomerId)}}</dd>
            <dt>PAN</dt><dd>{{E(c.Pan ?? "not on file (TDS at the higher rate)")}}</dd>
            <dt>Period</dt><dd>{{c.From:dd MMM yyyy}} to {{c.To:dd MMM yyyy}}</dd><dt>Issued on</dt><dd>{{c.IssuedOn:dd MMM yyyy}}</dd></dl>
            <h2>Fixed-deposit interest paid</h2>
            """);
        if (c.FdLines.Count == 0) sb.Append("<p>No fixed-deposit interest was paid in this period.</p>");
        else
        {
            sb.Append("<table><thead><tr><th>Date</th><th>Deposit</th><th class=n>Principal</th><th class=n>Interest</th><th class=n>TDS rate</th><th class=n>TDS</th></tr></thead><tbody>");
            foreach (var l in c.FdLines)
                sb.Append($"<tr><td>{l.Date:dd MMM yyyy}</td><td>{E(l.DepositId)} {E(l.ProductCode)}</td><td class=n>{Inr(l.Principal)}</td><td class=n>{Inr(l.Interest)}</td><td class=n>{(l.Tds > 0 ? l.Rate.ToString("P0", CultureInfo.InvariantCulture) : "—")}</td><td class=n>{Inr(l.Tds)}</td></tr>");
            sb.Append($"</tbody><tfoot><tr><td colspan=3>Total</td><td class=n>{Inr(c.FdInterest)}</td><td></td><td class=n>{Inr(c.Tds)}</td></tr></tfoot></table>");
        }
        sb.Append("<h2>Savings-account interest credited</h2>");
        if (c.SavingsLines.Count == 0) sb.Append("<p>No savings interest was credited in this period.</p>");
        else
        {
            sb.Append("<table><thead><tr><th>Date</th><th>Description</th><th class=n>Interest</th></tr></thead><tbody>");
            foreach (var l in c.SavingsLines) sb.Append($"<tr><td>{l.Date:dd MMM yyyy}</td><td>{E(l.Description)}</td><td class=n>{Inr(l.Amount)}</td></tr>");
            sb.Append($"</tbody><tfoot><tr><td colspan=2>Total</td><td class=n>{Inr(c.SavingsInterest)}</td></tr></tfoot></table>");
        }
        sb.Append($"""
            <p><strong>Total interest {E(c.FinancialYearLabel)}: {Inr(c.FdInterest + c.SavingsInterest)}</strong>; tax deducted at source {Inr(c.Tds)}.</p>
            <p class="fine">TDS on fixed-deposit interest under section 393(1) of the Income-tax Act, 2025 (formerly section 194A). Savings-account
            interest has no TDS but is taxable income. TDS deposited with the government appears in your Form 26AS / Annual Information Statement; use
            those for your return. This certificate is generated by the bank's system and needs no signature.</p>
            </body></html>
            """);
        return sb.ToString();
    }
}
