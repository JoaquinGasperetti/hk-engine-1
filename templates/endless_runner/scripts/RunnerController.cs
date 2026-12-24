using System;
using HkEngine.Core;

public class RunnerController : HkScript
{
    public bool Activo = true;
    public double Velocidad = 3.8;
    public double LimiteX = 35.5;
    public double RespawnX = 2.0;
    public double RespawnZ = 3.5;

    public override void OnStart(ScriptContext ctx)
    {
        ctx.Log($"Auto-runner iniciado (velocidad {Velocidad:0.#}). Esquivá con A/D.");
    }

    public override void OnUpdate(ScriptContext ctx, double dt)
    {
        if (!Activo) return;
        var nextX = ctx.PlayerX + Velocidad * dt;
        if (nextX >= LimiteX)
        {
            ctx.ShowDialog("¡META!", "Completaste la pista. ¡A toda velocidad!");
            ctx.TeleportPlayer(RespawnX, RespawnZ);
            return;
        }
        if (ctx.Session.CanWalkTo(nextX, ctx.PlayerZ))
        {
            ctx.TeleportPlayer(nextX, ctx.PlayerZ);
        }
    }

    public override void OnInteract(ScriptContext ctx)
    {
        Activo = !Activo;
        ctx.ShowDialog("RUNNER", Activo ? "Auto-avance ACTIVADO" : "Auto-avance PAUSADO");
    }
}
