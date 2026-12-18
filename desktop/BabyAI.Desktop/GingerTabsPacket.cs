using System.Diagnostics;

namespace BabyAI.Desktop;

// Two independently captured sets. No reference images, expected strings,
// provider-supplied "selected" flag or OCR cache travel in the request.
internal static class GingerTabsPacket
{
    private const int BodyLimit = 3_000_000 - 72;

    internal static GingerTabEvidence? Read(BinaryReader reader, GingerProbe probe,
        GingerObservedTarget target, string tableClass, long started)
    {
        try
        {
            probe.Budget.RequireLease(target);
            var stream = reader.BaseStream;
            if (started <= 0 || !GingerEvidenceText.Valid(tableClass) || !stream.CanSeek ||
                stream.Position != 0 || stream.Length is <= 0 or > BodyLimit ||
                (target.Is32Bit && (target.Main > int.MaxValue || target.Table > int.MaxValue))) return null;
            var evidence = new Body(reader, probe, target, tableClass).Decode(started);
            if (stream.Position != stream.Length ||
                !new GingerBaselineTabs().Verify(evidence, probe, target)) return null;
            // The view's longer-lived validator also pins the first successful
            // layout and RGB bytes across calls and subsequent observations.
            probe.Budget.RequireLease(target);
            return evidence;
        }
        catch (Exception) when (probe?.Budget.Token.IsCancellationRequested == true)
        {
            throw new OperationCanceledException(probe.Budget.Token);
        }
        catch (TimeoutException) { throw new TimeoutException("Время проверки вкладок Ginger истекло."); }
        catch (Exception) { return null; }
    }

    private sealed class Body(BinaryReader input, GingerProbe challenge, GingerObservedTarget owner, string tableClass)
        : GingerObservationBody(input, challenge, owner, tableClass)
    {
        private GingerTabFrame Frame()
        {
            probe.Budget.RequireLease(target);
            var layout = new GingerTabLayout(reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64(),
                reader.ReadInt32(), reader.ReadInt32(), Text(), reader.ReadInt32(), reader.ReadInt32(),
                reader.ReadInt32(), reader.ReadInt32());
            Require(layout.Width is >= 150 and <= 4096 && layout.Height is >= 16 and <= 40 &&
                (!target.Is32Bit || (layout.Handle <= int.MaxValue && layout.Parent <= int.MaxValue)));
            bool visible = Flag(), parent = Flag(), uncovered = Flag(), complete = Flag();
            Require(visible && parent && uncovered && complete);
            int length = reader.ReadInt32();
            Require(length == 3 * layout.Width * layout.Height);
            Need(length);
            var bytes = new byte[length];
            reader.BaseStream.ReadExactly(bytes);
            return new(probe, layout, visible, parent, uncovered, complete, bytes, null);
        }

        private GingerTabSet Set(int index, long started)
        {
            var sample = Checkpoint(index);
            long serial = reader.ReadInt64();
            // The Windows performance counter is shared by the x86 and x64
            // processes. A serial local to a child would reset on every call.
            Require(serial >= started && serial <= Stopwatch.GetTimestamp());
            var screen = new GingerTabScreen(sample.Window.Foreground, reader.ReadInt32(), reader.ReadInt32(),
                reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
            Require(screen.Displays == 1 && screen.ScalePercent == 100 && reader.ReadInt32() == 3);
            return new(probe, target, serial, screen, [Frame(), Frame(), Frame()]);
        }

        internal GingerTabEvidence Decode(long started)
        {
            var before = Set(0, started);
            var elapsed = TimeSpan.FromTicks(reader.ReadInt64());
            var limit = TimeSpan.FromTicks(reader.ReadInt64());
            Require(elapsed > TimeSpan.Zero && elapsed < limit && limit <= TimeSpan.FromSeconds(15));
            for (int i = 0; i < before.Frames.Length; ++i)
            {
                string label = Text();
                Require(label.Length <= 256);
                before.Frames[i] = before.Frames[i] with { Lines = [label] };
            }
            var after = Set(1, started);
            Require(after.Serial > before.Serial &&
                elapsed <= Stopwatch.GetElapsedTime(before.Serial, after.Serial) + TimeSpan.FromTicks(1));
            Checkpoint(2);
            return new(probe, target, before, after, elapsed, limit);
        }
    }
}
