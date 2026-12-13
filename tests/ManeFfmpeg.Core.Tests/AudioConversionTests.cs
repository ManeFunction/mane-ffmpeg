using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Persistence;

namespace ManeFfmpeg.Core.Tests;

public class AudioConversionTests(FfmpegFixture media) : IClassFixture<FfmpegFixture>
{
    private static AudioConversionOptions Options(string formatId, int quality = -1, int? rate = null, int? channels = null,
        string? folder = null, int parallel = 3)
    {
        var format = AudioConversion.Find(formatId)!;
        return new AudioConversionOptions(format, format.Qualities[quality < 0 ? format.DefaultQuality : quality], rate, channels, folder, parallel);
    }

    [Fact]
    public void EveryFormatHasQualitiesAndAKnownDefault()
    {
        Assert.Equal(AudioConversion.Formats.Count, AudioConversion.Formats.Select(f => f.Id).Distinct().Count());
        foreach (var format in AudioConversion.Formats)
        {
            Assert.NotEmpty(format.Qualities);
            Assert.InRange(format.DefaultQuality, 0, format.Qualities.Count - 1);
        }
        foreach (var id in new[] { "flac", "mp3", "vorbis", "wav" })
            Assert.NotNull(AudioConversion.Find(id));
    }

    [Fact]
    public void ArgumentsMapTheChosenStreamAndApplyTheOptions()
    {
        var input = new AudioConversionInput("a", "/music/in.flac", 2, TimeSpan.FromSeconds(10));
        var args = AudioConversion.Arguments(input, Options("mp3", rate: 44100, channels: 2), "/music/in.mp3");
        var text = string.Join(' ', args);
        Assert.Contains("-i /music/in.flac -map 0:2", text);
        Assert.Contains("-c:a libmp3lame -q:a 2", text);
        Assert.Contains("-ar 44100 -ac 2", text);
        Assert.Equal("/music/in.mp3", args[^1]);
    }

    [Fact]
    public void PcmBitDepthPicksTheEncoder()
    {
        var input = new AudioConversionInput("a", "/music/in.mp3", 0, TimeSpan.FromSeconds(1));
        var args = AudioConversion.Arguments(input, Options("wav", quality: 1), "/music/in.wav");
        Assert.Contains("pcm_s24le", args);
        Assert.DoesNotContain("-ar", args);
    }

    [Theory]
    [InlineData("mp2", 16000, 160)]
    [InlineData("mp2", 24000, 160)]
    [InlineData("mp3", 8000, 64)]
    [InlineData("mp3", 12000, 64)]
    [InlineData("mp3", 22050, 160)]
    public void LowRatesOfferOnlyTheBitratesTheyAllow(string formatId, int rate, int max)
    {
        var format = AudioConversion.Find(formatId)!;
        Assert.Equal(max, format.MaxKbpsAt(rate));
        Assert.All(format.QualitiesAt(rate), q => Assert.True(q.Kbps is null || q.Kbps <= max, q.Label));
        Assert.Contains(format.QualitiesAt(rate), q => q.Kbps == max || (q.Kbps is null && formatId == "mp3"));
        Assert.Null(format.MaxKbpsAt(44100));
        Assert.Equal(format.Qualities, format.QualitiesAt(null));
    }

    [Fact]
    public void AsTheSourceLowersABitrateTheSourcesRateDoesntAllow()
    {
        var input = new AudioConversionInput("a", "/music/in.wav", 0, TimeSpan.FromSeconds(1), SampleRate: 22050);
        var args = AudioConversion.Arguments(input, Options("mp2", quality: 0), "/music/in.mp2");
        Assert.Contains("160k", args);
        Assert.DoesNotContain("384k", args);
        // A rate that allows it keeps it.
        Assert.Contains("384k", AudioConversion.Arguments(input, Options("mp2", quality: 0, rate: 48000), "/music/in.mp2"));
    }

    /// <summary>Every MP2 and MP3 quality offered at a low rate converts (MP2 refuses a bitrate the rate doesn't allow).</summary>
    [FfmpegFact]
    public async Task LowRateQualitiesConvert()
    {
        var tools = FfmpegFixture.Tools!;
        var info = await new Ffprobe(tools).ProbeAsync(media.Tone);
        var output = Path.Combine(media.Directory, "low-" + Guid.NewGuid().ToString("N")[..6]);
        var failures = new List<string>();
        foreach (var (id, rate) in new[] { ("mp2", 16000), ("mp2", 24000), ("mp3", 8000), ("mp3", 22050) })
        {
            var format = AudioConversion.Find(id)!;
            foreach (var quality in format.QualitiesAt(rate))
            {
                var options = new AudioConversionOptions(format, quality, rate, 1, output, 1);
                using var session = new ExportSession("Converting", "Test", _ => new MemoryStream());
                var report = await AudioConversion.ConvertAsync(
                    [new AudioConversionInput("x", media.Tone, info.AudioStreams[0].Index, info.Duration)], options, tools, session, null);
                failures.AddRange(report.Failures.Select(f => $"{id} {rate} / {quality.Label}: {f}"));
            }
        }
        Assert.Empty(failures);
    }

    [Fact]
    public void AFolderMustBeAFullPath()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(Path.GetFullPath(home), OutputNaming.FullFolderPath(" ~ "));
        Assert.Equal(Path.Join(home, "Music"), OutputNaming.FullFolderPath("~/Music"));
        Assert.Null(OutputNaming.FullFolderPath("Music"));
        Assert.Null(OutputNaming.FullFolderPath("./out"));
        Assert.Null(OutputNaming.FullFolderPath("  "));
        var full = Path.Combine(Path.GetTempPath(), "converted");
        Assert.Equal(full, OutputNaming.FullFolderPath(full + " "));
    }

    [Fact]
    public void ASavedChoiceComesBackAsTheSameOptions()
    {
        var options = Options("mp3", quality: 4, rate: 44100, channels: 1, folder: "/music/out", parallel: 1);
        var back = AudioConversion.FromChoice(AudioConversion.ToChoice(options));
        Assert.Equal(options, back);
        Assert.Null(AudioConversion.FromChoice(null));
        Assert.Null(AudioConversion.FromChoice(new AudioConversionChoice { FormatId = "gone" }));
    }

    [Fact]
    public void ASavedChoiceIsFittedToThisMachineAndItsRate()
    {
        // A quality the rate doesn't allow (or that's gone) becomes one it does; the count fits this machine's cores.
        var options = AudioConversion.FromChoice(new AudioConversionChoice
        {
            FormatId = "mp2", Quality = "384 kbps", SampleRate = 16000, Parallel = 1000,
        })!;
        Assert.True(options.Quality.Kbps <= 160);
        Assert.Equal(16000, options.SampleRate);
        Assert.Equal(AudioConversion.ParallelLimit, options.Parallel);
        Assert.InRange(AudioConversion.FitParallel(0), 1, 4);
        Assert.Equal("Level 5 (default)", AudioConversion.FromChoice(new AudioConversionChoice { FormatId = "flac", Quality = "gone" })!.Quality.Label);
    }

    [Fact]
    public void FormatsThatTakeAnyRateOfferTheCommonOnes()
    {
        Assert.Equal(AudioConversion.CommonRates, AudioConversion.Find("wav")!.OfferedSampleRates);
        Assert.Contains(24000, AudioConversion.CommonRates);
        Assert.Contains(176400, AudioConversion.CommonRates);
    }

    [Fact]
    public void ParsesEncodersWithTheirType()
    {
        const string text = """
            Encoders:
             V..... = Video
             A..... = Audio
             ------
             V....D libx264              libx264 H.264
             A....D flac                 FLAC (Free Lossless Audio Codec)
             A..X.D vorbis               Vorbis
            """;
        var encoders = FfmpegEncoders.Parse(text);
        Assert.Equal(["flac", "libx264", "vorbis"], encoders.Keys.Order());
        Assert.Equal(["flac", "vorbis"], encoders.Where(e => e.Value == EncoderType.Audio).Select(e => e.Key).Order());
    }

    [Fact]
    public void OutputNeverReplacesAFile()
    {
        var dir = Directory.CreateTempSubdirectory("mane-convert").FullName;
        try
        {
            var source = Path.Combine(dir, "song.wav");
            File.WriteAllText(source, "");
            File.WriteAllText(Path.Combine(dir, "song.flac"), "");
            Assert.Equal(Path.Combine(dir, "song-2.flac"), AudioConversion.OutputPathFor(source, Options("flac")));
            Assert.Equal(Path.Combine(dir, "out", "song.flac"), AudioConversion.OutputPathFor(source, Options("flac", folder: Path.Combine(dir, "out"))));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void AClaimHoldsItsNameUntilReleased()
    {
        var dir = Directory.CreateTempSubdirectory("mane-claim").FullName;
        try
        {
            string Pick() => OutputNaming.FreePath(dir, "song", "flac");
            var first = OutputNaming.Claim(Pick);
            var second = OutputNaming.Claim(Pick);
            Assert.Equal(Path.Combine(dir, "song.flac"), first);
            Assert.Equal(Path.Combine(dir, "song-2.flac"), second);
            Assert.Equal(0, new FileInfo(first).Length);

            File.WriteAllText(second, "written");
            OutputNaming.DeleteClaim(first);
            OutputNaming.DeleteClaim(second);
            Assert.False(File.Exists(first));
            Assert.True(File.Exists(second));
            Assert.Throws<ExportPlanException>(() => OutputNaming.Claim(() => Path.Combine(dir, "missing", "x", "song.flac")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>As many same-named files as can run at once each get a name of their own (claims are made on disk).</summary>
    [FfmpegFact]
    public async Task SameNamedFilesConvertingAtOnceNeverShareAnOutput()
    {
        var tools = FfmpegFixture.Tools!;
        var info = await new Ffprobe(tools).ProbeAsync(media.Tone);
        var output = Path.Combine(media.Directory, "same-" + Guid.NewGuid().ToString("N")[..6]);
        var inputs = Enumerable.Range(0, AudioConversion.MaxParallel)
            .Select(i => new AudioConversionInput($"f{i}", media.Tone, info.AudioStreams[0].Index, info.Duration)).ToList();
        using var session = new ExportSession("Converting", "Test", _ => new MemoryStream());
        var report = await AudioConversion.ConvertAsync(inputs, Options("wav", folder: output, parallel: AudioConversion.MaxParallel),
            tools, session, null);
        Assert.Empty(report.Failures);
        Assert.Equal(inputs.Count, report.Outputs.Distinct().Count());
        Assert.All(report.Outputs, o => Assert.True(new FileInfo(o).Length > 1000, o));
    }

    [FfmpegFact]
    public async Task ConvertsSeveralFilesAtOnce()
    {
        var tools = FfmpegFixture.Tools!;
        var info = await new Ffprobe(tools).ProbeAsync(media.Tone);
        var output = Path.Combine(media.Directory, "converted-" + Guid.NewGuid().ToString("N")[..6]);
        // The same file three times: each gets its own name, never one another's.
        var inputs = Enumerable.Range(0, 3)
            .Select(i => new AudioConversionInput($"f{i}", media.Tone, info.AudioStreams[0].Index, info.Duration)).ToList();
        var updates = new List<BatchUpdate>();
        using var session = new ExportSession("Converting", "Test", _ => new MemoryStream());
        var report = await AudioConversion.ConvertAsync(inputs, Options("flac", folder: output), tools, session,
            new SyncProgress<BatchUpdate>(u => { lock (updates) updates.Add(u); }));

        Assert.Empty(report.Failures);
        Assert.Equal(3, report.Outputs.Count);
        Assert.Equal(3, report.Outputs.Distinct().Count());
        foreach (var file in report.Outputs)
        {
            var converted = await new Ffprobe(tools).ProbeAsync(file);
            Assert.Equal("flac", converted.AudioStreams[0].Codec);
            Assert.InRange(converted.Duration.TotalSeconds, 2.9, 3.1);
        }
        lock (updates)
        {
            foreach (var input in inputs)
                Assert.Equal(BatchState.Succeeded, updates.Last(u => u.Id == input.Id).State);
        }
    }

    [FfmpegFact]
    public async Task AFailedFileDoesntStopTheOthers()
    {
        var tools = FfmpegFixture.Tools!;
        var info = await new Ffprobe(tools).ProbeAsync(media.Tone);
        var output = Path.Combine(media.Directory, "converted-" + Guid.NewGuid().ToString("N")[..6]);
        var inputs = new[]
        {
            new AudioConversionInput("good", media.Tone, info.AudioStreams[0].Index, info.Duration),
            new AudioConversionInput("bad", Path.Combine(media.Directory, "missing.wav"), 0, info.Duration),
        };
        using var session = new ExportSession("Converting", "Test", _ => new MemoryStream());
        var report = await AudioConversion.ConvertAsync(inputs, Options("mp3", folder: output), tools, session, null);

        Assert.Single(report.Outputs);
        Assert.Single(report.Failures);
        Assert.StartsWith("missing.wav:", report.Failures[0]);
        Assert.False(File.Exists(Path.Combine(output, "missing.mp3")));
    }

    /// <summary>Every format and quality the dialog offers really converts (with the encoders this ffmpeg has).</summary>
    [FfmpegFact]
    public async Task EveryFormatAndQualityConverts()
    {
        var tools = FfmpegFixture.Tools!;
        var encoders = await FfmpegEncoders.OfTypeAsync(tools, EncoderType.Audio);
        var info = await new Ffprobe(tools).ProbeAsync(media.Tone);
        var output = Path.Combine(media.Directory, "every-" + Guid.NewGuid().ToString("N")[..6]);
        var failures = new List<string>();
        foreach (var format in AudioConversion.Formats)
        for (var q = 0; q < format.Qualities.Count; q++)
        {
            if (!encoders.Contains(format.Qualities[q].Encoder))
                continue;
            var options = Options(format.Id, q, folder: output, rate: format.SampleRates?.Contains(48000) == false ? null : 48000, channels: 1);
            using var session = new ExportSession("Converting", "Test", _ => new MemoryStream());
            var run = AudioConversion.ConvertAsync(
                [new AudioConversionInput($"{format.Id}{q}", media.Tone, info.AudioStreams[0].Index, info.Duration)], options, tools, session, null);
            // A 3-second tone converts in well under a second: one that stalls is named instead of hanging the run.
            if (await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(60))) != run)
            {
                failures.Add($"{format.Id} / {format.Qualities[q].Label}: still running after 60 s");
                session.Cancel();
                if (await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(30))) != run)
                    failures.Add($"{format.Id} / {format.Qualities[q].Label}: didn't stop 30 s after cancel");
                continue;
            }
            var report = await run;
            failures.AddRange(report.Failures.Select(f => $"{format.Id} / {format.Qualities[q].Label}: {f}"));
        }
        Assert.Empty(failures);
    }

}
