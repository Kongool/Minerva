namespace Minerva;

/// <summary>
/// Which recordings to delete, and why. Never the newest nor the one being written; every limit is off until set.
/// </summary>
public static class ReplayRetention
{
    /// <summary>One recording on disk. <paramref name="Revision"/> is the recorder revision that wrote it.</summary>
    public readonly record struct Entry(string Path, long Bytes, DateTime Modified, int Revision = 0);

    /// <summary>A recording marked for deletion, with the rule that marked it.</summary>
    public readonly record struct Doomed(string Path, long Bytes, string Reason);

    public const long BytesPerMB = 1024L * 1024L;

    /// <summary>
    /// What to delete, oldest first: recordings older than <paramref name="keepDays"/>, written before
    /// <paramref name="currentRevision"/>, or over <paramref name="maxTotalMB"/> in total. Zero or less turns a
    /// rule off. <paramref name="inUse"/> is the recording being written.
    /// </summary>
    public static List<Doomed> Plan(IReadOnlyList<Entry> files, int keepDays, int maxTotalMB, DateTime now, string? inUse = null, int currentRevision = 0)
    {
        var doomed = new List<Doomed>();
        if (files.Count == 0 || (keepDays <= 0 && maxTotalMB <= 0 && currentRevision <= 0))
            return doomed;

        // oldest first: both rules delete from that end
        var ordered = new List<Entry>(files);
        ordered.Sort(static (a, b) => a.Modified.CompareTo(b.Modified));

        // Never the newest: the plugin reloads it into the playback tab.
        var newest = ordered[^1].Path;
        bool Untouchable(Entry e) => e.Path == newest || (inUse != null && e.Path == inUse);

        var remaining = new List<Entry>();
        var cutoff = keepDays > 0 ? now.AddDays(-keepDays) : DateTime.MinValue;
        foreach (var e in ordered)
        {
            if (Untouchable(e))
            {
                remaining.Add(e);
            }
            else if (currentRevision > 0 && e.Revision < currentRevision)
            {
                doomed.Add(new Doomed(e.Path, e.Bytes, e.Revision == 0
                    ? "recorded before the recorder was stamped"
                    : $"recorded by revision {e.Revision}, now {currentRevision}"));
            }
            else if (keepDays > 0 && e.Modified < cutoff)
            {
                doomed.Add(new Doomed(e.Path, e.Bytes, $"older than {keepDays} day{(keepDays == 1 ? "" : "s")}"));
            }
            else
            {
                remaining.Add(e);
            }
        }

        if (maxTotalMB > 0)
        {
            var cap = maxTotalMB * BytesPerMB;
            var total = 0L;
            foreach (var e in remaining)
                total += e.Bytes;
            foreach (var e in remaining)
            {
                if (total <= cap)
                    break;
                if (Untouchable(e))
                    continue;
                doomed.Add(new Doomed(e.Path, e.Bytes, $"over {maxTotalMB} MB"));
                total -= e.Bytes;
            }
        }

        return doomed;
    }

    /// <summary>"12 recordings, 563 MB".</summary>
    public static string Describe(int count, long bytes)
        => $"{count} recording{(count == 1 ? "" : "s")}, {bytes / (double)BytesPerMB:0.#} MB";

    /// <summary>How many were written before <paramref name="currentRevision"/>.</summary>
    public static int CountObsolete(IReadOnlyList<Entry> files, int currentRevision)
    {
        var n = 0;
        foreach (var e in files)
            if (e.Revision < currentRevision)
                ++n;
        return n;
    }
}
