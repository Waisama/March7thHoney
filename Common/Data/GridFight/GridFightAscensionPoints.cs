using March7thHoney.Util;
using Newtonsoft.Json.Linq;

namespace March7thHoney.Data.GridFight;

/// <summary>
///     The Ascension points a Currency Wars run is worth: GridFightSeasonExpScore.json holds, per score rule, the total
///     for having cleared up to a node, and GridFightDivisionStage.json which rule a difficulty plays.
/// </summary>
public static class GridFightAscensionPoints
{
    private static readonly object Gate = new();
    private static Tables? _tables;

    /// <summary>Points for a run whose last cleared node is (chapter, section); 0 without a row or the tables.</summary>
    public static uint For(uint divisionId, bool overlock, uint chapterId, uint sectionId)
    {
        var tables = Load();
        if (!tables.Divisions.TryGetValue(divisionId, out var division)) return 0;
        var rule = overlock ? division.OverlockRule : division.Rule;
        var row = tables.Rows
            .Where(r => r.Rule == rule && (r.Chapter < chapterId || r.Chapter == chapterId && r.Section <= sectionId))
            .OrderBy(r => r.Chapter).ThenBy(r => r.Section)
            .LastOrDefault();
        return row == null ? 0 : (uint)Math.Max(0, row.Exp * (long)division.ExpModify / 100);
    }

    private static Tables Load()
    {
        if (Volatile.Read(ref _tables) is { } loaded) return loaded;
        lock (Gate)
        {
            _tables ??= Read();
            return _tables;
        }
    }

    private static Tables Read()
    {
        try
        {
            var scores = ResourcePaths.FindExcel("GridFightSeasonExpScore.json");
            var stages = ResourcePaths.FindExcel("GridFightDivisionStage.json");
            if (scores == null || stages == null) return new Tables([], []);
            var rows = JArray.Parse(File.ReadAllText(scores.FullName)).OfType<JObject>()
                .Select(row => new Row(row["ScoreRuleID"]?.Value<int>() ?? 0, row["ChapterID"]?.Value<uint>() ?? 0,
                    row["SectionID"]?.Value<uint>() ?? 0, row["Exp"]?.Value<int>() ?? 0))
                .ToList();
            var divisions = JArray.Parse(File.ReadAllText(stages.FullName)).OfType<JObject>()
                .ToDictionary(row => row["DivisionID"]!.Value<uint>(), row => new Division(
                    row["ScoreRule"]?.Value<int>() ?? 0, row["OCScoreRule"]?.Value<int>() ?? 0,
                    row["ExpModify"]?.Value<int>() ?? 100));
            return new Tables(rows, divisions);
        }
        catch (Exception ex)
        {
            new Logger("GridFightAscensionPoints").Warn("The Currency Wars score tables could not be read.", ex);
            return new Tables([], []);
        }
    }

    private sealed record Row(int Rule, uint Chapter, uint Section, int Exp);

    private sealed record Division(int Rule, int OverlockRule, int ExpModify);

    private sealed record Tables(List<Row> Rows, Dictionary<uint, Division> Divisions);
}
