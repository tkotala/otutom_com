using System.Security.Cryptography;
using NotesOtuTom.Core;

namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Identita zařízení (obdoba IdentityStore.java). P-256 klíč se ukládá
/// do JSON souboru nastavení; Windows nemá Android Keystore, takže se
/// soukromý klíč ukládá jako PKCS#8 Base64.
/// </summary>
public static class IdentityStore
{
    private const string Tag = "VatraIdentity";

    private static readonly object CacheGate = new();
    private static readonly Dictionary<string, Identity> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Identita zařízení: peer ID, veřejný klíč a soukromý EC klíč.</summary>
    public sealed class Identity : IDisposable
    {
        public string Id { get; }
        public byte[] Pub { get; }
        public ECDsa Priv { get; }
        public ECDsa PubKey { get; }
        public string Fingerprint { get; }

        internal Identity(string id, byte[] pub, ECDsa priv, ECDsa pubKey)
        {
            Id = id;
            Pub = pub;
            Priv = priv;
            PubKey = pubKey;
            Fingerprint = Crypto.Fingerprint(pub);
        }

        public void Dispose()
        {
            try
            {
                Priv.Dispose();
            }
            catch
            {
                // Uvolnění klíče nesmí vyhodit výjimku.
            }
            try
            {
                PubKey.Dispose();
            }
            catch
            {
                // Uvolnění klíče nesmí vyhodit výjimku.
            }
        }
    }

    /// <summary>Vrátí identitu z výchozí datové složky (a případně ji vytvoří).</summary>
    public static Identity Get() => Get(new Prefs());

    /// <summary>Vrátí identitu pro daná nastavení (a případně ji vytvoří).</summary>
    public static Identity Get(Prefs prefs)
    {
        ArgumentNullException.ThrowIfNull(prefs);

        lock (CacheGate)
        {
            if (Cache.TryGetValue(prefs.FilePath, out Identity? cached))
                return cached;

            Identity identity = LoadOrCreate(prefs);
            Cache[prefs.FilePath] = identity;
            return identity;
        }
    }

    /// <summary>Název zařízení pro první spuštění (na Windows jméno počítače).</summary>
    public static string DefaultName()
    {
        try
        {
            string name = Environment.MachineName.Trim();
            if (name.Length == 0)
                name = "Notes OtuTom";
            if (name.Length > 40)
                name = name[..40];
            return name;
        }
        catch
        {
            return "Notes OtuTom";
        }
    }

    /// <summary>Zapomene načtenou identitu (např. po změně datové složky v testech).</summary>
    public static void ResetCache()
    {
        lock (CacheGate)
            Cache.Clear();
    }

    // ------------------------------------------------------------------ interní

    private static Identity LoadOrCreate(Prefs prefs)
    {
        string? storedId = prefs.GetIdentityId();
        string? storedPriv = prefs.GetIdentityPriv();
        bool stored = storedId is not null && storedPriv is not null
            && prefs.GetIdentityPub() is not null;

        if (stored)
        {
            // Uloženou identitu nikdy nepřepsat kvůli přechodné chybě.
            // Zkusit znovu; novou vytvořit jen při trvalé ztrátě a starou si schovat.
            Exception? last = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    Identity? loaded = Load(prefs);
                    if (loaded is not null)
                        return loaded;
                }
                catch (Exception e)
                {
                    last = e;
                    LogStore.Warn(Tag, $"Identitu nelze načíst (pokus {attempt + 1})", e);
                }

                if (attempt < 3)
                {
                    try
                    {
                        Thread.Sleep(150 << attempt);
                    }
                    catch (ThreadInterruptedException)
                    {
                        break;
                    }
                }
            }

            LogStore.Warn(Tag, "identita dočasně nedostupná, nepřepisuji", last);
            throw new InvalidOperationException(Lang.T("Identita je dočasně nedostupná"), last);
        }

        // Částečně zapsaná identita (např. chybí veřejný klíč) se před
        // vytvořením nové raději zazálohuje.
        if (storedId is not null || storedPriv is not null)
            prefs.BackupIdentity();

        return Create(prefs);
    }

    private static Identity? Load(Prefs prefs)
    {
        string? id = prefs.GetIdentityId();
        string? stored = prefs.GetIdentityPriv();
        byte[]? pub = prefs.GetIdentityPub();
        if (id is null || stored is null || pub is null)
            return null;

        byte[] pkcs8;
        try
        {
            // Nový formát používá URL-safe Base64 bez paddingu.
            pkcs8 = Crypto.Unb64(stored);
        }
        catch (ArgumentException)
        {
            // Kompatibilita se standardním Base64 (např. ručně přenesený klíč).
            pkcs8 = Convert.FromBase64String(stored);
        }

        ECDsa? priv = null;
        ECDsa? pubKey = null;
        try
        {
            priv = Crypto.DecodePrivate(pkcs8);
            pubKey = Crypto.DecodePublic(pub);

            // Ověření, že privátní a veřejný klíč patří k sobě.
            byte[] derived = Crypto.EncodePublic(priv);
            if (!Crypto.Same(derived, pub))
                throw new InvalidOperationException(Lang.T("Veřejný klíč neodpovídá soukromému klíči identity"));

            string expected = Crypto.PeerId(pub);
            if (!string.Equals(expected, id, StringComparison.Ordinal))
            {
                LogStore.Warn(Tag, "Uložené ID neodpovídá klíči, používám vypočtené.");
                id = expected;
            }

            return new Identity(id, pub, priv, pubKey);
        }
        catch
        {
            priv?.Dispose();
            pubKey?.Dispose();
            throw;
        }
    }

    private static Identity Create(Prefs prefs)
    {
        ECDsa? key = null;
        ECDsa? pubKey = null;
        try
        {
            key = Crypto.GenerateKeyPair();
            byte[] pub = Crypto.EncodePublic(key);
            string id = Crypto.PeerId(pub);
            byte[] pkcs8 = Crypto.ExportPrivate(key);

            // Windows nemá Keystore; klíč je v souboru nastavení jako plain Base64.
            prefs.SaveIdentity(id, pub, Crypto.B64(pkcs8), plain: true);
            if (prefs.Name().Length == 0)
                prefs.SetName(DefaultName());

            pubKey = Crypto.DecodePublic(pub);
            return new Identity(id, pub, key, pubKey);
        }
        catch (Exception e)
        {
            key?.Dispose();
            pubKey?.Dispose();
            throw new InvalidOperationException(Lang.T("Nelze vytvořit identitu"), e);
        }
    }
}
