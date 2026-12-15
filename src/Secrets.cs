// Шифрування паролів у cameras.ini.
// Windows: DPAPI (ключ — обліковий запис Windows, рядок «dpapi:…»).
// macOS: випадковий ключ у зв'язці ключів (Keychain) (Keychain) поточного користувача, пароль шифрується AES + HMAC (рядок «mac:…»).
// Linux: випадковий ключ у файлі ~/.config/CctvViewer/.key (доступ лише власнику), пароль шифрується так само (рядок «lnx:…»).
// В усіх випадках файл, скопійований на інший комп'ютер чи іншому користувачеві, паролів не розкриє.
using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

static class Secrets
{
    public static string Protect(string pass)
    {
        if (string.IsNullOrEmpty(pass)) return "";
#if XPLAT
        if (!OperatingSystem.IsWindows()) return (OperatingSystem.IsLinux() ? "lnx:" : "mac:") + MacProtect(pass);
#endif
        var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(pass), null, DataProtectionScope.CurrentUser);
        return "dpapi:" + Convert.ToBase64String(data);
    }

    // plain = true, якщо пароль у файлі записано відкритим текстом (його треба перезаписати зашифрованим).
    public static string Unprotect(string val, ref bool plain)
    {
        if (val.Length == 0) return "";
        try
        {
            if (val.StartsWith("dpapi:"))
            {
#if XPLAT
                if (!OperatingSystem.IsWindows()) return "";
#endif
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(val.Substring(6)), null, DataProtectionScope.CurrentUser));
            }
#if XPLAT
            if (val.StartsWith("mac:")) return OperatingSystem.IsMacOS() ? MacUnprotect(val.Substring(4)) : "";
            if (val.StartsWith("lnx:")) return OperatingSystem.IsLinux() ? MacUnprotect(val.Substring(4)) : "";
#endif
        }
        catch { return ""; } // файл з іншого комп'ютера чи користувача — пароль треба ввести знову
        plain = true;
        return val;
    }

#if XPLAT
    // ---- macOS ----
    const string Service = "CctvViewer";
    const string Account = "config-key";
    static byte[] macKey;

    static string MacProtect(string pass)
    {
        var key = MacKey(true);
        byte[] iv = RandomNumberGenerator.GetBytes(16), enc;
        using (var aes = Aes.Create()) { aes.Key = Sub(key, 0); enc = aes.EncryptCbc(Encoding.UTF8.GetBytes(pass), iv); }
        var body = Cat(iv, enc);
        var tag = HMACSHA256.HashData(Sub(key, 32), body);
        return Convert.ToBase64String(Cat(body, tag));
    }

    static string MacUnprotect(string b64)
    {
        var key = MacKey(false);
        if (key == null) return "";
        var all = Convert.FromBase64String(b64);
        if (all.Length < 16 + 16 + 32) return "";
        var body = new byte[all.Length - 32]; Buffer.BlockCopy(all, 0, body, 0, body.Length);
        var tag = new byte[32]; Buffer.BlockCopy(all, body.Length, tag, 0, 32);
        if (!CryptographicOperations.FixedTimeEquals(tag, HMACSHA256.HashData(Sub(key, 32), body))) return "";
        var iv = new byte[16]; Buffer.BlockCopy(body, 0, iv, 0, 16);
        var enc = new byte[body.Length - 16]; Buffer.BlockCopy(body, 16, enc, 0, enc.Length);
        using (var aes = Aes.Create()) { aes.Key = Sub(key, 0); return Encoding.UTF8.GetString(aes.DecryptCbc(enc, iv)); }
    }

    static byte[] Sub(byte[] k, int at) { var r = new byte[32]; Buffer.BlockCopy(k, at, r, 0, 32); return r; }
    static byte[] Cat(byte[] a, byte[] b) { var r = new byte[a.Length + b.Length]; Buffer.BlockCopy(a, 0, r, 0, a.Length); Buffer.BlockCopy(b, 0, r, a.Length, b.Length); return r; }

    // 64 випадкові байти (32 — шифрування, 32 — підпис) у зв'язці ключів (Keychain); створюються при першому збереженні пароля.
    static byte[] MacKey(bool create)
    {
        lock (typeof(Secrets))
        {
            if (macKey != null) return macKey;
            if (OperatingSystem.IsLinux()) return macKey = FileKey(create);
            byte[] s = Encoding.UTF8.GetBytes(Service), a = Encoding.UTF8.GetBytes(Account);
            uint len; IntPtr data, item;
            int st = SecKeychainFindGenericPassword(IntPtr.Zero, (uint)s.Length, s, (uint)a.Length, a, out len, out data, out item);
            if (st == 0)
            {
                try
                {
                    var k = new byte[len]; Marshal.Copy(data, k, 0, (int)len);
                    if (k.Length == 64) return macKey = k;
                }
                finally { SecKeychainItemFreeContent(IntPtr.Zero, data); if (item != IntPtr.Zero) CFRelease(item); }
            }
            if (!create) return null;
            var key = RandomNumberGenerator.GetBytes(64);
            IntPtr newItem;
            st = SecKeychainAddGenericPassword(IntPtr.Zero, (uint)s.Length, s, (uint)a.Length, a, (uint)key.Length, key, out newItem);
            if (st != 0) throw new CryptographicException("Зв'язка ключів macOS (Keychain) не зберегла ключ (код " + st + ")");
            if (newItem != IntPtr.Zero) CFRelease(newItem);
            return macKey = key;
        }
    }

    // Linux: ключ у файлі, який може читати лише власник (у системі немає спільної «зв'язки ключів» без додаткових пакетів).
    static byte[] FileKey(bool create)
    {
        var x = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        string dir = System.IO.Path.Combine(string.IsNullOrEmpty(x) ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config") : x, "CctvViewer");
        string file = System.IO.Path.Combine(dir, ".key");
        if (System.IO.File.Exists(file)) { var k = System.IO.File.ReadAllBytes(file); if (k.Length == 64) return k; }
        if (!create) return null;
        System.IO.Directory.CreateDirectory(dir);
        var key = RandomNumberGenerator.GetBytes(64);
        using (var fs = new System.IO.FileStream(file, new System.IO.FileStreamOptions { Mode = System.IO.FileMode.Create, Access = System.IO.FileAccess.Write, UnixCreateMode = System.IO.UnixFileMode.UserRead | System.IO.UnixFileMode.UserWrite }))
            fs.Write(key, 0, key.Length);
        return key;
    }

    const string Security = "/System/Library/Frameworks/Security.framework/Security";
    const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [DllImport(Security)] static extern int SecKeychainFindGenericPassword(IntPtr keychain, uint serviceLen, byte[] service, uint accountLen, byte[] account, out uint passwordLen, out IntPtr passwordData, out IntPtr item);
    [DllImport(Security)] static extern int SecKeychainAddGenericPassword(IntPtr keychain, uint serviceLen, byte[] service, uint accountLen, byte[] account, uint passwordLen, byte[] passwordData, out IntPtr item);
    [DllImport(Security)] static extern int SecKeychainItemFreeContent(IntPtr attrList, IntPtr data);
    [DllImport(CoreFoundation)] static extern void CFRelease(IntPtr cf);
#endif
}
