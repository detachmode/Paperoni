using QuestPDF;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Paperoni.ImageProcessing;

internal sealed class PdfMerger
{
    static PdfMerger()
    {
        Settings.License = LicenseType.Community;
    }

    internal static byte[] MergeToPdf(IEnumerable<byte[]> images, string previewDirectory)
    {
        var document = Document.Create(container =>
        {
            foreach (var imageBytes in images)
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(1, Unit.Centimetre);
                    page.Content().Image(imageBytes).FitArea();
                });
            }
        });

        var pdf = document.GeneratePdf();
        Directory.CreateDirectory(previewDirectory);
        var page = 0;
        var settings = new ImageGenerationSettings { RasterDpi = 120, ImageFormat = ImageFormat.Jpeg };
        foreach (var bytes in document.GenerateImages(settings))
        {
            var path = Path.Combine(previewDirectory, $"{++page}.jpg");
            File.WriteAllBytes(path + ".tmp", bytes);
            File.Move(path + ".tmp", path, overwrite: true);
        }

        return pdf;
    }
}
