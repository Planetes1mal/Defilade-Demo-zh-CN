using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal static class FeedTests
{
    private const string Repo = "example/patches";
    private const string Api = "https://api.github.com/repos/" + Repo + "/releases/latest";
    private const string Storage = "https://release-assets.githubusercontent.com/test/payload.zip";

    private sealed class Fixture : HttpMessageHandler
    {
        internal readonly List<string> Requests = new List<string>();
        private readonly Func<string, HttpResponseMessage> reply;

        internal Fixture(Func<string, HttpResponseMessage> reply)
        {
            this.reply = reply;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Require(request.Method == HttpMethod.Get, "only GET is permitted");
            Require(!string.IsNullOrEmpty(request.Headers.UserAgent.ToString()), "user agent missing");
            var url = request.RequestUri.AbsoluteUri;
            Requests.Add(url);
            return Task.FromResult(reply(url));
        }
    }

    private static void Main(string[] args)
    {
        try { Run(args); }
        catch (Exception error)
        {
            for (var cause = error; cause != null; cause = cause.InnerException)
                Console.Error.WriteLine("{0}: {1}\n{2}", cause.GetType().Name, cause.Message, cause.StackTrace);
            Environment.ExitCode = 1;
        }
    }

    private static void Run(string[] args)
    {
        if (args.Length == 2 && args[0] == "--live")
        {
            using (var feed = new ReleaseFeed())
            {
                var live = feed.CheckAsync(args[1], null).GetAwaiter().GetResult();
                Console.WriteLine("LIVE metadata only: {0}, version {1}", live.Status, live.Version);
            }
            return;
        }

        var packageFile = args[0];
        var bytes = File.ReadAllBytes(packageFile);
        var version = InstallerCore.ReadPackage(packageFile).Manifest.version;
        var tag = "v" + version;
        var digest = Hash(bytes);

        CheckNoRelease();
        CheckMetadata(tag, bytes.LongLength, digest);
        CheckVerifiedDownload(tag, bytes, digest, args[1]);
        CheckCorruptDownload(tag, bytes, digest, args[1]);
        CheckPayloadValidation(bytes, digest);
        CheckComponentUpdate(bytes, version, args[1]);
    }

    private static void CheckNoRelease()
    {
        var fixture = new Fixture(url => Status(HttpStatusCode.NotFound));
        using (var feed = new ReleaseFeed(fixture))
        {
            Require(Check(feed, null, null).Status == ReleaseFeed.CheckStatus.Unconfigured, "default source configured");
            Expect<ArgumentException>(() => Check(feed, "https://github.com/example/patches", null));
            Require(fixture.Requests.Count == 0, "network request for unconfigured or malformed source");
            Require(Check(feed, Repo, null).Status == ReleaseFeed.CheckStatus.NoRelease, "HTTP 404 must report no release");
            Require(string.Join(",", fixture.Requests) == Api, "unexpected 404 request");
        }
        Console.WriteLine("PASS unconfigured, invalid repository, HTTP 404");
    }

    private static void CheckMetadata(string tag, long size, string digest)
    {
        var fixtures = new[]
        {
            new { Tag = "v1.10.1", Installed = "1.9.0", Digest = digest, Asset = true, Status = ReleaseFeed.CheckStatus.UpdateAvailable },
            new { Tag = tag, Installed = "2147483647.0.0", Digest = digest, Asset = true, Status = ReleaseFeed.CheckStatus.UpToDate },
            new { Tag = tag, Installed = tag.Substring(1), Digest = digest, Asset = true, Status = ReleaseFeed.CheckStatus.UpToDate },
            new { Tag = tag, Installed = (string)null, Digest = (string)null, Asset = true, Status = ReleaseFeed.CheckStatus.MissingDigest },
            new { Tag = tag, Installed = (string)null, Digest = digest, Asset = false, Status = ReleaseFeed.CheckStatus.MissingPayload }
        };
        foreach (var info in fixtures)
        {
            var fixture = new Fixture(url => Metadata(info.Tag, size, info.Digest, info.Asset));
            using (var feed = new ReleaseFeed(fixture))
            {
                var result = Check(feed, Repo, info.Installed);
                Require(result.Status == info.Status, "incorrect metadata status for " + info.Status);
                Require(result.Version == info.Tag.Substring(1), "unexpected normalized version");
                if (result.Status != ReleaseFeed.CheckStatus.UpdateAvailable)
                    Expect<InvalidOperationException>(() => feed.DownloadAsync(result).GetAwaiter().GetResult());
                Require(string.Join(",", fixture.Requests) == Api, "metadata check downloaded an asset");
            }
        }

        using (var feed = new ReleaseFeed(new Fixture(url => Metadata("v1.2.3-rc.1", size, digest))))
            Expect<InvalidDataException>(() => Check(feed, Repo, null));
        using (var feed = new ReleaseFeed(new Fixture(url => Metadata(tag, size, digest, true, true))))
            Expect<InvalidDataException>(() => Check(feed, Repo, null));
        using (var feed = new ReleaseFeed(new Fixture(url => Metadata(tag, size, "bad"))))
            Expect<InvalidDataException>(() => Check(feed, Repo, null));
        using (var feed = new ReleaseFeed(new Fixture(url => Metadata(tag, size, digest, true, false, "https://example.com/payload.zip"))))
            Expect<InvalidDataException>(() => Check(feed, Repo, null));
        Console.WriteLine("PASS new, older, equal, missing asset, missing digest, invalid tag, draft, invalid digest and URL");
    }

    private static void CheckVerifiedDownload(string tag, byte[] bytes, string digest, string outputRoot)
    {
        var destination = Path.Combine(outputRoot, "fixture-" + Guid.NewGuid().ToString("N") + ".zip");
        var fixture = new Fixture(url => url == Api ? Metadata(tag, bytes.LongLength, digest) :
            url == DownloadUrl(tag) ? Redirect(Storage) : Payload(bytes));
        try
        {
            using (var feed = new ReleaseFeed(fixture))
            {
                var result = Check(feed, Repo, null);
                Require(!File.Exists(destination) && fixture.Requests.Count == 1, "check side effect");
                var package = feed.DownloadAsync(result, destination).GetAwaiter().GetResult();
                Require(package.Manifest.version == result.Version, "validated package version mismatch");
                Require(Hash(File.ReadAllBytes(destination)) == digest, "saved asset checksum mismatch");
                Require(string.Join(",", fixture.Requests) == Api + "," + DownloadUrl(tag) + "," + Storage,
                    "unexpected download requests");
                Expect<IOException>(() => feed.DownloadAsync(result, destination).GetAwaiter().GetResult());
                Require(Hash(File.ReadAllBytes(destination)) == digest, "existing destination was overwritten");
            }
        }
        finally
        {
            File.Delete(destination);
        }
        Console.WriteLine("PASS explicit download via GitHub CDN, InstallerCore validation and atomic save");
    }

    private static void CheckCorruptDownload(string tag, byte[] bytes, string digest, string outputRoot)
    {
        var corrupted = (byte[])bytes.Clone();
        corrupted[0] ^= 1;
        var destination = Path.Combine(outputRoot, "fixture-" + Guid.NewGuid().ToString("N") + ".zip");
        using (var feed = new ReleaseFeed(new Fixture(url => url == Api ? Metadata(tag, bytes.LongLength, digest) : Payload(corrupted))))
        {
            var result = Check(feed, Repo, null);
            Expect<InvalidDataException>(() => feed.DownloadAsync(result, destination).GetAwaiter().GetResult());
            Require(!File.Exists(destination), "corrupt asset landed on disk");
        }

        var redirect = new Fixture(url => url == Api ? Metadata(tag, bytes.LongLength, digest) : Redirect("https://example.com/payload.zip"));
        using (var feed = new ReleaseFeed(redirect))
        {
            var result = Check(feed, Repo, null);
            Expect<InvalidDataException>(() => feed.DownloadAsync(result).GetAwaiter().GetResult());
            Require(redirect.Requests.Count == 2, "unexpected redirect host was contacted");
        }
        Console.WriteLine("PASS corrupt asset quarantined and off-GitHub redirect rejected");
    }

    private static void CheckPayloadValidation(byte[] bytes, string digest)
    {
        var garbage = new byte[] { 1, 2, 3, 4 };
        using (var feed = new ReleaseFeed(new Fixture(url => url == Api ? Metadata("v1.2.3", garbage.Length, Hash(garbage)) : Payload(garbage))))
        {
            var result = Check(feed, Repo, null);
            Expect<InvalidDataException>(() => feed.DownloadAsync(result).GetAwaiter().GetResult());
        }

        using (var feed = new ReleaseFeed(new Fixture(url => url == Api ? Metadata("v2147483647.0.0", bytes.LongLength, digest) : Payload(bytes))))
        {
            var result = Check(feed, Repo, null);
            Expect<InvalidDataException>(() => feed.DownloadAsync(result).GetAwaiter().GetResult());
        }
        Console.WriteLine("PASS hash-valid invalid archive and tag/archive version mismatch rejected");
    }

    private static ReleaseFeed.CheckResult Check(ReleaseFeed feed, string repo, string installed)
    {
        return feed.CheckAsync(repo, installed).GetAwaiter().GetResult();
    }

    private static void CheckComponentUpdate(byte[] original, string version, string outputRoot)
    {
        var originalPackage = InstallerCore.ReadPackage(new MemoryStream(original));
        string next = (new Version(version).Major + 1) + ".0.0";
        string tag = "v" + next;
        const string note = "defilade_zh/NOTICE.txt";
        const string added = "defilade_zh/labels/medic.json";
        byte[] content = Encoding.UTF8.GetBytes("Component update test.");
        byte[] bytes;
        using (var buffer = new MemoryStream())
        {
            buffer.Write(original, 0, original.Length);
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Update, true))
            {
                var manifest = InstallerCore.Deserialize<InstallerCore.Manifest>(InstallerCore.Serialize(originalPackage.Manifest));
                manifest.version = next;
                var files = new List<InstallerCore.Fingerprint>(manifest.files);
                files.Find(f => f.path == note).sha256 = Hash(content);
                var extra = Encoding.UTF8.GetBytes("{}");
                files.Add(new InstallerCore.Fingerprint { path = added, sha256 = Hash(extra) });
                manifest.files = files.ToArray();
                WriteEntry(zip, note, content);
                WriteEntry(zip, added, extra);
                WriteEntry(zip, "payload.json", InstallerCore.Serialize(manifest));
            }
            bytes = buffer.ToArray();
        }
        string digest = Hash(bytes);
        string project = ReleaseFeed.ProjectRepository;
        string api = "https://api.github.com/repos/" + project + "/releases/";
        string asset = "https://github.com/" + project + "/releases/download/" + tag + "/payload.zip";
        var fixture = new Fixture(url => url == api + "latest" || url == api + "tags/" + tag ?
            Metadata(tag, bytes.Length, digest, url: asset) : url == asset ? Payload(bytes) : Status(HttpStatusCode.NotFound));
        var trial = Directory.CreateDirectory(Path.Combine(outputRoot, Guid.NewGuid().ToString("N")));
        try
        {
            using (var feed = new ReleaseFeed(fixture))
            {
                var release = Check(feed, project, version);
                var updated = feed.DownloadAsync(release).GetAwaiter().GetResult();
                var path = Path.Combine(trial.FullName, "local.zip");
                File.WriteAllBytes(path, bytes);
                Require(feed.OpenLocalAsync(path).GetAwaiter().GetResult().Manifest.version == next, "official ZIP verification failed");
                Require(string.Join(",", fixture.Requests) == api + "latest," + asset + "," + api + "tags/" + tag,
                    "the updater fetched more than the patch or downloaded the local ZIP a second time");

                File.WriteAllBytes(Path.Combine(trial.FullName, "Defilade.exe"), new byte[0]);
                File.WriteAllBytes(Path.Combine(trial.FullName, "Defilade.pck"), new byte[0]);
                InstallerCore.Install(trial.FullName, originalPackage, (n, s) => {});
                File.AppendAllText(Path.Combine(trial.FullName, InstallerCore.ConfigPath), "\n; user preference\n");
                InstallerCore.Install(trial.FullName, updated, (n, s) => {});
                Require(InstallerCore.ReadReceipt(trial.FullName).version == next &&
                    Hash(File.ReadAllBytes(Path.Combine(trial.FullName, note))) == Hash(content) &&
                    File.Exists(Path.Combine(trial.FullName, added)), "component update was not installed");
                InstallerCore.Uninstall(trial.FullName, (n, s) => {});
                Require(!File.Exists(Path.Combine(trial.FullName, added)) &&
                    File.Exists(Path.Combine(trial.FullName, InstallerCore.ConfigPath)), "uninstall or config preservation failed");
                using (var mismatch = new ReleaseFeed(new Fixture(url => Metadata(tag, bytes.Length, Hash(original), url: asset))))
                    Expect<InvalidDataException>(() => mismatch.OpenLocalAsync(path).GetAwaiter().GetResult());
            }
            using (var foreign = new ReleaseFeed(new Fixture(url => url == Api ? Metadata(tag, bytes.Length, digest) : Payload(bytes))))
                Expect<InstallerCore.ReleaseVerificationRequired>(() => foreign.DownloadAsync(Check(foreign, Repo, version)).GetAwaiter().GetResult());
            Require(!InstallerCore.IsManagedPath("Defilade.exe") && !InstallerCore.IsManagedPath("defilade_zh/../Defilade.exe") &&
                !InstallerCore.IsManagedPath("defilade_zh/con.json"), "package paths extend outside the mod");
        }
        finally { trial.Delete(true); }
        Console.WriteLine("PASS same installer updates official components, accepts matching local ZIP, preserves config and rejects other sources");
    }

    private static void WriteEntry(ZipArchive archive, string name, byte[] bytes)
    {
        var existing = archive.GetEntry(name);
        if (existing != null) existing.Delete();
        using (var stream = archive.CreateEntry(name).Open()) stream.Write(bytes, 0, bytes.Length);
    }

    private static string DownloadUrl(string tag)
    {
        return "https://github.com/" + Repo + "/releases/download/" + tag + "/payload.zip";
    }

    private static HttpResponseMessage Metadata(string tag, long size, string digest, bool includeAsset = true,
        bool draft = false, string url = null)
    {
        var metadata = InstallerCore.Serialize(new
        {
            tag_name = tag, draft = draft, prerelease = false,
            assets = includeAsset ? new[]
            {
                new { name = "payload.zip", state = "uploaded", size = size, digest = digest == null ? null : "sha256:" + digest,
                    browser_download_url = url ?? DownloadUrl(tag) }
            } : null
        });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
            Encoding.UTF8.GetString(metadata), Encoding.UTF8, "application/json") };
    }

    private static HttpResponseMessage Payload(byte[] bytes)
    {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    }

    private static HttpResponseMessage Status(HttpStatusCode status)
    {
        return new HttpResponseMessage(status);
    }

    private static HttpResponseMessage Redirect(string url)
    {
        var response = Status(HttpStatusCode.Redirect);
        response.Headers.Location = new Uri(url);
        return response;
    }

    private static string Hash(byte[] bytes)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new Exception("Expected " + typeof(T).Name);
    }
}
