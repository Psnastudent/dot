using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Dot;

internal record Fact(long Id, string Text);

internal sealed class Knowledge
{
    readonly string config;
    static Knowledge() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
    public Knowledge(string directory)
    {
        config = new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "dot.sqlite"), Pooling = false }.ToString();
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = """
          CREATE TABLE IF NOT EXISTS facts(id INTEGER PRIMARY KEY AUTOINCREMENT, body BLOB NOT NULL);
          CREATE TABLE IF NOT EXISTS activity(id INTEGER PRIMARY KEY, time TEXT NOT NULL, action TEXT NOT NULL);
          """;
        cmd.ExecuteNonQuery();
    }
    SqliteConnection Open()
    {
        var con = new SqliteConnection(config);
        con.Open();
        con.CreateFunction<byte[],string>("fact", b =>
        {
            var bytes = ProtectedData.Unprotect(b,null,DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        });
        using var cmd = con.CreateCommand();
        cmd.CommandText = "PRAGMA temp_store=MEMORY;PRAGMA secure_delete=ON;";
        cmd.ExecuteNonQuery();
        return con;
    }
    public static string Validate(string input)
    {
        var value = input.Trim().Normalize(NormalizationForm.FormKC);
        if (value.Length is 0 or > 250 || value.Any(char.IsControl))
            throw new ArgumentException("Use one line of up to 250 characters.");
        string compact = Regex.Replace(value.ToLowerInvariant(), @"[^\p{L}\p{N}]", "");
        if (Regex.IsMatch(compact, @"password|passphrase|passcode|passwd|secret|onetime|verificationcode|securitycode|bank|creditcard|debitcard|cardnumber|ifsc|iban|cvv|routingnumber|accountnumber|privatekey|apikey|authtoken|accesstoken|refreshtoken|recoverycode|authenticator|twofactor|swiftcode|seedphrase|aadhaar|pancard|upiid|upipin|otpis|mypin|mypass|pinis|^otp|myotp|^pin\d") ||
            Regex.IsMatch(value,@"(?i)\b(?:pin|pwd|otp|totp|banking|card|payment|cvv|iban|upi|bic|token|2fa|mfa|api key|security code|wallet|pass key|bank account|atm)\b|[a-zA-Z0-9_+/=-]{32,}") ||
            value.Count(char.IsNumber) >= 4 || Regex.IsMatch(value,@"(?i)\b(?:(?:one|two|three|four|five|six|seven|eight|nine|zero)[ ,.-]*){4}"))
            throw new ArgumentException("Keep credentials, codes, banking details and long numbers out of memory.");
        return value;
    }
    public List<Fact> Search(string term)
    {
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT id,fact(body) FROM facts WHERE instr(lower(fact(body)),lower($term))>0 ORDER BY id DESC";
        cmd.Parameters.AddWithValue("$term",term.Trim());
        using var reader = cmd.ExecuteReader();
        var rows = new List<Fact>();
        while (reader.Read()) rows.Add(new(reader.GetInt64(0),reader.GetString(1)));
        return rows;
    }
    public void SaveFact(long? id,string text)
    {
        text = Validate(text);
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = id == null ? "INSERT INTO facts(body) VALUES($body)" : "UPDATE facts SET body=$body WHERE id=$id";
        if (id.HasValue) cmd.Parameters.AddWithValue("$id",id.Value);
        cmd.Parameters.AddWithValue("$body", ProtectedData.Protect(Encoding.UTF8.GetBytes(text),null,DataProtectionScope.CurrentUser));
        if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("This memory no longer exists.");
        Record(id == null ? "Memory added" : "Memory edited");
    }
    public bool Delete(Fact row)
    {
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "DELETE FROM facts WHERE id=$id AND fact(body)=$text";
        cmd.Parameters.AddWithValue("$id",row.Id);
        cmd.Parameters.AddWithValue("$text",row.Text);
        bool changed = cmd.ExecuteNonQuery() == 1;
        if (changed) Record("Memory removed");
        return changed;
    }
    // Callers pass action names only. No message bodies, paths, titles, OCR, or account details.
    public void Record(string action)
    {
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "INSERT INTO activity(time,action) VALUES($at,$what)";
        cmd.Parameters.AddWithValue("$at",DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.Parameters.AddWithValue("$what",action);
        cmd.ExecuteNonQuery();
    }
    public List<string> Log(int offset=0)
    {
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT time,action FROM activity ORDER BY id DESC LIMIT 50 OFFSET $offset";
        cmd.Parameters.AddWithValue("$offset",offset);
        using var reader = cmd.ExecuteReader();
        var list = new List<string>();
        while (reader.Read()) list.Add(reader.GetString(0)+"  ·  "+reader.GetString(1));
        return list;
    }
}
