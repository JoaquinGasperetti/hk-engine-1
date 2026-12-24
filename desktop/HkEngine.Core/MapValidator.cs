namespace HkEngine.Core;

public sealed record ValidationIssue(LogLevel Level, string Message);

public static class MapValidator
{
    public static List<ValidationIssue> Validate(MapDocument map, string? projectRoot)
    {
        var issues = new List<ValidationIssue>();
        if (map.Grid.Count == 0 || map.Grid.All(r => r.Count == 0))
        {
            issues.Add(new(LogLevel.Error, "El mapa no tiene grilla definida."));
            return issues;
        }

        if (!GridCollision.CanWalk(map, map.Spawn.X, map.Spawn.Y))
            issues.Add(new(LogLevel.Warn, $"El Spawn ({map.Spawn.X:0.##}, {map.Spawn.Y:0.##}) está dentro de un muro o fuera del mapa."));

        foreach (var entity in map.Entities)
        {
            if (string.IsNullOrWhiteSpace(entity.Label))
                issues.Add(new(LogLevel.Warn, $"Hay una entidad de tipo '{entity.Kind}' sin nombre."));

            if (!string.IsNullOrWhiteSpace(entity.Model) && !string.IsNullOrWhiteSpace(projectRoot))
            {
                var fullPath = Path.GetFullPath(Path.Combine(projectRoot, entity.Model.Replace('/', Path.DirectorySeparatorChar)));
                if (!File.Exists(fullPath))
                    issues.Add(new(LogLevel.Error, $"Entidad '{entity.Label}': no existe el modelo '{entity.Model}'."));
            }

            if (entity.ModelScale <= 0)
                issues.Add(new(LogLevel.Warn, $"Entidad '{entity.Label}': escala inválida ({entity.ModelScale:0.##})."));

            if (!string.IsNullOrWhiteSpace(entity.Script) && !string.IsNullOrWhiteSpace(projectRoot))
            {
                var scriptPath = Path.GetFullPath(Path.Combine(projectRoot, entity.Script.Replace('/', Path.DirectorySeparatorChar)));
                if (!File.Exists(scriptPath))
                    issues.Add(new(LogLevel.Error, $"Entidad '{entity.Label}': no existe el script '{entity.Script}'."));
            }

            if (!string.IsNullOrWhiteSpace(entity.TargetMap) && !string.IsNullOrWhiteSpace(projectRoot))
            {
                var targetMapPath = Path.Combine(projectRoot, "maps", entity.TargetMap.Trim() + ".json");
                if (!File.Exists(targetMapPath))
                    issues.Add(new(LogLevel.Error, $"Entidad '{entity.Label}': el mapa destino '{entity.TargetMap}' no existe."));
            }
        }

        if (map.Lighting.PointLights.Count > SceneMetrics.MaxPointLights)
            issues.Add(new(LogLevel.Warn, $"La escena tiene {map.Lighting.PointLights.Count} luces puntuales; el viewport solo renderiza las primeras {SceneMetrics.MaxPointLights}."));

        if (!HexColorHelper.TryParseRgbHex(map.Lighting.Color, out _, out _, out _))
            issues.Add(new(LogLevel.Warn, $"Color del sol inválido: '{map.Lighting.Color}'."));

        foreach (var light in map.Lighting.PointLights)
        {
            if (!HexColorHelper.TryParseRgbHex(light.Color, out _, out _, out _))
                issues.Add(new(LogLevel.Warn, $"Una luz puntual tiene color inválido: '{light.Color}'."));
            if (light.Range <= 0)
                issues.Add(new(LogLevel.Warn, "Hay una luz puntual con alcance <= 0."));
        }

        if (!string.IsNullOrWhiteSpace(projectRoot))
        {
            if (!string.IsNullOrWhiteSpace(map.AmbientAudio))
            {
                var audioPath = Path.GetFullPath(Path.Combine(projectRoot, map.AmbientAudio.Replace('/', Path.DirectorySeparatorChar)));
                if (!File.Exists(audioPath))
                    issues.Add(new(LogLevel.Error, $"Audio ambiente: no existe '{map.AmbientAudio}'."));
            }
            CheckTexture(issues, projectRoot, "Suelo", "Albedo", map.FloorMaterial.AlbedoMap);
            CheckTexture(issues, projectRoot, "Suelo", "Normal", map.FloorMaterial.NormalMap);
            CheckTexture(issues, projectRoot, "Suelo", "Roughness", map.FloorMaterial.RoughnessMap);
            foreach (var (key, mat) in map.WallMaterials)
            {
                CheckTexture(issues, projectRoot, $"Muro {key}", "Albedo", mat.AlbedoMap);
                CheckTexture(issues, projectRoot, $"Muro {key}", "Normal", mat.NormalMap);
                CheckTexture(issues, projectRoot, $"Muro {key}", "Roughness", mat.RoughnessMap);
            }
        }

        return issues;
    }

    private static void CheckTexture(List<ValidationIssue> issues, string projectRoot, string surface, string slot, string? relPath)
    {
        if (string.IsNullOrWhiteSpace(relPath)) return;
        var full = Path.GetFullPath(Path.Combine(projectRoot, relPath.Replace('/', Path.DirectorySeparatorChar)));
        if (!File.Exists(full))
            issues.Add(new(LogLevel.Error, $"{surface} ({slot}): no existe la textura '{relPath}'."));
    }
}
