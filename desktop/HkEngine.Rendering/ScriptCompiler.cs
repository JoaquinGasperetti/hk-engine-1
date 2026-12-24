using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using HkEngine.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace HkEngine.Rendering;

public sealed record ScriptCompileResult(bool Success, List<string> Errors, ScriptHost? Host);

public sealed class ScriptHost : IDisposable
{
    private readonly AssemblyLoadContext _loadContext;
    private readonly Dictionary<EntityDocument, (HkScript Script, ScriptContext Context)> _instances;
    private string? _pendingMap;

    internal ScriptHost(
        AssemblyLoadContext loadContext,
        Dictionary<EntityDocument, (HkScript Script, ScriptContext Context)> instances)
    {
        _loadContext = loadContext;
        _instances = instances;
    }

    public int Count => _instances.Count;

    internal void RequestMap(string mapName) => _pendingMap = mapName;

    public string? DrainPendingMap()
    {
        var map = _pendingMap;
        _pendingMap = null;
        return map;
    }

    public void StartAll(Action<string> logError)
    {
        foreach (var (entity, pair) in _instances)
        {
            try { pair.Script.OnStart(pair.Context); }
            catch (Exception ex) { logError($"[SCRIPT:{entity.Label}] Error en OnStart: {ex.Message}"); }
        }
    }

    public void UpdateAll(double dt, Action<string> logError)
    {
        foreach (var (entity, pair) in _instances)
        {
            if (pair.Context.Session.IsDestroyed(entity)) continue;
            try { pair.Script.OnUpdate(pair.Context, dt); }
            catch (Exception ex) { logError($"[SCRIPT:{entity.Label}] Error en OnUpdate: {ex.Message}"); }
        }
    }

    public bool TryInteract(EntityDocument entity, Action<string> logError)
    {
        if (!_instances.TryGetValue(entity, out var pair)) return false;
        try
        {
            pair.Script.OnInteract(pair.Context);
            return true;
        }
        catch (Exception ex)
        {
            logError($"[SCRIPT:{entity.Label}] Error en OnInteract: {ex.Message}");
            return false;
        }
    }

    public bool HasScript(EntityDocument entity) => _instances.ContainsKey(entity);

    public void Dispose()
    {
        _instances.Clear();
        _loadContext.Unload();
    }
}

public static class ScriptCompiler
{
    public static ScriptCompileResult CompileForMap(
        string? projectRoot,
        MapDocument map,
        PlaySession session,
        Action<string> log)
    {
        if (string.IsNullOrWhiteSpace(projectRoot))
            return new ScriptCompileResult(true, [], null);

        var scriptedEntities = map.Entities
            .Where(e => e.Enabled && !string.IsNullOrWhiteSpace(e.Script))
            .ToList();
        if (scriptedEntities.Count == 0)
            return new ScriptCompileResult(true, [], null);

        var errors = new List<string>();
        var filesToCompile = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entity in scriptedEntities)
        {
            var rel = entity.Script!.Replace('/', Path.DirectorySeparatorChar);
            var fullPath = Path.GetFullPath(Path.Combine(projectRoot, rel));
            if (!File.Exists(fullPath))
            {
                errors.Add($"No se encontró el script '{entity.Script}' de '{entity.Label}'.");
                continue;
            }
            if (!filesToCompile.ContainsKey(fullPath))
                filesToCompile[fullPath] = File.ReadAllText(fullPath);
        }

        if (filesToCompile.Count == 0)
            return new ScriptCompileResult(false, errors, null);

        var syntaxTrees = filesToCompile
            .Select(kv => CSharpSyntaxTree.ParseText(kv.Value, path: kv.Key))
            .ToList();

        var references = CollectMetadataReferences();
        var compilation = CSharpCompilation.Create(
            assemblyName: $"HkUserScripts_{Guid.NewGuid():N}",
            syntaxTrees: syntaxTrees,
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var ms = new MemoryStream();
        var emitResult = compilation.Emit(ms);
        if (!emitResult.Success)
        {
            foreach (var diag in emitResult.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
            {
                var line = diag.Location.GetLineSpan().StartLinePosition.Line + 1;
                var file = Path.GetFileName(diag.Location.SourceTree?.FilePath ?? "script.cs");
                errors.Add($"{file}:{line} → {diag.GetMessage()}");
            }
            return new ScriptCompileResult(false, errors, null);
        }

        ms.Position = 0;
        var loadContext = new AssemblyLoadContext($"HkScripts_{Guid.NewGuid():N}", isCollectible: true);
        var assembly = loadContext.LoadFromStream(ms);
        var scriptTypes = assembly.GetExportedTypes()
            .Where(t => !t.IsAbstract && typeof(HkScript).IsAssignableFrom(t))
            .ToList();

        var instances = new Dictionary<EntityDocument, (HkScript, ScriptContext)>();
        var host = new ScriptHost(loadContext, instances);

        foreach (var entity in scriptedEntities)
        {
            if (string.IsNullOrWhiteSpace(entity.Script)) continue;
            var baseName = Path.GetFileNameWithoutExtension(entity.Script);
            var match = scriptTypes.FirstOrDefault(t => string.Equals(t.Name, baseName, StringComparison.OrdinalIgnoreCase))
                ?? scriptTypes.FirstOrDefault();
            if (match is null)
            {
                errors.Add($"'{entity.Script}' no contiene ninguna clase pública que herede de HkScript.");
                continue;
            }
            try
            {
                if (Activator.CreateInstance(match) is HkScript instance)
                {
                    ApplyScriptProperties(instance, entity.ScriptProperties);
                    var ctx = new ScriptContext(entity, map, session, log, host.RequestMap);
                    instances[entity] = (instance, ctx);
                }
            }
            catch (Exception ex)
            {
                errors.Add($"No se pudo instanciar '{match.Name}' para '{entity.Label}': {ex.Message}");
            }
        }

        return new ScriptCompileResult(errors.Count == 0, errors, host);
    }

    private static List<MetadataReference> CollectMetadataReferences()
    {
        var refs = new Dictionary<string, MetadataReference>(StringComparer.OrdinalIgnoreCase);
        var trusted = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        if (!string.IsNullOrWhiteSpace(trusted))
        {
            foreach (var path in trusted.Split(Path.PathSeparator))
            {
                if (File.Exists(path) && !refs.ContainsKey(path))
                    refs[path] = MetadataReference.CreateFromFile(path);
            }
        }

        foreach (var asm in new[] { typeof(object).Assembly, typeof(Enumerable).Assembly, typeof(HkScript).Assembly })
        {
            if (!string.IsNullOrWhiteSpace(asm.Location) && File.Exists(asm.Location) && !refs.ContainsKey(asm.Location))
                refs[asm.Location] = MetadataReference.CreateFromFile(asm.Location);
        }

        return refs.Values.ToList();
    }

    private static void ApplyScriptProperties(object instance, Dictionary<string, string>? props)
    {
        if (props is null || props.Count == 0) return;
        var type = instance.GetType();
        foreach (var (name, raw) in props)
        {
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (field is null) continue;
            try
            {
                object? converted = field.FieldType switch
                {
                    var t when t == typeof(int) => int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var iv) ? iv : null,
                    var t when t == typeof(float) => float.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var fv) ? fv : null,
                    var t when t == typeof(double) => double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var dv) ? dv : null,
                    var t when t == typeof(bool) => bool.TryParse(raw, out var bv) ? bv : null,
                    var t when t == typeof(string) => raw,
                    _ => null
                };
                if (converted is not null) field.SetValue(instance, converted);
            }
            catch { /* ignore bad inspector override */ }
        }
    }
}
