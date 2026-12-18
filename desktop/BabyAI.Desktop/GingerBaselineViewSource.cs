namespace BabyAI.Desktop;

// One fixed target for all five observation steps. The source has
// no authority of its own. Only a scoped, active read lease can start a worker.
// Deliberately not instantiated in a desktop route or a running session.
internal sealed class GingerBaselineViewSource(GingerObservedTarget target, IGingerBaselinePlatform platform)
    : IGingerBaselineViewSource
{
    private readonly GingerBaselineDocument document = new(target, platform);
    private readonly GingerBaselineGrid grid = new(target, platform);
    private readonly GingerBaselineTabSource tabs = new(target, platform);

    public GingerDocumentEvidence? ReadDocument(GingerProbe challenge) => document.ReadDocument(challenge);
    public GingerTabEvidence? ReadTabs(GingerProbe challenge) => tabs.ReadTabs(challenge);
    public GingerGridEvidence? ReadGrid(GingerProbe challenge) => grid.ReadGrid(challenge);
}
