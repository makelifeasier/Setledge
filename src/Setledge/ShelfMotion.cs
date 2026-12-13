using System.Diagnostics;

namespace Setledge;

internal sealed class ShelfMotion : IDisposable
{
    private readonly Control _dispatcher;
    private readonly Action<byte> _present;
    private readonly Action _settled;
    private readonly System.Threading.Timer _frames;
    private int _queued;
    private long _started;
    private byte _from;
    private byte _to;
    private int _duration;

    internal byte Alpha { get; private set; } = 255;
    private bool Active { get; set; }

    internal ShelfMotion(Control dispatcher, Action<byte> present, Action settled)
    {
        _dispatcher = dispatcher;
        _present = present;
        _settled = settled;
        _frames = new System.Threading.Timer(_ => QueueFrame());
    }

    internal void Start(byte from, byte to, int duration)
    {
        _from = from;
        _to = to;
        _duration = duration;
        _started = Stopwatch.GetTimestamp();
        Apply(from);
        Active = true;
        _frames.Change(12, 12);
    }

    internal void Snap(byte alpha)
    {
        Stop();
        Apply(alpha);
    }

    private void QueueFrame()
    {
        // At most one callback waits on the UI thread, even during native drag callbacks.
        if (Interlocked.Exchange(ref _queued, 1) != 0) return;
        try { _dispatcher.BeginInvoke(Advance); }
        catch (InvalidOperationException) { Interlocked.Exchange(ref _queued, 0); }
    }

    private void Advance()
    {
        Interlocked.Exchange(ref _queued, 0);
        if (!Active) return;
        var progress = Math.Min(1, Stopwatch.GetElapsedTime(_started).TotalMilliseconds / _duration);
        var eased = _to > _from ? 1 - (1 - progress) * (1 - progress) : progress;
        Apply((byte)Math.Round(_from + (_to - _from) * eased));
        if (progress < 1) return;
        Stop();
        _settled();
    }

    private void Apply(byte alpha)
    {
        if (Alpha == alpha) return;
        Alpha = alpha;
        _present(alpha);
    }

    private void Stop()
    {
        Active = false;
        _frames.Change(Timeout.Infinite, Timeout.Infinite);
    }

    public void Dispose()
    {
        Active = false;
        _frames.Dispose();
    }
}
