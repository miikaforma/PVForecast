namespace PVForecast.Solar;

/// <summary>How high obstacles reach in each direction, seen from the panels.</summary>
public sealed class Horizon
{
    // Trees and roof edges do not cover all panels at the same moment, so the shade comes and goes gradually.
    private const double HalfTransition = 3;

    private readonly double[] _elevations;

    /// <param name="elevations">
    /// Obstacle height in degrees at evenly spaced directions, clockwise from north. Directions in between are interpolated.
    /// </param>
    public Horizon(IEnumerable<double> elevations)
    {
        _elevations = elevations.ToArray();
        if (_elevations.Length == 0) throw new ArgumentException("At least one direction is needed", nameof(elevations));
    }

    /// <summary>Share of direct sunlight that reaches the panels, 0-1.</summary>
    public double VisibleSun(SolarPosition sun)
    {
        var position = sun.Azimuth / 360 * _elevations.Length;
        var index = (int)position;
        var from = _elevations[index % _elevations.Length];
        var to = _elevations[(index + 1) % _elevations.Length];
        var obstacle = from + (to - from) * (position - index);
        // No obstacle means no shade, not a half-covered sun at the horizon.
        return obstacle <= 0
            ? 1
            : Math.Clamp((90 - sun.ApparentZenith - obstacle + HalfTransition) / (2 * HalfTransition), 0, 1);
    }
}
