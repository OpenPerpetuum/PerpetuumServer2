using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.ComponentModel;

namespace Perpetuum.ItemStatsExporter;

internal sealed record SparkyKnowledgeSourceDiagnostic(
    string SourceId,
    int? LanguageId,
    int PassageCount,
    int NormalizedCharacterCount,
    IReadOnlyDictionary<string, int> OmittedBlockCounts);

internal sealed record SparkyKnowledgeIndexBuildResult(
    IReadOnlyList<SparkyKnowledgePassage> Passages,
    SparkySearchIndex SearchIndex,
    IReadOnlyDictionary<string, string> SourceHashes,
    IReadOnlyList<SparkyKnowledgeSourceDiagnostic> SourceDiagnostics,
    IReadOnlyList<SparkyKnowledgeAttribution> KnowledgeAttributions,
    IReadOnlyList<SparkyKnowledgeLicenseNotice> KnowledgeLicenseNotices);

internal static class SparkyKnowledgeIndexBuilder
{
    private const int MaxSourceFiles = 64;
    private const int MaxPassages = 4000;
    private const int MaxBundleTextCharacters = 2_000_000;
    private const int TargetPassageCharacters = 1200;
    private const string OpWikiLicenseId = "Apache-2.0";
    private const string OpWikiRepositoryId = "openperpetuum/opwiki";
    private static readonly Regex WordPattern = new("[\\p{L}\\p{N}]{2,}", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex OpWikiPageLicenseMetadataPattern = new(
        @"^\s*(?<key>license(?:[_ -]?(?:id|exception))?|copyright|attribution)\s*:",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static SparkyKnowledgeIndexBuildResult Build(
        string repositoryRoot,
        string loreRoot,
        SparkyKnowledgeSourceCatalog catalog,
        CancellationToken cancellationToken = default)
    {
        if (catalog.Sources.Any(source => source.ContentRoot == "opwiki"))
        {
            throw new InvalidDataException("This catalog includes OPWiki sources; provide the OPWiki repository root to build them.");
        }

        return Build(repositoryRoot, loreRoot, catalog, opWikiRoot: null, new HashSet<int> { 0 }, cancellationToken);
    }

    public static SparkyKnowledgeIndexBuildResult Build(
        string repositoryRoot,
        string loreRoot,
        SparkyKnowledgeSourceCatalog catalog,
        string? opWikiRoot,
        IReadOnlySet<int> availableLanguageIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(availableLanguageIds);
        string root = Path.GetFullPath(repositoryRoot);
        if (catalog.Sources.Count > MaxSourceFiles)
        {
            throw new InvalidDataException($"The Sparky source catalog exceeds the {MaxSourceFiles}-source limit.");
        }

        if (catalog.Sources.Any(source => source.ContentRoot == "opwiki") && string.IsNullOrWhiteSpace(opWikiRoot))
        {
            throw new InvalidDataException("This catalog includes OPWiki sources; provide the OPWiki repository root to build them.");
        }

        var passages = new List<SparkyKnowledgePassage>();
        var sourceHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        var sourceDiagnostics = new List<SparkyKnowledgeSourceDiagnostic>();
        var attributions = new List<SparkyKnowledgeAttribution>();
        var licenseNotices = new Dictionary<string, SparkyKnowledgeLicenseNotice>(StringComparer.Ordinal);
        string? opWikiRepositoryRevision = catalog.Sources.Any(source => source.ContentRoot == "opwiki")
            ? TryReadOpWikiRevision(opWikiRoot!)
            : null;
        int totalCharacters = 0;
        int sourceFileCount = 0;

        foreach (var source in catalog.Sources.OrderBy(source => source.Id, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source.ContentRoot == "opwiki")
            {
                if (!string.Equals(source.LicenseId, OpWikiLicenseId, StringComparison.Ordinal) ||
                    string.IsNullOrWhiteSpace(source.AttributionText))
                {
                    throw new InvalidDataException($"OPWiki source '{source.Id}' does not use the reviewed Apache-2.0 attribution metadata.");
                }

                string rawLicense = ReadOpWikiLicense(opWikiRoot!);
                if (!licenseNotices.TryAdd(OpWikiLicenseId, new SparkyKnowledgeLicenseNotice(OpWikiLicenseId, rawLicense)) &&
                    !string.Equals(licenseNotices[OpWikiLicenseId].Text, rawLicense, StringComparison.Ordinal))
                {
                    throw new InvalidDataException("The OPWiki Apache-2.0 license notice changed while building the source catalog.");
                }

                if (!availableLanguageIds.Contains(0))
                {
                    throw new InvalidDataException("The Sparky dictionary catalog must include English (language ID 0) to build OPWiki evidence.");
                }

                AddOpWikiVariant(source, 0, source.ContentPath, required: true);
                foreach (var localized in (source.LocalizedContentPaths ?? new Dictionary<int, string>()).OrderBy(entry => entry.Key))
                {
                    if (!availableLanguageIds.Contains(localized.Key))
                    {
                        continue;
                    }

                    if (SparkyKnowledgeSourceCatalog.TryResolveLocalizedOpWikiFile(opWikiRoot!, localized.Value, out string? localizedPath))
                    {
                        AddOpWikiVariant(source, localized.Key, localized.Value, required: false, localizedPath);
                    }
                }

                continue;
            }

            string contentPath = source.ContentRoot == "repository"
                ? SparkyKnowledgeSourceCatalog.ResolveRepositoryFile(root, source.ContentPath)
                : SparkyKnowledgeSourceCatalog.ResolveLoreFile(loreRoot, source.ContentPath);
            string content = NormalizeText(File.ReadAllText(contentPath));
            EnsureApprovedKnowledgeText(content, source.Id);

            using var revisionHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            revisionHash.AppendData(Encoding.UTF8.GetBytes(content));
            foreach (var supportingPath in source.SourcePaths.OrderBy(path => path, StringComparer.Ordinal))
            {
                string fullPath = SparkyKnowledgeSourceCatalog.ResolveRepositoryFile(root, supportingPath);
                revisionHash.AppendData(Encoding.UTF8.GetBytes(Hash(File.ReadAllBytes(fullPath))));
            }

            string revision = Convert.ToHexString(revisionHash.GetHashAndReset());
            sourceHashes.Add(source.Id, revision);
            var chunks = SplitPassages(content);
            int passageStart = passages.Count;
            foreach (string chunk in chunks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(chunk))
                {
                    continue;
                }

                if (chunk.Length > SparkyKnowledgeIndexLimits.MaxPassageCharacters)
                {
                    throw new InvalidDataException($"A curated Sparky passage from '{source.Id}' exceeds the passage length limit.");
                }

                string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(chunk)));
                passages.Add(new SparkyKnowledgePassage(source.Id, source.Category, revision, hash, chunk, null, "curated"));
                totalCharacters += chunk.Length;
            }

            sourceFileCount++;
            sourceDiagnostics.Add(new SparkyKnowledgeSourceDiagnostic(
                source.Id,
                null,
                passages.Count - passageStart,
                content.Length,
                new Dictionary<string, int>(StringComparer.Ordinal)));
        }

        if (passages.Count > MaxPassages || totalCharacters > MaxBundleTextCharacters || sourceFileCount > MaxSourceFiles)
        {
            throw new InvalidDataException("The Sparky knowledge catalog exceeds the configured bundle size limits.");
        }

        var searchIndex = BuildSearchIndex(passages);
        return new SparkyKnowledgeIndexBuildResult(
            passages,
            searchIndex,
            sourceHashes,
            sourceDiagnostics,
            attributions,
            licenseNotices.Values.OrderBy(notice => notice.LicenseId, StringComparer.Ordinal).ToArray());

        void AddOpWikiVariant(SparkyKnowledgeSource source, int languageId, string relativePath, bool required, string? resolvedPath = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++sourceFileCount > MaxSourceFiles)
            {
                throw new InvalidDataException($"The Sparky source catalog exceeds the {MaxSourceFiles}-source-file limit.");
            }

            resolvedPath ??= required
                ? SparkyKnowledgeSourceCatalog.ResolveOpWikiFile(opWikiRoot!, relativePath)
                : throw new InvalidOperationException("A localized OPWiki path must be resolved before it is read.");

            byte[] rawBytes = File.ReadAllBytes(resolvedPath);
            string rawContent = Encoding.UTF8.GetString(rawBytes);
            EnsureApprovedKnowledgeText(rawContent, source.Id);
            EnsureNoUnreviewedOpWikiPageLicenseMetadata(rawContent, relativePath);
            SparkyMarkdownNormalizationResult normalized = SparkyKnowledgeMarkdownNormalizer.Normalize(rawContent);
            EnsureApprovedKnowledgeText(normalized.Text, source.Id);

            string variantId = $"{source.Id}-l{languageId}";
            string revision = Hash(rawBytes);
            sourceHashes.Add(variantId, revision);
            IReadOnlyList<string> chunks = SplitPassages(normalized.Text);
            int passageStart = passages.Count;
            foreach (string chunk in chunks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(chunk))
                {
                    continue;
                }

                if (chunk.Length > SparkyKnowledgeIndexLimits.MaxPassageCharacters)
                {
                    throw new InvalidDataException($"An OPWiki passage from '{variantId}' exceeds the passage length limit.");
                }

                string passageHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(chunk)));
                passages.Add(new SparkyKnowledgePassage(variantId, source.Category, revision, passageHash, chunk, languageId, "opwiki"));
                totalCharacters += chunk.Length;
            }

            sourceDiagnostics.Add(new SparkyKnowledgeSourceDiagnostic(
                variantId,
                languageId,
                passages.Count - passageStart,
                normalized.Text.Length,
                normalized.OmittedBlockKinds
                    .GroupBy(kind => kind, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal)));
            attributions.Add(new SparkyKnowledgeAttribution(
                variantId,
                OpWikiRepositoryId,
                relativePath,
                source.LicenseId!,
                source.AttributionText!,
                opWikiRepositoryRevision));
        }
    }

    internal static string? TryReadOpWikiRevision(string opWikiRoot)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = opWikiRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("rev-parse");
        startInfo.ArgumentList.Add("HEAD");

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            string revision = process.StandardOutput.ReadToEnd().Trim();
            _ = process.StandardError.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 && revision.Length is 40 or 64 && revision.All(Uri.IsHexDigit)
                ? revision.ToLowerInvariant()
                : null;
        }
        catch (Win32Exception)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public static SparkySearchIndex BuildSearchIndex(IReadOnlyList<SparkyKnowledgePassage> passages)
    {
        var tokenIndexes = new Dictionary<string, SortedSet<int>>(StringComparer.Ordinal);
        for (int passageIndex = 0; passageIndex < passages.Count; passageIndex++)
        {
            foreach (string token in Tokenize(passages[passageIndex].Text))
            {
                if (!tokenIndexes.TryGetValue(token, out var indexes))
                {
                    indexes = [];
                    tokenIndexes.Add(token, indexes);
                }

                indexes.Add(passageIndex);
            }
        }

        return new SparkySearchIndex(tokenIndexes.ToDictionary(
            entry => entry.Key,
            entry => (IReadOnlyList<int>)entry.Value.ToArray(),
            StringComparer.Ordinal), []);
    }

    private static IReadOnlyList<string> SplitPassages(string text)
    {
        var paragraphs = Regex.Split(text, @"\r?\n\s*\r?\n")
            .Select(paragraph => paragraph.Trim())
            .Where(paragraph => paragraph.Length > 0);
        var passages = new List<string>();
        var current = new StringBuilder();
        foreach (string paragraph in paragraphs)
        {
            if (paragraph.Length > SparkyKnowledgeIndexLimits.MaxPassageCharacters)
            {
                FlushCurrent();
                foreach (string sentence in Regex.Split(paragraph, @"(?<=[.!?])\s+"))
                {
                    AppendBounded(sentence);
                }

                continue;
            }

            if (current.Length > 0 && current.Length + paragraph.Length + 2 > TargetPassageCharacters)
            {
                FlushCurrent();
            }

            if (current.Length > 0)
            {
                current.AppendLine().AppendLine();
            }

            current.Append(paragraph);
        }

        FlushCurrent();
        return passages;

        void AppendBounded(string sentence)
        {
            sentence = sentence.Trim();
            if (sentence.Length == 0)
            {
                return;
            }

            if (sentence.Length > SparkyKnowledgeIndexLimits.MaxPassageCharacters)
            {
                for (int offset = 0; offset < sentence.Length; offset += SparkyKnowledgeIndexLimits.MaxPassageCharacters)
                {
                    passages.Add(sentence.Substring(offset, Math.Min(SparkyKnowledgeIndexLimits.MaxPassageCharacters, sentence.Length - offset)));
                }
            }
            else
            {
                passages.Add(sentence);
            }
        }

        void FlushCurrent()
        {
            if (current.Length > 0)
            {
                passages.Add(current.ToString());
                current.Clear();
            }
        }
    }

    private static IEnumerable<string> Tokenize(string text)
    {
        return WordPattern.Matches(text)
            .Select(match => match.Value.ToLowerInvariant())
            .Where(token => token.Length >= 3)
            .Distinct(StringComparer.Ordinal);
    }

    private static string NormalizeText(string value)
    {
        return value.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Trim();
    }

    private static string ReadOpWikiLicense(string opWikiRoot)
    {
        string path = SparkyKnowledgeSourceCatalog.ResolveOpWikiFile(opWikiRoot, "LICENSE");
        string text = File.ReadAllText(path);
        if (string.IsNullOrWhiteSpace(text) ||
            !text.Contains("Apache License", StringComparison.OrdinalIgnoreCase) ||
            !text.Contains("Version 2.0", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The OPWiki repository LICENSE file is not the expected Apache-2.0 notice.");
        }

        return text;
    }

    private static void EnsureNoUnreviewedOpWikiPageLicenseMetadata(string markdown, string relativePath)
    {
        string[] lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');
        if (lines.Length == 0 || !string.Equals(lines[0].Trim().TrimStart('\uFEFF'), "---", StringComparison.Ordinal))
        {
            return;
        }

        for (int index = 1; index < lines.Length; index++)
        {
            string line = lines[index].Trim();
            if (line is "---" or "...")
            {
                return;
            }

            Match match = OpWikiPageLicenseMetadataPattern.Match(lines[index]);
            if (match.Success)
            {
                throw new InvalidDataException(
                    $"OPWiki page '{relativePath}' contains page-level '{match.Groups["key"].Value}' metadata. Review its license and attribution before allowing this page into Sparky's knowledge bundle.");
            }
        }
    }

    private static void EnsureApprovedKnowledgeText(string text, string sourceId)
    {
        string[] forbiddenMarkers = [
            "password=", "password:", "bearer ", "private key", "connection string", "authorization token",
            "account id", "character id", "discord id", "select * from", "insert into", "update ", "delete from"
        ];
        if (text.Length > 250_000 || forbiddenMarkers.Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException($"Curated source '{sourceId}' contains a forbidden private-data or operational marker.");
        }
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
}
