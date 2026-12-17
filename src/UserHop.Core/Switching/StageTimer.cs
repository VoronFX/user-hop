using System.Diagnostics;

namespace UserHop;

internal sealed class StageTimer
{
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private readonly List<(string Stage, TimeSpan Duration)> _stages = [];
    private TimeSpan _lastMark;

    public IReadOnlyList<(string Stage, TimeSpan Duration)> Stages => _stages;

    public void Add(string stage, TimeSpan duration) => _stages.Add((stage, duration));

    public void Mark(string stage)
    {
        var now = _stopwatch.Elapsed;
        _stages.Add((stage, now - _lastMark));
        _lastMark = now;
    }

    public override string ToString() =>
        string.Join(", ", _stages.Select(stage => $"{stage.Stage} {stage.Duration.TotalMilliseconds:0} ms"));
}
