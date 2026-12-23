using System.Text.Json;
using System.Text.Json.Serialization;
using System.IO;

namespace HkEngine.Studio;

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
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class SpawnDocument { public double X { get; set; } = 2.5; public double Y { get; set; } = 2.5; public double Ang { get; set; } }
public sealed class AtmosphereDocument { public int ClearR { get; set; } = 12; public int ClearG { get; set; } = 16; public int ClearB { get; set; } = 24; public double LightMul { get; set; } = 1; }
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
public sealed class PointLightDocument { public double X { get; set; } public double Y { get; set; } = 2; public double Z { get; set; } public string Color { get; set; } = "#ffbd75"; public double Range { get; set; } = 8; public double Intensity { get; set; } = 1; public override string ToString() => $"Point light · {Color} · R {Range:0.#}"; }
public sealed class EntityDocument
{
    public string Kind { get; set; } = "prop";
    public double X { get; set; }
    public double Y { get; set; }
    public string Label { get; set; } = "Entity";
    public string Dialog { get; set; } = "";
    public string? Model { get; set; }
    public double ModelY { get; set; }
    public double ModelScale { get; set; } = 0.55;
    public double RotationY { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public override string ToString() => $"{Kind} · {Label}";
}

public static class ProjectFiles
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public static ProjectDocument LoadProject(string file) => JsonSerializer.Deserialize<ProjectDocument>(File.ReadAllText(file), Options) ?? throw new InvalidDataException("Project JSON is empty.");
    public static void SaveProject(string file, ProjectDocument project) => File.WriteAllText(file, JsonSerializer.Serialize(project, Options) + Environment.NewLine);
    public static MapDocument LoadMap(string file)
    {
        var map = JsonSerializer.Deserialize<MapDocument>(File.ReadAllText(file), Options) ?? throw new InvalidDataException("Map JSON is empty.");
        map.Spawn ??= new();
        map.Atmosphere ??= new();
        map.Grid ??= [];
        map.Entities ??= [];
        map.Lighting ??= new();
        map.Lighting.PointLights ??= [];
        return map;
    }
    public static void SaveMap(string file, MapDocument map) => File.WriteAllText(file, JsonSerializer.Serialize(map, Options) + Environment.NewLine);
}
