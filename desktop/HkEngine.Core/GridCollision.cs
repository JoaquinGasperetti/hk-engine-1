namespace HkEngine.Core;

public static class GridCollision
{
    public static bool CanWalk(MapDocument? map, double x, double z, double radius = SceneMetrics.DefaultPlayerRadius)
    {
        if (map is null) return false;
        return IsFloor(map, x - radius, z - radius)
            && IsFloor(map, x + radius, z - radius)
            && IsFloor(map, x - radius, z + radius)
            && IsFloor(map, x + radius, z + radius);
    }

    public static bool IsFloor(MapDocument map, double sampleX, double sampleZ)
    {
        var gridX = (int)Math.Floor(sampleX);
        var gridZ = (int)Math.Floor(sampleZ);
        return gridZ >= 0
            && gridZ < map.Grid.Count
            && gridX >= 0
            && gridX < map.Grid[gridZ].Count
            && map.Grid[gridZ][gridX] == 0;
    }
}
