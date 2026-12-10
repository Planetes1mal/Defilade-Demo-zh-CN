using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

internal static class FileTransaction
{
    private const string TransactionName = ".defilade-zh-transaction";
    private const string JournalName = "journal.json";
    private const string CommittedName = "committed";
    private static readonly Regex StageFileName = new Regex(@"\A[0-9]{1,3}\.(before|after|swap)\z", RegexOptions.CultureInvariant);

    internal sealed class Change
    {
        internal readonly string Path;
        internal readonly string Before;
        internal readonly string After;
        internal readonly byte[] Content;

        internal Change(string path, string before, string after, byte[] content)
        {
            Path = path;
            Before = before;
            After = after;
            Content = content;
        }
    }

    internal sealed class Entry
    {
        public string path { get; set; }
        public string before { get; set; }
        public string after { get; set; }
    }

    internal sealed class Journal
    {
        public string product { get; set; }
        public int schemaVersion { get; set; }
        public Entry[] changes { get; set; }
    }

    internal static void Apply(string root, List<Change> changes, Action<int, string> progress)
    {
        if (changes.Count == 0)
            return;
        var stage = Path.Combine(root, ".defilade-zh-stage-" + Guid.NewGuid().ToString("N"));
        var transaction = Path.Combine(root, TransactionName);
        Directory.CreateDirectory(stage);
        try
        {
            var entries = changes.Select(change => new Entry
            {
                path = change.Path,
                before = change.Before,
                after = change.After
            }).ToArray();
            for (int i = 0; i < changes.Count; i++)
            {
                var change = changes[i];
                var target = InstallerCore.GameFile(root, change.Path);
                CheckCurrent(target, change.Path, change.Before);
                if (change.Before != null)
                    CopyNew(target, StagePath(stage, i, "before"));
                if (change.After != null)
                    WriteNew(StagePath(stage, i, "after"), change.Content);
                progress(36 + 23 * (i + 1) / changes.Count, "正在准备文件");
            }
            WriteNew(Path.Combine(stage, JournalName), InstallerCore.Serialize(new Journal
            {
                product = InstallerCore.Product,
                schemaVersion = 1,
                changes = entries
            }));
            Directory.Move(stage, transaction);
        }
        catch
        {
            CleanStage(stage);
            throw;
        }

        try
        {
            for (int i = 0; i < changes.Count; i++)
            {
                var change = changes[i];
                string target = InstallerCore.GameFile(root, change.Path);
                CheckCurrent(target, change.Path, change.Before);
                SetTarget(transaction, i, target, change.Before, change.After, "after");
                progress(60 + 36 * (i + 1) / changes.Count,
                    change.Path == InstallerCore.ReceiptPath ? "正在保存安装记录" : "正在应用文件");
            }
            WriteNew(Path.Combine(transaction, CommittedName), InstallerCore.Utf8.GetBytes(InstallerCore.Product));
        }
        catch (Exception error)
        {
            try { Recover(root); }
            catch (Exception recoveryError)
            {
                throw new IOException("操作中断，自动恢复未完成。请保留游戏目录中的 " + TransactionName +
                    "。恢复提示：" + recoveryError.Message, error);
            }
            throw new IOException("操作中断，已恢复到操作前的文件状态。" + Environment.NewLine + error.Message, error);
        }
        DetachAndClean(root, transaction);
    }

    internal static void Recover(string root)
    {
        string transaction = Path.Combine(root, TransactionName);
        var attributes = InstallerCore.AttributesAt(transaction);
        if (attributes == null)
            return;
        if ((attributes.Value & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new IOException("游戏目录已有同名恢复路径：" + TransactionName);

        ValidateStageFiles(transaction);
        string journalPath = Path.Combine(transaction, JournalName);
        if (InstallerCore.AttributesAt(journalPath) == null || new FileInfo(journalPath).Length > 65536)
            throw new IOException("现有恢复目录内没有完整的安装记录。");
        var journal = InstallerCore.Deserialize<Journal>(File.ReadAllBytes(journalPath));
        if (journal == null || journal.product != InstallerCore.Product || journal.schemaVersion != 1 ||
            journal.changes == null || journal.changes.Length == 0 || journal.changes.Length > 2 * InstallerCore.MaxPackageFiles + 1 ||
            journal.changes.Any(entry => entry == null || !InstallerCore.IsManagedPath(entry.path) ||
                (entry.before != null && !InstallerCore.ValidHash(entry.before)) ||
                (entry.after != null && !InstallerCore.ValidHash(entry.after)) || InstallerCore.EqualHash(entry.before, entry.after)) ||
            journal.changes.Select(entry => entry.path).Distinct(StringComparer.Ordinal).Count() != journal.changes.Length)
            throw new IOException("现有恢复目录不属于此安装器。");

        var commitPath = Path.Combine(transaction, CommittedName);
        bool committed = InstallerCore.AttributesAt(commitPath) != null &&
            new FileInfo(commitPath).Length == InstallerCore.Product.Length &&
            File.ReadAllText(commitPath, InstallerCore.Utf8) == InstallerCore.Product;
        if (!committed)
        {
            for (int i = journal.changes.Length - 1; i >= 0; i--)
            {
                var entry = journal.changes[i];
                var target = InstallerCore.GameFile(root, entry.path);
                var current = InstallerCore.ExistingHash(target);
                if (InstallerCore.EqualHash(current, entry.before))
                    continue;
                if (!InstallerCore.EqualHash(current, entry.after))
                    throw new IOException("恢复时发现文件已由其他程序修改：" + entry.path);
                SetTarget(transaction, i, target, entry.after, entry.before, "before");
            }
        }
        DetachAndClean(root, transaction);
    }

    private static void SetTarget(string stage, int index, string target, string currentHash, string desiredHash, string phase)
    {
        if (desiredHash == null)
        {
            File.Delete(target);
            return;
        }
        var source = StagePath(stage, index, phase);
        if (!InstallerCore.EqualHash(InstallerCore.ExistingHash(source), desiredHash))
            throw new IOException("暂存文件校验失败：" + Path.GetFileName(target));

        var replaceFile = StagePath(stage, index, "swap");
        File.Delete(replaceFile);
        CopyNew(source, replaceFile);
        Directory.CreateDirectory(Path.GetDirectoryName(target));
        if (currentHash == null)
            File.Move(replaceFile, target);
        else
            File.Replace(replaceFile, target, null);
    }

    private static void CheckCurrent(string target, string relative, string expected)
    {
        if (!InstallerCore.EqualHash(InstallerCore.ExistingHash(target), expected))
            throw new IOException("操作期间文件被修改：" + relative);
    }

    private static string StagePath(string directory, int index, string role)
    {
        return Path.Combine(directory, index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "." + role);
    }

    private static void CopyNew(string source, string destination)
    {
        using (var input = File.OpenRead(source))
        using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            input.CopyTo(output);
            output.Flush(true);
        }
    }

    private static void WriteNew(string destination, byte[] bytes)
    {
        using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            output.Write(bytes, 0, bytes.Length);
            output.Flush(true);
        }
    }

    private static void ValidateStageFiles(string directory)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            string name = Path.GetFileName(path);
            var attributes = File.GetAttributes(path);
            if ((name != JournalName && name != CommittedName && !StageFileName.IsMatch(name)) ||
                (attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new IOException("恢复目录包含不属于安装器的项目：" + name);
        }
    }

    private static void CleanStage(string directory)
    {
        if (!Directory.Exists(directory))
            return;
        ValidateStageFiles(directory);
        foreach (var path in Directory.EnumerateFiles(directory)
            .Where(path => Path.GetFileName(path) != JournalName && Path.GetFileName(path) != CommittedName))
            File.Delete(path);
        File.Delete(Path.Combine(directory, JournalName));
        File.Delete(Path.Combine(directory, CommittedName));
        Directory.Delete(directory);
    }

    private static void DetachAndClean(string root, string transaction)
    {
        string finished = Path.Combine(root, ".defilade-zh-stage-" + Guid.NewGuid().ToString("N"));
        Directory.Move(transaction, finished);
        CleanStage(finished);
    }
}
