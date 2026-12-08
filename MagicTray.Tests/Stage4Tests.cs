using Xunit;

namespace MagicTray.Tests;

public class Stage4Tests
{
    [Fact]
    public void EasterEggForm_EncodeByte_EncodesAndDecodes8BitRegisterCorrectly()
    {
        Assert.Equal(0, EasterEggForm.EncodeByte([false, false, false, false, false, false, false, false]));
        Assert.Equal(255, EasterEggForm.EncodeByte([true, true, true, true, true, true, true, true]));
        Assert.Equal(170, EasterEggForm.EncodeByte([true, false, true, false, true, false, true, false]));
        Assert.Equal(85, EasterEggForm.EncodeByte([false, true, false, true, false, true, false, true]));
        Assert.Equal(1, EasterEggForm.EncodeByte([false, false, false, false, false, false, false, true]));
        Assert.Equal(128, EasterEggForm.EncodeByte([true, false, false, false, false, false, false, false]));
        Assert.Equal(-1, EasterEggForm.EncodeByte([true, false, true, false]));

        Assert.Equal([true, false, true, false, true, false, true, false], EasterEggForm.DecodeByte(170));
        Assert.Equal(170, EasterEggForm.EncodeByte(EasterEggForm.DecodeByte(170)));
    }

    [Fact]
    public void EasterEggForm_RelayLightsOut_GeneratesExactMinMovePuzzlesAndSolvesCleanly()
    {
        Assert.Equal(0xC0, EasterEggForm.GetRelayToggleMask(0));
        Assert.Equal(0xE0, EasterEggForm.GetRelayToggleMask(1));
        Assert.Equal(0x03, EasterEggForm.GetRelayToggleMask(7));
        Assert.Equal(0, EasterEggForm.GetRelayToggleMask(-1));
        Assert.Equal(0, EasterEggForm.GetRelayToggleMask(8));

        // Повторное нажатие того же тумблера полностью возвращает состояние назад.
        for (int idx = 0; idx < 8; idx++)
        {
            int state = 0b10110010;
            int moved = EasterEggForm.ApplyRelayMove(state, idx);
            Assert.NotEqual(state, moved);
            Assert.Equal(state, EasterEggForm.ApplyRelayMove(moved, idx));
        }

        Assert.Equal(0, EasterEggForm.GetMinRelayMovesToSolve(EasterEggForm.RelaySolvedState));
        Assert.Equal(-1, EasterEggForm.GetMinRelayMovesToSolve(-1));
        Assert.Equal(-1, EasterEggForm.GetMinRelayMovesToSolve(256));

        var rng = new Random(12345);
        for (int stage = 0; stage < 3; stage++)
        {
            int expectedMoves = stage + 2;
            Assert.Equal(expectedMoves, EasterEggForm.GetTargetRelayMovesForStage(stage));
            for (int k = 0; k < 25; k++)
            {
                int generated = EasterEggForm.GenerateRelayStage(stage, rng);
                Assert.NotEqual(EasterEggForm.RelaySolvedState, generated);
                Assert.Equal(expectedMoves, EasterEggForm.GetMinRelayMovesToSolve(generated));
            }
        }
    }

    [Fact]
    public void EasterEggForm_ChronographMilestones_CoverAllLanguagesAndEvaluateProximity()
    {
        foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.English, AppLanguage.Chinese })
        {
            var list = EasterEggForm.GetMilestonesForLanguage(lang);
            Assert.Equal(3, list.Count);
            Assert.Equal(3, list.Select(m => (m.Year, m.Month, m.Day)).Distinct().Count());
            foreach (var m in list)
            {
                _ = new DateOnly(m.Year, m.Month, m.Day);
                Assert.False(string.IsNullOrWhiteSpace(m.Clue));
                Assert.False(string.IsNullOrWhiteSpace(m.Title));
                Assert.False(string.IsNullOrWhiteSpace(m.Fact));
            }
        }

        var gagarin = EasterEggForm.GetMilestonesForLanguage(AppLanguage.Russian)[0];
        var rng = new Random(42);
        for (int i = 0; i < 15; i++)
        {
            var (d, m, y) = EasterEggForm.GenerateInitialChronographDate(gagarin, rng);
            Assert.NotEqual(gagarin.Day, d);
            Assert.NotEqual(gagarin.Month, m);
            Assert.NotEqual(gagarin.Year, y);
            Assert.InRange(y, 1880, 2030);
        }

        var exact = EasterEggForm.EvaluateChronographAttempt(gagarin, gagarin.Day, gagarin.Month, gagarin.Year);
        Assert.Equal((0, 0, 0, 1.0), exact);

        var earlier = EasterEggForm.EvaluateChronographAttempt(gagarin, gagarin.Day - 3, gagarin.Month - 1, gagarin.Year - 5);
        Assert.Equal((1, 1, 1), (earlier.DaySign, earlier.MonthSign, earlier.YearSign));

        var later = EasterEggForm.EvaluateChronographAttempt(gagarin, gagarin.Day + 5, gagarin.Month + 2, gagarin.Year + 10);
        Assert.Equal((-1, -1, -1), (later.DaySign, later.MonthSign, later.YearSign));

        var far = EasterEggForm.EvaluateChronographAttempt(gagarin, gagarin.Day + 12, gagarin.Month + 5, gagarin.Year + 35);
        Assert.True(earlier.SignalQuality > far.SignalQuality);
        Assert.True(later.SignalQuality > far.SignalQuality);
        Assert.True(earlier.SignalQuality < 1.0);
    }

    [Fact]
    public void EasterEggForm_StageHints_DifferAcrossAllThreeStages()
    {
        string idle = EasterEggForm.GetIdleHint();
        string s0 = EasterEggForm.GetHintForCurrentLanguage(0);
        string s1 = EasterEggForm.GetHintForCurrentLanguage(1);
        string s2 = EasterEggForm.GetHintForCurrentLanguage(2);

        Assert.False(string.IsNullOrWhiteSpace(idle));
        Assert.False(string.IsNullOrWhiteSpace(s0));
        Assert.NotEqual(s0, s1);
        Assert.NotEqual(s1, s2);
        Assert.NotEqual(s0, s2);
    }

    [Fact]
    public void EasterEggForm_PuzzleEditionId_ChangesWhenPuzzleDigestsChange()
    {
        string ed1 = EasterEggForm.ComputePuzzleEditionId(["aaa", "bbb", "ccc"]);
        string ed1Reordered = EasterEggForm.ComputePuzzleEditionId(["ccc", "aaa", "bbb"]);
        string ed2 = EasterEggForm.ComputePuzzleEditionId(["aaa", "bbb", "ddd"]);

        Assert.Equal(16, ed1.Length);
        Assert.Equal(ed1, ed1Reordered);
        Assert.NotEqual(ed1, ed2);
        Assert.Equal(16, EasterEggForm.CurrentPuzzleEditionId.Length);
    }

    [Fact]
    public void EasterEggForm_GetOrderedGames_PutsActiveLanguageGameFirstAndIncludesAll5()
    {
        var ru = EasterEggForm.GetOrderedGames(AppLanguage.Russian);
        Assert.Equal(5, ru.Length);
        Assert.Equal(EasterEggGame.FrameCatcher, ru[0]);

        var en = EasterEggForm.GetOrderedGames(AppLanguage.English);
        Assert.Equal(5, en.Length);
        Assert.Equal(EasterEggGame.BrickBreaker, en[0]);

        var zh = EasterEggForm.GetOrderedGames(AppLanguage.Chinese);
        Assert.Equal(5, zh.Length);
        Assert.Equal(EasterEggGame.JadeSnake, zh[0]);
    }
}
