using Xunit;

namespace MagicTray.Tests;

public class Stage4Tests
{
    [Fact]
    public void EasterEggForm_EncodeByte_Encodes8BitRegisterCorrectly()
    {
        Assert.Equal(0, EasterEggForm.EncodeByte([false, false, false, false, false, false, false, false]));
        Assert.Equal(255, EasterEggForm.EncodeByte([true, true, true, true, true, true, true, true]));
        Assert.Equal(170, EasterEggForm.EncodeByte([true, false, true, false, true, false, true, false]));
        Assert.Equal(85, EasterEggForm.EncodeByte([false, true, false, true, false, true, false, true]));
        Assert.Equal(1, EasterEggForm.EncodeByte([false, false, false, false, false, false, false, true]));
        Assert.Equal(128, EasterEggForm.EncodeByte([true, false, false, false, false, false, false, false]));
        Assert.Equal(-1, EasterEggForm.EncodeByte([true, false, true, false]));
    }

    [Fact]
    public void EasterEggForm_MultiStageMatcher_RejectsInvalidAndRandomInputs()
    {
        Assert.False(EasterEggForm.MatchStage1(-1));
        Assert.False(EasterEggForm.MatchStage1(256));
        Assert.False(EasterEggForm.MatchStage1(0));
        Assert.False(EasterEggForm.MatchStage1(255));

        Assert.False(EasterEggForm.MatchStage2(-1, 0));
        Assert.False(EasterEggForm.MatchStage2(0, 256));
        Assert.False(EasterEggForm.MatchStage2(1, 2));

        Assert.Null(EasterEggForm.MatchStage3(-1, 0, 0));
        Assert.Null(EasterEggForm.MatchStage3(0, 0, 256));
        Assert.Null(EasterEggForm.MatchStage3(0, 0, 0));
        Assert.Null(EasterEggForm.MatchStage3(1, 2, 3));

        // Проверка детерминированности цепочки хэшей (без раскрытия секретных кодов).
        string h1 = EasterEggForm.ComputeStageDigest(1, 42);
        string h2 = EasterEggForm.ComputeStageDigest(1, 42);
        Assert.Equal(64, h1.Length);
        Assert.Equal(h1, h2);
        Assert.NotEqual(h1, EasterEggForm.ComputeStageDigest(1, 43));
        Assert.NotEqual(
            EasterEggForm.ComputeStageDigest(2, 10, 20),
            EasterEggForm.ComputeStageDigest(2, 20, 10));
        Assert.NotEqual(
            EasterEggForm.ComputeStageDigest(3, 1, 2, 3),
            EasterEggForm.ComputeStageDigest(3, 1, 3, 2));
    }

    [Fact]
    public void EasterEggForm_StageHints_DifferAcrossAllThreeStages()
    {
        string s0 = EasterEggForm.GetHintForCurrentLanguage(0);
        string s1 = EasterEggForm.GetHintForCurrentLanguage(1);
        string s2 = EasterEggForm.GetHintForCurrentLanguage(2);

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
