namespace PKForge.Domain;

/// <summary>Something on the park's map the pad's pointer can rest on: a Pokémon, the statue, the snowman.</summary>
public sealed record ParkPointerTarget(string Id, float X, float Y);

/// <summary>
/// The pad's pointer on the park's map, in art pixels: where a press of the D-pad takes it (the
/// nearest thing that way, preferring straight ahead over off to the side), and what it rests on.
/// </summary>
public static class ParkPointer
{
    /// <summary>How close the pointer must be to rest on something, in art pixels.</summary>
    public const float Reach = 14;

    /// <summary>
    /// The nearest target from (<paramref name="x"/>, <paramref name="y"/>) in the direction
    /// (<paramref name="dx"/>, <paramref name="dy"/>), each -1, 0 or 1: one ahead within about 65° of it,
    /// scored by how far ahead plus twice how far off to the side. <paramref name="current"/> is skipped.
    /// Null when nothing lies that way.
    /// </summary>
    public static ParkPointerTarget? Next(float x, float y, int dx, int dy, IEnumerable<ParkPointerTarget> targets, string? current = null)
    {
        if (dx == 0 && dy == 0) return null;
        var length = MathF.Sqrt(dx * dx + dy * dy);
        float ux = dx / length, uy = dy / length;
        ParkPointerTarget? best = null;
        var bestScore = float.MaxValue;
        foreach (var target in targets)
        {
            if (target.Id == current) continue;
            float vx = target.X - x, vy = target.Y - y;
            var ahead = vx * ux + vy * uy;
            if (ahead <= 2) continue;
            var aside = MathF.Abs(vx * uy - vy * ux);
            if (aside > ahead * 2.2f) continue;
            var score = ahead + aside * 2;
            if (score < bestScore) { bestScore = score; best = target; }
        }
        return best;
    }

    /// <summary>The target the pointer rests on: the nearest within <see cref="Reach"/>, or null.</summary>
    public static ParkPointerTarget? Under(float x, float y, IEnumerable<ParkPointerTarget> targets)
    {
        ParkPointerTarget? best = null;
        var bestDistance = Reach * Reach;
        foreach (var target in targets)
        {
            var distance = (target.X - x) * (target.X - x) + (target.Y - y) * (target.Y - y);
            if (distance <= bestDistance) { bestDistance = distance; best = target; }
        }
        return best;
    }
}
