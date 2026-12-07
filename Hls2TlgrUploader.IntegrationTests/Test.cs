using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Hls2TlgrUploader.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Telegram.Bot;
using Telegram.Bot.Types.Enums;
using Xunit.Abstractions;

namespace Hls2TlgrUploader.IntegrationTests;

/// <summary>
/// Integration tests.
/// </summary>
public class Test(ITestOutputHelper output)
{
    /// <summary>
    /// Publish video and check the result.
    /// </summary>
    /// <returns>Returns task.</returns>
    [Fact]
    public async Task PublishVideo()
    {
        long originalSize = await PublishAndVerifyVideo(false);
        long hevcSize = await PublishAndVerifyVideo(true);

        double ratio = (double)hevcSize / originalSize;
        output.WriteLine($"Stream copy: {originalSize:N0} bytes; HEVC: {hevcSize:N0} bytes.");
        output.WriteLine($"HEVC/original ratio: {ratio:P1}; size reduction: {1 - ratio:P1}.");
        // CRF targets quality, not a particular file size. Report the ratio rather than imposing a size threshold.
    }

    private async Task<long> PublishAndVerifyVideo(bool encodeHevc)
    {
        using var provider = GetServiceProvider(encodeHevc);
        var service = provider.GetRequiredService<IVideoUploadingService>();
        var telegramBotClient = provider.GetRequiredService<ITelegramBotClient>();
        string mode = encodeHevc ? "HEVC" : "Original";
        string caption = $"E2E: {mode}";
        bool keep = string.Equals(
            Environment.GetEnvironmentVariable("KEEP_TEST_VIDEOS"),
            "true",
            StringComparison.OrdinalIgnoreCase);

        var message = await service.CopyToTelegramAsync(
            GetUris(), GetThumbnail(), caption, CancellationToken.None);

        try
        {
            Assert.NotNull(message);
            Assert.Equal(caption, message.Caption);
            Assert.True(message.MessageId > 0);
            Assert.Equal(message.Date, DateTime.UtcNow, TimeSpan.FromMinutes(1));

            Assert.Equal(MessageType.Video, message.Type);
            Assert.NotNull(message.Video);
            Assert.NotNull(message.Video.FileId);
            Assert.InRange(message.Video.Duration, 11, 13);
            Assert.Equal("file", message.Video.FileName);
            Assert.Equal(1920, message.Video.Width);
            Assert.Equal(1080, message.Video.Height);
            Assert.Equal("video/mp4", message.Video.MimeType);
            Assert.True(message.Video.FileSize is > 0);

            Assert.NotNull(message.Video.Thumbnail);
            Assert.NotNull(message.Video.Thumbnail.FileId);
            Assert.Equal(300, message.Video.Thumbnail.Width);
            Assert.Equal(300, message.Video.Thumbnail.Height);

            output.WriteLine($"{mode}: message {message.MessageId}, {message.Video.FileSize:N0} bytes.");
            var file = await telegramBotClient.GetFile(message.Video.FileId);
            Assert.False(string.IsNullOrWhiteSpace(file.FilePath));

            string path = Path.Combine(Path.GetTempPath(), $"telegram-e2e-{Guid.NewGuid():N}.mp4");
            try
            {
                await using (var stream = File.Create(path))
                {
                    await telegramBotClient.DownloadFile(file.FilePath!, stream);
                }

                await VerifyCodec(path, encodeHevc);
            }
            finally
            {
                File.Delete(path);
            }

            return Convert.ToInt64(message.Video.FileSize, CultureInfo.InvariantCulture);
        }
        finally
        {
            if (!keep)
            {
                await telegramBotClient.DeleteMessage(message.Chat.Id, message.MessageId);
            }
        }
    }

    private static async Task VerifyCodec(string path, bool encodeHevc)
    {
        var info = new ProcessStartInfo
        {
            FileName = "ffprobe",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in new[]
                 {
                     "-v", "error", "-select_streams", "v:0", "-show_entries",
                     "stream=codec_name,codec_tag_string,pix_fmt", "-of", "json", path,
                 })
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info) ?? throw new InvalidOperationException("Failed to start ffprobe.");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill();
            }

            throw;
        }

        string errors = await stderr;
        Assert.True(process.ExitCode == 0, errors);
        using var json = JsonDocument.Parse(await stdout);
        var video = json.RootElement.GetProperty("streams")[0];
        Assert.Equal(encodeHevc ? "hevc" : "h264", video.GetProperty("codec_name").GetString());
        if (encodeHevc)
        {
            Assert.Equal("hvc1", video.GetProperty("codec_tag_string").GetString());
            Assert.Equal("yuv420p", video.GetProperty("pix_fmt").GetString());
        }
    }

    private static ServiceProvider GetServiceProvider(bool encodeHevc)
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile("appsettings.json")
            .AddEnvironmentVariables()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Processing:EncodeHevc"] = encodeHevc ? "true" : "false",
            })
            .Build();

        var serviceCollection = new ServiceCollection();
        serviceCollection.AddHls2TlgrUploader(configuration);
        serviceCollection.AddLogging();
        serviceCollection.AddHttpClient();

        return serviceCollection.BuildServiceProvider();
    }

    private static Uri[] GetUris()
    {
        const string baseUrl =
            "https://devstreaming-cdn.apple.com/videos/streaming/examples/img_bipbop_adv_example_ts/v9/fileSequence{0}.ts";

        return Enumerable.Range(0, 2)
            .Select(i => new Uri(string.Format(CultureInfo.InvariantCulture, baseUrl, i)))
            .ToArray();
    }

    private static async Task<Stream> GetThumbnail()
    {
        var jpgExample = new Uri("https://upload.wikimedia.org/wikipedia/en/a/a9/Example.jpg");
        var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("Hls2TlgrUploader.IntegrationTests", "1.0"));
        var response = await client.GetAsync(jpgExample);
        return await response.Content.ReadAsStreamAsync();
    }
}
