using System.Reflection;
using System.Text.Json;
using Perpetuum.ItemStatsExporter;
using Xunit;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyKnowledgeSourceCatalogTests
{
    [Fact]
    public void Loads_catalog_v1_with_legacy_source_defaults()
    {
        using var fixture = new CatalogFixture();
        fixture.WriteCatalog(Version1Catalog());

        SparkyKnowledgeSourceCatalog catalog = SparkyKnowledgeSourceCatalog.Load(fixture.RepositoryRoot);

        Assert.Equal(2, catalog.Sources.Count);
        SparkyKnowledgeSource mechanics = Assert.Single(catalog.Sources, source => source.Id == "old-mechanics");
        Assert.Equal("mechanics", mechanics.Category);
        Assert.Equal("repository", mechanics.ContentRoot);
        Assert.Null(ReadProperty(mechanics, "LocalizedContentPaths"));
        Assert.Equal("curated", ReadProperty(mechanics, "Authority"));
    }

    [Fact]
    public void Loads_curated_opwiki_pages_with_explicit_locales_and_attribution()
    {
        using var fixture = new CatalogFixture();
        fixture.WriteCatalog(JsonSerializer.Serialize(Version2Catalog(FaqEntry(), LoreEntry(), CombatEntry())));

        SparkyKnowledgeSourceCatalog catalog = SparkyKnowledgeSourceCatalog.Load(fixture.RepositoryRoot);

        Assert.Equal(3, catalog.Sources.Count);
        SparkyKnowledgeSource faq = Assert.Single(catalog.Sources, source => source.Id == "opwiki-faq");
        Assert.Equal("opwiki", faq.ContentRoot);
        Assert.Equal("content/features/FAQ.md", faq.ContentPath);
        Assert.Equal("opwiki", ReadProperty(faq, "Authority"));
        Assert.Equal("Apache-2.0", ReadProperty(faq, "LicenseId"));
        Assert.Equal("OpenPerpetuum Wiki contributors", ReadProperty(faq, "AttributionText"));

        var locales = Assert.IsAssignableFrom<IReadOnlyDictionary<int, string>>(ReadProperty(faq, "LocalizedContentPaths"));
        Assert.Equal("content/de/features/FAQ.md", locales[2]);
        Assert.Equal("content/pt/features/FAQ.md", locales[3]);
        Assert.Equal("content/ru/features/FAQ.md", locales[4]);
        Assert.Empty(faq.SourcePaths);
    }

    [Theory]
    [InlineData("../outside.md", "mechanics", "2", "content/de/features/FAQ.md", null)]
    [InlineData("C:/outside.md", "mechanics", "2", "content/de/features/FAQ.md", null)]
    [InlineData("content/features/FAQ.md", "politics", "2", "content/de/features/FAQ.md", null)]
    [InlineData("content/features/FAQ.md", "mechanics", "1", "content/de/features/FAQ.md", null)]
    [InlineData("content/features/FAQ.md", "mechanics", "0", "content/en/features/FAQ.md", null)]
    [InlineData("content/features/FAQ.md", "mechanics", "not-a-language", "content/de/features/FAQ.md", null)]
    [InlineData("content/features/FAQ.md", "mechanics", "2", "content/de/features/FAQ.md", "UnknownField")]
    public void Rejects_invalid_opwiki_paths_categories_and_locale_maps(
        string contentPath,
        string category,
        string languageId,
        string localizedPath,
        string? unknownField)
    {
        using var fixture = new CatalogFixture();
        var entry = OpWikiEntry("opwiki-faq", contentPath, category,
            new Dictionary<string, string> { [languageId] = localizedPath });
        string json = JsonSerializer.Serialize(Version2Catalog(entry));
        if (unknownField is not null)
        {
            json = json.Replace("\"authority\":\"opwiki\"", "\"authority\":\"opwiki\",\"" + unknownField + "\":true", StringComparison.Ordinal);
        }

        fixture.WriteCatalog(json);

        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeSourceCatalog.Load(fixture.RepositoryRoot));
    }

    [Theory]
    [InlineData("opwiki-private", "content/features/faq.md")]
    [InlineData("opwiki-faq", "content/features/robots.md")]
    [InlineData("opwiki-faq", "content/features/.hidden.md")]
    [InlineData("opwiki-faq", "content/.hidden/features/faq.md")]
    public void Rejects_unapproved_or_hidden_opwiki_articles(string id, string contentPath)
    {
        using var fixture = new CatalogFixture();
        fixture.WriteCatalog(JsonSerializer.Serialize(Version2Catalog(
            OpWikiEntry(id, contentPath, "mechanics"))));

        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeSourceCatalog.Load(fixture.RepositoryRoot));
    }

    [Fact]
    public void Rejects_localized_paths_outside_the_approved_page_locale_map()
    {
        using var fixture = new CatalogFixture();
        var entry = OpWikiEntry("opwiki-faq", "content/features/faq.md", "mechanics",
            new Dictionary<string, string>
            {
                ["2"] = "content/de/features/faq.md",
                ["3"] = "content/pt/features/faq.md",
                ["4"] = "content/ru/features/secret.md"
            });
        fixture.WriteCatalog(JsonSerializer.Serialize(Version2Catalog(entry)));

        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeSourceCatalog.Load(fixture.RepositoryRoot));
    }

    [Fact]
    public void Rejects_duplicate_source_ids_and_missing_attribution()
    {
        using var fixture = new CatalogFixture();
        fixture.WriteCatalog(JsonSerializer.Serialize(Version2Catalog(FaqEntry(), OpWikiEntry("opwiki-faq", "content/features/Other.md", "mechanics"))));
        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeSourceCatalog.Load(fixture.RepositoryRoot));

        fixture.WriteCatalog(JsonSerializer.Serialize(new
        {
            version = 2,
            sources = new[]
            {
                new
                {
                    id = "opwiki-faq",
                    category = "mechanics",
                    contentRoot = "opwiki",
                    contentPath = "content/features/FAQ.md",
                    sourcePaths = Array.Empty<string>(),
                    authority = "opwiki",
                    licenseId = "Apache-2.0",
                    attributionText = " ",
                    localizedContentPaths = new Dictionary<string, string>()
                }
            }
        }));
        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeSourceCatalog.Load(fixture.RepositoryRoot));
    }

    [Fact]
    public void Resolves_catalogued_opwiki_files_and_rejects_missing_or_traversing_paths()
    {
        using var fixture = new CatalogFixture();
        string page = Path.Combine(fixture.OpWikiRoot, "content", "features", "FAQ.md");
        Directory.CreateDirectory(Path.GetDirectoryName(page)!);
        File.WriteAllText(page, "faq");

        string resolved = (string)InvokeCatalogMethod("ResolveOpWikiFile", fixture.OpWikiRoot, "content/features/FAQ.md")!;
        Assert.Equal(Path.GetFullPath(page), resolved);
        Assert.Throws<InvalidDataException>(() => InvokeCatalogMethod("ResolveOpWikiFile", fixture.OpWikiRoot, "../outside.md"));
        Assert.Throws<InvalidDataException>(() => InvokeCatalogMethod("ResolveOpWikiFile", fixture.OpWikiRoot, "content/features/missing.md"));
    }

    [Fact]
    public void Missing_optional_localized_file_returns_false()
    {
        using var fixture = new CatalogFixture();
        object?[] arguments = [fixture.OpWikiRoot, "content/de/features/FAQ.md", null];

        bool resolved = (bool)InvokeCatalogMethod("TryResolveLocalizedOpWikiFile", arguments)!;

        Assert.False(resolved);
        Assert.Null(arguments[2]);
    }

    [Fact]
    public void Rejects_opwiki_paths_that_traverse_a_directory_junction()
    {
        using var fixture = new CatalogFixture();
        string outside = Path.Combine(fixture.Root, "outside");
        string junction = Path.Combine(fixture.OpWikiRoot, "content", "de");
        Directory.CreateDirectory(Path.Combine(outside, "features"));
        Directory.CreateDirectory(Path.GetDirectoryName(junction)!);
        CreateDirectoryLink(junction, outside);
        File.WriteAllText(Path.Combine(outside, "features", "FAQ.md"), "translated faq");
        object?[] arguments = [fixture.OpWikiRoot, "content/de/features/FAQ.md", null];

        Exception exception = Assert.Throws<InvalidDataException>(() => InvokeCatalogMethod("TryResolveLocalizedOpWikiFile", arguments));
        Assert.Contains("reparse", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static object? ReadProperty(object instance, string propertyName)
    {
        PropertyInfo? property = instance.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(property);
        return property!.GetValue(instance);
    }

    private static object? InvokeCatalogMethod(string methodName, params object?[] arguments)
    {
        MethodInfo? method = typeof(SparkyKnowledgeSourceCatalog).GetMethod(
            methodName,
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(method);
        try
        {
            return method!.Invoke(null, arguments);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    private static void CreateDirectoryLink(string linkPath, string targetPath)
    {
        try
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
        }
        catch (UnauthorizedAccessException)
        {
            Assert.Skip("The test account does not have permission to create a directory reparse point.");
        }
        catch (IOException exception) when ((exception.HResult & 0xffff) is 5 or 1314)
        {
            Assert.Skip("The test account does not have permission to create a directory reparse point.");
        }
    }

    private static string Version1Catalog() => JsonSerializer.Serialize(new
    {
        version = 1,
        sources = new object[]
        {
            new
            {
                id = "old-mechanics",
                category = "mechanics",
                contentRoot = "repository",
                contentPath = "docs/sparky/knowledge/old.md",
                sourcePaths = new[] { "src/Legacy/Source.cs" },
                authority = "future-catalog-value"
            },
            new
            {
                id = "old-lore",
                category = "lore",
                contentRoot = "lore",
                contentPath = "Old lore.txt",
                sourcePaths = Array.Empty<string>()
            }
        }
    });

    private static object Version2Catalog(params object[] entries) => new { version = 2, sources = entries };

    private static object FaqEntry() => OpWikiEntry("opwiki-faq", "content/features/FAQ.md", "mechanics");
    private static object LoreEntry() => OpWikiEntry("opwiki-lore", "content/features/Lore.md", "lore");
    private static object CombatEntry() => OpWikiEntry("opwiki-combat", "content/features/Combat.md", "mechanics");

    private static object OpWikiEntry(
        string id,
        string contentPath,
        string category,
        Dictionary<string, string>? localizedContentPaths = null) => new
    {
        id,
        category,
        contentRoot = "opwiki",
        contentPath,
        sourcePaths = Array.Empty<string>(),
        localizedContentPaths = localizedContentPaths ?? new Dictionary<string, string>
        {
            ["2"] = "content/de/features/" + Path.GetFileName(contentPath),
            ["3"] = "content/pt/features/" + Path.GetFileName(contentPath),
            ["4"] = "content/ru/features/" + Path.GetFileName(contentPath)
        },
        authority = "opwiki",
        licenseId = "Apache-2.0",
        attributionText = "OpenPerpetuum Wiki contributors"
    };

    private sealed class CatalogFixture : IDisposable
    {
        public CatalogFixture()
        {
            Root = Path.Combine(Path.GetTempPath(), "sparky-source-catalog-" + Guid.NewGuid().ToString("N"));
            RepositoryRoot = Path.Combine(Root, "repository");
            OpWikiRoot = Path.Combine(Root, "opwiki");
            Directory.CreateDirectory(Path.Combine(RepositoryRoot, "tools"));
            Directory.CreateDirectory(Path.Combine(RepositoryRoot, "docs", "sparky", "knowledge"));
            Directory.CreateDirectory(Path.Combine(RepositoryRoot, "src", "Legacy"));
            Directory.CreateDirectory(OpWikiRoot);
            File.WriteAllText(Path.Combine(RepositoryRoot, "docs", "sparky", "knowledge", "old.md"), "old mechanics");
            File.WriteAllText(Path.Combine(RepositoryRoot, "src", "Legacy", "Source.cs"), "class Source {}");
        }

        public string Root { get; }
        public string RepositoryRoot { get; }
        public string OpWikiRoot { get; }

        public void WriteCatalog(string json) => File.WriteAllText(
            Path.Combine(RepositoryRoot, "tools", "sparky-knowledge-sources.json"), json);

        public void Dispose()
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
    }
}
