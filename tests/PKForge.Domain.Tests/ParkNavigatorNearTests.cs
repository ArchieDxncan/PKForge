using PKForge.Domain;
using Xunit;

namespace PKForge.Domain.Tests;

/// <summary>The nearest open cell to any point: the same answer as the plain search over whole
/// squares it replaced (only each ring's edge is looked at now).</summary>
public sealed class ParkNavigatorNearTests
{
    [Theory]
    [InlineData(ParkTraversal.Land)]
    [InlineData(ParkTraversal.Water)]
    [InlineData(ParkTraversal.Land | ParkTraversal.Water)]
    public void TheNearestOpenCellIsTheSameAsTheWholeSquareSearch(ParkTraversal traversal)
    {
        var map = ParkMap.Park;
        var navigator = ParkNavigator.For(map, traversal);
        int columns = map.Width / ParkMap.Cell, rows = map.Height / ParkMap.Cell;
        var open = new bool[columns * rows];
        foreach (var cell in navigator.OpenCells) open[cell] = true;

        int Reference(int cx, int cy)
        {
            float x = (cx + .5f) * ParkMap.Cell, y = (cy + .5f) * ParkMap.Cell;
            for (var ring = 0; ring < Math.Max(columns, rows); ring++)
            {
                var best = -1; var bestDistance = float.MaxValue;
                for (var dy = -ring; dy <= ring; dy++)
                for (var dx = -ring; dx <= ring; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != ring) continue;
                    int nx = cx + dx, ny = cy + dy;
                    if (nx < 0 || ny < 0 || nx >= columns || ny >= rows || !open[ny * columns + nx]) continue;
                    float ex = (nx + .5f) * ParkMap.Cell - x, ey = (ny + .5f) * ParkMap.Cell - y;
                    var d = ex * ex + ey * ey;
                    if (d < bestDistance) { bestDistance = d; best = ny * columns + nx; }
                }
                if (best >= 0) return best;
            }
            return -1;
        }

        var random = new Random(4);
        for (var i = 0; i < 1500; i++)
        {
            int cx = random.Next(columns), cy = random.Next(rows);
            Assert.Equal(Reference(cx, cy), navigator.CellNear((cx + .5f) * ParkMap.Cell, (cy + .5f) * ParkMap.Cell));
        }
    }
}
