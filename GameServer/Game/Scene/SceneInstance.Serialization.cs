using March7thHoney.Data;
using March7thHoney.Data.Config.Scene;
using March7thHoney.Data.Excel;
using March7thHoney.Database.Avatar;
using March7thHoney.Enums.Avatar;
using March7thHoney.Enums.Mission;
using March7thHoney.Enums.Scene;
using March7thHoney.GameServer.Game.Activity.FlyingSaucer;
using March7thHoney.GameServer.Game.Activity.Loaders;
using March7thHoney.GameServer.Game.Battle;
using March7thHoney.GameServer.Game.Mission;
using March7thHoney.GameServer.Game.Player;
using March7thHoney.GameServer.Game.Player.Components;
using March7thHoney.GameServer.Game.Scene.Component;
using March7thHoney.GameServer.Game.Scene.Entity;
using March7thHoney.GameServer.Server.Packet.Send.Scene;
using March7thHoney.Proto;
using March7thHoney.Util;

namespace March7thHoney.GameServer.Game.Scene;

public partial class SceneInstance
{
    #region Serialization

    private const int InheritWorldId = 999;

    public int ResolveWorldId()
    {
        var worldId = Excel.WorldID;
        // Trial planes use the 999 "inherit" world; the official client receives the world the trial was
        // entered from instead.
        if (worldId == InheritWorldId && Excel.PlaneType == PlaneTypeEnum.TrialActivity &&
            Player.ActivityManager?.Data.TrialActivityData.ReturnEntryId is { } returnEntryId and not 0 &&
            GameData.MapEntranceData.TryGetValue(returnEntryId, out var entrance) &&
            GameData.MazePlaneData.TryGetValue(entrance.PlaneID, out var returnPlane) &&
            returnPlane.WorldID != InheritWorldId)
            worldId = returnPlane.WorldID;

        if (worldId != 100) return worldId;
        return Player.SceneData is { TrainWorldId: > 0 } data ? data.TrainWorldId : GameConstants.LAST_TRAIN_WORLD_ID;
    }

    public int ResolveDimensionId()
    {
        if (EntityLoader is StoryLineEntityLoader loader && loader.DimensionId != 0)
            return loader.DimensionId;

        return ResolveDimensionId(FloorInfo, EntryId, Groups);
    }

    public static int ResolveDimensionId(FloorInfo? floorInfo, int entryId = 0, IEnumerable<int>? preferredGroupIds = null)
    {
        if (floorInfo == null)
            return 0;

        HashSet<int> candidateGroupIds = [];
        if (entryId != 0
            && GameData.MapEntranceData.TryGetValue(entryId, out var entrance)
            && entrance.FloorID == floorInfo.FloorID)
            candidateGroupIds.Add(entrance.StartGroupID);

        if (floorInfo.StartGroupID != 0)
            candidateGroupIds.Add(floorInfo.StartGroupID);

        if (preferredGroupIds != null)
            foreach (var groupId in preferredGroupIds.Where(groupId => groupId != 0))
                candidateGroupIds.Add(groupId);

        foreach (var groupId in candidateGroupIds)
        {
            var dimension = floorInfo.DimensionList.FirstOrDefault(info => info.GroupIDList.Contains(groupId));
            if (dimension != null)
                return dimension.ID;
        }

        return floorInfo.DimensionList.FirstOrDefault(info => info.ID != 0)?.ID
               ?? floorInfo.DimensionList.FirstOrDefault()?.ID
               ?? 0;
    }

    // The client does not apply the floor saved-value defaults from the resources by itself: a value that is not sent
    // is 0, and the level graph then takes the wrong branch.
    private static IEnumerable<(string Name, int DefaultValue)> ResolveFloorSavedValueDefaults(FloorInfo? floorInfo,
        int dimensionId)
    {
        var dimension = floorInfo?.DimensionList.Find(x => x.ID == dimensionId);
        if (dimension != null)
            return dimension.SavedValues.Select(x => (x.Name, x.DefaultValue));

        return (floorInfo?.FloorSavedValue ?? []).Select(x => (x.Name, x.DefaultValue));
    }

    private static bool ExposesActivityEntries(MazePlaneExcel plane, int floorId) =>
        plane.PlaneType is PlaneTypeEnum.Town or PlaneTypeEnum.Maze &&
        GameData.ContentPackageConfigData.Values.Any(package =>
            package.MainMissionIDList.Count > 0 && package.TouchesFloor(floorId));

    public Dictionary<string, int> BuildClientFloorSavedData()
    {
        return BuildClientFloorSavedData(Player, Excel, FloorId, FloorInfo, ResolveDimensionId());
    }

    // Also used for the map of a floor the player is not on: without the same defaults a group gated by a saved
    // value (the Pure Fiction entrance, 10202001 group 170) is missing there and the client cannot select its icon.
    public static Dictionary<string, int> BuildClientFloorSavedData(PlayerInstance player, MazePlaneExcel plane,
        int floorId, FloorInfo? floorInfo, int dimensionId)
    {
        var result = new Dictionary<string, int>();
        var persisted = player.SceneData!.FloorSavedData.GetValueOrDefault(floorId, []);

        foreach (var (name, defaultValue) in ResolveFloorSavedValueDefaults(floorInfo, dimensionId))
            if (!string.IsNullOrEmpty(name))
                result[name] = defaultValue;

        // Preserve the floor-wide activity-entry compatibility defaults. Platform-only stage
        // captures are excluded at prop creation, not by disabling ordinary floor content.
        var exposeActivityEntries = ExposesActivityEntries(plane, floorId);
        // With missions enabled the main-mission scene/world state belongs to the story's SetFloorSavedValue
        // actions: official 20001001 ships SceneStateByMainMission 0, and forcing 1 made the client (and the
        // server group gate) create the floor's mission-gated groups early.
        var missionEnabled = player.MissionEnabled;
        if (exposeActivityEntries)
            foreach (var value in floorInfo?.FloorSavedValue ?? [])
                if (value.DefaultValue == 0 && !value.Name.Contains("_IsHidden") && !persisted.ContainsKey(value.Name)
                    && !(missionEnabled && IsMainMissionStateValue(floorId, value.Name)))
                    result[value.Name] = 1;

        foreach (var (key, value) in persisted)
            result[key] = value;

        if (floorInfo != null) player.MissionManager?.ApplyActivityEntranceValues(floorInfo, result);
        return result;
    }

    // FSV_FinishMainLine* / FSV_LockMainLine* name main story progress, so they follow the same rule on every floor.
    // FSV_Final* does not name its owner; it is left to the story only on the FiveDim floors where forcing it was
    // seen to break the 4.7 main story (20571001, 20572001) and keeps the activity default elsewhere.
    private static bool IsMainMissionStateValue(int floorId, string name)
    {
        return name is "SceneStateByMainMission" or "WorldStateByMainMission" ||
               name.StartsWith("FSV_FinishMainLine", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("FSV_LockMainLine", StringComparison.OrdinalIgnoreCase) ||
               (floorId is 20571001 or 20572001 &&
                name.StartsWith("FSV_Final", StringComparison.OrdinalIgnoreCase));
    }

    // Initial snapshots and LOADED notifications must describe the same complete group.
    public SceneEntityGroupInfo BuildEntityGroupInfo(int groupId)
    {
        SyncCarriers();
        var group = new SceneEntityGroupInfo { GroupId = (uint)groupId, State = GetGroupState(groupId) };
        var properties = FloorInfo?.Groups.GetValueOrDefault(groupId)?.GroupPropertyMap;
        var saved = Player.SceneData!.GroupPropertyData.GetValueOrDefault(FloorId, [])
            .GetValueOrDefault(groupId, []);
        foreach (var property in properties?.Values.Where(value => value.Side != GroupPropertySideEnum.ClientOnly) ?? [])
            group.BANBECDCDHG[property.Name] = saved.GetValueOrDefault(property.Name, property.DefaultValue);
        // An IsClientOnly prop is created by the client from its own level data, keyed by (group, inst). A server
        // copy collides on insert and aborts that prop's registration: floor 43301001 map rotation volumes
        // 4/300001 and 22/300003 then "do not exist" and the dreamscape door never opens. Official 4.7 ships none
        // of the dump's IsClientOnly props on any captured floor (group 4 there carries no entity at all).
        group.EntityList.AddRange(Entities.Values
            .Where(entity => entity.GroupId == groupId && entity is not EntityProp { PropInfo.IsClientOnly: true })
            .Select(entity => entity.ToProto()));
        return group;
    }

    public SceneInfo ToProto()
    {
        SceneInfo sceneInfo = new()
        {
            WorldId = (uint)ResolveWorldId(),
            // The client keeps this as the floor the Express is parked at (AdventureModule._CurrPlayerWorldFloorID): it
            // picks the scenery outside, the landing destination and which star map planet cannot be jumped to.
            OFFFDFKKPIH = (uint)(Player.SceneData?.TrainWorldFloorId ?? 0),
            GameModeType = (uint)GameModeType,
            PlaneId = (uint)PlaneId,
            FloorId = (uint)FloorId,
            EntryId = (uint)EntryId,
            ClientPosVersion = (uint)ClientPosVersion,
            SceneMissionInfo = new MissionStatusBySceneInfo(),
            FiveDimGameData = new SceneFiveDimGameData
            {
                MaxJumpEnergy = Player.GetComponent<FiveDimComponent>().MaxJumpEnergy,
                EJNDKHAFIFD = Player.GetComponentOrDefault<FlyingSaucerManager>()?.ToSceneProto()
            },
            DimensionId = (uint)ResolveDimensionId(),
            GameStoryLineId = (uint)(Player.StoryLineManager?.StoryLineData.CurStoryLineId ?? 0),
            // 4.2.0 client expects SceneInfo.SceneIdentifier to be present during scene sync.
            ContentId = Player.ActivityManager?.CurrentContentId ?? 0,
            SceneIdentifier = new SceneIdentifier
            {
                ContentId = Player.ActivityManager?.CurrentContentId ?? 0,
                FloorId = (uint)FloorId,
                GameStoryLineId = (uint)(Player.StoryLineManager?.StoryLineData.CurStoryLineId ?? 0)
            }
        };

        if (Player.TrainCakeCatchManager?.GetSceneTeleportRoomOwnerUid() is { } roomOwnerUid)
            sceneInfo.SceneIdentifier.TeleportInfo = new TeleportInfo
            {
                TeleportId = roomOwnerUid
            };

        var playerGroupInfo = new SceneEntityGroupInfo(); // avatar group
        foreach (var avatar in AvatarInfo)
            playerGroupInfo.EntityList.Add(avatar.Value.ToProto());
        if (playerGroupInfo.EntityList.Count > 0)
        {
            if (LeaderEntityId == 0) LeaderEntityId = AvatarInfo.Values.First().EntityId;

            sceneInfo.LeaderEntityId = (uint)LeaderEntityId;
        }

        // The 4.3 client hangs loading Challenge scenes if EnterSceneByServerScNotify includes summons.
        // ExtraMpCount (e.g. Phainon's +3 max SP) is applied separately through LineupData.
        if (Excel.PlaneType != PlaneTypeEnum.Challenge)
            foreach (var summonUnit in SummonUnit.Values) playerGroupInfo.EntityList.Add(summonUnit.ToProto());

        sceneInfo.EntityGroupList.Add(playerGroupInfo);

        foreach (var groupId in Entities.Values.Select(entity => entity.GroupId).Concat(Groups)
                     .Where(groupId => groupId != 0).Distinct())
            sceneInfo.EntityGroupList.Add(BuildEntityGroupInfo(groupId));

        // custom save data and floor saved data
        Player.SceneData!.CustomSaveData.TryGetValue(EntryId, out var data);

        if (data != null)
            foreach (var customData in data)
                sceneInfo.CustomDataList.Add(new CustomSaveData
                {
                    GroupId = (uint)customData.Key,
                    SaveData = customData.Value
                });

        foreach (var (key, value) in BuildClientFloorSavedData())
            sceneInfo.FloorSavedData[key] = value;

        // mission
        Player.MissionManager!.OnLoadScene(sceneInfo);

        // unlock section
        if (!ConfigManager.Config.ServerOption.AutoLightSection)
        {
            if (IsTransientPlane)
            {
                // A rogue/raid scene publishes only what this instance revealed, never a previous run's fog.
                sceneInfo.LightenSectionList.AddRange(RevealedSections.Order().Select(x => (uint)x));
            }
            else
            {
                Player.SceneData!.UnlockSectionIdList.TryGetValue(FloorId, out var unlockSectionList);
                if (unlockSectionList != null)
                    foreach (var sectionId in unlockSectionList)
                        sceneInfo.LightenSectionList.Add((uint)sectionId);
            }
        }
        else
        {
            GameData.GetFloorInfo(PlaneId, FloorId, out var floorInfo);
            sceneInfo.LightenSectionList.AddRange(floorInfo.MapSections.Select(x => (uint)x));
        }

        // A Divergent Universe room publishes the run's drafted blessings plus the avatar-global maze buffs.
        if (GameModeType == GameModeTypeEnum.TournRogue && Player.RogueTournManager?.RunInstance is { } tournRun)
            sceneInfo.SceneBuffInfoList.AddRange(RogueTourn.RogueTournProtoBuilder.BuildSceneBuffs(tournRun, Player));
        if (GameModeType == GameModeTypeEnum.RelicRogue && Player.RogueTournManager?.ArchivedRun is { } archive)
            sceneInfo.SceneBuffInfoList.AddRange(RogueTourn.RogueTournProtoBuilder.BuildSceneBuffs(archive, Player));

        return sceneInfo;
    }

    #endregion
}
