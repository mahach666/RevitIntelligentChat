using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RevitIntelligentChat.Core.Updates;
using Xunit;

namespace RevitIntelligentChat.Core.Tests
{
    public class RevitReleaseTests
    {
        [Fact]
        public void Profile_reports_the_loaded_assembly_version()
        {
            var expected = typeof(RevitIntelligentChat.Core.Revit.RevitProfile).Assembly.GetName().Version.ToString(3);
            Assert.Equal(expected, RevitIntelligentChat.Core.Revit.RevitProfile.Create().Version);
        }

        [Theory]
        [InlineData(2020, "Release R20", true)]
        [InlineData(2027, "Release R27", true)]
        [InlineData(2022, "Release R25", false)]
        [InlineData(2022, "Debug R22", false)]
        [InlineData(2022, null, false)]
        [InlineData(2028, "Release R28", false)]
        public void Only_matching_release_builds_can_update(int year, string configuration, bool expected) =>
            Assert.Equal(expected, RevitRelease.IsReleaseBuild(year, configuration));

        private const string Hash = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        private static JObject Asset(int year)
        {
            string name = $"RevitIntelligentChat-0.5.0-R{year % 100}.msi";
            return new JObject
            {
                ["name"] = name, ["size"] = 3, ["state"] = "uploaded", ["digest"] = "sha256:" + Hash,
                ["browser_download_url"] = "https://github.com/mahach666/RevitIntelligentChat/releases/download/v0.5.0/" + name
            };
        }

        private static JObject Metadata() => new JObject
        {
            ["tag_name"] = "v0.5.0", ["draft"] = false, ["prerelease"] = false,
            ["assets"] = new JArray(Enumerable.Range(2020, 8).Select(Asset))
        };

        [Fact]
        public void Selects_only_the_current_year()
        {
            foreach (var year in Enumerable.Range(2020, 8))
            {
                var release = RevitRelease.Parse(Metadata().ToString(), year);
                Assert.Equal((string)Asset(year)["name"], release.Name);
                Assert.Equal(new Version(0, 5, 0), release.Version);
            }
            Assert.Throws<ArgumentOutOfRangeException>(() => RevitRelease.Parse("{}", 2028));
        }

        [Theory]
        [InlineData("draft")]
        [InlineData("prerelease")]
        [InlineData("duplicate")]
        [InlineData("wrongYear")]
        [InlineData("badUrl")]
        [InlineData("noDigest")]
        [InlineData("incomplete")]
        [InlineData("oversized")]
        [InlineData("unstable")]
        public void Rejects_invalid_metadata(string problem)
        {
            var json = Metadata();
            var files = (JArray)json["assets"];
            switch (problem)
            {
                case "duplicate": files.Add(Asset(2022)); break;
                case "wrongYear": files.RemoveAt(2); break;
                case "noDigest": files[2]["digest"] = null; break;
                case "incomplete": files[2]["state"] = "new"; break;
                case "badUrl": files[2]["browser_download_url"] = Asset(2024)["browser_download_url"]; break;
                case "oversized": files[2]["size"] = int.MaxValue; break;
                case "unstable": json["tag_name"] = "v0.5.0-rc"; break;
                default: json[problem] = true; break;
            }
            Assert.Throws<InvalidDataException>(() => RevitRelease.Parse(json.ToString(), 2022));
        }

        [Theory]
        [InlineData("http://github.com/path")]
        [InlineData("https://github.com.invalid/path")]
        [InlineData("https://github.com:8443/path")]
        [InlineData("https://user@github.com/path")]
        public async Task Rejects_untrusted_redirect_without_a_request(string url)
        {
            var handler = new Handler { Redirect = new Uri(url) };
            using var client = new HttpClient(handler);
            await Assert.ThrowsAsync<InvalidDataException>(() => RevitRelease.CheckAsync(client, 2022, default));
            Assert.Equal(1, handler.Requests);
        }

        [Fact]
        public async Task Verifies_the_download_and_rejects_a_substitution_or_truncation()
        {
            var handler = new Handler();
            using var client = new HttpClient(handler);
            var release = await RevitRelease.CheckAsync(client, 2022, default);
            Assert.Equal(System.Text.Encoding.UTF8.GetBytes("abc"), await release.DownloadAsync(client, default));
            foreach (var data in new[] { "ab", "abd", "abcd" })
            {
                handler.Data = data;
                await Assert.ThrowsAsync<InvalidDataException>(() => release.DownloadAsync(client, default));
            }
        }

        private sealed class Handler : HttpMessageHandler
        {
            public int Requests;
            public Uri Redirect;
            public string Data = "abc";
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                Requests++;
                if (Redirect != null)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = Redirect } });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StringContent(request.RequestUri.AbsoluteUri == RevitRelease.Latest ? Metadata().ToString() : Data) });
            }
        }
    }
}
