using System.Reflection;
using March7thHoney.Data.Config;
using March7thHoney.Data.Config.Scene;
using March7thHoney.Data.Config.Task;
using March7thHoney.Database;
using March7thHoney.Enums.Mission;
using March7thHoney.Data.Excel;
using March7thHoney.Database.Player;
using March7thHoney.Enums.Scene;
using March7thHoney.Enums.Task;
using March7thHoney.GameServer.Game.LevelTasks;
using March7thHoney.GameServer.Game.Mission.FinishAction.Handler;
using March7thHoney.GameServer.Game.Player;
using March7thHoney.GameServer.Game.Scene;
using March7thHoney.GameServer.Game.Scene.Entity;

// Resource-free regression for mission level graphs that change prop state.
// The graph objects and the scene entity are built directly; no private resources, network or client are used.

var failures = new List<string>();
var checks = 0;
void Check(string name, bool pass)
{
    checks++;
    Console.WriteLine($"{(pass ? "PASS" : "FAIL")} {name}");
    if (!pass) failures.Add(name);
}

static DynamicFloat Constant(int value) => new()
{
    FixedValue = new FixedValueInfo<int> { Value = value }
};

var player = new PlayerInstance(new PlayerData { Uid = 910001 }) { Uid = 910001 };
var plane = new MazePlaneExcel { PlaneID = 998, StartFloorID = 9981 };
var scene = new SceneInstance(player, plane, 9981, 1);
typeof(PlayerInstance).GetProperty(nameof(PlayerInstance.SceneInstance))!.SetValue(player, scene);

var group = new GroupInfo { Id = 51, SaveType = SaveTypeEnum.Reset };
var propInfo = new PropInfo { ID = 300005, PropID = 300005 };
var excel = new MazePropExcel { ID = 300005 };
var prop = new EntityProp(scene, excel, group, propInfo)
{
    GroupId = 51,
    InstId = 300005,
    State = PropStateEnum.Closed
};
scene.Entities[1] = prop;

var task = new PropStateExecute
{
    Type = "RPG.GameCore.PropStateExecute",
    State = PropStateEnum.Open,
    TargetType = new TargetFetchAdvPropEx
    {
        Type = "RPG.GameCore.TargetFetchAdvPropEx",
        FetchType = TargetFetchAdvPropFetchTypeEnum.SinglePropByPropID,
        SinglePropID = new FetchAdvPropData
        {
            GroupID = Constant(51),
            ID = Constant(300005)
        }
    }
};

var levelTask = new LevelTask(player);
await levelTask.PropStateExecute(task, new March7thHoney.Data.Excel.SubMissionData(0));
Check("PropStateExecute applies the requested state to the resolved prop", prop.State == PropStateEnum.Open);

prop.State = PropStateEnum.Closed;
var missing = new PropStateExecute
{
    Type = "RPG.GameCore.PropStateExecute",
    State = PropStateEnum.Open,
    TargetType = new TargetFetchAdvPropEx
    {
        Type = "RPG.GameCore.TargetFetchAdvPropEx",
        FetchType = TargetFetchAdvPropFetchTypeEnum.SinglePropByPropID,
        SinglePropID = new FetchAdvPropData
        {
            GroupID = Constant(51),
            ID = Constant(999999)
        }
    }
};
await levelTask.PropStateExecute(missing, new March7thHoney.Data.Excel.SubMissionData(0));
Check("an unknown prop leaves the state unchanged", prop.State == PropStateEnum.Closed);

// A floor saved value is persisted state. Writing it from a finish action must flag the player dirty,
// matching the repair path that writes the same dictionary at login.
{
    var dirtyUids = (HashSet<int>)typeof(DatabaseHelper)
        .GetField("DirtyUids", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
    const int floor = 998201;
    dirtyUids.Clear();
    var p = new PlayerInstance(new PlayerData { Uid = 910002 }) { Uid = 910002 };
    typeof(PlayerInstance).GetProperty(nameof(PlayerInstance.SceneData))!.SetValue(p,
        new March7thHoney.Database.Scene.SceneData { Uid = p.Uid });

    var handler = new MissionHandlerSetFloorSavedValue();
    await handler.OnHandle([], ["998", floor.ToString(), "TestKey", "7"], p);
    Check("SetFloorSavedValue writes the value",
        p.SceneData!.FloorSavedData.TryGetValue(floor, out var saved) && saved.GetValueOrDefault("TestKey") == 7);
    Check("SetFloorSavedValue marks the player dirty", dirtyUids.Contains(p.Uid));
}

// Any mission-driven write to ScenePropData must flag the owning uid so the next flush persists it.
{
    var dirtyUids = (HashSet<int>)typeof(DatabaseHelper)
        .GetField("DirtyUids", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
    const int floor = 998303;
    dirtyUids.Clear();
    var p = new PlayerInstance(new PlayerData { Uid = 910003 }) { Uid = 910003 };
    typeof(PlayerInstance).GetProperty(nameof(PlayerInstance.SceneData))!.SetValue(p,
        new March7thHoney.Database.Scene.SceneData { Uid = p.Uid });

    p.SetScenePropData(floor, 51, 300005, PropStateEnum.Open);
    Check("SetScenePropData writes the prop state",
        p.SceneData!.ScenePropData.GetValueOrDefault(floor)
            ?.SelectMany(x => x.Value).FirstOrDefault(x => x.PropId == 300005)?.State == PropStateEnum.Open);
    Check("SetScenePropData marks the player dirty", dirtyUids.Contains(p.Uid));
}

Console.WriteLine($"Mission graph regression checks: {checks}, failures: {failures.Count}");
return failures.Count == 0 ? 0 : 1;
