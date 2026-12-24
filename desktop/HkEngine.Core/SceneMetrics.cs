namespace HkEngine.Core;

public static class SceneMetrics
{
    public const double TileSize = 2.0;
    public const double WallHeight = 3.4;
    public const double FloorThickness = 0.16;
    public const double PlayerEyeHeight = 1.55;
    public const double DefaultPlayerRadius = 0.25;
    public const double DefaultEntityScale = 0.55;
    public const int MaxPointLights = 7;

    public static double GridToWorld(double gridCoordinate) => gridCoordinate * TileSize;
    public static double WorldToGrid(double worldCoordinate) => worldCoordinate / TileSize;
}
