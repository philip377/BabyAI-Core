using System.Diagnostics;

namespace BabyAI.Desktop;

// The caller supplies the window selectors only. The table size, cell roles,
// headers and process checkpoints must come from the independent grid process.
internal sealed class GingerBaselineGrid(GingerObservedTarget target, IGingerBaselinePlatform platform)
    : IGingerGridSource
{
    public GingerGridEvidence? ReadGrid(GingerProbe challenge) =>
        GingerGridRequest.Observe(challenge, platform, () => GingerGridRequest.Create(challenge, target));
}

internal sealed class GingerGridRequest : GingerObservationRequest<GingerGridEvidence>
{
    // One base64 frame: 512 KiB body plus tag, request binding and digest.
    internal override int OutputLimit => ((512 * 1024 + 72 + 2) / 3) * 4;
    protected override ReadOnlySpan<byte> ResponseTag => "UNIXGG02"u8;
    protected override ProcessStartInfo StartInfo(bool x86) => GingerBaselineHost.GridStartInfo(x86);
    protected override IDisposable OpenPackage() => GingerBaselineHost.OpenGridPackage();

    private GingerGridRequest(GingerProbe challenge, GingerObservedTarget owner, byte[] frame, long deadline)
        : base(challenge, owner, frame, deadline) { }

    internal static GingerGridRequest Create(GingerProbe probe, GingerObservedTarget target)
    {
        if (!probe.TryClaimObservation()) throw Invalid();
        probe.Budget.ClaimGrid(target);
        var frame = Encode(probe, target, TimeSpan.FromSeconds(60), "UNIXGG01"u8, out long deadline);
        return new(probe, target, frame, deadline);
    }

    protected override GingerGridEvidence? Decode(BinaryReader reader, string tableClass) =>
        GingerGridPacket.Read(reader, probe, target, tableClass);
}
