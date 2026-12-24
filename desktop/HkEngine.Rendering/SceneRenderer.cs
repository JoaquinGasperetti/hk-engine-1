using System.IO;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using HelixToolkit.Maths;
using HelixToolkit.SharpDX;
using HelixToolkit.SharpDX.Assimp;
using HelixToolkit.Wpf.SharpDX;
using HkEngine.Core;
using SharpDX;
using MediaColor = System.Windows.Media.Color;
using Vector3D = System.Windows.Media.Media3D.Vector3D;

namespace HkEngine.Rendering;

public static class SceneRenderer
{
    public static readonly IReadOnlyDictionary<int, string> DefaultWallColors = new Dictionary<int, string>
    {
        [1] = "#8995A3",
        [2] = "#986846",
        [3] = "#8C3445",
        [4] = "#3CA874",
        [5] = "#A48E4E"
    };

    public static string GetEntityFallbackColor(string kind) => kind.ToLowerInvariant() switch
    {
        "enemy" => "#EB343A",
        "npc" => "#55D8FF",
        "switch" => "#25D6B1",
        "item" => "#FFC34D",
        _ => "#B7C5D9"
    };

    public static PBRMaterial CreateMaterial(string hex, float diffuse = 0.85f, float metallic = 0.05f, bool emissive = false)
    {
        var c = ParseColor(hex);
        var rgb = new Color4(c.R / 255f, c.G / 255f, c.B / 255f, 1);
        return new PBRMaterial
        {
            AlbedoColor = new Color4(rgb.Red * diffuse, rgb.Green * diffuse, rgb.Blue * diffuse, 1),
            MetallicFactor = metallic,
            RoughnessFactor = metallic > 0.4f ? 0.32f : 0.78f,
            EmissiveColor = emissive ? new Color4(rgb.Red, rgb.Green, rgb.Blue, 1) : new Color4(0, 0, 0, 1),
            RenderShadowMap = true
        };
    }

    public static PBRMaterial BuildSurfaceMaterial(string? projectRoot, SurfaceMaterialDocument doc, Action<string>? onWarning = null)
    {
        var c = ParseColor(doc.Color);
        var hasAlbedo = false;
        var mat = new PBRMaterial
        {
            MetallicFactor = (float)Math.Clamp(doc.Metallic, 0, 1),
            RoughnessFactor = (float)Math.Clamp(doc.Roughness, 0, 1),
            RenderShadowMap = true
        };
        if (!string.IsNullOrWhiteSpace(projectRoot))
        {
            var albedo = TryLoadTexture(projectRoot, doc.AlbedoMap, onWarning);
            if (albedo is not null) { mat.AlbedoMap = albedo; hasAlbedo = true; }
            var normal = TryLoadTexture(projectRoot, doc.NormalMap, onWarning);
            if (normal is not null) mat.NormalMap = normal;
            var rough = TryLoadTexture(projectRoot, doc.RoughnessMap, onWarning);
            if (rough is not null) mat.RoughnessMetallicMap = rough;
        }
        mat.AlbedoColor = hasAlbedo
            ? new Color4(1f, 1f, 1f, 1f)
            : new Color4(c.R / 255f, c.G / 255f, c.B / 255f, 1f);
        return mat;
    }

    public static TextureModel? TryLoadTexture(string projectRoot, string? relPath, Action<string>? onWarning = null)
    {
        if (string.IsNullOrWhiteSpace(relPath)) return null;
        var full = Path.GetFullPath(Path.Combine(projectRoot, relPath.Replace('/', Path.DirectorySeparatorChar)));
        if (!File.Exists(full)) return null;
        try
        {
            var bytes = File.ReadAllBytes(full);
            return TextureModel.Create(new MemoryStream(bytes));
        }
        catch (Exception ex)
        {
            onWarning?.Invoke($"No se pudo leer la textura '{relPath}': {ex.Message}");
            return null;
        }
    }

    public static Transform3DGroup BuildEntityTransform(EntityDocument entity, bool importedModel, double? overrideX = null, double? overrideZ = null, double? overrideY = null, double? overrideRotY = null)
    {
        var scale = importedModel ? entity.ModelScale : entity.ModelScale / SceneMetrics.DefaultEntityScale;
        var gx = overrideX ?? entity.X;
        var gz = overrideZ ?? entity.Y;
        var gy = overrideY ?? entity.ModelY;
        var rotY = overrideRotY ?? entity.RotationY;
        return new Transform3DGroup
        {
            Children = new Transform3DCollection
            {
                new ScaleTransform3D(scale, scale, scale),
                new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 1, 0), rotY)),
                new TranslateTransform3D(SceneMetrics.GridToWorld(gx), gy, SceneMetrics.GridToWorld(gz))
            }
        };
    }

    public static bool TryComputeAutoScale(HelixToolkitScene scene, double targetHeightMeters, out double scale, out double rawHeight)
    {
        scale = 1.0;
        rawHeight = 0;
        if (scene.Root is null) return false;
        var minY = float.MaxValue;
        var maxY = float.MinValue;
        var stack = new Stack<HelixToolkit.SharpDX.Model.Scene.SceneNode>();
        stack.Push(scene.Root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node.HasBound)
            {
                var b = node.BoundsWithTransform;
                if (b.Minimum.Y < minY) minY = b.Minimum.Y;
                if (b.Maximum.Y > maxY) maxY = b.Maximum.Y;
            }
            if (node.Items is not null)
                foreach (var child in node.Items) stack.Push(child);
        }
        if (maxY <= minY || float.IsInfinity(minY) || float.IsInfinity(maxY)) return false;
        rawHeight = maxY - minY;
        if (rawHeight < 0.0001) return false;
        scale = Math.Clamp(targetHeightMeters / rawHeight, 0.0001, 1000);
        return true;
    }

    public static MediaColor ScaleColor(MediaColor color, double intensity)
    {
        var amount = Math.Clamp(intensity, 0, 3);
        return MediaColor.FromRgb(
            (byte)Math.Min(255, color.R * amount),
            (byte)Math.Min(255, color.G * amount),
            (byte)Math.Min(255, color.B * amount));
    }

    public static MediaColor ParseColor(string value) =>
        HexColorHelper.TryParseRgbHex(value, out var r, out var g, out var b)
            ? MediaColor.FromRgb(r, g, b)
            : MediaColor.FromRgb(255, 220, 175);

    public static void ApplyUvScale(HelixToolkit.SharpDX.MeshGeometry3D geometry, double scaleX, double scaleY)
    {
        var sx = (float)Math.Clamp(scaleX <= 0 ? 1.0 : scaleX, 0.05, 64.0);
        var sy = (float)Math.Clamp(scaleY <= 0 ? 1.0 : scaleY, 0.05, 64.0);
        if (Math.Abs(sx - 1f) < 0.0001f && Math.Abs(sy - 1f) < 0.0001f) return;
        var uvs = geometry.TextureCoordinates;
        if (uvs is null || uvs.Count == 0) return;
        for (var i = 0; i < uvs.Count; i++)
            uvs[i] = new System.Numerics.Vector2(uvs[i].X * sx, uvs[i].Y * sy);
        geometry.UpdateVertices();
    }

    public static MediaColor ComputeAmbientColor(MapDocument map)
    {
        var lightMul = Math.Clamp(map.Atmosphere.LightMul, 0, 3);
        var amount = Math.Clamp(map.Lighting.Ambient * lightMul, 0.02, 1.0);
        var tint = HexColorHelper.TryParseRgbHex(map.Atmosphere.AmbientColor, out var r, out var g, out var b)
            ? MediaColor.FromRgb(r, g, b)
            : MediaColor.FromRgb(255, 255, 255);
        return MediaColor.FromRgb(
            (byte)Math.Clamp(tint.R * amount, 0, 255),
            (byte)Math.Clamp(tint.G * amount, 0, 255),
            (byte)Math.Clamp(tint.B * amount, 0, 255));
    }

    public static MediaColor ResolveBackgroundColor(MapDocument map)
    {
        if (map.Atmosphere.FogEnabled && HexColorHelper.TryParseRgbHex(map.Atmosphere.FogColor, out var fr, out var fg, out var fb))
            return MediaColor.FromRgb(fr, fg, fb);
        return MediaColor.FromRgb(
            (byte)Math.Clamp(map.Atmosphere.ClearR, 0, 255),
            (byte)Math.Clamp(map.Atmosphere.ClearG, 0, 255),
            (byte)Math.Clamp(map.Atmosphere.ClearB, 0, 255));
    }
}
