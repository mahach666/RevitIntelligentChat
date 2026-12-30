using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using Xunit;

namespace RevitIntelligentChat.Core.Tests
{
    public sealed class FamilyDefinitionTests
    {
        private sealed class FakeGateway : IRevitGateway
        {
            public int DocumentChanges => 0;
            public readonly List<string> PrepareCalls = new List<string>();
            public readonly List<JObject> PrepareArguments = new List<JObject>();

            public Task<RevitReadResult> ReadAsync(string tool, JObject arguments, CancellationToken cancellation) =>
                Task.FromResult(RevitReadResult.FromJson(new JObject { ["tool"] = tool }));

            public Task<RevitWritePlan> PrepareWriteAsync(string tool, JObject arguments, CancellationToken cancellation)
            {
                PrepareCalls.Add(tool);
                PrepareArguments.Add((JObject)arguments.DeepClone());
                return Task.FromResult(new RevitWritePlan { Title = "Change: " + tool, Lines = new[] { "Line" }, Payload = new JObject { ["tool"] = tool } });
            }

            public Task<JObject> ApplyWriteAsync(string tool, RevitWritePlan plan, CancellationToken cancellation) =>
                Task.FromResult(new JObject { ["applied"] = true, ["tool"] = tool });
        }

        private sealed class ApprovedConfirmations : IConfirmationService
        {
            public Task<ConfirmationDecision> RequestAsync(ConfirmationRequest request, TimeSpan timeout, CancellationToken cancellation) =>
                Task.FromResult(ConfirmationDecision.Approved);
        }

        private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
        private static JObject Fixture(string name) => JObject.Parse(File.ReadAllText(FixturePath(name)));

        private static (RevitTools Tools, FakeGateway Gateway, FolderPolicy Policy) CreateWithFolder(string folder)
        {
            var gateway = new FakeGateway();
            var policy = new FolderPolicy(new[] { new FolderGrant { Path = folder, Write = true } });
            var tools = new RevitTools(gateway, new ApprovedConfirmations(), new WriteModeSwitch(WriteMode.ReadWrite), null, null, null, () => policy);
            return (tools, gateway, policy);
        }

        [Fact]
        public void TemplateCatalog_MapsCategoryPlacementAndGenericFallbacks()
        {
            Assert.True(RevitFamilyTemplateCatalog.Count >= 50);
            string relative;
            Assert.True(RevitFamilyTemplateCatalog.TryGetExact(-2000023, "OneLevelBasedHosted", out relative));
            Assert.Equal(@"Metric Door.rft", relative);
            Assert.False(relative.StartsWith("English", StringComparison.OrdinalIgnoreCase));
            Assert.True(RevitFamilyTemplateCatalog.TryGetExact(-2000151, "WorkPlaneBased", out relative));
            Assert.Equal(@"Metric Generic Model face based.rft", relative);
            Assert.Contains(@"Metric Generic Model face based.rft", RevitFamilyTemplateCatalog.GetSameCategory(-2000151));
            // BuiltInCategory ids: -2005021 Planting Tags, -2001269 Property Line Segment Tags, -2001267 Property Line Tags.
            Assert.True(RevitFamilyTemplateCatalog.TryGetExact(RevitFamilyTemplateCatalog.PlantingTagsCategoryId, "ViewBased", out relative));
            Assert.Equal(@"Annotations\Metric Generic Tag.rft", relative);
            Assert.True(RevitFamilyTemplateCatalog.TryGetExact(RevitFamilyTemplateCatalog.SitePropertyLineSegmentTagsCategoryId, "ViewBased", out relative));
            Assert.Equal(@"Annotations\Metric Generic Tag.rft", relative);
            Assert.True(RevitFamilyTemplateCatalog.TryGetExact(RevitFamilyTemplateCatalog.SitePropertyTagsCategoryId, "ViewBased", out relative));
            Assert.Equal(@"Annotations\Metric Generic Tag.rft", relative);
            Assert.True(RevitFamilyTemplateCatalog.IsTagFallbackCategory(RevitFamilyTemplateCatalog.PlantingTagsCategoryId));
            Assert.True(RevitFamilyTemplateCatalog.IsTagFallbackCategory(RevitFamilyTemplateCatalog.SitePropertyLineSegmentTagsCategoryId));
            Assert.True(RevitFamilyTemplateCatalog.IsTagFallbackCategory(RevitFamilyTemplateCatalog.SitePropertyTagsCategoryId));
            Assert.False(RevitFamilyTemplateCatalog.IsTagFallbackCategory(-2000023));
            Assert.Equal(@"Annotations\Metric Generic Annotation.rft", RevitFamilyTemplateCatalog.GetGenericForPlacement("ViewBased"));
            Assert.Equal(@"Metric Generic Model line based.rft", RevitFamilyTemplateCatalog.GetGenericForPlacement("CurveBasedDetail"));
            Assert.Equal(@"Metric Generic Model.rft", RevitFamilyTemplateCatalog.GetGenericForPlacement("UnknownPlacement"));
            Assert.All(RevitFamilyTemplateCatalog.GetSameCategory(-2000151), p => Assert.EndsWith(".rft", p, StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void DefinitionValidation_AcceptsFixturesAndRejectsMalformedShapes()
        {
            var valid = Fixture("minimal-definition.json");
            Assert.Null(RevitFamilyDefinitionLimits.ValidateDefinition(valid, false));
            Assert.Null(RevitFamilyDefinitionLimits.ValidateDefinitionFile(FixturePath("minimal-definition.json")));
            Assert.Null(RevitFamilyDefinitionLimits.ValidateDefinition(Fixture("nested-definition.json"), true));

            var invalid = Fixture("invalid-category-definition.json");
            Assert.Contains("categoryId", RevitFamilyDefinitionLimits.ValidateDefinition(invalid, false));

            var badArray = (JObject)valid.DeepClone();
            badArray["curves"] = new JObject();
            Assert.Contains("must be an array", RevitFamilyDefinitionLimits.ValidateDefinition(badArray, false));

            var badItem = (JObject)valid.DeepClone();
            badItem["forms"] = new JArray("not-an-object");
            Assert.Contains("must be an object", RevitFamilyDefinitionLimits.ValidateDefinition(badItem, false));

            var badFormat = (JObject)valid.DeepClone();
            badFormat["format"] = 2;
            Assert.Contains("Unsupported", RevitFamilyDefinitionLimits.ValidateDefinition(badFormat, false));

            var child = new JObject { ["format"] = 1 };
            for (int i = 0; i < RevitFamilyDefinitionLimits.MaxNestingDepth + 1; i++)
                child = new JObject { ["format"] = 1, ["nestedFamilies"] = new JArray(new JObject { ["familyName"] = "N" + i, ["definition"] = child }) };
            Assert.Contains("nesting", RevitFamilyDefinitionLimits.ValidateDefinition(child, false));

            var tooMany = new JObject
            {
                ["format"] = 1,
                ["nestedFamilies"] = new JArray(Enumerable.Range(0, RevitFamilyDefinitionLimits.MaxNestedFamilies + 1)
                    .Select(i => new JObject { ["familyName"] = "N" + i, ["definition"] = new JObject { ["format"] = 1 } }).ToArray()),
            };
            Assert.Contains("too many nested families", RevitFamilyDefinitionLimits.ValidateDefinition(tooMany, false));
        }

        [Fact]
        public void DefinitionValidation_RejectsOversizedInlineAndFiles()
        {
            var invalid = Fixture("invalid-category-definition.json");
            invalid["familyName"] = new string('x', RevitFamilyDefinitionLimits.MaxInlineDefinitionBytes + 10);
            var inlineError = RevitFamilyDefinitionLimits.ValidateDefinition(invalid, false);
            Assert.NotNull(inlineError);
            Assert.Contains("definitionPath", inlineError);

            var dir = Path.Combine(Path.GetTempPath(), "ric-famdef-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var wrong = Path.Combine(dir, "definition.txt");
                File.WriteAllText(wrong, "{}");
                Assert.Contains(".json", RevitFamilyDefinitionLimits.ValidateDefinitionFile(wrong));
                Assert.Contains("not found", RevitFamilyDefinitionLimits.ValidateDefinitionFile(Path.Combine(dir, "missing.json")));
                var big = Path.Combine(dir, "big.json");
                File.WriteAllBytes(big, new byte[RevitFamilyDefinitionLimits.MaxDefinitionFileBytes + 1]);
                Assert.Contains("too large", RevitFamilyDefinitionLimits.ValidateDefinitionFile(big));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TrimToBudget_MarksTruncatedSectionsAndStaysWithinLimit()
        {
            var definition = new JObject
            {
                ["format"] = 1,
                ["familyName"] = "LargeFamily",
                ["curves"] = new JArray(Enumerable.Range(0, 80).Select(i => new JObject
                {
                    ["kind"] = "model",
                    ["curve"] = new JObject { ["type"] = "line", ["p0"] = new JObject { ["x"] = i, ["y"] = 0, ["z"] = 0 }, ["p1"] = new JObject { ["x"] = i + 1, ["y"] = 10, ["z"] = 0 } },
                }).ToArray()),
            };
            Assert.True(RevitFamilyDefinitionLimits.SerializedBytes(definition) > 900);
            var trimmed = RevitFamilyDefinitionLimits.TrimToBudget(definition, 900);
            Assert.True((bool)trimmed["truncated"]);
            Assert.NotNull(trimmed["truncationReasons"]);
            Assert.True(((JArray)trimmed["truncationReasons"]).Count > 0);
            Assert.NotNull(trimmed["truncatedSections"]);
            Assert.True((int)trimmed["truncatedSections"]["curves"] == 80);
            Assert.True((int)trimmed["truncatedKept"]["curves"] < 80);
            Assert.True(RevitFamilyDefinitionLimits.SerializedBytes(trimmed) <= 900);
            Assert.True(((JArray)trimmed["curves"]).Count < 80);
        }

        [Fact]
        public async Task CreateFamily_RejectsInvalidInlineDefinitionBeforeGateway()
        {
            var dir = Path.Combine(Path.GetTempPath(), "ric-famdef-tool-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var (tools, gateway, _) = CreateWithFolder(dir);
                var valid = Fixture("minimal-definition.json");
                var tooLarge = (JObject)valid.DeepClone();
                tooLarge["familyName"] = new string('x', RevitFamilyDefinitionLimits.MaxInlineDefinitionBytes + 10);
                var result = await tools.CallAsync("create_family", new JObject
                {
                    ["name"] = "F", ["path"] = Path.Combine(dir, "f.rfa"), ["definition"] = tooLarge,
                }, CancellationToken.None);
                Assert.True(result.IsError);
                Assert.Contains("definitionPath", result.Text);
                Assert.Empty(gateway.PrepareCalls);

                var nonObject = await tools.CallAsync("create_family", new JObject
                {
                    ["name"] = "F", ["path"] = Path.Combine(dir, "f.rfa"), ["definition"] = "bad",
                }, CancellationToken.None);
                Assert.True(nonObject.IsError);
                Assert.Empty(gateway.PrepareCalls);

                var invalid = await tools.CallAsync("create_family", new JObject
                {
                    ["name"] = "F", ["path"] = Path.Combine(dir, "f.rfa"), ["definition"] = Fixture("invalid-category-definition.json"),
                }, CancellationToken.None);
                Assert.True(invalid.IsError);
                Assert.Contains("categoryId", invalid.Text);
                Assert.Empty(gateway.PrepareCalls);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public async Task CreateFamily_ValidatesDefinitionPathAndPassesAcceptedDefinitions()
        {
            var dir = Path.Combine(Path.GetTempPath(), "ric-famdef-tool-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var (tools, gateway, _) = CreateWithFolder(dir);
                var definitionFile = Path.Combine(dir, "family.json");
                File.Copy(FixturePath("minimal-definition.json"), definitionFile);
                var pathResult = await tools.CallAsync("create_family", new JObject
                {
                    ["name"] = "F", ["path"] = Path.Combine(dir, "f.rfa"),
                    ["definitionPath"] = definitionFile, ["strict"] = true,
                }, CancellationToken.None);
                Assert.False(pathResult.IsError, pathResult.Text);
                var pathArgs = gateway.PrepareArguments.Last();
                Assert.Equal(Path.GetFullPath(definitionFile), (string)pathArgs["definitionPath"]);
                Assert.True((bool)pathArgs["strict"]);

                var inlineResult = await tools.CallAsync("create_family", new JObject
                {
                    ["name"] = "F2", ["path"] = Path.Combine(dir, "f2.rfa"), ["definition"] = Fixture("minimal-definition.json"),
                }, CancellationToken.None);
                Assert.False(inlineResult.IsError, inlineResult.Text);
                Assert.NotNull(gateway.PrepareArguments.Last()["definition"]);

                var prepareCount = gateway.PrepareCalls.Count;
                var wrongExtension = Path.Combine(dir, "family.txt");
                File.WriteAllText(wrongExtension, "{}");
                var badPath = await tools.CallAsync("create_family", new JObject
                {
                    ["name"] = "F3", ["path"] = Path.Combine(dir, "f3.rfa"), ["definitionPath"] = wrongExtension,
                }, CancellationToken.None);
                Assert.True(badPath.IsError);
                Assert.Contains(".json", badPath.Text);
                Assert.Equal(prepareCount, gateway.PrepareCalls.Count);

                var badType = await tools.CallAsync("create_family", new JObject
                {
                    ["name"] = "F4", ["path"] = Path.Combine(dir, "f4.rfa"), ["definitionPath"] = 42,
                }, CancellationToken.None);
                Assert.True(badType.IsError);
                Assert.Equal(prepareCount, gateway.PrepareCalls.Count);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
