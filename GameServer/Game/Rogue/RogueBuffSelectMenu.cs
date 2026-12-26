using March7thHoney.Data.Excel;

namespace March7thHoney.GameServer.Game.Rogue;

public class RogueBuffSelectMenu
{
    private const int OfferCount = 3;

    // Cosmic Fragments of a reset (first step of RogueConstValue Roll_Buff_Cost; official 4.8 draft).
    public const int ResetCost = 30;

    private List<BaseRogueBuffExcel> Pool { get; set; } = [];
    private int OfferSize { get; set; } = OfferCount;

    public List<BaseRogueBuffExcel> SelectBuffs { get; private set; } = [];
    public bool HasSelection => SelectBuffs.Count > 0;

    /// <summary>Title of the draft page (RogueBuffHint).</summary>
    public int HintId { get; private set; } = 1;

    /// <summary>Path Resonance drafts never reset; the others up to <see cref="ResetLimit" /> times.</summary>
    public bool CanRoll { get; private set; } = true;

    public int ResetLimit { get; private set; }
    public int ResetCount { get; private set; }

    /// <summary>The pool of the draft that follows this one (the Extra Blessings talent), or null.</summary>
    public List<BaseRogueBuffExcel>? ExtraPool { get; private set; }

    /// <summary>A draft of three cards.</summary>
    public static RogueBuffSelectMenu Create(RogueInstance inst, List<BaseRogueBuffExcel> pool, int resetLimit,
        int hintId = 1, bool withExtra = false)
    {
        var menu = new RogueBuffSelectMenu
        {
            Pool = pool, ResetLimit = resetLimit, HintId = hintId, ExtraPool = withExtra ? pool : null
        };
        menu.Draw(inst);
        return menu;
    }

    /// <summary>A Path Resonance draft: every candidate, no resets.</summary>
    public static RogueBuffSelectMenu CreateAeon(RogueInstance inst, List<BaseRogueBuffExcel> pool)
    {
        var menu = new RogueBuffSelectMenu { Pool = pool, OfferSize = pool.Count, CanRoll = false };
        menu.Draw(inst);
        return menu;
    }

    /// <summary>A draft whose cards were dealt before a relog: the same cards and the resets already used.</summary>
    public static RogueBuffSelectMenu Restore(List<BaseRogueBuffExcel> pool, List<BaseRogueBuffExcel> offer,
        int resetLimit, int resetCount)
    {
        return new RogueBuffSelectMenu
        {
            Pool = pool, SelectBuffs = offer, ResetLimit = resetLimit, ResetCount = resetCount
        };
    }

    public bool Reroll(RogueInstance inst)
    {
        if (!HasSelection || !CanRoll || ResetCount >= ResetLimit || inst.Coin < ResetCost) return false;

        inst.Coin -= ResetCost;
        ResetCount++;
        Draw(inst);
        return true;
    }

    public BaseRogueBuffExcel? Select(RogueInstance inst, int buffId)
    {
        var chosen = SelectBuffs.FirstOrDefault(x => x.MazeBuffID == buffId);
        if (chosen == null) return null;

        inst.AddBuff(chosen);
        SelectBuffs = [];
        return chosen;
    }

    private void Draw(RogueInstance inst)
    {
        SelectBuffs = Pool.Where(x => !inst.Buffs.ContainsKey(x.MazeBuffID))
            .OrderBy(_ => Random.Shared.Next())
            .Take(OfferSize)
            .OrderBy(x => x.MazeBuffID)
            .ToList();
    }
}
