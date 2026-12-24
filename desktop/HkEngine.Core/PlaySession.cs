namespace HkEngine.Core;

public sealed record InteractionResult(bool Handled, string LogMessage, EntityDocument? CollectedItem = null, EntityDocument? ToggledSwitch = null);

public sealed class PlaySession
{
    private readonly MapDocument _map;
    private readonly HashSet<EntityDocument> _collectedItems = [];
    private readonly HashSet<EntityDocument> _activatedSwitches = [];
    private double _dialogTimer;

    public const double InteractRange = 1.65;
    public const double SolidEntityRadius = 0.36;

    public double PlayerX { get; set; }
    public double PlayerZ { get; set; }
    public double PlayerYaw { get; set; }
    public double PlayerPitch { get; set; }

    public int TotalItems { get; }
    public int CollectedCount => _collectedItems.Count;
    public int TotalSwitches { get; }
    public int ActivatedCount => _activatedSwitches.Count;

    public EntityDocument? NearbyEntity { get; private set; }
    public string ActiveDialogSpeaker { get; private set; } = "";
    public string ActiveDialogText { get; private set; } = "";
    public bool HasActiveDialog => _dialogTimer > 0 && !string.IsNullOrWhiteSpace(ActiveDialogText);

    public PlaySession(MapDocument map)
    {
        _map = map;
        PlayerX = map.Spawn.X;
        PlayerZ = map.Spawn.Y;
        PlayerYaw = map.Spawn.Ang;
        PlayerPitch = 0;
        TotalItems = map.Entities.Count(e => IsKind(e, "item"));
        TotalSwitches = map.Entities.Count(e => IsKind(e, "switch"));
    }

    public bool IsCollected(EntityDocument entity) => _collectedItems.Contains(entity);
    public bool IsSwitchActivated(EntityDocument entity) => _activatedSwitches.Contains(entity);

    public void Update(double dt)
    {
        if (_dialogTimer > 0)
        {
            _dialogTimer = Math.Max(0, _dialogTimer - dt);
            if (_dialogTimer == 0)
            {
                ActiveDialogSpeaker = "";
                ActiveDialogText = "";
            }
        }
        NearbyEntity = FindClosestInteractable();
    }

    public bool CanWalkTo(double x, double z, double playerRadius = SceneMetrics.DefaultPlayerRadius)
    {
        if (!GridCollision.CanWalk(_map, x, z, playerRadius)) return false;

        var minDist = playerRadius + SolidEntityRadius;
        var minDistSq = minDist * minDist;

        foreach (var entity in _map.Entities)
        {
            if (_collectedItems.Contains(entity)) continue;
            if (IsKind(entity, "item")) continue; // Items are walk-through/pickupable

            var dx = x - entity.X;
            var dz = z - entity.Y;
            if (dx * dx + dz * dz < minDistSq)
                return false;
        }
        return true;
    }

    public string? GetInteractionPrompt()
    {
        if (NearbyEntity is null) return null;
        return NearbyEntity.Kind.ToLowerInvariant() switch
        {
            "item" => $"[E] Recoger {NearbyEntity.Label}",
            "switch" => _activatedSwitches.Contains(NearbyEntity)
                ? $"[E] Desactivar {NearbyEntity.Label}"
                : $"[E] Activar {NearbyEntity.Label}",
            "npc" => $"[E] Hablar con {NearbyEntity.Label}",
            _ => string.IsNullOrWhiteSpace(NearbyEntity.Dialog) ? null : $"[E] Examinar {NearbyEntity.Label}"
        };
    }

    public InteractionResult TryInteract()
    {
        var target = FindClosestInteractable();
        if (target is null)
        {
            if (HasActiveDialog)
            {
                _dialogTimer = 0;
                ActiveDialogSpeaker = "";
                ActiveDialogText = "";
                return new InteractionResult(true, "Diálogo cerrado.");
            }
            return new InteractionResult(false, "");
        }

        var kind = target.Kind.ToLowerInvariant();
        if (kind == "item")
        {
            _collectedItems.Add(target);
            ShowDialog("ITEM RECOGIDO", $"{target.Label} ({CollectedCount}/{TotalItems})", 3.2);
            NearbyEntity = FindClosestInteractable();
            return new InteractionResult(true, $"Recogido: {target.Label} ({CollectedCount}/{TotalItems})", CollectedItem: target);
        }

        if (kind == "switch")
        {
            var activated = !_activatedSwitches.Contains(target);
            if (activated) _activatedSwitches.Add(target);
            else _activatedSwitches.Remove(target);

            var msg = string.IsNullOrWhiteSpace(target.Dialog)
                ? (activated ? "Interruptor activado." : "Interruptor desactivado.")
                : target.Dialog;
            ShowDialog(target.Label, msg, 4.0);
            return new InteractionResult(true, $"{target.Label}: {(activated ? "ACTIVADO" : "DESACTIVADO")}", ToggledSwitch: target);
        }

        if (kind == "npc" || !string.IsNullOrWhiteSpace(target.Dialog))
        {
            var msg = string.IsNullOrWhiteSpace(target.Dialog) ? "..." : target.Dialog;
            ShowDialog(target.Label, msg, 5.5);
            return new InteractionResult(true, $"Hablando con {target.Label}: {msg}");
        }

        return new InteractionResult(false, "");
    }

    public void ShowDialog(string speaker, string text, double durationSeconds = 4.5)
    {
        ActiveDialogSpeaker = speaker;
        ActiveDialogText = text;
        _dialogTimer = Math.Max(0.5, durationSeconds);
    }

    private EntityDocument? FindClosestInteractable()
    {
        EntityDocument? best = null;
        var bestDistSq = InteractRange * InteractRange;

        foreach (var entity in _map.Entities)
        {
            if (_collectedItems.Contains(entity)) continue;
            var isInteractable = IsKind(entity, "item")
                || IsKind(entity, "switch")
                || IsKind(entity, "npc")
                || !string.IsNullOrWhiteSpace(entity.Dialog);
            if (!isInteractable) continue;

            var dx = entity.X - PlayerX;
            var dz = entity.Y - PlayerZ;
            var distSq = dx * dx + dz * dz;
            if (distSq <= bestDistSq)
            {
                bestDistSq = distSq;
                best = entity;
            }
        }
        return best;
    }

    private static bool IsKind(EntityDocument entity, string kind) =>
        string.Equals(entity.Kind, kind, StringComparison.OrdinalIgnoreCase);
}
