using March7thHoney.Data;
using March7thHoney.Data.Excel;
using March7thHoney.Database;
using March7thHoney.GameServer.Game.Battle;
using March7thHoney.GameServer.Game.RogueCommon;
using March7thHoney.Proto;

namespace March7thHoney.GameServer.Game.Rogue;

/// <summary>The Ability Tree (RogueTalent): what each bought talent does to a run.</summary>
public partial class RogueManager
{
    private const int TalentResetBlessings = 11;
    private const int TalentInitialResource = 17;
    private const int TalentExtraBlessing = 21;
    private const int TalentBonusCharge = 32;
    private const int InitialResourceBonus = 50;

    // The talents that open the 1st, 2nd and 3rd Resonance Formation.
    private static readonly int[] FormationTalents = [6, 16, 25];

    // RogueBuffHint of the Extra Blessings draft (official 4.8).
    private const int ExtraBlessingHint = 11;

    // The battle buff of each combat talent. RogueTalent only carries texts; an official 4.8 battle with the whole tree
    // lists these buffs by descending talent id. The client reads the value from its own MazeBuff row.
    private static readonly Dictionary<int, int> TalentBuffs = new()
    {
        [2] = 609201,
        [3] = 609102, [8] = 609106, [13] = 609109, [18] = 609112, [22] = 609115, [29] = 609124, [36] = 609127,
        [4] = 609103, [9] = 609107, [14] = 609110, [19] = 609113, [23] = 609116, [30] = 609125, [37] = 609128,
        [5] = 609101, [10] = 609105, [15] = 609108, [20] = 609111, [24] = 609114, [31] = 609123, [38] = 609126,
        [6] = 609202, [16] = 609203, [25] = 609204, [34] = 609121, [39] = 609129, [41] = 609131,
        [26] = 609120, [27] = 609122, [28] = 609118, [33] = 609117, [35] = 609119, [40] = 609130
    };

    public bool HasTalent(int talentId)
    {
        return RogueData.Talents.Contains(talentId);
    }

    // The scripted tutorial comes before the tree.
    private bool RunHasTalent(RogueInstance inst, int talentId)
    {
        return !IsTutorial(inst) && HasTalent(talentId);
    }

    public async ValueTask<bool> EnableTalent(int talentId)
    {
        if (!GameData.RogueTalentData.TryGetValue(talentId, out var talent)) return false;
        if (HasTalent(talentId)) return true;

        var inventory = Player.InventoryManager!;
        if (talent.Cost.Any(cost => (inventory.GetItem(cost.ItemID)?.Count ?? 0) < cost.ItemNum)) return false;
        foreach (var cost in talent.Cost) await inventory.RemoveItem(cost.ItemID, cost.ItemNum);

        RogueData.Talents.Add(talentId);
        DatabaseHelper.MarkDirty(Player.Uid);
        return true;
    }

    private int StartCoin(RogueInstance inst)
    {
        return StartCoinCount + (RunHasTalent(inst, TalentInitialResource) ? InitialResourceBonus : 0);
    }

    private int StartEnergy(RogueInstance inst)
    {
        return RunHasTalent(inst, TalentBonusCharge) ? RogueExtraLineup.FullSp : RogueExtraLineup.HalfSp;
    }

    private void AddTalentBuffs(RogueInstance inst, BattleInstance battle)
    {
        foreach (var (talentId, buffId) in TalentBuffs)
            if (RunHasTalent(inst, talentId))
                battle.Buffs.Add(new MazeBuff(buffId, 1, -1) { WaveFlag = -1 });
    }

    // Bonus Charge also fills the team's energy on entering an Elite or Boss domain.
    private void ChargeForStrongRoom(RogueInstance inst, RogueRoomData room)
    {
        if (room.RoomType is RoomTypeElite or RoomTypeBoss && RunHasTalent(inst, TalentBonusCharge))
            RogueExtraLineup.FillEnergy(Player, ExtraLineupType.LineupRogue);
    }

    // Reset Blessings sells one reset per draft. Its text speaks of won battles, but the official server also sells it in
    // the drafts of the run start and of Occurrences.
    private int DraftResetLimit(RogueInstance inst)
    {
        return RunHasTalent(inst, TalentResetBlessings) ? 1 : 0;
    }

    // Extra Blessings: the run's first won battle is followed by a second draft.
    private RogueBuffSelectMenu CreateBattleDraft(RogueInstance inst, List<BaseRogueBuffExcel> pool, bool firstWin)
    {
        return RogueBuffSelectMenu.Create(inst, pool, DraftResetLimit(inst),
            withExtra: firstWin && RunHasTalent(inst, TalentExtraBlessing));
    }

    private void OfferExtraBlessing(RogueInstance inst, RogueBuffSelectMenu answered)
    {
        if (answered.ExtraPool is not { } pool) return;
        var extra = RogueBuffSelectMenu.Create(inst, pool, DraftResetLimit(inst), ExtraBlessingHint);
        if (!extra.HasSelection) return;

        inst.ActionSeq += 2;
        inst.BuffSelect = extra;
    }
}
