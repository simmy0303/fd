using System.Globalization;
using System.Text;

namespace Bank.Api;

/// <summary>Account statement as CSV (RFC 4180), with the balance after each line.</summary>
public static class Statement
{
    public static string Csv(Customer c, DateOnly from, DateOnly to)
    {
        // Balance after each entry, in posting order: walk back from today's balance.
        var lines = c.Transactions;
        var after = new decimal[lines.Count];
        decimal bal = c.SavingsBalance;
        for (int i = lines.Count - 1; i >= 0; i--) { after[i] = bal; bal -= lines[i].Amount; }
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.Append("﻿"); // BOM so spreadsheet apps read UTF-8 (₹, names)
        sb.AppendLine($"Statement for {Cell(c.Name)} ({c.Id}),,,,");
        sb.AppendLine($"Period,{from:yyyy-MM-dd},to,{to:yyyy-MM-dd},");
        sb.AppendLine("Date,Description,Category,Amount (INR),Balance after (INR)");
        decimal opening = c.SavingsBalance; bool seen = false;
        for (int i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            if (l.Date < from || l.Date > to) continue;
            if (!seen) { opening = after[i] - l.Amount; seen = true; }
            sb.AppendLine(string.Join(',', l.Date.ToString("yyyy-MM-dd", inv), Cell(l.Description), Cell(l.Category), l.Amount.ToString("0.00", inv), after[i].ToString("0.00", inv)));
        }
        sb.AppendLine($"Closing balance today,,,,{c.SavingsBalance.ToString("0.00", inv)}");
        if (seen) sb.AppendLine($"Balance before first line,,,,{opening.ToString("0.00", inv)}");
        return sb.ToString();
    }

    /// <summary>Quotes a field and defuses spreadsheet formulas in user-supplied text (OWASP CSV injection).</summary>
    public static string Cell(string s)
    {
        if (s.Length > 0 && "=+-@\t\r".Contains(s[0])) s = "'" + s;
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }
}
