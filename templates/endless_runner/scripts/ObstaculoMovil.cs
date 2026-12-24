using System;
using HkEngine.Core;

public class ObstaculoMovil : HkScript
{
    public double Amplitud = 1.65;
    public double Velocidad = 2.2;
    public double RangoChoque = 0.65;
    public double RespawnX = 2.0;
    public double RespawnZ = 3.5;

    private double _origenZ;
    private double _tiempo;

    public override void OnStart(ScriptContext ctx)
    {
        _origenZ = ctx.Z;
    }

    public override void OnUpdate(ScriptContext ctx, double dt)
    {
        _tiempo += dt;
        ctx.Z = _origenZ + Math.Sin(_tiempo * Velocidad) * Amplitud;
        ctx.RotationY += 60.0 * dt;

        var dx = ctx.PlayerX - ctx.X;
        var dz = ctx.PlayerZ - ctx.Z;
        if (dx * dx + dz * dz <= RangoChoque * RangoChoque)
        {
            ctx.ShowDialog("¡IMPACTO!", $"Chocaste con {ctx.Entity.Label}. Reintentando...");
            ctx.TeleportPlayer(RespawnX, RespawnZ);
        }
    }

    public override void OnInteract(ScriptContext ctx)
    {
        ctx.ShowDialog(ctx.Entity.Label, "¡Obstáculo móvil! Esquivalo para seguir.");
    }
}
