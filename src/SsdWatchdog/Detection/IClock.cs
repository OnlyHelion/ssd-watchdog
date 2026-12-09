namespace SsdWatchdog.Detection;

/// <summary>
/// Time source for the Detection Engine. The engine never calls
/// <see cref="DateTimeOffset.UtcNow"/> directly - tests inject a fake clock and
/// script time (spec: Testing Decisions).
/// </summary>
public interface IClock
{
    DateTimeOffset Now { get; }
}

/// <summary>Production clock.</summary>
public sealed class SystemClock : IClock
{
    public static readonly SystemClock Instance = new();

    private SystemClock() { }

    public DateTimeOffset Now => DateTimeOffset.UtcNow;
}