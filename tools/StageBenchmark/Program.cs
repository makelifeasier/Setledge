using System.Diagnostics;
using Setledge;

internal static class Benchmark
{
    [STAThread]
    static void Main()
    {
        var root = Directory.CreateTempSubdirectory("Setledge-bench-").FullName;
        try
        {
            using var store = new ShelfStore(root, null);
            var paths = Enumerable.Range(0, 5000).Select(i => Path.Combine(root, $"item-{i}.dat")).ToArray();
            store.Settings.GroupMultipleFiles = false;
            store.Add(new ShelfItem { Paths = paths }, false);
            var batch = store.Items.ToArray();
            if (batch.Length != paths.Length) throw new InvalidOperationException("Incomplete batch.");
            Measure("Renew retention for 5,000 rows", () => store.Touch(batch));
            var note = new ShelfItem { Text = "  First line\r\n" + new string('x', 65536) };
            Measure("Read 100 titles with 64 KiB of trailing ASCII text each", () =>
            {
                for (var i = 0; i < 100; i++)
                    if (note.Title != "First line") throw new InvalidOperationException("Incorrect title.");
            });
            var seed = paths[..1000];
            var more = paths[1000..1100];
            Measure("Check duplicate in 1,000 files", () => store.Add(new ShelfItem { Paths = [seed[0]] }, false),
                () => Reset(seed));
            Measure("Add group of 100 to 1,000 files", () => store.Add(new ShelfItem { Paths = more }, false),
                () => Reset(seed));
            void Reset(string[] files)
            {
                store.Remove(store.Items.ToArray());
                store.Settings.GroupMultipleFiles = true;
                store.Add(new ShelfItem { Paths = files }, false);
            }
        }
        finally { Directory.Delete(root, true); }
    }

    static void Measure(string name, Action run, Action? prepare = null)
    {
        var times = new double[40];
        var allocations = new long[times.Length];
        for (int i = -5; i < times.Length; i++)
        {
            prepare?.Invoke();
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            run();
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (i < 0) continue;
            times[i] = elapsed;
            allocations[i] = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Array.Sort(times);
        Array.Sort(allocations);
        Console.WriteLine($"{name}: P50 {times[19]:F4} ms, P95 {times[37]:F4} ms, median allocated {allocations[19]} B");
    }
}
