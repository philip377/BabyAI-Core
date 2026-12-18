using System.Collections.Immutable;
using System.Text;

namespace BabyAI.Desktop;

// The caller authenticates the fixed reader package and verifies the envelope.
// This stream contains only the bounded body, with no row text or permissions.
internal static class GingerGridPacket
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static GingerGridEvidence? Read(BinaryReader reader, GingerProbe probe,
        GingerObservedTarget target, string tableClass)
    {
        try
        {
            probe.Budget.RequireLease(target);
            if (target is not { ProcessId: > 0, Started: > 0, Main: > 0, Table: > 0 } ||
                target.Started > DateTime.UtcNow.Ticks || target.Main == target.Table ||
                (target.Is32Bit && (target.Main > int.MaxValue || target.Table > int.MaxValue)) ||
                !GingerEvidenceText.Valid(tableClass)) return null;
            var stream = reader.BaseStream;
            if (!stream.CanSeek || stream.Position != 0 || stream.Length is <= 0 or > 512 * 1024) return null;
            var evidence = new Body(reader, probe, target, tableClass).Decode();
            if (stream.Position != stream.Length ||
                GingerBaselineView.CountRows(evidence, probe, target) is null) return null;
            probe.Budget.RequireLease(target);
            return evidence;
        }
        catch (Exception) when (probe?.Budget.Token.IsCancellationRequested == true)
        {
            throw new OperationCanceledException(probe.Budget.Token);
        }
        catch (TimeoutException) { throw new TimeoutException("Время проверки таблицы Ginger истекло."); }
        catch (Exception) { return null; } // Never expose decoder errors or packet bytes.
    }

    private sealed class Body(BinaryReader reader, GingerProbe probe, GingerObservedTarget target, string tableClass)
    {
        private static void Require(bool valid)
        {
            if (!valid) throw new InvalidDataException();
        }

        private void Need(int bytes) =>
            Require(reader.BaseStream.Length - reader.BaseStream.Position >= bytes);

        private bool Flag() => reader.ReadByte() switch
        {
            0 => false, 1 => true, _ => throw new InvalidDataException()
        };

        private string Text(bool allowEmpty = false)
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

        private GingerControlSite Site()
        {
            var site = new GingerControlSite(reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt32(), Flag(), Flag());
            Require(site.Handle > 0 && site.Handle != target.Main && (!target.Is32Bit || site.Handle <= int.MaxValue) &&
                site.Main == target.Main && site.ProcessId == target.ProcessId && site.Visible && site.Child);
            return site;
        }

        private GingerExactCount Exact(int min, int max)
        {
            var result = new GingerExactCount(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
            Require(result.Count >= min && result.Count <= max && result.Exact(result.Count));
            return result;
        }

        private ImmutableArray<GingerGridColumn> Columns(int width)
        {
            Require(width is >= 1 and <= 64 && reader.ReadInt32() == width);
            Need(width * 6); // Role and byte length, even for an empty label.
            var columns = ImmutableArray.CreateBuilder<GingerGridColumn>(width);
            for (int i = 0; i < width; ++i)
            {
                int role = reader.ReadInt32();
                Require(role == 25 || (i == 0 && role == 26));
                string text = Text(allowEmpty: true);
                Require(role != 26 || text.Length == 0);
                columns.Add(new(i, role, text));
            }
            return columns.MoveToImmutable();
        }

        private GingerGridCheckpoint Checkpoint(int index)
        {
            probe.Budget.RequireLease(target);
            Require(reader.ReadInt32() == index);
            var process = new GingerProcessSample(reader.ReadInt32(), reader.ReadInt64(), Text(), Flag(), Flag(),
                reader.ReadInt64());
            Require(process.VirtualBytes >= 0 && process.Matches(target));
            var window = new GingerWindowSample(reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt32(),
                reader.ReadInt32(), reader.ReadInt64(), reader.ReadInt64(), Flag(), Flag(), Flag(), Flag(), Flag(),
                Flag(), Text());
            Require(window.Matches(target) && window.TableClass == tableClass);
            return new(index, process, window);
        }

        private GingerGridItem Item(int index, int width)
        {
            Require(reader.ReadInt32() == index);
            int role = reader.ReadInt32();
            if (role == 3) return new(index, role, null, []);
            Require(role == 28);
            var cells = Exact(width, width);
            Require(reader.ReadInt32() == width);
            Need(width * sizeof(int));
            var roles = ImmutableArray.CreateBuilder<int>(width);
            for (int i = 0; i < width; ++i)
            {
                int cell = reader.ReadInt32();
                Require(cell > 0);
                roles.Add(cell);
            }
            return new(index, role, cells, roles.MoveToImmutable());
        }

        internal GingerGridEvidence Decode()
        {
            int windows = reader.ReadInt32();
            bool complete = Flag();
            int headings = reader.ReadInt32();
            Require(complete && windows is >= 1 and <= 600 && headings >= 1 && headings <= windows);
            Need(headings * 74); // Two sites, role, exact count, width and at least one column.
            var tables = ImmutableArray.CreateBuilder<GingerGridHeading>(headings);
            var handles = new HashSet<long>();
            int width = 0;
            for (int i = 0; i < headings; ++i)
            {
                probe.Budget.Remaining();
                var before = Site();
                var after = Site();
                int role = reader.ReadInt32();
                Require(before == after && handles.Add(before.Handle) && role == 24);
                var cells = Exact(1, 64);
                var columns = Columns(cells.Count);
                if (before.Handle == target.Table) width = cells.Count;
                tables.Add(new(before, after, role, cells, columns));
            }
            long table = reader.ReadInt64();
            Require(table == target.Table && width >= 3);
            var children = Exact(2, 503);
            int countAfter = reader.ReadInt32();
            Require(countAfter == children.Count);
            var repeated = Columns(width);
            int count = reader.ReadInt32();
            Require(count == children.Count);
            int checkpoints = (count + 15) / 16;
            Need(count * 8 + checkpoints * 76 + 22); // Minimum item, checkpoint and trailing site sizes.
            var items = ImmutableArray.CreateBuilder<GingerGridItem>(count);
            var marks = ImmutableArray.CreateBuilder<GingerGridCheckpoint>(checkpoints);
            for (int i = 0; i < count; ++i)
            {
                if (i % 16 == 0) marks.Add(Checkpoint(i));
                items.Add(Item(i, width));
            }
            var end = Site();
            Require(end.Handle == table);
            var grid = new GingerGridStructure(table, children, countAfter, repeated, items.MoveToImmutable(),
                marks.MoveToImmutable(), end);
            return new(probe, target, windows, complete, tables.MoveToImmutable(), grid);
        }
    }
}
