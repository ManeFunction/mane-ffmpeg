using ManeFfmpeg.Core.Ffmpeg;

namespace ManeFfmpeg.Core.Tests;

public class FfmpegVersionTests
{
    private static FfmpegTools Tools(string versionLine) =>
        new("ffmpeg", "ffprobe", versionLine, FfmpegLocator.ParseVersion(versionLine));

    [Theory]
    [InlineData("ffmpeg version n9.1 Copyright (c) 2000-2026 the FFmpeg developers")]
    [InlineData("ffmpeg version 9.1.0-full_build-www.gyan.dev Copyright (c) 2000-2026 the FFmpeg developers")]
    [InlineData("ffmpeg version 9.1.1 Copyright (c) 2000-2026 the FFmpeg developers")]
    public void Ffmpeg91HasTheAacHangAsAKnownIssue(string versionLine) =>
        Assert.Contains("AAC encoder can hang", Tools(versionLine).KnownIssue);

    [Theory]
    [InlineData("ffmpeg version 9.0.2 Copyright (c) 2000-2026 the FFmpeg developers")]
    [InlineData("ffmpeg version 8.0.1-3ubuntu2 Copyright (c) 2000-2025 the FFmpeg developers")]
    [InlineData("ffmpeg version 9.2 Copyright (c) 2000-2026 the FFmpeg developers")]
    [InlineData("ffmpeg version N-123456-gabcdef Copyright (c) 2000-2026 the FFmpeg developers")]
    public void OtherVersionsHaveNoKnownIssue(string versionLine) => Assert.Null(Tools(versionLine).KnownIssue);
}
