using System.Collections.Immutable;

namespace BabyAI.Desktop;

// Structural evidence only. A row can report roles and enumeration bounds,
// never product names, prices, links, selection state or a write permission.
internal sealed record GingerControlSite(long Handle, long Main, int ProcessId, bool Visible, bool Child);
internal sealed record GingerIdentityField(GingerControlSite Before, GingerControlSite After, int Role,
    string Label, string Value);
internal sealed record GingerDocumentEvidence(GingerProbe Probe, GingerObservedTarget Target,
    int WindowCount, bool Complete, ImmutableArray<GingerIdentityField> Fields);

internal sealed record GingerExactCount(int Count, int Requested, int Obtained, int Result)
{
    // ExactChildren asks for one extra slot. Only S_FALSE and exactly the
    // advertised count rule out a truncated prefix or an unexpected extra row.
    internal bool Exact(int count) =>
        Count == count && Requested == count + 1 && Obtained == count && Result == 1;
}

internal sealed record GingerGridColumn(int Index, int Role, string Label);
internal sealed record GingerGridHeading(GingerControlSite Before, GingerControlSite After, int Role,
    GingerExactCount Cells, ImmutableArray<GingerGridColumn> Columns);
internal sealed record GingerGridItem(int Index, int Role, GingerExactCount? Cells, ImmutableArray<int> CellRoles);
internal sealed record GingerGridCheckpoint(int Index, GingerProcessSample Process, GingerWindowSample Window);
internal sealed record GingerGridStructure(long Table, GingerExactCount Children, int CountAfter,
    ImmutableArray<GingerGridColumn> RepeatedHeader, ImmutableArray<GingerGridItem> Items,
    ImmutableArray<GingerGridCheckpoint> Checkpoints, GingerControlSite After);
internal sealed record GingerGridEvidence(GingerProbe Probe, GingerObservedTarget Target,
    int WindowCount, bool Complete, ImmutableArray<GingerGridHeading> Tables, GingerGridStructure Grid);

internal interface IGingerDocumentSource
{
    GingerDocumentEvidence? ReadDocument(GingerProbe challenge);
}

internal interface IGingerGridSource
{
    GingerGridEvidence? ReadGrid(GingerProbe challenge);
}

internal interface IGingerTabSource
{
    GingerTabEvidence? ReadTabs(GingerProbe challenge);
}

// Each type of evidence is required, with separate one-shot challenges.
internal interface IGingerBaselineViewSource : IGingerDocumentSource, IGingerGridSource, IGingerTabSource { }

// One instance per attempted capture. All checks use already bounded,
// in-memory evidence. No request values stand in for observed fields.
internal sealed class GingerBaselineView(GingerObservedTarget target, IGingerBaselineViewSource source)
{
    internal sealed record Document(long NumberHandle, string Number, long SupplierHandle, string Supplier);
    private sealed record Columns(int Title, int Price, int Product);
    private readonly GingerBaselineTabs tabs = new();
    private Document? pinned;
    private ImmutableArray<GingerGridColumn> layout;
    private int rowCount;
    private string? tableClass;
    private const int Ready = 0, Inspecting = 1, Stopped = 2;
    private int state;

    private TimeSpan CheckActive(GingerProbeBudget budget)
    {
        var left = budget.Remaining();
        if (Volatile.Read(ref state) != Inspecting) throw new InvalidOperationException();
        return left;
    }

    private static string Label(string text) => text.Replace("&", "").Trim().ToLowerInvariant();
    private static bool Owned(GingerControlSite site, GingerObservedTarget owner) =>
        site is { Visible: true, Child: true, Handle: > 0 } && site.Main == owner.Main &&
        site.Handle != owner.Main && site.ProcessId == owner.ProcessId;

    private Document? ReadIdentity(GingerProbeBudget budget)
    {
        CheckActive(budget);
        var challenge = new GingerProbe(budget);
        var data = source.ReadDocument(challenge);
        CheckActive(budget);
        return ValidateDocument(data, challenge, target);
    }

    internal static Document? ValidateDocument(GingerDocumentEvidence? data, GingerProbe challenge,
        GingerObservedTarget target)
    {
        if (data is not { Complete: true, WindowCount: >= 2 and <= 600 } ||
            data.Probe != challenge || data.Target != target || data.Fields.IsDefault || data.Fields.Length != 2)
            return null;
        GingerIdentityField? number = null, supplier = null;
        foreach (var field in data.Fields)
        {
            if (field is not { Role: 42 } || !Owned(field.Before, target) || field.Before != field.After ||
                field.Before.Handle == target.Table || !GingerEvidenceText.Valid(field.Value) ||
                !GingerEvidenceText.Valid(field.Label)) return null;
            switch (Label(field.Label))
            {
                case "номер" when number is null: number = field; break;
                case "поставщик" when supplier is null: supplier = field; break;
                default: return null;
            }
        }
        if (number is null || supplier is null || number.Before.Handle == supplier.Before.Handle) return null;
        return new(number.Before.Handle, number.Value, supplier.Before.Handle, supplier.Value);
    }

    private static bool ReadColumns(ImmutableArray<GingerGridColumn> columns, out Columns? match)
    {
        match = null;
        if (columns.IsDefault || columns.Length is < 1 or > 64) return false;
        int title = -1, price = -1, product = -1;
        for (int i = 0; i < columns.Length; ++i)
        {
            var c = columns[i];
            if (c is null || c.Index != i || c.Label is null || c.Label.Length > 512) return false;
            if (c.Role == 26 && i == 0 && c.Label.Length == 0) continue;
            if (c.Role != 25 || (c.Label.Length > 0 && !GingerEvidenceText.Valid(c.Label))) return false;
            switch (Label(c.Label))
            {
                case "название у поставщика" or "название в прайсе":
                    if (title >= 0) return false;
                    title = i;
                    break;
                case "цена в прайсе" or "цена":
                    if (price >= 0) return false;
                    price = i;
                    break;
                case "товар":
                    if (product >= 0) return false;
                    product = i;
                    break;
            }
        }
        if (title < 0 || price < 0 || product < 0) return true; // An unrelated table.
        if ((Label(columns[title].Label) == "название у поставщика") !=
            (Label(columns[price].Label) == "цена в прайсе")) return false;
        match = new(title, price, product);
        return true;
    }

    private static bool SameHeader(ImmutableArray<GingerGridColumn> left, ImmutableArray<GingerGridColumn> right)
    {
        if (left.IsDefault || right.IsDefault || left.Length != right.Length) return false;
        for (int i = 0; i < left.Length; i++)
            if (right[i] is not { } item || item.Index != i || item.Role != left[i].Role ||
                item.Label is null || item.Label.Length > 512 || Label(item.Label) != Label(left[i].Label))
                return false;
        return true;
    }

    internal static int? CountRows(GingerGridEvidence evidence, GingerProbe probe, GingerObservedTarget target) =>
        CountRows(evidence, probe, target, out _);

    private static int? CountRows(GingerGridEvidence evidence, GingerProbe probe, GingerObservedTarget target,
        out int matches)
    {
        matches = 0;
        var budget = probe.Budget;
        budget.Remaining();
        if (target is not { ProcessId: > 0, Started: > 0, Main: > 0, Table: > 0 } ||
            target.Started > DateTime.UtcNow.Ticks || target.Main == target.Table ||
            evidence is not { Complete: true, WindowCount: >= 1 and <= 600 } || evidence.Target != target ||
            evidence.Probe != probe || evidence.Tables.IsDefaultOrEmpty || evidence.Tables.Length > evidence.WindowCount)
            return null;

        var seen = new HashSet<long>();
        GingerGridHeading? selected = null;
        Columns? required = null;
        foreach (var candidate in evidence.Tables)
        {
            budget.Remaining();
            if (candidate is not { Role: 24 } || !Owned(candidate.Before, target) || candidate.After != candidate.Before ||
                !seen.Add(candidate.Before.Handle) || !ReadColumns(candidate.Columns, out var columns) ||
                candidate.Cells?.Exact(candidate.Columns.Length) != true) return null;
            if (columns is null) continue;
            if (++matches != 1 || candidate.Before.Handle != target.Table) return null;
            selected = candidate;
            required = columns;
        }

        var grid = evidence.Grid;
        if (selected is null || required is null || grid is null || grid.Table != target.Table ||
            grid.After != selected.Before || grid.Items.IsDefault || grid.Items.Length is < 2 or > 503 ||
            grid.Children?.Exact(grid.Items.Length) != true || grid.CountAfter != grid.Items.Length ||
            grid.Checkpoints.IsDefault || grid.Checkpoints.Length != (grid.Items.Length + 15) / 16 ||
            !ReadColumns(grid.RepeatedHeader, out var repeated) || repeated != required ||
            !SameHeader(selected.Columns, grid.RepeatedHeader)) return null;

        bool header = false;
        int count = 0, bars = 0;
        int width = selected.Columns.Length;
        for (int i = 0; i < grid.Items.Length; i++)
        {
            budget.Remaining();
            if (i % 16 == 0)
            {
                var check = grid.Checkpoints[i / 16];
                if (check is null || check.Index != i || check.Process?.Matches(target) != true ||
                    check.Window?.Matches(target) != true ||
                    check.Window.TableClass != grid.Checkpoints[0].Window.TableClass) return null;
            }
            var item = grid.Items[i];
            if (item is null || item.Index != i || item.CellRoles.IsDefault) return null;
            if (item.Role == 3)
            {
                if (++bars > 2 || item.Cells is not null || !item.CellRoles.IsEmpty) return null;
                continue;
            }
            if (item.Role != 28 || item.Cells?.Exact(width) != true || item.CellRoles.Length != width)
                return null;
            if (!header)
            {
                if (i >= 4) return null;
                for (int j = 0; j < width; ++j)
                    if (item.CellRoles[j] != selected.Columns[j].Role) return null;
                header = true;
                continue;
            }
            if (++count > 500 || item.CellRoles[required.Title] != 29 || item.CellRoles[required.Price] != 29 ||
                item.CellRoles[required.Product] != 29 || item.CellRoles.Any(role => role <= 0)) return null;
        }
        budget.Remaining();
        return header && count > 0 ? count : null;
    }

    private bool VerifyTabs(GingerProbeBudget budget)
    {
        var limit = CheckActive(budget);
        var challenge = new GingerProbe(budget);
        var evidence = source.ReadTabs(challenge);
        CheckActive(budget);
        return evidence is not null && evidence.OcrLimit <= limit && tabs.Verify(evidence, challenge, target);
    }

    private GingerViewSample? Inspect(GingerProbe probe)
    {
        var budget = probe.Budget;
        var before = ReadIdentity(budget);
        if (before is null || (pinned is not null && before != pinned) || !VerifyTabs(budget)) return null;
        CheckActive(budget);
        var challenge = new GingerProbe(budget);
        var evidence = source.ReadGrid(challenge);
        CheckActive(budget);
        if (evidence is null || CountRows(evidence, challenge, target, out int matches) is not int count ||
            evidence.Tables.Any(t => t.Before.Handle == before.NumberHandle || t.Before.Handle == before.SupplierHandle))
            return null;
        var grid = evidence.Grid;
        var currentClass = grid.Checkpoints[0].Window.TableClass;
        if (pinned is not null && (count != rowCount || tableClass != currentClass ||
            !SameHeader(layout, grid.RepeatedHeader))) return null;

        bool selected = VerifyTabs(budget);
        if (!selected || ReadIdentity(budget) != before) return null;
        pinned = before;
        rowCount = count;
        layout = grid.RepeatedHeader;
        tableClass = currentClass;
        return new(probe, evidence.Target, before.Number, before.Supplier, count, matches == 1, selected, currentClass);
    }

    internal GingerViewSample? ReadView(GingerProbe probe)
    {
        if (Interlocked.CompareExchange(ref state, Inspecting, Ready) != Ready)
        {
            Interlocked.Exchange(ref state, Stopped);
            return null;
        }
        bool success = false;
        try
        {
            if (!probe.TryClaimView()) return null;
            var result = Inspect(probe);
            probe.Budget.Remaining();
            success = result is not null && Interlocked.CompareExchange(ref state, Ready, Inspecting) == Inspecting;
            return success ? result : null;
        }
        catch (Exception) when (probe?.Budget.Token.IsCancellationRequested == true)
        {
            throw new OperationCanceledException(probe.Budget.Token);
        }
        catch (TimeoutException) { throw new TimeoutException("Время проверки документа Ginger истекло."); }
        catch (Exception) { return null; }
        finally { if (!success) Interlocked.Exchange(ref state, Stopped); }
    }
}
