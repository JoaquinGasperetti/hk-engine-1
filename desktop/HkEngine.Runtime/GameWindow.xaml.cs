using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using HelixToolkit.Geometry;
using HelixToolkit.Maths;
using HelixToolkit.SharpDX;
using HelixToolkit.SharpDX.Assimp;
using HelixToolkit.Wpf.SharpDX;
using HkEngine.Core;
using Microsoft.Win32;
using SharpDX;
using MediaColor = System.Windows.Media.Color;
using Vector3D = System.Windows.Media.Media3D.Vector3D;

namespace HkEngine.Runtime;

public partial class GameWindow : Window
{
    private readonly DefaultEffectsManager _effectsManager = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = new();
    private readonly HashSet<Key> _keys = [];
    private readonly Dictionary<string, HelixToolkitScene> _modelCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<EntityDocument, Element3D> _entityModels = new();
    private readonly List<HelixToolkitScene> _ownedScenes = [];

    private string? _projectFile;
    private ProjectDocument? _project;
    private MapDocument? _map;
    private PlaySession? _session;
    private long _lastTimestamp;
    private bool _paused;
    private bool _mouseLook;
    private Point _lastMouse;

    public GameWindow()
    {
        InitializeComponent();
        GameViewport.EffectsManager = _effectsManager;
        GameViewport.IsShadowMappingEnabled = true;

        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
        _timer.Tick += (_, _) => Tick();
        Closed += (_, _) =>
        {
            _timer.Stop();
            DisposeResources();
            _effectsManager.Dispose();
        };

        var projectPath = ResolveInitialProjectPath();
        if (projectPath is not null)
        {
            LoadGame(projectPath);
        }
        else
        {
            var dialog = new OpenFileDialog
            {
                Filter = "Proyecto HK (project.json)|project.json",
                Title = "Seleccioná el proyecto de HK Engine a ejecutar"
            };
            if (dialog.ShowDialog(this) == true) LoadGame(dialog.FileName);
            else Close();
        }
    }

    private static string? ResolveInitialProjectPath()
    {
        var args = Environment.GetCommandLineArgs();
        if (args.Length > 1 && File.Exists(args[1]))
            return Path.GetFullPath(args[1]);

        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "game", "project.json"),
            Path.Combine(baseDir, "project.json"),
            Path.Combine(baseDir, "templates", "fps_exploration", "project.json"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "templates", "fps_exploration", "project.json"))
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private void LoadGame(string projectPath)
    {
        try
        {
            _projectFile = Path.GetFullPath(projectPath);
            _project = ProjectFiles.LoadProject(_projectFile);
            var root = Path.GetDirectoryName(_projectFile)!;
            var mapPath = Path.Combine(root, "maps", _project.StartMap + ".json");
            if (!File.Exists(mapPath))
                mapPath = Directory.EnumerateFiles(Path.Combine(root, "maps"), "*.json").OrderBy(f => f).First();

            _map = ProjectFiles.LoadMap(mapPath);
            Title = $"{_project.Name} — HK Engine";
            TitleHudText.Text = $"{_project.Name.ToUpperInvariant()} · {_map.Name}";
            StartLevel();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"No se pudo cargar el juego:\n{ex.Message}", "HK Engine Runtime", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
    }

    private void StartLevel()
    {
        if (_map is null) return;
        _paused = false;
        _mouseLook = false;
        _keys.Clear();
        PauseOverlay.Visibility = Visibility.Collapsed;
        DialogHud.Visibility = Visibility.Collapsed;
        PromptHud.Visibility = Visibility.Collapsed;

        DisposeResources();
        BuildScene();
        _session = new PlaySession(_map);
        UpdateHud();
        UpdateCamera();

        _clock.Restart();
        _lastTimestamp = _clock.ElapsedTicks;
        _timer.Start();
    }

    private void DisposeResources()
    {
        WorldGeometry.Children.Clear();
        foreach (var model in _entityModels.Values)
            if (model is IDisposable d) d.Dispose();
        _entityModels.Clear();
        foreach (var scene in _ownedScenes)
            if (scene is IDisposable d) d.Dispose();
        _ownedScenes.Clear();
        foreach (var scene in _modelCache.Values)
            if (scene is IDisposable d) d.Dispose();
        _modelCache.Clear();
    }

    private void BuildScene()
    {
        if (_map is null || _projectFile is null) return;
        var root = Path.GetDirectoryName(_projectFile)!;
        var grid = _map.Grid;
        var rows = grid.Count;
        var cols = rows == 0 ? 0 : grid.Max(r => r.Count);
        if (rows == 0 || cols == 0) return;

        GameViewport.BackgroundColor = MediaColor.FromRgb(
            (byte)Math.Clamp(_map.Atmosphere.ClearR, 0, 255),
            (byte)Math.Clamp(_map.Atmosphere.ClearG, 0, 255),
            (byte)Math.Clamp(_map.Atmosphere.ClearB, 0, 255));

        ShadowMap.OrthoWidth = Math.Max(20, Math.Max(rows, cols) * 2.6);
        ShadowMap.Distance = Math.Max(30, Math.Max(rows, cols) * 3.5);
        var shadowRes = Math.Clamp(_map.Lighting.ShadowResolution, 256, 4096);
        ShadowMap.Resolution = new Size(shadowRes, shadowRes);

        const float tile = (float)SceneMetrics.TileSize;
        const float halfTile = tile * 0.5f;
        const float wallHeight = (float)SceneMetrics.WallHeight;
        const float floorThick = (float)SceneMetrics.FloorThickness;

        var floorBuilder = new MeshBuilder();
        var wallModels = new Dictionary<int, MeshBuilder>();
        var wallColors = new Dictionary<int, string>
        {
            [1] = "#8995A3",
            [2] = "#986846",
            [3] = "#8C3445",
            [4] = "#3CA874",
            [5] = "#A48E4E"
        };

        for (var row = 0; row < rows; row++)
        {
            for (var col = 0; col < grid[row].Count; col++)
            {
                var cell = grid[row][col];
                if (cell == 0)
                    floorBuilder.AddBox(new Vector3(col * tile + halfTile, -floorThick * 0.5f, row * tile + halfTile), tile, floorThick, tile);
                else
                {
                    if (!wallModels.TryGetValue(cell, out var builder))
                        wallModels[cell] = builder = new MeshBuilder();
                    builder.AddBox(new Vector3(col * tile + halfTile, wallHeight * 0.5f, row * tile + halfTile), tile, wallHeight, tile);
                }
            }
        }

        AddMesh(floorBuilder, BuildSurfaceMaterial(root, _map.FloorMaterial), true);
        foreach (var (cell, builder) in wallModels)
        {
            var key = cell.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var wallDoc = _map.WallMaterials.TryGetValue(key, out var wd)
                ? wd
                : new SurfaceMaterialDocument { Color = wallColors.GetValueOrDefault(cell, "#8995A3"), Metallic = 0.22, Roughness = 0.78 };
            AddMesh(builder, BuildSurfaceMaterial(root, wallDoc), true);
        }

        foreach (var entity in _map.Entities)
        {
            if (!string.IsNullOrWhiteSpace(entity.Model))
            {
                var modelPath = Path.GetFullPath(Path.Combine(root, entity.Model.Replace('/', Path.DirectorySeparatorChar)));
                if (File.Exists(modelPath))
                {
                    try
                    {
                        var used = _modelCache.ContainsKey(modelPath);
                        HelixToolkitScene scene;
                        if (used)
                        {
                            scene = new Importer().Load(modelPath) ?? throw new InvalidDataException("Escena vacía.");
                            _ownedScenes.Add(scene);
                        }
                        else
                        {
                            scene = new Importer().Load(modelPath) ?? throw new InvalidDataException("Escena vacía.");
                            _modelCache[modelPath] = scene;
                        }
                        if (scene.Root is not null)
                        {
                            var group = new SceneNodeGroupModel3D { Transform = EntityTransform(entity, true) };
                            group.AddNode(scene.Root);
                            _entityModels[entity] = group;
                            WorldGeometry.Children.Add(group);
                            continue;
                        }
                    }
                    catch { /* Fallback to primitive box */ }
                }
            }

            var color = entity.Kind.ToLowerInvariant() switch
            {
                "enemy" => "#EB343A",
                "npc" => "#55D8FF",
                "switch" => "#25D6B1",
                "item" => "#FFC34D",
                _ => "#B7C5D9"
            };
            var box = new MeshBuilder();
            box.AddBox(new Vector3(0, 0.62f, 0), 0.72f, 1.24f, 0.72f);
            _entityModels[entity] = AddMesh(box, Material(color, 0.9f, 0.3f), true, EntityTransform(entity, false));
        }

        foreach (var light in _map.Lighting.PointLights.Take(SceneMetrics.MaxPointLights))
        {
            var pos = new Vector3((float)light.X, (float)light.Y, (float)light.Z);
            WorldGeometry.Children.Add(new PointLight3D
            {
                Position = new Point3D(pos.X, pos.Y, pos.Z),
                Color = ScaleColor(ParseColor(light.Color), light.Intensity),
                Range = (float)Math.Clamp(light.Range, 0.25, 100),
                Attenuation = new Vector3D(0.35, 0.04, 0.025)
            });
            var bulb = new MeshBuilder();
            bulb.AddSphere(pos, 0.14f, 10, 8);
            AddMesh(bulb, Material(light.Color, 1f, 0.15f, emissive: true), false);
        }

        var lightMul = Math.Clamp(_map.Atmosphere.LightMul, 0, 3);
        var ambient = (float)Math.Clamp(_map.Lighting.Ambient * lightMul, 0.02, 1.0);
        var ambientLight = GameViewport.Items.OfType<AmbientLight3D>().FirstOrDefault();
        if (ambientLight is not null) ambientLight.Color = MediaColor.FromScRgb(1, ambient, ambient, ambient);

        var yaw = _map.Lighting.Yaw;
        var elev = Math.Clamp(_map.Lighting.Elevation, 0.08, 1.5);
        SunLight.Direction = new Vector3D(-Math.Cos(yaw) * Math.Cos(elev), -Math.Sin(elev), -Math.Sin(yaw) * Math.Cos(elev));
        SunLight.Color = ScaleColor(ParseColor(_map.Lighting.Color), _map.Lighting.Intensity * lightMul);
        GameViewport.IsShadowMappingEnabled = _map.Lighting.Shadows && _map.Lighting.Mode != "baked";
        ShadowMap.Intensity = Math.Clamp(_map.Lighting.Intensity, 0.05, 1.5);
        SunLight.Visibility = _map.Lighting.Intensity <= 0 ? Visibility.Hidden : Visibility.Visible;
    }

    private MeshGeometryModel3D AddMesh(MeshBuilder builder, HelixToolkit.Wpf.SharpDX.Material material, bool castsShadow, Transform3D? transform = null)
    {
        var model = new MeshGeometryModel3D
        {
            Geometry = Converter.ToMeshGeometry3D(builder.ToMesh()),
            Material = material,
            Transform = transform ?? Transform3D.Identity,
            IsThrowingShadow = castsShadow,
            IsHitTestVisible = false
        };
        WorldGeometry.Children.Add(model);
        return model;
    }

    private static Transform3DGroup EntityTransform(EntityDocument entity, bool imported)
    {
        var scale = imported ? entity.ModelScale : entity.ModelScale / SceneMetrics.DefaultEntityScale;
        return new Transform3DGroup
        {
            Children = new Transform3DCollection
            {
                new ScaleTransform3D(scale, scale, scale),
                new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 1, 0), entity.RotationY)),
                new TranslateTransform3D(SceneMetrics.GridToWorld(entity.X), entity.ModelY, SceneMetrics.GridToWorld(entity.Y))
            }
        };
    }

    private static PBRMaterial BuildSurfaceMaterial(string projectRoot, SurfaceMaterialDocument doc)
    {
        var c = ParseColor(doc.Color);
        var hasAlbedo = false;
        var mat = new PBRMaterial
        {
            MetallicFactor = (float)Math.Clamp(doc.Metallic, 0, 1),
            RoughnessFactor = (float)Math.Clamp(doc.Roughness, 0, 1),
            RenderShadowMap = true
        };
        var albedo = TryLoadTexture(projectRoot, doc.AlbedoMap);
        if (albedo is not null) { mat.AlbedoMap = albedo; hasAlbedo = true; }
        var normal = TryLoadTexture(projectRoot, doc.NormalMap);
        if (normal is not null) mat.NormalMap = normal;
        var rough = TryLoadTexture(projectRoot, doc.RoughnessMap);
        if (rough is not null) mat.RoughnessMetallicMap = rough;
        mat.AlbedoColor = hasAlbedo
            ? new Color4(1f, 1f, 1f, 1f)
            : new Color4(c.R / 255f, c.G / 255f, c.B / 255f, 1f);
        return mat;
    }

    private static TextureModel? TryLoadTexture(string projectRoot, string? relPath)
    {
        if (string.IsNullOrWhiteSpace(relPath)) return null;
        var full = Path.GetFullPath(Path.Combine(projectRoot, relPath.Replace('/', Path.DirectorySeparatorChar)));
        if (!File.Exists(full)) return null;
        try { return TextureModel.Create(new MemoryStream(File.ReadAllBytes(full))); }
        catch { return null; }
    }

    private static PBRMaterial Material(string hex, float diffuse = 0.85f, float metallic = 0.05f, bool emissive = false)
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

    private static MediaColor ScaleColor(MediaColor color, double intensity)
    {
        var amount = Math.Clamp(intensity, 0, 3);
        return MediaColor.FromRgb((byte)Math.Min(255, color.R * amount), (byte)Math.Min(255, color.G * amount), (byte)Math.Min(255, color.B * amount));
    }

    private static MediaColor ParseColor(string value)
    {
        return HexColorHelper.TryParseRgbHex(value, out var r, out var g, out var b)
            ? MediaColor.FromRgb(r, g, b)
            : MediaColor.FromRgb(255, 220, 175);
    }

    private void Tick()
    {
        if (_paused || _session is null) return;
        var now = _clock.ElapsedTicks;
        var dt = Math.Clamp((now - _lastTimestamp) / (double)Stopwatch.Frequency, 0, 0.05);
        _lastTimestamp = now;

        var sprint = _keys.Contains(Key.LeftShift) || _keys.Contains(Key.RightShift);
        var speed = sprint ? 6.2 : 3.8;
        if (_keys.Contains(Key.Left)) _session.PlayerYaw -= 1.8 * dt;
        if (_keys.Contains(Key.Right)) _session.PlayerYaw += 1.8 * dt;
        if (_keys.Contains(Key.Up)) _session.PlayerPitch = Math.Clamp(_session.PlayerPitch + 1.4 * dt, -1.1, 1.1);
        if (_keys.Contains(Key.Down)) _session.PlayerPitch = Math.Clamp(_session.PlayerPitch - 1.4 * dt, -1.1, 1.1);

        var forward = (_keys.Contains(Key.W) ? 1 : 0) - (_keys.Contains(Key.S) ? 1 : 0);
        var strafe = (_keys.Contains(Key.D) ? 1 : 0) - (_keys.Contains(Key.A) ? 1 : 0);
        var len = Math.Sqrt(forward * forward + strafe * strafe);
        if (len > 0)
        {
            var vx = (Math.Cos(_session.PlayerYaw) * forward - Math.Sin(_session.PlayerYaw) * strafe) / len * speed * dt;
            var vz = (Math.Sin(_session.PlayerYaw) * forward + Math.Cos(_session.PlayerYaw) * strafe) / len * speed * dt;
            var nx = _session.PlayerX + vx;
            var nz = _session.PlayerZ + vz;
            if (_session.CanWalkTo(nx, _session.PlayerZ)) _session.PlayerX = nx;
            if (_session.CanWalkTo(_session.PlayerX, nz)) _session.PlayerZ = nz;
        }

        _session.Update(dt);
        UpdateHud();
        UpdateCamera();
    }

    private void UpdateCamera()
    {
        if (GameViewport.Camera is null || _session is null) return;
        GameViewport.Camera.Position = new Point3D(SceneMetrics.GridToWorld(_session.PlayerX), SceneMetrics.PlayerEyeHeight, SceneMetrics.GridToWorld(_session.PlayerZ));
        GameViewport.Camera.UpDirection = new Vector3D(0, 1, 0);
        GameViewport.Camera.LookDirection = new Vector3D(
            Math.Cos(_session.PlayerYaw) * Math.Cos(_session.PlayerPitch),
            Math.Sin(_session.PlayerPitch),
            Math.Sin(_session.PlayerYaw) * Math.Cos(_session.PlayerPitch));
        GameViewport.InvalidateRender();
    }

    private void UpdateHud()
    {
        if (_session is null) return;
        StatsHudText.Text = $"Ítems: {_session.CollectedCount}/{_session.TotalItems} · Interruptores: {_session.ActivatedCount}/{_session.TotalSwitches}";

        var prompt = _session.GetInteractionPrompt();
        if (string.IsNullOrWhiteSpace(prompt)) PromptHud.Visibility = Visibility.Collapsed;
        else
        {
            PromptText.Text = prompt;
            PromptHud.Visibility = Visibility.Visible;
        }

        if (_session.HasActiveDialog)
        {
            DialogSpeakerText.Text = _session.ActiveDialogSpeaker.ToUpperInvariant();
            DialogBodyText.Text = _session.ActiveDialogText;
            DialogHud.Visibility = Visibility.Visible;
        }
        else DialogHud.Visibility = Visibility.Collapsed;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            TogglePause();
            e.Handled = true;
            return;
        }
        if (_paused) return;

        if (e.Key == Key.E && !e.IsRepeat && _session is not null)
        {
            var result = _session.TryInteract();
            if (result.CollectedItem is not null && _entityModels.TryGetValue(result.CollectedItem, out var col))
                col.Visibility = Visibility.Collapsed;
            if (result.ToggledSwitch is not null &&
                _entityModels.TryGetValue(result.ToggledSwitch, out var sw) &&
                sw is MeshGeometryModel3D mesh)
            {
                var active = _session.IsSwitchActivated(result.ToggledSwitch);
                mesh.Material = Material(active ? "#38bdf8" : "#25D6B1", 1f, 0.35f, emissive: active);
            }
            UpdateHud();
            GameViewport.InvalidateRender();
            e.Handled = true;
            return;
        }
        _keys.Add(e.Key);
    }

    private void OnPreviewKeyUp(object sender, KeyEventArgs e) => _keys.Remove(e.Key);

    private void TogglePause()
    {
        _paused = !_paused;
        _keys.Clear();
        _mouseLook = false;
        Mouse.Capture(null);
        PauseOverlay.Visibility = _paused ? Visibility.Visible : Visibility.Collapsed;
        if (!_paused) _lastTimestamp = _clock.ElapsedTicks;
    }

    private void GameViewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_paused || e.ChangedButton != MouseButton.Right) return;
        _mouseLook = true;
        _lastMouse = e.GetPosition(GameViewport);
        Mouse.Capture(GameViewport);
    }

    private void GameViewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (_paused || !_mouseLook || _session is null) return;
        var pos = e.GetPosition(GameViewport);
        var dx = pos.X - _lastMouse.X;
        var dy = pos.Y - _lastMouse.Y;
        _lastMouse = pos;
        _session.PlayerYaw += dx * 0.0055;
        _session.PlayerPitch = Math.Clamp(_session.PlayerPitch - dy * 0.0045, -1.1, 1.1);
        UpdateCamera();
    }

    private void GameViewport_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Right) return;
        _mouseLook = false;
        Mouse.Capture(null);
    }

    private void Resume_Click(object sender, RoutedEventArgs e) => TogglePause();
    private void Restart_Click(object sender, RoutedEventArgs e) => StartLevel();
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();
}
