namespace Orbit.WorkerAgent.Protocol;

/// <summary>Exponential backoff (1, 2, 4, 8, then 15s) with ±20% jitter.</summary>
public class ReconnectBackoff(Func<double>? nextDouble = null)
{
    private static readonly double[] StepSeconds = [1, 2, 4, 8, 15];
    private const double Jitter = 0.2;

    private readonly Func<double> _nextDouble = nextDouble ?? Random.Shared.NextDouble;
    private int _attempt;

    public TimeSpan NextDelay()
    {
        var seconds = StepSeconds[_attempt];
        if (_attempt < StepSeconds.Length - 1) _attempt++;

        // Maps [0, 1) to a factor in [0.8, 1.2).
        var factor = 1 + (_nextDouble() * 2 - 1) * Jitter;
        return TimeSpan.FromSeconds(seconds * factor);
    }

    public void Reset() => _attempt = 0;
}
