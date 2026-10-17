using System.Globalization;
using System.Text.Json;

namespace Perpetuum.ItemStatsExporter;

internal sealed record SparkyKnowledgeSourceCatalog(IReadOnlyList<SparkyKnowledgeSource> Sources)
{
    public const int CurrentVersion = 2;
    private const int LegacyVersion = 1;
    private const int MaxAttributionCharacters = 500;
    private static readonly IReadOnlyDictionary<string, (string Category, string ContentPath)> ApprovedOpWikiArticles =
        new Dictionary<string, (string Category, string ContentPath)>(StringComparer.Ordinal)
        {
            ["opwiki-faq"] = ("mechanics", "content/features/faq.md"),
            ["opwiki-lore"] = ("lore", "content/features/lore.md"),
            ["opwiki-combat"] = ("mechanics", "content/features/combat.md"),
            ["opwiki-movement"] = ("mechanics", "content/features/movement.md"),
            ["opwiki-gathering"] = ("mechanics", "content/features/gathering.md"),
            ["opwiki-missions"] = ("mechanics", "content/features/missions.md"),
            ["opwiki-market"] = ("mechanics", "content/features/market.md")
        };
    private static readonly IReadOnlyDictionary<int, string> ApprovedOpWikiLocales = new Dictionary<int, string>
    {
        [2] = "de",
        [3] = "pt",
        [4] = "ru"
    };

    public static SparkyKnowledgeSourceCatalog Load(string repositoryRoot)
    {
        string fullRoot = Path.GetFullPath(repositoryRoot);
        string catalogPath = ResolveRepositoryFile(fullRoot, "tools/sparky-knowledge-sources.json");
        using var document = JsonDocument.Parse(File.ReadAllText(catalogPath));
        var root = document.RootElement;
        EnsureUniqueProperties(root, "The Sparky knowledge source catalog");

        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("version", out var versionElement) ||
            !versionElement.TryGetInt32(out int version) || version is not (LegacyVersion or CurrentVersion) ||
            !root.TryGetProperty("sources", out var sourcesElement) || sourcesElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("The Sparky knowledge source catalog has an unsupported or invalid schema.");
        }

        if (version == CurrentVersion)
        {
            EnsureOnlyProperties(root, "The Sparky knowledge source catalog", "version", "sources");
        }

        var sources = new List<SparkyKnowledgeSource>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in sourcesElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("The Sparky knowledge source catalog contains an invalid entry.");
            }

            EnsureUniqueProperties(element, "A Sparky knowledge source entry");
            if (version == CurrentVersion)
            {
                EnsureOnlyProperties(
                    element,
                    "A Sparky knowledge source entry",
                    "id", "category", "contentRoot", "contentPath", "sourcePaths",
                    "localizedContentPaths", "authority", "licenseId", "attributionText");
            }

            if (!element.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.String ||
                !element.TryGetProperty("category", out var categoryElement) || categoryElement.ValueKind != JsonValueKind.String ||
                !element.TryGetProperty("contentRoot", out var contentRootElement) || contentRootElement.ValueKind != JsonValueKind.String ||
                !element.TryGetProperty("contentPath", out var contentPathElement) || contentPathElement.ValueKind != JsonValueKind.String ||
                !element.TryGetProperty("sourcePaths", out var sourcePathsElement) || sourcePathsElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("The Sparky knowledge source catalog contains an invalid entry.");
            }

            string id = idElement.GetString()!.Trim();
            string category = categoryElement.GetString()!.Trim();
            string contentRoot = contentRootElement.GetString()!.Trim();
            string contentPath = NormalizeRelativePath(contentPathElement.GetString()!);
            if (contentRoot == "opwiki")
            {
                contentPath = NormalizeOpWikiRelativePath(contentPath);
            }

            string[] sourcePaths = sourcePathsElement.EnumerateArray()
                .Select(value => value.ValueKind == JsonValueKind.String
                    ? value.GetString()!
                    : throw new InvalidDataException($"The Sparky knowledge source '{id}' contains a non-string source path."))
                .Select(NormalizeRelativePath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            string authority = version == CurrentVersion ? ReadOptionalString(element, "authority") ?? "curated" : "curated";
            string? licenseId = version == CurrentVersion ? ReadOptionalString(element, "licenseId") : null;
            string? attributionText = version == CurrentVersion ? ReadOptionalString(element, "attributionText") : null;
            IReadOnlyDictionary<int, string>? localizedContentPaths = null;

            bool repositorySource = category == "mechanics" && contentRoot == "repository" &&
                                    contentPath.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && sourcePaths.Length > 0 &&
                                    sourcePaths.All(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
            bool loreSource = category == "lore" && contentRoot == "lore" &&
                              contentPath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) &&
                              !contentPath.Contains('/') && sourcePaths.Length == 0;
            bool opWikiSource = false;

            if (contentRoot == "opwiki")
            {
                if (version != CurrentVersion || category is not ("mechanics" or "lore") ||
                    !contentPath.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || sourcePaths.Length != 0 ||
                    authority != "opwiki" || !IsValidLicenseId(licenseId) || !IsValidAttributionText(attributionText))
                {
                    throw new InvalidDataException($"The Sparky OPWiki source '{id}' is not a valid attributed article entry.");
                }

                if (!element.TryGetProperty("localizedContentPaths", out var localizedElement))
                {
                    throw new InvalidDataException($"The Sparky OPWiki source '{id}' must declare its localized article paths.");
                }

                localizedContentPaths = ParseLocalizedContentPaths(localizedElement, id);
                if (!IsApprovedOpWikiArticle(id, category, contentPath, localizedContentPaths))
                {
                    throw new InvalidDataException($"The Sparky OPWiki source '{id}' is outside the reviewed FAQ, Lore, Combat, Movement, Gathering, Missions, and Market page/locale allowlist.");
                }

                opWikiSource = true;
            }
            else if (version == CurrentVersion &&
                     (element.TryGetProperty("localizedContentPaths", out _) || licenseId is not null || attributionText is not null || authority != "curated"))
            {
                throw new InvalidDataException($"The non-OPWiki Sparky source '{id}' contains unsupported OPWiki metadata.");
            }

            if (id.Length is < 1 or > 80 || !id.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_') ||
                !ids.Add(id) || (!repositorySource && !loreSource && !opWikiSource))
            {
                throw new InvalidDataException($"The Sparky knowledge source '{id}' is not an approved curated entry.");
            }

            if (contentRoot == "repository")
            {
                ResolveRepositoryFile(fullRoot, contentPath);
            }

            foreach (var sourcePath in sourcePaths)
            {
                ResolveRepositoryFile(fullRoot, sourcePath);
            }

            sources.Add(new SparkyKnowledgeSource(
                id,
                category,
                contentRoot,
                contentPath,
                sourcePaths,
                localizedContentPaths,
                authority,
                licenseId,
                attributionText));
        }

        if (sources.Count == 0)
        {
            throw new InvalidDataException("The Sparky knowledge source catalog has no approved sources.");
        }

        return new SparkyKnowledgeSourceCatalog(sources);
    }

    internal static string ResolveRepositoryFile(string repositoryRoot, string relativePath)
    {
        string normalized = NormalizeRelativePath(relativePath);
        string fullRoot = Path.GetFullPath(repositoryRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string fullPath = Path.GetFullPath(Path.Combine(fullRoot, normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
        {
            throw new InvalidDataException($"An allowlisted Sparky source is missing or resolves outside the repository: {normalized}");
        }

        string? current = fullPath;
        while (current is not null && !string.Equals(current, fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException("Sparky knowledge source paths must not traverse reparse points.");
            }

            current = Path.GetDirectoryName(current);
        }

        return fullPath;
    }

    internal static string ResolveLoreFile(string loreRoot, string fileName)
    {
        string normalized = NormalizeRelativePath(fileName);
        if (normalized.Contains('/') || !normalized.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Allowlisted lore sources must be direct-child .txt files.");
        }

        string fullRoot = Path.GetFullPath(loreRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!Directory.Exists(fullRoot) || (File.GetAttributes(fullRoot) & FileAttributes.ReparsePoint) != 0)
        {
            throw new DirectoryNotFoundException("The configured Sparky lore directory is missing or is a reparse point.");
        }

        string fullPath = Path.GetFullPath(Path.Combine(fullRoot, normalized));
        if (!fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
        {
            throw new InvalidDataException($"An allowlisted Sparky lore source is missing or resolves outside its configured directory: {normalized}");
        }

        if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("Sparky lore source files must not be reparse points.");
        }

        return fullPath;
    }

    internal static string ResolveOpWikiFile(string opWikiRoot, string relativePath)
    {
        if (!TryResolveOpWikiFile(opWikiRoot, relativePath, out string? fullPath))
        {
            throw new InvalidDataException($"The required allowlisted OPWiki article is missing: {NormalizeOpWikiRelativePath(relativePath)}");
        }

        return fullPath!;
    }

    internal static bool TryResolveLocalizedOpWikiFile(string opWikiRoot, string relativePath, out string? fullPath)
    {
        return TryResolveOpWikiFile(opWikiRoot, relativePath, out fullPath);
    }

    private static bool TryResolveOpWikiFile(string opWikiRoot, string relativePath, out string? fullPath)
    {
        string normalized = NormalizeOpWikiRelativePath(relativePath);
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(opWikiRoot));
        if (!Directory.Exists(fullRoot))
        {
            throw new DirectoryNotFoundException("The configured OPWiki repository root does not exist.");
        }

        if ((File.GetAttributes(fullRoot) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("The configured OPWiki repository root must not be a reparse point.");
        }

        string rootPrefix = fullRoot.EndsWith(Path.DirectorySeparatorChar) || fullRoot.EndsWith(Path.AltDirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;
        string candidate = Path.GetFullPath(Path.Combine(fullRoot, normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"An OPWiki article path resolves outside the configured repository: {normalized}");
        }

        string[] components = normalized.Split('/');
        string current = fullRoot;
        for (int index = 0; index < components.Length; index++)
        {
            current = Path.Combine(current, components[index]);
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(current);
            }
            catch (FileNotFoundException)
            {
                fullPath = null;
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                fullPath = null;
                return false;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException("OPWiki article paths must not traverse reparse points.");
            }

            if ((attributes & FileAttributes.Hidden) != 0)
            {
                throw new InvalidDataException("OPWiki article paths must not traverse hidden files or directories.");
            }

            bool isFinalComponent = index == components.Length - 1;
            bool isDirectory = (attributes & FileAttributes.Directory) != 0;
            if ((!isFinalComponent && !isDirectory) || (isFinalComponent && isDirectory))
            {
                throw new InvalidDataException($"The OPWiki article path has an invalid file or directory component: {normalized}");
            }
        }

        fullPath = current;
        return true;
    }

    private static IReadOnlyDictionary<int, string> ParseLocalizedContentPaths(JsonElement element, string sourceId)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"The localized article path map for '{sourceId}' must be an object keyed by game language ID.");
        }

        EnsureUniqueProperties(element, $"The localized article path map for '{sourceId}'");

        var paths = new Dictionary<int, string>();
        foreach (var property in element.EnumerateObject())
        {
            if (!int.TryParse(property.Name, NumberStyles.None, CultureInfo.InvariantCulture, out int languageId) ||
                languageId == 0 || languageId is not (2 or 3 or 4) ||
                !CustomDictionary.LanguageNames.ContainsKey(languageId) ||
                property.Value.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException($"The localized article path map for '{sourceId}' contains an unsupported language or path.");
            }

            string relativePath = NormalizeOpWikiRelativePath(property.Value.GetString()!);
            if (!relativePath.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || !paths.TryAdd(languageId, relativePath))
            {
                throw new InvalidDataException($"The localized article path map for '{sourceId}' contains a duplicate or non-Markdown path.");
            }
        }

        return paths;
    }

    private static bool IsApprovedOpWikiArticle(
        string id,
        string category,
        string contentPath,
        IReadOnlyDictionary<int, string> localizedContentPaths)
    {
        if (!ApprovedOpWikiArticles.TryGetValue(id, out var approved) ||
            !string.Equals(category, approved.Category, StringComparison.Ordinal) ||
            !string.Equals(contentPath, approved.ContentPath, StringComparison.OrdinalIgnoreCase) ||
            localizedContentPaths.Count != ApprovedOpWikiLocales.Count)
        {
            return false;
        }

        string fileName = contentPath[(contentPath.LastIndexOf('/') + 1)..];
        foreach (var (languageId, locale) in ApprovedOpWikiLocales)
        {
            string expectedPath = $"content/{locale}/features/{fileName}";
            if (!localizedContentPaths.TryGetValue(languageId, out string? localizedPath) ||
                !string.Equals(localizedPath, expectedPath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static string? ReadOptionalString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value))
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException($"The Sparky knowledge source field '{propertyName}' must be a string.");
        }

        return value.GetString()?.Trim();
    }

    private static bool IsValidLicenseId(string? licenseId) =>
        !string.IsNullOrWhiteSpace(licenseId) && licenseId.Length <= 80 &&
        char.IsAsciiLetterOrDigit(licenseId[0]) &&
        licenseId.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '+' or '-');

    private static bool IsValidAttributionText(string? attributionText) =>
        !string.IsNullOrWhiteSpace(attributionText) && attributionText.Length <= MaxAttributionCharacters &&
        !attributionText.Any(char.IsControl);

    private static string NormalizeOpWikiRelativePath(string path)
    {
        string normalized = NormalizeRelativePath(path);
        if (normalized.Split('/').Any(part =>
                part.StartsWith('.') || part.Contains(':') || part.EndsWith(' ') || part.EndsWith('.') ||
                part.IndexOfAny(['<', '>', '"', '|', '?', '*']) >= 0))
        {
            throw new InvalidDataException("OPWiki paths must use normalized relative file names without Windows special path components.");
        }

        return normalized;
    }

    private static string NormalizeRelativePath(string path)
    {
        string normalized = path.Replace('\\', '/').Trim();
        if (normalized.Length == 0 || Path.IsPathRooted(normalized) ||
            normalized.Split('/').Any(part => part.Length == 0 || part is "." or ".."))
        {
            throw new InvalidDataException("Sparky knowledge source paths must be normalized relative paths without traversal.");
        }

        return normalized;
    }

    private static void EnsureUniqueProperties(JsonElement element, string description)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{description} must be a JSON object.");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!names.Add(property.Name))
            {
                throw new InvalidDataException($"{description} contains a duplicate '{property.Name}' property.");
            }
        }
    }

    private static void EnsureOnlyProperties(JsonElement element, string description, params string[] allowedProperties)
    {
        var allowed = new HashSet<string>(allowedProperties, StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name))
            {
                throw new InvalidDataException($"{description} contains an unknown '{property.Name}' field.");
            }
        }
    }
}

internal sealed record SparkyKnowledgeSource(
    string Id,
    string Category,
    string ContentRoot,
    string ContentPath,
    IReadOnlyList<string> SourcePaths,
    IReadOnlyDictionary<int, string>? LocalizedContentPaths = null,
    string Authority = "curated",
    string? LicenseId = null,
    string? AttributionText = null);
