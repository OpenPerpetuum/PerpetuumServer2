using System.Reflection;
using Perpetuum.ItemStatsExporter;
using Xunit;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyKnowledgeRetrieverTests
{
    [Fact]
    public void Prefers_exact_locale_and_does_not_spend_slots_on_english_duplicate()
    {
        var passages = new[]
        {
            Passage("opwiki-faq-l0", "Nia is a Syndicate intelligence project.", 0, "opwiki"),
            Passage("opwiki-faq-l4", "Nia is a Syndicate intelligence project. RU.", 4, "opwiki"),
            Passage("lore-background", "Nia appears in the archived campaign.", null, "curated"),
            Passage("opwiki-combat-l2", "Tactical combat uses weapon range.", 2, "opwiki")
        };
        var retriever = new SparkyKnowledgeRetriever(Bundle(passages));

        IReadOnlyList<SparkyKnowledgePassage> result = Search(retriever, "Nia intelligence", 4, 2);

        Assert.Contains(result, passage => passage.SourceId == "opwiki-faq-l4");
        Assert.DoesNotContain(result, passage => passage.SourceId == "opwiki-faq-l0");
        Assert.Contains(result, passage => passage.SourceId == "lore-background");
        Assert.DoesNotContain(result, passage => passage.SourceId == "opwiki-combat-l2");
    }

    [Fact]
    public void Retains_english_evidence_when_localized_article_has_only_partial_matching_coverage()
    {
        var passages = new[]
        {
            Passage("opwiki-faq-l4", "FAQ > Nia: Nia is a syndicate intelligence project.", 4, "opwiki"),
            Passage("opwiki-faq-l0", "FAQ > Untranslated details: Nia has a second syndicate role.", 0, "opwiki")
        };
        var retriever = new SparkyKnowledgeRetriever(Bundle(passages));

        IReadOnlyList<SparkyKnowledgePassage> result = Search(retriever, "Nia syndicate", 4, 5);

        Assert.Contains(result, passage => passage.SourceId == "opwiki-faq-l4");
        Assert.Contains(result, passage => passage.SourceId == "opwiki-faq-l0");
    }

    [Fact]
    public void Uses_language_neutral_passages_before_english_fallback()
    {
        var passages = new[]
        {
            Passage("legacy-lore", "Nia is mentioned in the records.", null, "curated"),
            Passage("opwiki-lore-l0", "Nia is a syndicate envoy.", 0, "opwiki")
        };
        var retriever = new SparkyKnowledgeRetriever(Bundle(passages));

        IReadOnlyList<SparkyKnowledgePassage> result = Search(retriever, "Nia syndicate", 2);

        Assert.Equal(["legacy-lore", "opwiki-lore-l0"], result.Select(passage => passage.SourceId));
    }

    [Fact]
    public void Does_not_return_passages_in_an_unrequested_locale()
    {
        var passages = new[]
        {
            Passage("opwiki-faq-l2", "Nia is a society. German evidence.", 2, "opwiki"),
            Passage("opwiki-faq-l3", "Nia is a society. Portuguese evidence.", 3, "opwiki"),
            Passage("opwiki-faq-l4", "Nia is a society. Russian evidence.", 4, "opwiki")
        };
        var retriever = new SparkyKnowledgeRetriever(Bundle(passages));

        IReadOnlyList<SparkyKnowledgePassage> result = Search(retriever, "Nia society", 4);

        Assert.Single(result);
        Assert.Equal("opwiki-faq-l4", result[0].SourceId);
    }

    [Fact]
    public void Keeps_english_opwiki_passages_for_english_callers()
    {
        var passages = new[]
        {
            Passage("opwiki-faq-l0", "Nia is a Syndicate intelligence project.", 0, "opwiki"),
            Passage("opwiki-faq-l4", "Nia is a Syndicate intelligence project. RU.", 4, "opwiki")
        };
        var retriever = new SparkyKnowledgeRetriever(Bundle(passages));

        IReadOnlyList<SparkyKnowledgePassage> result = Search(retriever, "Nia intelligence", 0);

        Assert.Contains(result, passage => passage.SourceId == "opwiki-faq-l0");
        Assert.DoesNotContain(result, passage => passage.SourceId == "opwiki-faq-l4");
    }

    [Fact]
    public void Searches_only_the_profile_curated_passage_overlay_when_bundle_has_no_matching_evidence()
    {
        var overlay = new SparkyKnowledgeOverlay(
            "panel-lore-note", "curated_passage", 0, null, null, null,
            "lore", "Nia established the northern relay during the campaign.", "verified against archived campaign notes");
        var retriever = new SparkyKnowledgeRetriever(Bundle([]), [overlay]);

        IReadOnlyList<SparkyKnowledgePassage> result = Search(retriever, "Nia northern relay", 0);

        var passage = Assert.Single(result);
        Assert.Equal("panel-overlay-panel-lore-note", passage.SourceId);
        Assert.Equal("lore", passage.SourceCategory);
        Assert.Equal("Nia established the northern relay during the campaign.", passage.Text);
    }

    private static IReadOnlyList<SparkyKnowledgePassage> Search(
        SparkyKnowledgeRetriever retriever,
        string query,
        int languageId,
        int maxPassages = 5)
    {
        MethodInfo? method = typeof(SparkyKnowledgeRetriever)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .SingleOrDefault(candidate => candidate.Name == "Search" && candidate.GetParameters().Length == 10);
        Assert.NotNull(method);
        try
        {
            return Assert.IsAssignableFrom<IReadOnlyList<SparkyKnowledgePassage>>(method!.Invoke(retriever,
            [
                query,
                query,
                maxPassages,
                4200,
                null,
                false,
                0d,
                null,
                null,
                languageId
            ]));
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    private static SparkyKnowledgePassage Passage(string id, string text, int? languageId, string authority)
    {
        string revision = new string('a', 64);
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
        return new SparkyKnowledgePassage(id, "lore", revision, hash, text, languageId, authority);
    }

    private static SparkyKnowledgeBundle Bundle(IReadOnlyList<SparkyKnowledgePassage> passages)
    {
        var translations = new Dictionary<string, string>();
        string dictionaryHash = SparkyDictionaryCatalog.ComputeDictionaryHash(translations);
        return new SparkyKnowledgeBundle(
            5,
            new SparkyBundleManifest("bundle", "revision", DateTimeOffset.UtcNow,
                new Dictionary<int, string> { [0] = dictionaryHash, [2] = dictionaryHash, [3] = dictionaryHash, [4] = dictionaryHash },
                passages.Select(passage => passage.SourceId).Distinct(StringComparer.Ordinal)
                    .ToDictionary(id => id, _ => new string('a', 64), StringComparer.Ordinal)),
            [
                new SparkySupportedLanguage(0, "English", dictionaryHash, translations),
                new SparkySupportedLanguage(2, "German", dictionaryHash, translations),
                new SparkySupportedLanguage(3, "Português", dictionaryHash, translations),
                new SparkySupportedLanguage(4, "Русский", dictionaryHash, translations)
            ],
            [],
            [],
            passages,
            SparkyKnowledgeIndexBuilder.BuildSearchIndex(passages));
    }
}
