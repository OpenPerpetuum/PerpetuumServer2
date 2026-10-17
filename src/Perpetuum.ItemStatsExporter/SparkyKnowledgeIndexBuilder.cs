using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.ComponentModel;
using System.Net;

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
    private const int MaxSourceFiles = 256;
    private const int MaxPassages = 6000;
    private const int MaxBundleTextCharacters = 2_000_000;
    private const int TargetPassageCharacters = 1200;
    private const string OpWikiLicenseId = "Apache-2.0";
    private const string OpWikiRepositoryId = "openperpetuum/opwiki";
    private static readonly Regex WordPattern = new("[\\p{L}\\p{N}]{2,}", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex OpWikiPageLicenseMetadataPattern = new(
        @"^\s*(?<key>license(?:[_ -]?(?:id|exception))?|copyright|attribution)\s*:",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex OpWikiDeveloperNotesFooterPattern = new(
        @"^[^\r\n]*\bDeveloper notes:.*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Multiline);
    private static readonly Regex OpWikiTransportSourceFileReferencePattern = new(
        @"\s+(?:in|em|в)\s+TransportAssignment\.cs\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly IReadOnlyDictionary<int, Regex> OpWikiProbeReportIdentityPatterns = new Dictionary<int, Regex>
    {
        [0] = new(@"\(each contact's character ID and position\)", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase),
        [2] = new(@"\(Charakter-ID und Position jedes Kontakts\)", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase),
        [3] = new(@"\(ID de personagem de cada contato e sua posição\)", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase),
        [4] = new(@"\(ID персонажа и координаты каждого контакта\)", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)
    };
    private static readonly IReadOnlyDictionary<int, (string SectionHeading, string TrashHeading, string ReimbursementBullet, string GiftBullet)> OpWikiItemExcludedContentLabels =
        new Dictionary<int, (string, string, string, string)>
        {
            [0] = ("Trash & reimbursement", "Trash", "Reimburse an item", "Open a gift"),
            [2] = ("Müll & Rückerstattung", "Müll", "Gegenstand erstatten", "Ein Geschenk öffnen"),
            [3] = ("Lixo & reembolso", "Lixo", "Reembolsar um item", "Abrir um presente"),
            [4] = ("Уничтожение и компенсация", "Уничтожение", "Компенсировать предмет (Reimburse an item)", "Открыть подарок (Open a gift)")
        };
    private static readonly IReadOnlyDictionary<int, (string Assembly, string ActiveRobot, string SlotCategories)> OpWikiRobotSectionHeadings =
        new Dictionary<int, (string, string, string)>
        {
            [0] = ("How a robot is made", "The active robot", "Slot categories"),
            [2] = ("Wie ein Roboter aufgebaut ist", "Der aktive Roboter", "Slot-Kategorien"),
            [3] = ("Como um robô é construído", "O robô ativo", "Categorias de slots"),
            [4] = ("Из чего состоит робот", "Активный робот", "Категории слотов")
        };
    private static readonly IReadOnlyDictionary<int, string> OpWikiRobotSlotCompatibilitySentences =
        new Dictionary<int, string>
        {
            [0] = "A module only fits a slot whose category flags cover the module's own flags (see [slot categories](/features/fitting/#slot-categories)).",
            [2] = "Ein Modul passt nur in einen Slot, dessen Kategorie-Flags die Flags des Moduls abdecken (siehe [Slot-Kategorien](/de/features/fitting/#slot-kategorien)).",
            [3] = "Um módulo só cabe em um slot cujos sinalizadores de categoria englobem os próprios sinalizadores do módulo (veja [categorias de slots](/pt/features/fitting/#slot-categories)).",
            [4] = "Модуль подходит для слота только в том случае, если флаги категорий слота покрывают собственные флаги модуля (см. [категории слотов](/ru/features/fitting/#kategorii-slotov))."
        };
    private static readonly IReadOnlyDictionary<int, (string SlotsResources, string ModuleFamilies, string RulesOfThumb, string[] FamilyHeadings)> OpWikiModuleSectionHeadings =
        new Dictionary<int, (string, string, string, string[])>
        {
            [0] = ("Slots & resources", "The module families", "Rules of thumb", ["Weapons & ammo", "Defense", "Energy", "Electronics", "Electronic Warfare (EWar)", "Stealth & detection", "Energy Warfare (EnWar)", "Industrial", "NEXUS", "NOX", "Special-purpose"]),
            [2] = ("Slots & Ressourcen", "Die Modulfamilien", "Faustregeln", ["Waffen & Munition", "Verteidigung", "Energie", "Elektronik", "Electronic Warfare (EWar)", "Stealth & Detektion", "Energy Warfare (EnWar)", "Industrial", "NEXUS", "NOX", "Spezialzwecke"]),
            [3] = ("Slots e recursos", "As famílias de módulos", "Regras práticas", ["Armas e munição", "Defesa", "Energia", "Eletrônicos", "Guerra Eletrônica (EWar)", "Furtividade e detecção", "Guerra de Energia (EnWar)", "Industrial", "NEXUS", "NOX", "Propósito especial"]),
            [4] = ("Слоты и ресурсы", "Семейства модулей", "Практические правила", ["Оружие и боеприпасы", "Защита", "Энергетика", "Электроника", "Радиоэлектронная борьба (РЭБ / EWar)", "Маскировка и обнаружение", "Энергетическая война (EnWar)", "Промышленность", "NEXUS", "NOX", "Специальное назначение"])
        };
    private static readonly IReadOnlyDictionary<int, (string[] Sections, int[] IncludedSectionIndices)> OpWikiGettingStartedSectionHeadings =
        new Dictionary<int, (string[], int[])>
        {
            [0] = (["Get the game", "Watch first", "Creating a character", "Your first robot", "Character settings", "Leaving / re-entering", "The tutorial", "Survival", "What to do next"], [2, 3, 6]),
            [2] = (["Spiel holen", "Zuerst ansehen", "Charakter erstellen", "Dein erster Roboter", "Charaktereinstellungen", "Verlassen / Erneut betreten", "Das Tutorial", "Überleben", "Was als Nächstes zu tun ist"], [2, 3, 6]),
            [3] = (["Obtenha o jogo", "Assista primeiro", "Criando um personagem", "Seu primeiro robô", "Configurações do personagem", "Saindo / retornando", "O tutorial", "Sobrevivência", "O que fazer a seguir"], [2, 3, 6]),
            [4] = (["Получение игры", "Рекомендуется посмотреть", "Создание персонажа", "Ваш первый робот", "Настройки персонажа", "Выход и повторный вход", "Обучение (Tutorial)", "Выживание", "Что делать дальше"], [2, 3, 6])
        };
    private static readonly IReadOnlyDictionary<int, (string Extraction, string SpawnLocations, string MadeFrom)> OpWikiOreSectionHeadings =
        new Dictionary<int, (string, string, string)>
        {
            [0] = ("Extraction", "Where it spawns", "Made from it"),
            [2] = ("Förderung", "Fundorte", "Daraus hergestellt"),
            [3] = ("Extração", "Onde surge", "Fabricado a partir disso"),
            [4] = ("Добыча", "Месторождения", "Производится из этого")
        };
    private static readonly IReadOnlyDictionary<int, string> OpWikiOreNoZoneConfigurationStatements =
        new Dictionary<int, string>
        {
            [0] = "This ore has no zone node configuration — it is not regenerated in any zone (it exists as a material for production and missions).",
            [2] = "Dieses Erz hat keine Zonenknotenkonfiguration — es wird in keiner Zone regeneriert (es existiert als Material für Produktion und Missionen).",
            [3] = "Este minério não tem configuração de nós de zona — não é regenerado em nenhuma zona (existe como material para produção e missões).",
            [4] = "У этой руды нет конфигурации узлов зоны — она не восстанавливается ни в одной зоне (существует как материал для производства и миссий)."
        };
    private static readonly IReadOnlyDictionary<int, (string Title, string[] Sections)> OpWikiProtectionSectionHeadings =
        new Dictionary<int, (string, string[])>
        {
            [0] = ("Protection levels", ["Alpha — protected", "Beta — open PvP, standard terrain", "Gamma — open PvP, terraformable", "What this changes for a player"]),
            [2] = ("Schutzstufen", ["Alpha — geschützt", "Beta — offenes PvP, Standardgelände", "Gamma — offenes PvP, terraformbar", "Was das für Spieler ändert"]),
            [3] = ("Níveis de proteção", ["Alfa — protegida", "Beta — PvP aberto, terreno padrão", "Gama — PvP aberto, terraformável", "O que isso muda para o jogador"]),
            [4] = ("Уровни защиты", ["Альфа — защищенная", "Бета — открытое PvP, стандартный рельеф", "Гамма — открытое PvP, терраформируемая", "Что это меняет для игрока"])
        };
    private static readonly IReadOnlyDictionary<int, (string Title, string[] Sections, string[] Subsections)> OpWikiZoneGenerationHeadings =
        new Dictionary<int, (string, string[], string[])>
        {
            [0] = ("Zone resource generation", ["The zone's resource configuration", "Ore nodes", "Plants"], ["How a node is placed", "How a node is consumed", "The plant scan", "How a new plant is chosen", "What this means for players"]),
            [2] = ("Zonen-Ressourcengenerierung", ["Die Ressourcenkonfiguration der Zone", "Erzknoten", "Pflanzen"], ["Wie ein Knoten platziert wird", "Wie ein Knoten verbraucht wird", "Der Pflanzenscan", "Wie eine neue Pflanze ausgewählt wird", "Was das für Spieler bedeutet"]),
            [3] = ("Geração de recursos da zona", ["A configuração de recursos da zona", "Jazidas de minério", "Plantas"], ["Como um nó é posicionado", "Como um nó é consumido", "A varredura de plantas", "Como uma nova planta é escolhida", "O que isso significa para os jogadores"]),
            [4] = ("Генерация ресурсов зоны", ["Конфигурация ресурсов зоны", "Рудные узлы", "Растения"], ["Как размещается узел", "Как вырабатывается узел", "Сканирование растительности", "Как выбирается новое растение", "Что это значит для игроков"])
        };
    private static readonly IReadOnlyDictionary<int, (string Title, string[] Sections)> OpWikiClientSetupHeadings =
        new Dictionary<int, (string, string[])>
        {
            [0] = ("Client & PC setup", ["The rules first", "Windows: multiple clients", "Linux: multiple clients", "UI scaling", "Launching without admin rights"]),
            [2] = ("Client- & PC-Einrichtung", ["Die Regeln zuerst", "Windows: Mehrere Clients", "Linux: Mehrere Clients", "UI-Skalierung", "Starten ohne Administratorrechte"]),
            [3] = ("Configuração do cliente e do PC", ["As regras primeiro", "Windows: múltiplos clientes", "Linux: múltiplos clientes", "Dimensionamento de interface (UI)", "Inicializando sem privilégios de administrador"]),
            [4] = ("Настройка клиента и ПК", ["Сначала о правилах", "Windows: запуск нескольких клиентов", "Linux: запуск нескольких клиентов", "Масштабирование интерфейса", "Запуск без прав администратора"])
        };
    private static readonly Regex OpWikiOreGeoScanDefinitionRowPattern = new(
        @"(?m)^\|[^\r\n]*\bdefinition\s+\d+\b[^\r\n]*\|[ \t]*(?:\r?\n|$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex OpWikiOreGeoScanDefinitionIdentifierPattern = new(
        @"\bdefinition\s+\d+\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex SqlUpdateStatementPattern = new(
        @"\bUPDATE\s+[^\s;]+\s+SET\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex OpWikiGeneratedCardsContainerPattern = new(
        "<div\\s+class=[\\\"']ext-cards[\\\"']\\s*>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex OpWikiGeneratedCardsDivTagPattern = new(
        @"</?div\b[^>]*>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex OpWikiGeneratedCardOpeningPattern = new(
        "<div\\b[^>]*\\bclass\\s*=[\\\"']ext-card[\\\"'][^>]*>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex OpWikiGeneratedCardPattern = new(
        "<div\\s+class=[\\\"']ext-card[\\\"']\\s*>\\s*" +
        "<div\\s+class=[\\\"']ext-card-name[\\\"']\\s*>(?<name>.*?)</div>\\s*" +
        "<div\\s+class=[\\\"']ext-card-meta[\\\"']\\s*>(?<metadata>.*?)</div>\\s*" +
        "<div\\s+class=[\\\"']ext-card-prereq[\\\"']\\s*>(?<prerequisites>.*?)</div>\\s*</div>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline);
    private static readonly Regex OpWikiGeneratedCardInlineHtmlPattern = new(
        @"</?[A-Za-z][^>]*>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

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

            if (source.ContentRoot == "repository" && source.LocalizedContentPaths is { Count: > 0 } localizedContentPaths)
            {
                if (!availableLanguageIds.Contains(0))
                {
                    throw new InvalidDataException($"The localized curated source '{source.Id}' requires English (language ID 0) as its base variant.");
                }

                AddCuratedVariant(source, 0, source.ContentPath);
                foreach (var localized in localizedContentPaths.OrderBy(entry => entry.Key))
                {
                    if (availableLanguageIds.Contains(localized.Key))
                    {
                        AddCuratedVariant(source, localized.Key, localized.Value);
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
            string largestPassageSources = string.Join(", ", sourceDiagnostics
                .OrderByDescending(diagnostic => diagnostic.PassageCount)
                .Take(8)
                .Select(diagnostic => $"{diagnostic.SourceId}={diagnostic.PassageCount}"));
            throw new InvalidDataException(
                $"The Sparky knowledge catalog exceeds the configured bundle size limits: " +
                $"passages={passages.Count}/{MaxPassages}, textCharacters={totalCharacters}/{MaxBundleTextCharacters}, " +
                $"sourceFiles={sourceFileCount}/{MaxSourceFiles}. Largest passage sources: {largestPassageSources}.");
        }

        var searchIndex = BuildSearchIndex(passages);
        return new SparkyKnowledgeIndexBuildResult(
            passages,
            searchIndex,
            sourceHashes,
            sourceDiagnostics,
            attributions,
            licenseNotices.Values.OrderBy(notice => notice.LicenseId, StringComparer.Ordinal).ToArray());

        void AddCuratedVariant(SparkyKnowledgeSource source, int languageId, string relativePath)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++sourceFileCount > MaxSourceFiles)
            {
                throw new InvalidDataException($"The Sparky source catalog exceeds the {MaxSourceFiles}-source-file limit.");
            }

            string resolvedPath = SparkyKnowledgeSourceCatalog.ResolveRepositoryFile(root, relativePath);
            string content = NormalizeText(File.ReadAllText(resolvedPath));
            EnsureApprovedKnowledgeText(content, source.Id);

            using var revisionHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            revisionHash.AppendData(Encoding.UTF8.GetBytes(content));
            foreach (string supportingPath in source.SourcePaths.OrderBy(path => path, StringComparer.Ordinal))
            {
                string fullPath = SparkyKnowledgeSourceCatalog.ResolveRepositoryFile(root, supportingPath);
                revisionHash.AppendData(Encoding.UTF8.GetBytes(Hash(File.ReadAllBytes(fullPath))));
            }

            string revision = Convert.ToHexString(revisionHash.GetHashAndReset());
            string variantId = $"{source.Id}-l{languageId}";
            sourceHashes.Add(variantId, revision);
            int passageStart = passages.Count;
            foreach (string chunk in SplitPassages(content))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(chunk))
                {
                    continue;
                }

                if (chunk.Length > SparkyKnowledgeIndexLimits.MaxPassageCharacters)
                {
                    throw new InvalidDataException($"A localized curated Sparky passage from '{variantId}' exceeds the passage length limit.");
                }

                string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(chunk)));
                passages.Add(new SparkyKnowledgePassage(variantId, source.Category, revision, hash, chunk, languageId, "curated"));
                totalCharacters += chunk.Length;
            }

            sourceDiagnostics.Add(new SparkyKnowledgeSourceDiagnostic(
                variantId,
                languageId,
                passages.Count - passageStart,
                content.Length,
                new Dictionary<string, int>(StringComparer.Ordinal)));
        }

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
            string sourceContent = source.Id == "opwiki-probes"
                ? RemoveOpWikiProbeReportIdentityDetails(rawContent, languageId)
                : rawContent;
            string contentForNormalization = source.Id switch
            {
                "opwiki-extensions" => ExtractOpWikiGeneratedCards(rawContent, source.Id, "Extension", "prerequisites"),
                "opwiki-sparks" => ExtractOpWikiGeneratedCards(rawContent, source.Id, "Spark", "details"),
                "opwiki-items" => RemoveOpWikiItemExcludedContent(sourceContent, languageId),
                "opwiki-robots" => ExtractOpWikiRobotSections(sourceContent, languageId),
                "opwiki-modules" => ExtractOpWikiModuleFamilies(sourceContent, languageId),
                "opwiki-getting-started" => ExtractOpWikiGettingStartedSections(sourceContent, languageId),
                "opwiki-client-setup" => ExtractOpWikiClientSetupSections(sourceContent, languageId),
                "opwiki-protection" => ExtractOpWikiProtectionSections(sourceContent, languageId),
                "opwiki-zone-generation" => ExtractOpWikiZoneGeneration(sourceContent, languageId),
                _ when source.Id.StartsWith("opwiki-ore-", StringComparison.Ordinal) => ExtractOpWikiOreSections(sourceContent, languageId),
                _ => sourceContent
            };
            string preflightContent = source.Id is "opwiki-probes" or "opwiki-items" or "opwiki-modules" or "opwiki-getting-started" or "opwiki-client-setup" or "opwiki-protection" or "opwiki-zone-generation" ||
                                     source.Id.StartsWith("opwiki-ore-", StringComparison.Ordinal)
                ? SparkyKnowledgeMarkdownNormalizer.Normalize(contentForNormalization).Text
                : contentForNormalization;
            EnsureApprovedKnowledgeText(preflightContent, source.Id);
            EnsureNoUnreviewedOpWikiPageLicenseMetadata(rawContent, relativePath);
            SparkyMarkdownNormalizationResult normalized = SparkyKnowledgeMarkdownNormalizer.Normalize(contentForNormalization);
            string normalizedText = normalized.Text;
            if (source.Id.StartsWith("opwiki-ore-", StringComparison.Ordinal) &&
                OpWikiOreGeoScanDefinitionIdentifierPattern.IsMatch(normalizedText))
            {
                throw new InvalidDataException($"The OPWiki Ore page '{relativePath}' contains an internal geo-scan definition identifier after filtering.");
            }

            if (source.Id == "opwiki-transport")
            {
                MatchCollection implementationReferences = OpWikiTransportSourceFileReferencePattern.Matches(normalizedText);
                if (implementationReferences.Count != 1)
                {
                    throw new InvalidDataException(
                        $"The OPWiki Transport article '{relativePath}' must contain exactly one reviewed implementation-file reference.");
                }

                normalizedText = OpWikiTransportSourceFileReferencePattern.Replace(normalizedText, string.Empty);
            }

            if (source.Id is "opwiki-research" or "opwiki-intrusion")
            {
                Match developerNotesFooter = OpWikiDeveloperNotesFooterPattern.Match(normalizedText);
                if (developerNotesFooter.Success)
                {
                    normalizedText = normalizedText[..developerNotesFooter.Index].TrimEnd();
                }

                if (OpWikiDeveloperNotesFooterPattern.IsMatch(normalizedText))
                {
                    throw new InvalidDataException($"The OPWiki '{source.Id}' developer-notes footer was not fully removed.");
                }
            }

            EnsureApprovedKnowledgeText(normalizedText, source.Id);

            string variantId = $"{source.Id}-l{languageId}";
            string revision = Hash(rawBytes);
            sourceHashes.Add(variantId, revision);
            IReadOnlyList<string> chunks = SplitPassages(normalizedText);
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
                normalizedText.Length,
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

    private static string RemoveOpWikiProbeReportIdentityDetails(string content, int languageId)
    {
        if (!OpWikiProbeReportIdentityPatterns.TryGetValue(languageId, out Regex? pattern))
        {
            throw new InvalidDataException($"The OPWiki Probes page has no reviewed identity-detail filter for language {languageId}.");
        }

        MatchCollection matches = pattern.Matches(content);
        if (matches.Count != 1)
        {
            throw new InvalidDataException("The OPWiki Probes page must contain exactly one reviewed per-contact identity-and-position detail.");
        }

        return pattern.Replace(content, string.Empty);
    }

    private static string RemoveOpWikiItemExcludedContent(string content, int languageId)
    {
        if (!OpWikiItemExcludedContentLabels.TryGetValue(languageId, out var labels))
        {
            throw new InvalidDataException($"The OPWiki Items page has no reviewed exclusion rules for language {languageId}.");
        }

        var headingPattern = new Regex(
            $"(?m)^##[ \\t]+{Regex.Escape(labels.SectionHeading)}[ \\t]*\\r?$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        MatchCollection headingMatches = headingPattern.Matches(content);
        if (headingMatches.Count != 1)
        {
            throw new InvalidDataException("The OPWiki Items page must contain exactly one reviewed trash/reimbursement heading.");
        }

        string filtered = headingPattern.Replace(content, $"## {labels.TrashHeading}", 1);
        filtered = RemoveReviewedOpWikiItemBullet(filtered, labels.ReimbursementBullet, "staff reimbursement");
        filtered = RemoveReviewedOpWikiItemBullet(filtered, labels.GiftBullet, "exact gift-pool contents");
        return filtered;
    }

    private static string ExtractOpWikiRobotSections(string content, int languageId)
    {
        if (!OpWikiRobotSectionHeadings.TryGetValue(languageId, out var headings))
        {
            throw new InvalidDataException($"The OPWiki Robots page has no reviewed section rules for language {languageId}.");
        }

        var headingPattern = new Regex(
            "(?m)^##[ \\t]+(?<heading>[^\\r\\n]+)[ \\t]*\\r?$",
            RegexOptions.CultureInvariant);
        MatchCollection matches = headingPattern.Matches(content);
        var sections = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int index = 0; index < matches.Count; index++)
        {
            Match headingMatch = matches[index];
            string heading = headingMatch.Groups["heading"].Value.Trim();
            string bodyStart = content[(headingMatch.Index + headingMatch.Length)..];
            int nextHeadingIndex = index + 1 < matches.Count ? matches[index + 1].Index - (headingMatch.Index + headingMatch.Length) : bodyStart.Length;
            string sectionBody = bodyStart[..nextHeadingIndex].Trim();
            if (!sections.TryAdd(heading, sectionBody))
            {
                throw new InvalidDataException($"The OPWiki Robots page contains duplicate section '{heading}'.");
            }
        }

        if (matches.Count != 3 ||
            !sections.ContainsKey(headings.SlotCategories) ||
            !sections.TryGetValue(headings.Assembly, out string? assembly) ||
            !sections.TryGetValue(headings.ActiveRobot, out string? activeRobot) ||
            string.IsNullOrWhiteSpace(assembly) || string.IsNullOrWhiteSpace(activeRobot))
        {
            throw new InvalidDataException($"The OPWiki Robots page is missing a reviewed assembly or active-robot section for language {languageId}.");
        }

        assembly = RemoveReviewedOpWikiRobotSlotCompatibilitySentence(assembly, languageId);
        return $"## {headings.Assembly}\n\n{assembly}\n\n## {headings.ActiveRobot}\n\n{activeRobot}";
    }

    private static string RemoveReviewedOpWikiRobotSlotCompatibilitySentence(string content, int languageId)
    {
        if (!OpWikiRobotSlotCompatibilitySentences.TryGetValue(languageId, out string? sentence))
        {
            throw new InvalidDataException($"The OPWiki Robots page has no reviewed slot-compatibility exclusion for language {languageId}.");
        }

        string pattern = string.Join("\\s+", sentence.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
        var regex = new Regex(pattern, RegexOptions.CultureInvariant);
        MatchCollection matches = regex.Matches(content);
        if (matches.Count != 1)
        {
            throw new InvalidDataException("The OPWiki Robots page must contain exactly one reviewed slot-compatibility sentence.");
        }

        return regex.Replace(content, string.Empty, 1).Trim();
    }

    private static string ExtractOpWikiModuleFamilies(string content, int languageId)
    {
        if (!OpWikiModuleSectionHeadings.TryGetValue(languageId, out var headings))
        {
            throw new InvalidDataException($"The OPWiki Modules page has no reviewed section rules for language {languageId}.");
        }

        var sectionPattern = new Regex(
            "(?m)^##[ \\t]+(?<heading>[^\\r\\n]+)[ \\t]*\\r?$",
            RegexOptions.CultureInvariant);
        MatchCollection sections = sectionPattern.Matches(content);
        string[] expectedSections = [headings.SlotsResources, headings.ModuleFamilies, headings.RulesOfThumb];
        if (sections.Count != expectedSections.Length ||
            !sections.Cast<Match>().Select(match => match.Groups["heading"].Value.Trim()).SequenceEqual(expectedSections, StringComparer.Ordinal))
        {
            throw new InvalidDataException($"The OPWiki Modules page must contain the three reviewed sections in order for language {languageId}.");
        }

        Match familySection = sections[1];
        int sectionStart = familySection.Index;
        int sectionEnd = sections[2].Index;
        string sectionContent = content[sectionStart..sectionEnd].Trim();
        var familyPattern = new Regex(
            "(?m)^###[ \\t]+(?<heading>[^\\r\\n]+)[ \\t]*\\r?$",
            RegexOptions.CultureInvariant);
        string[] actualFamilies = familyPattern.Matches(sectionContent)
            .Cast<Match>()
            .Select(match => match.Groups["heading"].Value.Trim())
            .ToArray();
        if (!actualFamilies.SequenceEqual(headings.FamilyHeadings, StringComparer.Ordinal))
        {
            throw new InvalidDataException($"The OPWiki Modules page has changed its reviewed module-family sections for language {languageId}.");
        }

        return sectionContent;
    }

    private static string ExtractOpWikiGettingStartedSections(string content, int languageId)
    {
        if (!OpWikiGettingStartedSectionHeadings.TryGetValue(languageId, out var headings))
        {
            throw new InvalidDataException($"The OPWiki Getting started page has no reviewed section rules for language {languageId}.");
        }

        var sectionPattern = new Regex(
            "(?m)^##[ \\t]+(?<heading>[^\\r\\n]+)[ \\t]*\\r?$",
            RegexOptions.CultureInvariant);
        MatchCollection sections = sectionPattern.Matches(content);
        string[] actualHeadings = sections.Cast<Match>()
            .Select(match => match.Groups["heading"].Value.Trim())
            .ToArray();
        if (!actualHeadings.SequenceEqual(headings.Sections, StringComparer.Ordinal))
        {
            throw new InvalidDataException($"The OPWiki Getting started page has changed its reviewed section headings for language {languageId}.");
        }

        var selectedSections = new List<string>(headings.IncludedSectionIndices.Length);
        foreach (int index in headings.IncludedSectionIndices)
        {
            Match heading = sections[index];
            int bodyEnd = index + 1 < sections.Count ? sections[index + 1].Index : content.Length;
            selectedSections.Add(content[heading.Index..bodyEnd].Trim());
        }

        return string.Join("\n\n", selectedSections);
    }

    private static string ExtractOpWikiClientSetupSections(string content, int languageId)
    {
        if (!OpWikiClientSetupHeadings.TryGetValue(languageId, out var headings))
        {
            throw new InvalidDataException($"The OPWiki Client & PC setup page has no reviewed section rules for language {languageId}.");
        }

        MatchCollection titles = Regex.Matches(content, "(?m)^#[ \\t]+(?<title>[^\\r\\n]+)[ \\t]*\\r?$", RegexOptions.CultureInvariant);
        if (titles.Count != 1 || !string.Equals(titles[0].Groups["title"].Value.Trim(), headings.Title, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"The OPWiki Client & PC setup page has changed its reviewed title for language {languageId}.");
        }

        var sectionPattern = new Regex("(?m)^##[ \\t]+(?<heading>[^\\r\\n]+)[ \\t]*\\r?$", RegexOptions.CultureInvariant);
        MatchCollection sections = sectionPattern.Matches(content);
        string[] actualHeadings = sections.Cast<Match>()
            .Select(match => match.Groups["heading"].Value.Trim())
            .ToArray();
        if (!actualHeadings.SequenceEqual(headings.Sections, StringComparer.Ordinal) ||
            Regex.IsMatch(content, "(?m)^#{3,6}[ \\t]+", RegexOptions.CultureInvariant))
        {
            throw new InvalidDataException($"The OPWiki Client & PC setup page has changed its reviewed section headings for language {languageId}.");
        }

        var selectedSections = new List<string>(headings.Sections.Length - 1);
        for (int index = 1; index < headings.Sections.Length; index++)
        {
            Match heading = sections[index];
            int sectionEnd = index + 1 < sections.Count ? sections[index + 1].Index : content.Length;
            string sectionContent = content[heading.Index..sectionEnd].Trim();
            if (string.IsNullOrWhiteSpace(sectionContent))
            {
                throw new InvalidDataException($"The OPWiki Client & PC setup page contains an empty reviewed section for language {languageId}.");
            }

            selectedSections.Add(sectionContent);
        }

        return string.Join("\n\n", selectedSections);
    }

    private static string ExtractOpWikiProtectionSections(string content, int languageId)
    {
        if (!OpWikiProtectionSectionHeadings.TryGetValue(languageId, out var headings))
        {
            throw new InvalidDataException($"The OPWiki Protection levels page has no reviewed section rules for language {languageId}.");
        }

        var headingPattern = new Regex(
            "(?m)^##[ \\t]+(?<heading>[^\\r\\n]+)[ \\t]*\\r?$",
            RegexOptions.CultureInvariant);
        MatchCollection sections = headingPattern.Matches(content);
        string[] actualHeadings = sections.Cast<Match>()
            .Select(match => match.Groups["heading"].Value.Trim())
            .ToArray();
        MatchCollection titles = Regex.Matches(content, "(?m)^#[ \\t]+(?<title>[^\\r\\n]+)[ \\t]*\\r?$", RegexOptions.CultureInvariant);
        if (titles.Count != 1 || !string.Equals(titles[0].Groups["title"].Value.Trim(), headings.Title, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"The OPWiki Protection levels page has changed its reviewed title for language {languageId}.");
        }

        if (!actualHeadings.SequenceEqual(headings.Sections, StringComparer.Ordinal))
        {
            throw new InvalidDataException($"The OPWiki Protection levels page has changed its reviewed section headings for language {languageId}.");
        }

        var selectedSections = new List<string>(headings.Sections.Length);
        string introduction = content[..sections[0].Index].Trim();
        if (string.IsNullOrWhiteSpace(introduction))
        {
            throw new InvalidDataException($"The OPWiki Protection levels page is missing its reviewed introduction for language {languageId}.");
        }

        selectedSections.Add(introduction);
        for (int index = 0; index < headings.Sections.Length - 1; index++)
        {
            Match heading = sections[index];
            int sectionEnd = sections[index + 1].Index;
            string sectionContent = content[heading.Index..sectionEnd].Trim();
            if (string.IsNullOrWhiteSpace(sectionContent))
            {
                throw new InvalidDataException($"The OPWiki Protection levels page has an empty reviewed section for language {languageId}.");
            }

            selectedSections.Add(sectionContent);
        }

        return string.Join("\n\n", selectedSections);
    }

    private static string ExtractOpWikiZoneGeneration(string content, int languageId)
    {
        if (!OpWikiZoneGenerationHeadings.TryGetValue(languageId, out var headings))
        {
            throw new InvalidDataException($"The OPWiki Zone resource generation page has no reviewed heading rules for language {languageId}.");
        }

        MatchCollection titles = Regex.Matches(content, "(?m)^#[ \\t]+(?<title>[^\\r\\n]+)[ \\t]*\\r?$", RegexOptions.CultureInvariant);
        if (titles.Count != 1 || !string.Equals(titles[0].Groups["title"].Value.Trim(), headings.Title, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"The OPWiki Zone resource generation page has changed its reviewed title for language {languageId}.");
        }

        var sectionPattern = new Regex("(?m)^##[ \\t]+(?<heading>[^\\r\\n]+)[ \\t]*\\r?$", RegexOptions.CultureInvariant);
        string[] actualSections = sectionPattern.Matches(content)
            .Cast<Match>()
            .Select(match => match.Groups["heading"].Value.Trim())
            .ToArray();
        if (!actualSections.SequenceEqual(headings.Sections, StringComparer.Ordinal))
        {
            throw new InvalidDataException($"The OPWiki Zone resource generation page has changed its reviewed sections for language {languageId}.");
        }

        var subsectionPattern = new Regex("(?m)^###[ \\t]+(?<heading>[^\\r\\n]+)[ \\t]*\\r?$", RegexOptions.CultureInvariant);
        string[] actualSubsections = subsectionPattern.Matches(content)
            .Cast<Match>()
            .Select(match => match.Groups["heading"].Value.Trim())
            .ToArray();
        if (!actualSubsections.SequenceEqual(headings.Subsections, StringComparer.Ordinal) ||
            Regex.IsMatch(content, "(?m)^#{4,6}[ \\t]+", RegexOptions.CultureInvariant))
        {
            throw new InvalidDataException($"The OPWiki Zone resource generation page has changed its reviewed subsections for language {languageId}.");
        }

        return content;
    }

    private static string ExtractOpWikiOreSections(string content, int languageId)
    {
        if (!OpWikiOreSectionHeadings.TryGetValue(languageId, out var headings) ||
            !OpWikiOreNoZoneConfigurationStatements.TryGetValue(languageId, out string? noZoneStatement))
        {
            throw new InvalidDataException($"The OPWiki Ores pages have no reviewed section rules for language {languageId}.");
        }

        var sectionPattern = new Regex(
            "(?m)^##[ \\t]+(?<heading>[^\\r\\n]+)[ \\t]*\\r?$",
            RegexOptions.CultureInvariant);
        MatchCollection sections = sectionPattern.Matches(content);
        string[] actualHeadings = sections.Cast<Match>()
            .Select(match => match.Groups["heading"].Value.Trim())
            .ToArray();
        MatchCollection titles = Regex.Matches(content, "(?m)^#[ \\t]+[^\\r\\n]+[ \\t]*\\r?$", RegexOptions.CultureInvariant);
        if (titles.Count != 1)
        {
            throw new InvalidDataException("The OPWiki Ore page must contain exactly one reviewed article title.");
        }

        string articleTitle = titles[0].Value.Trim();
        string[][] allowedHeadings =
        [
            [headings.Extraction],
            [headings.Extraction, headings.SpawnLocations],
            [headings.Extraction, headings.MadeFrom],
            [headings.Extraction, headings.SpawnLocations, headings.MadeFrom]
        ];
        if (!allowedHeadings.Any(expected => actualHeadings.SequenceEqual(expected, StringComparer.Ordinal)))
        {
            throw new InvalidDataException($"The OPWiki Ore page has changed its reviewed section headings for language {languageId}.");
        }

        bool hasSpawnLocations = actualHeadings.Contains(headings.SpawnLocations, StringComparer.Ordinal);
        MatchCollection noZoneMatches = Regex.Matches(content, Regex.Escape(noZoneStatement), RegexOptions.CultureInvariant);
        if ((hasSpawnLocations && noZoneMatches.Count != 0) || (!hasSpawnLocations && noZoneMatches.Count != 1))
        {
            throw new InvalidDataException("The OPWiki Ore page's spawn section and no-zone statement are inconsistent.");
        }

        int selectedSectionCount = hasSpawnLocations ? 2 : 1;
        var selectedSections = new List<string>(selectedSectionCount + (hasSpawnLocations ? 0 : 1));
        for (int index = 0; index < selectedSectionCount; index++)
        {
            Match heading = sections[index];
            int sectionEnd = index + 1 < sections.Count ? sections[index + 1].Index : content.Length;
            string sectionContent = content[heading.Index..sectionEnd].Trim();
            if (index == 0)
            {
                MatchCollection geoScanRows = OpWikiOreGeoScanDefinitionRowPattern.Matches(sectionContent);
                if (geoScanRows.Count > 1)
                {
                    throw new InvalidDataException("The OPWiki Ore extraction table contains multiple geo-scan definition rows.");
                }

                sectionContent = OpWikiOreGeoScanDefinitionRowPattern.Replace(sectionContent, string.Empty);
            }

            selectedSections.Add($"{articleTitle}\n\n{sectionContent}");
        }

        if (!hasSpawnLocations)
        {
            selectedSections.Add($"{articleTitle}: {noZoneStatement}");
        }

        return string.Join("\n\n", selectedSections);
    }

    private static string RemoveReviewedOpWikiItemBullet(string content, string label, string excludedContent)
    {
        var pattern = new Regex(
            $"(?m)^-[ \\t]+\\*\\*{Regex.Escape(label)}\\*\\*[^\\r\\n]*(?:\\r?\\n[ \\t]{{2,}}[^\\r\\n]*)*",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        MatchCollection matches = pattern.Matches(content);
        if (matches.Count != 1)
        {
            throw new InvalidDataException($"The OPWiki Items page must contain exactly one reviewed {excludedContent} block.");
        }

        return pattern.Replace(content, string.Empty, 1);
    }

    private static string ExtractOpWikiGeneratedCards(string markdown, string sourceId, string cardLabel, string detailsLabel)
    {
        MatchCollection containers = OpWikiGeneratedCardsContainerPattern.Matches(markdown);
        if (containers.Count == 0)
        {
            throw new InvalidDataException($"The OPWiki '{sourceId}' page contains no reviewed generated-card container.");
        }

        var output = new StringBuilder(markdown.Length);
        int cursor = 0;
        int totalCards = 0;
        foreach (Match container in containers)
        {
            output.Append(markdown, cursor, container.Index - cursor);

            int depth = 0;
            Match? closingTag = null;
            foreach (Match divTag in OpWikiGeneratedCardsDivTagPattern.Matches(markdown, container.Index))
            {
                if (divTag.Value.StartsWith("</", StringComparison.Ordinal))
                {
                    depth--;
                    if (depth == 0)
                    {
                        closingTag = divTag;
                        break;
                    }
                }
                else
                {
                    depth++;
                }
            }

            if (closingTag is null)
            {
                throw new InvalidDataException($"An OPWiki '{sourceId}' card container was not closed.");
            }

            int innerStart = container.Index + container.Length;
            string innerHtml = markdown[innerStart..closingTag.Index];
            MatchCollection cards = OpWikiGeneratedCardPattern.Matches(innerHtml);
            int cardOpeningCount = OpWikiGeneratedCardOpeningPattern.Matches(innerHtml).Count;
            string unparsedContent = OpWikiGeneratedCardPattern.Replace(innerHtml, string.Empty);
            if (cards.Count == 0 || cards.Count != cardOpeningCount || !string.IsNullOrWhiteSpace(unparsedContent))
            {
                throw new InvalidDataException($"The OPWiki '{sourceId}' page contains an unrecognized or incomplete generated-card structure.");
            }

            var cardPassages = new List<string>(cards.Count);
            foreach (Match card in cards)
            {
                string name = ReadOpWikiGeneratedCardText(card.Groups["name"].Value);
                string metadata = ReadOpWikiGeneratedCardText(card.Groups["metadata"].Value);
                string details = ReadOpWikiGeneratedCardText(card.Groups["prerequisites"].Value);
                if (name.Length == 0 || metadata.Length == 0 || details.Length == 0)
                {
                    throw new InvalidDataException($"An OPWiki '{sourceId}' card is missing its name, metadata, or details.");
                }

                cardPassages.Add($"- {cardLabel} {name}; {metadata}; {detailsLabel}: {details}.");
            }

            output.AppendLine(string.Join(Environment.NewLine + Environment.NewLine, cardPassages));
            totalCards += cards.Count;
            cursor = closingTag.Index + closingTag.Length;
        }

        output.Append(markdown, cursor, markdown.Length - cursor);
        if (totalCards == 0 || OpWikiGeneratedCardOpeningPattern.IsMatch(output.ToString()))
        {
            throw new InvalidDataException($"The OPWiki '{sourceId}' page did not yield a complete generated-card catalog.");
        }

        return output.ToString();
    }

    private static string ReadOpWikiGeneratedCardText(string html)
    {
        string text = WebUtility.HtmlDecode(OpWikiGeneratedCardInlineHtmlPattern.Replace(html, " "));
        return Regex.Replace(text, @"\s+", " ", RegexOptions.CultureInvariant).Trim();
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
            "account id", "character id", "discord id", "select * from", "insert into", "delete from"
        ];
        if (text.Length > 250_000 ||
            forbiddenMarkers.Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase)) ||
            SqlUpdateStatementPattern.IsMatch(text))
        {
            throw new InvalidDataException($"Curated source '{sourceId}' contains a forbidden private-data or operational marker.");
        }
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
}
