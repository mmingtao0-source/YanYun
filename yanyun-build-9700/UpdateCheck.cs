using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Threading;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace YanYun
{
    public static class UpdateCheck
    {
        // The public version can change independently of the increasing installer tag.
        public const string DisplayVersion = "v1.2.2";
        public const string Number = "1.5.3";
        public const string CurrentTag = "v" + Number;
        private const string Repository = "mmingtao0-source/YanYun";
        private const string Latest = "https://api.github.com/repos/" + Repository + "/releases/latest";

        [DataContract]
        public sealed class Release
        {
            [DataMember(Name = "tag_name")] public string Tag { get; set; }
            [DataMember(Name = "name")] public string Title { get; set; }
            [DataMember(Name = "body")] public string Notes { get; set; }
            [DataMember(Name = "draft", IsRequired = true)] public bool Draft { get; set; }
            [DataMember(Name = "prerelease", IsRequired = true)] public bool Prerelease { get; set; }
            [DataMember(Name = "assets")] public Asset[] Assets { get; set; }

            public string DisplayVersion
            {
                get
                {
                    if (Tag == CurrentTag) return UpdateCheck.DisplayVersion;
                    var match = Regex.Match(Title ?? "", @"^燕云抢购助手 (v[0-9]+(?:\.[0-9]+){1,3})(?:\s|$)");
                    return match.Success ? match.Groups[1].Value : Tag;
                }
            }
        }

        [DataContract]
        public sealed class Asset
        {
            [DataMember(Name = "name")] public string Name { get; set; }
            [DataMember(Name = "size")] public long Size { get; set; }
            [DataMember(Name = "digest")] public string Digest { get; set; }
            [DataMember(Name = "state")] public string State { get; set; }
        }

        private static Version ParseVersion(string tag)
        {
            Version value;
            if (tag == null || !Regex.IsMatch(tag, @"\A[vV]?[0-9]+(\.[0-9]+){1,3}\z") ||
                !Version.TryParse(tag.TrimStart('v', 'V'), out value))
                throw new InvalidDataException("无法识别版本号，请检查正式版标签。");
            return new Version(value.Major, value.Minor, Math.Max(0, value.Build), Math.Max(0, value.Revision));
        }

        public static bool IsNewer(string tag, string current)
        {
            return ParseVersion(tag) > ParseVersion(current);
        }

        public static string ReleasePage(string tag)
        {
            ParseVersion(tag);
            return "https://github.com/" + Repository + "/releases/tag/" + tag;
        }

        private const int Limit = 32 * 1024 * 1024;

        public static Asset Installer(Release release)
        {
            if (release.Draft || release.Prerelease || !IsNewer(release.Tag, CurrentTag))
                throw new InvalidDataException("只能安装更新的正式版。");
            foreach (var asset in release.Assets ?? new Asset[0])
                if (asset != null && asset.Name == "YanYun.exe" && asset.State == "uploaded" &&
                    asset.Size > 0 && asset.Size <= Limit &&
                    Regex.IsMatch(asset.Digest ?? "", @"\Asha256:[0-9a-fA-F]{64}\z")) return asset;
            throw new InvalidDataException("正式版缺少可校验的 YanYun.exe，请联系发布者检查附件。");
        }

        public static void Verify(Asset asset, byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                string digest = "sha256:" + BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
                if (bytes.LongLength != asset.Size || !String.Equals(digest, asset.Digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("下载文件大小或 SHA-256 校验失败。");
            }
        }

        // Construct the URL from the configured repository and validated version only.
        public static async Task<byte[]> DownloadAsync(Release release)
        {
            Asset asset = Installer(release);
            var url = new Uri("https://github.com/" + Repository + "/releases/download/" + release.Tag + "/YanYun.exe");
            using (var client = new HttpClient(new HttpClientHandler {
                SslProtocols = SslProtocols.Tls12, UseCookies = false, AllowAutoRedirect = false }))
            {
                client.Timeout = TimeSpan.FromSeconds(30);
                client.MaxResponseContentBufferSize = Limit;
                client.DefaultRequestHeaders.UserAgent.ParseAdd("YanYun-UpdateCheck");
                for (int i = 0; i < 4; i++)
                using (var response = await client.GetAsync(url).ConfigureAwait(false))
                {
                    if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400)
                    {
                        Uri next = response.Headers.Location;
                        if (next == null || !next.IsAbsoluteUri || next.Scheme != "https" || !next.IsDefaultPort ||
                            (next.Host != "github.com" && next.Host != "release-assets.githubusercontent.com" &&
                             next.Host != "objects.githubusercontent.com")) break;
                        url = next;
                        continue;
                    }
                    response.EnsureSuccessStatusCode();
                    byte[] data = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    Verify(asset, data);
                    return data;
                }
            }
            throw new InvalidDataException("GitHub 附件下载地址无效。");
        }

        private static void Start(string file, string arguments)
        {
            using (var process = Process.Start(new ProcessStartInfo(file, arguments) {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(file) }))
                if (process == null) throw new IOException("无法打开新版助手。");
        }

        // The verified new binary doubles as the installer. No shell or external updater.
        public static void StartInstaller(Release release, byte[] data)
        {
            Verify(Installer(release), data);
            string current = Assembly.GetExecutingAssembly().Location;
            string file = current + "." + Guid.NewGuid().ToString("N") + ".update.exe";
            using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                output.Write(data, 0, data.Length);
            try
            {
                using (var input = File.OpenRead(file))
                {
                    Verify(Installer(release), File.ReadAllBytes(file));
                    var name = AssemblyName.GetAssemblyName(file);
                    if (name.Name != "YanYun" || name.Version != ParseVersion(release.Tag))
                        throw new InvalidDataException("附件程序名称或版本与发布标签不符。");
                    Start(file, "--install-update " + Process.GetCurrentProcess().Id);
                }
            }
            catch { File.Delete(file); throw; }
        }

        // Only a sibling of the original executable can replace it. Neither
        // the release data nor the command line can supply a destination path.
        public static void Install(string parentId)
        {
            string source = Assembly.GetExecutingAssembly().Location;
            Match match = Regex.Match(source, @"\A(.+\.exe)\.([a-f0-9]{32})\.update\.exe\z", RegexOptions.IgnoreCase);
            int pid;
            if (!match.Success || !Int32.TryParse(parentId, out pid) || pid <= 0)
                throw new InvalidDataException("更新启动参数无效。");
            string target = match.Groups[1].Value;
            Process previous = null;
            try { previous = Process.GetProcessById(pid); }
            catch (ArgumentException) { /* Already exited. */ }
            if (previous != null)
            using (previous)
            {
                if (!previous.WaitForExit(15000)) throw new IOException("旧版未退出，请关闭旧版后重试。");
            }
            var old = AssemblyName.GetAssemblyName(target);
            if (old.Name != "YanYun" || old.Version >= ParseVersion(CurrentTag))
                throw new InvalidDataException("原程序与更新版本不匹配。");
            ReplaceAndStart(source, target, () => Start(target, "--updated " + match.Groups[2].Value));
        }

        internal static void ReplaceAndStart(string source, string target, Action start)
        {
            string ready = source + ".tmp", backup = source + ".bak";
            File.Copy(source, ready);
            try
            {
                File.Replace(ready, target, backup);
                try { start(); }
                catch { File.Replace(backup, target, null); throw; }
                File.Delete(backup);
            }
            finally { if (File.Exists(ready)) File.Delete(ready); }
        }

        public static void Cleanup(string id)
        {
            if (!Regex.IsMatch(id, @"\A[a-f0-9]{32}\z")) return;
            string current = Assembly.GetExecutingAssembly().Location;
            string helper = current + "." + id + ".update.exe";
            if (!File.Exists(helper)) return;
            for (int i = 0; i < 20; i++)
            {
                try { File.Delete(helper); return; }
                catch (IOException) { Thread.Sleep(100); }
                catch (UnauthorizedAccessException) { Thread.Sleep(100); }
            }
        }

        public static Release ReadRelease(string json)
        {
            Release release;
            try
            {
                var serializer = new DataContractJsonSerializer(typeof(Release));
                using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                    release = (Release)serializer.ReadObject(stream);
            }
            catch (SerializationException ex)
            {
                throw new InvalidDataException("GitHub 返回的版本信息不完整，请稍后重试。", ex);
            }
            if (release == null || release.Draft || release.Prerelease)
                throw new InvalidDataException("未找到正式发布的版本。");
            ParseVersion(release.Tag);
            return release;
        }

        public static async Task<Release> LatestAsync()
        {
            using (var client = new HttpClient(new HttpClientHandler {
                SslProtocols = SslProtocols.Tls12, UseCookies = false, AllowAutoRedirect = false }))
            {
                client.Timeout = TimeSpan.FromSeconds(10);
                client.MaxResponseContentBufferSize = 1024 * 1024;
                client.DefaultRequestHeaders.UserAgent.ParseAdd("YanYun-UpdateCheck");
                client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                using (var response = await client.GetAsync(Latest).ConfigureAwait(false))
                {
                    if (response.StatusCode == HttpStatusCode.NotFound)
                        throw new InvalidDataException("暂未找到公开正式版，请确认仓库已公开并发布了 Release。");
                    if (response.StatusCode == HttpStatusCode.Forbidden)
                        throw new InvalidDataException("GitHub 暂时限制了访问，请稍后再检查更新。");
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidDataException("GitHub 请求失败（HTTP " + (int)response.StatusCode + "），请稍后重试。");
                    return ReadRelease(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                }
            }
        }
    }
}
