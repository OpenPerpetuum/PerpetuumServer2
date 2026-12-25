using System.Reflection;
using System.Text.Json;
using Perpetuum.ItemStatsExporter;
using Xunit;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyKnowledgeIndexBuilderTests
{
    [Fact]
    public void Builds_stable_language_variant_ids_for_available_translations()
    {
        using var fixture = new OpWikiFixture(includeGerman: true, includePortuguese: true, includeRussian: true);

        object result = Build(fixture, new HashSet<int> { 0, 2, 3, 4 });

        var passages = Read<IReadOnlyList<SparkyKnowledgePassage>>(result, "Passages");
        var variants = passages.GroupBy(passage => passage.SourceId)
            .Select(group => (Id: group.Key, LanguageId: group.First().LanguageId))
            .OrderBy(variant => variant.Id, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            [
                ("opwiki-faq-l0", (int?)0),
                ("opwiki-faq-l2", (int?)2),
                ("opwiki-faq-l3", (int?)3),
                ("opwiki-faq-l4", (int?)4)
            ],
            variants);
        Assert.All(passages, passage => Assert.Equal("opwiki", passage.Authority));
        var attributions = Read<IReadOnlyList<SparkyKnowledgeAttribution>>(result, "KnowledgeAttributions");
        Assert.Equal(4, attributions.Count);
        Assert.All(attributions, attribution =>
        {
            Assert.Equal("openperpetuum/opwiki", attribution.RepositoryId);
            Assert.Equal("Apache-2.0", attribution.LicenseId);
            Assert.Equal("OpenPerpetuum Wiki contributors", attribution.AttributionText);
            Assert.Matches("^[0-9a-f]{40}$", attribution.RepositoryRevision!);
            Assert.False(Path.IsPathRooted(attribution.RelativePath));
        });
        var notices = Read<IReadOnlyList<SparkyKnowledgeLicenseNotice>>(result, "KnowledgeLicenseNotices");
        var notice = Assert.Single(notices);
        Assert.Equal("Apache-2.0", notice.LicenseId);
        Assert.Contains("Apache License", notice.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Reads_the_OPWiki_revision_when_git_metadata_is_available()
    {
        string? revision = ReadOpWikiRevision(AppContext.BaseDirectory);

        Assert.NotNull(revision);
        Assert.Matches("^[0-9a-f]{40}$", revision);
    }

    [Fact]
    public void Leaves_the_OPWiki_revision_null_when_git_metadata_is_unavailable()
    {
        string root = Path.Combine(Path.GetTempPath(), "sparky-wiki-no-git-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Assert.Null(ReadOpWikiRevision(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Missing_translation_leaves_only_english_evidence_without_duplicate_locale_passage()
    {
        using var fixture = new OpWikiFixture(includeGerman: false, includePortuguese: true, includeRussian: false);

        object result = Build(fixture, new HashSet<int> { 0, 2, 3, 4 });

        var passages = Read<IReadOnlyList<SparkyKnowledgePassage>>(result, "Passages");
        Assert.Contains(passages, passage => passage.SourceId == "opwiki-faq-l0" && passage.LanguageId == 0);
        Assert.Contains(passages, passage => passage.SourceId == "opwiki-faq-l3" && passage.LanguageId == 3);
        Assert.DoesNotContain(passages, passage => passage.SourceId == "opwiki-faq-l2");
        Assert.DoesNotContain(passages, passage => passage.SourceId == "opwiki-faq-l4");
    }

    [Fact]
    public void Does_not_build_mapped_locale_variants_when_dictionary_is_unavailable()
    {
        using var fixture = new OpWikiFixture(includeGerman: true, includePortuguese: true, includeRussian: true);

        object result = Build(fixture, new HashSet<int> { 0, 2 });

        var passages = Read<IReadOnlyList<SparkyKnowledgePassage>>(result, "Passages");
        Assert.Contains(passages, passage => passage.SourceId == "opwiki-faq-l0");
        Assert.Contains(passages, passage => passage.SourceId == "opwiki-faq-l2");
        Assert.DoesNotContain(passages, passage => passage.SourceId == "opwiki-faq-l3");
        Assert.DoesNotContain(passages, passage => passage.SourceId == "opwiki-faq-l4");
    }

    [Fact]
    public void Raw_source_hash_changes_when_article_content_changes()
    {
        using var fixture = new OpWikiFixture(includeGerman: false, includePortuguese: false, includeRussian: false);
        object before = Build(fixture, new HashSet<int> { 0 });
        string sourceId = "opwiki-faq-l0";
        string firstHash = Read<IReadOnlyDictionary<string, string>>(before, "SourceHashes")[sourceId];
        fixture.WriteArticle("content/features/faq.md", "# FAQ\n\nUpdated player-facing information.");

        object after = Build(fixture, new HashSet<int> { 0 });
        string secondHash = Read<IReadOnlyDictionary<string, string>>(after, "SourceHashes")[sourceId];

        Assert.NotEqual(firstHash, secondHash);
        Assert.Equal(64, secondHash.Length);
    }

    [Fact]
    public void Rejects_page_level_license_exception_before_front_matter_is_removed()
    {
        using var fixture = new OpWikiFixture(includeGerman: false, includePortuguese: false, includeRussian: false);
        fixture.WriteArticle("content/features/faq.md", "\uFEFF" + """
            ---
            title: FAQ
            license: CC-BY-SA
            ---

            # FAQ

            Player-facing fact.
            """);

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Build(fixture, new HashSet<int> { 0 }));

        Assert.Contains("license", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Reports_per_source_locale_passage_and_omitted_block_diagnostics()
    {
        using var fixture = new OpWikiFixture(includeGerman: false, includePortuguese: false, includeRussian: false);
        fixture.WriteArticle("content/features/faq.md", "# FAQ\n\nA player-facing fact.\n\n```mermaid\nA --> B\n```");

        object result = Build(fixture, new HashSet<int> { 0 });

        var diagnostics = Read<IEnumerable<object>>(result, "SourceDiagnostics").ToArray();
        object diagnostic = Assert.Single(diagnostics);
        Assert.Equal("opwiki-faq-l0", Read<object>(diagnostic, "SourceId").ToString());
        Assert.Equal(0, Read<int>(diagnostic, "LanguageId"));
        Assert.True(Read<int>(diagnostic, "PassageCount") > 0);
        var omitted = Read<IReadOnlyDictionary<string, int>>(diagnostic, "OmittedBlockCounts");
        Assert.Equal(1, omitted["mermaid"]);
    }

    [Fact]
    public void Legacy_builder_overload_rejects_catalogued_opwiki_sources_without_root()
    {
        using var fixture = new OpWikiFixture(includeGerman: false, includePortuguese: false, includeRussian: false);
        SparkyKnowledgeSourceCatalog catalog = SparkyKnowledgeSourceCatalog.Load(fixture.RepositoryRoot);

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => SparkyKnowledgeIndexBuilder.Build(
            fixture.RepositoryRoot,
            fixture.LoreRoot,
            catalog,
            CancellationToken.None));

        Assert.Contains("OPWiki", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static object Build(OpWikiFixture fixture, IReadOnlySet<int> languageIds)
    {
        SparkyKnowledgeSourceCatalog catalog = SparkyKnowledgeSourceCatalog.Load(fixture.RepositoryRoot);
        MethodInfo? method = typeof(SparkyKnowledgeIndexBuilder)
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .SingleOrDefault(candidate => candidate.Name == "Build" && candidate.GetParameters().Length == 6);
        Assert.NotNull(method);
        try
        {
            return method!.Invoke(null,
            [
                fixture.RepositoryRoot,
                fixture.LoreRoot,
                catalog,
                fixture.OpWikiRoot,
                languageIds,
                CancellationToken.None
            ])!;
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    private static string? ReadOpWikiRevision(string root)
    {
        MethodInfo? method = typeof(SparkyKnowledgeIndexBuilder)
            .GetMethod("TryReadOpWikiRevision", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(method);
        try
        {
            return (string?)method!.Invoke(null, [root]);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    private static T Read<T>(object instance, string propertyName)
    {
        PropertyInfo? property = instance.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(property);
        return Assert.IsAssignableFrom<T>(property!.GetValue(instance));
    }

    private sealed class OpWikiFixture : IDisposable
    {
        public OpWikiFixture(bool includeGerman, bool includePortuguese, bool includeRussian)
        {
            Root = Path.Combine(AppContext.BaseDirectory, "sparky-wiki-builder-" + Guid.NewGuid().ToString("N"));
            RepositoryRoot = Path.Combine(Root, "repository");
            LoreRoot = Path.Combine(Root, "lore");
            OpWikiRoot = Path.Combine(Root, "opwiki");
            Directory.CreateDirectory(Path.Combine(RepositoryRoot, "tools"));
            Directory.CreateDirectory(LoreRoot);
            Directory.CreateDirectory(OpWikiRoot);
            File.WriteAllText(Path.Combine(OpWikiRoot, "LICENSE"), "Apache License, Version 2.0");
            WriteArticle("content/features/faq.md", "# FAQ\n\nEnglish player-facing fact.");
            if (includeGerman)
                WriteArticle("content/de/features/faq.md", "# FAQ\n\nDeutsch: Spielerinformationen.");
            if (includePortuguese)
                WriteArticle("content/pt/features/faq.md", "# FAQ\n\nPortuguês: informação para jogadores.");
            if (includeRussian)
                WriteArticle("content/ru/features/faq.md", "# FAQ\n\nРусский: сведения для игроков.");
            File.WriteAllText(Path.Combine(RepositoryRoot, "tools", "sparky-knowledge-sources.json"), CreateCatalog());
        }

        public string Root { get; }
        public string RepositoryRoot { get; }
        public string LoreRoot { get; }
        public string OpWikiRoot { get; }

        public void WriteArticle(string relativePath, string content)
        {
            string path = Path.Combine(OpWikiRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        private static string CreateCatalog() => JsonSerializer.Serialize(new
        {
            version = 2,
            sources = new[]
            {
                new
                {
                    id = "opwiki-faq",
                    category = "mechanics",
                    contentRoot = "opwiki",
                    contentPath = "content/features/faq.md",
                    sourcePaths = Array.Empty<string>(),
                    localizedContentPaths = new Dictionary<string, string>
                    {
                        ["2"] = "content/de/features/faq.md",
                        ["3"] = "content/pt/features/faq.md",
                        ["4"] = "content/ru/features/faq.md"
                    },
                    authority = "opwiki",
                    licenseId = "Apache-2.0",
                    attributionText = "OpenPerpetuum Wiki contributors"
                }
            }
        });

        public void Dispose()
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
    }
}
