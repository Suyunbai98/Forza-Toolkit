namespace FH6Manager.Core.Livery;

public enum NavDirection
{
    Left,
    Right,
    Down,
}

public readonly record struct NavStep(NavDirection Direction, int Count, bool StartsWithWrap = false);

public sealed record InGameLiverySlot(
    string ContainerName,
    int Index,
    int Row,
    int Column,
    int TotalColumns)
{
    public string PositionLabel => $"{Row}行{Column}列";
}

public sealed record InGameNavigationPlan(
    InGameLiverySlot Slot,
    IReadOnlyList<NavStep> Steps)
{
    public int TotalPresses => Steps.Sum(s => s.Count);

    public string FormatPath() => Steps.Count == 0
        ? "已在 1行1列（无需按键）"
        : string.Join(" ", Steps.Select(s => s.Direction switch
        {
            NavDirection.Left => $"←×{s.Count}",
            NavDirection.Right => $"→×{s.Count}",
            NavDirection.Down => $"↓×{s.Count}",
            _ => string.Empty,
        }));
}

/// <summary>
/// FH6「我的设计」只读网格映射：按 (容器目录车号, 容器名) 升序、行优先排列，
/// 并给出从 1行1列 出发利用首尾环绕的最短方向键路径。纯算法，无平台/UI 依赖。
/// </summary>
public sealed class InGameLiveryLayout
{
    private readonly Dictionary<string, InGameLiverySlot> _slots;

    public int Rows { get; }
    public int ServerLiveriesOffset { get; }
    public int TotalColumns { get; }
    public int LocalCount => _slots.Count;

    private InGameLiveryLayout(int rows, int serverOffset, int totalCols, Dictionary<string, InGameLiverySlot> slots)
    {
        Rows = rows;
        ServerLiveriesOffset = serverOffset;
        TotalColumns = totalCols;
        _slots = slots;
    }

    public bool TryGetSlot(string containerName, out InGameLiverySlot slot) =>
        _slots.TryGetValue(containerName, out slot!);

    /// <summary>从当前已扫描的涂装列表构建布局（按目录名解析出的容器车号排序，与游戏内顺序一致）。</summary>
    public static InGameLiveryLayout Build(IEnumerable<LiveryItem> items, int rows = 2, int serverOffset = 0)
    {
        var entries = items.Select(i => (i.ContainerName, i.ContainerCarId));
        return BuildFromContainers(entries, rows, serverOffset);
    }

    /// <summary>发键前毫秒级重扫 ContainersRoot 目录名，防止游戏内刚增删涂装导致位次过期。</summary>
    public static InGameLiveryLayout ScanQuick(string containersRoot, int rows = 2, int serverOffset = 0)
    {
        var entries = new List<(string Name, int CarId)>();
        foreach (var dir in Directory.EnumerateDirectories(containersRoot))
        {
            var name = Path.GetFileName(dir);
            if (LiveryLibrary.TryParseName(name, out var carId, out _))
                entries.Add((name, carId));
        }

        return BuildFromContainers(entries, rows, serverOffset);
    }

    public static InGameNavigationPlan PlanFromOrigin(InGameLiverySlot slot)
    {
        var steps = new List<NavStep>(2);
        var right = slot.Column - 1;
        var left = slot.TotalColumns - slot.Column + 1;
        if (right <= left)
        {
            if (right > 0) steps.Add(new NavStep(NavDirection.Right, right));
        }
        else if (left > 0)
        {
            steps.Add(new NavStep(NavDirection.Left, left, StartsWithWrap: true));
        }

        // 必须先水平、再垂直：最后一列不满 Rows 行时提前按↓可能越界/错位。
        if (slot.Row > 1)
            steps.Add(new NavStep(NavDirection.Down, slot.Row - 1));

        return new InGameNavigationPlan(slot, steps);
    }

    private static InGameLiveryLayout BuildFromContainers(
        IEnumerable<(string Name, int CarId)> entries, int rows, int serverOffset)
    {
        rows = Math.Clamp(rows, 1, 3);
        serverOffset = Math.Clamp(serverOffset, 0, 50);

        var ordered = entries
            .OrderBy(e => e.CarId)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var totalSlots = serverOffset + ordered.Count;
        var totalCols = totalSlots == 0 ? 0 : (totalSlots + rows - 1) / rows;
        var map = new Dictionary<string, InGameLiverySlot>(ordered.Count, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < ordered.Count; i++)
        {
            var slotIndex = serverOffset + i;
            var row = (slotIndex % rows) + 1;
            var col = (slotIndex / rows) + 1;
            map[ordered[i].Name] = new InGameLiverySlot(ordered[i].Name, i, row, col, totalCols);
        }

        return new InGameLiveryLayout(rows, serverOffset, totalCols, map);
    }
}
