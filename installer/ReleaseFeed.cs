using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class ReleaseFeed : IDisposable
{
    internal const string ProjectRepository = "Planetes1mal/Defilade-Demo-zh-CN";
    private const int MaxReleaseBytes = 1024 * 1024;
    private const int MaxPayloadBytes = 64 * 1024 * 1024;
    private const string AssetName = "payload.zip";
    private const string GitHubMediaType = "application/vnd.github+json";
    private const string BinaryMediaType = "application/octet-stream";

    private static readonly Regex RepositoryPattern = new Regex(
        @"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}\z", RegexOptions.CultureInvariant);
    private static readonly Regex VersionPattern = new Regex(
        @"\A(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\z", RegexOptions.CultureInvariant);

    private readonly HttpClient http;

    internal enum CheckStatus
    {
        Unconfigured,
        NoRelease,
        UpToDate,
        MissingPayload,
        MissingDigest,
        UpdateAvailable
    }

    internal sealed class CheckResult
    {
        internal readonly CheckStatus Status;
        internal readonly string Version;
        internal readonly string Message;
        internal readonly long Size;
        internal readonly Uri DownloadUrl;
        internal readonly string Sha256;
        internal readonly bool FromProject;

        internal CheckResult(CheckStatus status, string version, string message, long size = 0,
            Uri downloadUrl = null, string sha256 = null, bool fromProject = false)
        {
            Status = status;
            Version = version;
            Message = message;
            Size = size;
            DownloadUrl = downloadUrl;
            Sha256 = sha256;
            FromProject = fromProject;
        }
    }

    private sealed class GitHubRelease
    {
        public string tag_name { get; set; }
        public bool? draft { get; set; }
        public bool? prerelease { get; set; }
        public Asset[] assets { get; set; }
    }

    private sealed class Asset
    {
        public string name { get; set; }
        public string state { get; set; }
        public long size { get; set; }
        public string digest { get; set; }
        public string browser_download_url { get; set; }
    }

    internal ReleaseFeed() : this(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        SslProtocols = SslProtocols.Tls12
    }) { }

    internal ReleaseFeed(HttpMessageHandler handler)
    {
        http = new HttpClient(handler);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DefiladeDemoZhCN-Installer");
    }

    public void Dispose()
    {
        http.Dispose();
    }

    internal async Task<CheckResult> CheckAsync(string repository, string installedVersion)
    {
        if (string.IsNullOrWhiteSpace(repository))
            return new CheckResult(CheckStatus.Unconfigured, null, "尚未设置 GitHub 发布仓库。");

        repository = repository.Trim();
        var name = repository.Substring(repository.LastIndexOf('/') + 1);
        if (!RepositoryPattern.IsMatch(repository) || name == "." || name == ".." ||
            name.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请输入 GitHub 仓库名称，格式为 owner/repo。");

        Version installed = null;
        if (!string.IsNullOrEmpty(installedVersion) && !TryParseVersion(installedVersion, out installed))
            throw new ArgumentException("已安装版本不是有效的三段式版本号。");

        return await FetchReleaseAsync(repository, "latest", installed).ConfigureAwait(false);
    }

    internal async Task<CheckResult> ProjectVersionAsync(string version)
    {
        Version parsed;
        if (!TryParseVersion(version, out parsed))
            throw new InvalidDataException("补丁版本号无效。");
        var release = await FetchReleaseAsync(ProjectRepository, "tags/v" + version, null).ConfigureAwait(false);
        if (release.Status != CheckStatus.UpdateAvailable || release.Version != version)
            throw new InvalidDataException("项目发行页中找不到可校验的 v" + version + " 补丁包。");
        return release;
    }

    private async Task<CheckResult> FetchReleaseAsync(string repository, string endpoint, Version installed)
    {
        var url = new Uri("https://api.github.com/repos/" + repository + "/releases/" + endpoint);
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        using (var response = await GetAsync(url, GitHubMediaType, timeout.Token).ConfigureAwait(false))
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new CheckResult(CheckStatus.NoRelease, null, "找不到此仓库的公开正式发行版。");

            RequireSuccess(response);
            var bytes = await ReadContentsAsync(response.Content, MaxReleaseBytes, timeout.Token).ConfigureAwait(false);
            return ReadRelease(bytes, repository, installed);
        }
    }

    internal async Task<InstallerCore.Package> DownloadAsync(CheckResult release, string destinationPath = null)
    {
        if (release == null || release.Status != CheckStatus.UpdateAvailable)
            throw new InvalidOperationException("没有可下载的已校验更新。");

        byte[] bytes;
        using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3)))
        using (var response = await GetAssetAsync(release.DownloadUrl, timeout.Token).ConfigureAwait(false))
        {
            RequireSuccess(response);
            bytes = await ReadContentsAsync(response.Content, (int)release.Size, timeout.Token).ConfigureAwait(false);
        }

        InstallerCore.Package package;
        using (var archive = new MemoryStream(bytes, false))
            package = ReadVerifiedAsset(archive, release);
        if (destinationPath != null)
            SaveNewFile(destinationPath, bytes);
        return package;
    }

    internal async Task<InstallerCore.Package> OpenLocalAsync(string path, bool needsPublishedComponents = false)
    {
        using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (file.Length > MaxPayloadBytes)
                throw new InvalidDataException("补丁包超过 64 MB。");
            string version;
            try
            {
                var package = InstallerCore.ReadPackage(file);
                if (!needsPublishedComponents)
                    return package;
                version = package.Manifest.version;
            }
            catch (InstallerCore.ReleaseVerificationRequired needs) { version = needs.PackageVersion; }
            var release = await ProjectVersionAsync(version).ConfigureAwait(false);
            file.Position = 0;
            return ReadVerifiedAsset(file, release);
        }
    }

    private static InstallerCore.Package ReadVerifiedAsset(Stream archive, CheckResult release)
    {
        if (archive.Length != release.Size)
            throw new InvalidDataException("补丁包大小与 GitHub 发布信息不一致。");
        using (var sha256 = SHA256.Create())
        {
            var actual = BitConverter.ToString(sha256.ComputeHash(archive)).Replace("-", "");
            if (!InstallerCore.EqualHash(actual, release.Sha256))
                throw new InvalidDataException("下载文件的 SHA-256 与 GitHub 发布信息不一致。");
        }

        archive.Position = 0;
        var package = InstallerCore.ReadPackage(archive, verifiedProjectRelease: release.FromProject);
        if (package.Manifest.version != release.Version)
            throw new InvalidDataException("安装包版本与 GitHub 发布标签不一致。");

        return package;
    }

    private static CheckResult ReadRelease(byte[] bytes, string repository, Version installed)
    {
        GitHubRelease release;
        try
        {
            release = new JavaScriptSerializer { MaxJsonLength = MaxReleaseBytes, RecursionLimit = 16 }
                .Deserialize<GitHubRelease>(InstallerCore.Utf8.GetString(bytes));
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("GitHub 发布信息的 JSON 格式无效。", error);
        }

        if (release == null || release.draft != false || release.prerelease != false || release.tag_name == null)
            throw new InvalidDataException("GitHub 返回的内容不是公开正式发行版。");

        var versionText = release.tag_name.StartsWith("v", StringComparison.Ordinal)
            ? release.tag_name.Substring(1) : release.tag_name;
        Version latest;
        if (!TryParseVersion(versionText, out latest))
            throw new InvalidDataException("GitHub 的正式发布标签必须使用 v1.2.3 或 1.2.3 格式。");
        if (installed != null && latest.CompareTo(installed) <= 0)
            return new CheckResult(CheckStatus.UpToDate, versionText, "已安装版本不低于 GitHub 上的正式版本 " + versionText + "。");

        var matches = Array.FindAll(release.assets ?? new Asset[0], asset => asset != null && asset.name == AssetName);
        if (matches.Length == 0)
            return new CheckResult(CheckStatus.MissingPayload, versionText, "此发行版未提供 payload.zip。");
        if (matches.Length > 1)
            throw new InvalidDataException("此发行版包含多个名为 payload.zip 的附件。");

        var assetInfo = matches[0];
        Uri downloadUrl;
        var expectedPath = "/" + repository + "/releases/download/" + release.tag_name + "/" + AssetName;
        if (assetInfo.state != "uploaded" || assetInfo.size <= 0 || assetInfo.size > MaxPayloadBytes ||
            !Uri.TryCreate(assetInfo.browser_download_url, UriKind.Absolute, out downloadUrl) ||
            !IsDownloadHost(downloadUrl) || downloadUrl.Host != "github.com" ||
            downloadUrl.Query.Length != 0 || !downloadUrl.AbsolutePath.Equals(expectedPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("GitHub 返回的 payload.zip 路径、状态或大小无效。");

        if (string.IsNullOrWhiteSpace(assetInfo.digest))
            return new CheckResult(CheckStatus.MissingDigest, versionText, "GitHub 未提供 SHA-256，无法应用此更新。", assetInfo.size);

        const string hashPrefix = "sha256:";
        if (!assetInfo.digest.StartsWith(hashPrefix, StringComparison.Ordinal) ||
            !InstallerCore.ValidHash(assetInfo.digest.Substring(hashPrefix.Length)))
            throw new InvalidDataException("GitHub 提供的 SHA-256 格式无效。");

        return new CheckResult(CheckStatus.UpdateAvailable, versionText, "发现汉化更新 " + versionText + "。",
            assetInfo.size, downloadUrl, assetInfo.digest.Substring(hashPrefix.Length),
            string.Equals(repository, ProjectRepository, StringComparison.OrdinalIgnoreCase));
    }

    private static bool TryParseVersion(string value, out Version version)
    {
        version = null;
        return VersionPattern.IsMatch(value) && Version.TryParse(value, out version);
    }

    private async Task<HttpResponseMessage> GetAssetAsync(Uri url, CancellationToken cancellation)
    {
        for (int redirects = 0; redirects < 4; redirects++)
        {
            if (!IsDownloadHost(url))
                break;
            var response = await GetAsync(url, BinaryMediaType, cancellation).ConfigureAwait(false);
            var code = (int)response.StatusCode;
            if (code != 301 && code != 302 && code != 303 && code != 307 && code != 308)
                return response;

            using (response)
            {
                var location = response.Headers.Location;
                Uri next;
                if (location == null || !Uri.TryCreate(url, location, out next))
                    break;
                url = next;
            }
        }
        throw new InvalidDataException("GitHub 资产下载地址的跳转无效。");
    }

    private async Task<HttpResponseMessage> GetAsync(Uri url, string mediaType, CancellationToken cancellation)
    {
        using (var request = new HttpRequestMessage(HttpMethod.Get, url))
        {
            request.Headers.Accept.ParseAdd(mediaType);
            if (mediaType == GitHubMediaType)
                request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        }
    }

    private static bool IsDownloadHost(Uri url)
    {
        return url != null && url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort &&
            url.UserInfo.Length == 0 && url.Fragment.Length == 0 &&
            (url.Host == "github.com" || url.Host == "release-assets.githubusercontent.com" ||
                url.Host == "objects.githubusercontent.com" || url.Host == "github-releases.githubusercontent.com");
    }

    private static void RequireSuccess(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.OK)
            throw new IOException("GitHub 请求失败，HTTP " + (int)response.StatusCode + "。");
    }

    private static async Task<byte[]> ReadContentsAsync(HttpContent content, int limit, CancellationToken cancellation)
    {
        if (content == null || content.Headers.ContentLength > limit)
            throw new InvalidDataException("GitHub 返回的内容为空或超出大小限制。");

        using (var input = await content.ReadAsStreamAsync().ConfigureAwait(false))
        using (var output = new MemoryStream((int)content.Headers.ContentLength.GetValueOrDefault()))
        {
            var buffer = new byte[64 * 1024];
            int count;
            while ((count = await input.ReadAsync(buffer, 0, buffer.Length, cancellation).ConfigureAwait(false)) != 0)
            {
                if (output.Length + count > limit)
                    throw new InvalidDataException("GitHub 返回的内容超出大小限制。");
                output.Write(buffer, 0, count);
            }
            return output.ToArray();
        }
    }

    private static void SaveNewFile(string destinationPath, byte[] bytes)
    {
        var destination = Path.GetFullPath(destinationPath);
        var temporary = Path.Combine(Path.GetDirectoryName(destination), ".payload-" + Guid.NewGuid().ToString("N") + ".part");
        bool created = false;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                output.Write(bytes, 0, bytes.Length);
                output.Flush(true);
            }
            File.Move(temporary, destination);
            created = false;
        }
        finally
        {
            if (created)
                File.Delete(temporary);
        }
    }
}
