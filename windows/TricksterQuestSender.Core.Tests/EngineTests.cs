using TricksterQuestSender.Core;
using Xunit;

namespace TricksterQuestSender.Core.Tests;

public class EngineTests
{
    private static readonly ScreenPoint EmptySpace = new(200, 200);

    private static QuestConfig MainFlow(int loops, string pages = "")
    {
        var cfg = QuestConfig.CreateDefault();
        cfg.Unlimited = false;
        cfg.Loops = loops;
        cfg.JitterMs = 0;
        cfg.Steps[1].Pages = pages;
        cfg.Steps[2].X = EmptySpace.X; // "click empty space" step
        cfg.Steps[2].Y = EmptySpace.Y;
        return cfg;
    }

    private static (QuestEngine engine, FakeClock clock) Make(FakeGame game)
    {
        var clock = new FakeClock();
        return (new QuestEngine(game, game, clock, new Random(1)), clock);
    }

    [Fact]
    public void Third_floor_preset_uses_the_supplied_steps_and_timing()
    {
        var cfg = QuestConfig.CreateThirdFloor();
        Assert.True(cfg.Unlimited);
        Assert.True(cfg.StopIfMouseMoved);
        Assert.Equal(10, cfg.Loops);
        Assert.Equal(150, cfg.JitterMs);
        Assert.Equal(300, cfg.StartDelayMs);
        Assert.Equal(new[] { StepKind.ClickNPC, StepKind.DialogUntilEnd, StepKind.ClickPoint }, cfg.Steps.Select(s => s.Kind));
        Assert.All(cfg.Steps, step =>
        {
            Assert.True(step.Enabled);
            Assert.Equal(0, step.DelayAfterMs);
        });
        Assert.Equal(new[] { "Rookie G", "Part-Timer G" }, cfg.Steps[0].NpcNames);
        Assert.Equal(-35, cfg.Steps[0].NpcOffsetY);
        Assert.Equal(500, cfg.Steps[0].TimeoutMs);
        Assert.Equal(500, cfg.Steps[1].TimeoutMs);
        Assert.Equal(750, cfg.Steps[1].RetryMs);
        Assert.Equal(20, cfg.Steps[1].MaxPresses);
        Assert.Empty(cfg.Steps[1].EndText);
        Assert.Equal(new ScreenPoint(655, -485), cfg.Steps[2].Point);
    }

    [Fact]
    public async Task One_round_presses_each_page_exactly_once()
    {
        var game = new FakeGame();
        var (engine, _) = Make(game);

        var result = await engine.RunAsync(MainFlow(1), new ScreenPoint(10, 10), CancellationToken.None);

        Assert.Equal(1, result.Completed);
        Assert.Equal(1, game.CompletedTurnIns);
        Assert.Equal(FakeGame.RookiePages, game.PressedOn);
        Assert.Equal(-1, game.Page); // closed by the empty-space click
    }

    [Fact]
    public async Task One_bad_ocr_read_does_not_stop_a_recorded_round()
    {
        var game = new FakeGame
        {
            ReadOptionText = (read, text) => read == 0 ? "[1] ???" : text,
        };
        var (engine, _) = Make(game);

        var result = await engine.RunAsync(MainFlow(1, string.Join("\n", FakeGame.RookiePages)),
            new ScreenPoint(10, 10), CancellationToken.None);

        Assert.Equal(1, result.Completed);
        Assert.Equal(FakeGame.RookiePages, game.PressedOn);
    }

    [Fact]
    public async Task First_press_confirms_the_page_within_one_fast_poll()
    {
        var game = new FakeGame();
        var (engine, clock) = Make(game);
        var cfg = MainFlow(1);
        var pressTimes = new List<DateTime>();
        engine.StatusChanged += status =>
        {
            if (status.Contains("กด 1 —")) pressTimes.Add(clock.Now);
        };
        var start = clock.Now;

        await engine.RunAsync(cfg, new ScreenPoint(10, 10), CancellationToken.None);

        Assert.Equal(FakeGame.RookiePages, game.PressedOn);
        Assert.Equal(60, (pressTimes[0] - start).TotalMilliseconds - cfg.StartDelayMs - cfg.Steps[0].DelayAfterMs);
    }

    [Fact]
    public async Task Slow_server_does_not_make_it_skip_pages()
    {
        var game = new FakeGame { LagReads = 6 };
        var (engine, _) = Make(game);

        var result = await engine.RunAsync(MainFlow(3), new ScreenPoint(10, 10), CancellationToken.None);

        Assert.Equal(3, result.Completed);
        Assert.Equal(3, game.CompletedTurnIns);
        Assert.Equal(FakeGame.RookiePages.Length * 3, game.PressedOn.Count);
    }

    [Fact]
    public async Task Browser_dialog_drives_multiple_rounds_with_one_npc_ocr_read()
    {
        var game = new FakeGame { LagReads = 6, GarbleOcr = true };
        var engine = new QuestEngine(game, game, new FakeClock(), new Random(1), readBrowser: game.ReadBrowserDialog);

        var result = await engine.RunAsync(MainFlow(3), new ScreenPoint(10, 10), CancellationToken.None);

        Assert.Equal(3, result.Completed);
        Assert.Equal(3, game.CompletedTurnIns);
        Assert.Equal(Enumerable.Range(0, 3).SelectMany(_ => FakeGame.RookiePages), game.PressedOn);
        Assert.Equal(1, game.OcrCalls);
    }

    [Theory]
    [InlineData("Rookie G")]
    [InlineData("Part-Timer G")]
    public async Task Captured_points_repeat_the_rookie_quest_when_the_last_page_stays_open(string npcName)
    {
        var cfg = QuestConfig.CreateThirdFloor();
        cfg.Unlimited = false;
        cfg.Loops = 3;
        cfg.JitterMs = 0;
        var npc = new ScreenPoint(FakeGame.NpcLabel.X, FakeGame.NpcLabel.Y - 35);
        cfg.Steps[0].Kind = StepKind.ClickPoint;
        cfg.Steps[0].X = npc.X;
        cfg.Steps[0].Y = npc.Y;
        cfg.Steps[2].X = EmptySpace.X;
        cfg.Steps[2].Y = EmptySpace.Y;
        var game = new FakeGame { StaysOpenUntilEmptyClick = false, NpcLabelText = npcName };
        var engine = new QuestEngine(game, screen: null, new FakeClock(), readBrowser: () =>
        {
            var page = game.ReadBrowserDialog();
            if (!page.Open && game.CompletedTurnIns == 1)
                game.StaysOpenUntilEmptyClick = true;
            return page;
        });

        var result = await engine.RunAsync(cfg, new ScreenPoint(10, 10), CancellationToken.None);

        Assert.Equal(3, result.Completed);
        Assert.Equal(3, game.CompletedTurnIns);
        Assert.Equal(Enumerable.Repeat(new[] { npc, EmptySpace }, 3).SelectMany(points => points), game.Clicks);
        Assert.Equal(Enumerable.Repeat(FakeGame.RookiePages, 3).SelectMany(pages => pages), game.PressedOn);
        Assert.Equal(0, game.OcrCalls);
    }

    [Fact]
    public async Task Html_only_stops_before_any_click_if_no_tab_is_connected()
    {
        var cfg = QuestConfig.CreateThirdFloor(capturedNpc: true);
        cfg.Steps[0].X = FakeGame.NpcLabel.X;
        cfg.Steps[0].Y = FakeGame.NpcLabel.Y - 35;
        var game = new FakeGame();
        var engine = new QuestEngine(game, screen: null, new FakeClock());

        var result = await engine.RunAsync(cfg, default, CancellationToken.None);

        Assert.Contains("ไอคอนส่วนขยายให้ขึ้น HTML", result.Message);
        Assert.Empty(game.Clicks);
        Assert.Equal(0, game.KeyPresses);
        Assert.Equal(0, game.OcrCalls);
    }

    [Fact]
    public async Task Html_only_waits_for_the_browser_to_connect_after_start()
    {
        var cfg = QuestConfig.CreateThirdFloor(capturedNpc: true);
        cfg.Unlimited = false;
        cfg.Loops = 1;
        var npc = new ScreenPoint(FakeGame.NpcLabel.X, FakeGame.NpcLabel.Y - 35);
        cfg.Steps[0].X = npc.X;
        cfg.Steps[0].Y = npc.Y;
        cfg.Steps[2].X = EmptySpace.X;
        cfg.Steps[2].Y = EmptySpace.Y;
        var game = new FakeGame();
        var clock = new FakeClock();
        var connectsAt = clock.Now.AddMilliseconds(500);
        var engine = new QuestEngine(game, screen: null, clock,
            readBrowser: () => clock.Now >= connectsAt ? game.ReadBrowserDialog() : null);

        var result = await engine.RunAsync(cfg, default, CancellationToken.None);

        Assert.Equal(1, result.Completed);
        Assert.Equal(new[] { npc, EmptySpace }, game.Clicks);
        Assert.Equal(FakeGame.RookiePages, game.PressedOn);
        Assert.Equal(0, game.OcrCalls);
    }

    [Fact]
    public async Task Ready_html_pages_are_pressed_without_an_extra_poll_delay_between_pages()
    {
        var game = new FakeGame();
        var clock = new FakeClock();
        var engine = new QuestEngine(game, game, clock, readBrowser: game.ReadBrowserDialog);
        var pressTimes = new List<DateTime>();
        engine.StatusChanged += status =>
        {
            if (status.Contains("กด 1 —")) pressTimes.Add(clock.Now);
        };

        var result = await engine.RunAsync(MainFlow(1), new ScreenPoint(10, 10), CancellationToken.None);

        Assert.Equal(1, result.Completed);
        Assert.Equal(FakeGame.RookiePages, game.PressedOn);
        Assert.All(pressTimes.Zip(pressTimes.Skip(1)), pair =>
            Assert.InRange((pair.Second - pair.First).TotalMilliseconds, 1, 40));
    }

    [Fact]
    public async Task Browser_dialog_does_not_press_again_when_html_does_not_change()
    {
        var game = new FakeGame();
        game.DropPresses.Add(0);
        var engine = new QuestEngine(game, game, new FakeClock(), readBrowser: game.ReadBrowserDialog);

        var result = await engine.RunAsync(MainFlow(3), new ScreenPoint(10, 10), CancellationToken.None);

        Assert.Equal(0, result.Completed);
        Assert.Single(game.PressedOn);
        Assert.Contains("หน้า HTML ยังไม่เปลี่ยน", result.Message);
        Assert.Equal(1, game.OcrCalls);
    }

    [Fact]
    public async Task Losing_the_paired_tab_stops_without_using_ocr()
    {
        var game = new FakeGame();
        var engine = new QuestEngine(game, game, new FakeClock(),
            readBrowser: () => game.KeyPresses == 0 ? game.ReadBrowserDialog() : null);

        var result = await engine.RunAsync(MainFlow(3), new ScreenPoint(10, 10), CancellationToken.None);

        Assert.Equal(0, result.Completed);
        Assert.Single(game.PressedOn);
        Assert.Contains("ขาดการเชื่อมต่อ", result.Message);
        Assert.Equal(1, game.OcrCalls);
    }

    [Fact]
    public async Task Lost_key_press_is_retried()
    {
        var game = new FakeGame();
        game.DropPresses.Add(2); // third press never reaches the game
        var (engine, _) = Make(game);

        var result = await engine.RunAsync(MainFlow(1), new ScreenPoint(10, 10), CancellationToken.None);

        Assert.Equal(1, result.Completed);
        Assert.Equal(FakeGame.RookiePages.Length + 1, game.PressedOn.Count);
        Assert.Equal(FakeGame.RookiePages[2], game.PressedOn[3]); // pressed the same page again
    }

    [Fact]
    public async Task Last_page_is_never_pressed_twice_even_if_dialog_stays_open()
    {
        var game = new FakeGame { LagReads = 30 };
        var (engine, _) = Make(game);

        await engine.RunAsync(MainFlow(1), new ScreenPoint(10, 10), CancellationToken.None);

        Assert.Equal(1, game.PressedOn.Count(p => p == FakeGame.RookiePages[^1]));
        Assert.Equal(1, game.CompletedTurnIns);
    }

    [Fact]
    public async Task Changed_wording_stops_the_run()
    {
        var notEnough = new[] { FakeGame.RookiePages[0], FakeGame.RookiePages[1], "[1] ยังรวบรวมไม่ครบเลยนะ" };
        var game = new FakeGame(notEnough);
        var (engine, _) = Make(game);

        var result = await engine.RunAsync(MainFlow(5, string.Join("\n", FakeGame.RookiePages)),
                                           new ScreenPoint(10, 10), CancellationToken.None);

        Assert.Contains("ข้อความเปลี่ยน", result.Message);
        Assert.Equal(0, result.Completed);
    }

    [Fact]
    public async Task Dialog_closing_before_the_end_page_stops_the_run()
    {
        var shortDialog = new[] { FakeGame.RookiePages[0], "[1] ไว้คราวหน้านะ" };
        var game = new FakeGame(shortDialog) { StaysOpenUntilEmptyClick = false };
        var (engine, _) = Make(game);

        var result = await engine.RunAsync(MainFlow(5), new ScreenPoint(10, 10), CancellationToken.None);

        Assert.Contains("ปิดก่อนถึงหน้าสุดท้าย", result.Message);
    }

    [Fact]
    public async Task Missing_npc_stops_with_a_message()
    {
        var game = new FakeGame();
        var (engine, _) = Make(game);
        var cfg = MainFlow(1);
        cfg.Steps[0].Text = "Somebody Else";

        var result = await engine.RunAsync(cfg, new ScreenPoint(10, 10), CancellationToken.None);

        Assert.Contains("ไม่เจอ", result.Message);
        Assert.Empty(game.PressedOn);
    }
}
