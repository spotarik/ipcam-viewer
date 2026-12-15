# Збірка для Linux (x64 або arm64) з Windows: архів CctvViewer-<версія>-linux-x64.tar.gz з install.sh.
# VLC не вкладається: програма бере системний (sudo apt install vlc тощо), install.sh пропонує його встановити.
# Права на виконання (chmod +x) записуються прямо в архів, тому його можна збирати й у Windows.
param([string]$Rid = 'linux-x64', [switch]$NoBuild)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dotnet = Join-Path $root '.dotnet\dotnet.exe'
$pub = Join-Path $root "dist\linux\publish-$Rid"
$ver = [regex]::Match((Get-Content (Join-Path $root 'src\Updater.cs') -Raw -Encoding UTF8), 'Version = "([^"]+)"').Groups[1].Value
if (-not $ver) { throw 'не знайдено AppInfo.Version у src\Updater.cs' }
$name = "CctvViewer-$ver-$Rid"
$out = Join-Path $root "dist\$name.tar.gz"

if (-not $NoBuild) {
    if (Test-Path $pub) { Remove-Item $pub -Recurse -Force }
    & $dotnet publish (Join-Path $root 'app\CctvViewer.App.csproj') -c Release -r $Rid --self-contained true -o $pub -nologo -v q -p:Version=$ver
    if ($LASTEXITCODE -ne 0) { throw 'publish failed' }
}
if (Get-ChildItem $pub -Recurse -Filter 'cameras.ini') { throw 'cameras.ini у збірці — не пакую' }

# Простий запис tar (ustar) + gzip.
Add-Type -TypeDefinition @"
using System; using System.IO; using System.IO.Compression; using System.Text;
public class TarGz : IDisposable {
    readonly FileStream fs; readonly GZipStream gz; readonly long mtime;
    public TarGz(string path) { fs = File.Create(path); gz = new GZipStream(fs, CompressionLevel.Optimal); mtime = (long)(DateTime.UtcNow - new DateTime(1970,1,1)).TotalSeconds; }
    static void Put(byte[] h, int off, int len, string s) { var b = Encoding.UTF8.GetBytes(s); Array.Copy(b, 0, h, off, Math.Min(b.Length, len)); }
    static void Oct(byte[] h, int off, int len, long v) { Put(h, off, len - 1, Convert.ToString(v, 8).PadLeft(len - 1, '0')); }
    void Header(string name, long size, int mode, char type) {
        var h = new byte[512];
        var nb = Encoding.UTF8.GetBytes(name);
        if (nb.Length > 100) { int cut = name.LastIndexOf('/', Math.Min(name.Length - 1, 154)); Put(h, 345, 155, name.Substring(0, cut)); name = name.Substring(cut + 1); }
        Put(h, 0, 100, name); Oct(h, 100, 8, mode); Oct(h, 108, 8, 0); Oct(h, 116, 8, 0); Oct(h, 124, 12, size); Oct(h, 136, 12, mtime);
        for (int i = 148; i < 156; i++) h[i] = 32;
        h[156] = (byte)type; Put(h, 257, 6, "ustar"); h[262] = 0; Put(h, 263, 2, "00");
        long sum = 0; foreach (var b in h) sum += b; Put(h, 148, 7, Convert.ToString(sum, 8).PadLeft(6, '0') + "\0");
        gz.Write(h, 0, 512);
    }
    public void Dir(string name) { Header(name.TrimEnd('/') + "/", 0, 493, '5'); }
    public void File_(string name, string src, bool exec) {
        var data = File.ReadAllBytes(src);
        Header(name, data.Length, exec ? 493 : 420, '0');
        gz.Write(data, 0, data.Length);
        int pad = (512 - data.Length % 512) % 512; if (pad > 0) gz.Write(new byte[pad], 0, pad);
    }
    public void Dispose() { gz.Write(new byte[1024], 0, 1024); gz.Dispose(); fs.Dispose(); }
}
"@

$lin = Join-Path $root 'installer\linux'
if (Test-Path $out) { Remove-Item $out -Force }
$t = New-Object TarGz $out
try {
    $t.Dir($name)
    $t.File_("$name/install.sh", (Join-Path $lin 'install.sh'), $true)
    $t.File_("$name/uninstall.sh", (Join-Path $lin 'uninstall.sh'), $true)
    $t.File_("$name/cctv-viewer.png", (Join-Path $root 'src\app-preview.png'), $false)
    $t.File_("$name/README.md", (Join-Path $root 'README.md'), $false)
    $t.Dir("$name/app")
    $base = (Resolve-Path $pub).Path.TrimEnd('\')
    Get-ChildItem $pub -Recurse | Sort-Object FullName | ForEach-Object {
        $rel = $_.FullName.Substring($base.Length + 1).Replace('\', '/')
        if ($_.PSIsContainer) { $t.Dir("$name/app/$rel") }
        else {
            # Виконувані: головний файл без розширення і createdump.
            $exec = ($_.Extension -eq '' -or $_.Name -like '*.sh')
            $t.File_("$name/app/$rel", $_.FullName, $exec)
        }
    }
} finally { $t.Dispose() }
"Готово: $out ({0:N1} МБ)" -f ((Get-Item $out).Length / 1MB)