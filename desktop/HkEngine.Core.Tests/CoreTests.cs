using HkEngine.Core;
using Xunit;

namespace HkEngine.Core.Tests;

public sealed class CoreTests
{
    private static MapDocument CreateTestMap()
    {
        var grid = Enumerable.Range(0, 8)
            .Select(r => Enumerable.Range(0, 8)
                .Select(c => r == 0 || c == 0 || r == 7 || c == 7 ? 1 : 0)
                .ToList())
            .ToList();
        return new MapDocument
        {
            Name = "Test Map",
            Grid = grid,
            Spawn = new SpawnDocument { X = 2.5, Y = 2.5 }
        };
    }

    [Theory]
    [InlineData("#ffbd75", true, 255, 189, 117)]
    [InlineData("00FF00", true, 0, 255, 0)]
    [InlineData("#fff", false, 255, 220, 175)]
    [InlineData("#zzzzzz", false, 255, 220, 175)]
    public void HexColorHelper_ParsesCorrectly(string input, bool expectedOk, byte er, byte eg, byte eb)
    {
        var ok = HexColorHelper.TryParseRgbHex(input, out var r, out var g, out var b);
        Assert.Equal(expectedOk, ok);
        if (expectedOk)
        {
            Assert.Equal((er, eg, eb), (r, g, b));
            Assert.Equal($"#{er:X2}{eg:X2}{eb:X2}", HexColorHelper.FormatRgbHex(r, g, b));
        }
    }

    [Fact]
    public void GridCollision_BlocksWallsAndAllowsFloor()
    {
        var map = CreateTestMap();
        Assert.True(GridCollision.CanWalk(map, 2.5, 2.5));
        Assert.False(GridCollision.CanWalk(map, 0.5, 0.5));
        Assert.False(GridCollision.CanWalk(map, 1.1, 2.5, 0.25)); // wall border
    }

    [Fact]
    public void UndoHistory_UndoesAndRedoesSnapshots()
    {
        var history = new UndoHistory(maxDepth: 5);
        history.Record("s1");
        history.Record("s2");
        Assert.True(history.CanUndo);
        Assert.False(history.CanRedo);

        var prev = history.Undo("s3");
        Assert.Equal("s2", prev);
        Assert.True(history.CanRedo);

        var next = history.Redo("s2");
        Assert.Equal("s3", next);
    }

    [Fact]
    public void PlaySession_CollectsItemAndTogglesSwitch()
    {
        var map = CreateTestMap();
        var item = new EntityDocument { Kind = "item", Label = "Key", X = 2.8, Y = 2.5 };
        var sw = new EntityDocument { Kind = "switch", Label = "Gate", X = 3.2, Y = 2.5, Dialog = "Opened" };
        map.Entities.Add(item);
        map.Entities.Add(sw);

        var session = new PlaySession(map);
        Assert.Equal(1, session.TotalItems);
        Assert.Equal(1, session.TotalSwitches);

        var r1 = session.TryInteract();
        Assert.True(r1.Handled);
        Assert.Equal(item, r1.CollectedItem);
        Assert.Equal(1, session.CollectedCount);

        var r2 = session.TryInteract();
        Assert.True(r2.Handled);
        Assert.Equal(sw, r2.ToggledSwitch);
        Assert.Equal(1, session.ActivatedCount);
    }

    [Fact]
    public void PlaySession_PortalReturnsTargetMap()
    {
        var map = CreateTestMap();
        map.Entities.Add(new EntityDocument { Kind = "switch", Label = "Exit Door", X = 2.9, Y = 2.5, TargetMap = "level_02" });
        var session = new PlaySession(map);

        var result = session.TryInteract();
        Assert.True(result.Handled);
        Assert.Equal("level_02", result.NextMap);
    }

    [Fact]
    public void PlaySession_EnemyPatrolsAndDetectsPlayer()
    {
        var map = CreateTestMap();
        var enemy = new EntityDocument { Kind = "enemy", Label = "Guard", X = 4.5, Y = 2.5, RotationY = 180, PatrolDistance = 3.0 };
        map.Entities.Add(enemy);
        var session = new PlaySession(map);

        for (var i = 0; i < 120 && !session.IsPlayerCaught; i++)
            session.Update(0.05);

        Assert.True(session.IsPlayerCaught);
        Assert.Equal("Guard", session.CaughtByLabel);
    }

    [Fact]
    public void MapValidator_DetectsSpawnInsideWall()
    {
        var map = CreateTestMap();
        map.Spawn.X = 0.5;
        map.Spawn.Y = 0.5;
        var issues = MapValidator.Validate(map, null);
        Assert.Contains(issues, i => i.Message.Contains("Spawn", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void EnemyPatrol_UsesCustomSpeed()
    {
        var map = new MapDocument
        {
            Grid =
            [
                [1, 1, 1, 1, 1, 1, 1],
                [1, 0, 0, 0, 0, 0, 1],
                [1, 1, 1, 1, 1, 1, 1]
            ],
            Spawn = new SpawnDocument { X = 1.5, Y = 1.5 },
            Entities =
            [
                new EntityDocument { Kind = "enemy", Label = "FastGuard", X = 3.5, Y = 1.5, RotationY = 0, PatrolDistance = 2.0, PatrolSpeed = 4.0 }
            ]
        };
        var session = new PlaySession(map);
        session.Update(0.25);
        var pos = session.GetEntityPosition(map.Entities[0]);
        Assert.True(pos.X > 4.4, $"Expected custom speed patrol to move > 4.4, got {pos.X}");
    }

    [Fact]
    public void MapSerialization_PreservesUvScaleAndAtmosphereFog()
    {
        var map = new MapDocument
        {
            FloorMaterial = new SurfaceMaterialDocument { Color = "#556677", UvScaleX = 4.0, UvScaleY = 2.5 },
            Atmosphere = new AtmosphereDocument
            {
                AmbientColor = "#AABBCC",
                FogEnabled = true,
                FogColor = "#112233",
                FogStart = 6.0,
                FogEnd = 28.0
            }
        };
        var roundtrip = ProjectFiles.DeserializeMap(ProjectFiles.SerializeMap(map));
        Assert.Equal(4.0, roundtrip.FloorMaterial.UvScaleX);
        Assert.Equal(2.5, roundtrip.FloorMaterial.UvScaleY);
        Assert.True(roundtrip.Atmosphere.FogEnabled);
        Assert.Equal("#112233", roundtrip.Atmosphere.FogColor);
        Assert.Equal("#AABBCC", roundtrip.Atmosphere.AmbientColor);
        Assert.Equal(6.0, roundtrip.Atmosphere.FogStart);
        Assert.Equal(28.0, roundtrip.Atmosphere.FogEnd);
    }

    [Fact]
    public void Prefab_RoundTripPreservesEntityAndScript()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"hk_prefab_{Guid.NewGuid():N}.hkobj");
        try
        {
            var prefab = new PrefabDocument
            {
                Name = "Torreta",
                Entity = new EntityDocument { Kind = "enemy", Label = "Torreta", Script = "scripts/Torreta.cs", PatrolDistance = 3.0, PatrolSpeed = 2.2 }
            };
            ProjectFiles.SavePrefab(tmp, prefab);
            var loaded = ProjectFiles.LoadPrefab(tmp);
            Assert.Equal("Torreta", loaded.Name);
            Assert.Equal("scripts/Torreta.cs", loaded.Entity.Script);
            Assert.Equal(2.2, loaded.Entity.PatrolSpeed);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void ScriptTemplate_GeneratesValidClass()
    {
        var code = ScriptTemplate.CreateDefault("Mi Puerta 2!");
        Assert.Contains("public class MiPuerta2 : HkScript", code);
        Assert.Contains("OnStart", code);
        Assert.Contains("OnUpdate", code);
        Assert.Contains("OnInteract", code);
    }

    [Fact]
    public void ScriptFieldParser_ExtractsPublicAndSerializeField()
    {
        var src = """
public class Guard : HkScript
{
    public double Velocidad = 4.5;
    public int Vida = 100;
    public bool Patrulla = true;
    public string Saludo = "Hola";
    [SerializeField] private float Rango = 6.2f;
}
""";
        var fields = ScriptFieldParser.ParseFields(src);
        Assert.Equal(5, fields.Count);
        Assert.Contains(fields, f => f.Name == "Velocidad" && f.TypeName == "double" && f.DefaultValue == "4.5");
        Assert.Contains(fields, f => f.Name == "Rango" && f.TypeName == "float" && f.DefaultValue == "6.2");
    }
}
