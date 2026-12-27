using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenCvSharp;
using Paperoni.Contract;
using Paperoni.ImageProcessing;
using Paperoni.Pdf;
using UglyToad.PdfPig;

namespace Paperoni.Tests;

public class CroppingTests
{
    [Fact]
    public async Task CreatePdf_UsesAlbumMetadataAndIgnoresGeneratedImages()
    {
        var tempBase = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var albumId = 42;
        var workDir = Path.Combine(tempBase, albumId.ToString());
        Directory.CreateDirectory(workDir);

        var assemblyDir = Path.GetDirectoryName(typeof(CroppingTests).Assembly.Location)!;
        var sourceImage = Path.Combine(assemblyDir, "Images", "red.png");
        File.Copy(sourceImage, Path.Combine(workDir, "1.png"));
        File.Copy(sourceImage, Path.Combine(workDir, "1_ai_qwen3.6-plus.jpg"));

        var workingDirectory = new WorkingDirectory { PaperoniWorkingDirectory = tempBase };
        await workingDirectory.WriteData(albumId,
            new PipelineResult("Metadata Photo Filter", new Dictionary<string, object>()));
        await workingDirectory.WriteData(albumId, new MetaData { AlbumId = albumId, PageIds = [1] });

        var config = new ConfigurationBuilder().Build();

        var services = new ServiceCollection();
        services.AddSingleton(workingDirectory);
        services.AddImageProcessing(config);
        services.AddPdf();
        services.AddLogging();

        await using var sp = services.BuildServiceProvider();
        var pdfCreator = sp.GetRequiredService<IPdfCreator>();

        await pdfCreator.CreatePdf(albumId);

        using var pdf = PdfDocument.Open(Path.Combine(workDir, "Metadata Photo Filter.pdf"));
        Assert.Equal(1, pdf.NumberOfPages);
        var decision = await File.ReadAllTextAsync(Path.Combine(workDir, "1.cropDecision.json"));
        using var artifact = JsonDocument.Parse(decision);
        Assert.Equal("NoCrop", artifact.RootElement.GetProperty("finalStrategy").GetString());
    }

    [Fact]
    public async Task AutoCorrect_DoesNotAutoCropWhenNoCornersAreProvided()
    {
        var workDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(workDir);
        try
        {
            using var photo = new Mat(1000, 800, MatType.CV_8UC3, Scalar.All(45));
            Cv2.Rectangle(photo, new Point(100, 75), new Point(700, 925), Scalar.All(240), -1);
            var imagePath = Path.Combine(workDir, "1001.png");
            await File.WriteAllBytesAsync(imagePath, photo.ToBytes());

            // Confirm the image has a detectable document boundary (used by frontend /corners),
            // yet backend AutoCorrect leaves it uncropped when no manual corners are passed.
            Assert.NotNull(PageCorners.Detect(await File.ReadAllBytesAsync(imagePath)));

            var services = new ServiceCollection();
            services.AddImageProcessing(new ConfigurationBuilder().Build());
            services.AddLogging();
            await using var sp = services.BuildServiceProvider();
            var processor = sp.GetRequiredService<IImageProcessor>();

            var result = await processor.AutoCorrect([imagePath], new MetaData { AlbumId = 1, PageIds = [1001] },
                workDir);

            using var output = Cv2.ImDecode(Assert.Single(result), ImreadModes.Color);
            Assert.Equal(800, output.Width);
            Assert.Equal(1000, output.Height);

            var decision = await File.ReadAllTextAsync(Path.Combine(workDir, "1001.cropDecision.json"));
            using var artifact = JsonDocument.Parse(decision);
            Assert.Equal("NoCrop", artifact.RootElement.GetProperty("finalStrategy").GetString());
            Assert.Equal("No corners provided", artifact.RootElement.GetProperty("reason").GetString());
        }
        finally
        {
            if (Directory.Exists(workDir))
            {
                Directory.Delete(workDir, true);
            }
        }
    }
}
