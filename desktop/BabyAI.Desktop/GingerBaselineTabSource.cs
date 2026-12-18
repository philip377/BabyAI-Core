using System.Diagnostics;

namespace BabyAI.Desktop;

// Independent of the full reader's selection result. The request names only
// the process and two windows. The child has to discover the actual controls.
internal sealed class GingerBaselineTabSource(GingerObservedTarget target, IGingerBaselinePlatform platform)
    : IGingerTabSource
{
    public GingerTabEvidence? ReadTabs(GingerProbe challenge) =>
        GingerTabsRequest.Observe(challenge, platform, () => GingerTabsRequest.Create(challenge, target));
}

internal sealed class GingerTabsRequest : GingerObservationRequest<GingerTabEvidence>
{
    // One bounded base64 frame, including the request binding and digest.
    internal override int OutputLimit => 4_000_000;
    protected override ReadOnlySpan<byte> ResponseTag => "UNIXGT02"u8;
    protected override ProcessStartInfo StartInfo(bool x86) => GingerBaselineHost.TabsStartInfo(x86);
    protected override IDisposable OpenPackage() => GingerBaselineHost.OpenTabsPackage();
    private readonly long started = Stopwatch.GetTimestamp();

    private GingerTabsRequest(GingerProbe challenge, GingerObservedTarget owner, byte[] frame, long deadline)
        : base(challenge, owner, frame, deadline) { }

    internal static GingerTabsRequest Create(GingerProbe probe, GingerObservedTarget target)
    {
        if (!probe.TryClaimObservation()) throw Invalid();
        probe.Budget.ClaimTabs(target);
        var frame = Encode(probe, target, TimeSpan.FromSeconds(30), "UNIXGT01"u8, out long deadline);
        return new(probe, target, frame, deadline);
    }

    protected override GingerTabEvidence? Decode(BinaryReader reader, string tableClass) =>
        GingerTabsPacket.Read(reader, probe, target, tableClass, started);
}
