using System;
using HkEngine.Core;

public class MonedaGiratoria : HkScript
{
    public double VelocidadGiro = 150.0;
    public double AlturaBase = 0.35;
    public double AmplitudFlotacion = 0.22;
    public double RangoRecoger = 0.85;

    private double _tiempo;

    public override void OnUpdate(ScriptContext ctx, double dt)
    {
        _tiempo += dt;
        ctx.RotationY += VelocidadGiro * dt;
        ctx.Y = AlturaBase + Math.Sin(_tiempo * 3.5) * AmplitudFlotacion;

        var dx = ctx.PlayerX - ctx.X;
        var dz = ctx.PlayerZ - ctx.Z;
        if (dx * dx + dz * dz <= RangoRecoger * RangoRecoger)
        {
            ctx.Log("¡Moneda recogida!");
            ctx.ShowDialog("MONEDA", $"+100 puntos ({ctx.Entity.Label})", 1.6);
            ctx.DestroySelf();
        }
    }

    public override void OnInteract(ScriptContext ctx)
    {
        ctx.DestroySelf();
    }
}
