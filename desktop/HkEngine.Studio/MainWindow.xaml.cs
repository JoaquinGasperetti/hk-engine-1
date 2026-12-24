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
using HkEngine.Core;
using HkEngine.Rendering;
using Microsoft.Win32;
using SharpDX;
using MediaColor = System.Windows.Media.Color;
using Vector3D = System.Windows.Media.Media3D.Vector3D;
using Ellipse = System.Windows.Shapes.Ellipse;
using Rectangle = System.Windows.Shapes.Rectangle;
using Line = System.Windows.Shapes.Line;
using WpfPerspectiveCamera = HelixToolkit.Wpf.SharpDX.PerspectiveCamera;

namespace HkEngine.Studio;

public partial class MainWindow : Window
{
    private string? _projectFile;
    private string? _activeMapFile;
    private MapDocument? _editorMapBackup;
    private string? _editorMapFileBackup;
    private ProjectDocument? _project;
    private MapDocument? _map;
    private bool _updatingInspector;
    private bool _playing;
    private bool _dirty;
    private bool _restoringMapSelection;
    private PlaySession? _playSession;
    private ScriptHost? _scriptHost;
    private string? _currentContentFolder;
    private bool _buildingContentTree;
    private Point _assetDragStart;
    private readonly HashSet<Key> _pressedKeys = [];
    private readonly HashSet<Key> _editorKeys = [];
    private readonly DispatcherTimer _gameTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DefaultEffectsManager _effectsManager = new();
    private readonly AmbientAudioPlayer _audio = new();
    private readonly Stopwatch _gameClock = new();
    private readonly Stopwatch _editorClock = new();
    private readonly EngineLog _log = new();
    private readonly UndoHistory _undo = new();
    private readonly ObservableCollection<string> _consoleItems = [];
    private readonly Dictionary<string, HelixToolkitScene> _modelCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<EntityDocument, Element3D> _entityModels = new();
    private readonly Dictionary<EntityDocument, HelixToolkitScene> _entityOwnedScenes = new();
    private long _lastGameTimestamp;
    private long _lastEditorTimestamp;
    private int _appliedShadowResolution = -1;
    private bool _gizmoDragging;
    private bool _playMouseLook;
    private Point _lastLookMousePos;
    private Point _gizmoDragStart;
    private double _gizmoEntityX;
    private double _gizmoEntityY;
    private double _gizmoRotation;
    private double _gizmoScale;
    private Point3D _lastCamPos;
    private Vector3D _lastCamLook;
    private Vector3D _lastCamUp;

    private static readonly HashSet<Key> GameplayKeys =
    [
        Key.W, Key.A, Key.S, Key.D, Key.E,
        Key.Left, Key.Right, Key.Up, Key.Down,
        Key.LeftShift, Key.RightShift,
        Key.Escape
    ];

    private static readonly HashSet<string> ModelExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".obj", ".fbx", ".gltf", ".glb", ".dae", ".stl"
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp"
    };

    private static readonly HashSet<string> AssetExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".obj", ".fbx", ".gltf", ".glb", ".dae", ".stl",
        ".png", ".jpg", ".jpeg", ".tga", ".bmp", ".dds"
    };

    public MainWindow()
    {
        InitializeComponent();
        ConsoleList.ItemsSource = _consoleItems;
        _log.EntryAdded += entry =>
        {
            _consoleItems.Add(entry.ToString());
            if (_consoleItems.Count > 300) _consoleItems.RemoveAt(0);
            if (ConsoleList.Items.Count > 0) ConsoleList.ScrollIntoView(ConsoleList.Items[^1]);
        };
        _log.Cleared += () => _consoleItems.Clear();

        SceneViewport.EffectsManager = _effectsManager;
        SceneViewport.IsShadowMappingEnabled = true;
        SceneViewport.ShowFrameRate = true;
        PreviewKeyDown += Window_PreviewKeyDown;
        PreviewKeyUp += Window_PreviewKeyUp;
        Deactivated += (_, _) =>
        {
            _pressedKeys.Clear();
            _editorKeys.Clear();
            _playMouseLook = false;
        };
        Closing += Window_Closing;
        _editorClock.Start();
        _lastEditorTimestamp = _editorClock.ElapsedTicks;
        CompositionTarget.Rendering += OnCompositionRendering;
        _gameTimer.Tick += (_, _) => UpdateGame();
        Closed += (_, _) =>
        {
            CompositionTarget.Rendering -= OnCompositionRendering;
            _scriptHost?.Dispose();
            _audio.Dispose();
            DisposeSceneResources();
            _effectsManager.Dispose();
        };

        UpdateUndoUi();
        UpdateToolButtonHighlight();
        LogInfo("HK Engine Studio iniciado.");

        var defaultProject = Path.Combine(AppContext.BaseDirectory, "templates", "fps_exploration", "project.json");
        if (!File.Exists(defaultProject))
            defaultProject = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "templates", "fps_exploration", "project.json"));
        if (File.Exists(defaultProject)) LoadProject(defaultProject);
        else SetStatus("Abrí un project.json para empezar.");
    }

    private void LogInfo(string message) => _log.Info(message);
    private void LogWarn(string message) => _log.Warn(message);
    private void LogError(string message) => _log.Error(message);

    private void SetStatus(string message)
    {
        StatusText.Text = message;
    }

    private void RecordUndoSnapshot()
    {
        if (_map is null) return;
        _undo.Record(ProjectFiles.SerializeMap(_map));
        UpdateUndoUi();
    }

    private void UpdateUndoUi()
    {
        UndoMenuItem.IsEnabled = _undo.CanUndo;
        RedoMenuItem.IsEnabled = _undo.CanRedo;
    }

    private void ApplySnapshot(string json, string statusMessage)
    {
        try
        {
            var selectedIndex = EntityList.SelectedIndex;
            DisposeSceneResources();
            _map = ProjectFiles.DeserializeMap(json);
            ViewportSceneName.Text = _map.Name;
            EntityList.ItemsSource = null;
            EntityList.ItemsSource = _map.Entities;
            if (_map.Entities.Count > 0)
                EntityList.SelectedIndex = Math.Clamp(selectedIndex, 0, _map.Entities.Count - 1);
            LightList.ItemsSource = null;
            LightList.ItemsSource = _map.Lighting.PointLights;
            SyncSpawnFields();
            SyncSurfaceMaterialFields();
            SyncLightingFields();
            RenderScene();
            MarkDirty();
            SetStatus(statusMessage);
            UpdateUndoUi();
        }
        catch (Exception ex)
        {
            LogError($"Error al restaurar historial: {ex.Message}");
        }
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_map is null || !_undo.CanUndo) return;
        var previous = _undo.Undo(ProjectFiles.SerializeMap(_map));
        if (previous is not null)
        {
            ApplySnapshot(previous, "Acción deshecha.");
            LogInfo("Deshacer aplicado.");
        }
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        if (_map is null || !_undo.CanRedo) return;
        var next = _undo.Redo(ProjectFiles.SerializeMap(_map));
        if (next is not null)
        {
            ApplySnapshot(next, "Acción rehecha.");
            LogInfo("Rehacer aplicado.");
        }
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        var now = _editorClock.ElapsedTicks;
        var dt = Math.Clamp((now - _lastEditorTimestamp) / (double)Stopwatch.Frequency, 0, 0.05);
        _lastEditorTimestamp = now;

        if (!_playing && SceneViewport.Camera is WpfPerspectiveCamera flyCam)
        {
            if (Mouse.RightButton == MouseButtonState.Pressed && _editorKeys.Count > 0)
                UpdateEditorFlycam(flyCam, dt);

            if (flyCam.Position != _lastCamPos || flyCam.LookDirection != _lastCamLook || flyCam.UpDirection != _lastCamUp)
            {
                _lastCamPos = flyCam.Position;
                _lastCamLook = flyCam.LookDirection;
                _lastCamUp = flyCam.UpDirection;
                UpdateGizmo();
            }
        }
    }

    private void UpdateEditorFlycam(WpfPerspectiveCamera camera, double dt)
    {
        var forward = (Keyboard.IsKeyDown(Key.W) ? 1 : 0) - (Keyboard.IsKeyDown(Key.S) ? 1 : 0);
        var strafe = (Keyboard.IsKeyDown(Key.D) ? 1 : 0) - (Keyboard.IsKeyDown(Key.A) ? 1 : 0);
        var vertical = (Keyboard.IsKeyDown(Key.E) ? 1 : 0) - (Keyboard.IsKeyDown(Key.Q) ? 1 : 0);
        if (forward == 0 && strafe == 0 && vertical == 0) return;

        var look = camera.LookDirection;
        if (look.LengthSquared < 1e-8) return;
        look.Normalize();
        var up = camera.UpDirection;
        if (up.LengthSquared < 1e-8) up = new Vector3D(0, 1, 0);
        up.Normalize();
        var right = Vector3D.CrossProduct(look, up);
        if (right.LengthSquared < 1e-8) return;
        right.Normalize();

        var speed = (_editorKeys.Contains(Key.LeftShift) || _editorKeys.Contains(Key.RightShift)) ? 22.0 : 10.0;
        var move = look * forward + right * strafe + up * vertical;
        if (move.LengthSquared > 1e-8)
        {
            move.Normalize();
            camera.Position += move * (speed * dt);
        }
    }

    private void DisposeSceneResources()
    {
        WorldGeometry.Children.Clear();
        foreach (var model in _entityModels.Values)
            DisposeIfPossible(model);
        _entityModels.Clear();
        foreach (var scene in _entityOwnedScenes.Values)
            DisposeIfPossible(scene);
        _entityOwnedScenes.Clear();
        foreach (var scene in _modelCache.Values)
            DisposeIfPossible(scene);
        _modelCache.Clear();
    }

    private static void DisposeIfPossible(object? instance)
    {
        if (instance is IDisposable disposable)
            disposable.Dispose();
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
            var project = new ProjectDocument { Name = Path.GetFileName(projectRoot), StartMap = "level_01", Platform = "windows", Renderer = "directx11" };
            ProjectFiles.SaveProject(dialog.FileName, project);
            ProjectFiles.SaveMap(Path.Combine(projectRoot, "maps", "level_01.json"), CreateBlankMap("Level 01"));
            _dirty = false;
            LoadProject(dialog.FileName);
            LogInfo($"Proyecto creado en {projectRoot}");
        }
        catch (Exception ex) { ShowError("No se pudo crear el proyecto", ex); }
    }

    private void NewMap_Click(object sender, RoutedEventArgs e)
    {
        if (_projectFile is null)
        {
            SetStatus("Abrí o creá un proyecto antes de crear un mapa.");
            return;
        }
        if (!ConfirmDiscardChanges()) return;
        var mapsDirectory = Path.Combine(Path.GetDirectoryName(_projectFile)!, "maps");
        Directory.CreateDirectory(mapsDirectory);
        var dialog = new SaveFileDialog
        {
            InitialDirectory = mapsDirectory,
            FileName = $"level_{MapList.Items.Count + 1:00}.json",
            Filter = "Mapa HK (*.json)|*.json",
            Title = "Crear nuevo mapa"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var name = Path.GetFileNameWithoutExtension(dialog.FileName);
            ProjectFiles.SaveMap(dialog.FileName, CreateBlankMap(name));
            _dirty = false;
            ReloadMapList(dialog.FileName);
            LogInfo($"Nuevo mapa creado: {name}");
        }
        catch (Exception ex) { ShowError("No se pudo crear el mapa", ex); }
    }

    private void DuplicateMap_Click(object sender, RoutedEventArgs e)
    {
        if (_projectFile is null || _map is null || _activeMapFile is null)
        {
            SetStatus("Abrí un mapa antes de duplicarlo.");
            return;
        }
        var mapsDirectory = Path.Combine(Path.GetDirectoryName(_projectFile)!, "maps");
        Directory.CreateDirectory(mapsDirectory);
        var baseName = Path.GetFileNameWithoutExtension(_activeMapFile);
        var dialog = new SaveFileDialog
        {
            InitialDirectory = mapsDirectory,
            FileName = $"{baseName}_copia.json",
            Filter = "Mapa HK (*.json)|*.json",
            Title = "Duplicar mapa actual"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var copy = ProjectFiles.DeserializeMap(ProjectFiles.SerializeMap(_map));
            copy.Name = Path.GetFileNameWithoutExtension(dialog.FileName);
            ProjectFiles.SaveMap(dialog.FileName, copy);
            _dirty = false;
            ReloadMapList(dialog.FileName);
            LogInfo($"Mapa duplicado: {copy.Name}");
        }
        catch (Exception ex) { ShowError("No se pudo duplicar el mapa", ex); }
    }

    private void DeleteMap_Click(object sender, RoutedEventArgs e)
    {
        if (_projectFile is null || MapList.SelectedItem is not MapEntry entry) return;
        if (MapList.Items.Count <= 1)
        {
            SetStatus("No podés eliminar el único mapa del proyecto.");
            return;
        }
        var answer = MessageBox.Show(
            this,
            $"¿Eliminar el mapa '{entry.Name}' del disco?",
            "Eliminar mapa",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;
        try
        {
            File.Delete(entry.Path);
            _dirty = false;
            ReloadMapList();
            LogInfo($"Mapa eliminado: {entry.Name}");
        }
        catch (Exception ex) { ShowError("No se pudo eliminar el mapa", ex); }
    }

    private void ProjectSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_projectFile is null || _project is null)
        {
            SetStatus("Abrí o creá un proyecto para editar sus propiedades.");
            return;
        }
        var maps = MapList.Items.OfType<MapEntry>().Select(m => m.Name).ToList();
        var dialog = new ProjectSettingsWindow(_project, maps) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        try
        {
            ProjectFiles.SaveProject(_projectFile, _project);
            ProjectName.Text = _project.Name;
            SetStatus($"Propiedades guardadas · {_project.Name}");
            LogInfo($"Propiedades del proyecto actualizadas: {_project.Name}");
        }
        catch (Exception ex) { ShowError("No se pudieron guardar las propiedades", ex); }
    }

    private void ResetRoom12_Click(object sender, RoutedEventArgs e) => RegenerateRoom(12);
    private void ResetRoom16_Click(object sender, RoutedEventArgs e) => RegenerateRoom(16);
    private void ResetRoom24_Click(object sender, RoutedEventArgs e) => RegenerateRoom(24);

    private void RegenerateRoom(int size)
    {
        if (_map is null) return;
        if (MessageBox.Show(this, $"¿Reemplazar la grilla actual por una sala vacía de {size}×{size}?\nPodés deshacerlo con Ctrl+Z.", "Regenerar sala", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        RecordUndoSnapshot();
        _map.Grid = Enumerable.Range(0, size)
            .Select(row => Enumerable.Range(0, size)
                .Select(col => row == 0 || col == 0 || row == size - 1 || col == size - 1 ? 1 : 0)
                .ToList())
            .ToList();
        _map.Spawn.X = Math.Clamp(_map.Spawn.X, 1.5, size - 1.5);
        _map.Spawn.Y = Math.Clamp(_map.Spawn.Y, 1.5, size - 1.5);
        SyncSpawnFields();
        RenderScene();
        FrameScene_Click(this, new RoutedEventArgs());
        MarkDirty();
        LogInfo($"Sala regenerada a {size}×{size}.");
    }

    private static MapDocument CreateBlankMap(string name)
    {
        var grid = Enumerable.Range(0, 12)
            .Select(row => Enumerable.Range(0, 12)
                .Select(col => row == 0 || col == 0 || row == 11 || col == 11 ? 1 : 0)
                .ToList())
            .ToList();
        return new MapDocument
        {
            Name = name,
            Grid = grid,
            Spawn = new SpawnDocument { X = 2.5, Y = 2.5 },
            Entities = []
        };
    }

    private async void ExportProject_Click(object sender, RoutedEventArgs e)
    {
        if (_projectFile is null)
        {
            SetStatus("No hay ningún proyecto abierto para exportar.");
            return;
        }
        var dialog = new OpenFolderDialog { Title = "Elegí la carpeta destino para exportar el proyecto" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var sourceRoot = Path.GetDirectoryName(_projectFile)!;
            var targetRoot = Path.Combine(dialog.FolderName, Path.GetFileName(sourceRoot) + "_build");
            var targetGame = Path.Combine(targetRoot, "game");
            CopyDirectory(sourceRoot, targetGame);

            var runtimeExe = FindRuntimeExecutable();
            var runtimeCsproj = FindRuntimeCsproj();
            if (runtimeCsproj is not null && IsRuntimeOutdated(runtimeExe, runtimeCsproj))
            {
                SetStatus("Compilando HkEngine.Runtime.exe automáticamente (solo tarda la primera vez)...");
                LogInfo("Compilando HkEngine.Runtime.exe automáticamente...");
                BottomTabs.SelectedIndex = 1;
                var (ok, outPath, errText) = await BuildRuntimeAsync(runtimeCsproj);
                if (ok && outPath is not null)
                {
                    runtimeExe = outPath;
                    LogInfo("HkEngine.Runtime.exe compilado y listo.");
                }
                else
                {
                    LogWarn($"No se pudo compilar HkEngine.Runtime.exe automáticamente: {errText}");
                }
            }

            if (runtimeExe is not null)
            {
                var runtimeDir = Path.GetDirectoryName(runtimeExe)!;
                foreach (var file in Directory.EnumerateFiles(runtimeDir, "*.dll"))
                    File.Copy(file, Path.Combine(targetRoot, Path.GetFileName(file)), true);
                var destExe = Path.Combine(targetRoot, $"{Path.GetFileName(sourceRoot)}.exe");
                File.Copy(runtimeExe, destExe, true);
                LogInfo($"Juego exportado con ejecutable: {destExe}");
                SetStatus($"Exportado listo para jugar · {destExe}");
            }
            else
            {
                LogWarn("Se exportó la carpeta 'game/', pero no se encontró HkEngine.Runtime.exe ni el proyecto fuente para compilarlo.");
                SetStatus($"Exportado (sin .exe) · {targetRoot}");
            }
        }
        catch (Exception ex)
        {
            ShowError("No se pudo exportar el proyecto", ex);
        }
    }



    private static string? FindRuntimeCsproj()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "HkEngine.Runtime", "HkEngine.Runtime.csproj")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "desktop", "HkEngine.Runtime", "HkEngine.Runtime.csproj")),
            Path.GetFullPath(Path.Combine(baseDir, "HkEngine.Runtime", "HkEngine.Runtime.csproj"))
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static bool IsRuntimeOutdated(string? runtimeExe, string runtimeCsproj)
    {
        if (runtimeExe is null || !File.Exists(runtimeExe)) return true;
        var exeTime = File.GetLastWriteTimeUtc(runtimeExe);
        var desktopDir = Path.GetDirectoryName(Path.GetDirectoryName(runtimeCsproj))!;
        foreach (var sub in new[] { "HkEngine.Core", "HkEngine.Rendering", "HkEngine.Runtime" })
        {
            var dir = Path.Combine(desktopDir, sub);
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") ||
                    file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
                var ext = Path.GetExtension(file);
                if (ext is ".cs" or ".xaml" or ".csproj" && File.GetLastWriteTimeUtc(file) > exeTime)
                    return true;
            }
        }
        return false;
    }

    private static async Task<(bool Ok, string? ExePath, string Error)> BuildRuntimeAsync(string runtimeCsproj)
    {
        var desktopDir = Path.GetDirectoryName(Path.GetDirectoryName(runtimeCsproj))!;
        var outDir = Path.Combine(desktopDir, "publish", "runtime");
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"publish \"{runtimeCsproj}\" --configuration Release --runtime win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o \"{outDir}\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        try
        {
            using var proc = Process.Start(psi);
            if (proc is null) return (false, null, "No se pudo iniciar dotnet.");
            var stdOut = await proc.StandardOutput.ReadToEndAsync();
            var stdErr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            var exePath = Path.Combine(outDir, "HkEngine.Runtime.exe");
            if (proc.ExitCode == 0 && File.Exists(exePath))
                return (true, exePath, "");
            return (false, null, string.IsNullOrWhiteSpace(stdErr) ? stdOut : stdErr);
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
    }

    private static string? FindRuntimeExecutable()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "HkEngine.Runtime.exe"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "runtime", "HkEngine.Runtime.exe")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "publish", "runtime", "HkEngine.Runtime.exe")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "desktop", "publish", "runtime", "HkEngine.Runtime.exe"))
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static void CopyDirectory(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
            File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), true);
        foreach (var dir in Directory.EnumerateDirectories(sourceDir))
            CopyDirectory(dir, Path.Combine(targetDir, Path.GetFileName(dir)));
    }

    private void LoadProject(string path)
    {
        try
        {
            _projectFile = Path.GetFullPath(path);
            _project = ProjectFiles.LoadProject(_projectFile);
            ProjectName.Text = _project.Name;
            ReloadMapList(null, _project.StartMap);
            RefreshAssets();
            SetStatus($"Proyecto abierto · {Path.GetDirectoryName(_projectFile)}");
            LogInfo($"Proyecto cargado: {_project.Name}");
        }
        catch (Exception ex) { ShowError("No se pudo abrir el proyecto", ex); }
    }

    private void ReloadMapList(string? selectPath = null, string? preferredName = null)
    {
        if (_projectFile is null) return;
        MapList.Items.Clear();
        var mapsDirectory = Path.Combine(Path.GetDirectoryName(_projectFile)!, "maps");
        Directory.CreateDirectory(mapsDirectory);
        foreach (var map in Directory.EnumerateFiles(mapsDirectory, "*.json").OrderBy(Path.GetFileName))
            MapList.Items.Add(new MapEntry(Path.GetFileNameWithoutExtension(map), map));

        MapEntry? target = null;
        if (!string.IsNullOrWhiteSpace(selectPath))
            target = MapList.Items.OfType<MapEntry>().FirstOrDefault(m => string.Equals(m.Path, selectPath, StringComparison.OrdinalIgnoreCase));
        if (target is null && !string.IsNullOrWhiteSpace(preferredName))
            target = MapList.Items.OfType<MapEntry>().FirstOrDefault(m => string.Equals(m.Name, preferredName, StringComparison.OrdinalIgnoreCase));
        RefreshTargetMapChoices();
        MapList.SelectedItem = target ?? MapList.Items.OfType<MapEntry>().FirstOrDefault();
    }

    private void RefreshTargetMapChoices()
    {
        var previous = _updatingInspector;
        _updatingInspector = true;
        try
        {
            var current = (EntityList.SelectedItem as EntityDocument)?.TargetMap;
            EntityTargetMapBox.Items.Clear();
            EntityTargetMapBox.Items.Add("(ninguno)");
            foreach (var entry in MapList.Items.OfType<MapEntry>())
                EntityTargetMapBox.Items.Add(entry.Name);
            SelectTargetMapItem(current);
        }
        finally
        {
            _updatingInspector = previous;
        }
    }

    private void SelectTargetMapItem(string? targetMap)
    {
        if (string.IsNullOrWhiteSpace(targetMap))
        {
            EntityTargetMapBox.SelectedIndex = 0;
            return;
        }
        var match = EntityTargetMapBox.Items.OfType<string>()
            .FirstOrDefault(s => string.Equals(s, targetMap.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is not null)
            EntityTargetMapBox.SelectedItem = match;
        else
            EntityTargetMapBox.SelectedIndex = 0;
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
            DisposeSceneResources();
            _undo.Clear();
            UpdateUndoUi();
            _activeMapFile = entry.Path;
            _map = ProjectFiles.LoadMap(entry.Path);
            ViewportSceneName.Text = _map.Name;
            EntityList.ItemsSource = null;
            EntityList.ItemsSource = _map.Entities;
            LightList.ItemsSource = null;
            LightList.ItemsSource = _map.Lighting.PointLights;
            if (_map.Entities.Count > 0) EntityList.SelectedIndex = 0;
            SyncSpawnFields();
            SyncSurfaceMaterialFields();
            SyncLightingFields();
            RenderScene();
            UpdateStatus();
            _dirty = false;
            LogInfo($"Mapa cargado: {_map.Name}");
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

        SceneViewport.BackgroundColor = SceneRenderer.ResolveBackgroundColor(_map);

        ShadowMap.OrthoWidth = Math.Max(20, Math.Max(rows, columns) * 2.6);
        ShadowMap.Distance = Math.Max(30, Math.Max(rows, columns) * 3.5);
        var shadowResolution = Math.Clamp(_map.Lighting.ShadowResolution, 256, 4096);
        if (_appliedShadowResolution != shadowResolution)
        {
            ShadowMap.Resolution = new Size(shadowResolution, shadowResolution);
            _appliedShadowResolution = shadowResolution;
        }

        const float tile = (float)SceneMetrics.TileSize;
        const float halfTile = tile * 0.5f;
        const float wallHeight = (float)SceneMetrics.WallHeight;
        const float floorThick = (float)SceneMetrics.FloorThickness;

        var floorBuilder = new MeshBuilder();
        var floorMat = BuildSurfaceMaterial(_map.FloorMaterial);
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
            var tiles = grid[row];
            for (var column = 0; column < tiles.Count; column++)
            {
                var cell = tiles[column];
                if (cell == 0)
                    floorBuilder.AddBox(new Vector3(column * tile + halfTile, -floorThick * 0.5f, row * tile + halfTile), tile, floorThick, tile);
                else
                {
                    if (!wallModels.TryGetValue(cell, out var builder))
                        wallModels[cell] = builder = new MeshBuilder();
                    builder.AddBox(new Vector3(column * tile + halfTile, wallHeight * 0.5f, row * tile + halfTile), tile, wallHeight, tile);
                }
            }
        }

        AddMesh(floorBuilder, floorMat, true, uvScaleX: _map.FloorMaterial.UvScaleX, uvScaleY: _map.FloorMaterial.UvScaleY);
        foreach (var (cell, builder) in wallModels)
        {
            var key = cell.ToString(CultureInfo.InvariantCulture);
            var wallDoc = _map.WallMaterials.TryGetValue(key, out var wd)
                ? wd
                : new SurfaceMaterialDocument { Color = wallColors.GetValueOrDefault(cell, "#8995A3"), Metallic = 0.22, Roughness = 0.78 };
            AddMesh(builder, BuildSurfaceMaterial(wallDoc), true, uvScaleX: wallDoc.UvScaleX, uvScaleY: wallDoc.UvScaleY);
        }

        foreach (var entity in _map.Entities)
        {
            if (!entity.Enabled) { RemoveAndDisposeEntityModel(entity); continue; }
            if (!string.IsNullOrWhiteSpace(entity.Model))
            {
                AddModel(entity);
                continue;
            }
            RemoveAndDisposeEntityModel(entity);
            var isPortal = !string.IsNullOrWhiteSpace(entity.TargetMap);
            var color = isPortal
                ? "#A855F7"
                : SceneRenderer.GetEntityFallbackColor(entity.Kind);
            var shape = new MeshBuilder();
            shape.AddBox(new Vector3(0, 0.62f, 0), 0.72f, 1.24f, 0.72f);
            _entityModels[entity] = AddMesh(shape, Material(color, 0.9f, 0.3f, emissive: isPortal), true, EntityTransform(entity, false));
        }

        // Visual 3D patrol path indicator for enemies (editor mode only)
        if (!_playing)
        {
            foreach (var enemy in _map.Entities)
            {
                if (!string.Equals(enemy.Kind, "enemy", StringComparison.OrdinalIgnoreCase) || enemy.PatrolDistance <= 0.05)
                    continue;
                var halfLen = (float)(enemy.PatrolDistance * SceneMetrics.TileSize);
                var bar = new MeshBuilder();
                bar.AddBox(new Vector3(0, 0.08f, 0), halfLen * 2f, 0.06f, 0.14f);
                bar.AddSphere(new Vector3(-halfLen, 0.12f, 0), 0.14f, 8, 6);
                bar.AddSphere(new Vector3(halfLen, 0.12f, 0), 0.14f, 8, 6);
                var pathTransform = new Transform3DGroup
                {
                    Children = new Transform3DCollection
                    {
                        new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 1, 0), -enemy.RotationY)),
                        new TranslateTransform3D(SceneMetrics.GridToWorld(enemy.X), enemy.ModelY, SceneMetrics.GridToWorld(enemy.Y))
                    }
                };
                AddMesh(bar, Material("#F97316", 1f, 0.1f, emissive: true), false, pathTransform);
            }
        }

        var spawn = new MeshBuilder();
        spawn.AddBox(new Vector3((float)SceneMetrics.GridToWorld(_map.Spawn.X), 0.14f, (float)SceneMetrics.GridToWorld(_map.Spawn.Y)), 0.55f, 0.28f, 0.55f);
        AddMesh(spawn, Material("#29D391", 1f, 0.32f), true);

        foreach (var light in _map.Lighting.PointLights.Take(SceneMetrics.MaxPointLights))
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

            if (!_playing && ReferenceEquals(LightList.SelectedItem, light))
            {
                var ring = new MeshBuilder();
                var r = (float)Math.Clamp(light.Range, 0.25, 100);
                const int segs = 28;
                for (var s = 0; s < segs; s++)
                {
                    var a0 = s * (Math.PI * 2.0 / segs);
                    var a1 = (s + 1) * (Math.PI * 2.0 / segs);
                    var p0 = new Vector3(pos.X + (float)Math.Cos(a0) * r, pos.Y, pos.Z + (float)Math.Sin(a0) * r);
                    var p1 = new Vector3(pos.X + (float)Math.Cos(a1) * r, pos.Y, pos.Z + (float)Math.Sin(a1) * r);
                    ring.AddCylinder(p0, p1, 0.035f, 4);
                }
                AddMesh(ring, Material(light.Color, 1f, 0.1f, emissive: true), false);
            }
        }

        var lightMultiplier = Math.Clamp(_map.Atmosphere.LightMul, 0, 3);
        var ambientLight = SceneViewport.Items.OfType<AmbientLight3D>().FirstOrDefault();
        if (ambientLight is not null) ambientLight.Color = SceneRenderer.ComputeAmbientColor(_map);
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

    private void RemoveAndDisposeEntityModel(EntityDocument entity)
    {
        if (_entityModels.Remove(entity, out var oldModel))
            DisposeIfPossible(oldModel);
        if (_entityOwnedScenes.Remove(entity, out var oldScene))
            DisposeIfPossible(oldScene);
    }

    private void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (_map is null) return;
        _playing = !_playing;
        _playMouseLook = false;
        if (_playing)
        {
            _playSession = new PlaySession(_map);
            _pressedKeys.Clear();
            _editorKeys.Clear();
            _gameClock.Restart();
            _lastGameTimestamp = _gameClock.ElapsedTicks;
            SceneViewport.IsRotationEnabled = false;
            SceneViewport.IsPanEnabled = false;
            SceneViewport.IsZoomEnabled = false;
            PlayHud.Visibility = Visibility.Visible;
            CrosshairDot.Visibility = Visibility.Visible;
            PlayStatsHud.Visibility = Visibility.Visible;
            InteractPromptHud.Visibility = Visibility.Collapsed;
            DialogHud.Visibility = Visibility.Collapsed;
            PlayButton.Content = "■ Detener";
            PlayButton.Background = new SolidColorBrush(MediaColor.FromRgb(130, 45, 50));
            _gameTimer.Start();
            Keyboard.ClearFocus();
            Focus();
            UpdateGizmo();
            var projectRoot = _projectFile is null ? null : Path.GetDirectoryName(_projectFile);
            _audio.PlayLoop(projectRoot, _map.AmbientAudio);
            StartPlayScripts(projectRoot);
            UpdatePlayHud();
            Keyboard.ClearFocus();
            Focus();
            _gameClock.Restart();
            _lastGameTimestamp = _gameClock.ElapsedTicks;
            SetStatus("Modo prueba · WASD mover · Shift correr · E interactuar · Flechas o clic der. mirar · R reiniciar · ESC volver");
            LogInfo("Modo prueba iniciado.");
            UpdateGameCamera();
        }
        else
        {
            _gameTimer.Stop();
            _scriptHost?.Dispose();
            _scriptHost = null;
            _audio.Stop();
            _pressedKeys.Clear();
            _playSession = null;
            if (_editorMapBackup is not null)
            {
                _map = _editorMapBackup;
                _activeMapFile = _editorMapFileBackup;
                _editorMapBackup = null;
                _editorMapFileBackup = null;
                ViewportSceneName.Text = _map.Name;
            }
            SceneViewport.IsRotationEnabled = true;
            SceneViewport.IsPanEnabled = true;
            SceneViewport.IsZoomEnabled = true;
            PlayHud.Visibility = Visibility.Collapsed;
            CrosshairDot.Visibility = Visibility.Collapsed;
            PlayStatsHud.Visibility = Visibility.Collapsed;
            InteractPromptHud.Visibility = Visibility.Collapsed;
            DialogHud.Visibility = Visibility.Collapsed;
            PlayButton.Content = "▶ Probar";
            PlayButton.Background = new SolidColorBrush(MediaColor.FromRgb(22, 101, 79));
            RenderScene();
            SetStatus("Volviste al editor.");
            LogInfo("Modo prueba detenido.");
        }
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (_playing)
        {
            if (e.Key == Key.Escape)
            {
                PlayButton_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }
            if (e.Key == Key.R && !e.IsRepeat && _playSession?.IsPlayerCaught == true)
            {
                RestartPlayLevel();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.E && !e.IsRepeat && _playSession is not null)
            {
                HandlePlayInteract();
                e.Handled = true;
                return;
            }
            if (!GameplayKeys.Contains(e.Key)) return;
            if (Keyboard.FocusedElement is TextBox) Keyboard.ClearFocus();
            _pressedKeys.Add(e.Key);
            e.Handled = true;
            return;
        }

        // Ignore shortcuts while typing in TextBox
        if (Keyboard.FocusedElement is TextBox) return;

        // Track keys for Unity-style RMB+WASD/Q/E flycam
        _editorKeys.Add(e.Key);

        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.S: SaveMap_Click(this, new RoutedEventArgs()); e.Handled = true; return;
                case Key.Z: Undo_Click(this, new RoutedEventArgs()); e.Handled = true; return;
                case Key.Y: Redo_Click(this, new RoutedEventArgs()); e.Handled = true; return;
                case Key.D: DuplicateEntity_Click(this, new RoutedEventArgs()); e.Handled = true; return;
            }
            return;
        }

        if (Mouse.RightButton == MouseButtonState.Pressed) return;

        switch (e.Key)
        {
            case Key.W: TransformTool.SelectedIndex = 0; e.Handled = true; break;
            case Key.E: TransformTool.SelectedIndex = 1; e.Handled = true; break;
            case Key.R: TransformTool.SelectedIndex = 2; e.Handled = true; break;
            case Key.F: FocusSelectedOrScene(); e.Handled = true; break;
            case Key.F5: PlayButton_Click(this, new RoutedEventArgs()); e.Handled = true; break;
            case Key.Delete: DeleteEntity_Click(this, new RoutedEventArgs()); e.Handled = true; break;
        }
    }

    private void Window_PreviewKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (_playing)
        {
            if (!GameplayKeys.Contains(e.Key)) return;
            _pressedKeys.Remove(e.Key);
            e.Handled = true;
            return;
        }
        _editorKeys.Remove(e.Key);
    }

    private void StartPlayScripts(string? projectRoot)
    {
        _scriptHost?.Dispose();
        _scriptHost = null;
        if (_map is null || _playSession is null) return;
        var compile = ScriptCompiler.CompileForMap(projectRoot, _map, _playSession, LogInfo);
        foreach (var err in compile.Errors)
            LogError($"[SCRIPT] {err}");
        if (compile.Host is not null && compile.Host.Count > 0)
        {
            _scriptHost = compile.Host;
            _scriptHost.StartAll(LogError);
            LogInfo($"[SCRIPT] {compile.Host.Count} script(s) activos.");
        }
        else if (compile.Errors.Count > 0)
        {
            BottomTabs.SelectedIndex = 1; // Mostrar Consola si hay errores
        }
    }

    private void RestartPlayLevel()
    {
        if (_map is null) return;
        _gameTimer.Stop();
        try
        {
            _pressedKeys.Clear();
            _playMouseLook = false;
            Mouse.Capture(null);
            _playSession = new PlaySession(_map);
            RenderScene();
            var root = _projectFile is null ? null : Path.GetDirectoryName(_projectFile);
            _audio.PlayLoop(root, _map.AmbientAudio);
            StartPlayScripts(root);
            UpdatePlayHud();
            UpdateGameCamera();
            Keyboard.ClearFocus();
            Focus();
            _gameClock.Restart();
            _lastGameTimestamp = _gameClock.ElapsedTicks;
            LogInfo($"[PLAY] Nivel reiniciado: {_map.Name}");
        }
        finally
        {
            if (_playing) _gameTimer.Start();
        }
    }

    private void LoadPlayPortalMap(string mapName)
    {
        if (_projectFile is null) return;
        var clean = mapName.Trim();
        if (clean.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            clean = clean[..^5];
        var root = Path.GetDirectoryName(_projectFile)!;
        var targetPath = Path.Combine(root, "maps", clean + ".json");
        if (!File.Exists(targetPath))
        {
            _playSession?.ShowDialog("PORTAL", $"No se encontró maps/{clean}.json.", 3.5);
            return;
        }
        if (_editorMapBackup is null)
        {
            _editorMapBackup = _map;
            _editorMapFileBackup = _activeMapFile;
        }
        _gameTimer.Stop();
        try
        {
            _pressedKeys.Clear();
            _playMouseLook = false;
            Mouse.Capture(null);
            var nextMap = ProjectFiles.LoadMap(targetPath);
            _map = nextMap;
            _playSession = new PlaySession(nextMap);
            ViewportSceneName.Text = $"{nextMap.Name} (portal)";
            RenderScene();
            _audio.PlayLoop(root, nextMap.AmbientAudio);
            StartPlayScripts(root);
            UpdatePlayHud();
            UpdateGameCamera();
            Keyboard.ClearFocus();
            Focus();
            _gameClock.Restart();
            _lastGameTimestamp = _gameClock.ElapsedTicks;
            LogInfo($"[PLAY] Mapa cargado: {nextMap.Name}");
        }
        catch (Exception ex)
        {
            _playSession?.ShowDialog("ERROR", $"No se pudo abrir '{clean}': {ex.Message}", 4.0);
        }
        finally
        {
            if (_playing) _gameTimer.Start();
        }
    }

    private void HandlePlayInteract()
    {
        if (_playSession is null) return;
        if (_playSession.NearbyEntity is not null && _scriptHost?.TryInteract(_playSession.NearbyEntity, LogError) == true)
        {
            var scriptNextMap = _scriptHost.DrainPendingMap();
            if (!string.IsNullOrWhiteSpace(scriptNextMap))
            {
                LoadPlayPortalMap(scriptNextMap);
                return;
            }
            UpdatePlayHud();
            SceneViewport.InvalidateRender();
            return;
        }
        var result = _playSession.TryInteract();
        if (!result.Handled) return;

        if (!string.IsNullOrWhiteSpace(result.LogMessage))
            LogInfo($"[PLAY] {result.LogMessage}");

        if (!string.IsNullOrWhiteSpace(result.NextMap) && _projectFile is not null)
        {
            LoadPlayPortalMap(result.NextMap);
            return;
        }

        if (result.CollectedItem is not null && _entityModels.TryGetValue(result.CollectedItem, out var collectedModel))
            collectedModel.Visibility = Visibility.Collapsed;

        if (result.ToggledSwitch is not null &&
            _entityModels.TryGetValue(result.ToggledSwitch, out var switchModel) &&
            switchModel is MeshGeometryModel3D switchMesh)
        {
            var active = _playSession.IsSwitchActivated(result.ToggledSwitch);
            switchMesh.Material = Material(active ? "#38bdf8" : "#25D6B1", 1f, 0.35f, emissive: active);
        }

        UpdatePlayHud();
        SceneViewport.InvalidateRender();
    }

    private void UpdatePlayHud()
    {
        if (_playSession is null) return;
        PlayStatsText.Text = $"Ítems: {_playSession.CollectedCount}/{_playSession.TotalItems} · Interruptores: {_playSession.ActivatedCount}/{_playSession.TotalSwitches}";

        var prompt = _playSession.GetInteractionPrompt();
        if (string.IsNullOrWhiteSpace(prompt))
        {
            InteractPromptHud.Visibility = Visibility.Collapsed;
        }
        else
        {
            InteractPromptText.Text = prompt;
            InteractPromptHud.Visibility = Visibility.Visible;
        }

        if (_playSession.HasActiveDialog)
        {
            DialogSpeakerText.Text = _playSession.ActiveDialogSpeaker.ToUpperInvariant();
            DialogBodyText.Text = _playSession.ActiveDialogText;
            DialogHud.Visibility = Visibility.Visible;
        }
        else
        {
            DialogHud.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateGame()
    {
        if (_map is null || _playSession is null) return;
        var timestamp = _gameClock.ElapsedTicks;
        var dt = Math.Clamp((timestamp - _lastGameTimestamp) / (double)Stopwatch.Frequency, 0, 0.05);
        _lastGameTimestamp = timestamp;
        if (!_playSession.IsPlayerCaught)
        {
            var isFocused = IsActive;
            var sprint = isFocused && (Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift));
            var speed = sprint ? 6.2 : 3.8;
            if (isFocused && Keyboard.IsKeyDown(Key.Left)) _playSession.PlayerYaw -= 1.8 * dt;
            if (isFocused && Keyboard.IsKeyDown(Key.Right)) _playSession.PlayerYaw += 1.8 * dt;
            if (isFocused && Keyboard.IsKeyDown(Key.Up)) _playSession.PlayerPitch = Math.Clamp(_playSession.PlayerPitch + 1.4 * dt, -1.1, 1.1);
            if (isFocused && Keyboard.IsKeyDown(Key.Down)) _playSession.PlayerPitch = Math.Clamp(_playSession.PlayerPitch - 1.4 * dt, -1.1, 1.1);
            var forward = isFocused ? ((Keyboard.IsKeyDown(Key.W) ? 1 : 0) - (Keyboard.IsKeyDown(Key.S) ? 1 : 0)) : 0;
            var strafe = isFocused ? ((Keyboard.IsKeyDown(Key.D) ? 1 : 0) - (Keyboard.IsKeyDown(Key.A) ? 1 : 0)) : 0;
            var length = Math.Sqrt(forward * forward + strafe * strafe);
            if (length > 0)
            {
                var vx = (Math.Cos(_playSession.PlayerYaw) * forward - Math.Sin(_playSession.PlayerYaw) * strafe) / length * speed * dt;
                var vz = (Math.Sin(_playSession.PlayerYaw) * forward + Math.Cos(_playSession.PlayerYaw) * strafe) / length * speed * dt;
                var nextX = _playSession.PlayerX + vx;
                var nextZ = _playSession.PlayerZ + vz;
                if (_playSession.CanWalkTo(nextX, _playSession.PlayerZ)) _playSession.PlayerX = nextX;
                if (_playSession.CanWalkTo(_playSession.PlayerX, nextZ)) _playSession.PlayerZ = nextZ;
            }
        }
        _playSession.Update(dt);
        _scriptHost?.UpdateAll(dt, LogError);
        var pendingScriptMap = _scriptHost?.DrainPendingMap();
        if (!string.IsNullOrWhiteSpace(pendingScriptMap))
        {
            LoadPlayPortalMap(pendingScriptMap);
            return;
        }
        foreach (var entity in _map.Entities)
        {
            if (!_entityModels.TryGetValue(entity, out var model)) continue;
            if (_playSession.IsDestroyed(entity))
            {
                model.Visibility = Visibility.Collapsed;
                continue;
            }
            var hasOverride = _playSession.HasRuntimeTransformOverride(entity);
            var isPatrolling = _playSession.Enemies.TryGetValue(entity, out var st) && st.PatrolDistance > 0.05;
            if (hasOverride || isPatrolling)
            {
                var pos = _playSession.GetEntityPosition(entity);
                model.Transform = SceneRenderer.BuildEntityTransform(
                    entity,
                    model is SceneNodeGroupModel3D,
                    pos.X,
                    pos.Z,
                    _playSession.GetEntityHeight(entity),
                    _playSession.GetEntityRotationY(entity));
            }
        }
        UpdatePlayHud();
        UpdateGameCamera();
    }

    private void UpdateGameCamera()
    {
        var camera = SceneViewport.Camera;
        if (camera is null || _playSession is null) return;
        camera.Position = new Point3D(SceneMetrics.GridToWorld(_playSession.PlayerX), SceneMetrics.PlayerEyeHeight, SceneMetrics.GridToWorld(_playSession.PlayerZ));
        camera.UpDirection = new Vector3D(0, 1, 0);
        camera.LookDirection = new Vector3D(Math.Cos(_playSession.PlayerYaw) * Math.Cos(_playSession.PlayerPitch), Math.Sin(_playSession.PlayerPitch), Math.Sin(_playSession.PlayerYaw) * Math.Cos(_playSession.PlayerPitch));
        SceneViewport.InvalidateRender();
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

    private void AddModel(EntityDocument entity)
    {
        var root = Path.GetDirectoryName(_projectFile)!;
        var path = Path.GetFullPath(Path.Combine(root, entity.Model!.Replace('/', Path.DirectorySeparatorChar)));
        if (!File.Exists(path))
        {
            LogWarn($"Modelo no encontrado: '{entity.Model}' (entidad '{entity.Label}').");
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
            {
                scene = new Importer().Load(path) ?? throw new InvalidDataException("El importador no devolvió una escena.");
                _entityOwnedScenes[entity] = scene;
            }
            else if (_modelCache.TryGetValue(path, out var cachedScene))
            {
                scene = cachedScene;
            }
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
            LogError($"No se pudo cargar '{Path.GetFileName(path)}': {ex.Message}");
            AddFallbackEntity(entity);
        }
    }

    private void AddFallbackEntity(EntityDocument entity)
    {
        RemoveAndDisposeEntityModel(entity);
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

    private static Transform3DGroup EntityTransform(EntityDocument entity, bool importedModel) =>
        SceneRenderer.BuildEntityTransform(entity, importedModel);

    private void SelectToolMove_Click(object sender, RoutedEventArgs e) => TransformTool.SelectedIndex = 0;
    private void SelectToolRotate_Click(object sender, RoutedEventArgs e) => TransformTool.SelectedIndex = 1;
    private void SelectToolScale_Click(object sender, RoutedEventArgs e) => TransformTool.SelectedIndex = 2;
    private void SelectToolPaint_Click(object sender, RoutedEventArgs e) => TransformTool.SelectedIndex = 3;
    private void SelectToolErase_Click(object sender, RoutedEventArgs e) => TransformTool.SelectedIndex = 4;

    private void UpdateToolButtonHighlight()
    {
        if (ToolMoveBtn is null || TransformTool is null) return;
        var activeBg = new SolidColorBrush(MediaColor.FromRgb(37, 99, 235));
        var activeBorder = new SolidColorBrush(MediaColor.FromRgb(59, 130, 246));
        var inactiveBg = new SolidColorBrush(MediaColor.FromRgb(36, 43, 56));
        var inactiveBorder = new SolidColorBrush(MediaColor.FromRgb(63, 73, 92));
        var buttons = new[] { ToolMoveBtn, ToolRotateBtn, ToolScaleBtn, ToolPaintBtn, ToolEraseBtn };
        for (var i = 0; i < buttons.Length; i++)
        {
            var isActive = TransformTool.SelectedIndex == i;
            buttons[i].Background = isActive ? activeBg : inactiveBg;
            buttons[i].BorderBrush = isActive ? activeBorder : inactiveBorder;
        }
    }

    private void TransformTool_Changed(object sender, SelectionChangedEventArgs e)
    {
        UpdateToolButtonHighlight();
        UpdateGizmo();
    }

    private void SceneViewport_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateGizmo();

    private void UpdateGizmo()
    {
        if (GizmoLayer is null || EntityList is null || TransformTool is null) return;
        GizmoLayer.Children.Clear();
        if (_playing) return;

        // Draw subtle SPAWN marker label
        if (_map is not null && TryProjectWorldPoint(new Point3D(SceneMetrics.GridToWorld(_map.Spawn.X), 0.55, SceneMetrics.GridToWorld(_map.Spawn.Y)), out var spawnPt))
        {
            AddViewportLabel(spawnPt.X - 22, spawnPt.Y - 22, "SPAWN", Brushes.MediumSpringGreen);
        }

        // Highlight selected point light with a golden halo
        if (LightList?.SelectedItem is PointLightDocument selectedLight &&
            TryProjectWorldPoint(new Point3D(selectedLight.X, selectedLight.Y, selectedLight.Z), out var lightPt))
        {
            var halo = new Ellipse { Width = 28, Height = 28, Stroke = Brushes.Gold, StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 3, 2 }, Fill = Brushes.Transparent, IsHitTestVisible = false };
            Canvas.SetLeft(halo, lightPt.X - 14);
            Canvas.SetTop(halo, lightPt.Y - 14);
            GizmoLayer.Children.Add(halo);
        }

        if (TransformTool.SelectedIndex >= 3) return; // Painter modes hide entity gizmo
        if (EntityList.SelectedItem is not EntityDocument entity || !TryProjectEntity(entity, out var origin)) return;

        const double size = 42;
        if (TransformTool.SelectedIndex == 1)
        {
            var ring = new Ellipse { Width = size * 1.55, Height = size * 1.55, Stroke = Brushes.Gold, StrokeThickness = 2, Fill = Brushes.Transparent, Opacity = 0.95, IsHitTestVisible = false };
            Canvas.SetLeft(ring, origin.X - ring.Width / 2);
            Canvas.SetTop(ring, origin.Y - ring.Height / 2);
            GizmoLayer.Children.Add(ring);
            return;
        }
        var isScale = TransformTool.SelectedIndex == 2;
        var xEnd = new Point(origin.X + size, origin.Y);
        var yEnd = new Point(origin.X, origin.Y - size);
        var zEnd = new Point(origin.X - size * 0.62, origin.Y + size * 0.62);
        AddGizmoLine(origin, xEnd, Brushes.OrangeRed, 3);
        AddGizmoLine(origin, yEnd, Brushes.LimeGreen, 3);
        AddGizmoLine(origin, zEnd, Brushes.DodgerBlue, 3);
        AddGizmoHandle(origin, Brushes.White, 7, false);
        AddGizmoHandle(xEnd, Brushes.OrangeRed, 9, isScale);
        AddGizmoHandle(yEnd, Brushes.LimeGreen, 9, isScale);
        AddGizmoHandle(zEnd, Brushes.DodgerBlue, 9, isScale);
        AddViewportLabel(origin.X + 12, origin.Y + 12, entity.Label, Brushes.White);
    }

    private void AddViewportLabel(double x, double y, string text, Brush foreground)
    {
        var badge = new Border
        {
            Background = new SolidColorBrush(MediaColor.FromArgb(190, 20, 24, 33)),
            BorderBrush = new SolidColorBrush(MediaColor.FromArgb(170, 58, 69, 90)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(5, 1, 5, 1),
            IsHitTestVisible = false,
            Child = new TextBlock { Text = text, Foreground = foreground, FontSize = 10, FontWeight = FontWeights.SemiBold }
        };
        Canvas.SetLeft(badge, x);
        Canvas.SetTop(badge, y);
        GizmoLayer.Children.Add(badge);
    }

    private void AddGizmoLine(Point start, Point end, Brush brush, double width) =>
        GizmoLayer.Children.Add(new Line { X1 = start.X, Y1 = start.Y, X2 = end.X, Y2 = end.Y, Stroke = brush, StrokeThickness = width, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false });

    private void AddGizmoHandle(Point center, Brush brush, double size, bool square)
    {
        FrameworkElement handle = square
            ? new Rectangle { Width = size, Height = size, Fill = brush, Stroke = Brushes.Black, StrokeThickness = 1, IsHitTestVisible = false }
            : new Ellipse { Width = size, Height = size, Fill = brush, Stroke = Brushes.Black, StrokeThickness = 1, IsHitTestVisible = false };
        Canvas.SetLeft(handle, center.X - size / 2);
        Canvas.SetTop(handle, center.Y - size / 2);
        GizmoLayer.Children.Add(handle);
    }

    private bool TryProjectEntity(EntityDocument entity, out Point point) =>
        TryProjectWorldPoint(new Point3D(SceneMetrics.GridToWorld(entity.X), entity.ModelY + 0.75, SceneMetrics.GridToWorld(entity.Y)), out point);

    private bool TryProjectWorldPoint(Point3D worldPoint, out Point point)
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
        var relative = worldPoint - camera.Position;
        var depth = Vector3D.DotProduct(relative, look);
        if (depth <= 0.05) return false;
        var focal = SceneViewport.ActualHeight / (2 * Math.Tan(camera.FieldOfView * Math.PI / 360));
        point = new Point(SceneViewport.ActualWidth / 2 + Vector3D.DotProduct(relative, right) * focal / depth,
            SceneViewport.ActualHeight / 2 - Vector3D.DotProduct(relative, screenUp) * focal / depth);
        return point.X >= -55 && point.X <= SceneViewport.ActualWidth + 55 && point.Y >= -55 && point.Y <= SceneViewport.ActualHeight + 55;
    }

    private bool TryRaycastFloorGrid(Point screenPoint, out int row, out int col)
    {
        row = col = -1;
        if (_map is null || SceneViewport.Camera is not WpfPerspectiveCamera camera || SceneViewport.ActualWidth <= 0 || SceneViewport.ActualHeight <= 0) return false;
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

        var tanHalfFov = Math.Tan(camera.FieldOfView * Math.PI / 360);
        var aspect = SceneViewport.ActualWidth / SceneViewport.ActualHeight;
        var ndcX = (screenPoint.X / SceneViewport.ActualWidth * 2.0 - 1.0) * aspect * tanHalfFov;
        var ndcY = (1.0 - screenPoint.Y / SceneViewport.ActualHeight * 2.0) * tanHalfFov;
        var dir = look + right * ndcX + screenUp * ndcY;
        if (Math.Abs(dir.Y) < 1e-6) return false;

        var t = -camera.Position.Y / dir.Y;
        if (t <= 0) return false;

        var hit = camera.Position + dir * t;
        col = (int)Math.Floor(SceneMetrics.WorldToGrid(hit.X));
        row = (int)Math.Floor(SceneMetrics.WorldToGrid(hit.Z));
        return row >= 0 && row < _map.Grid.Count && col >= 0 && col < _map.Grid[row].Count;
    }

    private void SceneViewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_map is null) return;

        if (_playing)
        {
            if (e.ChangedButton == MouseButton.Right)
            {
                _playMouseLook = true;
                _lastLookMousePos = e.GetPosition(SceneViewport);
                Mouse.Capture(SceneViewport);
                e.Handled = true;
            }
            return;
        }

        if (e.ChangedButton != MouseButton.Left) return;
        var point = e.GetPosition(SceneViewport);

        // Blockout painter mode (3 = paint wall, 4 = erase wall)
        if (TransformTool.SelectedIndex == 3 || TransformTool.SelectedIndex == 4)
        {
            if (TryRaycastFloorGrid(point, out var row, out var col))
            {
                var newValue = TransformTool.SelectedIndex == 3 ? Math.Clamp(BrushTileBox.SelectedIndex + 1, 1, 5) : 0;
                if (_map.Grid[row][col] != newValue)
                {
                    RecordUndoSnapshot();
                    _map.Grid[row][col] = newValue;
                    RenderScene();
                    MarkDirty();
                    SetStatus($"Bloque [{col}, {row}] → {(newValue == 0 ? "suelo" : $"muro {newValue}")}");
                }
                e.Handled = true;
            }
            return;
        }

        if (EntityList.SelectedItem is EntityDocument selected && TryProjectEntity(selected, out var gizmo) && (point - gizmo).Length <= 62)
        {
            RecordUndoSnapshot();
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
        if (_playing)
        {
            if (_playMouseLook)
            {
                var current = e.GetPosition(SceneViewport);
                var dx = current.X - _lastLookMousePos.X;
                var dy = current.Y - _lastLookMousePos.Y;
                _lastLookMousePos = current;
                if (_playSession is not null)
                {
                    _playSession.PlayerYaw += dx * 0.0055;
                    _playSession.PlayerPitch = Math.Clamp(_playSession.PlayerPitch - dy * 0.0045, -1.1, 1.1);
                    UpdateGameCamera();
                }
            }
            return;
        }

        if (!_gizmoDragging || EntityList.SelectedItem is not EntityDocument entity)
        {
            UpdateGizmo();
            return;
        }
        var point = e.GetPosition(SceneViewport);
        var moveDx = point.X - _gizmoDragStart.X;
        var moveDy = point.Y - _gizmoDragStart.Y;
        switch (TransformTool.SelectedIndex)
        {
            case 1:
                entity.RotationY = _gizmoRotation + moveDx * 0.8;
                break;
            case 2:
                entity.ModelScale = Math.Clamp(_gizmoScale * Math.Exp(-moveDy * 0.01), 0.0001, 1000);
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
                    var center = new Point3D(SceneMetrics.GridToWorld(_gizmoEntityX), entity.ModelY + 0.75, SceneMetrics.GridToWorld(_gizmoEntityY));
                    var depth = Math.Max(0.1, Vector3D.DotProduct(center - camera.Position, look));
                    var worldPerPixel = 2 * depth * Math.Tan(camera.FieldOfView * Math.PI / 360) / SceneViewport.ActualHeight;
                    var delta = (right * moveDx - screenUp * moveDy) * worldPerPixel;
                    var nextX = _gizmoEntityX + SceneMetrics.WorldToGrid(delta.X);
                    var nextZ = _gizmoEntityY + SceneMetrics.WorldToGrid(delta.Z);
                    if (SnapToGridCheck?.IsChecked == true)
                    {
                        nextX = Math.Round(nextX * 2.0) / 2.0;
                        nextZ = Math.Round(nextZ * 2.0) / 2.0;
                    }
                    entity.X = nextX;
                    entity.Y = nextZ;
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
        if (_playing)
        {
            if (_playMouseLook && e.ChangedButton == MouseButton.Right)
            {
                _playMouseLook = false;
                Mouse.Capture(null);
            }
            return;
        }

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
        EntityModelY.Text = entity.ModelY.ToString("0.##", CultureInfo.InvariantCulture);
        EntityZ.Text = entity.Y.ToString("0.##", CultureInfo.InvariantCulture);
        EntityRotationY.Text = entity.RotationY.ToString("0.##", CultureInfo.InvariantCulture);
        EntityScale.Text = entity.ModelScale.ToString("0.####", CultureInfo.InvariantCulture);
        _updatingInspector = false;
    }

    private SurfaceMaterialDocument? GetSelectedSurfaceMaterial()
    {
        if (_map is null) return null;
        if (SurfaceTargetBox.SelectedIndex <= 0)
            return _map.FloorMaterial;
        var key = SurfaceTargetBox.SelectedIndex.ToString(CultureInfo.InvariantCulture);
        if (!_map.WallMaterials.TryGetValue(key, out var mat))
        {
            mat = new SurfaceMaterialDocument { Color = "#8995A3", Metallic = 0.22, Roughness = 0.78 };
            _map.WallMaterials[key] = mat;
        }
        return mat;
    }

    private void SurfaceTargetBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => SyncSurfaceMaterialFields();

    private void SyncSurfaceMaterialFields()
    {
        if (MatColorBox is null) return;
        var mat = GetSelectedSurfaceMaterial();
        _updatingInspector = true;
        if (mat is not null)
        {
            MatColorBox.Text = mat.Color;
            MatMetallicBox.Text = mat.Metallic.ToString("0.##", CultureInfo.InvariantCulture);
            MatRoughnessBox.Text = mat.Roughness.ToString("0.##", CultureInfo.InvariantCulture);
            MatUvXBox.Text = mat.UvScaleX.ToString("0.##", CultureInfo.InvariantCulture);
            MatUvYBox.Text = mat.UvScaleY.ToString("0.##", CultureInfo.InvariantCulture);
            MatAlbedoText.Text = string.IsNullOrWhiteSpace(mat.AlbedoMap) ? "Albedo: ninguno" : $"Albedo: {Path.GetFileName(mat.AlbedoMap)}";
            MatNormalText.Text = string.IsNullOrWhiteSpace(mat.NormalMap) ? "Normal: ninguno" : $"Normal: {Path.GetFileName(mat.NormalMap)}";
            MatRoughnessText.Text = string.IsNullOrWhiteSpace(mat.RoughnessMap) ? "Roughness: ninguno" : $"Roughness: {Path.GetFileName(mat.RoughnessMap)}";
        }
        _updatingInspector = false;
    }

    private void SurfaceMaterial_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingInspector) return;
        var mat = GetSelectedSurfaceMaterial();
        if (mat is null) return;
        if (!HexColorHelper.TryParseRgbHex(MatColorBox.Text, out var r, out var g, out var b))
        {
            SetStatus("Color de material inválido. Usá #RRGGBB.");
            return;
        }
        RecordUndoSnapshot();
        mat.Color = HexColorHelper.FormatRgbHex(r, g, b);
        if (double.TryParse(MatMetallicBox.Text, CultureInfo.InvariantCulture, out var met)) mat.Metallic = Math.Clamp(met, 0, 1);
        if (double.TryParse(MatRoughnessBox.Text, CultureInfo.InvariantCulture, out var rough)) mat.Roughness = Math.Clamp(rough, 0, 1);
        if (double.TryParse(MatUvXBox.Text, CultureInfo.InvariantCulture, out var uvx)) mat.UvScaleX = Math.Clamp(uvx, 0.05, 64);
        if (double.TryParse(MatUvYBox.Text, CultureInfo.InvariantCulture, out var uvy)) mat.UvScaleY = Math.Clamp(uvy, 0.05, 64);
        RenderScene();
        MarkDirty();
    }

    private void LoadAlbedo_Click(object sender, RoutedEventArgs e) => LoadSurfaceTexture("albedo");
    private void LoadNormal_Click(object sender, RoutedEventArgs e) => LoadSurfaceTexture("normal");
    private void LoadRoughness_Click(object sender, RoutedEventArgs e) => LoadSurfaceTexture("roughness");

    private void ClearAlbedo_Click(object sender, RoutedEventArgs e) => ClearSurfaceTexture("albedo");
    private void ClearNormal_Click(object sender, RoutedEventArgs e) => ClearSurfaceTexture("normal");
    private void ClearRoughness_Click(object sender, RoutedEventArgs e) => ClearSurfaceTexture("roughness");

    private void LoadSurfaceTexture(string slot)
    {
        if (_projectFile is null) { SetStatus("Abrí un proyecto antes de cargar texturas."); return; }
        var mat = GetSelectedSurfaceMaterial();
        if (mat is null) return;
        var dialog = new OpenFileDialog
        {
            Filter = "Texturas|*.png;*.jpg;*.jpeg;*.bmp|Todos los archivos|*.*",
            Title = $"Seleccionar textura ({slot})"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var projectRoot = Path.GetDirectoryName(_projectFile)!;
            var targetDir = Path.Combine(projectRoot, "assets", "textures");
            Directory.CreateDirectory(targetDir);
            var target = Path.Combine(targetDir, Path.GetFileName(dialog.FileName));
            File.Copy(dialog.FileName, target, true);
            var rel = Path.GetRelativePath(projectRoot, target).Replace('\\', '/');
            RecordUndoSnapshot();
            SetSurfaceSlot(mat, slot, rel);
            RefreshAssets();
            SyncSurfaceMaterialFields();
            RenderScene();
            MarkDirty();
            LogInfo($"Textura {slot} asignada: {rel}");
        }
        catch (Exception ex) { ShowError("No se pudo cargar la textura", ex); }
    }

    private void ClearSurfaceTexture(string slot)
    {
        var mat = GetSelectedSurfaceMaterial();
        if (mat is null) return;
        RecordUndoSnapshot();
        SetSurfaceSlot(mat, slot, null);
        SyncSurfaceMaterialFields();
        RenderScene();
        MarkDirty();
    }

    private static void SetSurfaceSlot(SurfaceMaterialDocument mat, string slot, string? relPath)
    {
        switch (slot)
        {
            case "albedo": mat.AlbedoMap = relPath; break;
            case "normal": mat.NormalMap = relPath; break;
            case "roughness": mat.RoughnessMap = relPath; break;
        }
    }

    private PBRMaterial BuildSurfaceMaterial(SurfaceMaterialDocument doc) =>
        SceneRenderer.BuildSurfaceMaterial(
            _projectFile is null ? null : Path.GetDirectoryName(_projectFile),
            doc,
            LogWarn);

    private static PBRMaterial Material(string hex, float diffuse = 0.85f, float metallic = 0.05f, bool emissive = false) =>
        SceneRenderer.CreateMaterial(hex, diffuse, metallic, emissive);

    private static MediaColor ScaleColor(MediaColor color, double intensity) =>
        SceneRenderer.ScaleColor(color, intensity);

    private static MediaColor ParseColor(string value) =>
        SceneRenderer.ParseColor(value);

    private void LoadAmbientAudio_Click(object sender, RoutedEventArgs e)
    {
        if (_map is null || _projectFile is null) return;
        var dialog = new OpenFileDialog
        {
            Filter = "Audio (*.wav;*.mp3;*.wma)|*.wav;*.mp3;*.wma|Todos los archivos|*.*",
            Title = "Seleccionar audio ambiente del mapa"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var root = Path.GetDirectoryName(_projectFile)!;
            var audioDir = Path.Combine(root, "assets", "audio");
            Directory.CreateDirectory(audioDir);
            var fileName = Path.GetFileName(dialog.FileName);
            var dest = Path.Combine(audioDir, fileName);
            if (!string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                File.Copy(dialog.FileName, dest, true);
            RecordUndoSnapshot();
            _map.AmbientAudio = $"assets/audio/{fileName}";
            AmbientAudioText.Text = _map.AmbientAudio;
            MarkDirty();
            LogInfo($"Audio ambiente asignado: {_map.AmbientAudio}");
        }
        catch (Exception ex)
        {
            LogError($"No se pudo cargar audio ambiente: {ex.Message}");
        }
    }

    private void ClearAmbientAudio_Click(object sender, RoutedEventArgs e)
    {
        if (_map is null) return;
        RecordUndoSnapshot();
        _map.AmbientAudio = null;
        AmbientAudioText.Text = "Audio: ninguno";
        MarkDirty();
    }

    private void SaveMap_Click(object sender, RoutedEventArgs e)
    {
        if (_map is null || _activeMapFile is null) return;
        try
        {
            ProjectFiles.SaveMap(_activeMapFile, _map);
            _dirty = false;
            SetStatus($"Guardado · {Path.GetFileName(_activeMapFile)}");
            LogInfo($"Mapa guardado: {Path.GetFileName(_activeMapFile)}");
        }
        catch (Exception ex) { ShowError("No se pudo guardar el mapa", ex); }
    }

    private void AddEntityByKind(string kind, string labelPrefix)
    {
        if (_map is null) return;
        RecordUndoSnapshot();
        var entity = new EntityDocument
        {
            Kind = kind,
            Label = $"{labelPrefix} {_map.Entities.Count + 1}",
            X = _map.Spawn.X + 1,
            Y = _map.Spawn.Y + 1
        };
        _map.Entities.Add(entity);
        RefreshEntities(entity);
        MarkDirty();
        LogInfo($"Entidad añadida: {entity.Label} ({kind})");
    }

    private void AddEntity_Click(object sender, RoutedEventArgs e) => AddEntityByKind("prop", "Prop");
    private void AddNpc_Click(object sender, RoutedEventArgs e) => AddEntityByKind("npc", "NPC");
    private void AddEnemy_Click(object sender, RoutedEventArgs e) => AddEntityByKind("enemy", "Enemigo");
    private void AddSwitch_Click(object sender, RoutedEventArgs e) => AddEntityByKind("switch", "Interruptor");
    private void AddItem_Click(object sender, RoutedEventArgs e) => AddEntityByKind("item", "Item");

    private void DuplicateEntity_Click(object sender, RoutedEventArgs e)
    {
        if (_map is null || EntityList.SelectedItem is not EntityDocument entity) return;
        RecordUndoSnapshot();
        var copy = entity.Clone();
        copy.X += 0.5;
        copy.Y += 0.5;
        _map.Entities.Add(copy);
        RefreshEntities(copy);
        MarkDirty();
        LogInfo($"Entidad duplicada: {copy.Label}");
    }

    private void DeleteEntity_Click(object sender, RoutedEventArgs e)
    {
        if (_map is null || EntityList.SelectedItem is not EntityDocument entity) return;
        RecordUndoSnapshot();
        _map.Entities.Remove(entity);
        RemoveAndDisposeEntityModel(entity);
        RefreshEntities(null);
        MarkDirty();
        LogInfo($"Entidad eliminada: {entity.Label}");
    }

    private void AddLight_Click(object sender, RoutedEventArgs e)
    {
        if (_map is null) return;
        if (_map.Lighting.PointLights.Count >= SceneMetrics.MaxPointLights)
        {
            SetStatus("Esta escena ya usa el máximo de siete luces puntuales.");
            LogWarn("Límite de 7 luces puntuales alcanzado.");
            return;
        }
        RecordUndoSnapshot();
        var rows = _map.Grid.Count;
        var columns = rows == 0 ? 0 : _map.Grid.Max(row => row.Count);
        _map.Lighting.PointLights.Add(new PointLightDocument { X = columns, Y = 2.2, Z = rows, Color = "#ffbd75", Range = 10, Intensity = 1.2 });
        LightList.ItemsSource = null;
        LightList.ItemsSource = _map.Lighting.PointLights;
        LightList.SelectedIndex = _map.Lighting.PointLights.Count - 1;
        RenderScene();
        MarkDirty();
        LogInfo("Luz puntual añadida.");
    }

    private void SyncSpawnFields()
    {
        if (_map is null || SpawnXBox is null) return;
        _updatingInspector = true;
        SpawnXBox.Text = _map.Spawn.X.ToString("0.##", CultureInfo.InvariantCulture);
        SpawnZBox.Text = _map.Spawn.Y.ToString("0.##", CultureInfo.InvariantCulture);
        SpawnAngleBox.Text = (_map.Spawn.Ang * 180.0 / Math.PI).ToString("0.#", CultureInfo.InvariantCulture);
        _updatingInspector = false;
    }

    private void SpawnProperty_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingInspector || _map is null) return;
        RecordUndoSnapshot();
        if (double.TryParse(SpawnXBox.Text, CultureInfo.InvariantCulture, out var sx)) _map.Spawn.X = sx;
        if (double.TryParse(SpawnZBox.Text, CultureInfo.InvariantCulture, out var sz)) _map.Spawn.Y = sz;
        if (double.TryParse(SpawnAngleBox.Text, CultureInfo.InvariantCulture, out var deg)) _map.Spawn.Ang = deg * Math.PI / 180.0;
        RenderScene();
        MarkDirty();
    }

    private void SyncLightingFields()
    {
        if (_map is null) return;
        _updatingInspector = true;
        BackgroundColorBox.Text = HexColorHelper.FormatRgbHex(
            (byte)Math.Clamp(_map.Atmosphere.ClearR, 0, 255),
            (byte)Math.Clamp(_map.Atmosphere.ClearG, 0, 255),
            (byte)Math.Clamp(_map.Atmosphere.ClearB, 0, 255));
        LightingModeBox.SelectedItem = LightingModeBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Content?.ToString(), _map.Lighting.Mode, StringComparison.OrdinalIgnoreCase))
            ?? LightingModeBox.Items.OfType<ComboBoxItem>().FirstOrDefault();
        SunColor.Text = _map.Lighting.Color;
        SunIntensity.Text = _map.Lighting.Intensity.ToString("0.##", CultureInfo.InvariantCulture);
        SunYaw.Text = _map.Lighting.Yaw.ToString("0.##", CultureInfo.InvariantCulture);
        SunElevation.Text = _map.Lighting.Elevation.ToString("0.##", CultureInfo.InvariantCulture);
        AmbientLevel.Text = _map.Lighting.Ambient.ToString("0.##", CultureInfo.InvariantCulture);
        LightMultiplier.Text = _map.Atmosphere.LightMul.ToString("0.##", CultureInfo.InvariantCulture);
        ShadowResolutionBox.Text = _map.Lighting.ShadowResolution.ToString(CultureInfo.InvariantCulture);
        DynamicShadows.IsChecked = _map.Lighting.Shadows;
        AmbientColorBox.Text = _map.Atmosphere.AmbientColor;
        FogEnabledCheck.IsChecked = _map.Atmosphere.FogEnabled;
        FogColorBox.Text = _map.Atmosphere.FogColor;
        FogStartBox.Text = _map.Atmosphere.FogStart.ToString("0.##", CultureInfo.InvariantCulture);
        FogEndBox.Text = _map.Atmosphere.FogEnd.ToString("0.##", CultureInfo.InvariantCulture);
        AmbientAudioText.Text = string.IsNullOrWhiteSpace(_map.AmbientAudio) ? "Audio: ninguno" : _map.AmbientAudio;
        _updatingInspector = false;
    }

    private void LightingProperty_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingInspector || _map is null) return;
        if (!HexColorHelper.TryParseRgbHex(SunColor.Text, out var r, out var g, out var b))
        {
            SetStatus("Color de sol inválido. Usá #RRGGBB como #fff1d0.");
            return;
        }
        if (HexColorHelper.TryParseRgbHex(BackgroundColorBox.Text, out var br, out var bg, out var bb))
        {
            _map.Atmosphere.ClearR = br;
            _map.Atmosphere.ClearG = bg;
            _map.Atmosphere.ClearB = bb;
        }
        RecordUndoSnapshot();
        if (LightingModeBox.SelectedItem is ComboBoxItem modeItem && modeItem.Content is string modeText)
            _map.Lighting.Mode = modeText;
        if (double.TryParse(SunIntensity.Text, CultureInfo.InvariantCulture, out var intensity)) _map.Lighting.Intensity = Math.Clamp(intensity, 0, 3);
        if (double.TryParse(SunYaw.Text, CultureInfo.InvariantCulture, out var yaw)) _map.Lighting.Yaw = yaw;
        if (double.TryParse(SunElevation.Text, CultureInfo.InvariantCulture, out var elevation)) _map.Lighting.Elevation = Math.Clamp(elevation, 0.08, 1.5);
        if (double.TryParse(AmbientLevel.Text, CultureInfo.InvariantCulture, out var ambient)) _map.Lighting.Ambient = Math.Clamp(ambient, 0.02, 1);
        if (double.TryParse(LightMultiplier.Text, CultureInfo.InvariantCulture, out var lightMul)) _map.Atmosphere.LightMul = Math.Clamp(lightMul, 0, 3);
        if (int.TryParse(ShadowResolutionBox.Text, CultureInfo.InvariantCulture, out var shadowRes)) _map.Lighting.ShadowResolution = Math.Clamp(shadowRes, 256, 4096);
        _map.Lighting.Color = HexColorHelper.FormatRgbHex(r, g, b);
        _map.Lighting.Shadows = DynamicShadows.IsChecked == true;
        if (HexColorHelper.TryParseRgbHex(AmbientColorBox.Text, out var ar, out var ag, out var ab))
            _map.Atmosphere.AmbientColor = HexColorHelper.FormatRgbHex(ar, ag, ab);
        _map.Atmosphere.FogEnabled = FogEnabledCheck.IsChecked == true;
        if (HexColorHelper.TryParseRgbHex(FogColorBox.Text, out var fr, out var fg, out var fb))
            _map.Atmosphere.FogColor = HexColorHelper.FormatRgbHex(fr, fg, fb);
        if (double.TryParse(FogStartBox.Text, CultureInfo.InvariantCulture, out var fstart))
            _map.Atmosphere.FogStart = Math.Clamp(fstart, 0, 500);
        if (double.TryParse(FogEndBox.Text, CultureInfo.InvariantCulture, out var fend))
            _map.Atmosphere.FogEnd = Math.Clamp(fend, 1, 1000);
        RenderScene();
        MarkDirty();
    }

    private void DeleteLight_Click(object sender, RoutedEventArgs e)
    {
        if (_map is null || LightList.SelectedItem is not PointLightDocument light) return;
        RecordUndoSnapshot();
        _map.Lighting.PointLights.Remove(light);
        LightList.ItemsSource = null;
        LightList.ItemsSource = _map.Lighting.PointLights;
        LightList.SelectedIndex = Math.Min(_map.Lighting.PointLights.Count - 1, 0);
        if (LightList.SelectedItem is not PointLightDocument)
        {
            _updatingInspector = true;
            LightX.Text = LightY.Text = LightZ.Text = LightRange.Text = LightIntensity.Text = LightColor.Text = "";
            _updatingInspector = false;
        }
        RenderScene();
        MarkDirty();
        LogInfo("Luz puntual eliminada.");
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
        if (_map is not null && !_playing) RenderScene();
        UpdateGizmo();
    }

    private void PointLightProperty_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingInspector || LightList.SelectedItem is not PointLightDocument light) return;
        if (!HexColorHelper.TryParseRgbHex(LightColor.Text, out var r, out var g, out var b))
        {
            SetStatus("Color inválido. Usá un hexadecimal RGB como #ffbd75.");
            return;
        }
        RecordUndoSnapshot();
        if (double.TryParse(LightX.Text, CultureInfo.InvariantCulture, out var x)) light.X = x;
        if (double.TryParse(LightY.Text, CultureInfo.InvariantCulture, out var y)) light.Y = y;
        if (double.TryParse(LightZ.Text, CultureInfo.InvariantCulture, out var z)) light.Z = z;
        if (double.TryParse(LightRange.Text, CultureInfo.InvariantCulture, out var range)) light.Range = Math.Clamp(range, 0.25, 100);
        if (double.TryParse(LightIntensity.Text, CultureInfo.InvariantCulture, out var intensity)) light.Intensity = Math.Clamp(intensity, 0, 3);
        light.Color = HexColorHelper.FormatRgbHex(r, g, b);
        LightList.Items.Refresh();
        RenderScene();
        MarkDirty();
    }

    private void ImportModel_Click(object sender, RoutedEventArgs e)
    {
        if (_projectFile is null || EntityList.SelectedItem is not EntityDocument entity)
        {
            SetStatus("Seleccioná una entidad antes de importar un modelo.");
            return;
        }
        var dialog = new OpenFileDialog { Filter = "Modelos 3D|*.obj;*.fbx;*.gltf;*.glb;*.dae;*.stl|Wavefront OBJ|*.obj|glTF|*.gltf;*.glb|Todos los archivos|*.*", Title = "Importar modelo a la entidad" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            RecordUndoSnapshot();
            var projectRoot = Path.GetDirectoryName(_projectFile)!;
            var targetDirectory = Path.Combine(projectRoot, "assets", "models");
            Directory.CreateDirectory(targetDirectory);
            var target = Path.Combine(targetDirectory, Path.GetFileName(dialog.FileName));
            File.Copy(dialog.FileName, target, true);
            var fullTarget = Path.GetFullPath(target);
            if (_modelCache.Remove(fullTarget, out var oldScene))
                DisposeIfPossible(oldScene);
            RemoveAndDisposeEntityModel(entity);
            CopyModelDependencies(dialog.FileName, targetDirectory);
            entity.Model = Path.GetRelativePath(projectRoot, target).Replace('\\', '/');
            EntityModelText.Text = entity.Model;
            RefreshAssets();
            RenderScene();
            if ((_modelCache.TryGetValue(fullTarget, out var importedScene) || _entityOwnedScenes.TryGetValue(entity, out importedScene)) &&
                TryComputeAutoScale(importedScene, 1.75, out var autoScale, out var rawHeight) &&
                (rawHeight > 5.0 || rawHeight < 0.1))
            {
                entity.ModelScale = autoScale;
                SyncSelectedEntityFields(entity);
                if (_entityModels.TryGetValue(entity, out var loadedModel))
                    loadedModel.Transform = EntityTransform(entity, loadedModel is SceneNodeGroupModel3D);
                LogInfo($"Modelo importado en escala ({rawHeight:0.##} u) → auto-ajustado a escala {autoScale:0.####}");
            }
            MarkDirty();
            SetStatus($"Modelo importado · {Path.GetFileName(target)}");
            LogInfo($"Modelo importado: {entity.Model}");
        }
        catch (Exception ex) { ShowError("No se pudo importar el modelo", ex); }
    }

    private void ClearModel_Click(object sender, RoutedEventArgs e)
    {
        if (EntityList.SelectedItem is not EntityDocument entity || string.IsNullOrWhiteSpace(entity.Model)) return;
        RecordUndoSnapshot();
        entity.Model = null;
        RemoveAndDisposeEntityModel(entity);
        EntityModelText.Text = "Sin modelo (bloque)";
        RenderScene();
        MarkDirty();
        SetStatus("Modelo quitado · la entidad vuelve a mostrarse como bloque.");
    }

    private void RefreshAssets_Click(object sender, RoutedEventArgs e) => RefreshAssets();

    private void RefreshAssets()
    {
        if (_projectFile is null)
        {
            ContentTree.Items.Clear();
            AssetList.Items.Clear();
            ContentPathText.Text = "Content";
            return;
        }
        var projectRoot = Path.GetDirectoryName(_projectFile)!;
        foreach (var std in new[] { "assets", "prefabs", "scripts", "maps" })
            Directory.CreateDirectory(Path.Combine(projectRoot, std));

        if (string.IsNullOrWhiteSpace(_currentContentFolder) || !Directory.Exists(_currentContentFolder))
            _currentContentFolder = projectRoot;

        _buildingContentTree = true;
        try
        {
            ContentTree.Items.Clear();
            var rootNode = BuildFolderTreeItem(projectRoot, "Content");
            rootNode.IsExpanded = true;
            ContentTree.Items.Add(rootNode);
        }
        finally { _buildingContentTree = false; }

        PopulateContentFolder(_currentContentFolder);
        RefreshScriptChoices();
    }

    private TreeViewItem BuildFolderTreeItem(string fullPath, string label)
    {
        var item = new TreeViewItem
        {
            Header = label,
            Tag = fullPath,
            Foreground = new SolidColorBrush(MediaColor.FromRgb(226, 232, 240)),
            IsExpanded = string.Equals(fullPath, _currentContentFolder, StringComparison.OrdinalIgnoreCase)
        };
        if (string.Equals(fullPath, _currentContentFolder, StringComparison.OrdinalIgnoreCase))
            item.IsSelected = true;

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(fullPath).OrderBy(Path.GetFileName))
            {
                var name = Path.GetFileName(dir);
                if (name.StartsWith('.') || name is "bin" or "obj") continue;
                item.Items.Add(BuildFolderTreeItem(dir, name));
            }
        }
        catch { /* ignore unreadable dirs */ }
        return item;
    }

    private void ContentTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_buildingContentTree) return;
        if (ContentTree.SelectedItem is TreeViewItem node && node.Tag is string folder && Directory.Exists(folder))
        {
            _currentContentFolder = folder;
            PopulateContentFolder(folder);
        }
    }

    private void PopulateContentFolder(string folder)
    {
        AssetList.Items.Clear();
        if (_projectFile is null || !Directory.Exists(folder)) return;
        var projectRoot = Path.GetDirectoryName(_projectFile)!;
        var relFolder = Path.GetRelativePath(projectRoot, folder).Replace('\\', '/');
        ContentPathText.Text = relFolder == "." ? "Content" : $"Content / {relFolder.Replace("/", " / ")}";

        foreach (var dir in Directory.EnumerateDirectories(folder).OrderBy(Path.GetFileName))
        {
            var name = Path.GetFileName(dir);
            if (name.StartsWith('.') || name is "bin" or "obj") continue;
            var rel = Path.GetRelativePath(projectRoot, dir).Replace('\\', '/');
            AssetList.Items.Add(new AssetEntry(rel, dir, name, "DIR", "Carpeta", "#334155", IsFolder: true));
        }

        foreach (var file in Directory.EnumerateFiles(folder).OrderBy(Path.GetFileName))
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (Path.GetFileName(file).Equals("project.json", StringComparison.OrdinalIgnoreCase)) continue;
            var rel = Path.GetRelativePath(projectRoot, file).Replace('\\', '/');
            var name = Path.GetFileNameWithoutExtension(file);
            var kb = new FileInfo(file).Length / 1024.0;
            var (badge, sub, color) = ext switch
            {
                ".hkobj" => ("PRE", "Prefab", "#7C3AED"),
                ".cs" => ("C#", "Script", "#0284C7"),
                ".fbx" or ".obj" or ".gltf" or ".glb" => ("3D", $"{kb:0.#} KB", "#2563EB"),
                ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tga" => ("TEX", $"{kb:0.#} KB", "#059669"),
                ".wav" or ".mp3" or ".wma" => ("SFX", $"{kb:0.#} KB", "#D97706"),
                ".json" => ("MAP", "Mapa", "#4F46E5"),
                _ => (ext.TrimStart('.').ToUpperInvariant(), $"{kb:0.#} KB", "#475569")
            };
            if (string.IsNullOrWhiteSpace(badge)) badge = "FILE";
            AssetList.Items.Add(new AssetEntry(rel, file, name, badge, sub, color, IsFolder: false));
        }
    }

    private void RefreshScriptChoices()
    {
        if (_projectFile is null) return;
        var projectRoot = Path.GetDirectoryName(_projectFile)!;
        var previous = _updatingInspector;
        _updatingInspector = true;
        try
        {
            var current = (EntityList.SelectedItem as EntityDocument)?.Script;
            EntityScriptBox.Items.Clear();
            EntityScriptBox.Items.Add("(ninguno)");
            foreach (var file in Directory.EnumerateFiles(projectRoot, "*.cs", SearchOption.AllDirectories).OrderBy(f => f))
            {
                var rel = Path.GetRelativePath(projectRoot, file).Replace('\\', '/');
                EntityScriptBox.Items.Add(rel);
            }
            SelectScriptItem(current);
        }
        finally { _updatingInspector = previous; }
    }

    private void SelectScriptItem(string? scriptPath)
    {
        if (string.IsNullOrWhiteSpace(scriptPath))
        {
            EntityScriptBox.SelectedIndex = 0;
            return;
        }
        var norm = scriptPath.Replace('\\', '/').Trim();
        var match = EntityScriptBox.Items.OfType<string>()
            .FirstOrDefault(s => string.Equals(s, norm, StringComparison.OrdinalIgnoreCase));
        if (match is not null) EntityScriptBox.SelectedItem = match;
        else EntityScriptBox.SelectedIndex = 0;
    }

    private void EditEntityScript_Click(object sender, RoutedEventArgs e)
    {
        if (_projectFile is null || EntityList.SelectedItem is not EntityDocument entity || string.IsNullOrWhiteSpace(entity.Script))
        {
            SetStatus("Asigná un script C# a la entidad antes de editarlo.");
            return;
        }
        var full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_projectFile)!, entity.Script.Replace('/', Path.DirectorySeparatorChar)));
        OpenExternalFile(full);
    }

    private void OpenExternalFile(string fullPath)
    {
        if (!File.Exists(fullPath)) { SetStatus("El archivo no existe."); return; }
        try { Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true }); }
        catch (Exception ex) { LogError($"No se pudo abrir '{Path.GetFileName(fullPath)}': {ex.Message}"); }
    }

    private void NewFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_projectFile is null) return;
        var baseDir = _currentContentFolder ?? Path.GetDirectoryName(_projectFile)!;
        var dlg = new InputDialog("Nueva carpeta", "Nombre de la carpeta:", "NuevaCarpeta") { Owner = this };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var dest = Path.Combine(baseDir, dlg.Value);
            Directory.CreateDirectory(dest);
            _currentContentFolder = dest;
            RefreshAssets();
            LogInfo($"Carpeta creada: {dlg.Value}");
        }
        catch (Exception ex) { ShowError("No se pudo crear la carpeta", ex); }
    }

    private void NewPrefab_Click(object sender, RoutedEventArgs e)
    {
        if (_projectFile is null) return;
        var projectRoot = Path.GetDirectoryName(_projectFile)!;
        var baseDir = _currentContentFolder ?? Path.Combine(projectRoot, "prefabs");
        if (string.Equals(baseDir, projectRoot, StringComparison.OrdinalIgnoreCase))
            baseDir = Path.Combine(projectRoot, "prefabs");
        Directory.CreateDirectory(baseDir);

        var sourceEntity = EntityList.SelectedItem as EntityDocument;
        var defaultName = sourceEntity is null ? "NuevoObjeto" : ScriptTemplate.SanitizeClassName(sourceEntity.Label);
        var prompt = sourceEntity is null
            ? "Nombre del objeto/prefab (.hkobj) a crear en esta carpeta:"
            : $"Guardar '{sourceEntity.Label}' como objeto/prefab reutilizable (.hkobj):";
        var dlg = new InputDialog("Nuevo Prefab", prompt, defaultName) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var clean = dlg.Value.EndsWith(".hkobj", StringComparison.OrdinalIgnoreCase) ? dlg.Value : dlg.Value + ".hkobj";
            var dest = Path.Combine(baseDir, clean);
            var templateEntity = sourceEntity is null
                ? new EntityDocument { Kind = "prop", Label = Path.GetFileNameWithoutExtension(clean) }
                : new EntityDocument
                {
                    Kind = sourceEntity.Kind,
                    Label = sourceEntity.Label,
                    Dialog = sourceEntity.Dialog,
                    Model = sourceEntity.Model,
                    ModelY = sourceEntity.ModelY,
                    ModelScale = sourceEntity.ModelScale,
                    RotationY = sourceEntity.RotationY,
                    TargetMap = sourceEntity.TargetMap,
                    PatrolDistance = sourceEntity.PatrolDistance,
                    PatrolSpeed = sourceEntity.PatrolSpeed,
                    Script = sourceEntity.Script
                };
            ProjectFiles.SavePrefab(dest, new PrefabDocument { Name = Path.GetFileNameWithoutExtension(clean), Entity = templateEntity });
            _currentContentFolder = baseDir;
            RefreshAssets();
            LogInfo($"Prefab creado: {clean}");
        }
        catch (Exception ex) { ShowError("No se pudo crear el prefab", ex); }
    }

    private void NewScript_Click(object sender, RoutedEventArgs e)
    {
        if (_projectFile is null) return;
        var projectRoot = Path.GetDirectoryName(_projectFile)!;
        var baseDir = _currentContentFolder ?? Path.Combine(projectRoot, "scripts");
        if (string.Equals(baseDir, projectRoot, StringComparison.OrdinalIgnoreCase))
            baseDir = Path.Combine(projectRoot, "scripts");
        Directory.CreateDirectory(baseDir);

        var dlg = new InputDialog("Nuevo Script C#", "Nombre de la clase / archivo (.cs):", "MiScript") { Owner = this };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var rawName = dlg.Value.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? dlg.Value[..^3] : dlg.Value;
            var className = ScriptTemplate.SanitizeClassName(rawName);
            var dest = Path.Combine(baseDir, className + ".cs");
            File.WriteAllText(dest, ScriptTemplate.CreateDefault(className));
            _currentContentFolder = baseDir;
            RefreshAssets();
            LogInfo($"Script C# creado: {className}.cs");
            OpenExternalFile(dest);
        }
        catch (Exception ex) { ShowError("No se pudo crear el script", ex); }
    }

    private void ImportToCurrentFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_projectFile is null) { SetStatus("Abrí un proyecto antes de importar archivos."); return; }
        var projectRoot = Path.GetDirectoryName(_projectFile)!;
        var targetDir = _currentContentFolder ?? Path.Combine(projectRoot, "assets");
        var dialog = new OpenFileDialog
        {
            Filter = "Recursos compatibles|*.fbx;*.obj;*.gltf;*.glb;*.png;*.jpg;*.jpeg;*.bmp;*.tga;*.wav;*.mp3;*.wma;*.cs;*.hkobj|Todos los archivos|*.*",
            Title = "Importar recurso al Content Browser"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var dest = Path.Combine(targetDir, Path.GetFileName(dialog.FileName));
            if (!string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                File.Copy(dialog.FileName, dest, true);
            RefreshAssets();
            LogInfo($"Importado: {Path.GetFileName(dest)}");
        }
        catch (Exception ex) { ShowError("No se pudo importar el recurso", ex); }
    }

    private void DeleteContentItem_Click(object sender, RoutedEventArgs e)
    {
        if (AssetList.SelectedItem is not AssetEntry asset) return;
        var confirm = MessageBox.Show(this, $"¿Eliminar '{asset.DisplayName}' del disco?", "Content Browser", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;
        try
        {
            if (asset.IsFolder) Directory.Delete(asset.FullPath, recursive: true);
            else File.Delete(asset.FullPath);
            RefreshAssets();
            LogInfo($"Eliminado: {asset.DisplayName}");
        }
        catch (Exception ex) { ShowError("No se pudo eliminar el elemento", ex); }
    }

    private void AssignAsset_Click(object sender, RoutedEventArgs e) => AssignSelectedAsset();

    private void AssetList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => AssignSelectedAsset();

    private void AssignSelectedAsset()
    {
        if (AssetList.SelectedItem is not AssetEntry asset) return;
        if (asset.IsFolder)
        {
            _currentContentFolder = asset.FullPath;
            PopulateContentFolder(asset.FullPath);
            return;
        }
        var ext = Path.GetExtension(asset.FullPath).ToLowerInvariant();
        if (ext == ".hkobj")
        {
            PlacePrefabInLevel(asset.FullPath);
            return;
        }
        if (ext == ".cs")
        {
            if (EntityList.SelectedItem is EntityDocument ent)
            {
                RecordUndoSnapshot();
                ent.Script = asset.RelativePath;
                SelectScriptItem(ent.Script);
                MarkDirty();
                LogInfo($"Script '{asset.DisplayName}' asignado a '{ent.Label}'.");
            }
            OpenExternalFile(asset.FullPath);
            return;
        }
        if (ext == ".json" && asset.RelativePath.StartsWith("maps/", StringComparison.OrdinalIgnoreCase))
        {
            var entry = MapList.Items.OfType<MapEntry>().FirstOrDefault(m => string.Equals(m.Path, asset.FullPath, StringComparison.OrdinalIgnoreCase));
            if (entry is not null) MapList.SelectedItem = entry;
            return;
        }
        if (ext is ".wav" or ".mp3" or ".wma")
        {
            if (_map is null) return;
            RecordUndoSnapshot();
            _map.AmbientAudio = asset.RelativePath;
            AmbientAudioText.Text = _map.AmbientAudio;
            MarkDirty();
            LogInfo($"Audio ambiente asignado: {asset.RelativePath}");
            return;
        }
        if (ImageExtensions.Contains(ext))
        {
            var mat = GetSelectedSurfaceMaterial();
            if (mat is null) return;
            RecordUndoSnapshot();
            mat.AlbedoMap = asset.RelativePath;
            SyncSurfaceMaterialFields();
            RenderScene();
            MarkDirty();
            LogInfo($"Textura Albedo asignada: {asset.RelativePath}");
            return;
        }
        if (!ModelExtensions.Contains(ext))
        {
            SetStatus("Tipo de recurso no asignable directamente.");
            return;
        }
        if (EntityList.SelectedItem is not EntityDocument entity)
        {
            if (_map is null) return;
            RecordUndoSnapshot();
            entity = new EntityDocument
            {
                Kind = "prop",
                Label = asset.DisplayName,
                X = _map.Spawn.X + 1.0,
                Y = _map.Spawn.Y,
                Model = asset.RelativePath,
                ModelScale = 1.0
            };
            _map.Entities.Add(entity);
            EntityList.ItemsSource = null;
            EntityList.ItemsSource = _map.Entities;
            EntityList.SelectedItem = entity;
            RenderScene();
            MarkDirty();
            LogInfo($"Entidad creada desde modelo: {asset.DisplayName}");
            return;
        }
        RecordUndoSnapshot();
        RemoveAndDisposeEntityModel(entity);
        entity.Model = asset.RelativePath;
        EntityModelText.Text = entity.Model;
        RenderScene();
        MarkDirty();
        LogInfo($"Modelo asignado a '{entity.Label}': {asset.RelativePath}");
    }

    private void PlacePrefabInLevel(string fullPath)
    {
        if (_map is null) return;
        try
        {
            var prefab = ProjectFiles.LoadPrefab(fullPath);
            RecordUndoSnapshot();
            var instance = prefab.Entity.Clone();
            instance.Label = prefab.Name;
            instance.X = Math.Round(_map.Spawn.X + 1.0, 2);
            instance.Y = Math.Round(_map.Spawn.Y, 2);
            _map.Entities.Add(instance);
            EntityList.ItemsSource = null;
            EntityList.ItemsSource = _map.Entities;
            EntityList.SelectedItem = instance;
            RenderScene();
            MarkDirty();
            LogInfo($"Prefab '{prefab.Name}' colocado en el nivel.");
        }
        catch (Exception ex) { ShowError("No se pudo colocar el prefab", ex); }
    }

    private void RebuildScriptPropertiesUi(EntityDocument? entity)
    {
        ScriptPropertiesPanel.Children.Clear();
        if (entity is null || string.IsNullOrWhiteSpace(entity.Script) || _projectFile is null) return;
        var full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_projectFile)!, entity.Script.Replace('/', Path.DirectorySeparatorChar)));
        var fields = ScriptFieldParser.ParseFile(full);
        if (fields.Count == 0)
        {
            ScriptPropertiesPanel.Children.Add(new TextBlock
            {
                Text = "Sin campos públicos editables.",
                FontSize = 10,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(120, 134, 155))
            });
            return;
        }

        foreach (var field in fields)
        {
            var currentVal = entity.ScriptProperties is not null && entity.ScriptProperties.TryGetValue(field.Name, out var saved)
                ? saved
                : field.DefaultValue;

            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            row.Children.Add(new TextBlock
            {
                Text = field.Name,
                Width = 115,
                FontSize = 10,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(180, 194, 214)),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = $"{field.TypeName} {field.Name}"
            });

            if (field.TypeName == "bool")
            {
                var cb = new CheckBox
                {
                    IsChecked = bool.TryParse(currentVal, out var b) && b,
                    VerticalAlignment = VerticalAlignment.Center
                };
                cb.Checked += (_, _) => SetScriptProperty(entity, field.Name, "true");
                cb.Unchecked += (_, _) => SetScriptProperty(entity, field.Name, "false");
                row.Children.Add(cb);
            }
            else
            {
                var tb = new TextBox
                {
                    Text = currentVal,
                    FontSize = 10,
                    Padding = new Thickness(4, 2, 4, 2)
                };
                tb.LostFocus += (_, _) => SetScriptProperty(entity, field.Name, tb.Text);
                row.Children.Add(tb);
            }
            ScriptPropertiesPanel.Children.Add(row);
        }
    }

    private void SetScriptProperty(EntityDocument entity, string name, string value)
    {
        entity.ScriptProperties ??= new Dictionary<string, string>(StringComparer.Ordinal);
        entity.ScriptProperties[name] = value;
        MarkDirty();
    }

    private void AssetList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        _assetDragStart = e.GetPosition(AssetList);

    private void AssetList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        var pos = e.GetPosition(AssetList);
        if (Math.Abs(pos.X - _assetDragStart.X) < 6 && Math.Abs(pos.Y - _assetDragStart.Y) < 6) return;
        if (AssetList.SelectedItem is not AssetEntry asset || asset.IsFolder) return;
        DragDrop.DoDragDrop(AssetList, new DataObject("HkAssetEntry", asset), DragDropEffects.Copy);
    }

    private void AssetDropTarget_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("HkAssetEntry"))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void Inspector_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData("HkAssetEntry") is not AssetEntry asset) return;
        if (EntityList.SelectedItem is not EntityDocument entity)
        {
            SetStatus("Seleccioná un GameObject antes de soltar un script o modelo.");
            return;
        }
        ApplyDroppedAssetToEntity(asset, entity);
        e.Handled = true;
    }

    private void EntityList_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData("HkAssetEntry") is not AssetEntry asset) return;
        var ext = Path.GetExtension(asset.FullPath).ToLowerInvariant();
        if (ext == ".hkobj")
        {
            PlacePrefabInLevel(asset.FullPath);
            e.Handled = true;
            return;
        }
        var target = FindEntityUnderDrop(e) ?? EntityList.SelectedItem as EntityDocument;
        if (target is not null)
        {
            EntityList.SelectedItem = target;
            ApplyDroppedAssetToEntity(asset, target);
        }
        e.Handled = true;
    }

    private void Viewport_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData("HkAssetEntry") is not AssetEntry asset || _map is null) return;
        var ext = Path.GetExtension(asset.FullPath).ToLowerInvariant();
        if (ext == ".hkobj")
        {
            PlacePrefabInLevel(asset.FullPath);
        }
        else if (ModelExtensions.Contains(ext))
        {
            RecordUndoSnapshot();
            var created = new EntityDocument
            {
                Kind = "prop",
                Label = asset.DisplayName,
                X = Math.Round(_map.Spawn.X + 1.0, 2),
                Y = Math.Round(_map.Spawn.Y, 2),
                Model = asset.RelativePath,
                ModelScale = 1.0
            };
            _map.Entities.Add(created);
            EntityList.ItemsSource = null;
            EntityList.ItemsSource = _map.Entities;
            EntityList.SelectedItem = created;
            RenderScene();
            MarkDirty();
            LogInfo($"GameObject creado al soltar modelo: {asset.DisplayName}");
        }
        else if (ext == ".cs" && EntityList.SelectedItem is EntityDocument sel)
        {
            ApplyDroppedAssetToEntity(asset, sel);
        }
        else if (ext is ".wav" or ".mp3" or ".wma")
        {
            RecordUndoSnapshot();
            _map.AmbientAudio = asset.RelativePath;
            AmbientAudioText.Text = _map.AmbientAudio;
            MarkDirty();
            LogInfo($"Audio ambiente asignado: {asset.RelativePath}");
        }
        e.Handled = true;
    }

    private EntityDocument? FindEntityUnderDrop(DragEventArgs e)
    {
        var element = e.OriginalSource as DependencyObject;
        while (element is not null)
        {
            if (element is ListBoxItem item && item.DataContext is EntityDocument ent)
                return ent;
            element = VisualTreeHelper.GetParent(element);
        }
        return null;
    }

    private void ApplyDroppedAssetToEntity(AssetEntry asset, EntityDocument entity)
    {
        var ext = Path.GetExtension(asset.FullPath).ToLowerInvariant();
        if (ext == ".cs")
        {
            RecordUndoSnapshot();
            entity.Script = asset.RelativePath;
            SelectScriptItem(entity.Script);
            RebuildScriptPropertiesUi(entity);
            MarkDirty();
            LogInfo($"Script '{asset.DisplayName}' añadido a '{entity.Label}'.");
        }
        else if (ModelExtensions.Contains(ext))
        {
            RecordUndoSnapshot();
            RemoveAndDisposeEntityModel(entity);
            entity.Model = asset.RelativePath;
            EntityModelText.Text = entity.Model;
            RenderScene();
            MarkDirty();
            LogInfo($"Modelo '{asset.DisplayName}' asignado a '{entity.Label}'.");
        }
        else if (ImageExtensions.Contains(ext))
        {
            var mat = GetSelectedSurfaceMaterial();
            if (mat is null) return;
            RecordUndoSnapshot();
            mat.AlbedoMap = asset.RelativePath;
            SyncSurfaceMaterialFields();
            RenderScene();
            MarkDirty();
            LogInfo($"Textura Albedo asignada: {asset.RelativePath}");
        }
    }

    private void ValidateScene_Click(object sender, RoutedEventArgs e)
    {
        if (_map is null) return;
        var projectRoot = _projectFile is null ? null : Path.GetDirectoryName(_projectFile);
        var issues = MapValidator.Validate(_map, projectRoot);
        BottomTabs.SelectedIndex = 1; // Switch to Consola tab
        if (issues.Count == 0)
        {
            LogInfo($"Validación OK: '{_map.Name}' no tiene errores ni advertencias.");
            SetStatus("Validación completada sin problemas.");
            return;
        }
        foreach (var issue in issues)
            _log.Write(issue.Level, issue.Message);
        SetStatus($"Validación completada: {issues.Count} observación(es) en Consola.");
    }

    private void ClearConsole_Click(object sender, RoutedEventArgs e) => _log.Clear();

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
        EntityEnabledCheck.IsChecked = entity?.Enabled ?? true;
        EntityLabel.Text = entity?.Label ?? "";
        EntityX.Text = entity?.X.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
        EntityModelY.Text = entity?.ModelY.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
        EntityZ.Text = entity?.Y.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
        EntityRotationY.Text = entity?.RotationY.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
        EntityScale.Text = entity?.ModelScale.ToString("0.####", CultureInfo.InvariantCulture) ?? "";
        EntityDialog.Text = entity?.Dialog ?? "";
        SelectScriptItem(entity?.Script);
        RebuildScriptPropertiesUi(entity);
        SelectTargetMapItem(entity?.TargetMap);
        EntityPatrolBox.Text = entity?.PatrolDistance.ToString("0.##", CultureInfo.InvariantCulture) ?? "0";
        EntityPatrolSpeedBox.Text = (entity?.PatrolSpeed ?? 1.5).ToString("0.##", CultureInfo.InvariantCulture);
        EntityModelText.Text = string.IsNullOrWhiteSpace(entity?.Model) ? "Sin modelo (bloque)" : entity.Model;
        EntityKind.SelectedItem = EntityKind.Items.OfType<ComboBoxItem>().FirstOrDefault(item => string.Equals(item.Content?.ToString(), entity?.Kind, StringComparison.OrdinalIgnoreCase));
        _updatingInspector = false;
        UpdateGizmo();
    }

    private void EntityProperty_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingInspector || EntityList.SelectedItem is not EntityDocument entity) return;
        if (sender == EntityEnabledCheck)
        {
            entity.Enabled = EntityEnabledCheck.IsChecked == true;
            RenderScene();
            MarkDirty();
            return;
        }
        if (sender == EntityLabel)
        {
            entity.Label = EntityLabel.Text;
            EntityList.Items.Refresh();
            MarkDirty();
            return;
        }
        if (sender == EntityDialog)
        {
            entity.Dialog = EntityDialog.Text;
            MarkDirty();
            return;
        }
        if (sender == EntityScriptBox)
        {
            var selectedScript = EntityScriptBox.SelectedItem as string;
            entity.Script = string.IsNullOrWhiteSpace(selectedScript) || selectedScript == "(ninguno)" ? null : selectedScript.Trim();
            RebuildScriptPropertiesUi(entity);
            MarkDirty();
            return;
        }
        if (sender == EntityTargetMapBox)
        {
            var selected = EntityTargetMapBox.SelectedItem as string;
            entity.TargetMap = string.IsNullOrWhiteSpace(selected) || selected == "(ninguno)" ? null : selected.Trim();
            RenderScene();
            MarkDirty();
            return;
        }
        RecordUndoSnapshot();
        if (sender == EntityKind && EntityKind.SelectedItem is ComboBoxItem item) entity.Kind = item.Content?.ToString() ?? "prop";
        EntityList.Items.Refresh();
        RenderScene();
        MarkDirty();
    }

    private void EntityPosition_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingInspector || EntityList.SelectedItem is not EntityDocument entity) return;
        RecordUndoSnapshot();
        if (double.TryParse(EntityX.Text, CultureInfo.InvariantCulture, out var x)) entity.X = x;
        if (double.TryParse(EntityModelY.Text, CultureInfo.InvariantCulture, out var modelY)) entity.ModelY = modelY;
        if (double.TryParse(EntityZ.Text, CultureInfo.InvariantCulture, out var z)) entity.Y = z;
        if (double.TryParse(EntityRotationY.Text, CultureInfo.InvariantCulture, out var rotY)) entity.RotationY = rotY;
        if (double.TryParse(EntityScale.Text, CultureInfo.InvariantCulture, out var scale)) entity.ModelScale = Math.Clamp(scale, 0.0001, 1000);
        if (double.TryParse(EntityPatrolBox.Text, CultureInfo.InvariantCulture, out var patrol)) entity.PatrolDistance = Math.Clamp(patrol, 0, 100);
        if (double.TryParse(EntityPatrolSpeedBox.Text, CultureInfo.InvariantCulture, out var patrolSpeed)) entity.PatrolSpeed = Math.Clamp(patrolSpeed, 0.1, 20);
        if (string.Equals(entity.Kind, "enemy", StringComparison.OrdinalIgnoreCase))
            RenderScene();
        else if (_entityModels.TryGetValue(entity, out var model))
            model.Transform = EntityTransform(entity, model is SceneNodeGroupModel3D);
        UpdateGizmo();
        SceneViewport.InvalidateRender();
        MarkDirty();
    }


    private void ScaleDown10_Click(object sender, RoutedEventArgs e) => MultiplySelectedScale(0.1);
    private void ScaleUp10_Click(object sender, RoutedEventArgs e) => MultiplySelectedScale(10.0);

    private void MultiplySelectedScale(double factor)
    {
        if (EntityList.SelectedItem is not EntityDocument entity) return;
        RecordUndoSnapshot();
        entity.ModelScale = Math.Clamp(entity.ModelScale * factor, 0.0001, 1000);
        SyncSelectedEntityFields(entity);
        if (_entityModels.TryGetValue(entity, out var model))
            model.Transform = EntityTransform(entity, model is SceneNodeGroupModel3D);
        UpdateGizmo();
        SceneViewport.InvalidateRender();
        MarkDirty();
    }

    private void AutoScaleModel_Click(object sender, RoutedEventArgs e)
    {
        if (EntityList.SelectedItem is not EntityDocument entity) return;
        if (string.IsNullOrWhiteSpace(entity.Model) || _projectFile is null)
        {
            SetStatus("La entidad no tiene un modelo 3D importado para ajustar.");
            return;
        }
        var root = Path.GetDirectoryName(_projectFile)!;
        var path = Path.GetFullPath(Path.Combine(root, entity.Model.Replace('/', Path.DirectorySeparatorChar)));
        if (!_modelCache.TryGetValue(path, out var scene) && !_entityOwnedScenes.TryGetValue(entity, out scene))
        {
            SetStatus("El modelo todavía no está cargado en caché.");
            return;
        }
        if (TryComputeAutoScale(scene, 1.75, out var autoScale, out var rawHeight))
        {
            RecordUndoSnapshot();
            entity.ModelScale = autoScale;
            SyncSelectedEntityFields(entity);
            if (_entityModels.TryGetValue(entity, out var model))
                model.Transform = EntityTransform(entity, model is SceneNodeGroupModel3D);
            UpdateGizmo();
            SceneViewport.InvalidateRender();
            MarkDirty();
            LogInfo($"Auto-escala aplicada a '{entity.Label}': alto original {rawHeight:0.##} → escala {autoScale:0.####}");
        }
        else
        {
            SetStatus("No se pudo calcular la altura del modelo.");
        }
    }

    private static bool TryComputeAutoScale(HelixToolkitScene scene, double targetHeightMeters, out double scale, out double rawHeight) =>
        SceneRenderer.TryComputeAutoScale(scene, targetHeightMeters, out scale, out rawHeight);

    private void FocusSelectedOrScene()
    {
        if (EntityList.SelectedItem is EntityDocument entity && SceneViewport.Camera is not null)
        {
            var center = new Point3D(SceneMetrics.GridToWorld(entity.X), entity.ModelY + 0.75, SceneMetrics.GridToWorld(entity.Y));
            var offset = new Vector3D(5.5, 4.2, 6.5);
            SceneViewport.Camera.Position = center + offset;
            SceneViewport.Camera.LookDirection = -offset;
            SceneViewport.InvalidateRender();
            UpdateGizmo();
            return;
        }
        FrameScene_Click(this, new RoutedEventArgs());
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
        SetStatus("Cambios sin guardar · Ctrl+S o Archivo → Guardar mapa");
    }

    private bool ConfirmDiscardChanges() =>
        !_dirty || MessageBox.Show(this, "Hay cambios sin guardar. ¿Descartarlos?", "Cambios sin guardar", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e) => e.Cancel = !ConfirmDiscardChanges();
    private void UpdateStatus() => SetStatus($"Mapa cargado · {_map?.Name}");
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();
    private void ShowError(string title, Exception ex)
    {
        LogError($"{title}: {ex.Message}");
        MessageBox.Show(this, ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private sealed record MapEntry(string Name, string Path) { public override string ToString() => Name; }
    private sealed record AssetEntry(
        string RelativePath,
        string FullPath,
        string DisplayName,
        string TypeBadge,
        string Subtitle,
        string BadgeBrush,
        bool IsFolder)
    {
        public override string ToString() => DisplayName;
    }
}
