namespace LocalIdeBridge.Tools;

public static partial class EditingTools
{
    // Shared by displayed diffs and journal counts. A bounded LCS resolves
    // repeated lines in small gaps; large inputs use unique ordered anchors.
    // Expensive ambiguous regions are represented conservatively, never
    // mistaken for a byte-exact undo plan.
    private static (int Added, int Removed) CountChangedLines(IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        var ranges = FindDiffRanges(before, after);
        return (ranges.Sum(r => r.EndB - r.B), ranges.Sum(r => r.EndA - r.A));
    }

    private static List<(int A, int EndA, int B, int EndB)> FindDiffRanges(
        IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        var ranges = new List<(int A, int EndA, int B, int EndB)>();
        const long MaxCells = 2_000_000;
        long cellsLeft = MaxCells;
        void Gap(int a, int ea, int b, int eb)
        {
            while (a < ea && b < eb && before[a] == after[b]) { a++; b++; }
            while (a < ea && b < eb && before[ea - 1] == after[eb - 1]) { ea--; eb--; }
            if (a == ea && b == eb) return;
            int na = ea - a, nb = eb - b;
            long cells = (na + 1L) * (nb + 1L);
            if (na == 0 || nb == 0 || cells > cellsLeft)
            {
                ranges.Add((a, ea, b, eb));
                return;
            }

            cellsLeft -= cells;
            int stride = nb + 1;
            var lcs = new int[(int)cells];
            for (int i = na - 1; i >= 0; i--)
                for (int j = nb - 1; j >= 0; j--)
                    lcs[i * stride + j] = before[a + i] == after[b + j]
                        ? 1 + lcs[(i + 1) * stride + j + 1]
                        : Math.Max(lcs[(i + 1) * stride + j], lcs[i * stride + j + 1]);

            int x = 0, y = 0, startX = 0, startY = 0;
            void Flush()
            {
                if (startX != x || startY != y)
                    ranges.Add((a + startX, a + x, b + startY, b + y));
            }
            while (x < na && y < nb)
            {
                if (before[a + x] == after[b + y])
                {
                    Flush();
                    x++; y++;
                    startX = x; startY = y;
                }
                else if (lcs[(x + 1) * stride + y] >= lcs[x * stride + y + 1]) x++;
                else y++;
            }
            x = na; y = nb;
            Flush();
        }

        int prefix = 0, endA = before.Count, endB = after.Count;
        while (prefix < endA && prefix < endB && before[prefix] == after[prefix]) prefix++;
        while (endA > prefix && endB > prefix && before[endA - 1] == after[endB - 1]) { endA--; endB--; }
        if ((endA - prefix + 1L) * (endB - prefix + 1L) <= MaxCells ||
            endA == prefix || endB == prefix || endA - prefix > 150_000 || endB - prefix > 150_000)
        {
            Gap(prefix, endA, prefix, endB);
            return ranges;
        }

        static Dictionary<string, int> Index(IReadOnlyList<string> lines, int start, int end)
        {
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = start; i < end; i++)
                if (!map.TryAdd(lines[i], i)) map[lines[i]] = -1;
            return map;
        }
        var left = Index(before, prefix, endA);
        var right = Index(after, prefix, endB);
        int a = prefix, b = prefix;
        for (int i = prefix; i < endA; i++)
        {
            var line = before[i];
            if (left[line] != i || !right.TryGetValue(line, out int j) || j < b) continue;
            Gap(a, i, b, j);
            a = i + 1; b = j + 1;
        }
        Gap(a, endA, b, endB);
        return ranges;
    }
}
