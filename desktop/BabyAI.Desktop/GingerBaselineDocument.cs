using System.Diagnostics;

namespace BabyAI.Desktop;

// The selector never includes the expected number or supplier.
internal sealed class GingerBaselineDocument(GingerObservedTarget target, IGingerBaselinePlatform platform)
    : IGingerDocumentSource
{
    public GingerDocumentEvidence? ReadDocument(GingerProbe challenge) =>
        GingerDocumentRequest.Observe(challenge, platform,
            () => GingerDocumentRequest.Create(challenge, target, TimeSpan.FromSeconds(15)));
}

internal sealed class GingerDocumentRequest : GingerObservationRequest<GingerDocumentEvidence>
{
    internal override int OutputLimit => 12_288;
    protected override ReadOnlySpan<byte> ResponseTag => "UNIXGD02"u8;
    protected override ProcessStartInfo StartInfo(bool x86) => GingerBaselineHost.DocumentStartInfo(x86);
    protected override IDisposable OpenPackage() => GingerBaselineHost.OpenDocumentPackage();

    private GingerDocumentRequest(GingerProbe challenge, GingerObservedTarget owner, byte[] frame, long deadline)
        : base(challenge, owner, frame, deadline) { }

    internal static GingerDocumentRequest Create(GingerProbe probe, GingerObservedTarget target, TimeSpan limit)
    {
        if (!probe.TryClaimObservation() || limit > TimeSpan.FromSeconds(15)) throw Invalid();
        probe.Budget.ClaimDocument(target);
        var frame = Encode(probe, target, limit, "UNIXGD01"u8, out long deadline);
        return new(probe, target, frame, deadline);
    }

    protected override GingerDocumentEvidence? Decode(BinaryReader reader, string tableClass)
    {
        bool Flag() => reader.ReadByte() switch { 0 => false, 1 => true, _ => throw Invalid() };
        string Text()
        {
            int count = reader.ReadUInt16();
            if (count is < 1 or > 2048) throw Invalid();
            var bytes = reader.ReadBytes(count);
            return bytes.Length == count ? Utf8.GetString(bytes) : throw Invalid();
        }
        GingerControlSite Site() => new(reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt32(), Flag(), Flag());
        GingerIdentityField Field() => new(Site(), Site(), reader.ReadInt32(), Text(), Text());
        var fields = new[] { Field(), Field() };
        var result = new GingerDocumentEvidence(probe, target, reader.ReadInt32(), Flag(), [.. fields]);
        if (fields.Any(f => target.Is32Bit && f.Before.Handle > int.MaxValue) ||
            GingerBaselineView.ValidateDocument(result, probe, target) is null) return null;
        return result;
    }
}
