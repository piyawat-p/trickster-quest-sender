using TricksterQuestSender.Core;
using Xunit;

namespace TricksterQuestSender.Core.Tests;

/// <summary>Starting snapshots ("ภาพตั้งต้น") used by tabs that were never recorded.</summary>
public class BaselineTests
{
    private static BaselineSet RookieSnapshot(string[]? pages = null) => new()
    {
        Npc = "Rookie G",
        Floor = 62,
        Pages = (pages ?? FakeGame.RookiePages)
            .Select(p => new BaselinePage { Text = p, Hash = Convert.ToBase64String(FakeGame.HashOf(p)) })
            .ToList(),
    };

    /// <summary>The default tab with no floor and no end text: only pictures can tell the last page.</summary>
    private static QuestConfig BareDefaultFlow(int loops, int floor = 0)
    {
        var cfg = QuestConfig.CreateDefault();
        cfg.Unlimited = false;
        cfg.Loops = loops;
        cfg.JitterMs = 0;
        cfg.Steps[1].Floor = floor;
        cfg.Steps[1].EndText = "";
        cfg.Steps[2].X = 200;
        cfg.Steps[2].Y = 200;
        return cfg;
    }

    private static FakeGame UnreadableGame() => new()
    {
        GarbleOcr = true,
        LagReads = 3,
        BodyText = page => page == 4 ? "โค้ดยิ่งมีค่ามาก [Chaos Integer.62Byte] ช่วยหามาใหม่" : "ฑฒณ ญญ " + page,
    };

    [Fact]
    public async Task An_unrecorded_tab_knows_every_page_from_the_starting_snapshot()
    {
        var game = UnreadableGame();
        var engine = new QuestEngine(game, game, new FakeClock(), new Random(1), new[] { RookieSnapshot() });

        var result = await engine.RunAsync(BareDefaultFlow(2), new ScreenPoint(10, 10), CancellationToken.None);

        Assert.Equal(2, result.Completed);
        Assert.Equal(2, game.CompletedTurnIns);
        Assert.Equal(FakeGame.RookiePages.Length * 2, game.PressedOn.Count); // exactly one press per page
    }

    [Fact]
    public async Task Without_a_snapshot_the_same_tab_cannot_tell_where_the_dialog_ends()
    {
        var game = UnreadableGame();
        var engine = new QuestEngine(game, game, new FakeClock(), new Random(1), Array.Empty<BaselineSet>());

        var result = await engine.RunAsync(BareDefaultFlow(2), new ScreenPoint(10, 10), CancellationToken.None);

        Assert.Equal(0, result.Completed);
    }

    [Fact]
    public async Task A_snapshot_that_does_not_match_falls_back_to_the_floor_check()
    {
        var game = UnreadableGame();
        var other = RookieSnapshot(new[] { "[1] a", "[1] b", "[1] c" }); // e.g. taken at another zoom level
        var engine = new QuestEngine(game, game, new FakeClock(), new Random(1), new[] { other });

        var result = await engine.RunAsync(BareDefaultFlow(2, floor: 62), new ScreenPoint(10, 10), CancellationToken.None);

        Assert.Equal(2, result.Completed);
    }

    [Fact]
    public void A_recorded_round_becomes_a_snapshot_that_survives_saving()
    {
        var actions = new List<RecordedAction>
        {
            new(RecordedActionKind.Click, new ScreenPoint(900, 465), "", new[] { new TextHit("Rookie G", new ScreenRect(850, 490, 100, 20)) }, null),
        };
        foreach (var page in FakeGame.RookiePages)
            actions.Add(new(RecordedActionKind.Key, default, "1",
                            new[] { new TextHit(page, new ScreenRect(1110, 220, 100, 20)) }, FakeGame.HashOf(page)));
        actions.Add(new(RecordedActionKind.Click, new ScreenPoint(200, 200), "", Array.Empty<TextHit>(), null));

        var set = Baselines.FromRecording(actions, "1920x1080", 1, "0.1.3", new DateTime(2026, 11, 23));
        var back = Baselines.Parse(Baselines.Serialize(new BaselineFile { Sets = { set } }));

        Assert.NotNull(back);
        var loaded = Assert.Single(back!.Sets);
        Assert.Equal(FakeGame.RookiePages, loaded.Pages.Select(p => p.Text));
        Assert.Equal(62, loaded.Floor);
        Assert.Same(loaded, Baselines.MatchFirstPage(back.Sets, FakeGame.HashOf(FakeGame.RookiePages[0])));
        Assert.Null(Baselines.MatchFirstPage(back.Sets, FakeGame.HashOf("[1] อย่างอื่น")));
    }
}
