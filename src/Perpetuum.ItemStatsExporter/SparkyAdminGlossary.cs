namespace Perpetuum.ItemStatsExporter;

internal sealed record SparkyAdminGlossaryEntry(
    string Category,
    string Term,
    string Meaning,
    string WhenToUse,
    string Example);

internal static class SparkyAdminGlossary
{
    private static readonly IReadOnlyList<SparkyAdminGlossaryEntry> Entries = Build();

    public static IReadOnlyList<SparkyAdminGlossaryEntry> GetEntries() => Entries;

    public static IReadOnlyList<string> FindMissingEnumValues()
    {
        Type[] types =
        [
            typeof(SparkyApiProfile), typeof(SparkyConversationScope), typeof(SparkyIntent),
            typeof(SparkySmallTalkKind), typeof(SparkyFollowUpAction), typeof(SparkyRobotQuestionFocus),
            typeof(SparkyModuleCatalogFocus), typeof(SparkyNpcQuestionFocus), typeof(SparkyItemQuestionFocus),
            typeof(SparkyExtensionQuestionFocus), typeof(SparkyComparisonDirection)
        ];
        return types.SelectMany(type => Enum.GetNames(type)
                .Where(name => !Entries.Any(entry => entry.Category == GlossaryCategory(type) && entry.Term == name))
                .Select(name => $"{type.Name}.{name}"))
            .ToArray();
    }

    private static IReadOnlyList<SparkyAdminGlossaryEntry> Build()
    {
        var entries = new List<SparkyAdminGlossaryEntry>();
        AddEnum<SparkyApiProfile>(entries, "Profile", new Dictionary<string, (string, string, string)>
        {
            ["Dev"] = ("Development profile used for local testing and draft changes.", "Select it when tuning or replaying changes before promotion.", "Replay a route alias change against Dev."),
            ["Live"] = ("Read-only view of the revision currently promoted to production.", "Inspect production behavior; edit Dev and promote explicitly.", "Compare a Dev draft with the Live revision.")
        });
        AddEnum<SparkyConversationScope>(entries, "Scope", new Dictionary<string, (string, string, string)>
        {
            ["Game"] = ("The request is about Perpetuum mechanics, content, or lore.", "Use when the question belongs to the game.", "“How does sensor strength work?”"),
            ["SmallTalk"] = ("A greeting, thanks, acknowledgement, or brief banter.", "Use for short social turns without a factual game request.", "“How are you?”"),
            ["OutOfScope"] = ("The request is outside game assistance, including real-world politics.", "Use when Sparky should decline the topic.", "“Who should I vote for?”"),
            ["Ambiguous"] = ("The current message and available conversation context do not identify a safe topic.", "Use when a clarification is needed before lookup.", "“What about that one?” with no usable prior subject.")
        });
        AddEnum<SparkyIntent>(entries, "Intent", new Dictionary<string, (string, string, string)>
        {
            ["StructuredItem"] = ("A verified item lookup such as stats, ammo, recipe, or acquisition source.", "Use when exact catalog facts should be resolved before composing an answer.", "“What is the recipe for a T4 medium plate?”"),
            ["StructuredRobot"] = ("A robot definition lookup for assembled stats, components, bonuses, or module compatibility.", "Use for named robot models and their chassis data.", "“How many leg slots does Castel have?”"),
            ["StructuredNpc"] = ("An NPC lookup for stats, loot, spawn regions, or NPC comparison.", "Use for a named NPC or a supported NPC comparison.", "“What does a Grand Observer drop?”"),
            ["StructuredExtension"] = ("A public extension lookup for its description, rank, per-level effect, prerequisites, or comparison.", "Use for named extensions and supported searches by the affected field.", "“What does Improved missile falloff do?”"),
            ["StructuredModuleCatalog"] = ("A bounded catalog listing for a supported module category.", "Use only for an explicit supported category listing.", "“List the known laser modules.”"),
            ["MechanicsLore"] = ("An evidence-grounded explanation from mechanics or lore passages.", "Use for explanatory questions not answered by one exact catalog record.", "“Who was Weasel?”"),
            ["Combined"] = ("A request needing both structured item facts and explanatory evidence.", "Use when an exact entity lookup and a mechanics/lore explanation are both needed.", "“What is this weapon and how does its damage type work?”"),
            ["SmallTalk"] = ("A short social response that does not ask for substantive game facts.", "Use for greetings, acknowledgements, thanks, and banter.", "“Thanks, Sparky.”"),
            ["Unsupported"] = ("The request did not match a supported Perpetuum route.", "Use when no verified route can safely handle the question.", "A question about unrelated real-world trivia.")
        });
        AddEnum<SparkySmallTalkKind>(entries, "Small talk", new Dictionary<string, (string, string, string)>
        {
            ["Greeting"] = ("A plain greeting.", "Use for a greeting without a question.", "“Hello.”"),
            ["Acknowledgement"] = ("A brief acknowledgement of the prior turn.", "Use for short confirmations.", "“Okay.”"),
            ["Thanks"] = ("A brief expression of thanks.", "Use when the caller thanks Sparky.", "“Thanks!”"),
            ["Banter"] = ("Light in-character banter or a personal check-in.", "Use only when it does not replace a factual game answer.", "“How are you?”")
        });
        AddEnum<SparkyFollowUpAction>(entries, "Follow-up action", new Dictionary<string, (string, string, string)>
        {
            ["None"] = ("No special follow-up interpretation is needed.", "Use for a self-contained turn.", "“What are Kain’s stats?”"),
            ["Continue"] = ("Continue the current subject using conversation history.", "Use when a follow-up omits a subject already established.", "“And its top speed?”"),
            ["SelectCandidate"] = ("The caller selected one of the exact candidates offered in clarification.", "Use after Sparky asks which matching entity was intended.", "“Da Gama.”"),
            ["Clarify"] = ("The turn still needs clarification before lookup.", "Use when the offered choices were not selected or ambiguity remains.", "“Which one do you mean?”")
        });
        AddEnum<SparkyRobotQuestionFocus>(entries, "Robot focus", new Dictionary<string, (string, string, string)>
        {
            ["Stats"] = ("Assembled baseline robot statistics.", "Use for a robot’s listed stats.", "“What are Kain’s stats?”"),
            ["Components"] = ("The definition components that contribute to the assembled robot.", "Use when asking what a robot is made from.", "“What parts make up Kain?”"),
            ["ChassisBonus"] = ("Conditional extension bonuses attached to the chassis.", "Use for robot bonuses from extensions.", "“What bonuses does Kain get?”"),
            ["ModuleCompatibility"] = ("Static slot/category eligibility for a named module and robot.", "Use when asking whether one named module is compatible.", "“Can Kain fit a medium laser?”"),
            ["Fastest"] = ("A global comparison for the highest assembled maximum speed.", "Use for a supported fastest-robot ranking.", "“Which robot is fastest?”"),
            ["CompareStats"] = ("A comparison between two or more named robots.", "Use when the named robot subjects are explicit or resolved from context.", "“Which is faster, Kain or Castel?”"),
            ["General"] = ("A robot question without a narrower supported focus.", "Use when the topic is a robot but the requested detail is broad.", "“Tell me about Kain.”")
        });
        AddEnum<SparkyModuleCatalogFocus>(entries, "Module catalog focus", new Dictionary<string, (string, string, string)>
        {
            ["Lasers"] = ("The supported catalog of known laser modules.", "Use for an explicit laser-module listing.", "“Show me the laser catalog.”")
        });
        AddEnum<SparkyNpcQuestionFocus>(entries, "NPC focus", new Dictionary<string, (string, string, string)>
        {
            ["Stats"] = ("Initialized stats for one NPC definition.", "Use for an NPC’s measured values.", "“What are Observer stats?”"),
            ["Loot"] = ("Configured loot tables and quantities for one NPC.", "Use for the drop list of a named NPC.", "“What does Nuimqol Grand Observer drop?”"),
            ["SpawnRegions"] = ("Configured regions associated with an NPC spawn profile.", "Use when asking where an NPC spawns.", "“Where do Grand Observers spawn?”"),
            ["CompareStats"] = ("A structured comparison of two named NPC definitions.", "Use when comparing named NPC records.", "“Is Superior Observer stronger than Grand Observer?”")
        });
        AddEnum<SparkyExtensionQuestionFocus>(entries, "Extension focus", new Dictionary<string, (string, string, string)>
        {
            ["Details"] = ("The extension rank, translated description, and verified aggregate effect when available.", "Use for a broad question about one named extension.", "“What does Improved missile falloff do?”"),
            ["Effect"] = ("The verified per-level effect or extensions that target a requested field.", "Use for effect values, per-level changes, or a field-based extension search.", "“Which extension improves remote control range?”"),
            ["Prerequisites"] = ("Direct prerequisites by default, or the chain when explicitly requested.", "Use when asking what must be learned before an extension.", "“Show the full prerequisite chain for Drones mechanics.”"),
            ["Compare"] = ("A comparison of two named extensions using compatible verified effects.", "Use for named comparisons; ask for a metric when no shared effect supports a ranking.", "“Compare Drones weapons damage and Drones mechanics.”")
        });
        AddEnum<SparkyItemQuestionFocus>(entries, "Item focus", new Dictionary<string, (string, string, string)>
        {
            ["AcquisitionOrigins"] = ("Configured acquisition sources for an item, excluding live market listings.", "Use when asking where an item can be obtained.", "“Where do I get opal shards?”"),
            ["NpcLootSources"] = ("NPCs and configured regions that can drop a named item.", "Use when asking which NPC drops a specific item.", "“Which NPC drops industrial kernels?”"),
            ["HighestNpcLoot"] = ("The highest configured NPC quantities for a resolved item.", "Use for a ranking request when the item itself resolves exactly.", "“Which NPC drops the most of this kernel?”")
        });
        AddEnum<SparkyComparisonDirection>(entries, "Comparison direction", new Dictionary<string, (string, string, string)>
        {
            ["Higher"] = ("Prefer the larger numeric value for the requested metric.", "Use when the caller asks for more, higher, or faster.", "“Which has higher accuracy?”"),
            ["Lower"] = ("Prefer the smaller numeric value for the requested metric.", "Use when the caller asks for less, lower, or cheaper.", "“Which uses less CPU?”"),
            ["Unspecified"] = ("Compare values without assuming which direction is better.", "Use for neutral comparisons or when no direction is stated.", "“Compare their cycle times.”")
        });

        AddChoice(entries, "Resolver outcome", "resolved", "A matching record or supporting evidence was found.", "The requested lookup completed with a verified result.", "The item definition was found.");
        AddChoice(entries, "Resolver outcome", "not_found", "The resolver ran but found no matching record.", "Use this to distinguish a missing record from an unimplemented operation.", "No exact item matched the requested tier.");
        AddChoice(entries, "Resolver outcome", "ambiguous", "More than one plausible candidate remains.", "Use when the caller should choose among candidates.", "Two sensor amplifiers matched.");
        AddChoice(entries, "Resolver outcome", "unsupported", "The request is recognized, but that operation is not implemented.", "Use for a known capability gap, not a missing entity.", "Ranking NPC loot for an unresolved item family.");
        AddChoice(entries, "Resolver outcome", "missing_evidence", "No selected local evidence supports the requested explanation.", "Use for lore/mechanics retrieval that returned no adequate passage.", "No source passage mentions the named event.");
        AddChoice(entries, "Resolver outcome", "unavailable", "The resolver or its local data source could not be reached.", "Use for an infrastructure or storage failure.", "The local bundle could not be opened.");
        AddChoice(entries, "Resolver outcome", "not_run", "No resolver operation was needed or reached.", "Use for small talk or a request rejected before lookup.", "A greeting uses no knowledge resolver.");

        var decisionCodes = new Dictionary<string, (string Meaning, string WhenToUse, string Example)>(StringComparer.Ordinal)
        {
            ["route_selected_by_model"] = ("The configured model selected the route.", "This identifies the interpreter's observable result, not its hidden reasoning.", "MechanicsLore was selected by interpretation."),
            ["route_selected_by_fallback"] = ("A deterministic fallback selected the route.", "Use when the trace records a fixed fallback rather than a model choice.", "A recognized recipe phrase selected StructuredItem."),
            ["route_selected_by_alias"] = ("A configured literal alias selected the route.", "Inspect the alias phrase and profile revision to find the editable setting.", "A route alias selected StructuredRobot."),
            ["route_selected_by_context"] = ("Conversation context selected a follow-up route.", "Use for a turn interpreted from prior dialogue or clarification.", "“Da Gama” selected the candidate from a clarification."),
            ["route_changed_by_scope_policy"] = ("A fixed scope policy changed the interpreted scope.", "Inspect the scope-policy rules if the route appears surprising.", "An out-of-game request was moved to a boundary scope."),
            ["route_alias_excluded"] = ("A configured exclusion prevented a route alias from applying.", "Review the excluded phrase on the matching alias.", "A recipe alias was excluded for a lore question."),
            ["route_decision_unavailable"] = ("The trace has no recognized route-decision code.", "Older traces may predate route diagnostics.", "The route itself may still be visible."),
            ["request_received"] = ("The platform adapter recorded the incoming request.", "This confirms the request reached the game or Discord adapter.", "A Discord bot mention was received."),
            ["request_queued"] = ("The source adapter accepted the request into Sparky's bounded processing queue.", "This confirms it was queued, not merely observed at ingress.", "The request entered the background answer queue."),
            ["request_rejected"] = ("The source adapter rejected the request before it entered the processing queue.", "Inspect the event detail code for the rejection reason.", "An overlong question was rejected."),
            ["request_dropped"] = ("The request was dropped instead of being retained for processing.", "Inspect queue or capacity details; do not interpret this as an answer failure.", "A full bounded queue dropped a request."),
            ["request_status_unknown"] = ("An ingress event exists, but its outcome does not establish whether the request was queued.", "Use the recorded status and detail code; older or unexpected outcomes may be incomplete.", "A request event has an unrecognized outcome."),
            ["ingress_not_observed"] = ("No incoming request event appears in this trace.", "The request may have failed before trace correlation began.", "No adapter ingress event was persisted."),
            ["interpretation_not_observed"] = ("No interpretation event appears in this trace.", "Inspect queue and service events to find why routing did not run.", "The request ended before the intent was selected."),
            ["retrieval_not_observed"] = ("No retrieval event appears in this trace.", "The route may not need data, or processing stopped before lookup.", "A greeting may have no retrieval stage."),
            ["resolver_resolved"] = ("The selected resolver found the requested data.", "Follow source links to inspect the exact bundle revision.", "The item record was found."),
            ["resolver_not_found"] = ("The selected resolver ran but found no matching record.", "Check the canonical entity and aliases before treating this as missing source data.", "No exact T3 sensor amplifier matched."),
            ["resolver_ambiguous"] = ("The resolver found multiple candidates.", "The caller may need to choose among those candidates.", "Two sensor amplifier variants matched."),
            ["resolver_unsupported"] = ("The requested operation is recognized but unsupported by the resolver.", "This requires a capability or code change; a route alias alone will not implement it.", "Item-family loot ranking is not implemented."),
            ["resolver_missing_evidence"] = ("No selected evidence supports the explanation.", "Inspect retrieval categories and the selected bundle passages.", "No source supports the lore answer."),
            ["resolver_unavailable"] = ("The resolver or its local data source was unavailable.", "Check the local service, bundle, or storage before changing knowledge.", "The local data link failed."),
            ["resolver_not_run"] = ("No structured resolver ran for this request.", "This is expected for small talk and some evidence-only requests.", "A greeting required no item lookup."),
            ["retrieval_result_unavailable"] = ("The trace does not identify a more specific retrieval result.", "Older traces may lack the added resolver diagnostics.", "Selected evidence IDs may still be listed."),
            ["answer_not_reached"] = ("No answer-generation event was recorded.", "Inspect earlier route and retrieval stages for where processing stopped.", "The request may have been rejected before inference."),
            ["answer_generated"] = ("An answer-generation event completed successfully.", "Check delivery separately to confirm the caller received it.", "The model produced a reply."),
            ["answer_generation_failed"] = ("Answer generation failed before delivery.", "Inspect model status, timeout, and service availability.", "The model timed out."),
            ["delivery_not_observed"] = ("No delivery event was recorded.", "This trace does not prove whether the platform received the answer.", "A delivery adapter event is absent."),
            ["delivery_succeeded"] = ("The reply adapter reported successful delivery.", "The trace indicates the response reached its source platform.", "Discord reply sent."),
            ["delivery_failed"] = ("Answer generation completed but delivery failed.", "Investigate platform or game delivery separately from answer quality.", "The answer existed but the Discord send failed.")
        };
        foreach (var (code, description) in decisionCodes)
            AddChoice(entries, "Decision path code", code, description.Meaning, description.WhenToUse, description.Example);

        string[] feedbackLabels = ["wrong_route", "missed_entity", "retrieval_miss", "incorrect_fact", "language", "style", "context", "delivery", "infrastructure"];
        string[] feedbackMeanings = ["The selected intent or scope was wrong.", "A named game entity was omitted or misidentified.", "Relevant local knowledge was not retrieved.", "The answer stated a fact that conflicts with evidence.", "The reply used the wrong language or translation.", "The answer format or tone needs adjustment.", "Prior turns or a clarification were mishandled.", "The answer was correct but did not reach the caller.", "The local API, model, tunnel, or storage failed."];
        string[] feedbackExamples = ["A lore question was sent to item stats.", "Theseus was missed in the query.", "The correct lore passage was not selected.", "A loot amount was misstated.", "The reply used English instead of Russian.", "The answer was overly templated.", "“Da Gama” did not resolve the offered choice.", "An answer event exists but delivery failed.", "The AI API returned unavailable."];
        for (int index = 0; index < feedbackLabels.Length; index++)
            AddChoice(entries, "Feedback label", feedbackLabels[index], feedbackMeanings[index], "Choose this label when the trace shows this class of issue.", feedbackExamples[index]);

        AddChoice(entries, "Evaluation field", "Expected scope", "The scope a replayed turn should select.", "Set it when the trace shows an expected game/small-talk/boundary decision.", "Game");
        AddChoice(entries, "Evaluation field", "Expected intent", "The intent expected after interpretation and route rules.", "Set it when a specific route should handle the turn.", "StructuredRobot");
        AddChoice(entries, "Evaluation field", "Expected entity", "A human-readable entity expected to resolve.", "Set it when a particular item, robot, NPC, or lore subject matters.", "Kain");
        AddChoice(entries, "Evaluation field", "Expected source IDs", "Evidence source identifiers expected in retrieval.", "Set them when a specific source must support an answer.", "lore-archer-and-weasel");
        AddChoice(entries, "Evaluation field", "Required facts", "Text facts that a reviewer expects to see in the result.", "Use as a review checklist; the current replay does not automatically score these phrases.", "“Maximum speed is 103.32 kph”");
        AddChoice(entries, "Evaluation field", "Forbidden claims", "Claims the reviewer expects to be absent.", "Use as a review checklist; the current replay does not automatically score these phrases.", "“The item is available on the market now”");
        AddChoice(entries, "Evaluation field", "Expected properties", "Bounded expectation labels retained with the case for operator review.", "Use to annotate a case; these labels are not currently an automatic semantic assertion.", "entity:Kain");

        AddChoice(entries, "Route alias field", "phrase", "A literal phrase that can select a configured intent.", "Keep it specific; this is whole-phrase matching, not a regular expression.", "“show full recipe”");
        AddChoice(entries, "Route alias field", "intent", "The route intent selected when the phrase matches.", "Choose only a route that already has a supported resolver.", "StructuredItem");
        AddChoice(entries, "Route alias field", "priority", "Higher numbers win when multiple aliases match.", "Use to resolve overlap between configured literal phrases.", "priority 10 wins over priority 2");
        AddChoice(entries, "Route alias field", "languageId", "Optional language restriction for an alias.", "Set it when a phrase is specific to one supported language.", "0 for English");
        AddChoice(entries, "Route alias field", "excludedPhrases", "Phrases that prevent this alias from applying.", "Use to protect a longer meaning from an otherwise matching word.", "Exclude “recipe lore” from a recipe alias.");

        AddChoice(entries, "Profile option", "Answer temperature", "Controls variation in generated wording, not verified facts.", "Tune conservatively after replaying examples.", "A lower value makes phrasing more consistent.");
        AddChoice(entries, "Profile option", "Answer top-p", "Limits token selection to the model’s cumulative probability mass.", "Adjust only when comparing replay results for a specific style issue.", "A lower value narrows wording choices.");
        AddChoice(entries, "Profile option", "Conversation history", "Maximum prior turns and characters sent to interpretation/answer generation.", "Increase when follow-ups lose context; keep within profile limits.", "8 messages and 4000 characters.");
        AddChoice(entries, "Profile option", "Capture question and answer", "Controls retention of question-derived trace content.", "Disable for metadata-only traces; reason codes remain available.", "Metadata only omits question/answer/context text.");
        AddChoice(entries, "Profile option", "Content retention", "How long captured text and evidence remain stored.", "Choose a period appropriate for review, then let expiry scrub content.", "30 days.");
        AddChoice(entries, "Profile option", "Metadata retention", "How long content-free trace metadata remains stored.", "Set independently from content retention.", "180 days.");
        AddChoice(entries, "Profile option", "Allowed source categories", "Mechanics and lore categories enabled for retrieval.", "Change only when replay shows a relevant source category is being excluded.", "Enable lore for agent-history questions.");

        AddChoice(entries, "Trace filter", "Profile", "Limits traces to Dev or Live.", "Use Live to inspect production behavior and Dev for local tuning.", "Live");
        AddChoice(entries, "Trace filter", "Source", "Filters by Game, Discord, or AI event origin.", "Use Game/Discord for caller and delivery paths, AI for inference stages.", "Discord");
        AddChoice(entries, "Trace filter", "Status", "Filters by the recorded outcome text.", "Use for a narrow state such as timeout or not_found.", "answered");
        AddChoice(entries, "Trace filter", "Feedback label", "Shows traces already labeled with a review category.", "Use to revisit one class of known issue.", "retrieval_miss");
        AddChoice(entries, "Trace filter", "UTC time range", "Limits results to the selected recording window.", "Use it to isolate a test session.", "From 14:00 UTC to 15:00 UTC");
        AddChoice(entries, "Trace source", "Game", "The game-side adapter received, queued, or delivered the request.", "Use it to inspect in-game routing and delivery.", "A game delivery event shows whether an answer reached chat or email.");
        AddChoice(entries, "Trace source", "Discord", "The Discord adapter received or delivered the request.", "Use it to inspect Discord mention and reply behavior.", "A Discord delivery event shows the bot reply outcome.");
        AddChoice(entries, "Trace source", "AI", "The local Sparky HTTP service interpreted, retrieved, or answered the request.", "Use it to inspect model and resolver stages.", "An AI retrieval event lists selected knowledge sources.");
        AddChoice(entries, "Source category", "mechanics", "Game mechanics and system behavior passages.", "Enable it for questions about how game systems work.", "Robot fitting rules.");
        AddChoice(entries, "Source category", "lore", "In-universe history, factions, agents, and events.", "Enable it for lore and in-game politics questions.", "Archer and Weasel history.");
        AddChoice(entries, "Profile option", "Enabled", "Captured question and answer content is retained subject to content retention.", "Choose when trace review needs the actual text.", "Trace details include the captured question and answer.");
        AddChoice(entries, "Profile option", "Metadata only", "Question-derived text is omitted while bounded route and resolver codes remain.", "Choose to reduce retained user content.", "A trace still shows not_found versus unsupported.");
        AddChoice(entries, "Profile option", "Draft revision", "The editable Dev profile revision awaiting validation or replay.", "Use before activation; it does not affect active answers.", "Save an alias change into the Dev draft.");
        AddChoice(entries, "Profile option", "Activate revision", "Makes a validated Dev revision active for Dev requests.", "Do this after replay review; Live remains unchanged.", "Activate a tested Dev draft.");
        AddChoice(entries, "Profile option", "Promote to Live", "Copies the chosen Dev revision into Live as an explicit operation.", "Use only after Dev validation and review.", "Promote the approved Dev revision.");
        AddChoice(entries, "Profile option", "Rollback", "Restores a previously activated revision for that profile.", "Use to recover from a bad activated revision.", "Roll Dev back to the prior revision.");
        AddChoice(entries, "Knowledge source", "Generated bundle", "Facts built from offline game data and server calculation code.", "Inspect here; edit the authoritative export source and refresh the bundle.", "A robot’s assembled speed statistic.");
        AddChoice(entries, "Knowledge source", "Dictionary label", "Client-facing text from the custom dictionary.", "Inspect here; correct the dictionary source and refresh the bundle.", "A translated field label.");
        AddChoice(entries, "Knowledge source", "OPWiki/lore passage", "A passage imported from an attributed local knowledge source.", "Inspect source and attribution; edit the source document, then rebuild the bundle.", "A published game-guide paragraph.");
        AddChoice(entries, "Knowledge source", "Live snapshot", "A time-stamped read-only copy of slowly changing game data.", "Inspect freshness and source; update it through the live snapshot pipeline.", "Archived season results.");
        AddChoice(entries, "Knowledge source", "Dev overlay", "A versioned operator-authored alias or curated passage.", "Use only when a bounded local correction is needed before bundle source changes.", "Add “t4 medium plate” as an alias for a canonical item.");
        return entries;
    }

    private static void AddEnum<TEnum>(
        ICollection<SparkyAdminGlossaryEntry> entries,
        string category,
        IReadOnlyDictionary<string, (string Meaning, string WhenToUse, string Example)> descriptions)
        where TEnum : struct, Enum
    {
        foreach (string name in Enum.GetNames<TEnum>())
        {
            if (!descriptions.TryGetValue(name, out var description))
                throw new InvalidOperationException($"Missing Sparky glossary entry for {typeof(TEnum).Name}.{name}.");
            entries.Add(new SparkyAdminGlossaryEntry(category, name, description.Meaning, description.WhenToUse, description.Example));
        }
    }

    private static void AddChoice(
        ICollection<SparkyAdminGlossaryEntry> entries,
        string category,
        string term,
        string meaning,
        string whenToUse,
        string example) =>
        entries.Add(new SparkyAdminGlossaryEntry(category, term, meaning, whenToUse, example));

    private static string GlossaryCategory(Type type) => type == typeof(SparkyApiProfile) ? "Profile" :
        type == typeof(SparkyConversationScope) ? "Scope" :
        type == typeof(SparkyIntent) ? "Intent" :
        type == typeof(SparkySmallTalkKind) ? "Small talk" :
        type == typeof(SparkyFollowUpAction) ? "Follow-up action" :
        type == typeof(SparkyRobotQuestionFocus) ? "Robot focus" :
        type == typeof(SparkyModuleCatalogFocus) ? "Module catalog focus" :
        type == typeof(SparkyNpcQuestionFocus) ? "NPC focus" :
        type == typeof(SparkyExtensionQuestionFocus) ? "Extension focus" :
        type == typeof(SparkyItemQuestionFocus) ? "Item focus" :
        type == typeof(SparkyComparisonDirection) ? "Comparison direction" :
        throw new ArgumentOutOfRangeException(nameof(type));
}
