using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace RevitIntelligentChat.Core.Updates
{
    internal sealed class RevitRelease
    {
        private const string Repo = "mahach666/RevitIntelligentChat";
        private const int MaxSize = 64 * 1024 * 1024;
        internal const string Latest = "https://api.github.com/repos/" + Repo + "/releases/latest";
        public Version Version { get; private set; }
        public string Name { get; private set; }
        public string Url { get; private set; }
        public int Size { get; private set; }
        public string Digest { get; private set; }

        // Custom Release Rxx configurations can carry DisableOptimizations.
        internal static bool IsReleaseBuild(int year, string configuration) =>
            year >= 2020 && year <= 2027 && configuration == $"Release R{year % 100:D2}";

        public static RevitRelease Parse(string json, int year, bool allUsers)
        {
            if (year < 2020 || year > 2027) throw new ArgumentOutOfRangeException(nameof(year));
            var entry = JObject.Parse(json);
            var tag = (string)entry["tag_name"];
            if ((bool?)entry["draft"] != false || (bool?)entry["prerelease"] != false ||
                string.IsNullOrEmpty(tag) || !Version.TryParse(tag.Substring(1), out var version) ||
                version.Build < 0 || version.Revision >= 0 || tag != "v" + version)
                throw new InvalidDataException("Expected a stable release with a vX.Y.Z tag.");
            var name = RevitInstall.PackageName(version, year, allUsers);
            var url = $"https://github.com/{Repo}/releases/download/{tag}/{name}";
            var matches = (entry["assets"] as JArray)?.OfType<JObject>().Where(a =>
                string.Equals((string)a["name"], name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches == null || matches.Count != 1 || (string)matches[0]["state"] != "uploaded" ||
                (string)matches[0]["browser_download_url"] != url)
                throw new InvalidDataException($"Missing or ambiguous installer: {name}.");
            var asset = matches[0];
            var size = (long?)asset["size"] ?? 0;
            var digest = (string)asset["digest"] ?? "";
            if (size <= 0 || size > MaxSize || !Regex.IsMatch(digest, @"\Asha256:[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("Invalid installer size or SHA-256 metadata.");
            return new RevitRelease { Version = version, Name = name, Url = url, Size = (int)size, Digest = digest.Substring(7) };
        }

        internal static bool Allowed(Uri target) =>
            target != null && target.IsAbsoluteUri && target.Scheme == Uri.UriSchemeHttps && target.IsDefaultPort &&
            target.UserInfo.Length == 0 && (target.Host == "github.com" || target.Host == "api.github.com" ||
                target.Host == "release-assets.githubusercontent.com" || target.Host == "objects.githubusercontent.com");

        public static async Task<RevitRelease> CheckAsync(HttpClient client, int year, bool allUsers, CancellationToken token)
        {
            var bytes = await ReadAsync(client, new Uri(Latest), 1024 * 1024, false, token).ConfigureAwait(false);
            return Parse(Encoding.UTF8.GetString(bytes), year, allUsers);
        }

        public async Task<byte[]> DownloadAsync(HttpClient client, CancellationToken token)
        {
            var bytes = await ReadAsync(client, new Uri(Url), Size, true, token).ConfigureAwait(false);
            using (var sha = SHA256.Create())
                if (!string.Equals(BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", ""), Digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The installer SHA-256 does not match the confirmed release.");
            return bytes;
        }

        private static async Task<byte[]> ReadAsync(HttpClient client, Uri target, int limit, bool exact, CancellationToken token)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(exact ? 180 : 15));
                for (int hops = 0; hops <= 3 && Allowed(target); hops++)
                {
                    using (var response = await client.GetAsync(target, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
                    {
                        int code = (int)response.StatusCode;
                        if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308)
                        {
                            var next = response.Headers.Location;
                            if (next == null) break;
                            target = next.IsAbsoluteUri ? next : new Uri(target, next);
                            continue;
                        }
                        response.EnsureSuccessStatusCode();
                        var length = response.Content.Headers.ContentLength;
                        if (length > limit || (exact && length.HasValue && length != limit))
                            throw new InvalidDataException("Unexpected response size.");
                        using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (timeout.Token.Register(input.Dispose))
                        using (var buffer = new MemoryStream())
                        {
                            var chunk = new byte[81920];
                            int count;
                            while ((count = await input.ReadAsync(chunk, 0, chunk.Length, timeout.Token).ConfigureAwait(false)) != 0)
                            {
                                if (buffer.Length + count > limit) throw new InvalidDataException("Response too large.");
                                buffer.Write(chunk, 0, count);
                            }
                            timeout.Token.ThrowIfCancellationRequested();
                            if (exact && buffer.Length != limit) throw new InvalidDataException("Incomplete download.");
                            return buffer.ToArray();
                        }
                    }
                }
                throw new InvalidDataException("Unexpected download redirect.");
            }
        }
    }
}
