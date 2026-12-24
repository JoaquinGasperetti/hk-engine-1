namespace HkEngine.Core;

public sealed record InteractionResult(
    bool Handled,
    string LogMessage,
    EntityDocument? CollectedItem = null,
    EntityDocument? ToggledSwitch = null,
    string? NextMap = null);

public sealed class EnemyRuntimeState
{
    public double OriginX { get; }
    public double OriginZ { get; }
    public double X { get; set; }
    public double Z { get; set; }
    public double Direction { get; set; } = 1.0;
    public double DirX { get; }
    public double DirZ { get; }
    public double PatrolDistance { get; }
    public double PatrolSpeed { get; }

    public EnemyRuntimeState(EntityDocument entity)
    {
        OriginX = entity.X;
        OriginZ = entity.Y;
        X = entity.X;
        Z = entity.Y;
        PatrolDistance = Math.Max(0, entity.PatrolDistance);
        PatrolSpeed = entity.PatrolSpeed > 0 ? Math.Clamp(entity.PatrolSpeed, 0.1, 20) : PlaySession.EnemyPatrolSpeed;
        var rad = entity.RotationY * Math.PI / 180.0;
        DirX = Math.Cos(rad);
        DirZ = Math.Sin(rad);
    }
}

public sealed class PlaySession
{
    private readonly MapDocument _map;
    private readonly HashSet<EntityDocument> _collectedItems = [];
    private readonly HashSet<EntityDocument> _activatedSwitches = [];
    private readonly Dictionary<EntityDocument, EnemyRuntimeState> _enemies = new();
    private readonly Dictionary<EntityDocument, (double X, double Z)> _scriptPositions = new();
    private readonly Dictionary<EntityDocument, double> _scriptHeights = new();
    private readonly Dictionary<EntityDocument, double> _scriptRotations = new();
    private readonly HashSet<EntityDocument> _destroyedEntities = [];
    private double _dialogTimer;

    public const double InteractRange = 1.65;
    public const double SolidEntityRadius = 0.36;
    public const double EnemyCatchRange = 0.78;
    public const double EnemyPatrolSpeed = 1.5;

    public double PlayerX { get; set; }
    public double PlayerZ { get; set; }
    public double PlayerYaw { get; set; }
    public double PlayerPitch { get; set; }

    public int TotalItems { get; }
    public int CollectedCount => _collectedItems.Count;
    public int TotalSwitches { get; }
    public int ActivatedCount => _activatedSwitches.Count;

    public bool IsPlayerCaught { get; private set; }
    public string CaughtByLabel { get; private set; } = "";

    public EntityDocument? NearbyEntity { get; private set; }
    public string ActiveDialogSpeaker { get; private set; } = "";
    public string ActiveDialogText { get; private set; } = "";
    public bool HasActiveDialog => _dialogTimer > 0 && !string.IsNullOrWhiteSpace(ActiveDialogText);

    public IReadOnlyDictionary<EntityDocument, EnemyRuntimeState> Enemies => _enemies;

    public PlaySession(MapDocument map)
    {
        _map = map;
        PlayerX = map.Spawn.X;
        PlayerZ = map.Spawn.Y;
        PlayerYaw = map.Spawn.Ang;
        PlayerPitch = 0;
        TotalItems = map.Entities.Count(e => IsKind(e, "item"));
        TotalSwitches = map.Entities.Count(e => IsKind(e, "switch"));

        foreach (var entity in map.Entities)
        {
            if (entity.Enabled && IsKind(entity, "enemy"))
                _enemies[entity] = new EnemyRuntimeState(entity);
        }
    }

    public bool IsCollected(EntityDocument entity) => _collectedItems.Contains(entity);
    public bool IsSwitchActivated(EntityDocument entity) => _activatedSwitches.Contains(entity);

    public (double X, double Z) GetEntityPosition(EntityDocument entity)
    {
        if (_scriptPositions.TryGetValue(entity, out var sp)) return sp;
        return _enemies.TryGetValue(entity, out var state) ? (state.X, state.Z) : (entity.X, entity.Y);
    }

    public void SetEntityPosition(EntityDocument entity, double x, double z)
    {
        _scriptPositions[entity] = (x, z);
        if (_enemies.TryGetValue(entity, out var state)) { state.X = x; state.Z = z; }
    }

    public double GetEntityHeight(EntityDocument entity) =>
        _scriptHeights.TryGetValue(entity, out var y) ? y : entity.ModelY;

    public void SetEntityHeight(EntityDocument entity, double y) => _scriptHeights[entity] = y;

    public double GetEntityRotationY(EntityDocument entity) =>
        _scriptRotations.TryGetValue(entity, out var r) ? r : entity.RotationY;

    public void SetEntityRotationY(EntityDocument entity, double rotY) => _scriptRotations[entity] = rotY;

    public bool IsDestroyed(EntityDocument entity) => _destroyedEntities.Contains(entity);

    public void DestroyEntity(EntityDocument entity)
    {
        _destroyedEntities.Add(entity);
        _collectedItems.Add(entity);
    }

    public bool HasRuntimeTransformOverride(EntityDocument entity) =>
        _scriptPositions.ContainsKey(entity) || _scriptHeights.ContainsKey(entity) || _scriptRotations.ContainsKey(entity);

    public void Update(double dt)
    {
        if (_dialogTimer > 0)
        {
            _dialogTimer = Math.Max(0, _dialogTimer - dt);
            if (_dialogTimer == 0 && !IsPlayerCaught)
            {
                ActiveDialogSpeaker = "";
                ActiveDialogText = "";
            }
        }

        UpdateEnemies(dt);
        NearbyEntity = FindClosestInteractable();
    }

    private void UpdateEnemies(double dt)
    {
        if (IsPlayerCaught) return;

        var catchDistSq = EnemyCatchRange * EnemyCatchRange;
        foreach (var (entity, state) in _enemies)
        {
            if (state.PatrolDistance > 0.05)
            {
                var step = state.PatrolSpeed * dt * state.Direction;
                var nextX = state.X + state.DirX * step;
                var nextZ = state.Z + state.DirZ * step;
                var distFromOrigin = Math.Sqrt(
                    (nextX - state.OriginX) * (nextX - state.OriginX) +
                    (nextZ - state.OriginZ) * (nextZ - state.OriginZ));

                if (distFromOrigin > state.PatrolDistance || !GridCollision.CanWalk(_map, nextX, nextZ, 0.25))
                    state.Direction = -state.Direction;
                else
                {
                    state.X = nextX;
                    state.Z = nextZ;
                }
            }

            var dx = PlayerX - state.X;
            var dz = PlayerZ - state.Z;
            if (dx * dx + dz * dz <= catchDistSq)
            {
                IsPlayerCaught = true;
                CaughtByLabel = entity.Label;
                ShowDialog("¡DETECTADO!", $"Te alcanzó {entity.Label}. Reiniciá el nivel o volvé al editor.", 10.0);
                return;
            }
        }
    }

    public bool CanWalkTo(double x, double z, double playerRadius = SceneMetrics.DefaultPlayerRadius)
    {
        if (!GridCollision.CanWalk(_map, x, z, playerRadius)) return false;

        var minDist = playerRadius + SolidEntityRadius;
        var minDistSq = minDist * minDist;

        foreach (var entity in _map.Entities)
        {
            if (!entity.Enabled || _collectedItems.Contains(entity) || _destroyedEntities.Contains(entity)) continue;
            if (IsKind(entity, "item")) continue;
            if (IsKind(entity, "enemy")) continue; // Enemy collision triggers detection

            var pos = GetEntityPosition(entity);
            var dx = x - pos.X;
            var dz = z - pos.Z;
            if (dx * dx + dz * dz < minDistSq)
                return false;
        }
        return true;
    }

    public string? GetInteractionPrompt()
    {
        if (NearbyEntity is null) return null;
        if (!string.IsNullOrWhiteSpace(NearbyEntity.TargetMap))
            return $"[E] Ir a {NearbyEntity.TargetMap} ({NearbyEntity.Label})";

        return NearbyEntity.Kind.ToLowerInvariant() switch
        {
            "item" => $"[E] Recoger {NearbyEntity.Label}",
            "switch" => _activatedSwitches.Contains(NearbyEntity)
                ? $"[E] Desactivar {NearbyEntity.Label}"
                : $"[E] Activar {NearbyEntity.Label}",
            "npc" => $"[E] Hablar con {NearbyEntity.Label}",
            _ => (!string.IsNullOrWhiteSpace(NearbyEntity.Dialog) || !string.IsNullOrWhiteSpace(NearbyEntity.Script)) ? $"[E] Examinar {NearbyEntity.Label}" : null
        };
    }

    public InteractionResult TryInteract()
    {
        var target = FindClosestInteractable();
        if (target is null)
        {
            if (HasActiveDialog && !IsPlayerCaught)
            {
                _dialogTimer = 0;
                ActiveDialogSpeaker = "";
                ActiveDialogText = "";
                return new InteractionResult(true, "Diálogo cerrado.");
            }
            return new InteractionResult(false, "");
        }

        if (!string.IsNullOrWhiteSpace(target.TargetMap))
        {
            return new InteractionResult(
                true,
                $"Cambiando de mapa: {target.TargetMap}",
                NextMap: target.TargetMap.Trim());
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
            if (!entity.Enabled || _collectedItems.Contains(entity) || _destroyedEntities.Contains(entity)) continue;
            var isInteractable = IsKind(entity, "item")
                || IsKind(entity, "switch")
                || IsKind(entity, "npc")
                || !string.IsNullOrWhiteSpace(entity.TargetMap)
                || !string.IsNullOrWhiteSpace(entity.Script)
                || !string.IsNullOrWhiteSpace(entity.Dialog);
            if (!isInteractable) continue;

            var pos = GetEntityPosition(entity);
            var dx = pos.X - PlayerX;
            var dz = pos.Z - PlayerZ;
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
