using Avalonia;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Packages;

namespace Codalus.Shell.ViewModels;

/// <summary>A row of <see cref="PackagePathTreeViewModel"/>: a target framework, or a step on the way to the package.</summary>
public sealed class PackagePathRow : ObservableObject, ITreeRow
{
    private readonly PackagePathStep? _step;
    private bool _isExpanded;

    /// <summary>A step to the package.</summary>
    public PackagePathRow(PackagePathStep step, int depth)
    {
        (_step, Name, Depth) = (step, step.Name, depth);
        Next = step.Next;
    }

    /// <summary>A target framework of the project, over the steps in it.</summary>
    public PackagePathRow(string framework, IReadOnlyList<PackagePathStep> steps)
    {
        (Name, Next) = (framework, steps);
    }

    public string Name { get; }

    public string? Detail => _step?.Version is { } version ? $"({version})" : null;

    public string Icon => _step is null ? "layout" : _step.ProjectPath is null ? "package" : "project";

    /// <summary>The package the paths lead to: in bold, as they can be long.</summary>
    public bool IsTarget => _step?.IsTarget == true;

    public string? ToolTip => _step?.ProjectPath;

    public string AccessibleName => Detail is null ? Name : $"{Name} {Detail}";

    public int Depth { get; }

    public Thickness Indent => new(4 + (Depth * TreeMetrics.IndentPerLevel), 0, 8, 0);

    public IReadOnlyList<PackagePathStep> Next { get; }

    public bool HasChildren => Next.Count > 0;

    public bool IsExpanded
    {
        get => _isExpanded;
        internal set
        {
            if (SetField(ref _isExpanded, value))
            {
                OnPropertyChanged(nameof(Chevron));
            }
        }
    }

    public string? Chevron => HasChildren ? (_isExpanded ? "chevron-down" : "chevron-right") : null;
}

/// <summary>
/// "Why is this package here?" of the NuGet Package Manager: from the project's references down to the package, only through
/// what leads to it. It opens down to the package; past <see cref="OpenedRows"/> rows, a large graph's steps open on request.
/// </summary>
public sealed class PackagePathTreeViewModel : ITreeRowsOwner
{
    internal const int OpenedRows = 100;

    public PackagePathTreeViewModel(IReadOnlyList<(string Framework, IReadOnlyList<PackagePathStep> Steps)> frameworks, bool nameFrameworks)
    {
        List<PackagePathRow> roots = nameFrameworks
            ? [.. frameworks.Select(f => new PackagePathRow(f.Framework, f.Steps))]
            : [.. frameworks.SelectMany(f => f.Steps).Select(s => new PackagePathRow(s, 0))];
        Rows.Reset(Opened(roots, OpenedRows));
    }

    public ResettableCollection<PackagePathRow> Rows { get; } = [];

    public void SetExpanded(ITreeRow row, bool expanded)
    {
        if (row is not PackagePathRow { HasChildren: true } step || step.IsExpanded == expanded || Rows.IndexOf(step) is not (>= 0 and var index))
        {
            return;
        }

        step.IsExpanded = expanded;
        if (expanded)
        {
            Rows.InsertRange(index + 1, [.. step.Next.Select(n => new PackagePathRow(n, step.Depth + 1))]);
        }
        else
        {
            RemoveBelow(index);
        }
    }

    public void SetExpandedUnder(ITreeRow row, bool expanded)
    {
        if (!expanded)
        {
            SetExpanded(row, false); // the rows below are made again when it opens
        }
        else if (row is PackagePathRow { HasChildren: true } step && Rows.IndexOf(step) is >= 0 and var index)
        {
            RemoveBelow(index);
            step.IsExpanded = false;
            Rows.InsertRange(index + 1, Opened([step], OpenedRows).Skip(1).ToList());
        }
    }

    private void RemoveBelow(int index)
    {
        var end = index + 1;
        while (end < Rows.Count && Rows[end].Depth > Rows[index].Depth)
        {
            end++;
        }

        Rows.RemoveRange(index + 1, end - index - 1);
    }

    /// <summary>The rows with those under them, each level before the next until there are <paramref name="limit"/>.</summary>
    private static List<PackagePathRow> Opened(List<PackagePathRow> roots, int limit)
    {
        var below = new Dictionary<PackagePathRow, List<PackagePathRow>>();
        var pending = new Queue<PackagePathRow>(roots);
        var count = roots.Count;
        while (count < limit && pending.TryDequeue(out var row))
        {
            if (row.HasChildren)
            {
                row.IsExpanded = true;
                below[row] = [.. row.Next.Select(n => new PackagePathRow(n, row.Depth + 1))];
                count += below[row].Count;
                below[row].ForEach(pending.Enqueue);
            }
        }

        var rows = new List<PackagePathRow>();
        foreach (var root in roots)
        {
            Add(root);
        }

        return rows;

        void Add(PackagePathRow row)
        {
            rows.Add(row);
            below.GetValueOrDefault(row)?.ForEach(Add);
        }
    }
}
