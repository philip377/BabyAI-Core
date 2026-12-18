using System.Text;

namespace BabyAI.Desktop;

// Field sizes, scalar encoding and process checks must agree across the
// independent grid and tab readers. Only the enclosing packet defines order.
internal abstract class GingerObservationBody(BinaryReader input, GingerProbe challenge,
    GingerObservedTarget owner, string expectedClass)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    protected readonly BinaryReader reader = input;
    protected readonly GingerProbe probe = challenge;
    protected readonly GingerObservedTarget target = owner;

    protected static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException();
    }

    protected void Need(int bytes) =>
        Require(reader.BaseStream.Length - reader.BaseStream.Position >= bytes);

    protected bool Flag() => reader.ReadByte() switch
    {
        0 => false, 1 => true, _ => throw new InvalidDataException()
    };

    protected string Text(bool allowEmpty = false)
    {
        int size = reader.ReadUInt16();
        if (allowEmpty && size == 0) return string.Empty;
        Require(size is > 0 and <= 2048);
        Need(size);
        Span<byte> bytes = stackalloc byte[size];
        reader.BaseStream.ReadExactly(bytes);
        string value = Utf8.GetString(bytes);
        Require(GingerEvidenceText.Valid(value));
        return value;
    }

    protected GingerGridCheckpoint Checkpoint(int index)
    {
        probe.Budget.RequireLease(target);
        Require(reader.ReadInt32() == index);
        var process = new GingerProcessSample(reader.ReadInt32(), reader.ReadInt64(), Text(), Flag(), Flag(),
            reader.ReadInt64());
        Require(process.VirtualBytes >= 0 && process.Matches(target));
        var window = new GingerWindowSample(reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt32(),
            reader.ReadInt32(), reader.ReadInt64(), reader.ReadInt64(), Flag(), Flag(), Flag(), Flag(), Flag(),
            Flag(), Text());
        Require(window.Matches(target) && window.TableClass == expectedClass);
        return new(index, process, window);
    }
}
