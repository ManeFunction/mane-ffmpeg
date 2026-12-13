using ManeFfmpeg.Core.Ffmpeg;

namespace ManeFfmpeg.Core.Tests;

public class ImageFormatSupportTests
{
    private static ImageFormatSupport Of(params string[] encoders) => new(encoders.ToHashSet());

    [Fact]
    public void Missing_image_formats_are_named_and_unknown_encoders_miss_none()
    {
        Assert.Equal(["WebP", "JPEG XL"], Of("png", "mjpeg").Missing.Select(f => f.Name));
        Assert.Equal("WebP or JPEG XL", Of("png", "mjpeg").MissingNames);
        Assert.Equal(["JPEG XL"], Of("libwebp").Missing.Select(f => f.Name));
        Assert.True(Of("libwebp", "libjxl").WritesAll);
        Assert.Empty(Of().Missing);
        Assert.False(Of().WritesAll);
    }

    [Fact]
    public void Only_full_build_formats_count_as_missing()
    {
        var support = Of("png");
        Assert.False(support.Writes(FrameExport.Find("jpeg")!));
        Assert.DoesNotContain(support.Missing, f => f.Id == "jpeg");
        Assert.True(Of().Writes(FrameExport.Find("jxl")!));
    }
}
