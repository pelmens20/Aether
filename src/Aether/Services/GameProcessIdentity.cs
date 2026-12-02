namespace Aether.Services;

/// <summary>
/// Identifies one process lifetime. A PID alone is not stable because Windows may reuse it
/// after a process exits; the UTC process creation timestamp closes that ambiguity.
/// </summary>
public readonly record struct GameProcessIdentity(int ProcessId, long StartTimeUtcTicks)
{
    public static GameProcessIdentity Create(int processId, DateTime startedAtUtc)
    {
        if (processId <= 0)
            throw new ArgumentOutOfRangeException(nameof(processId), "A process ID must be positive.");

        var utc = startedAtUtc.Kind == DateTimeKind.Utc
            ? startedAtUtc
            : startedAtUtc.ToUniversalTime();
        if (utc.Ticks <= 0)
            throw new ArgumentOutOfRangeException(nameof(startedAtUtc), "A process start time must be valid.");

        return new GameProcessIdentity(processId, utc.Ticks);
    }

    public bool Matches(int processId, DateTime startedAtUtc)
    {
        if (processId <= 0 || ProcessId != processId) return false;
        var utc = startedAtUtc.Kind == DateTimeKind.Utc
            ? startedAtUtc
            : startedAtUtc.ToUniversalTime();
        return StartTimeUtcTicks == utc.Ticks;
    }
}
