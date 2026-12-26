using March7thHoney.Data;
using March7thHoney.Data.Excel;
using March7thHoney.Database.Lineup;
using March7thHoney.GameServer.Game.Battle;
using March7thHoney.GameServer.Game.Player;
using March7thHoney.GameServer.Game.Rogue;
using March7thHoney.GameServer.Game.Scene.Entity;
using March7thHoney.GameServer.Server;
using March7thHoney.GameServer.Server.Packet.Recv.Rogue;
using March7thHoney.Kcp;
using March7thHoney.Proto;
using Google.Protobuf;
using System.Reflection;

/// <summary>
///     The Ability Tree in a Simulated Universe run, against an official 4.8 run with the whole tree: the battle buffs,
///     the 100 starting fragments, full energy, the paid reset and the extra blessing draft.
/// </summary>
internal static class RogueTalentRegression
{
    private const int Area = 110;

    // The Ability Tree buffs of an official 4.8 battle with every talent owned.
    private static readonly int[] OfficialBuffs =
    [
        609131, 609130, 609129, 609126, 609128, 609127, 609119, 609121, 609117, 609123, 609125, 609124, 609118, 609122,
        609120, 609204, 609114, 609116, 609115, 609111, 609113, 609112, 609203, 609108, 609110, 609109, 609105, 609107,
        609106, 609202, 609101, 609103, 609102, 609201
    ];

    public static async Task Run(Action<string, bool> check, PlayerInstance player, Connection connection,
        Func<Func<Task>, Task<List<(ushort Id, byte[] Body)>>> sentFrames)
    {
        var manager = player.RogueManager!;
        var talents = manager.RogueData.Talents;
        var savedTalents = talents.ToList();
        var savedRun = manager.RogueInstance;
        var avatars = player.AvatarManager!.Data.FormalAvatars.Select(avatar => avatar.BaseAvatarId).Distinct().Take(2)
            .ToList();

        talents.Clear();
        var bareStart = await manager.StartRogue(Area, 4, avatars, false);
        var bare = manager.RogueInstance;
        check("Ability Tree: a run without talents starts with 50 fragments, half energy and no tree buffs",
            bareStart == Retcode.RetSucc && bare is { Coin: 50 } && Energies(player).All(sp => sp == 5000) &&
            TreeBuffs(player).Count == 0);
        var (bareDraft, _) = await WinBattle(player, manager, sentFrames);
        check("Ability Tree: without Reset Blessings a draft offers no reset and refuses one",
            bareDraft is { FIMMFJCKCNK: 1, EGFOLKEPNCI: 0, PCGFIOKLIBE: 0, DEHJDNIEKHB: null } &&
            await Reroll(connection, sentFrames) is { Response.Retcode: (uint)Retcode.RetFail });
        await PickFirst(connection, sentFrames, bareDraft);
        check("Ability Tree: without Extra Blessings the first win has a single draft",
            manager.RogueInstance?.BuffSelect?.HasSelection != true);

        talents.AddRange(GameData.RogueTalentData.Keys);
        var start = await manager.StartRogue(Area, 4, avatars, false);
        var run = manager.RogueInstance!;
        check("Ability Tree: Initial Resource and Bonus Charge start the run with 100 fragments and full energy",
            start == Retcode.RetSucc && run.Coin == 100 && Energies(player).All(sp => sp == 10000));
        var buffs = TreeBuffs(player);
        check("Ability Tree: the whole tree gives exactly the 34 buffs of the official battle",
            buffs.Order().SequenceEqual(OfficialBuffs.Order()) && buffs.All(id => GameData.MazeBuffData.ContainsKey(id * 10 + 1)));

        var (draft, _) = await WinBattle(player, manager, sentFrames);
        check("Ability Tree: a draft offers one reset for 30 fragments",
            draft is { CanRoll: true, NKGGAOJLCMD: 1, EIALMEADLGF: 1, EGFOLKEPNCI: 1, PCGFIOKLIBE: 0 } &&
            draft.DEHJDNIEKHB.ItemList.Single().PileItem is { ItemId: 31, ItemNum: 30 });

        run.Coin = 29;
        var poor = await Reroll(connection, sentFrames);
        check("Ability Tree: a reset the run cannot pay is refused and costs nothing",
            poor.Response.Retcode == (uint)Retcode.RetFail && run.Coin == 29);

        run.Coin = 100;
        var paid = await Reroll(connection, sentFrames);
        var after = paid.Response.JFHKDEIDMOG?.PCHGEGFBKLF;
        check("Ability Tree: a paid reset reports the charge and the total, then answers with the used counter and no price",
            run.Coin == 70 && paid.Ids.SequenceEqual([
                CmdIds.SyncRogueCommonActionResultScNotify, CmdIds.SyncRogueVirtualItemInfoScNotify,
                CmdIds.HandleRogueCommonPendingActionScRsp
            ]) && after is { CanRoll: true, PCGFIOKLIBE: 1, EGFOLKEPNCI: 1, DEHJDNIEKHB: null, LEOFNINDJDB.Count: 3 });
        var second = await Reroll(connection, sentFrames);
        check("Ability Tree: a draft resets once", second.Response.Retcode == (uint)Retcode.RetFail && run.Coin == 70);

        var position = run.ActionSeq;
        var extra = await PickFirst(connection, sentFrames, after);
        check("Ability Tree: the first win is followed by the Extra Blessings draft, with a reset of its own",
            extra is { QueuePosition: var next } && next == position + 2 && extra.Detail.PCHGEGFBKLF is
                { FIMMFJCKCNK: 11, NKGGAOJLCMD: 1, EIALMEADLGF: 1, PCGFIOKLIBE: 0, EGFOLKEPNCI: 1 });
        await PickFirst(connection, sentFrames, extra?.Detail.PCHGEGFBKLF);
        check("Ability Tree: both blessings are in the run", run.Buffs.Count == 2);
        var (later, _) = await WinBattle(player, manager, sentFrames);
        check("Ability Tree: the second win has no extra draft",
            later != null && await PickFirst(connection, sentFrames, later) is not
                { Detail.PCHGEGFBKLF.FIMMFJCKCNK: 11 });

        await CheckOccurrenceReset(check, manager, connection, sentFrames);
        await CheckFormations(check, manager);

        run.Status = RogueStatus.Finish;
        talents.Clear();
        talents.AddRange(savedTalents);
        typeof(RogueManager).GetProperty(nameof(RogueManager.RogueInstance))!.SetValue(manager, savedRun);
    }

    // An Occurrence's draft is dealt again after a relog: with the cards of the paid reset, and that reset used.
    private static async Task CheckOccurrenceReset(Action<string, bool> check, RogueManager manager, Connection connection,
        Func<Func<Task>, Task<List<(ushort Id, byte[] Body)>>> sentFrames)
    {
        var run = manager.RogueInstance!;
        var group = GameData.RogueBuffGroupData.First(row => row.Value.BuffList.Count(buff => buff is RogueBuffExcel) > 20);
        var pool = group.Value.BuffList.Where(buff => buff is RogueBuffExcel).ToList();
        run.BuffSelect = RogueBuffSelectMenu.Create(run, pool, 1);
        run.Dialogues[900] = new RogueDialogueData
        {
            Handle = 900, PendingFinishOption = 1, PendingGroup = group.Key,
            PendingOffer = run.BuffSelect.SelectBuffs.Select(buff => buff.GetId()).ToList()
        };
        run.Coin = 100;
        await Reroll(connection, sentFrames);
        var cards = run.BuffSelect.SelectBuffs.Select(buff => buff.GetId()).ToList();

        run.BuffSelect = null;
        typeof(RogueManager).GetMethod("RestoreDialogueDraft", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(manager, [run]);
        var again = await Reroll(connection, sentFrames);
        check("Ability Tree: a relog keeps the cards of a paid reset and does not sell a second one",
            cards.Count == 3 && run.BuffSelect is { ResetCount: 1 } restored &&
            restored.SelectBuffs.Select(buff => buff.GetId()).SequenceEqual(cards) &&
            again.Response.Retcode == (uint)Retcode.RetFail && run.Coin == 70);
        run.Dialogues.Remove(900);
        run.BuffSelect = null;
    }

    // Six blessings of the chosen Path open the first Resonance Formation, only with its talent (6).
    private static async Task CheckFormations(Action<string, bool> check, RogueManager manager)
    {
        var run = manager.RogueInstance!;
        var type = GameData.RogueAeonData[run.AeonId].RogueBuffType;
        var path = GameData.RogueBuffData.Values.OfType<RogueBuffExcel>()
            .Where(buff => buff.RogueBuffType == type && !buff.IsAeonBuff && buff.MazeBuffLevel == 1).Take(7).ToList();
        run.Buffs.Clear();
        run.AddBuff(GameData.RogueAeonBuffData[run.AeonId]);
        foreach (var buff in path.Take(5)) run.AddBuff(buff);

        manager.RogueData.Talents.Remove(6);
        run.BuffSelect = RogueBuffSelectMenu.Create(run, [path[5]], 0);
        await manager.SelectBuff(path[5].MazeBuffID);
        check("Ability Tree: six Path blessings open no Resonance Formation without its talent",
            path.Count == 7 && run.BuffSelect?.HasSelection != true);

        manager.RogueData.Talents.Add(6);
        run.BuffSelect = RogueBuffSelectMenu.Create(run, [path[6]], 0);
        await manager.SelectBuff(path[6].MazeBuffID);
        check("Ability Tree: its talent opens the Resonance Formation draft, which cannot be reset",
            run.BuffSelect is { HasSelection: true, CanRoll: false, ResetLimit: 0 });
        run.BuffSelect = null;
    }

    private static List<int> Energies(PlayerInstance player)
    {
        return player.LineupManager!.GetExtraLineup(ExtraLineupType.LineupRogue)!.BaseAvatars!
            .Select(slot => player.AvatarManager!.GetFormalAvatar(slot.BaseAvatarId)!.GetCurSp(true)).ToList();
    }

    private static List<int> TreeBuffs(PlayerInstance player)
    {
        var battle = NewBattle(player);
        player.RogueManager!.OnBattleStart(battle);
        return battle.Buffs.Select(buff => buff.BuffID).Where(id => id is > 609000 and < 610000).ToList();
    }

    private static BattleInstance NewBattle(PlayerInstance player)
    {
        return new BattleInstance(player, player.LineupManager!.GetCurLineup()!,
            player.SceneInstance!.Entities.Values.OfType<EntityMonster>().Take(1).ToList());
    }

    private static async Task<(GGGBAIAPDLO? Draft, int Notifies)> WinBattle(PlayerInstance player, RogueManager manager,
        Func<Func<Task>, Task<List<(ushort Id, byte[] Body)>>> sentFrames)
    {
        manager.RogueInstance!.BonusOffer = [];
        var battleEnd = typeof(RogueManager).GetMethod("OnBattleEnd", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var frames = await sentFrames(async () => await (ValueTask)battleEnd.Invoke(manager,
            [NewBattle(player), new PVEBattleResultCsReq { EndStatus = BattleEndStatus.BattleEndWin }])!);
        var drafts = frames.Where(frame => frame.Id == CmdIds.SyncRogueCommonPendingActionScNotify)
            .Select(frame => SyncRogueCommonPendingActionScNotify.Parser.ParseFrom(frame.Body)).ToList();
        return (drafts.LastOrDefault()?.Action.Detail?.PCHGEGFBKLF, drafts.Count);
    }

    private static async Task<(HandleRogueCommonPendingActionScRsp Response, List<int> Ids)> Reroll(Connection connection,
        Func<Func<Task>, Task<List<(ushort Id, byte[] Body)>>> sentFrames)
    {
        var frames = await sentFrames(() => new HandlerHandleRogueCommonPendingActionCsReq()
            .OnHandle(connection, [], new OFEDNNJIJFL { KBNLGEMNDEN = new DEMENEAAGAA() }.ToByteArray()));
        return (HandleRogueCommonPendingActionScRsp.Parser.ParseFrom(frames
            .Single(frame => frame.Id == CmdIds.HandleRogueCommonPendingActionScRsp).Body),
            frames.Select(frame => (int)frame.Id).ToList());
    }

    /// <summary>Takes the first card; returns the draft that follows, if any.</summary>
    private static async Task<INHBMHCJJCN?> PickFirst(Connection connection,
        Func<Func<Task>, Task<List<(ushort Id, byte[] Body)>>> sentFrames, GGGBAIAPDLO? draft)
    {
        if (draft == null) return null;
        var request = new OFEDNNJIJFL { DLKIKBIDJDB = new BPLNKHGAILK { BAOFIGFFMLN = draft.LEOFNINDJDB[0].BuffId } };
        var frames = await sentFrames(() => new HandlerHandleRogueCommonPendingActionCsReq()
            .OnHandle(connection, [], request.ToByteArray()));
        return frames.Where(frame => frame.Id == CmdIds.SyncRogueCommonPendingActionScNotify)
            .Select(frame => SyncRogueCommonPendingActionScNotify.Parser.ParseFrom(frame.Body).Action).LastOrDefault();
    }
}
