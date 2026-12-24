using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using HelixToolkit.Geometry;
using HelixToolkit.Maths;
using HelixToolkit.SharpDX;
using HelixToolkit.SharpDX.Assimp;
using HelixToolkit.Wpf.SharpDX;
using Microsoft.Win32;
using SharpDX;
using MediaColor = System.Windows.Media.Color;
using Vector3D = System.Windows.Media.Media3D.Vector3D;
using Ellipse = System.Windows.Shapes.Ellipse;
using Line = System.Windows.Shapes.Line;
using WpfPerspectiveCamera = HelixToolkit.Wpf.SharpDX.PerspectiveCamera;

namespace HkEngine.Studio;

public partial class MainWindow : Window
{
    private string? _projectFile;
    private string? _activeMapFile;
    private MapDocument? _map;
    private bool _updatingInspector;
    private bool _playing;
    private bool _dirty;
    private bool _restoringMapSelection;
    private double _playerX;
    private double _playerZ;
    private double _playerYaw;
    private double _playerPitch;
    private readonly HashSet<Key> _pressedKeys = [];
    private readonly DispatcherTimer _gameTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DefaultEffectsManager _effectsManager = new();
    private readonly Stopwatch _gameClock = new();
    private readonly Dictionary<string, HelixToolkitScene> _modelCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<EntityDocument, Element3D> _entityModels = new();
    private long _lastGameTimestamp;
    private int _appliedShadowResolution = -1;
    private bool _gizmoDragging;
    private Point _gizmoDragStart;
    private double _gizmoEntityX;
    private double _gizmoEntityY;
    private double _gizmoRotation;
    private double _gizmoScale;

    public MainWindow()
    {
        InitializeComponent();
        SceneViewport.EffectsManager = _effectsManager;
        SceneViewport.IsShadowMappingEnabled = true;
        SceneViewport.ShowFrameRate = true;
        PreviewKeyDown += Window_PreviewKeyDown;
        PreviewKeyUp += Window_PreviewKeyUp;
        Closing += Window_Closing;
        _gameTimer.Tick += (_, _) => UpdateGame();
        Closed += (_, _) => _effectsManager.Dispose();

        var defaultProject = Path.Combine(AppContext.BaseDirectory, "templates", "fps_exploration", "project.json");
        if (!File.Exists(defaultProject))
            defaultProject = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "templates", "fps_exploration", "project.json"));
        if (File.Exists(defaultProject)) LoadProject(defaultProject);
        else StatusText.Text = "Abrí un project.json para empezar.";
    }

    private void OpenProject_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscardChanges()) return;
        var dialog = new OpenFileDialog { Filter = "Proyecto HK (project.json)|project.json|JSON (*.json)|*.json", Title = "Abrir proyecto de HK Engine" };
        if (dialog.ShowDialog(this) == true)
        {
            _dirty = false;
            LoadProject(dialog.FileName);
        }
    }

    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscardChanges()) return;
        var dialog = new SaveFileDialog { FileName = "project.json", Filter = "Proyecto HK (project.json)|project.json", Title = "Crear un proyecto HK Engine" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var projectRoot = Path.GetDirectoryName(Path.GetFullPath(dialog.FileName))!;
            Directory.CreateDirectory(Path.Combine(projectRoot, "maps"));
            Directory.CreateDirectory(Path.Combine(projectRoot, "assets", "models"));
            ProjectFiles.SaveProject(dialog.FileName, new ProjectDocument { Name = Path.GetFileName(projectRoot), StartMap = "level_01", Platform = "windows", Renderer = "directx11" });
            var grid = Enumerable.Range(0, 12).Select(row => Enumerable.Range(0, 12).Select(column => row == 0 || column == 0 || row == 11 || column == 11 ? 1 : 0).ToList()).ToList();
            ProjectFiles.SaveMap(Path.Combine(projectRoot, "maps", "level_01.json"), new MapDocument { Name = "Level 01", Grid = grid, Spawn = new SpawnDocument { X = 2.5, Y = 2.5 }, Entities = [] });
            _dirty = false;
            LoadProject(dialog.FileName);
        }
        catch (Exception ex) { ShowError("No se pudo crear el proyecto", ex); }
    }

    private void LoadProject(string path)
    {
        try
        {
            _projectFile = Path.GetFullPath(path);
            var project = ProjectFiles.LoadProject(_projectFile);
            ProjectName.Text = project.Name;
            MapList.Items.Clear();
            var mapsDirectory = Path.Combine(Path.GetDirectoryName(_projectFile)!, "maps");
            foreach (var map in Directory.EnumerateFiles(mapsDirectory, "*.json").OrderBy(Path.GetFileName))
                MapList.Items.Add(new MapEntry(Path.GetFileNameWithoutExtension(map), map));
            var initial = project.StartMap;
            MapList.SelectedItem = MapList.Items.OfType<MapEntry>().FirstOrDefault(m => m.Name == initial) ?? MapList.Items.OfType<MapEntry>().FirstOrDefault();
            StatusText.Text = $"Proyecto abierto · {Path.GetDirectoryName(_projectFile)}";
        }
        catch (Exception ex) { ShowError("No se pudo abrir el proyecto", ex); }
    }

    private void MapList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_restoringMapSelection) return;
        if (MapList.SelectedItem is not MapEntry entry) return;
        if (!ConfirmDiscardChanges())
        {
            _restoringMapSelection = true;
            try { MapList.SelectedItem = MapList.Items.OfType<MapEntry>().FirstOrDefault(item => item.Path == _activeMapFile); }
            finally { _restoringMapSelection = false; }
            return;
        }
        try
        {
            _modelCache.Clear();
            _entityModels.Clear();
            _activeMapFile = entry.Path;
            _map = ProjectFiles.LoadMap(entry.Path);
            ViewportSceneName.Text = _map.Name;
            EntityList.ItemsSource = null;
            EntityList.ItemsSource = _map.Entities;
            LightList.ItemsSource = null;
            LightList.ItemsSource = _map.Lighting.PointLights;
            if (_map.Entities.Count > 0) EntityList.SelectedIndex = 0;
            SyncLightingFields();
            RenderScene();
            UpdateStatus();
            _dirty = false;
        }
        catch (Exception ex) { ShowError("No se pudo cargar el mapa", ex); }
    }

    private void RenderScene()
    {
        if (_map is null) return;
        WorldGeometry.Children.Clear();
        var grid = _map.Grid;
        var rows = grid.Count;
        var columns = grid.Count == 0 ? 0 : grid.Max(r => r.Count);
        if (rows == 0 || columns == 0) return;
        SceneViewport.BackgroundColor = MediaColor.FromRgb((byte)Math.Clamp(_map.Atmosphere.ClearR, 0, 255), (byte)Math.Clamp(_map.Atmosphere.ClearG, 0, 255), (byte)Math.Clamp(_map.Atmosphere.ClearB, 0, 255));
        ShadowMap.OrthoWidth = Math.Max(20, Math.Max(rows, columns) * 2.6);
        ShadowMap.Distance = Math.Max(30, Math.Max(rows, columns) * 3.5);
        var shadowResolution = Math.Clamp(_map.Lighting.ShadowResolution, 256, 4096);
        if (_appliedShadowResolution != shadowResolution)
        {
            ShadowMap.Resolution = new Size(shadowResolution, shadowResolution);
            _appliedShadowResolution = shadowResolution;
        }

        var floorBuilder = new MeshBuilder();
        var floorMat = Material("#667386", 0.78f, 0.18f);
        var wallModels = new Dictionary<int, MeshBuilder>();
        var wallColors = new Dictionary<int, string> { [1] = "#8995A3", [2] = "#986846", [3] = "#8C3445", [4] = "#3CA874", [5] = "#A48E4E" };
        foreach (var row in Enumerable.Range(0, rows))
        {
            var tiles = grid[row];
            for (var column = 0; column < tiles.Count; column++)
            {
                var tile = tiles[column];
                if (tile == 0)
                {
                    floorBuilder.AddBox(new Vector3(column * 2 + 1, -0.08f, row * 2 + 1), 2, 0.16f, 2);
                }
                else
                {
                    if (!wallModels.TryGetValue(tile, out var builder)) wallModels[tile] = builder = new MeshBuilder();
                    builder.AddBox(new Vector3(column * 2 + 1, 1.3f, row * 2 + 1), 2, 2.6f, 2);
                }
            }
        }
        AddMesh(floorBuilder, floorMat, true);
        foreach (var (tile, builder) in wallModels)
            AddMesh(builder, Material(wallColors.GetValueOrDefault(tile, "#8995A3"), 0.82f, 0.22f), true);

        foreach (var entity in _map.Entities)
        {
            if (!string.IsNullOrWhiteSpace(entity.Model))
            {
                AddModel(entity);
                continue;
            }
            var color = entity.Kind.ToLowerInvariant() switch
            {
                "enemy" => "#EB343A", "npc" => "#55D8FF", "switch" => "#25D6B1", "item" => "#FFC34D", _ => "#B7C5D9"
            };
            var shape = new MeshBuilder();
            shape.AddBox(new Vector3(0, 0.62f, 0), 0.72f, 1.24f, 0.72f);
            _entityModels[entity] = AddMesh(shape, Material(color, 0.9f, 0.3f), true, EntityTransform(entity, false));
        }

        var spawn = new MeshBuilder();
        spawn.AddBox(new Vector3((float)_map.Spawn.X * 2, 0.14f, (float)_map.Spawn.Y * 2), 0.55f, 0.28f, 0.55f);
        AddMesh(spawn, Material("#29D391", 1f, 0.32f), true);

        foreach (var light in _map.Lighting.PointLights.Take(7))
        {
            var pos = new Vector3((float)light.X, (float)light.Y, (float)light.Z);
            var lightColor = ScaleColor(ParseColor(light.Color), light.Intensity);
            WorldGeometry.Children.Add(new PointLight3D
            {
                Position = new Point3D(pos.X, pos.Y, pos.Z),
                Color = lightColor,
                Range = (float)Math.Clamp(light.Range, 0.25, 100),
                Attenuation = new Vector3D(0.35, 0.04, 0.025)
            });
            var bulb = new MeshBuilder();
            bulb.AddSphere(pos, 0.16f, 12, 8);
            AddMesh(bulb, Material(light.Color, 1f, 0.15f, emissive: true), false);
        }

        var lightMultiplier = Math.Clamp(_map.Atmosphere.LightMul, 0, 3);
        var ambient = (float)Math.Clamp(_map.Lighting.Ambient * lightMultiplier, 0.02, 1.0);
        var ambientLight = SceneViewport.Items.OfType<AmbientLight3D>().FirstOrDefault();
        if (ambientLight is not null) ambientLight.Color = MediaColor.FromScRgb(1, ambient, ambient, ambient);
        var yaw = _map.Lighting.Yaw;
        var elevation = Math.Clamp(_map.Lighting.Elevation, 0.08, 1.5);
        SunLight.Direction = new Vector3D(-Math.Cos(yaw) * Math.Cos(elevation), -Math.Sin(elevation), -Math.Sin(yaw) * Math.Cos(elevation));
        SunLight.Color = ScaleColor(ParseColor(_map.Lighting.Color), _map.Lighting.Intensity * lightMultiplier);
        SceneViewport.IsShadowMappingEnabled = _map.Lighting.Shadows && _map.Lighting.Mode != "baked";
        ShadowMap.Intensity = Math.Clamp(_map.Lighting.Intensity, 0.05, 1.5);
        SunLight.Visibility = _map.Lighting.Intensity <= 0 ? Visibility.Hidden : Visibility.Visible;
        SceneViewport.InvalidateRender();
        UpdateGizmo();
        RenderStats.Text = $"{rows} × {columns} · {_map.Entities.Count} entidades · {_map.Lighting.PointLights.Count} luces";
    }

    private void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (_map is null) return;
        _playing = !_playing;
        if (_playing)
        {
            _playerX = _map.Spawn.X;
            _playerZ = _map.Spawn.Y;
            _playerYaw = _map.Spawn.Ang;
            _playerPitch = 0;
            _pressedKeys.Clear();
            _gameClock.Restart();
            _lastGameTimestamp = _gameClock.ElapsedTicks;
            SceneViewport.IsRotationEnabled = false;
            SceneViewport.IsPanEnabled = false;
            SceneViewport.IsZoomEnabled = false;
            PlayHud.Visibility = Visibility.Visible;
            PlayButton.Content = "■ Detener";
            PlayButton.Background = new SolidColorBrush(MediaColor.FromRgb(130, 45, 50));
            _gameTimer.Start();
            Focus();
            StatusText.Text = "Modo prueba · WASD mover · flechas mirar · ESC volver al editor";
            UpdateGameCamera();
        }
        else
        {
            _gameTimer.Stop();
            _pressedKeys.Clear();
            SceneViewport.IsRotationEnabled = true;
            SceneViewport.IsPanEnabled = true;
            SceneViewport.IsZoomEnabled = true;
            PlayHud.Visibility = Visibility.Collapsed;
            PlayButton.Content = "▶ Probar";
            PlayButton.Background = new SolidColorBrush(MediaColor.FromRgb(22, 101, 79));
            RenderScene();
            StatusText.Text = "Volviste al editor.";
        }
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!_playing) return;
        if (e.Key == Key.Escape) { PlayButton_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
        _pressedKeys.Add(e.Key);
        e.Handled = true;
    }

    private void Window_PreviewKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!_playing) return;
        _pressedKeys.Remove(e.Key);
        e.Handled = true;
    }

    private void UpdateGame()
    {
        if (_map is null) return;
        var timestamp = _gameClock.ElapsedTicks;
        var dt = Math.Clamp((timestamp - _lastGameTimestamp) / (double)Stopwatch.Frequency, 0, 0.05);
        _lastGameTimestamp = timestamp;
        const double speed = 3.8;
        if (_pressedKeys.Contains(Key.Left)) _playerYaw -= 1.8 * dt;
        if (_pressedKeys.Contains(Key.Right)) _playerYaw += 1.8 * dt;
        if (_pressedKeys.Contains(Key.Up)) _playerPitch = Math.Clamp(_playerPitch + 1.4 * dt, -1.1, 1.1);
        if (_pressedKeys.Contains(Key.Down)) _playerPitch = Math.Clamp(_playerPitch - 1.4 * dt, -1.1, 1.1);
        var forward = (_pressedKeys.Contains(Key.W) ? 1 : 0) - (_pressedKeys.Contains(Key.S) ? 1 : 0);
        var strafe = (_pressedKeys.Contains(Key.D) ? 1 : 0) - (_pressedKeys.Contains(Key.A) ? 1 : 0);
        var length = Math.Sqrt(forward * forward + strafe * strafe);
        if (length > 0)
        {
            var vx = (Math.Cos(_playerYaw) * forward - Math.Sin(_playerYaw) * strafe) / length * speed * dt;
            var vz = (Math.Sin(_playerYaw) * forward + Math.Cos(_playerYaw) * strafe) / length * speed * dt;
            var nextX = _playerX + vx;
            var nextZ = _playerZ + vz;
            if (CanWalk(nextX, _playerZ)) _playerX = nextX;
            if (CanWalk(_playerX, nextZ)) _playerZ = nextZ;
        }
        UpdateGameCamera();
    }

    private bool CanWalk(double x, double z)
    {
        if (_map is null) return false;
        const double radius = 0.25;
        return IsFloor(x - radius, z - radius)
            && IsFloor(x + radius, z - radius)
            && IsFloor(x - radius, z + radius)
            && IsFloor(x + radius, z + radius);

        bool IsFloor(double sampleX, double sampleZ)
        {
            var gridX = (int)Math.Floor(sampleX);
            var gridZ = (int)Math.Floor(sampleZ);
            return gridZ >= 0 && gridZ < _map.Grid.Count && gridX >= 0 && gridX < _map.Grid[gridZ].Count && _map.Grid[gridZ][gridX] == 0;
        }
    }

    private void UpdateGameCamera()
    {
        var camera = SceneViewport.Camera;
        if (camera is null) return;
        camera.Position = new Point3D(_playerX * 2, 1.55, _playerZ * 2);
        camera.UpDirection = new Vector3D(0, 1, 0);
        camera.LookDirection = new Vector3D(Math.Cos(_playerYaw) * Math.Cos(_playerPitch), Math.Sin(_playerPitch), Math.Sin(_playerYaw) * Math.Cos(_playerPitch));
        SceneViewport.InvalidateRender();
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

    private void AddModel(EntityDocument entity)
    {
        var root = Path.GetDirectoryName(_projectFile)!;
        var path = Path.GetFullPath(Path.Combine(root, entity.Model!.Replace('/', Path.DirectorySeparatorChar)));
        if (!File.Exists(path))
        {
            StatusText.Text = $"No se encontró el modelo '{entity.Model}'. Se muestra una entidad de reemplazo.";
            AddFallbackEntity(entity);
            return;
        }
        try
        {
            if (_entityModels.TryGetValue(entity, out var existing) && existing is SceneNodeGroupModel3D existingGroup)
            {
                existingGroup.Transform = EntityTransform(entity, true);
                WorldGeometry.Children.Add(existingGroup);
                return;
            }
            var alreadyUsed = _entityModels.Any(pair => !ReferenceEquals(pair.Key, entity) && string.Equals(pair.Key.Model, entity.Model, StringComparison.OrdinalIgnoreCase));
            HelixToolkitScene scene;
            if (alreadyUsed)
                scene = new Importer().Load(path) ?? throw new InvalidDataException("El importador no devolvió una escena.");
            else if (_modelCache.TryGetValue(path, out var cachedScene))
                scene = cachedScene;
            else
            {
                scene = new Importer().Load(path) ?? throw new InvalidDataException("El importador no devolvió una escena.");
                _modelCache[path] = scene;
            }
            var sourceNode = scene.Root ?? throw new InvalidDataException("El archivo no contiene una escena 3D.");
            var modelGroup = new SceneNodeGroupModel3D { Transform = EntityTransform(entity, true) };
            modelGroup.AddNode(sourceNode);
            _entityModels[entity] = modelGroup;
            WorldGeometry.Children.Add(modelGroup);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"No se pudo cargar '{Path.GetFileName(path)}': {ex.Message}. Se muestra una entidad de reemplazo.";
            AddFallbackEntity(entity);
        }
    }

    private void AddFallbackEntity(EntityDocument entity)
    {
        var builder = new MeshBuilder();
        builder.AddBox(new Vector3(0, 0.62f, 0), 0.72f, 1.24f, 0.72f);
        var model = new MeshGeometryModel3D
        {
            Geometry = Converter.ToMeshGeometry3D(builder.ToMesh()),
            Material = Material("#b7c5d9", 0.9f, 0.3f),
            Transform = EntityTransform(entity, false),
            IsThrowingShadow = true,
            IsHitTestVisible = false
        };
        _entityModels[entity] = model;
        WorldGeometry.Children.Add(model);
    }

    private static Transform3DGroup EntityTransform(EntityDocument entity, bool importedModel)
    {
        var scale = importedModel ? entity.ModelScale : entity.ModelScale / 0.55;
        return new Transform3DGroup { Children = new Transform3DCollection
        {
            new ScaleTransform3D(scale, scale, scale),
            new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 1, 0), entity.RotationY)),
            new TranslateTransform3D(entity.X * 2, entity.ModelY, entity.Y * 2)
        } };
    }

    private void TransformTool_Changed(object sender, SelectionChangedEventArgs e) => UpdateGizmo();

    private void UpdateGizmo()
    {
        if (GizmoLayer is null || EntityList is null || TransformTool is null) return;
        GizmoLayer.Children.Clear();
        if (_playing || EntityList.SelectedItem is not EntityDocument entity || !TryProjectEntity(entity, out var origin)) return;
        const double size = 42;
        if (TransformTool.SelectedIndex == 1)
        {
            var ring = new Ellipse { Width = size * 1.55, Height = size * 1.55, Stroke = Brushes.Gold, StrokeThickness = 2, Fill = Brushes.Transparent, Opacity = 0.95, IsHitTestVisible = false };
            Canvas.SetLeft(ring, origin.X - ring.Width / 2);
            Canvas.SetTop(ring, origin.Y - ring.Height / 2);
            GizmoLayer.Children.Add(ring);
            return;
        }
        AddGizmoLine(origin, new Point(origin.X + size, origin.Y), Brushes.OrangeRed, 3);
        AddGizmoLine(origin, new Point(origin.X, origin.Y - size), Brushes.LimeGreen, 3);
        AddGizmoLine(origin, new Point(origin.X - size * 0.62, origin.Y + size * 0.62), Brushes.DodgerBlue, 3);
        AddGizmoDot(origin, Brushes.White, 7);
        AddGizmoDot(new Point(origin.X + size, origin.Y), Brushes.OrangeRed, 9);
        AddGizmoDot(new Point(origin.X, origin.Y - size), Brushes.LimeGreen, 9);
        AddGizmoDot(new Point(origin.X - size * 0.62, origin.Y + size * 0.62), Brushes.DodgerBlue, 9);
    }

    private void AddGizmoLine(Point start, Point end, Brush brush, double width) => GizmoLayer.Children.Add(new Line { X1 = start.X, Y1 = start.Y, X2 = end.X, Y2 = end.Y, Stroke = brush, StrokeThickness = width, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false });

    private void AddGizmoDot(Point center, Brush brush, double diameter)
    {
        var dot = new Ellipse { Width = diameter, Height = diameter, Fill = brush, Stroke = Brushes.Black, StrokeThickness = 1, IsHitTestVisible = false };
        Canvas.SetLeft(dot, center.X - diameter / 2);
        Canvas.SetTop(dot, center.Y - diameter / 2);
        GizmoLayer.Children.Add(dot);
    }

    private bool TryProjectEntity(EntityDocument entity, out Point point)
    {
        point = default;
        if (SceneViewport.Camera is not WpfPerspectiveCamera camera || SceneViewport.ActualWidth <= 0 || SceneViewport.ActualHeight <= 0) return false;
        var look = camera.LookDirection;
        if (look.LengthSquared < 1e-8) return false;
        look.Normalize();
        var up = camera.UpDirection;
        if (up.LengthSquared < 1e-8) up = new Vector3D(0, 1, 0);
        up.Normalize();
        var right = Vector3D.CrossProduct(look, up);
        if (right.LengthSquared < 1e-8) return false;
        right.Normalize();
        var screenUp = Vector3D.CrossProduct(right, look);
        var center = new Point3D(entity.X * 2, entity.ModelY + 0.75, entity.Y * 2);
        var relative = center - camera.Position;
        var depth = Vector3D.DotProduct(relative, look);
        if (depth <= 0.05) return false;
        var focal = SceneViewport.ActualHeight / (2 * Math.Tan(camera.FieldOfView * Math.PI / 360));
        point = new Point(SceneViewport.ActualWidth / 2 + Vector3D.DotProduct(relative, right) * focal / depth,
            SceneViewport.ActualHeight / 2 - Vector3D.DotProduct(relative, screenUp) * focal / depth);
        return point.X >= -55 && point.X <= SceneViewport.ActualWidth + 55 && point.Y >= -55 && point.Y <= SceneViewport.ActualHeight + 55;
    }

    private void SceneViewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_playing || _map is null || e.ChangedButton != MouseButton.Left) return;
        var point = e.GetPosition(SceneViewport);
        if (EntityList.SelectedItem is EntityDocument selected && TryProjectEntity(selected, out var gizmo) && (point - gizmo).Length <= 62)
        {
            _gizmoDragging = true;
            _gizmoDragStart = point;
            _gizmoEntityX = selected.X;
            _gizmoEntityY = selected.Y;
            _gizmoRotation = selected.RotationY;
            _gizmoScale = selected.ModelScale;
            SceneViewport.IsRotationEnabled = false;
            Mouse.Capture(SceneViewport);
            e.Handled = true;
            return;
        }
        EntityDocument? nearest = null;
        var nearestDistance = 32d;
        foreach (var entity in _map.Entities)
        {
            if (!TryProjectEntity(entity, out var screen)) continue;
            var distance = (screen - point).Length;
            if (distance < nearestDistance) { nearest = entity; nearestDistance = distance; }
        }
        if (nearest is not null)
        {
            EntityList.SelectedItem = nearest;
            UpdateGizmo();
            e.Handled = true;
        }
    }

    private void SceneViewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_gizmoDragging || EntityList.SelectedItem is not EntityDocument entity)
        {
            UpdateGizmo();
            return;
        }
        var point = e.GetPosition(SceneViewport);
        var dx = point.X - _gizmoDragStart.X;
        var dy = point.Y - _gizmoDragStart.Y;
        switch (TransformTool.SelectedIndex)
        {
            case 1:
                entity.RotationY = _gizmoRotation + dx * 0.8;
                break;
            case 2:
                entity.ModelScale = Math.Clamp(_gizmoScale * Math.Exp(-dy * 0.01), 0.05, 10);
                break;
            default:
                if (SceneViewport.Camera is WpfPerspectiveCamera camera && SceneViewport.ActualHeight > 0)
                {
                    var look = camera.LookDirection;
                    if (look.LengthSquared < 1e-8) return;
                    look.Normalize();
                    var right = Vector3D.CrossProduct(look, camera.UpDirection);
                    if (right.LengthSquared < 1e-8) return;
                    right.Normalize();
                    var screenUp = Vector3D.CrossProduct(right, look);
                    var center = new Point3D(_gizmoEntityX * 2, entity.ModelY + 0.75, _gizmoEntityY * 2);
                    var depth = Math.Max(0.1, Vector3D.DotProduct(center - camera.Position, look));
                    var worldPerPixel = 2 * depth * Math.Tan(camera.FieldOfView * Math.PI / 360) / SceneViewport.ActualHeight;
                    var delta = (right * dx - screenUp * dy) * worldPerPixel;
                    entity.X = _gizmoEntityX + delta.X / 2;
                    entity.Y = _gizmoEntityY + delta.Z / 2;
                }
                break;
        }
        SyncSelectedEntityFields(entity);
        if (_entityModels.TryGetValue(entity, out var model)) model.Transform = EntityTransform(entity, model is SceneNodeGroupModel3D);
        UpdateGizmo();
        SceneViewport.InvalidateRender();
        MarkDirty();
    }

    private void SceneViewport_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_gizmoDragging || e.ChangedButton != MouseButton.Left)
        {
            UpdateGizmo();
            return;
        }
        _gizmoDragging = false;
        Mouse.Capture(null);
        SceneViewport.IsRotationEnabled = !_playing;
        if (EntityList.SelectedItem is EntityDocument entity && _entityModels.TryGetValue(entity, out var model))
            model.Transform = EntityTransform(entity, model is SceneNodeGroupModel3D);
        SceneViewport.InvalidateRender();
        UpdateGizmo();
    }

    private void SceneViewport_MouseWheel(object sender, MouseWheelEventArgs e) => UpdateGizmo();

    private void SyncSelectedEntityFields(EntityDocument entity)
    {
        _updatingInspector = true;
        EntityX.Text = entity.X.ToString("0.##", CultureInfo.InvariantCulture);
        EntityZ.Text = entity.Y.ToString("0.##", CultureInfo.InvariantCulture);
        _updatingInspector = false;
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
        try { return (MediaColor)ColorConverter.ConvertFromString(value)!; }
        catch { return MediaColor.FromRgb(255, 220, 175); }
    }

    private void SaveMap_Click(object sender, RoutedEventArgs e)
    {
        if (_map is null || _activeMapFile is null) return;
        try
        {
            ProjectFiles.SaveMap(_activeMapFile, _map);
            _dirty = false;
            StatusText.Text = $"Guardado · {Path.GetFileName(_activeMapFile)}";
        }
        catch (Exception ex) { ShowError("No se pudo guardar el mapa", ex); }
    }

    private void AddEntity_Click(object sender, RoutedEventArgs e)
    {
        if (_map is null) return;
        var entity = new EntityDocument { Kind = "prop", Label = $"Entity {_map.Entities.Count + 1}", X = _map.Spawn.X + 1, Y = _map.Spawn.Y + 1 };
        _map.Entities.Add(entity);
        RefreshEntities(entity);
        MarkDirty();
    }

    private void DeleteEntity_Click(object sender, RoutedEventArgs e)
    {
        if (_map is null || EntityList.SelectedItem is not EntityDocument entity) return;
        _map.Entities.Remove(entity);
        RefreshEntities(null);
        MarkDirty();
    }

    private void AddLight_Click(object sender, RoutedEventArgs e)
    {
        if (_map is null) return;
        if (_map.Lighting.PointLights.Count >= 7) { StatusText.Text = "Esta escena ya usa el máximo de siete luces puntuales."; return; }
        var rows = _map.Grid.Count;
        var columns = rows == 0 ? 0 : _map.Grid.Max(row => row.Count);
        _map.Lighting.PointLights.Add(new PointLightDocument { X = columns, Y = 2.2, Z = rows, Color = "#ffbd75", Range = 10, Intensity = 1.2 });
        LightList.ItemsSource = null;
        LightList.ItemsSource = _map.Lighting.PointLights;
        LightList.SelectedIndex = _map.Lighting.PointLights.Count - 1;
        RenderScene();
        MarkDirty();
    }

    private void SyncLightingFields()
    {
        if (_map is null) return;
        _updatingInspector = true;
        SunColor.Text = _map.Lighting.Color;
        SunIntensity.Text = _map.Lighting.Intensity.ToString("0.##", CultureInfo.InvariantCulture);
        SunYaw.Text = _map.Lighting.Yaw.ToString("0.##", CultureInfo.InvariantCulture);
        SunElevation.Text = _map.Lighting.Elevation.ToString("0.##", CultureInfo.InvariantCulture);
        AmbientLevel.Text = _map.Lighting.Ambient.ToString("0.##", CultureInfo.InvariantCulture);
        DynamicShadows.IsChecked = _map.Lighting.Shadows && _map.Lighting.Mode != "baked";
        _updatingInspector = false;
    }

    private void LightingProperty_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingInspector || _map is null) return;
        if (!TryParseRgbHex(SunColor.Text, out var color))
        {
            StatusText.Text = "Color inválido. Usá un hexadecimal RGB como #fff1d0.";
            return;
        }
        if (double.TryParse(SunIntensity.Text, CultureInfo.InvariantCulture, out var intensity)) _map.Lighting.Intensity = Math.Clamp(intensity, 0, 3);
        if (double.TryParse(SunYaw.Text, CultureInfo.InvariantCulture, out var yaw)) _map.Lighting.Yaw = yaw;
        if (double.TryParse(SunElevation.Text, CultureInfo.InvariantCulture, out var elevation)) _map.Lighting.Elevation = Math.Clamp(elevation, 0.08, 1.5);
        if (double.TryParse(AmbientLevel.Text, CultureInfo.InvariantCulture, out var ambient)) _map.Lighting.Ambient = Math.Clamp(ambient, 0.02, 1);
        _map.Lighting.Color = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        _map.Lighting.Shadows = DynamicShadows.IsChecked == true;
        if (!_map.Lighting.Shadows) _map.Lighting.Mode = "realtime";
        RenderScene();
        MarkDirty();
    }

    private void DeleteLight_Click(object sender, RoutedEventArgs e)
    {
        if (_map is null || LightList.SelectedItem is not PointLightDocument light) return;
        _map.Lighting.PointLights.Remove(light);
        LightList.ItemsSource = null;
        LightList.ItemsSource = _map.Lighting.PointLights;
        LightList.SelectedIndex = Math.Min(_map.Lighting.PointLights.Count - 1, 0);
        _updatingInspector = true;
        LightX.Text = LightY.Text = LightZ.Text = LightRange.Text = LightIntensity.Text = LightColor.Text = "";
        _updatingInspector = false;
        RenderScene();
        MarkDirty();
    }

    private void LightList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _updatingInspector = true;
        if (LightList.SelectedItem is PointLightDocument light)
        {
            LightX.Text = light.X.ToString("0.##", CultureInfo.InvariantCulture);
            LightY.Text = light.Y.ToString("0.##", CultureInfo.InvariantCulture);
            LightZ.Text = light.Z.ToString("0.##", CultureInfo.InvariantCulture);
            LightRange.Text = light.Range.ToString("0.##", CultureInfo.InvariantCulture);
            LightIntensity.Text = light.Intensity.ToString("0.##", CultureInfo.InvariantCulture);
            LightColor.Text = light.Color;
        }
        else LightX.Text = LightY.Text = LightZ.Text = LightRange.Text = LightIntensity.Text = LightColor.Text = "";
        _updatingInspector = false;
    }

    private void PointLightProperty_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingInspector || LightList.SelectedItem is not PointLightDocument light) return;
        if (!TryParseRgbHex(LightColor.Text, out var color))
        {
            StatusText.Text = "Color inválido. Usá un hexadecimal RGB como #ffbd75.";
            return;
        }
        if (double.TryParse(LightX.Text, CultureInfo.InvariantCulture, out var x)) light.X = x;
        if (double.TryParse(LightY.Text, CultureInfo.InvariantCulture, out var y)) light.Y = y;
        if (double.TryParse(LightZ.Text, CultureInfo.InvariantCulture, out var z)) light.Z = z;
        if (double.TryParse(LightRange.Text, CultureInfo.InvariantCulture, out var range)) light.Range = Math.Clamp(range, 0.25, 100);
        if (double.TryParse(LightIntensity.Text, CultureInfo.InvariantCulture, out var intensity)) light.Intensity = Math.Clamp(intensity, 0, 3);
        light.Color = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        LightList.Items.Refresh();
        RenderScene();
        MarkDirty();
    }

    private void ImportModel_Click(object sender, RoutedEventArgs e)
    {
        if (_projectFile is null || EntityList.SelectedItem is not EntityDocument entity) { StatusText.Text = "Seleccioná una entidad antes de importar un modelo."; return; }
        var dialog = new OpenFileDialog { Filter = "Modelos 3D|*.obj;*.fbx;*.gltf;*.glb;*.dae;*.stl|Wavefront OBJ|*.obj|glTF|*.gltf;*.glb|Todos los archivos|*.*", Title = "Importar modelo a la entidad" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var projectRoot = Path.GetDirectoryName(_projectFile)!;
            var targetDirectory = Path.Combine(projectRoot, "assets", "models");
            Directory.CreateDirectory(targetDirectory);
            var target = Path.Combine(targetDirectory, Path.GetFileName(dialog.FileName));
            File.Copy(dialog.FileName, target, true);
            _modelCache.Remove(Path.GetFullPath(target));
            _entityModels.Remove(entity);
            CopyModelDependencies(dialog.FileName, targetDirectory);
            entity.Model = Path.GetRelativePath(projectRoot, target).Replace('\\', '/');
            RenderScene();
            MarkDirty();
            StatusText.Text = $"Modelo importado · {Path.GetFileName(target)} · guardá el mapa para conservarlo.";
        }
        catch (Exception ex) { ShowError("No se pudo importar el modelo", ex); }
    }

    private static void CopyModelDependencies(string sourceModel, string targetDirectory)
    {
        var sourceDirectory = Path.GetDirectoryName(sourceModel)!;
        var dependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Path.GetExtension(sourceModel).Equals(".obj", StringComparison.OrdinalIgnoreCase))
        {
            var mtl = Path.ChangeExtension(sourceModel, ".mtl");
            if (File.Exists(mtl))
            {
                var targetMtl = Path.Combine(targetDirectory, Path.GetFileName(mtl));
                File.Copy(mtl, targetMtl, true);
                foreach (var line in File.ReadLines(mtl))
                {
                    var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 1 && parts[0].StartsWith("map_", StringComparison.OrdinalIgnoreCase))
                        dependencies.Add(Path.GetFullPath(Path.Combine(sourceDirectory, parts[^1])));
                }
            }
        }
        if (Path.GetExtension(sourceModel).Equals(".gltf", StringComparison.OrdinalIgnoreCase))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(sourceModel));
            foreach (var section in new[] { "buffers", "images" })
                if (document.RootElement.TryGetProperty(section, out var items))
                    foreach (var item in items.EnumerateArray())
                        if (item.TryGetProperty("uri", out var uriElement))
                        {
                            var uri = uriElement.GetString();
                            if (!string.IsNullOrWhiteSpace(uri) && !uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                                dependencies.Add(Path.GetFullPath(Path.Combine(sourceDirectory, Uri.UnescapeDataString(uri.Replace('/', Path.DirectorySeparatorChar)))));
                        }
        }
        var safeSourceRoot = sourceDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var dependency in dependencies)
        {
            if (!File.Exists(dependency) || !dependency.StartsWith(safeSourceRoot, StringComparison.OrdinalIgnoreCase)) continue;
            var relative = Path.GetRelativePath(sourceDirectory, dependency);
            var target = Path.Combine(targetDirectory, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(dependency, target, true);
        }
    }

    private void RefreshEntities(EntityDocument? select)
    {
        EntityList.ItemsSource = null;
        EntityList.ItemsSource = _map?.Entities;
        EntityList.SelectedItem = select;
        RenderScene();
    }

    private void EntityList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _updatingInspector = true;
        var entity = EntityList.SelectedItem as EntityDocument;
        EntityLabel.Text = entity?.Label ?? "";
        EntityX.Text = entity?.X.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
        EntityZ.Text = entity?.Y.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
        EntityKind.SelectedItem = EntityKind.Items.OfType<ComboBoxItem>().FirstOrDefault(item => string.Equals(item.Content?.ToString(), entity?.Kind, StringComparison.OrdinalIgnoreCase));
        _updatingInspector = false;
        UpdateGizmo();
    }

    private void EntityProperty_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingInspector || EntityList.SelectedItem is not EntityDocument entity) return;
        if (sender == EntityLabel)
        {
            entity.Label = EntityLabel.Text;
            EntityList.Items.Refresh();
            MarkDirty();
            return;
        }
        if (sender == EntityKind && EntityKind.SelectedItem is ComboBoxItem item) entity.Kind = item.Content?.ToString() ?? "prop";
        EntityList.Items.Refresh();
        RenderScene();
        MarkDirty();
    }

    private void EntityPosition_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingInspector || EntityList.SelectedItem is not EntityDocument entity) return;
        if (double.TryParse(EntityX.Text, CultureInfo.InvariantCulture, out var x)) entity.X = x;
        if (double.TryParse(EntityZ.Text, CultureInfo.InvariantCulture, out var z)) entity.Y = z;
        RenderScene();
        MarkDirty();
    }

    private void FrameScene_Click(object sender, RoutedEventArgs e)
    {
        if (_map is null) return;
        var rows = _map.Grid.Count;
        var cols = rows == 0 ? 10 : _map.Grid.Max(row => row.Count);
        var center = new Point3D(cols, 0, rows);
        var camera = SceneViewport.Camera;
        if (camera is null) return;
        camera.LookDirection = new Vector3D(-cols * 1.2, -Math.Max(9, Math.Max(rows, cols) * 0.8), -rows * 1.8);
        camera.Position = new Point3D(center.X + cols * 1.2, center.Y + Math.Max(10, Math.Max(rows, cols)), center.Z + rows * 1.8);
        SceneViewport.InvalidateRender();
        UpdateGizmo();
    }

    private void MarkDirty()
    {
        _dirty = true;
        StatusText.Text = "Cambios sin guardar · Archivo → Guardar mapa";
    }

    private bool ConfirmDiscardChanges() => !_dirty || MessageBox.Show(this, "Hay cambios sin guardar. ¿Descartarlos?", "Cambios sin guardar", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e) => e.Cancel = !ConfirmDiscardChanges();
    private void UpdateStatus() => StatusText.Text = $"Mapa cargado · {_map?.Name}";
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();
    private void ShowError(string title, Exception ex) => MessageBox.Show(this, ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    private static bool TryParseRgbHex(string value, out MediaColor color)
    {
        color = MediaColor.FromRgb(255, 220, 175);
        var hex = value.Trim();
        if (hex.StartsWith('#')) hex = hex[1..];
        if (hex.Length != 6 || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)) return false;
        color = MediaColor.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }
    private sealed record MapEntry(string Name, string Path) { public override string ToString() => Name; }
}
