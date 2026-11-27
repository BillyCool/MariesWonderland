namespace MariesWonderland.Data;

/// <summary>
/// The server's clock: the system time plus a shift that dev tools can set (<c>/debug/clock</c>), to play a later game
/// day or week without touching the device. The client takes its game time from the server's response time, so it
/// follows. The shift is 0 unless a dev tool changes it, and isn't kept across restarts.
/// </summary>
public sealed class ShiftableTimeProvider : TimeProvider
{
    private long _shiftTicks;

    public TimeSpan Shift
    {
        get => TimeSpan.FromTicks(Interlocked.Read(ref _shiftTicks));
        set => Interlocked.Exchange(ref _shiftTicks, value.Ticks);
    }

    public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Shift;
}
