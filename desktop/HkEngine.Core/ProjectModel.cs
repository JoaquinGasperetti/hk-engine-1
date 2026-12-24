using System.Text.Json;
using System.Text.Json.Serialization;

namespace HkEngine.Core;

public sealed class ProjectDocument
{
    public string Name { get; set; } = "HK Game";
    public string Author { get; set; } = "";
    public string Genre { get; set; } = "3D";
    public string Version { get; set; } = "1.0";
    public string StartMap { get; set; } = "level_01";
    public string Platform { get; set; } = "windows";
    public string Renderer { get; set; } = "directx11";
}

public sealed class MapDocument
{
    public string Name { get; set; } = "New Scene";
    public SpawnDocument Spawn { get; set; } = new();
    public AtmosphereDocument Atmosphere { get; set; } = new();
    public List<List<int>> Grid { get; set; } = [];
    public List<EntityDocument> Entities { get; set; } = [];
    public LightingDocument Lighting { get; set; } = new();
    public SurfaceMaterialDocument FloorMaterial { get; set; } = new() { Color = "#667386", Metallic = 0.18, Roughness = 0.78 };
    public Dictionary<string, SurfaceMaterialDocument> WallMaterials { get; set; } = new();
    public string? AmbientAudio { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class SurfaceMaterialDocument
{
    public string Color { get; set; } = "#8995A3";
    public string? AlbedoMap { get; set; }
    public string? NormalMap { get; set; }
    public string? RoughnessMap { get; set; }
    public double Metallic { get; set; } = 0.15;
    public double Roughness { get; set; } = 0.78;
    public double UvScaleX { get; set; } = 1.0;
    public double UvScaleY { get; set; } = 1.0;
}

public sealed class SpawnDocument
{
    public double X { get; set; } = 2.5;
    public double Y { get; set; } = 2.5;
    public double Ang { get; set; }
}

public sealed class AtmosphereDocument
{
    public int ClearR { get; set; } = 12;
    public int ClearG { get; set; } = 16;
    public int ClearB { get; set; } = 24;
    public double LightMul { get; set; } = 1;
    public string AmbientColor { get; set; } = "#FFFFFF";
    public bool FogEnabled { get; set; }
    public string FogColor { get; set; } = "#101824";
    public double FogStart { get; set; } = 8.0;
    public double FogEnd { get; set; } = 36.0;
}

public sealed class LightingDocument
{
    public string Mode { get; set; } = "realtime";
    public double Yaw { get; set; } = 0.72;
    public double Elevation { get; set; } = 0.85;
    public double Intensity { get; set; } = 1;
    public double Ambient { get; set; } = 0.32;
    public string Color { get; set; } = "#fff1d0";
    public bool Shadows { get; set; } = true;
    public int ShadowResolution { get; set; } = 1024;
    public List<PointLightDocument> PointLights { get; set; } = [];
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class PointLightDocument
{
    public double X { get; set; }
    public double Y { get; set; } = 2;
    public double Z { get; set; }
    public string Color { get; set; } = "#ffbd75";
    public double Range { get; set; } = 8;
    public double Intensity { get; set; } = 1;
    public override string ToString() => $"Point light · {Color} · R {Range:0.#}";
}

public sealed class EntityDocument
{
    public bool Enabled { get; set; } = true;
    public string Kind { get; set; } = "prop";
    public double X { get; set; }
    public double Y { get; set; }
    public string Label { get; set; } = "Entity";
    public string Dialog { get; set; } = "";
    public string? Model { get; set; }
    public double ModelY { get; set; }
    public double ModelScale { get; set; } = 0.55;
    public double RotationY { get; set; }
    public string? TargetMap { get; set; }
    public double PatrolDistance { get; set; }
    public double PatrolSpeed { get; set; } = 1.5;
    public string? Script { get; set; }
    public Dictionary<string, string>? ScriptProperties { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    public EntityDocument Clone() => new()
    {
        Enabled = Enabled,
        Kind = Kind,
        X = X,
        Y = Y,
        Label = Label + " (copia)",
        Dialog = Dialog,
        Model = Model,
        ModelY = ModelY,
        ModelScale = ModelScale,
        RotationY = RotationY,
        TargetMap = TargetMap,
        PatrolDistance = PatrolDistance,
        PatrolSpeed = PatrolSpeed,
        Script = Script,
        ScriptProperties = ScriptProperties is null ? null : new Dictionary<string, string>(ScriptProperties),
        Extra = Extra is null ? null : new Dictionary<string, JsonElement>(Extra)
    };

    public override string ToString() => $"{Kind} · {Label}";
}

public sealed class PrefabDocument
{
    public string Name { get; set; } = "Nuevo Prefab";
    public EntityDocument Entity { get; set; } = new();
}

public static class ProjectFiles
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static ProjectDocument LoadProject(string file) =>
        JsonSerializer.Deserialize<ProjectDocument>(File.ReadAllText(file), Options)
        ?? throw new InvalidDataException("Project JSON is empty.");

    public static void SaveProject(string file, ProjectDocument project) =>
        File.WriteAllText(file, JsonSerializer.Serialize(project, Options) + Environment.NewLine);

    public static MapDocument LoadMap(string file)
    {
        var map = JsonSerializer.Deserialize<MapDocument>(File.ReadAllText(file), Options)
            ?? throw new InvalidDataException("Map JSON is empty.");
        NormalizeMap(map);
        return map;
    }

    public static void NormalizeMap(MapDocument map)
    {
        map.Spawn ??= new();
        map.Atmosphere ??= new();
        map.Grid ??= [];
        map.Entities ??= [];
        map.Lighting ??= new();
        map.Lighting.PointLights ??= [];
        map.FloorMaterial ??= new() { Color = "#667386", Metallic = 0.18, Roughness = 0.78 };
        map.WallMaterials ??= new();
        var defaultWalls = new Dictionary<string, string>
        {
            ["1"] = "#8995A3",
            ["2"] = "#986846",
            ["3"] = "#8C3445",
            ["4"] = "#3CA874",
            ["5"] = "#A48E4E"
        };
        foreach (var (key, color) in defaultWalls)
        {
            if (!map.WallMaterials.ContainsKey(key))
                map.WallMaterials[key] = new SurfaceMaterialDocument { Color = color, Metallic = 0.22, Roughness = 0.78 };
        }
    }

    public static void SaveMap(string file, MapDocument map) =>
        File.WriteAllText(file, JsonSerializer.Serialize(map, Options) + Environment.NewLine);

    public static string SerializeMap(MapDocument map) =>
        JsonSerializer.Serialize(map, Options);

    public static MapDocument DeserializeMap(string json)
    {
        var map = JsonSerializer.Deserialize<MapDocument>(json, Options)
            ?? throw new InvalidDataException("Map snapshot is empty.");
        NormalizeMap(map);
        return map;
    }

    public static PrefabDocument LoadPrefab(string file) =>
        JsonSerializer.Deserialize<PrefabDocument>(File.ReadAllText(file), Options)
        ?? throw new InvalidDataException("Prefab JSON is empty.");

    public static void SavePrefab(string file, PrefabDocument prefab) =>
        File.WriteAllText(file, JsonSerializer.Serialize(prefab, Options) + Environment.NewLine);
}
