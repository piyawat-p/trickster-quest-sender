using TricksterQuestSender.Core;
using Xunit;

namespace TricksterQuestSender.Core.Tests;

public class AccessibilityTests
{
    [Fact]
    public void Uses_only_the_visible_enabled_button_number_one()
    {
        var session = Guid.NewGuid();
        var page = AccessibleQuestDialog.Read(session, true, true,
        [
            new("Rookie G", false, true, true),
            new("[1] แค่ข้อความ", false, true, true),
            new("[1] ถูกซ่อน", true, true, false),
            new("[1] ยังไม่พร้อม", true, false, true),
            new("[10] ตัวเลือกอื่น", true, true, true),
            new("[1] ทำ [เควส]", true, true, true),
        ]);
        Assert.Equal("[1] ทำ [เควส]", page.Option);
        Assert.Equal("Rookie G", page.Lines[0]);
        Assert.Empty(AccessibleQuestDialog.Read(session, true, false, []).Option);
        Assert.Empty(AccessibleQuestDialog.Read(session, true, true,
            [new("[1] หนึ่ง", true, true, true), new("[1] อีกปุ่ม", true, true, true)]).Option);
    }

    [Fact]
    public void Page_identity_ignores_animated_text_and_updates_when_choices_change()
    {
        var session = Guid.NewGuid();
        BrowserDialog Read(string body, string choice) => AccessibleQuestDialog.Read(session, true, true,
            [new(body, false, true, true), new(choice, true, true, true)]);

        Assert.Equal(Read("ข้อ", "[1] ทำเควส").Signature, Read("ข้อความ", "[1] ทำเควส").Signature);
        Assert.NotEqual(Read("ข้อความ", "[1] ทำเควส").Signature, Read("ข้อความ", "[1] รับเควส").Signature);
    }

    [Fact]
    public async Task Captured_points_complete_multiple_rounds_using_only_accessible_choices()
    {
        var game = new FakeGame();
        var config = QuestConfig.CreateThirdFloor(capturedNpc: true);
        config.Unlimited = false;
        config.Loops = 2;
        config.JitterMs = 0;
        config.Steps[0].X = FakeGame.NpcLabel.X;
        config.Steps[0].Y = FakeGame.NpcLabel.Y - 35;
        config.Steps[2].X = 200;
        config.Steps[2].Y = 200;
        var engine = new QuestEngine(game, screen: null, new FakeClock(), useAccessibility: true,
            readBrowser: () =>
            {
                var visible = game.ReadBrowserDialog();
                return AccessibleQuestDialog.Read(visible.Session, visible.Focused, visible.Open,
                    [new(visible.Option, true, true, true)]);
            });

        var result = await engine.RunAsync(config, default, CancellationToken.None);

        Assert.Equal(2, result.Completed);
        Assert.Equal(FakeGame.RookiePages.Concat(FakeGame.RookiePages), game.PressedOn);
        Assert.Equal(0, game.OcrCalls);
    }
}
