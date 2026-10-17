namespace Perpetuum.ItemStatsExporter;

internal sealed class SparkyNpcComparisonResolver : ISparkyComparisonDomainResolver
{
    public string Domain => "Npc";

    public SparkyComparisonResolution Resolve(
        SparkyComparisonRequest request,
        SparkyKnowledgeBundle bundle,
        int languageId)
    {
        SparkyNpcRecord? first = bundle.Npcs.FirstOrDefault(npc =>
            string.Equals(npc.DefinitionName, request.FirstDefinitionName, StringComparison.OrdinalIgnoreCase));
        SparkyNpcRecord? second = bundle.Npcs.FirstOrDefault(npc =>
            string.Equals(npc.DefinitionName, request.SecondDefinitionName, StringComparison.OrdinalIgnoreCase));
        if (first is null || second is null ||
            !first.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedNpcView? firstView) ||
            !second.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedNpcView? secondView) ||
            string.IsNullOrWhiteSpace(firstView.DisplayName) || string.IsNullOrWhiteSpace(secondView.DisplayName))
        {
            return new SparkyComparisonResolution("unavailable", [], null, [], null, null, null,
                "npc_comparison_subject_unavailable", []);
        }

        return SparkyComparisonCoordinator.Compare(
            Domain,
            firstView.DisplayName,
            secondView.DisplayName,
            firstView.Stats,
            secondView.Stats,
            request);
    }
}
