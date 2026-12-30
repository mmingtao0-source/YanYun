using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace YanYun
{
    public static class UpdateCheck
    {
        public const string Number = "1.2";
        public const string CurrentTag = "v" + Number;
        private const string Repository = "mmingtao0-source/YanYun";
        private const string Latest = "https://api.github.com/repos/" + Repository + "/releases/latest";

        [DataContract]
        public sealed class Release
        {
            [DataMember(Name = "tag_name")] public string Tag { get; set; }
            [DataMember(Name = "body")] public string Notes { get; set; }
            [DataMember(Name = "draft", IsRequired = true)] public bool Draft { get; set; }
            [DataMember(Name = "prerelease", IsRequired = true)] public bool Prerelease { get; set; }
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
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidDataException("GitHub 请求失败（HTTP " + (int)response.StatusCode + "），请稍后重试。");
                    return ReadRelease(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                }
            }
        }
    }
}
