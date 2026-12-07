using Hls2TlgrUploader.Configuration;
using Hls2TlgrUploader.Services;

namespace Hls2TlgrUploader.Tests.Services;

public class FfmpegServiceTests
{
    [Fact]
    public void CreateStartInfo_DefaultConfiguration_CopiesStreamsAndEnablesFastStart()
    {
        var startInfo = FfmpegService.CreateStartInfo(new ProcessingConfig(), "output with spaces.mp4");

        Assert.Equal("ffmpeg", startInfo.FileName);
        Assert.Equal(
            new[] { "-i", "pipe:0", "-f", "mp4", "-c", "copy", "-movflags", "+faststart", "output with spaces.mp4" },
            startInfo.ArgumentList.ToArray());
    }

    [Fact]
    public void CreateStartInfo_HevcConfiguration_UsesQualitySettingsAndSeekableMp4()
    {
        var config = new ProcessingConfig
        {
            EncodeHevc = true,
            HevcCrf = 19,
            HevcPreset = "slow",
            FfmpegPath = "/custom path/ffmpeg",
        };

        var startInfo = FfmpegService.CreateStartInfo(config, "output.mp4");

        Assert.Equal(config.FfmpegPath, startInfo.FileName);
        Assert.Equal(
            new[]
            {
                "-i", "pipe:0", "-f", "mp4",
                "-c:v", "libx265", "-preset", "slow", "-crf", "19",
                "-pix_fmt", "yuv420p", "-tag:v", "hvc1",
                "-force_key_frames", "expr:gte(t,n_forced*2)", "-forced-idr", "1",
                "-c:a", "copy", "-c:s", "copy", "-movflags", "+faststart", "output.mp4",
            },
            startInfo.ArgumentList.ToArray());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(52)]
    public void CreateStartInfo_InvalidHevcCrf_Throws(int crf)
    {
        var config = new ProcessingConfig { EncodeHevc = true, HevcCrf = crf };

        Assert.Throws<ArgumentOutOfRangeException>(() => FfmpegService.CreateStartInfo(config, "output.mp4"));
    }
}
