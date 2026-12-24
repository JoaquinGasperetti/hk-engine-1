namespace HkEngine.Core;

public sealed class ScriptContext
{
    private readonly Action<string> _log;
    private readonly Action<string> _requestMap;

    public EntityDocument Entity { get; }
    public MapDocument Map { get; }
    public PlaySession Session { get; }

    public double PlayerX => Session.PlayerX;
    public double PlayerZ => Session.PlayerZ;

    public double X
    {
        get => Session.GetEntityPosition(Entity).X;
        set => Session.SetEntityPosition(Entity, value, Z);
    }

    public double Z
    {
        get => Session.GetEntityPosition(Entity).Z;
        set => Session.SetEntityPosition(Entity, X, value);
    }

    public double Y
    {
        get => Session.GetEntityHeight(Entity);
        set => Session.SetEntityHeight(Entity, value);
    }

    public double RotationY
    {
        get => Session.GetEntityRotationY(Entity);
        set => Session.SetEntityRotationY(Entity, value);
    }

    public ScriptContext(EntityDocument entity, MapDocument map, PlaySession session, Action<string> log, Action<string> requestMap)
    {
        Entity = entity;
        Map = map;
        Session = session;
        _log = log;
        _requestMap = requestMap;
    }

    public void Log(string message) => _log($"[SCRIPT:{Entity.Label}] {message}");

    public void ShowDialog(string speaker, string text, double durationSeconds = 3.5) =>
        Session.ShowDialog(speaker, text, durationSeconds);

    public void TeleportPlayer(double x, double z)
    {
        Session.PlayerX = x;
        Session.PlayerZ = z;
    }

    public void LoadMap(string mapName)
    {
        if (!string.IsNullOrWhiteSpace(mapName))
            _requestMap(mapName.Trim());
    }

    public void DestroySelf() => Session.DestroyEntity(Entity);
}

[AttributeUsage(AttributeTargets.Field)]
public sealed class SerializeFieldAttribute : Attribute { }

public abstract class HkScript
{
    public virtual void OnStart(ScriptContext ctx) { }
    public virtual void OnUpdate(ScriptContext ctx, double dt) { }
    public virtual void OnInteract(ScriptContext ctx) { }
}

public static class ScriptTemplate
{
    public static string SanitizeClassName(string rawName)
    {
        var chars = rawName.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray();
        var clean = new string(chars);
        if (string.IsNullOrEmpty(clean)) return "NuevoScript";
        if (char.IsDigit(clean[0])) clean = "_" + clean;
        return clean;
    }

    public static string CreateDefault(string className) =>
$$"""
using System;
using HkEngine.Core;

public class {{SanitizeClassName(className)}} : HkScript
{
    public double VelocidadRotacion = 45.0;
    public string Mensaje = "¡Hola desde HkScript!";
    private double _tiempo;

    public override void OnStart(ScriptContext ctx)
    {
        ctx.Log("Script iniciado.");
    }

    public override void OnUpdate(ScriptContext ctx, double dt)
    {
        _tiempo += dt;
        // Ejemplo: rotar suavemente el objeto
        ctx.RotationY += VelocidadRotacion * dt;
    }

    public override void OnInteract(ScriptContext ctx)
    {
        ctx.ShowDialog(ctx.Entity.Label, $"{Mensaje} ({_tiempo:0.#}s)");
    }
}
""";
}
