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
using HkEngine.Rendering;
using Microsoft.Win32;
using SharpDX;
using MediaColor = System.Windows.Media.Color;
using Vector3D = System.Windows.Media.Media3D.Vector3D;

namespace HkEngine.Runtime;

public partial class GameWindow : Window
{
    private readonly DefaultEffectsManager _effectsManager = new();
    private readonly AmbientAudioPlayer _audio = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = new();
    private readonly HashSet<Key> _keys = [];
    private readonly Dictionary<string, HelixToolkitScene> _modelCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<EntityDocument, Element3D> _entityModels = new();
    private readonly Dictionary<EntityDocument, bool> _entityImported = new();
    private readonly List<HelixToolkitScene> _ownedScenes = [];

    private string? _projectFile;
    private ProjectDocument? _project;
    private MapDocument? _map;
    private PlaySession? _session;
    private ScriptHost? _scriptHost;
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
        Deactivated += (_, _) =>
        {
            _keys.Clear();
            _mouseLook = false;
            Mouse.Capture(null);
        };
        _timer.Tick += (_, _) => Tick();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _scriptHost?.Dispose();
            _audio.Dispose();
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

    private bool LoadMapFromName(string mapName)
    {
        if (_projectFile is null || _project is null) return false;
        var clean = mapName.Trim();
        if (clean.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            clean = clean[..^5];

        var root = Path.GetDirectoryName(_projectFile)!;
        var mapPath = Path.Combine(root, "maps", clean + ".json");
        if (!File.Exists(mapPath))
        {
            _session?.ShowDialog("PORTAL", $"No se encontró el mapa '{clean}'.", 3.5);
            UpdateHud();
            return false;
        }

        try
        {
            _map = ProjectFiles.LoadMap(mapPath);
            TitleHudText.Text = $"{_project.Name.ToUpperInvariant()} · {_map.Name}";
            StartLevel();
            return true;
        }
        catch (Exception ex)
        {
            _session?.ShowDialog("ERROR", $"No se pudo cargar '{clean}': {ex.Message}", 4.5);
            UpdateHud();
            return false;
        }
    }

    private void StartLevel()
    {
        if (_map is null) return;
        _timer.Stop();
        _paused = false;
        _mouseLook = false;
        Mouse.Capture(null);
        _keys.Clear();
        PauseOverlay.Visibility = Visibility.Collapsed;
        DialogHud.Visibility = Visibility.Collapsed;
        PromptHud.Visibility = Visibility.Collapsed;

        DisposeResources();
        _scriptHost?.Dispose();
        _scriptHost = null;
        BuildScene();
        _session = new PlaySession(_map);
        UpdateHud();
        UpdateCamera();

        var root = _projectFile is null ? null : Path.GetDirectoryName(_projectFile);
        _audio.PlayLoop(root, _map.AmbientAudio);
        var scriptResult = ScriptCompiler.CompileForMap(root, _map, _session, _ => { });
        _scriptHost = scriptResult.Host;
        _scriptHost?.StartAll(_ => { });

        Keyboard.ClearFocus();
        Focus();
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
        _entityImported.Clear();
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

        GameViewport.BackgroundColor = SceneRenderer.ResolveBackgroundColor(_map);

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

        AddMesh(floorBuilder, SceneRenderer.BuildSurfaceMaterial(root, _map.FloorMaterial), true, uvScaleX: _map.FloorMaterial.UvScaleX, uvScaleY: _map.FloorMaterial.UvScaleY);
        foreach (var (cell, builder) in wallModels)
        {
            var key = cell.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var wallDoc = _map.WallMaterials.TryGetValue(key, out var wd)
                ? wd
                : new SurfaceMaterialDocument
                {
                    Color = SceneRenderer.DefaultWallColors.GetValueOrDefault(cell, "#8995A3"),
                    Metallic = 0.22,
                    Roughness = 0.78
                };
            AddMesh(builder, SceneRenderer.BuildSurfaceMaterial(root, wallDoc), true, uvScaleX: wallDoc.UvScaleX, uvScaleY: wallDoc.UvScaleY);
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
                            var group = new SceneNodeGroupModel3D { Transform = SceneRenderer.BuildEntityTransform(entity, true) };
                            group.AddNode(scene.Root);
                            _entityModels[entity] = group;
                            _entityImported[entity] = true;
                            WorldGeometry.Children.Add(group);
                            continue;
                        }
                    }
                    catch { /* Fallback to primitive box */ }
                }
            }

            var color = !string.IsNullOrWhiteSpace(entity.TargetMap)
                ? "#A855F7"
                : SceneRenderer.GetEntityFallbackColor(entity.Kind);
            var box = new MeshBuilder();
            box.AddBox(new Vector3(0, 0.62f, 0), 0.72f, 1.24f, 0.72f);
            _entityModels[entity] = AddMesh(
                box,
                SceneRenderer.CreateMaterial(color, 0.9f, 0.3f, emissive: !string.IsNullOrWhiteSpace(entity.TargetMap)),
                true,
                SceneRenderer.BuildEntityTransform(entity, false));
            _entityImported[entity] = false;
        }

        foreach (var light in _map.Lighting.PointLights.Take(SceneMetrics.MaxPointLights))
        {
            var pos = new Vector3((float)light.X, (float)light.Y, (float)light.Z);
            WorldGeometry.Children.Add(new PointLight3D
            {
                Position = new Point3D(pos.X, pos.Y, pos.Z),
                Color = SceneRenderer.ScaleColor(SceneRenderer.ParseColor(light.Color), light.Intensity),
                Range = (float)Math.Clamp(light.Range, 0.25, 100),
                Attenuation = new Vector3D(0.35, 0.04, 0.025)
            });
            var bulb = new MeshBuilder();
            bulb.AddSphere(pos, 0.14f, 10, 8);
            AddMesh(bulb, SceneRenderer.CreateMaterial(light.Color, 1f, 0.15f, emissive: true), false);
        }

        var lightMul = Math.Clamp(_map.Atmosphere.LightMul, 0, 3);
        var ambientLight = GameViewport.Items.OfType<AmbientLight3D>().FirstOrDefault();
        if (ambientLight is not null) ambientLight.Color = SceneRenderer.ComputeAmbientColor(_map);

        var yaw = _map.Lighting.Yaw;
        var elev = Math.Clamp(_map.Lighting.Elevation, 0.08, 1.5);
        SunLight.Direction = new Vector3D(-Math.Cos(yaw) * Math.Cos(elev), -Math.Sin(elev), -Math.Sin(yaw) * Math.Cos(elev));
        SunLight.Color = SceneRenderer.ScaleColor(SceneRenderer.ParseColor(_map.Lighting.Color), _map.Lighting.Intensity * lightMul);
        GameViewport.IsShadowMappingEnabled = _map.Lighting.Shadows && _map.Lighting.Mode != "baked";
        ShadowMap.Intensity = Math.Clamp(_map.Lighting.Intensity, 0.05, 1.5);
        SunLight.Visibility = _map.Lighting.Intensity <= 0 ? Visibility.Hidden : Visibility.Visible;
    }

    private MeshGeometryModel3D AddMesh(MeshBuilder builder, HelixToolkit.Wpf.SharpDX.Material material, bool castsShadow, Transform3D? transform = null, double uvScaleX = 1.0, double uvScaleY = 1.0)
    {
        var geometry = Converter.ToMeshGeometry3D(builder.ToMesh());
        SceneRenderer.ApplyUvScale(geometry, uvScaleX, uvScaleY);
        var model = new MeshGeometryModel3D
        {
            Geometry = geometry,
            Material = material,
            Transform = transform ?? Transform3D.Identity,
            IsThrowingShadow = castsShadow,
            IsHitTestVisible = false
        };
        WorldGeometry.Children.Add(model);
        return model;
    }

    private void Tick()
    {
        if (_paused || _session is null) return;
        var now = _clock.ElapsedTicks;
        var dt = Math.Clamp((now - _lastTimestamp) / (double)Stopwatch.Frequency, 0, 0.05);
        _lastTimestamp = now;

        if (!_session.IsPlayerCaught)
        {
            var isFocused = IsActive;
            var sprint = isFocused && (Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift));
            var speed = sprint ? 6.2 : 3.8;
            if (isFocused && Keyboard.IsKeyDown(Key.Left)) _session.PlayerYaw -= 1.8 * dt;
            if (isFocused && Keyboard.IsKeyDown(Key.Right)) _session.PlayerYaw += 1.8 * dt;
            if (isFocused && Keyboard.IsKeyDown(Key.Up)) _session.PlayerPitch = Math.Clamp(_session.PlayerPitch + 1.4 * dt, -1.1, 1.1);
            if (isFocused && Keyboard.IsKeyDown(Key.Down)) _session.PlayerPitch = Math.Clamp(_session.PlayerPitch - 1.4 * dt, -1.1, 1.1);

            var forward = isFocused ? ((Keyboard.IsKeyDown(Key.W) ? 1 : 0) - (Keyboard.IsKeyDown(Key.S) ? 1 : 0)) : 0;
            var strafe = isFocused ? ((Keyboard.IsKeyDown(Key.D) ? 1 : 0) - (Keyboard.IsKeyDown(Key.A) ? 1 : 0)) : 0;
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
        }

        _session.Update(dt);
        _scriptHost?.UpdateAll(dt, _ => { });
        var pendingMap = _scriptHost?.DrainPendingMap();
        if (!string.IsNullOrWhiteSpace(pendingMap))
        {
            LoadMapFromName(pendingMap);
            return;
        }
        if (_map is not null)
        {
            foreach (var entity in _map.Entities)
            {
                if (!_entityModels.TryGetValue(entity, out var model)) continue;
                if (_session.IsDestroyed(entity))
                {
                    model.Visibility = Visibility.Collapsed;
                    continue;
                }
                if (_session.HasRuntimeTransformOverride(entity))
                {
                    var pos = _session.GetEntityPosition(entity);
                    var imported = _entityImported.GetValueOrDefault(entity, false);
                    model.Transform = SceneRenderer.BuildEntityTransform(
                        entity, imported, pos.X, pos.Z, _session.GetEntityHeight(entity), _session.GetEntityRotationY(entity));
                }
            }
        }

        // Update patrolling enemy transforms visually
        foreach (var (enemy, state) in _session.Enemies)
        {
            if (state.PatrolDistance > 0.05 && _entityModels.TryGetValue(enemy, out var model))
            {
                var imported = _entityImported.GetValueOrDefault(enemy, false);
                model.Transform = SceneRenderer.BuildEntityTransform(enemy, imported, state.X, state.Z);
            }
        }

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
        if (string.IsNullOrWhiteSpace(prompt) || _session.IsPlayerCaught) PromptHud.Visibility = Visibility.Collapsed;
        else
        {
            PromptText.Text = prompt;
            PromptHud.Visibility = Visibility.Visible;
        }

        if (_session.HasActiveDialog || _session.IsPlayerCaught)
        {
            DialogSpeakerText.Text = _session.IsPlayerCaught
                ? "¡DETECTADO!"
                : _session.ActiveDialogSpeaker.ToUpperInvariant();
            DialogBodyText.Text = _session.IsPlayerCaught
                ? $"Te alcanzó {_session.CaughtByLabel}. Presioná R para reiniciar o Esc para pausar."
                : _session.ActiveDialogText;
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
        if (e.Key == Key.R && _session?.IsPlayerCaught == true && !e.IsRepeat)
        {
            StartLevel();
            e.Handled = true;
            return;
        }
        if (_paused) return;

        if (e.Key == Key.E && !e.IsRepeat && _session is not null && !_session.IsPlayerCaught)
        {
            if (_session.NearbyEntity is not null && _scriptHost?.TryInteract(_session.NearbyEntity, _ => { }) == true)
            {
                var nextMap = _scriptHost.DrainPendingMap();
                if (!string.IsNullOrWhiteSpace(nextMap)) { LoadMapFromName(nextMap); e.Handled = true; return; }
                UpdateHud();
                GameViewport.InvalidateRender();
                e.Handled = true;
                return;
            }
            var result = _session.TryInteract();
            if (!string.IsNullOrWhiteSpace(result.NextMap))
            {
                LoadMapFromName(result.NextMap);
                e.Handled = true;
                return;
            }
            if (result.CollectedItem is not null && _entityModels.TryGetValue(result.CollectedItem, out var col))
                col.Visibility = Visibility.Collapsed;
            if (result.ToggledSwitch is not null &&
                _entityModels.TryGetValue(result.ToggledSwitch, out var sw) &&
                sw is MeshGeometryModel3D mesh)
            {
                var active = _session.IsSwitchActivated(result.ToggledSwitch);
                mesh.Material = SceneRenderer.CreateMaterial(active ? "#38bdf8" : "#25D6B1", 1f, 0.35f, emissive: active);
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
