using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

internal static class InstallerCore
{
    internal const string ReceiptPath = ".defilade-zh-install.json";
    internal const string ConfigPath = "defilade_zh/config.cfg";
    internal const string TranslationPath = TrustedPayload.TranslationFile;
    internal const string Product = "DefiladeDemoZhCN";
    internal const int AppId = 5592220;
    internal const int MaxPackageFiles = 64;
    internal static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private const int MaxBundleBytes = 64 * 1024 * 1024;
    private const int MaxManifestBytes = 64 * 1024;

    private static readonly HashSet<string> AllowedPaths = new HashSet<string>(StringComparer.Ordinal)
    {
        "hid.dll",
        "defilade_zh/VERSION",
        "defilade_zh/NOTICE.txt",
        "defilade_zh/bootstrap.gd",
        ConfigPath,
        "defilade_zh/credit.gd",
        "defilade_zh/font_patch.gd",
        "defilade_zh/font_profile.gd",
        "defilade_zh/licenses_scope.gd",
        "defilade_zh/icudt_godot.dat",
        "defilade_zh/menu_scope.gd",
        "defilade_zh/menu_translation.gd",
        "defilade_zh/tutorial_guard.gd",
        "defilade_zh/messages_zh_CN.json",
        "defilade_zh/messages_zh_TW.json",
        "defilade_zh/patcher.gd",
        "defilade_zh/patterns_zh_CN.json",
        "defilade_zh/patterns_zh_TW.json",
        "defilade_zh/translator.gd",
        "defilade_zh/update.gd",
        "defilade_zh/zh-CN.json",
        "defilade_zh/fonts/NotoSansSC[wght].ttf",
        "defilade_zh/fonts/NotoSansTC[wght].ttf",
        "defilade_zh/licenses/COMPONENT-MIT.txt",
        "defilade_zh/licenses/TRANSLATIONS-CC-BY-4.0.txt",
        "defilade_zh/licenses/ICU-LICENSE.txt",
        "defilade_zh/licenses/OFL-NotoSansSC.txt",
        "defilade_zh/licenses/OFL-NotoSansTC.txt"
    };

    private static readonly string[] RequiredPaths =
    {
        "hid.dll", "defilade_zh/VERSION", "defilade_zh/bootstrap.gd", ConfigPath,
        "defilade_zh/patcher.gd", "defilade_zh/translator.gd"
    };

    private static readonly Regex HashPattern = new Regex(@"\A[0-9a-fA-F]{64}\z", RegexOptions.CultureInvariant);
    private static readonly Regex VersionPattern = new Regex(@"\A[0-9]+\.[0-9]+\.[0-9]+\z", RegexOptions.CultureInvariant);
    private static readonly Regex BuildPattern = new Regex(@"\A[0-9]{1,20}\z", RegexOptions.CultureInvariant);
    private static readonly Regex ModulePath = new Regex(
        @"\Adefilade_zh/(?:[a-z0-9_-]+/)*[a-z0-9_-]+\.(?:gd|json|cfg|dat|txt|ttf|otf)\z", RegexOptions.CultureInvariant);
    private static readonly Regex DeviceName = new Regex(
        @"(?:\A|/)(?:con|prn|aux|nul|com[0-9]|lpt[0-9])(?:\.|/|\z)", RegexOptions.CultureInvariant);

    internal sealed class ReleaseVerificationRequired : IOException
    {
        internal readonly string PackageVersion;
        internal ReleaseVerificationRequired(string version)
            : base("此包包含不同的运行组件或译文规则。请用“检查更新”获取本项目的正式版。")
        {
            PackageVersion = version;
        }
    }

    internal sealed class Fingerprint
    {
        public string path { get; set; }
        public string sha256 { get; set; }
    }

    internal sealed class Manifest
    {
        public int schemaVersion { get; set; }
        public int appId { get; set; }
        public string version { get; set; }
        public string[] testedBuilds { get; set; }
        public Fingerprint[] files { get; set; }
    }

    internal sealed class Receipt
    {
        public string product { get; set; }
        public int schemaVersion { get; set; }
        public string version { get; set; }
        public Fingerprint[] files { get; set; }
    }

    internal sealed class Package
    {
        internal readonly Manifest Manifest;
        internal readonly Dictionary<string, byte[]> Content;
        internal readonly bool FromProjectRelease;

        internal Package(Manifest manifest, Dictionary<string, byte[]> content, bool fromProjectRelease)
        {
            Manifest = manifest;
            Content = content;
            FromProjectRelease = fromProjectRelease;
        }
    }

    internal sealed class Result
    {
        internal readonly string Version;
        internal readonly int Changes;
        internal readonly string[] Preserved;

        internal Result(string version, int changes, string[] preserved)
        {
            Version = version;
            Changes = changes;
            Preserved = preserved;
        }
    }

    internal static Package ReadPackage(string path)
    {
        using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            return ReadPackage(file);
    }

    internal static Package ReadPackage(Stream bundle, bool verifiedProjectRelease = false)
    {
        using (var archive = new ZipArchive(bundle, ZipArchiveMode.Read, true))
        {
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            foreach (var entry in archive.Entries)
            {
                if ((entry.FullName != "payload.json" && !IsPayloadPath(entry.FullName)) || entries.ContainsKey(entry.FullName))
                    throw new InvalidDataException("安装包包含未允许或重复的项目：" + entry.FullName);
                entries.Add(entry.FullName, entry);
            }

            ZipArchiveEntry metadata;
            if (!entries.TryGetValue("payload.json", out metadata))
                throw new InvalidDataException("安装包缺少 payload.json。");

            var manifest = Deserialize<Manifest>(ReadEntry(metadata, MaxManifestBytes));
            if (manifest == null || manifest.schemaVersion != 1 || manifest.appId != AppId ||
                !ValidVersion(manifest.version) ||
                (manifest.testedBuilds != null && manifest.testedBuilds.Any(build => build == null || !BuildPattern.IsMatch(build))))
                throw new InvalidDataException("安装包的版本或游戏标识无效。");

            var files = ValidateFingerprints(manifest.files);
            if (RequiredPaths.Any(required => !files.ContainsKey(required)) || !files.ContainsKey(TranslationPath) || files.Count + 1 != entries.Count)
                throw new InvalidDataException("安装包的文件与清单不一致。");

            long total = 0;
            var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var listed in files)
            {
                ZipArchiveEntry entry;
                if (!entries.TryGetValue(listed.Key, out entry))
                    throw new InvalidDataException("安装包缺少文件：" + listed.Key);
                if (entry.Length > MaxBundleBytes - total)
                    throw new InvalidDataException("安装包解压后超过 64 MB。");

                byte[] bytes = ReadEntry(entry, MaxBundleBytes - (int)total);
                if (!EqualHash(listed.Value, Hash(bytes)))
                    throw new InvalidDataException("文件校验失败：" + listed.Key);
                total += bytes.Length;
                contents.Add(listed.Key, bytes);
            }

            if (!verifiedProjectRelease && (files.Count != TrustedPayload.Files.Count + 1 ||
                TrustedPayload.Files.Any(trusted => !files.ContainsKey(trusted.Key) || !EqualHash(files[trusted.Key], trusted.Value))))
                throw new ReleaseVerificationRequired(manifest.version);
            if (TranslationPath == "defilade_zh/messages_zh_CN.json")
                CatalogUpdate.Verify(contents[TranslationPath], verifiedProjectRelease, manifest.version);
            return new Package(manifest, contents, verifiedProjectRelease);
        }
    }

    internal static string ValidateGameDirectory(string selected)
    {
        if (string.IsNullOrWhiteSpace(selected))
            throw new IOException("请选择游戏目录。");
        var root = Path.GetFullPath(selected);
        if (root.Length > Path.GetPathRoot(root).Length)
            root = root.TrimEnd(Path.DirectorySeparatorChar);
        var rootAttributes = AttributesAt(root);
        if (rootAttributes == null || (rootAttributes.Value & FileAttributes.Directory) == 0 ||
            (rootAttributes.Value & FileAttributes.ReparsePoint) != 0)
            throw new IOException("游戏目录不存在，或指向另一处目录。");

        foreach (var name in new[] { "Defilade.exe", "Defilade.pck" })
            if (AttributesAt(GameFile(root, name)) == null)
                throw new IOException("请选择同时包含 Defilade.exe 和 Defilade.pck 的目录。");
        return root;
    }

    internal static Receipt ReadReceipt(string root)
    {
        string file = GameFile(root, ReceiptPath);
        if (AttributesAt(file) == null)
            return null;

        Receipt receipt;
        using (var stream = File.OpenRead(file))
        {
            if (stream.Length > MaxManifestBytes)
                throw new InvalidDataException("现有安装记录过大。");
            receipt = Deserialize<Receipt>(ReadBounded(stream, MaxManifestBytes));
        }
        if (receipt == null || receipt.product != Product || receipt.schemaVersion != 1 || !ValidVersion(receipt.version))
            throw new InvalidDataException("现有安装记录不属于此安装器。");

        ValidateFingerprints(receipt.files);
        return receipt;
    }

    internal static Result Install(string selected, Package package, Action<int, string> progress)
    {
        if (package == null)
            throw new ArgumentNullException("package");
        return Perform(selected, package, progress);
    }

    internal static Result Uninstall(string selected, Action<int, string> progress)
    {
        return Perform(selected, null, progress);
    }

    private static Result Perform(string selected, Package package, Action<int, string> progress)
    {
        progress(6, "正在检查游戏目录");
        var root = ValidateGameDirectory(selected);
        using (var mutex = new Mutex(false, @"Local\DefiladeDemoZhCN_" + Hash(Utf8.GetBytes(root.ToUpperInvariant()))))
        {
            bool locked;
            try { locked = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { locked = true; }
            if (!locked)
                throw new IOException("另一个安装器窗口正在处理此目录。");
            try
            {
                VerifyGameClosed(root);
                progress(30, "正在确认文件归属");
                FileTransaction.Recover(root);
                string receiptHash = ExistingHash(GameFile(root, ReceiptPath));
                var installed = ReadReceipt(root);
                if (package == null && installed == null)
                    throw new IOException("此目录没有本安装器的安装记录。");
                if (package != null && installed != null && new Version(package.Manifest.version) < new Version(installed.version))
                    throw new IOException("所选安装包低于已安装版本 " + installed.version + "。");

                var previous = installed == null
                    ? new Dictionary<string, string>(StringComparer.Ordinal)
                    : ValidateFingerprints(installed.files);
                var next = package == null
                    ? new Dictionary<string, string>(StringComparer.Ordinal)
                    : ValidateFingerprints(package.Manifest.files);
                if (package != null && !package.FromProjectRelease && NeedsPublishedComponents(installed))
                    throw new IOException("此译表对应的组件与已安装版本不同。请通过“检查更新”获取完整补丁。");
                var preserved = new List<string>();
                var changes = PlanChanges(root, package, previous, next, preserved);
                var receipt = package == null ? null : Serialize(new Receipt
                {
                    product = Product,
                    schemaVersion = 1,
                    version = package.Manifest.version,
                    files = next.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                        .Select(pair => new Fingerprint { path = pair.Key, sha256 = pair.Value }).ToArray()
                });
                AddChange(changes, ReceiptPath, receiptHash, receipt);
                FileTransaction.Apply(root, changes, progress);
                progress(100, "操作完成");
                return new Result(package == null ? null : package.Manifest.version,
                    changes.Count(change => change.Path != ReceiptPath), preserved.ToArray());
            }
            finally { mutex.ReleaseMutex(); }
        }
    }

    private static List<FileTransaction.Change> PlanChanges(string root, Package package, Dictionary<string, string> previous,
        Dictionary<string, string> next, List<string> preserved)
    {
        var changes = new List<FileTransaction.Change>();
        foreach (var path in previous.Keys.Concat(next.Keys).Distinct(StringComparer.Ordinal).OrderBy(path => path, StringComparer.Ordinal).ToArray())
        {
            string current = ExistingHash(GameFile(root, path));
            string oldHash;
            bool owned = previous.TryGetValue(path, out oldHash);
            if (!owned && current != null)
                throw new IOException("目录中已有同名文件，安装已停止：" + path);

            bool shouldInstall = next.ContainsKey(path);
            if (owned && current != null && !EqualHash(current, oldHash))
            {
                if (package == null || path == ConfigPath)
                {
                    preserved.Add(path);
                    if (shouldInstall)
                        next[path] = oldHash;
                    continue;
                }
                throw new IOException("已安装文件已被修改，安装已停止：" + path);
            }
            AddChange(changes, path, current, shouldInstall ? package.Content[path] : null);
        }
        return changes;
    }

    private static void AddChange(List<FileTransaction.Change> changes, string path, string before, byte[] content)
    {
        var after = content == null ? null : Hash(content);
        if (!EqualHash(before, after))
            changes.Add(new FileTransaction.Change(path, before, after, content));
    }

    private static void VerifyGameClosed(string root)
    {
        foreach (var game in System.Diagnostics.Process.GetProcessesByName("Defilade"))
        using (game)
        {
            string executable;
            try { executable = game.MainModule.FileName; }
            catch (System.ComponentModel.Win32Exception) { continue; }
            catch (InvalidOperationException) { continue; }
            if (string.Equals(executable, Path.Combine(root, "Defilade.exe"), StringComparison.OrdinalIgnoreCase))
                throw new IOException("请先关闭所选目录中正在运行的游戏。");
        }
    }

    internal static bool IsManagedPath(string path)
    {
        return path == ReceiptPath || IsPayloadPath(path);
    }

    internal static bool NeedsPublishedComponents(Receipt installed)
    {
        if (installed == null || new Version(installed.version) <= new Version(TrustedPayload.Version))
            return false;
        var previous = ValidateFingerprints(installed.files);
        return previous.Count != TrustedPayload.Files.Count + 1 ||
            TrustedPayload.Files.Any(p => !previous.ContainsKey(p.Key) || !EqualHash(previous[p.Key], p.Value));
    }

    private static bool IsPayloadPath(string path)
    {
        if (path == null || path.Length > 128 || path == "defilade_zh/fonts/custom.ttf")
            return false;
        if (AllowedPaths.Contains(path))
            return true;
        return ModulePath.IsMatch(path) && !DeviceName.IsMatch(path) &&
            !AllowedPaths.Contains(path, StringComparer.OrdinalIgnoreCase);
    }

    internal static string GameFile(string root, string relative)
    {
        var parts = relative.Split('/');
        var file = root;
        for (int i = 0; i < parts.Length; i++)
        {
            file = Path.Combine(file, parts[i]);
            var attributes = AttributesAt(file);
            if (attributes != null && ((attributes.Value & FileAttributes.ReparsePoint) != 0 ||
                ((attributes.Value & FileAttributes.Directory) != 0) == (i == parts.Length - 1)))
                throw new IOException("无法安全使用游戏目录中的路径：" + relative);
        }
        return file;
    }

    internal static string ExistingHash(string path)
    {
        if (AttributesAt(path) == null)
            return null;
        using (var stream = File.OpenRead(path))
        using (var sha = SHA256.Create())
            return Hex(sha.ComputeHash(stream));
    }

    internal static FileAttributes? AttributesAt(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static bool EqualHash(string left, string right)
    {
        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool ValidHash(string hash)
    {
        return hash != null && HashPattern.IsMatch(hash);
    }

    internal static byte[] Serialize<T>(T value)
    {
        return Utf8.GetBytes(new JavaScriptSerializer().Serialize(value));
    }

    internal static T Deserialize<T>(byte[] bytes) where T : class
    {
        try { return new JavaScriptSerializer { MaxJsonLength = MaxManifestBytes, RecursionLimit = 16 }.Deserialize<T>(Utf8.GetString(bytes).TrimStart('\uFEFF')); }
        catch (ArgumentException error) { throw new InvalidDataException("安装清单格式无效。", error); }
        catch (InvalidOperationException error) { throw new InvalidDataException("安装清单格式无效。", error); }
    }

    private static bool ValidVersion(string version)
    {
        Version parsed;
        return version != null && VersionPattern.IsMatch(version) && Version.TryParse(version, out parsed);
    }

    private static Dictionary<string, string> ValidateFingerprints(Fingerprint[] files)
    {
        if (files == null || files.Length == 0 || files.Length > MaxPackageFiles)
            throw new InvalidDataException("清单的文件列表无效。");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (file == null || !IsPayloadPath(file.path) ||
                result.ContainsKey(file.path) || !ValidHash(file.sha256))
                throw new InvalidDataException("清单包含未允许的路径、重复项目或无效的文件校验值。");
            result.Add(file.path, file.sha256);
        }
        return result;
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry, int limit)
    {
        if (entry.Length < 0 || entry.Length > limit)
            throw new InvalidDataException("归档项目超过限制：" + entry.FullName);
        using (var stream = entry.Open())
        {
            byte[] bytes = ReadBounded(stream, (int)entry.Length);
            if (bytes.Length != entry.Length)
                throw new InvalidDataException("归档项目长度不符：" + entry.FullName);
            return bytes;
        }
    }

    private static byte[] ReadBounded(Stream stream, int limit)
    {
        using (var output = new MemoryStream())
        {
            var buffer = new byte[8192];
            int read;
            while ((read = stream.Read(buffer, 0, Math.Min(buffer.Length, limit - (int)output.Length + 1))) > 0)
            {
                if (output.Length + read > limit)
                    throw new InvalidDataException("文件超过大小限制。");
                output.Write(buffer, 0, read);
            }
            return output.ToArray();
        }
    }

    private static string Hash(byte[] bytes)
    {
        using (var sha = SHA256.Create())
            return Hex(sha.ComputeHash(bytes));
    }

    private static string Hex(byte[] bytes)
    {
        return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
    }
}
