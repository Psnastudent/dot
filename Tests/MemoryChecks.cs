using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Dot;

internal static class MemoryChecks
{
    internal static void Run(string dir)
    {
        var db = new Knowledge(dir);
        foreach (string bad in new[] { "my password is secret", "my bank is West", "O.T.P. 4567", "OTP sent today", "123456", "my card 1234 5678", "my passcode is tree", "auth token", "my IFSC is ABCD", "secret key" })
        {
            try { db.SaveFact(null,bad); throw new Exception("Sensitive memory saved."); }
            catch (ArgumentException) { }
        }
        db.SaveFact(null,"My hiking club is Aurora");
        if (Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir,"dot.sqlite"))).Contains("Aurora")) throw new Exception("Unencrypted fact.");
        var reopened = new Knowledge(dir);
        var row = reopened.Search("HIKING").Single();
        reopened.SaveFact(row.Id, "My hiking club is Orion");
        if (db.Search("Aurora").Any() || db.Search("Orion").Count != 1) throw new Exception("Memory edit.");
        db.Delete(row);
        if (!db.Search("Orion").Any()) throw new Exception("Stale delete must fail.");
        db.Delete(db.Search("Orion").Single());
        if (db.Search("").Count != 0 || db.Log().Count == 0) throw new Exception("Delete and audit.");
    }
}
