using System.Reflection;
using Xunit;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyKnowledgeMarkdownNormalizerTests
{
    [Fact]
    public void Removes_front_matter_and_keeps_heading_breadcrumbs_and_visible_link_text()
    {
        object result = Normalize("""
            ---
            title: Private page title
            description: Editor-only metadata
            ---
            # FAQ

            ## What do I do next?

            Read the **new player guide** and visit the [market](/features/market/).
            """);
        string text = Read<string>(result, "Text");

        Assert.Contains("FAQ > What do I do next?", text);
        Assert.Contains("new player guide", text);
        Assert.Contains("market", text);
        Assert.DoesNotContain("Private page title", text);
        Assert.DoesNotContain("Editor-only metadata", text);
        Assert.DoesNotContain("/features/market/", text);
        Assert.DoesNotContain("**", text);
    }

    [Fact]
    public void Converts_table_rows_to_labeled_facts_and_preserves_lists_and_inline_html()
    {
        object result = Normalize("""
            # Starter kits

            | Exit | Starter robot | Reward theme |
            | --- | --- | --- |
            | Pelistal | Castel | **missiles** |

            Choose one path:
            - Keep the starter robot.
            - Train another frame with <strong>extensions</strong>.
            """);
        string text = Read<string>(result, "Text");

        Assert.Contains("Exit: Pelistal; Starter robot: Castel; Reward theme: missiles", text);
        Assert.Contains("- Keep the starter robot.", text);
        Assert.Contains("- Train another frame with extensions.", text);
        Assert.DoesNotContain("| --- |", text);
        Assert.DoesNotContain("<strong>", text);
    }

    [Fact]
    public void Removes_html_comments_and_omits_raw_html_blocks_with_diagnostics()
    {
        object result = Normalize("""
            # Article

            Public fact. <!-- internal note -->

            <!--
            Private editor note
            -->

            <div class="widget">
            generated widget content
            </div>

            This remains visible.
            """);
        string text = Read<string>(result, "Text");
        string[] omitted = Read<IEnumerable<string>>(result, "OmittedBlockKinds").ToArray();

        Assert.Contains("Public fact.", text);
        Assert.Contains("This remains visible.", text);
        Assert.DoesNotContain("internal note", text);
        Assert.DoesNotContain("Private editor note", text);
        Assert.DoesNotContain("generated widget content", text);
        Assert.Contains("html", omitted, StringComparer.Ordinal);
    }

    [Fact]
    public void Omits_script_style_and_svg_elements_including_their_contents()
    {
        object result = Normalize("""
            # Article

            Public fact.

            <script>window.secret = "not evidence";</script>

            <style>
            .private { display: none; }
            </style>

            <svg><text>embedded label is not prose</text></svg>

            This remains visible.
            """);
        string text = Read<string>(result, "Text");
        string[] omitted = Read<IEnumerable<string>>(result, "OmittedBlockKinds").ToArray();

        Assert.Contains("Public fact.", text);
        Assert.Contains("This remains visible.", text);
        Assert.DoesNotContain("window.secret", text);
        Assert.DoesNotContain("display: none", text);
        Assert.DoesNotContain("embedded label", text);
        Assert.Contains("html", omitted, StringComparer.Ordinal);
    }

    [Fact]
    public void Omits_fenced_code_and_mermaid_and_reports_each_kind()
    {
        object result = Normalize("""
            # Tutorial

            Read the checklist.

            ```csharp
            secret = "not player-facing";
            ```

            ```mermaid
            flowchart LR
            A --> B
            ```

            Continue with the next mission.
            """);
        string text = Read<string>(result, "Text");
        string[] omitted = Read<IEnumerable<string>>(result, "OmittedBlockKinds").ToArray();

        Assert.Contains("Read the checklist.", text);
        Assert.Contains("Continue with the next mission.", text);
        Assert.DoesNotContain("secret", text);
        Assert.DoesNotContain("flowchart", text);
        Assert.Contains("fenced-code", omitted, StringComparer.Ordinal);
        Assert.Contains("mermaid", omitted, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("---\ntitle: unclosed\n")]
    [InlineData("# Fact\n<!-- never closed")]
    [InlineData("# Fact\n```mermaid\nA --> B\n")]
    public void Rejects_unclosed_metadata_comments_or_fences(string markdown)
    {
        Assert.Throws<InvalidDataException>(() => Normalize(markdown));
    }

    [Fact]
    public void Rejects_table_rows_with_a_different_column_count()
    {
        const string markdown = """
            | Name | Fact |
            | --- | --- |
            | Nia |
            """;

        Assert.Throws<InvalidDataException>(() => Normalize(markdown));
    }

    [Fact]
    public void Produces_bounded_readable_text_for_a_short_fact()
    {
        object result = Normalize("# Combat\n\nArmor absorbs incoming damage before internal structure is affected.");
        string text = Read<string>(result, "Text");

        Assert.NotEmpty(text);
        Assert.True(text.Length <= Perpetuum.ItemStatsExporter.SparkyKnowledgeIndexLimits.MaxPassageCharacters);
    }

    private static object Normalize(string markdown)
    {
        Type? normalizer = typeof(Perpetuum.ItemStatsExporter.SparkyKnowledgeIndexBuilder).Assembly
            .GetType("Perpetuum.ItemStatsExporter.SparkyKnowledgeMarkdownNormalizer");
        Assert.NotNull(normalizer);
        MethodInfo? method = normalizer!.GetMethod("Normalize", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(method);
        try
        {
            return method!.Invoke(null, [markdown])!;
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
}
