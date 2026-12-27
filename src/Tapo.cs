// Записи з карти пам'яті камер Tapo: власний протокол Tapo (той самий, що в застосунку на телефоні).
// ONVIF записів у Tapo немає, тож:
//   • керування (список днів, записів, подій) — HTTPS на порт 443, вхід SPAKE2+ («TPAP», нові прошивки)
//     і далі запити, зашифровані AES-128-CCM;
//   • відео — порт 8800, HTTP digest з паролем акаунта Tapo, MPEG-TS, зашифрований AES-128-CBC.
// Пароль акаунта Tapo (TP-Link ID) — не пароль камери: так влаштовано в самій камері.
// Протокол описано за відкритою бібліотекою pytapo (MIT) і tapo-v4-protocol (freeKC, MIT).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

static class TapoCrypto
{
    public static byte[] Sha256(byte[] b) { using (var h = SHA256.Create()) return h.ComputeHash(b); }
    public static byte[] Md5(byte[] b) { using (var h = MD5.Create()) return h.ComputeHash(b); }
    public static byte[] Utf8(string s) { return Encoding.UTF8.GetBytes(s); }
    public static string Hex(byte[] b, bool upper)
    {
        var sb = new StringBuilder(b.Length * 2);
        foreach (var x in b) sb.Append(x.ToString(upper ? "X2" : "x2"));
        return sb.ToString();
    }
    public static string Md5Hex(string s) { return Hex(Md5(Utf8(s)), false); }
    public static string Sha256HexUpper(string s) { return Hex(Sha256(Utf8(s)), true); }

    public static byte[] Hmac(byte[] key, params byte[][] parts)
    {
        using (var h = new HMACSHA256(key))
        {
            foreach (var p in parts) h.TransformBlock(p, 0, p.Length, null, 0);
            h.TransformFinalBlock(new byte[0], 0, 0);
            return h.Hash;
        }
    }

    public static byte[] Hkdf(byte[] ikm, byte[] salt, byte[] info, int length)
    {
        var prk = Hmac(salt ?? new byte[32], ikm);
        var o = new List<byte>(); var t = new byte[0];
        for (byte i = 1; o.Count < length; i++) { t = Hmac(prk, t, info, new[] { i }); o.AddRange(t); }
        return o.GetRange(0, length).ToArray();
    }

    // .NET 4 вміє PBKDF2 лише з SHA-1, тож SHA-256 — вручну.
    public static byte[] Pbkdf2(byte[] pass, byte[] salt, int iterations, int length)
    {
        var o = new List<byte>();
        using (var h = new HMACSHA256(pass))
        {
            for (int block = 1; o.Count < length; block++)
            {
                var u = h.ComputeHash(Cat(salt, new[] { (byte)(block >> 24), (byte)(block >> 16), (byte)(block >> 8), (byte)block }));
                var t = (byte[])u.Clone();
                for (int i = 1; i < iterations; i++) { u = h.ComputeHash(u); for (int j = 0; j < t.Length; j++) t[j] ^= u[j]; }
                o.AddRange(t);
            }
        }
        return o.GetRange(0, length).ToArray();
    }

    public static byte[] Cat(params byte[][] parts)
    {
        var ms = new MemoryStream();
        foreach (var p in parts) ms.Write(p, 0, p.Length);
        return ms.ToArray();
    }

    // SHA-256-crypt ("$5$", Drepper) — так камера просить перетворити пароль (password_shadow, passwd_id 5).
    const string B64 = "./0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    public static string Sha256Crypt(string key, string prefix)
    {
        string rest = prefix.StartsWith("$5$") ? prefix.Substring(3) : prefix;
        int rounds = 5000; bool explicitRounds = false;
        if (rest.StartsWith("rounds="))
        {
            int d = rest.IndexOf('$');
            if (d > 0)
            {
                long r = long.Parse(rest.Substring(7, d - 7), CultureInfo.InvariantCulture);
                rounds = (int)Math.Max(1000, Math.Min(999999999, r));
                rest = rest.Substring(d + 1); explicitRounds = true;
            }
        }
        int end = rest.IndexOf('$');
        string salt = rest.Substring(0, Math.Min(end > 0 ? end : rest.Length, 16));
        byte[] k = Utf8(key), s = Utf8(salt);
        var b = Sha256(Cat(k, s, k));
        var a = new MemoryStream();
        a.Write(k, 0, k.Length); a.Write(s, 0, s.Length);
        var rb = Repeat(b, k.Length); a.Write(rb, 0, rb.Length);
        for (int n = k.Length; n > 0; n >>= 1) { var x = (n & 1) != 0 ? b : k; a.Write(x, 0, x.Length); }
        var A = Sha256(a.ToArray());
        var kk = new MemoryStream(); for (int i = 0; i < k.Length; i++) kk.Write(k, 0, k.Length);
        var P = Repeat(Sha256(kk.ToArray()), k.Length);
        var ss = new MemoryStream(); for (int i = 0; i < 16 + A[0]; i++) ss.Write(s, 0, s.Length);
        var S = Repeat(Sha256(ss.ToArray()), s.Length);
        var c = A;
        using (var h = SHA256.Create())
        {
            for (int i = 0; i < rounds; i++)
            {
                var m = new MemoryStream();
                var first = (i & 1) != 0 ? P : c; m.Write(first, 0, first.Length);
                if (i % 3 != 0) m.Write(S, 0, S.Length);
                if (i % 7 != 0) m.Write(P, 0, P.Length);
                var last = (i & 1) != 0 ? c : P; m.Write(last, 0, last.Length);
                c = h.ComputeHash(m.ToArray());
            }
        }
        int[,] order = { { 0, 10, 20 }, { 21, 1, 11 }, { 12, 22, 2 }, { 3, 13, 23 }, { 24, 4, 14 }, { 15, 25, 5 }, { 6, 16, 26 }, { 27, 7, 17 }, { 18, 28, 8 }, { 9, 19, 29 } };
        var enc = new StringBuilder();
        for (int i = 0; i < 10; i++) To64(enc, (c[order[i, 0]] << 16) | (c[order[i, 1]] << 8) | c[order[i, 2]], 4);
        To64(enc, (c[31] << 8) | c[30], 3);
        return "$5$" + (explicitRounds ? "rounds=" + rounds + "$" : "") + salt + "$" + enc;
    }

    static void To64(StringBuilder sb, int v, int n) { for (int i = 0; i < n; i++) { sb.Append(B64[v & 0x3F]); v >>= 6; } }
    static byte[] Repeat(byte[] d, int len) { var r = new byte[len]; for (int i = 0; i < len; i++) r[i] = d[i % d.Length]; return r; }

    static byte[] AesEcb(byte[] key, byte[] block)
    {
        using (var aes = new AesCryptoServiceProvider { Mode = CipherMode.ECB, Padding = PaddingMode.None, Key = key })
        using (var e = aes.CreateEncryptor()) return e.TransformFinalBlock(block, 0, 16);
    }

    // AES-CCM (RFC 3610). У .NET 4 його немає. Повертає шифротекст + тег.
    public static byte[] CcmEncrypt(byte[] key, byte[] nonce, byte[] plain, byte[] aad, int tagLen)
    {
        var tag = CbcMac(key, nonce, plain, aad, tagLen);
        var c = Ctr(key, nonce, plain);
        var s0 = AesEcb(key, CtrBlock(nonce, 0));
        for (int i = 0; i < tagLen; i++) tag[i] ^= s0[i];
        return Cat(c, tag);
    }

    public static byte[] CcmDecrypt(byte[] key, byte[] nonce, byte[] data, byte[] aad, int tagLen)
    {
        if (data.Length < tagLen) throw new CryptographicException("коротка відповідь");
        var c = new byte[data.Length - tagLen]; Array.Copy(data, c, c.Length);
        var plain = Ctr(key, nonce, c);
        var tag = CbcMac(key, nonce, plain, aad, tagLen);
        var s0 = AesEcb(key, CtrBlock(nonce, 0));
        int diff = 0;
        for (int i = 0; i < tagLen; i++) diff |= (tag[i] ^ s0[i]) ^ data[c.Length + i];
        if (diff != 0) throw new CryptographicException("відповідь камери не пройшла перевірку");
        return plain;
    }

    static byte[] CtrBlock(byte[] nonce, int i)
    {
        int L = 15 - nonce.Length;
        var a = new byte[16];
        a[0] = (byte)(L - 1);
        Array.Copy(nonce, 0, a, 1, nonce.Length);
        for (int j = 0; j < L; j++) a[15 - j] = (byte)(i >> (8 * j));
        return a;
    }

    static byte[] Ctr(byte[] key, byte[] nonce, byte[] input)
    {
        var o = new byte[input.Length];
        for (int off = 0, i = 1; off < input.Length; off += 16, i++)
        {
            var s = AesEcb(key, CtrBlock(nonce, i));
            for (int j = 0; j < 16 && off + j < input.Length; j++) o[off + j] = (byte)(input[off + j] ^ s[j]);
        }
        return o;
    }

    static byte[] CbcMac(byte[] key, byte[] nonce, byte[] plain, byte[] aad, int tagLen)
    {
        int L = 15 - nonce.Length;
        var b0 = new byte[16];
        b0[0] = (byte)(((aad != null && aad.Length > 0) ? 0x40 : 0) | (((tagLen - 2) / 2) << 3) | (L - 1));
        Array.Copy(nonce, 0, b0, 1, nonce.Length);
        for (int j = 0; j < L; j++) b0[15 - j] = (byte)(plain.Length >> (8 * j));
        var ms = new MemoryStream();
        ms.Write(b0, 0, 16);
        if (aad != null && aad.Length > 0)
        {
            ms.WriteByte((byte)(aad.Length >> 8)); ms.WriteByte((byte)aad.Length); // до 65279 байт — нам досить
            ms.Write(aad, 0, aad.Length);
            while (ms.Length % 16 != 0) ms.WriteByte(0);
        }
        ms.Write(plain, 0, plain.Length);
        while (ms.Length % 16 != 0) ms.WriteByte(0);
        var all = ms.ToArray();
        var x = new byte[16];
        for (int off = 0; off < all.Length; off += 16)
        {
            for (int j = 0; j < 16; j++) x[j] ^= all[off + j];
            x = AesEcb(key, x);
        }
        var t = new byte[tagLen]; Array.Copy(x, t, tagLen);
        return t;
    }

    public static byte[] AesCbc(byte[] key, byte[] iv, byte[] data, bool encrypt)
    {
        using (var aes = new AesCryptoServiceProvider { Mode = CipherMode.CBC, Padding = PaddingMode.PKCS7, Key = key, IV = iv })
        using (var t = encrypt ? aes.CreateEncryptor() : aes.CreateDecryptor())
            return t.TransformFinalBlock(data, 0, data.Length);
    }
}

// Крива P-256 (афінні координати; кілька множень за вхід — швидкодія не важлива).
static class P256
{
    public static readonly BigInteger P = Hex("FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF");
    public static readonly BigInteger A = P - 3;
    public static readonly BigInteger B = Hex("5AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B");
    public static readonly BigInteger N = Hex("FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551");
    public static readonly BigInteger[] G = { Hex("6B17D1F2E12C4247F8BCE6E563A440F277037D812DEB33A0F4A13945D898C296"), Hex("4FE342E2FE1A7F9B8EE7EB4A7C0F9E162BCE33576B315ECECBB6406837BF51F5") };
    public static readonly BigInteger[] M = Decode(FromHex("02886e2f97ace46e55ba9dd7242579f2993b64e16ef3dcab95afd497333d8fa12f"));
    public static readonly BigInteger[] Nn = Decode(FromHex("03d8bbd6c639c62937b04d997f38c3770719c629d7014d49a24b4f98baa1292b49"));

    public static BigInteger Hex(string h) { return BigInteger.Parse("0" + h, NumberStyles.HexNumber); }
    public static byte[] FromHex(string h) { var b = new byte[h.Length / 2]; for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(h.Substring(i * 2, 2), 16); return b; }

    static BigInteger Mod(BigInteger x, BigInteger m) { x %= m; return x.Sign < 0 ? x + m : x; }
    static BigInteger Inv(BigInteger x) { return BigInteger.ModPow(Mod(x, P), P - 2, P); }

    public static BigInteger[] Add(BigInteger[] p1, BigInteger[] p2)
    {
        if (p1 == null) return p2;
        if (p2 == null) return p1;
        BigInteger m;
        if (p1[0] == p2[0])
        {
            if (Mod(p1[1] + p2[1], P).IsZero) return null;
            m = Mod((3 * p1[0] * p1[0] + A) * Inv(2 * p1[1]), P);
        }
        else m = Mod((p2[1] - p1[1]) * Inv(p2[0] - p1[0]), P);
        var x3 = Mod(m * m - p1[0] - p2[0], P);
        return new[] { x3, Mod(m * (p1[0] - x3) - p1[1], P) };
    }

    public static BigInteger[] Mul(BigInteger k, BigInteger[] p)
    {
        k = Mod(k, N);
        BigInteger[] r = null, add = p;
        while (!k.IsZero)
        {
            if (!k.IsEven) r = Add(r, add);
            add = Add(add, add);
            k >>= 1;
        }
        return r;
    }

    public static BigInteger[] Neg(BigInteger[] p) { return p == null ? null : new[] { p[0], Mod(-p[1], P) }; }

    public static BigInteger[] Decode(byte[] b)
    {
        if (b[0] == 4) return new[] { FromBytes(b, 1, 32), FromBytes(b, 33, 32) };
        if (b[0] == 2 || b[0] == 3)
        {
            var x = FromBytes(b, 1, 32);
            var y = BigInteger.ModPow(Mod(BigInteger.ModPow(x, 3, P) + A * x + B, P), (P + 1) / 4, P);
            if ((int)(y % 2) != (b[0] & 1)) y = P - y;
            return new[] { x, y };
        }
        throw new FormatException("невідомий формат точки");
    }

    public static byte[] Encode(BigInteger[] p) { return TapoCrypto.Cat(new byte[] { 4 }, To32(p[0]), To32(p[1])); }

    public static BigInteger FromBytes(byte[] b, int off, int len)
    {
        var le = new byte[len + 1];
        for (int i = 0; i < len; i++) le[i] = b[off + len - 1 - i];
        return new BigInteger(le);
    }

    public static byte[] To32(BigInteger v)
    {
        var le = v.ToByteArray();
        var r = new byte[32];
        for (int i = 0; i < 32 && i < le.Length; i++) r[31 - i] = le[i];
        return r;
    }
}

// Одна спроба входу SPAKE2+ (pake_register → pake_share).
class Spake2p
{
    public readonly byte[] Xb, UserConfirm;
    readonly byte[] kcb, sharedKey;

    public Spake2p(Dictionary<string, object> reg, byte[] userRandom, string credential, BigInteger randomScalar)
    {
        var salt = Convert.FromBase64String((string)reg["dev_salt"]);
        int iterations = Convert.ToInt32(reg["iterations"], CultureInfo.InvariantCulture);
        var dk = TapoCrypto.Pbkdf2(TapoCrypto.Utf8(credential), salt, iterations, 80);
        var w0 = P256.FromBytes(dk, 0, 40) % P256.N;
        var w1 = P256.FromBytes(dk, 40, 40) % P256.N;
        var Y = P256.Decode(Convert.FromBase64String((string)reg["dev_share"]));
        var x = randomScalar % (P256.N - 1) + 1;
        var X = P256.Add(P256.Mul(x, P256.G), P256.Mul(w0, P256.M));
        var H = P256.Add(Y, P256.Neg(P256.Mul(w0, P256.Nn)));
        Xb = P256.Encode(X);
        var Yb = P256.Encode(Y);
        var context = TapoCrypto.Sha256(TapoCrypto.Cat(TapoCrypto.Utf8("PAKE V1"), userRandom, Convert.FromBase64String((string)reg["dev_random"])));
        var transcript = LenPrefixed(context, new byte[0], new byte[0], P256.Encode(P256.M), P256.Encode(P256.Nn), Xb, Yb,
            P256.Encode(P256.Mul(x, H)), P256.Encode(P256.Mul(w1, H)), P256.To32(w0));
        var ke = TapoCrypto.Sha256(transcript);
        var conf = TapoCrypto.Hkdf(ke, null, TapoCrypto.Utf8("ConfirmationKeys"), 64);
        var kca = new byte[32]; Array.Copy(conf, kca, 32);
        kcb = new byte[32]; Array.Copy(conf, 32, kcb, 0, 32);
        UserConfirm = TapoCrypto.Hmac(kca, Yb);
        sharedKey = TapoCrypto.Hkdf(ke, null, TapoCrypto.Utf8("SharedKey"), 32);
    }

    static byte[] LenPrefixed(params byte[][] chunks)
    {
        var ms = new MemoryStream();
        foreach (var c in chunks) { ms.Write(BitConverter.GetBytes((ulong)c.Length), 0, 8); ms.Write(c, 0, c.Length); }
        return ms.ToArray();
    }

    public bool DeviceConfirmOk(byte[] devConfirm)
    {
        var e = TapoCrypto.Hmac(kcb, Xb);
        if (e.Length != devConfirm.Length) return false;
        int d = 0; for (int i = 0; i < e.Length; i++) d |= e[i] ^ devConfirm[i];
        return d == 0;
    }

    public void SessionKey(out byte[] key, out byte[] nonce)
    {
        key = new byte[16]; nonce = new byte[12];
        Array.Copy(TapoCrypto.Hkdf(sharedKey, TapoCrypto.Utf8("tp-kdf-salt-aes128-key"), TapoCrypto.Utf8("tp-kdf-info-aes128-key"), 32), key, 16);
        Array.Copy(TapoCrypto.Hkdf(sharedKey, TapoCrypto.Utf8("tp-kdf-salt-aes128-iv"), TapoCrypto.Utf8("tp-kdf-info-aes128-iv"), 32), nonce, 12);
    }
}

class TapoException : Exception
{
    public readonly int Code;
    public TapoException(int code, string message) : base(message) { Code = code; }
}

// Що відомо про вхід у камеру з паролем акаунта Tapo (лише з реальних спроб: перевірка «просто так» коштує спробу).
enum AuthKind { Unknown, Ok, Rejected, Locked }
class AuthInfo
{
    public AuthKind Kind;
    public int TriesLeft = -1; // -1 — невідомо
    public DateTime Until;    // до коли заблоковано
    public string Message;
}

// Керування камерою: вхід і зашифровані запити.
class TapoClient
{
    public readonly string Host;
    readonly string password; // пароль акаунта Tapo
    string stok; byte[] key, nonce; uint seq; DateTime expires;
    string userId;
    public int TimeCorrection; // секунд: час ПК мінус час камери
    bool timeKnown;
    public static string LogPath;
    static readonly RandomNumberGenerator Rng = RandomNumberGenerator.Create();

    readonly string camUser, camPass; // обліковий запис камери: старіші прошивки пускають до керування з ним
    public TapoClient(string host, string cloudPassword) : this(host, cloudPassword, "", "") { }
    public TapoClient(string host, string cloudPassword, string cameraUser, string cameraPassword) : this(host, new[] { cloudPassword }, cameraUser, cameraPassword) { }
    // passwords: поточний пароль акаунта Tapo, далі попередні (камера могла ще не отримати новий).
    public TapoClient(string host, IEnumerable<string> passwords, string cameraUser, string cameraPassword)
    {
        Host = host; camUser = cameraUser ?? ""; camPass = cameraPassword ?? "";
        foreach (var p in passwords ?? new string[0]) if (!string.IsNullOrEmpty(p) && !candidates.Contains(p)) candidates.Add(p);
        password = candidates.Count > 0 ? candidates[0] : "";
    }
    readonly List<string> candidates = new List<string>();
    // Який із паролів камера знає — на весь сеанс програми, щоб не витрачати спроб.
    static readonly Dictionary<string, string> knownPassword = new Dictionary<string, string>();
    int legacyAccount = -1;
    // Пароль, з яким камера пустила (для відео на порту 8800 потрібен той самий).
    string usedPassword;
    public string StreamPassword { get { if (usedPassword != null) return usedPassword; string k; lock (knownPassword) if (knownPassword.TryGetValue(Host, out k)) return k; return password; } }
    // SPAKE2+: який пароль (акаунта чи камери) і в якому вигляді спрацював — на весь сеанс програми, щоб не витрачати спроб.
    static readonly Dictionary<string, int> tpapChoice = new Dictionary<string, int>();
    TapoException loginFailure; DateTime loginFailureUntil;

    public static string ToJson(object o) { return MiniJson.Serialize(o); }
    public static Dictionary<string, object> FromJson(string s) { return MiniJson.ParseObject(s); }

    static byte[] RandomBytes(int n) { var b = new byte[n]; Rng.GetBytes(b); return b; }

    Dictionary<string, object> PostLogin(Dictionary<string, object> prms)
    {
        var body = ToJson(new Dictionary<string, object> { { "method", "login" }, { "params", prms } });
        return FromJson(Encoding.UTF8.GetString(Https.Post(Host, 443, "/", "application/json", TapoCrypto.Utf8(body), 10000)));
    }

    // Спосіб входу: нові прошивки — SPAKE2+ (TPAP), старіші — «encrypt_type 3» (наприклад, C530WS 1.4.1).
    // Запам'ятовуємо на весь сеанс програми: кожен запит входу камера рахує як спробу.
    static readonly Dictionary<string, bool> tpapHosts = new Dictionary<string, bool>();
    bool legacy;
    string cnonce, legacyHash; byte[] lsk, ivb; long legacySeq;

    // ---- Стан доступу до кожної камери (для значків на плитках) ----
    static readonly Dictionary<string, AuthInfo> auth = new Dictionary<string, AuthInfo>();
    static readonly HashSet<string> allowRisky = new HashSet<string>();
    public static event Action<string> AuthChanged;
    bool authSet;
    public const int RiskyCode = -40499;

    // Стан зберігається між запусками (без паролів): інакше після перезапуску програма знову витрачала б спроби входу.
    public static string AuthStatePath;
    static bool authLoaded;

    static void LoadAuth()
    {
        authLoaded = true;
        try
        {
            if (AuthStatePath == null || !File.Exists(AuthStatePath)) return;
            foreach (var line in File.ReadAllLines(AuthStatePath))
            {
                var p = line.Split('|');
                // Який варіант входу SPAKE2+ спрацював: інакше після перезапуску C520WS знову отримувала б кілька хибних спроб.
                if (p.Length == 3 && p[1] == "choice") { int c; if (int.TryParse(p[2], out c)) lock (tpapChoice) tpapChoice[p[0]] = c; continue; }
                if (p.Length < 4) continue;
                AuthKind k;
                if (!Enum.TryParse(p[1], out k)) continue;
                auth[p[0]] = new AuthInfo { Kind = k, TriesLeft = int.Parse(p[2], CultureInfo.InvariantCulture),
                    Until = new DateTime(long.Parse(p[3], CultureInfo.InvariantCulture)), Message = p.Length > 4 ? p[4] : null };
            }
        }
        catch { }
    }

    static void SaveAuth()
    {
        if (AuthStatePath == null) return;
        try
        {
            File.WriteAllLines(AuthStatePath, auth.Where(kv => kv.Value.Kind == AuthKind.Rejected || kv.Value.Kind == AuthKind.Locked)
                .Select(kv => kv.Key + "|" + kv.Value.Kind + "|" + kv.Value.TriesLeft + "|" + kv.Value.Until.Ticks + "|" + (kv.Value.Message ?? "").Replace("|", "/"))
                .Concat(Choices()).ToArray(), Encoding.UTF8);
        }
        catch { }
    }

    static string[] Choices() { lock (tpapChoice) return tpapChoice.Select(kv => kv.Key + "|choice|" + kv.Value).ToArray(); }

    public static AuthInfo AuthOf(string host)
    {
        lock (auth)
        {
            if (!authLoaded) LoadAuth();
            AuthInfo a;
            if (!auth.TryGetValue(host, out a)) return new AuthInfo();
            var c = new AuthInfo { Kind = a.Kind, TriesLeft = a.TriesLeft, Until = a.Until, Message = a.Message };
            // Блокування минуло — камера знову дає спроби, але пароль досі неперевірений.
            if (c.Kind == AuthKind.Locked && DateTime.Now >= c.Until) { c.Kind = AuthKind.Rejected; c.TriesLeft = -1; }
            return c;
        }
    }

    // Користувач погодився на ще одну спробу входу, хоча спроб до блокування майже не лишилось.
    public static void AllowAttempt(string host) { lock (auth) allowRisky.Add(host); }

    void SetAuth(AuthKind kind, int tries, DateTime until, string message)
    {
        lock (auth)
        {
            if (!authLoaded) LoadAuth();
            auth[Host] = new AuthInfo { Kind = kind, TriesLeft = tries, Until = until, Message = message };
            allowRisky.Remove(Host);
            SaveAuth();
        }
        authSet = true;
        var h = AuthChanged; if (h != null) try { h(Host); } catch { }
    }

    void Login()
    {
        // Не витрачаємо спроби входу: після відмови пробуємо знову лише через 10 хвилин або з новим паролем.
        if (loginFailure != null && DateTime.Now < loginFailureUntil) throw loginFailure;
        loginFailure = null;
        if (string.IsNullOrEmpty(password)) throw new TapoException(-1, "не вказано пароль акаунта Tapo");
        var st = AuthOf(Host);
        if (st.Kind == AuthKind.Locked)
            throw new TapoException(-40404, "камера тимчасово заблокувала вхід після невдалих спроб, спробуйте через " + Math.Max(1, (int)Math.Ceiling((st.Until - DateTime.Now).TotalMinutes)) + " хв");
        bool risky;
        lock (auth) risky = !allowRisky.Contains(Host);
        if (risky && st.Kind == AuthKind.Rejected && st.TriesLeft >= 0 && st.TriesLeft <= 2)
            throw new TapoException(RiskyCode, "до тимчасового блокування входу лишилось спроб: " + st.TriesLeft);
        bool tpap;
        lock (tpapHosts)
            if (!tpapHosts.TryGetValue(Host, out tpap))
            {
                var d = PostLogin(new Dictionary<string, object> { { "sub_method", "discover" } });
                var r = d.ContainsKey("result") ? d["result"] as Dictionary<string, object> : null;
                var t = r != null && r.ContainsKey("tpap") ? r["tpap"] as Dictionary<string, object> : null;
                var pake = t != null && t.ContainsKey("pake") ? t["pake"] as System.Collections.ArrayList : null;
                tpap = pake != null && pake.Contains(2);
                tpapHosts[Host] = tpap;
                Log("спосіб входу: " + (tpap ? "SPAKE2+" : "encrypt_type 3"));
            }
        legacy = !tpap;
        authSet = false;
        try { LoginInner(); SetAuth(AuthKind.Ok, -1, DateTime.MinValue, null); }
        catch (TapoException ex)
        {
            if (ex.Code == -40401 && !authSet) SetAuth(AuthKind.Rejected, -1, DateTime.MinValue, ex.Message);
            throw;
        }
    }

    void LoginInner()
    {
        if (legacy) { LegacyLogin(); Log("вхід виконано"); return; }
        // Камера рахує невдалі спроби, тож після першого успіху пробуємо лише той варіант, що спрацював.
        // Деякі прошивки C520WS пускають з паролем акаунта Tapo, інші (з «сумісністю зі сторонніми застосунками») — з паролем облікового запису камери.
        var pw = new List<string>(candidates);
        if (camPass.Length > 0 && !pw.Contains(camPass)) pw.Add(camPass);
        var order = new List<int>();
        int known;
        lock (tpapChoice) if (tpapChoice.TryGetValue(Host, out known) && known / 2 < pw.Count) order.Add(known);
        // Пароль, що вже спрацював на цій камері, — першим (обидва види).
        string kp; lock (knownPassword) knownPassword.TryGetValue(Host, out kp);
        int ki = kp != null ? pw.IndexOf(kp) : -1;
        if (ki >= 0) foreach (int k in new[] { ki * 2, ki * 2 + 1 }) if (!order.Contains(k)) order.Add(k);
        for (int k = 0; k < pw.Count * 2; k++) if (!order.Contains(k)) order.Add(k);
        TapoException last = null;
        foreach (int k in order)
        {
            string p = pw[k / 2];
            try
            {
                LoginWith(k % 2 == 0 ? TapoCrypto.Md5Hex(p) : TapoCrypto.Sha256HexUpper(p));
                bool changed;
                lock (tpapChoice) { int old; changed = !tpapChoice.TryGetValue(Host, out old) || old != k; tpapChoice[Host] = k; }
                if (changed) lock (auth) { if (!authLoaded) LoadAuth(); SaveAuth(); }
                usedPassword = p;
                lock (knownPassword) knownPassword[Host] = p;
                Log("вхід виконано (" + PasswordName(p) + ")");
                return;
            }
            catch (TapoException ex) { last = ex; Log("варіант " + k + ": " + ex.Code + " " + ex.Message); if (ex.Code != -40401) throw; }
        }
        throw new TapoException(-40401, "камера не прийняла пароль акаунта Tapo") ;
    }

    void LoginWith(string passcode)
    {
        var userRandom = RandomBytes(32);
        var reg = PostLogin(new Dictionary<string, object> {
            { "sub_method", "pake_register" }, { "username", TapoCrypto.Md5Hex("admin") },
            { "user_random", Convert.ToBase64String(userRandom) }, { "cipher_suites", new[] { 1 } },
            { "encryption", new[] { "aes_128_ccm" } }, { "passcode_type", "userpw" } });
        if (!reg.ContainsKey("result")) throw Fail(reg, "pake_register");
        var res = (Dictionary<string, object>)reg["result"];
        string credential = passcode;
        object extra;
        if (res.TryGetValue("extra_crypt", out extra) && extra is Dictionary<string, object>)
        {
            var ec = (Dictionary<string, object>)extra;
            var type = (ec.ContainsKey("type") ? Convert.ToString(ec["type"]) : "").ToLowerInvariant();
            var p = ec.ContainsKey("params") ? ec["params"] as Dictionary<string, object> : null;
            if (type == "password_shadow" && p != null)
            {
                int id = Convert.ToInt32(p.ContainsKey("passwd_id") ? p["passwd_id"] : 0, CultureInfo.InvariantCulture);
                if (id == 5) credential = TapoCrypto.Sha256Crypt(passcode, Convert.ToString(p.ContainsKey("passwd_prefix") ? p["passwd_prefix"] : ""));
                else if (id == 2) using (var h = SHA1.Create()) credential = TapoCrypto.Hex(h.ComputeHash(TapoCrypto.Utf8(passcode)), false);
                else throw new TapoException(-2, "невідомий спосіб пароля камери: " + id);
            }
            else if (type.Length > 0) throw new TapoException(-2, "невідомий спосіб пароля камери: " + type);
        }
        var rnd = new byte[33]; Array.Copy(RandomBytes(32), rnd, 32); // додатне число
        var client = new Spake2p(res, userRandom, credential, new BigInteger(rnd));
        var share = PostLogin(new Dictionary<string, object> {
            { "sub_method", "pake_share" }, { "user_share", Convert.ToBase64String(client.Xb) },
            { "user_confirm", Convert.ToBase64String(client.UserConfirm) } });
        if (!share.ContainsKey("result")) throw Fail(share, "pake_share");
        var sr = (Dictionary<string, object>)share["result"];
        if (!client.DeviceConfirmOk(Convert.FromBase64String((string)sr["dev_confirm"]))) throw new TapoException(-3, "камера не підтвердила вхід");
        client.SessionKey(out key, out nonce);
        stok = (string)sr["stok"];
        seq = Convert.ToUInt32(sr["start_seq"], CultureInfo.InvariantCulture);
        int exp = sr.ContainsKey("expired") ? Convert.ToInt32(sr["expired"], CultureInfo.InvariantCulture) : 3600;
        expires = DateTime.Now.AddSeconds(Math.Max(60, exp) - 30);
    }

    static string Sha256U(string s) { return TapoCrypto.Sha256HexUpper(s); }

    string PasswordName(string p)
    {
        int i = candidates.IndexOf(p);
        if (i == 0) return "поточний пароль акаунта Tapo";
        if (i > 0) return "попередній пароль акаунта Tapo №" + i;
        return "пароль облікового запису камери";
    }

    void LegacyLogin()
    {
        cnonce = TapoCrypto.Hex(RandomBytes(8), true);
        // Спершу обліковий запис камери (як у Home Assistant), потім admin з паролем акаунта Tapo.
        var accounts = new List<string[]>();
        accounts.Add(new[] { "admin", "" });
        if (legacyAccount >= 0 && legacyAccount < accounts.Count) accounts = new List<string[]> { accounts[legacyAccount] };
        TapoException last = null;
        for (int i = 0; i < accounts.Count; i++)
        {
            try { LegacyLoginAs(accounts[i][0], accounts[i][1]); if (legacyAccount < 0) legacyAccount = i; Log("вхід як " + (accounts[i][0] == "admin" ? "admin" : "обліковий запис камери")); return; }
            catch (TapoException ex) { last = ex; if (ex.Code != -40401) throw; }
        }
        throw last;
    }

    void LegacyLoginAs(string user, string unused)
    {
        cnonce = TapoCrypto.Hex(RandomBytes(8), true);
        var first = PostLogin(new Dictionary<string, object> { { "cnonce", cnonce }, { "encrypt_type", "3" }, { "username", user } });
        var r = first.ContainsKey("result") ? first["result"] as Dictionary<string, object> : null;
        var data = r != null && r.ContainsKey("data") ? r["data"] as Dictionary<string, object> : null;
        if (data == null || !data.ContainsKey("nonce") || !data.ContainsKey("device_confirm")) throw Fail(first, "login");
        string nonceS = (string)data["nonce"], confirm = (string)data["device_confirm"];
        // Камера доводить, що знає пароль; так ми перевіряємо пароль ще до відправки (і дізнаємось, MD5 чи SHA-256).
        // Усі відомі паролі перевіряються з однієї відповіді, тож спроба витрачається лише одна.
        legacyHash = null;
        foreach (var pass in candidates)
        {
            foreach (var h in new[] { TapoCrypto.Sha256HexUpper(pass), TapoCrypto.Hex(TapoCrypto.Md5(TapoCrypto.Utf8(pass)), true) })
                if (confirm == Sha256U(cnonce + h + nonceS) + nonceS + cnonce) { legacyHash = h; break; }
            if (legacyHash != null)
            {
                usedPassword = pass;
                lock (knownPassword) knownPassword[Host] = pass;
                Log("пароль: " + PasswordName(pass));
                break;
            }
        }
        if (legacyHash == null)
        {
            int left = data.ContainsKey("time") ? Convert.ToInt32(data["time"], CultureInfo.InvariantCulture) : -1;
            var ex = new TapoException(-40401, "камера не прийняла пароль акаунта Tapo" + (left >= 0 ? " (до тимчасового блокування входу лишилось спроб: " + left + ")" : ""));
            SetAuth(AuthKind.Rejected, left, DateTime.MinValue, ex.Message);
            throw ex;
        }
        var second = PostLogin(new Dictionary<string, object> { { "cnonce", cnonce }, { "encrypt_type", "3" },
            { "digest_passwd", Sha256U(legacyHash + cnonce + nonceS) + cnonce + nonceS }, { "username", user } });
        var sr = second.ContainsKey("result") ? second["result"] as Dictionary<string, object> : null;
        if (sr == null || !sr.ContainsKey("stok")) throw Fail(second, "login");
        stok = (string)sr["stok"];
        legacySeq = Convert.ToInt64(sr["start_seq"], CultureInfo.InvariantCulture);
        string hk = Sha256U(cnonce + legacyHash + nonceS);
        lsk = new byte[16]; ivb = new byte[16];
        Array.Copy(TapoCrypto.Sha256(TapoCrypto.Utf8("lsk" + cnonce + nonceS + hk)), lsk, 16);
        Array.Copy(TapoCrypto.Sha256(TapoCrypto.Utf8("ivb" + cnonce + nonceS + hk)), ivb, 16);
        expires = DateTime.Now.AddMinutes(30);
    }

    Dictionary<string, object> LegacyRoundTrip(byte[] payload)
    {
        long s = legacySeq++;
        var outer = "{\"method\": \"securePassthrough\", \"params\": {\"request\": \"" + Convert.ToBase64String(TapoCrypto.AesCbc(lsk, ivb, payload, true)) + "\"}}";
        string tag = Sha256U(Sha256U(legacyHash + cnonce) + outer + s.ToString(CultureInfo.InvariantCulture));
        var raw = Https.Post(Host, 443, "/stok=" + stok + "/ds", "application/json; charset=UTF-8", TapoCrypto.Utf8(outer), 15000,
            "Seq: " + s + "\r\nTapo_tag: " + tag + "\r\n");
        var resp = FromJson(Encoding.UTF8.GetString(raw));
        var res = resp.ContainsKey("result") ? resp["result"] as Dictionary<string, object> : null;
        if (res != null && res.ContainsKey("response"))
        {
            byte[] plain;
            try { plain = TapoCrypto.AesCbc(lsk, ivb, Convert.FromBase64String((string)res["response"]), false); }
            catch (CryptographicException) { throw new TapoException(-40401, "сесія закінчилась"); }
            return FromJson(Encoding.UTF8.GetString(plain));
        }
        int code = resp.ContainsKey("error_code") ? Convert.ToInt32(resp["error_code"], CultureInfo.InvariantCulture) : 0;
        if (code != 0) throw new TapoException(code, "камера відхилила запит: " + code);
        return resp;
    }

    TapoException Fail(Dictionary<string, object> r, string step)
    {
        { var shown = TapoClient.ToJson(r); Log("відповідь " + step + ": " + (shown.Length > 400 ? shown.Substring(0, 400) : shown)); }
        int code = r.ContainsKey("error_code") ? Convert.ToInt32(r["error_code"], CultureInfo.InvariantCulture) : 0;
        int left = 0;
        foreach (var k in new[] { "error_info", "data", "result" })
        {
            object o; if (!r.TryGetValue(k, out o)) continue;
            var d = o as Dictionary<string, object>;
            if (d != null && d.ContainsKey("data")) d = d["data"] as Dictionary<string, object>;
            if (d != null && d.ContainsKey("sec_left")) left = Math.Max(left, Convert.ToInt32(d["sec_left"], CultureInfo.InvariantCulture));
        }
        if (left > 0)
        {
            var ex = new TapoException(code, "камера тимчасово заблокувала вхід після невдалих спроб, спробуйте через " + (left + 59) / 60 + " хв");
            SetAuth(AuthKind.Locked, 0, DateTime.Now.AddSeconds(left), ex.Message);
            return ex;
        }
        if (code == -40401) return new TapoException(code, "камера не прийняла пароль акаунта Tapo");
        return new TapoException(code, step + ": помилка " + code);
    }

    // Один запит (через multipleRequest, як у застосунку). Повертає result відповіді.
    public Dictionary<string, object> Call(string method, object prms)
    {
        lock (this)
        {
            for (int attempt = 0; ; attempt++)
            {
                if (stok == null || DateTime.Now >= expires) { try { Login(); } catch (TapoException ex) { if (ex.Code == -40401 || ex.Message.Contains("заблокувала")) { loginFailure = ex; loginFailureUntil = DateTime.Now.AddMinutes(10); } throw; } }
                var inner = new Dictionary<string, object> { { "method", method }, { "params", prms } };
                var req = new Dictionary<string, object> { { "method", "multipleRequest" }, { "params", new Dictionary<string, object> { { "requests", new[] { inner } } } } };
                try
                {
                    var payload = TapoCrypto.Utf8(ToJson(req));
                    var resp = legacy ? LegacyRoundTrip(payload) : RoundTrip(payload);
                    var result = resp.ContainsKey("result") ? resp["result"] as Dictionary<string, object> : null;
                    var list = result != null && result.ContainsKey("responses") ? result["responses"] as System.Collections.ArrayList : null;
                    var one = list != null && list.Count > 0 ? list[0] as Dictionary<string, object> : resp;
                    int code = one.ContainsKey("error_code") ? Convert.ToInt32(one["error_code"], CultureInfo.InvariantCulture) : 0;
                    if (code != 0) throw new TapoException(code, method + ": помилка " + code);
                    return one.ContainsKey("result") ? (one["result"] as Dictionary<string, object> ?? new Dictionary<string, object>()) : one;
                }
                catch (TapoException ex)
                {
                    if (attempt > 0 || (ex.Code != -40401 && ex.Code != -40421)) throw;
                    stok = null; // сесія закінчилась — увійти ще раз
                }
                catch (IOException) { if (attempt > 0) throw; stok = null; }
                catch (SocketException) { if (attempt > 0) throw; stok = null; }
            }
        }
    }

    byte[] NonceFor(uint s) { var n = (byte[])nonce.Clone(); n[8] = (byte)(s >> 24); n[9] = (byte)(s >> 16); n[10] = (byte)(s >> 8); n[11] = (byte)s; return n; }

    Dictionary<string, object> RoundTrip(byte[] payload)
    {
        uint s = seq++;
        var body = TapoCrypto.Cat(new[] { (byte)(s >> 24), (byte)(s >> 16), (byte)(s >> 8), (byte)s }, TapoCrypto.CcmEncrypt(key, NonceFor(s), payload, null, 16));
        var raw = Https.Post(Host, 443, "/stok=" + stok + "/ds", "application/octet-stream", body, 15000);
        if (raw.Length > 0 && raw[0] == (byte)'{')
        {
            var r = FromJson(Encoding.UTF8.GetString(raw));
            int code = r.ContainsKey("error_code") ? Convert.ToInt32(r["error_code"], CultureInfo.InvariantCulture) : 0;
            throw new TapoException(code, "камера відхилила запит: " + code);
        }
        if (raw.Length < 20) throw new TapoException(-4, "коротка відповідь камери");
        uint rs = (uint)(raw[0] << 24 | raw[1] << 16 | raw[2] << 8 | raw[3]);
        var data = new byte[raw.Length - 4]; Array.Copy(raw, 4, data, 0, data.Length);
        return FromJson(Encoding.UTF8.GetString(TapoCrypto.CcmDecrypt(key, NonceFor(rs), data, null, 16)));
    }

    // ---- Записи ----

    public string UserId
    {
        get
        {
            if (userId == null)
            {
                var r = Call("getUserID", new Dictionary<string, object> { { "system", new Dictionary<string, object> { { "get_user_id", "null" } } } });
                userId = Convert.ToString(r["user_id"], CultureInfo.InvariantCulture);
            }
            return userId;
        }
    }

    public void SyncTime()
    {
        if (timeKnown) return;
        var r = Call("getClockStatus", new Dictionary<string, object> { { "system", new Dictionary<string, object> { { "name", "clock_status" } } } });
        var sys = r["system"] as Dictionary<string, object>;
        var cs = sys["clock_status"] as Dictionary<string, object>;
        long cam = Convert.ToInt64(cs["seconds_from_1970"], CultureInfo.InvariantCulture);
        TimeCorrection = (int)(Unix(DateTime.Now) - cam);
        timeKnown = true;
    }

    public static long Unix(DateTime local) { return (long)(local.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }
    public static DateTime FromUnix(long t) { return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(t).ToLocalTime(); }

    // Час камери (секунди) → час ПК.
    public DateTime CamToLocal(long t) { return FromUnix(t + TimeCorrection); }
    public long LocalToCam(DateTime d) { return Unix(d) - TimeCorrection; }

    // Дні з записами за період (yyyyMMdd).
    public HashSet<string> DaysWithVideo(DateTime from, DateTime to)
    {
        var r = Call("searchDateWithVideo", new Dictionary<string, object> { { "playback", new Dictionary<string, object> { { "search_year_utility",
            new Dictionary<string, object> { { "channel", new[] { 0 } }, { "start_date", from.ToString("yyyyMMdd") }, { "end_date", to.ToString("yyyyMMdd") } } } } } });
        var days = new HashSet<string>();
        var pb = r.ContainsKey("playback") ? r["playback"] as Dictionary<string, object> : null;
        var list = pb != null && pb.ContainsKey("search_results") ? pb["search_results"] as System.Collections.ArrayList : null;
        if (list != null)
            foreach (var o in list) Collect(o, days);
        return days;
    }

    static void Collect(object o, HashSet<string> days)
    {
        var d = o as Dictionary<string, object>;
        if (d == null) return;
        foreach (var v in d.Values)
        {
            if (v is Dictionary<string, object>) Collect(v, days);
            else { var s = Convert.ToString(v, CultureInfo.InvariantCulture); if (s.Length == 8 && s.StartsWith("20")) days.Add(s); }
        }
    }

    // Записані відрізки за день: пари [початок, кінець] у часі камери.
    public List<long[]> Segments(DateTime day)
    {
        var r = Call("searchVideoOfDay", new Dictionary<string, object> { { "playback", new Dictionary<string, object> { { "search_video_utility",
            new Dictionary<string, object> { { "channel", 0 }, { "date", day.ToString("yyyyMMdd") }, { "end_index", 99999 }, { "id", UserId }, { "start_index", 0 } } } } } });
        var res = new List<long[]>();
        var pb = r.ContainsKey("playback") ? r["playback"] as Dictionary<string, object> : null;
        var list = pb != null && pb.ContainsKey("search_video_results") ? pb["search_video_results"] as System.Collections.ArrayList : null;
        if (list != null)
            foreach (var o in list)
            {
                var d = Unwrap(o);
                if (d == null) continue;
                object s, e; // C520WS: startTime/endTime; інші прошивки: start_time/end_time
                if (!d.TryGetValue("startTime", out s) && !d.TryGetValue("start_time", out s)) continue;
                if (!d.TryGetValue("endTime", out e) && !d.TryGetValue("end_time", out e)) continue;
                res.Add(new[] { Convert.ToInt64(s, CultureInfo.InvariantCulture), Convert.ToInt64(e, CultureInfo.InvariantCulture) });
            }
        res.Sort((a, b) => a[0].CompareTo(b[0]));
        return res;
    }

    // Події (людина, авто, рух…) за проміжок часу камери.
    public List<Dictionary<string, object>> Detections(long start, long end)
    {
        var all = new List<Dictionary<string, object>>();
        for (int from = 0; ; from += 500)
        {
            var r = Call("searchDetectionList", new Dictionary<string, object> { { "playback", new Dictionary<string, object> { { "search_detection_list",
                new Dictionary<string, object> { { "start_index", from }, { "channel", 0 }, { "start_time", start }, { "end_time", end }, { "end_index", from + 499 } } } } } });
            var pb = r.ContainsKey("playback") ? r["playback"] as Dictionary<string, object> : null;
            var list = pb != null && pb.ContainsKey("search_detection_list") ? pb["search_detection_list"] as System.Collections.ArrayList : null;
            if (list == null) break;
            foreach (var o in list) { var d = Unwrap(o); if (d != null) all.Add(d); }
            if (list.Count < 500) break;
        }
        return all;
    }

    // Деякі прошивки загортають кожен запис ще в один об'єкт ({"search_video_results_0": {...}}).
    static Dictionary<string, object> Unwrap(object o)
    {
        var d = o as Dictionary<string, object>;
        if (d != null && d.Count == 1)
            foreach (var v in d.Values) if (v is Dictionary<string, object>) return (Dictionary<string, object>)v;
        return d;
    }

    public void Log(string text)
    {
        if (LogPath == null) return;
        try { lock (typeof(TapoClient)) File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + Host + "  " + text + "\r\n", Encoding.UTF8); }
        catch { }
    }
}

// HTTPS до камери: сертифікат у камери самопідписаний, тому перевіряємо лише, що це та сама адреса з нашої мережі.
static class Https
{
    public static byte[] Post(string host, int port, string path, string type, byte[] body, int timeout) { return Post(host, port, path, type, body, timeout, ""); }

    public static byte[] Post(string host, int port, string path, string type, byte[] body, int timeout, string extraHeaders)
    {
        using (var tcp = new TcpClient())
        {
            var ar = tcp.BeginConnect(host, port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeout)) throw new IOException("камера не відповідає");
            tcp.EndConnect(ar);
            tcp.ReceiveTimeout = tcp.SendTimeout = timeout;
            using (var ssl = new SslStream(tcp.GetStream(), false, (s, c, ch, e) => true))
            {
                ssl.AuthenticateAsClient(host, null, SslProtocols.Tls12 | SslProtocols.Tls11 | SslProtocols.Tls, false);
                var head = "POST " + path + " HTTP/1.1\r\nHost: " + host + "\r\nContent-Type: " + type + "\r\nAccept: " + type +
                    "\r\nrequestByApp: true\r\nReferer: https://" + host + "\r\nUser-Agent: Tapo CameraClient Android\r\n" + extraHeaders +
                    "Content-Length: " + body.Length + "\r\nConnection: close\r\n\r\n";
                var all = TapoCrypto.Cat(Encoding.ASCII.GetBytes(head), body);
                ssl.Write(all, 0, all.Length); ssl.Flush();
                return HttpReader.ReadResponse(ssl);
            }
        }
    }
}

static class HttpReader
{
    public static string ReadLine(Stream s)
    {
        var sb = new StringBuilder();
        while (true)
        {
            int b = s.ReadByte();
            if (b < 0) { if (sb.Length == 0) throw new IOException("з'єднання закрито"); break; }
            if (b == '\n') break;
            if (b != '\r') sb.Append((char)b);
        }
        return sb.ToString();
    }

    public static Dictionary<string, string> ReadHeaders(Stream s)
    {
        var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (string line; (line = ReadLine(s)).Length > 0; )
        {
            int c = line.IndexOf(':');
            if (c > 0) h[line.Substring(0, c).Trim()] = line.Substring(c + 1).Trim();
        }
        return h;
    }

    public static void ReadExactly(Stream s, byte[] buf, int off, int n)
    {
        while (n > 0) { int r = s.Read(buf, off, n); if (r <= 0) throw new IOException("з'єднання обірвалось"); off += r; n -= r; }
    }

    public static byte[] ReadResponse(Stream s)
    {
        string status = ReadLine(s);
        var h = ReadHeaders(s);
        var ms = new MemoryStream();
        string te, cl;
        if (h.TryGetValue("Transfer-Encoding", out te) && te.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            while (true)
            {
                int n = int.Parse(ReadLine(s).Split(';')[0].Trim(), NumberStyles.HexNumber);
                if (n == 0) break;
                var b = new byte[n]; ReadExactly(s, b, 0, n); ms.Write(b, 0, n); ReadLine(s);
            }
        }
        else if (h.TryGetValue("Content-Length", out cl))
        {
            int n = int.Parse(cl, CultureInfo.InvariantCulture);
            var b = new byte[n]; ReadExactly(s, b, 0, n); ms.Write(b, 0, n);
        }
        else
        {
            var b = new byte[8192]; int r;
            try { while ((r = s.Read(b, 0, b.Length)) > 0) ms.Write(b, 0, r); } catch (IOException) { }
        }
        if (ms.Length == 0 && !status.Contains(" 200")) throw new IOException("камера відповіла: " + status);
        return ms.ToArray();
    }
}

// Відео з карти: порт 8800, потік MPEG-TS. Read() віддає розшифровані дані для VLC.
class TapoStream : IDisposable
{
    const string ClientBoundary = "--client-stream-boundary--";
    const int Window = 500;
    // Швидкість передачі з карти: "1/1" — звичайна, "2/1" — удвічі швидше (камера сама проріджує час, мітки кадрів — у реальному часі).
    // Інші значення камери Tapo не виконують як слід: "1/2" іде як звичайна, "4/1" стоїть.
    public string Scale = "1/1";
    readonly string host, password, userId;
    readonly long start, end;
    TcpClient tcp; Stream net, raw; // net — буферизоване читання, raw — запис (BufferedStream не дозволяє писати, поки в ньому є непрочитане)
    bool usedSha;
    byte[] aesKey, aesIv;
    string deviceBoundary = "--device-stream-boundary--";
    Thread reader;
    volatile bool closed;
    readonly object bufLock = new object();
    readonly Queue<byte[]> chunks = new Queue<byte[]>();
    byte[] current; int currentPos;
    long queued;
    public volatile string Error;
    public volatile bool Finished;
    public long BytesReceived;
    readonly object writeLock = new object();

    public TapoStream(string host, string cloudPassword, string userId, long start, long end)
    {
        this.host = host; password = cloudPassword; this.userId = userId; this.start = start; this.end = end;
    }

    public void Open()
    {
        // Спершу SHA-256 пароля (новіші прошивки, encrypt_type 3), при відмові — MD5.
        try { Connect(null); }
        catch (TapoException ex) { if (ex.Code != 401 || !usedSha) throw; try { tcp.Close(); } catch { } Connect("md5"); }
        var req = new Dictionary<string, object> {
            { "type", "request" }, { "seq", 1 },
            { "params", new Dictionary<string, object> {
                { "playback", new Dictionary<string, object> {
                    { "client_id", userId }, { "channels", new[] { 0, 1 } }, { "scale", Scale },
                    { "start_time", start.ToString(CultureInfo.InvariantCulture) }, { "end_time", end.ToString(CultureInfo.InvariantCulture) },
                    { "event_type", new[] { 1, 2 } } } },
                { "method", "get" } } } };
        var data = TapoCrypto.Utf8(TapoClient.ToJson(req));
        Send("Content-Type: application/json\r\nContent-Length: " + data.Length + "\r\nX-Data-Window-Size: " + Window + "\r\n", data, true);
        reader = new Thread(ReadLoop) { IsBackground = true, Name = "sd " + host };
        reader.Start();
    }

    void Connect(string forceHash)
    {
        tcp = new TcpClient();
        var ar = tcp.BeginConnect(host, 8800, null, null);
        if (!ar.AsyncWaitHandle.WaitOne(8000)) throw new IOException("камера не відповідає на порту 8800");
        tcp.EndConnect(ar);
        tcp.ReceiveTimeout = 15000; tcp.SendTimeout = 8000;
        raw = tcp.GetStream();
        net = new BufferedStream(raw, 65536);
        string reqLine = "POST /stream HTTP/1.1\r\nContent-Type: multipart/mixed;boundary=" + ClientBoundary + "\r\nConnection: keep-alive\r\nContent-Length: -1\r\n";
        Write(reqLine + "\r\n");
        string status = HttpReader.ReadLine(net);
        var h = HttpReader.ReadHeaders(net);
        string auth;
        if (!h.TryGetValue("WWW-Authenticate", out auth)) throw new TapoException(-5, "камера не попросила входу на порту 8800 (" + status + ")");
        Log("виклик: " + status + " | " + auth);
        var a = new Dictionary<string, string>();
        int sp = auth.IndexOf(' ');
        foreach (var part in auth.Substring(sp + 1).Split(','))
        {
            int eq = part.IndexOf('=');
            if (eq > 0) a[part.Substring(0, eq).Trim()] = part.Substring(eq + 1).Trim().Trim('"');
        }
        bool sha = forceHash == null && a.ContainsKey("encrypt_type") && a["encrypt_type"] == "3";
        usedSha = sha;
        string hashed = sha ? TapoCrypto.Sha256HexUpper(password) : TapoCrypto.Hex(TapoCrypto.Md5(TapoCrypto.Utf8(password)), true);
        string cnonce = TapoCrypto.Hex(RandomBytes(24), false), nc = "00000001", qop = "auth";
        string realm = Get(a, "realm"), nonce = Get(a, "nonce"), opaque = Get(a, "opaque");
        string ha1 = TapoCrypto.Md5Hex("admin:" + realm + ":" + hashed);
        string ha2 = TapoCrypto.Md5Hex("POST:/stream");
        string response = TapoCrypto.Md5Hex(ha1 + ":" + nonce + ":" + nc + ":" + cnonce + ":" + qop + ":" + ha2);
        string authz = "Digest username=\"admin\",realm=\"" + realm + "\",uri=\"/stream\",algorithm=MD5,nonce=\"" + nonce + "\",nc=" + nc +
            ",cnonce=\"" + cnonce + "\",qop=" + qop + ",response=\"" + response + "\",opaque=\"" + opaque + "\"";
        Write(reqLine + "Authorization: " + authz + "\r\n\r\n");
        status = HttpReader.ReadLine(net);
        int p = status.IndexOf("HTTP/");
        if (p > 0) status = status.Substring(p);
        h = HttpReader.ReadHeaders(net);
        if (!status.Contains(" 200")) Log("відповідь: " + status + " | " + string.Join("; ", h.Select(kv => kv.Key + "=" + kv.Value).ToArray()));
        if (!status.Contains(" 200")) throw new TapoException(status.Contains(" 401") ? 401 : -6, "камера не прийняла пароль акаунта Tapo для відео; можливо, камера ще пам'ятає старий пароль (" + status.Trim() + ")");
        string kx, ct;
        if (!h.TryGetValue("Key-Exchange", out kx)) throw new TapoException(-7, "камера не дала ключа шифрування");
        if (h.TryGetValue("Content-Type", out ct))
            foreach (var part in ct.Split(';'))
                if (part.Trim().StartsWith("boundary=")) deviceBoundary = part.Trim().Substring(9);
        var k = new Dictionary<string, string>();
        foreach (var part in kx.Split(' '))
        {
            int eq = part.IndexOf('=');
            if (eq > 0) k[part.Substring(0, eq).Trim().Trim('"')] = part.Substring(eq + 1).Trim().Trim('"');
        }
        string user = Get(k, "username"), knonce = Get(k, "nonce");
        if (user == "none") throw new TapoException(-8, "шифрування відео в камері вимкнене — цей режим не підтримується");
        aesKey = TapoCrypto.Md5(TapoCrypto.Utf8(knonce + ":" + hashed));
        aesIv = TapoCrypto.Md5(TapoCrypto.Utf8(user + ":" + knonce));
    }

    static string Get(Dictionary<string, string> d, string k) { string v; return d.TryGetValue(k, out v) ? v : ""; }
    static byte[] RandomBytes(int n) { var b = new byte[n]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); return b; }

    void Write(string s) { var b = Encoding.ASCII.GetBytes(s); raw.Write(b, 0, b.Length); raw.Flush(); }

    void Send(string headers, byte[] data, bool trailingCrlf)
    {
        lock (writeLock)
        {
            var b = TapoCrypto.Cat(Encoding.ASCII.GetBytes("--" + ClientBoundary + "\r\n" + headers + "\r\n"), data, trailingCrlf ? Encoding.ASCII.GetBytes("\r\n") : new byte[0]);
            raw.Write(b, 0, b.Length); raw.Flush();
        }
    }

    void ReadLoop()
    {
        try
        {
            var bnd = Encoding.ASCII.GetBytes(deviceBoundary);
            while (!closed)
            {
                SkipTo(bnd);
                var h = HttpReader.ReadHeaders(net);
                int len = int.Parse(Get(h, "Content-Length"), CultureInfo.InvariantCulture);
                var data = new byte[len];
                HttpReader.ReadExactly(net, data, 0, len);
                if (Get(h, "X-If-Encrypt") == "1") data = TapoCrypto.AesCbc(aesKey, aesIv, data, false);
                string type = Get(h, "Content-Type");
                int session = -1, dseq = -1;
                int.TryParse(Get(h, "X-Session-Id"), out session);
                if (!int.TryParse(Get(h, "X-Data-Sequence"), out dseq)) dseq = -1;
                if (type == "application/json")
                {
                    var text = Encoding.UTF8.GetString(data);
                    Log("json: " + (text.Length > 300 ? text.Substring(0, 300) : text));
                    Dictionary<string, object> j = null;
                    try { j = TapoClient.FromJson(text); } catch (ArgumentException) { }
                    if (j != null)
                    {
                        var prm = j.ContainsKey("params") ? j["params"] as Dictionary<string, object> : null;
                        if (prm != null && prm.ContainsKey("error_code") && Convert.ToInt32(prm["error_code"], CultureInfo.InvariantCulture) != 0)
                        { Error = "камера відмовила у відтворенні (помилка " + prm["error_code"] + ")"; break; }
                        if (prm != null && Convert.ToString(prm.ContainsKey("status") ? prm["status"] : "") == "finished") { Finished = true; break; }
                        if (prm != null && prm.ContainsKey("session_id") && session < 0) session = Convert.ToInt32(prm["session_id"], CultureInfo.InvariantCulture);
                        if (j.ContainsKey("seq") && dseq < 0) dseq = Convert.ToInt32(j["seq"], CultureInfo.InvariantCulture);
                    }
                }
                else if (type == "video/mp2t")
                {
                    lock (bufLock)
                    {
                        chunks.Enqueue(data); queued += data.Length; BytesReceived += data.Length;
                        Monitor.PulseAll(bufLock);
                        // Не набираємо більше ~32 МБ: камера чекає підтверджень, тож потік сам пригальмує.
                        while (queued > (32 << 20) && !closed) Monitor.Wait(bufLock, 500);
                    }
                }
                // Підтвердження отриманого, інакше камера зупиняє передачу.
                if (dseq > lastSeq) lastSeq = dseq;
                if (dseq > 0 && dseq % Window == 0 && session >= 0)
                {
                    acks++;
                    var ack = TapoCrypto.Utf8("{\"type\":\"notification\",\"params\":{\"event_type\":\"stream_sequence\"}}");
                    Send("X-Session-Id: " + session + "\r\nX-Data-Received: " + (Window * (dseq / Window)) + "\r\nContent-Length: " + ack.Length + "\r\n", ack, false);
                }
            }
        }
        catch (Exception ex) { if (!closed && Error == null) Error = ex is CryptographicException ? "не вдалося розшифрувати відео (пароль акаунта Tapo?)" : ex.Message; }
        finally
        {
            Finished = true; lock (bufLock) Monitor.PulseAll(bufLock);
            Log("кінець потоку: " + (closed ? "закрито програмою" : Error ?? "камера завершила") + ", отримано " + (BytesReceived / 1024) + " КБ, остання частина " + lastSeq + ", підтверджень " + acks);
        }
    }
    int lastSeq = -1, acks;

    public static string LogPath;
    void Log(string text)
    {
        if (LogPath == null) return;
        try { lock (typeof(TapoClient)) File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + host + "  відео: " + text + "\r\n", Encoding.UTF8); }
        catch { }
    }

    void SkipTo(byte[] pattern)
    {
        int m = 0;
        while (m < pattern.Length)
        {
            int b = net.ReadByte();
            if (b < 0) throw new IOException("камера закрила з'єднання");
            if (b == pattern[m]) m++;
            else m = b == pattern[0] ? 1 : 0;
        }
        HttpReader.ReadLine(net); // кінець рядка межі
    }

    // Для VLC: блокує, доки є дані. 0 — кінець потоку.
    public int Read(byte[] buf, int off, int count)
    {
        lock (bufLock)
        {
            while (current == null || currentPos >= current.Length)
            {
                if (chunks.Count > 0) { current = chunks.Dequeue(); currentPos = 0; queued -= current.Length; Monitor.PulseAll(bufLock); continue; }
                if (Finished || closed) return 0;
                Monitor.Wait(bufLock, 500);
            }
            int n = Math.Min(count, current.Length - currentPos);
            Array.Copy(current, currentPos, buf, off, n);
            currentPos += n;
            return n;
        }
    }

    public void Close()
    {
        closed = true;
        lock (bufLock) Monitor.PulseAll(bufLock);
        try { if (tcp != null) tcp.Close(); } catch { }
    }

    public void Dispose() { Close(); }
}
