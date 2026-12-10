using System.Drawing;
using System.Runtime.ExceptionServices;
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
    public void EasterEggForm_UnifiedMatcher_RejectsInvalidAndRandomTriplesAndIsOrderSensitive()
    {
        Assert.Null(EasterEggForm.MatchUnifiedCode(-1, 0, 0));
        Assert.Null(EasterEggForm.MatchUnifiedCode(0, 256, 0));
        Assert.Null(EasterEggForm.MatchUnifiedCode(0, 0, 256));
        Assert.Null(EasterEggForm.MatchUnifiedCode(0, 0, 0));
        Assert.Null(EasterEggForm.MatchUnifiedCode(1, 2, 3));
        Assert.Null(EasterEggForm.MatchUnifiedCode(255, 255, 255));

        string d1 = EasterEggForm.ComputeUnifiedDigest(10, 20, 30);
        string d2 = EasterEggForm.ComputeUnifiedDigest(10, 20, 30);
        Assert.Equal(64, d1.Length);
        Assert.Equal(d1, d2);
        Assert.NotEqual(d1, EasterEggForm.ComputeUnifiedDigest(20, 10, 30));
        Assert.NotEqual(d1, EasterEggForm.ComputeUnifiedDigest(10, 20, 31));
    }

    [Fact]
    public void EasterEggForm_ScatteredClues_AreSilentOnSwitchesAndDistinctAcross3Locations()
    {
        Assert.Equal("AUX-8", EasterEggForm.GetLockedSwitchHint());

        string c0 = EasterEggForm.GetScatteredClue(0);
        string c1 = EasterEggForm.GetScatteredClue(1);
        string c2 = EasterEggForm.GetScatteredClue(2);

        Assert.Contains("[I/III]", c0);
        Assert.Contains("[II/III]", c1);
        Assert.Contains("[III/III]", c2);
        Assert.NotEqual(c0, c1);
        Assert.NotEqual(c1, c2);
        Assert.NotEqual(c0, c2);

        foreach (string c in new[] { c0, c1, c2 })
        {
            Assert.DoesNotContain("8 бит", c);
            Assert.DoesNotContain("8-bit", c);
            Assert.DoesNotContain("Поехали", c);
            Assert.DoesNotContain("ДД", c);
            Assert.DoesNotContain("ММ", c);
            Assert.DoesNotContain("ГГ", c);
            Assert.DoesNotContain("DD", c);
            Assert.DoesNotContain("MM", c);
            Assert.DoesNotContain("YY", c);
        }
    }

    [Fact]
    public void EasterEggForm_DeclassifiedArchives_AllFitAtPixelMetrics()
    {
        var archives = EasterEggForm.GetArchives();
        Assert.Equal(3, archives.Count);
        Assert.Equal(3, archives.Select(a => a.Language).Distinct().Count());
        foreach (var a in archives)
        {
            Assert.False(string.IsNullOrWhiteSpace(a.Quote));
            Assert.False(string.IsNullOrWhiteSpace(a.Title));
            Assert.False(string.IsNullOrWhiteSpace(a.Fact));

            var sampleMilestone = new EasterEggForm.ScienceMilestone(
                a.Language,
                31,
                12,
                a.Century + 99,
                a.Quote,
                a.Title,
                a.Fact);
            Assert.True(EasterEggForm.VerifyDossierTextFits(sampleMilestone), $"Dossier layout overflow for {a.Language}");
        }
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

    [Fact]
    public void EasterEggForm_ConsoleLayoutAndAll5Games_FitAcrossLanguagesAndDpiScales()
    {
        var cases = new (float DpiScale, Size WorkingArea)[]
        {
            (1.00f, new Size(1920, 1080)),
            (1.25f, new Size(1600, 900)),
            (1.50f, new Size(2560, 1600)),
            (1.67f, new Size(2560, 1600)),
            (1.75f, new Size(2560, 1600)),
            (2.00f, new Size(3072, 1920)),
            (2.00f, new Size(3840, 2160))
        };

        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.English, AppLanguage.Chinese })
                {
                    var langCases = lang == AppLanguage.Russian
                        ? new[] { cases[0], cases[2], cases[3], cases[6] }
                        : new[] { cases[0], cases[6] };
                    foreach (var (dpiScale, wa) in langCases)
                    {
                        var (allFit, failureDetails) = EasterEggForm.VerifyConsoleLayoutAtScale(lang, dpiScale, wa);
                        Assert.True(allFit, failureDetails);
                    }
                }
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
            ExceptionDispatchInfo.Capture(captured).Throw();
    }

    [Fact]
    public void EasterEggForm_RetroSoundWav_IsValidPcmWithoutClicksOrClipping()
    {
        foreach (var (startHz, endHz, requestedMs) in new[]
        {
            (880, 1046, 30),
            (1180, 480, 75),
            (240, 110, 170)
        })
        {
            byte[] wav = EasterEggForm.RetroSoundEngine.BuildRetroToneWav(startHz, endHz, requestedMs);
            Assert.True(wav.Length >= 44 + 2 * (44100 * 65 / 1000));
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
            Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
            Assert.Equal("fmt ", System.Text.Encoding.ASCII.GetString(wav, 12, 4));
            Assert.Equal("data", System.Text.Encoding.ASCII.GetString(wav, 36, 4));

            short format = BitConverter.ToInt16(wav, 20);
            short channels = BitConverter.ToInt16(wav, 22);
            int sampleRate = BitConverter.ToInt32(wav, 24);
            short bitsPerSample = BitConverter.ToInt16(wav, 34);
            int dataBytes = BitConverter.ToInt32(wav, 40);

            Assert.Equal((short)1, format);
            Assert.Equal((short)1, channels);
            Assert.Equal(44100, sampleRate);
            Assert.Equal((short)16, bitsPerSample);
            Assert.Equal(wav.Length - 44, dataBytes);

            int sampleCount = dataBytes / 2;
            int maxAbs = 0;
            for (int i = 0; i < sampleCount; i++)
            {
                short s = BitConverter.ToInt16(wav, 44 + i * 2);
                int abs = Math.Abs((int)s);
                if (abs > maxAbs) maxAbs = abs;
                if (i < 4 || i >= sampleCount - 4)
                    Assert.True(abs < 600, $"Edge sample {i}/{sampleCount} too loud ({abs}), may click");
            }

            Assert.InRange(maxAbs, 2000, 12000);
        }
    }

    [Fact]
    public void SettingsBackupService_DisplayMetrics_CapturesAndFormatsPhysicalResolutionAndScale()
    {
        var live = SettingsBackupService.CaptureDisplayMetrics();
        Assert.NotEmpty(live);
        foreach (var d in live)
        {
            Assert.True(d.PhysicalWidth > 0 && d.PhysicalHeight > 0);
            Assert.True(d.ScalePercent >= 100);
        }

        string formatted = SettingsBackupService.FormatDisplayMetricsSummary(
        [
            new SettingsBackupService.DisplayMetricInfo("DISPLAY2", true, 3072, 1920, 1536, 960, 200, 165),
            new SettingsBackupService.DisplayMetricInfo("DISPLAY1", false, 1920, 1080, 1920, 1080, 100, 60)
        ]);
        Assert.Equal("DISPLAY2*:3072x1920@200%/165Hz, DISPLAY1:1920x1080@100%/60Hz", formatted);
    }

    [Fact]
    public void WindowsClipboardHistoryBridge_IsTextTruncated_DetectsLongLinesAndLongStrings()
    {
        Assert.False(WindowsClipboardHistoryBridge.IsTextTruncated("short snippet"));
        Assert.False(WindowsClipboardHistoryBridge.IsTextTruncated("line1\nline2\nline3\nline4\nline5"));
        Assert.True(WindowsClipboardHistoryBridge.IsTextTruncated("line1\nline2\nline3\nline4\nline5\nline6"));
        Assert.True(WindowsClipboardHistoryBridge.IsTextTruncated(new string('A', 400)));
    }

    [Fact]
    public void EasterEggForm_RetroSoundMixer_PolyphonicRapidFireNeverDropsOrClips()
    {
        var voices = new List<EasterEggForm.RetroSoundEngine.SynthVoice>();
        for (int i = 0; i < 8; i++)
        {
            voices.Add(new EasterEggForm.RetroSoundEngine.SynthVoice
            {
                StartFreqHz = 1180 - i * 40,
                EndFreqHz = 480 - i * 20,
                TotalSamples = 44100 * 90 / 1000,
                Volume = i % 2 == 0 ? 0.24f : 0.19f
            });
        }

        var block = new short[882]; // 20ms block
        for (int b = 0; b < 4; b++)
        {
            EasterEggForm.RetroSoundEngine.MixVoicesBlock(voices, block);
            int maxAbs = 0;
            foreach (short s in block)
            {
                int abs = Math.Abs((int)s);
                if (abs > maxAbs) maxAbs = abs;
                Assert.True(abs < short.MaxValue, $"Hard clipping detected in block {b}: {s}");
            }
            Assert.True(maxAbs > 1000, $"Expected continuous audio output in block {b}, got maxAbs={maxAbs}");
        }
    }

    [Fact]
    public void EasterEggForm_SnakeDirectionQueue_BuffersRapidTurnsAndBlocksReversal()
    {
        var queue = new Queue<Point>();
        var currentRight = new Point(1, 0);

        Assert.False(EasterEggForm.TryEnqueueSnakeDirection(queue, currentRight, new Point(-1, 0)));
        Assert.False(EasterEggForm.TryEnqueueSnakeDirection(queue, currentRight, new Point(1, 0)));

        Assert.True(EasterEggForm.TryEnqueueSnakeDirection(queue, currentRight, new Point(0, 1)));
        Assert.False(EasterEggForm.TryEnqueueSnakeDirection(queue, currentRight, new Point(0, 1)));
        Assert.True(EasterEggForm.TryEnqueueSnakeDirection(queue, currentRight, new Point(-1, 0)));
        Assert.True(EasterEggForm.TryEnqueueSnakeDirection(queue, currentRight, new Point(0, -1)));
        Assert.False(EasterEggForm.TryEnqueueSnakeDirection(queue, currentRight, new Point(1, 0)));

        Assert.Equal([new Point(0, 1), new Point(-1, 0), new Point(0, -1)], queue.ToArray());
    }

    [Fact]
    public void HardwareSettings_AuxBestScores_RoundTripsAndIgnoresMalformedOrNonPositive()
    {
        Assert.Null(HardwareSettings.SerializeAuxBestScores(new Dictionary<EasterEggGame, int>()));
        Assert.Null(HardwareSettings.SerializeAuxBestScores(new Dictionary<EasterEggGame, int>
        {
            [EasterEggGame.FrameCatcher] = 0,
            [EasterEggGame.SpaceShield] = -5
        }));
        Assert.Empty(HardwareSettings.ParseAuxBestScores(null));
        Assert.Empty(HardwareSettings.ParseAuxBestScores("bad;FrameCatcher=0;Unknown=99;JadeSnake=abc"));

        var input = new Dictionary<EasterEggGame, int>
        {
            [EasterEggGame.FrameCatcher] = 42,
            [EasterEggGame.TetraBlock] = 1800,
            [EasterEggGame.SpaceShield] = 650
        };
        string? raw = HardwareSettings.SerializeAuxBestScores(input);
        Assert.False(string.IsNullOrWhiteSpace(raw));

        var parsed = HardwareSettings.ParseAuxBestScores(raw);
        Assert.Equal(3, parsed.Count);
        Assert.Equal(42, parsed[EasterEggGame.FrameCatcher]);
        Assert.Equal(1800, parsed[EasterEggGame.TetraBlock]);
        Assert.Equal(650, parsed[EasterEggGame.SpaceShield]);
    }

    [Fact]
    public void EasterEggForm_SoundButtonAndEnterRestart_DoesNotToggleSoundAndCelebratesRecord()
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var form = EasterEggForm.CreateForTests(EasterEggGame.FrameCatcher, seedBestScore: 20);
                form.ClickSoundButtonForTests();
                Assert.True(form.SoundEnabledForTests);

                form.SetScoreAndAdvanceForTests(15);
                Assert.False(form.NewBestCelebratedForTests);
                Assert.Equal(20, form.BestScoreForTests);

                form.SetScoreAndAdvanceForTests(25);
                Assert.True(form.NewBestCelebratedForTests);
                Assert.True(form.NewBestBannerTicksForTests > 0);
                Assert.Equal(25, form.BestScoreForTests);

                using (var bmp = new Bitmap(580, 456))
                using (var g = Graphics.FromImage(bmp))
                    form.RenderFrameToGraphics(g);

                form.SetScoreAndAdvanceForTests(25, gameOver: true);
                Assert.True(form.IsGameOverForTests);

                bool handled = form.SimulateCmdKeyForTests(System.Windows.Forms.Keys.Enter);
                Assert.True(handled);
                Assert.False(form.IsGameOverForTests);
                Assert.True(form.SoundEnabledForTests);
                Assert.Equal(25, form.BestScoreForTests);
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
            ExceptionDispatchInfo.Capture(captured).Throw();
    }
}
