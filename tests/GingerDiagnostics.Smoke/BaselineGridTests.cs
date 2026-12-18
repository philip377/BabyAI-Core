using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using BabyAI.Desktop;

// No native adapter, session, product values or files. Even the 500-row case
// shares the same immutable array of roles across all synthetic data rows.
internal static class BaselineGridTests
{
    private const long Stop = 1792L * 1024 * 1024;
    private static GingerExactCount Exact(int n) => new(n, n + 1, n, 1);
    private static ImmutableArray<GingerGridColumn> Columns(params string[] labels) =>
        [.. labels.Select((label, i) => new GingerGridColumn(i, label == "" ? 26 : 25, label))];

    internal static GingerGridEvidence Valid(GingerProbe probe, GingerObservedTarget target, int total = 500) =>
        Build(probe, target, total, Columns("", "Название в прайсе", "Цена", "Товар"));

    private static GingerGridEvidence Build(GingerProbe probe, GingerObservedTarget target, int total,
        ImmutableArray<GingerGridColumn> columns, int leading = 1, int trailing = 1)
    {
        var site = new GingerControlSite(target.Table, target.Main, target.ProcessId, true, true);
        var process = new GingerProcessSample(target.ProcessId, target.Started, "Ginger4.exe", true,
            target.Is32Bit, target.Is32Bit ? Stop - 1 : 0);
        var window = new GingerWindowSample(target.Main, target.Table, target.ProcessId, target.ProcessId,
            target.Main, target.Main, true, true, false, true, true, true, "Grid");
        var cells = Exact(columns.Length);
        var heading = new GingerGridHeading(site, site, 24, cells, columns);
        var header = columns.Select(c => c.Role).ToImmutableArray();
        var data = columns.Select(c => c.Role == 26 ? 26 : 29).ToImmutableArray();
        int count = leading + 1 + total + trailing;
        var items = ImmutableArray.CreateBuilder<GingerGridItem>(count);
        var checks = ImmutableArray.CreateBuilder<GingerGridCheckpoint>();
        for (int i = 0; i < count; ++i)
        {
            if (i % 16 == 0) checks.Add(new(i, process, window));
            items.Add(i < leading || i > leading + total
                ? new(i, 3, null, []) : new(i, 28, cells, i == leading ? header : data));
        }
        return new(probe, target, 6, true, [heading],
            new(target.Table, Exact(count), count, columns, items.MoveToImmutable(), checks.ToImmutable(), site));
    }

    internal static void Run()
    {
        var probe = new GingerProbe(new(TimeSpan.FromSeconds(30), default));
        var target = new GingerObservedTarget(5, 123, 42, 43, true);
        var evidence = Valid(probe, target);
        var table = evidence.Tables[0];
        var grid = evidence.Grid;
        var columns = table.Columns;
        var other = table.Before with { Handle = 44 };
        var second = table with { Before = other, After = other };
        void Check(GingerGridEvidence sample, int? expected = null,
            [CallerArgumentExpression("sample")] string? name = null)
        {
            if (GingerBaselineView.CountRows(sample, probe, target) != expected)
                throw new Exception($"Unexpected grid count for {name}");
        }
        void RejectGrid(GingerGridStructure g, [CallerArgumentExpression("g")] string? name = null) =>
            Check(evidence with { Grid = g }, null, name);
        void RejectItem(int index, GingerGridItem item, [CallerArgumentExpression("item")] string? name = null) =>
            RejectGrid(grid with { Items = grid.Items.SetItem(index, item) }, name);
        void RejectCheck(GingerGridCheckpoint c, [CallerArgumentExpression("c")] string? name = null) =>
            RejectGrid(grid with { Checkpoints = grid.Checkpoints.SetItem(1, c) }, name);

        Check(evidence, 500); // 503 child slots, including the header and both scroll bars.
        Check(Valid(probe, target, 1), 1);
        Check(evidence with { WindowCount = 1 }, 500);
        Check(evidence with { WindowCount = 600 }, 500);
        Check(Build(probe, target, 15, Columns(" ТОВАР ", "Цена в прайсе", "&Название у поставщика"), 0, 0), 15);
        Check(Build(probe, target, 16, columns, 2, 0), 16);
        var wide = columns.AddRange(Enumerable.Range(4, 60).Select(i => new GingerGridColumn(i, 25, $"Доп {i}")));
        Check(Build(probe, target, 1, wide), 1);
        Check(Build(probe, target, 1, wide.Add(new(64, 25, "Лишний"))));
        Check(Build(probe, target, 0, columns));
        Check(Build(probe, target, 501, columns, 0, 0)); // Only 502 slots, but too many data rows.
        Check(Build(probe, target, 500, columns, 1, 2));
        Check(Build(probe, target, 1, columns, 3, 0));
        Check(Build(probe, target, 1, columns, 4, 0));
        Check(evidence with { Probe = new(probe.Budget) });
        Check(evidence with { Target = target with { Started = 124 } });
        Check(evidence with { WindowCount = 0 });
        Check(evidence with { WindowCount = 601 });
        Check(evidence with { Complete = false });
        Check(evidence with { Tables = [] });
        Check(evidence with { Tables = [table, second] });
        Check(evidence with { Tables = [second with { Columns = Columns("", "А", "Б", "В") }, table] }, 500);
        Check(evidence with { Tables = [table with { Role = 28 }] });
        Check(evidence with { Tables = [table with { After = other }] });
        Check(evidence with { Tables = [table with { Before = table.Before with { Visible = false } }] });
        Check(evidence with { Tables = [table with { Cells = table.Cells with { Result = 0 } }] });
        Check(Build(probe, target, 1, Columns("Название в прайсе", "Цена в прайсе", "Товар")));
        Check(Build(probe, target, 1, Columns("Название у поставщика", "Цена", "Товар")));
        Check(Build(probe, target, 1, Columns("Название в прайсе", "Цена", "Новый")));
        Check(Build(probe, target, 1, Columns("Название в прайсе", "", "Цена", "Товар")));
        foreach (var duplicate in new[] { " &Товар ", "Цена", "Цена в прайсе", "Название у поставщика" })
            Check(Build(probe, target, 1, columns.Add(new(4, 25, duplicate))));
        Check(Build(probe, target, 1, columns.SetItem(2, columns[2] with { Index = 1 })));
        Check(Build(probe, target, 1, columns.SetItem(1, columns[1] with { Role = 29 })));
        RejectGrid(grid with { RepeatedHeader = Columns("", "Цена", "Название в прайсе", "Товар") });
        RejectGrid(grid with { RepeatedHeader = Columns("", "Название в прайсе", "Цена\t", "Товар") });
        RejectGrid(grid with { RepeatedHeader = columns.SetItem(0, new(0, 25, "")) });
        RejectGrid(grid with { Table = 44 });
        RejectGrid(grid with { After = grid.After with { ProcessId = 6 } });
        RejectGrid(grid with { After = grid.After with { Child = false } });
        RejectGrid(grid with { CountAfter = 502 });
        RejectGrid(grid with { Items = grid.Items.RemoveAt(502) });
        var row = grid.Items[2];
        foreach (var bad in new Func<GingerExactCount, GingerExactCount>[] {
            c => c with { Count = c.Count - 1 }, c => c with { Requested = c.Count },
            c => c with { Obtained = c.Count - 1 }, c => c with { Obtained = c.Count + 1 },
            c => c with { Result = 0 }, c => c with { Result = -1 }
        })
        {
            RejectGrid(grid with { Children = bad(grid.Children) });
            RejectItem(2, row with { Cells = bad(row.Cells!) });
        }
        RejectItem(0, grid.Items[0] with { Cells = Exact(1) });
        RejectItem(0, grid.Items[0] with { CellRoles = [29] });
        RejectItem(1, grid.Items[1] with { CellRoles = row.CellRoles });
        RejectItem(2, row with { CellRoles = grid.Items[1].CellRoles });
        RejectItem(2, row with { Index = 3 });
        RejectItem(2, row with { Role = 24 });
        RejectItem(2, row with { Cells = null });
        RejectItem(2, row with { CellRoles = [26, 29, 29] });
        RejectItem(2, row with { CellRoles = row.CellRoles.SetItem(0, 0) });
        for (int i = 1; i < 4; ++i) RejectItem(2, row with { CellRoles = row.CellRoles.SetItem(i, 25) });

        var mark = grid.Checkpoints[1];
        RejectGrid(grid with { Checkpoints = grid.Checkpoints.RemoveAt(0) });
        RejectGrid(grid with { Checkpoints = grid.Checkpoints.Add(mark) });
        RejectCheck(mark with { Index = 15 });
        RejectCheck(mark with { Process = mark.Process with { Started = 124 } });
        RejectCheck(mark with { Process = mark.Process with { ImageName = "Other.exe" } });
        RejectCheck(mark with { Process = mark.Process with { Running = false } });
        RejectCheck(mark with { Process = mark.Process with { Is32Bit = false } });
        RejectCheck(mark with { Process = mark.Process with { VirtualBytes = Stop } });
        RejectCheck(mark with { Window = mark.Window with { Foreground = 0 } });
        RejectCheck(mark with { Window = mark.Window with { TablePid = 6 } });
        RejectCheck(mark with { Window = mark.Window with { Popup = 44 } });
        RejectCheck(mark with { Window = mark.Window with { TableEnabled = false } });
        if (typeof(GingerGridItem).GetProperties().Any(p => p.Name is not ("Index" or "Role" or "Cells" or "CellRoles")))
            throw new Exception("Grid rows must carry only structural evidence");
        Console.WriteLine("PASS: synthetic Ginger grid identity, headers, exact enumeration, row counts and checkpoints");
    }
}
