namespace AulaVirtual.Modules.Exams.Api.Background;

/// <summary>Wakes up a background task. One pending notice is enough: each time, the task looks at everything pending.</summary>
internal abstract class WorkerSignal : IDisposable
{
    private readonly SemaphoreSlim pending = new(0, 1);

    public void Notify()
    {
        try
        {
            pending.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already notified.
        }
    }

    public Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) => pending.WaitAsync(timeout, cancellationToken);

    public void Dispose() => pending.Dispose();
}

internal static class WorkerTimes
{
    private static readonly TimeSpan[] RetryDelays =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30)];

    /// <summary>So the tasks do not compete with the start-up, which has very little CPU in the free plan.</summary>
    public static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(30);

    public static TimeSpan RetryAfter(int failures) => RetryDelays[Math.Clamp(failures, 1, RetryDelays.Length) - 1];
}
