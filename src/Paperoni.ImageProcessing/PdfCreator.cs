using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using Paperoni.Contract;
using static Paperoni.Diagnostics.ActivityExtensions;

namespace Paperoni.ImageProcessing;

internal sealed class PdfCreator(
    ILogger<PdfCreator> logger,
    WorkingDirectory workingDirectory,
    ImageProcessingOptions imageProcessingOptions,
    CroppingOptions croppingOptions) : IPdfCreator
{
    private const int MaxProcessingLongSide = 2800;
    private static readonly JsonSerializerOptions s_jsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    static PdfCreator()
    {
        s_jsonOptions.Converters.Add(new JsonStringEnumConverter());
    }

    public async Task CreatePdf(int messageId, Func<string, Task>? statusCallback = null,
        CancellationToken cancellationToken = default)
    {
        await Tracer.TraceAsync<PdfCreator>(async scope =>
        {
            var sw = Stopwatch.StartNew();

            var downloadPath = workingDirectory.RequireWorkingDirectory(messageId);
            var aiResult = await workingDirectory.GetData<PipelineResult>(messageId, cancellationToken);
            ArgumentNullException.ThrowIfNull(aiResult);

            var metadata = await workingDirectory.GetData<MetaData>(messageId, cancellationToken);
            var originalImages = FileHelpers.AlbumPages(downloadPath, metadata);
            scope.SetTag("imageCount", originalImages.Count);
            scope.SetTag("title", aiResult.Filename);

            var correctionMode = metadata?.KeepOriginal == true
                ? ImageCorrectionMode.None
                : imageProcessingOptions.CorrectionMode;
            var processedData = await AutoCorrect(originalImages, metadata, downloadPath, statusCallback, croppingOptions.Mode, correctionMode,
                cancellationToken);

            var pdfBytes = PdfMerger.MergeToPdf(processedData,
                Path.Combine(downloadPath, AlbumFiles.PreviewDirectory));
            var pdfPath = Path.Combine(downloadPath, $"{aiResult.Filename}{FileExtensions.Pdf}");

            var tempPdfPath = pdfPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(tempPdfPath, pdfBytes, cancellationToken);
                File.Move(tempPdfPath, pdfPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPdfPath))
                {
                    File.Delete(tempPdfPath);
                }
            }
            sw.Stop();

            scope.SetTag("file", Path.GetFileName(pdfPath));
            scope.SetTag("sizeKb", pdfBytes.Length / 1024);
            scope.SetTag("pages", originalImages.Count);
            scope.SetTag("latencySec", sw.Elapsed.TotalSeconds);

            logger.PdfCreated(Path.GetFileName(pdfPath), pdfBytes.Length / 1024,
                originalImages.Count, sw.Elapsed.TotalSeconds);
        });
    }

    private async Task<List<byte[]>> AutoCorrect(List<string> originalImages, MetaData? metadata, string workingDirectoryPath,
        Func<string, Task>? statusCallback, CroppingMode mode, ImageCorrectionMode correctionMode,
        CancellationToken cancellationToken)
    {
        using var workers = new SemaphoreSlim(Math.Clamp(Environment.ProcessorCount, 1, 4));
        var tasks = originalImages.Select((imageFile, index) => Tracer.TraceAsync<PdfCreator, byte[]>(async scope =>
        {
            await workers.WaitAsync(cancellationToken);
            try
            {
                var fileName = Path.GetFileName(imageFile);
                scope.SetTag("file", fileName);
                scope.SetTag("croppingMode", mode);
                scope.SetTag("correctionMode", correctionMode);

                var pageOptions = GetPageOptions(metadata, imageFile);
                var imageData = await File.ReadAllBytesAsync(imageFile, cancellationToken);
                var processed = await AutoCorrectWithRouting(imageData, imageFile, pageOptions, workingDirectoryPath, mode,
                    correctionMode, cancellationToken);

                scope.SetTag("documentDetected", processed.DocumentDetected);
                scope.SetTag("cropStrategy", processed.CropStrategy);
                scope.SetTag("cropConfidence", processed.CropConfidence);
                scope.SetTag("cropScore", processed.CropScore);
                scope.SetTag("processingTimeMs", processed.ProcessingTime.TotalMilliseconds);

                var status = $"✂️ Photo {index + 1}: {processed.CropStatus}";
                if (statusCallback is not null)
                {
                    await statusCallback(status);
                }

                logger.ImageProcessed(fileName, processed.DocumentDetected, processed.ProcessingTime.TotalMilliseconds);
                logger.CropProcessed(fileName, processed.CropStatus);

                return processed.ProcessedImage;
            }
            finally
            {
                workers.Release();
            }
        })).ToArray();

        return [.. await Task.WhenAll(tasks)];
    }

    private static PageOptions? GetPageOptions(MetaData? metadata, string imageFile) =>
        metadata?.Pages is { Count: > 0 } pages &&
        int.TryParse(Path.GetFileNameWithoutExtension(imageFile), out var pageId) &&
        pages.TryGetValue(pageId, out var options)
            ? options
            : null;

    private async Task<ProcessedImageResult> AutoCorrectWithRouting(byte[] imageData, string imageFile,
        PageOptions? pageOptions, string workingDirectoryPath, CroppingMode mode, ImageCorrectionMode correctionMode,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        using var src = DecodeNormalized(imageData, MaxProcessingLongSide, out var wasResized);
        if (src.Empty())
        {
            throw new InvalidOperationException($"Unable to decode image {Path.GetFileName(imageFile)}");
        }

        var jpegQuality = imageProcessingOptions.JpegQuality;
        OpenCvDetectionResult openCv;
        var finalStrategy = CropStrategy.NoCrop;
        string reason;
        byte[] processed;

        if (mode == CroppingMode.Off || pageOptions?.Full == true)
        {
            openCv = OpenCvDetectionResult.None("Cropping disabled");
            reason = "Cropping disabled";
            processed = EncodeNoCrop(src, imageData, wasResized, jpegQuality, correctionMode);
        }
        else if (pageOptions?.Corners is { Length: > 0 } corners)
        {
            openCv = OpenCvDetectionResult.None("Manual corners selected");
            if (PageCorners.IsValidCrop(corners))
            {
                var pixels = ToPixelCorners(corners, src.Width, src.Height);
                var destSize = DocumentEdgeDetector.ComputeDestSize(pixels);
                if (destSize.Width >= 200 && destSize.Height >= 200)
                {
                    processed = ApplyCrop(src, pixels, jpegQuality, correctionMode);
                    finalStrategy = CropStrategy.Manual;
                    reason = "Corners selected in album editor";
                }
                else
                {
                    processed = EncodeNoCrop(src, imageData, wasResized, jpegQuality, correctionMode);
                    reason = $"Manual crop too small ({destSize.Width}x{destSize.Height})";
                }
            }
            else
            {
                processed = EncodeNoCrop(src, imageData, wasResized, jpegQuality, correctionMode);
                reason = "Invalid manual corners";
            }
        }
        else
        {
            openCv = DocumentEdgeDetector.DetectBest(src, croppingOptions);
            if (openCv.Corners is not null &&
                (mode == CroppingMode.OpenCvOnly || openCv.Confidence == CropDetectionConfidence.High))
            {
                processed = ApplyCrop(src, openCv.Corners, jpegQuality, correctionMode);
                finalStrategy = CropStrategy.OpenCv;
                reason = mode == CroppingMode.OpenCvOnly ? "OpenCV-only mode" : "OpenCV high confidence";
            }
            else
            {
                processed = EncodeNoCrop(src, imageData, wasResized, jpegQuality, correctionMode);
                reason = openCv.Corners is null ? openCv.Reason : $"OpenCV {openCv.Confidence} confidence";
            }
        }

        sw.Stop();
        await WriteCropDecision(imageFile, workingDirectoryPath, mode, finalStrategy, reason, openCv,
            cancellationToken);

        return new ProcessedImageResult
        {
            ProcessedImage = processed,
            DocumentDetected = finalStrategy != CropStrategy.NoCrop,
            ProcessingTime = sw.Elapsed,
            CropStrategy = finalStrategy,
            CropConfidence = openCv.Confidence,
            CropScore = openCv.Score,
            CropStatus = FormatCropStatus(openCv, finalStrategy, reason)
        };
    }

    private static byte[] ApplyCrop(Mat src, Point2f[] corners, int jpegQuality, ImageCorrectionMode correctionMode)
    {
        var destSize = DocumentEdgeDetector.ComputeDestSize(corners);
        if (destSize.Width < 200 || destSize.Height < 200)
        {
            throw new InvalidOperationException(
                $"Crop result too small: {destSize.Width}x{destSize.Height} (minimum 200x200)");
        }

        var dstPoints = new[]
        {
            new Point2f(0, 0), new Point2f(destSize.Width - 1, 0),
            new Point2f(destSize.Width - 1, destSize.Height - 1), new Point2f(0, destSize.Height - 1)
        };

        using var transform = Cv2.GetPerspectiveTransform(corners, dstPoints);
        using var warped = new Mat();
        Cv2.WarpPerspective(src, warped, transform, destSize);

        return EncodeProcessed(warped, jpegQuality, correctionMode);
    }

    private static byte[] EncodeNoCrop(Mat src, byte[] originalBytes, bool wasResized, int jpegQuality,
        ImageCorrectionMode correctionMode)
    {
        if (correctionMode == ImageCorrectionMode.None && !wasResized &&
            FileHelpers.DetectImageExtension(originalBytes) is FileExtensions.Jpg or FileExtensions.Png)
        {
            return originalBytes;
        }

        return EncodeProcessed(src, jpegQuality, correctionMode);
    }

    private static byte[] EncodeProcessed(Mat mat, int jpegQuality, ImageCorrectionMode correctionMode)
    {
        if (correctionMode == ImageCorrectionMode.None)
        {
            Cv2.ImEncode(FileExtensions.Jpg, mat, out var originalEncoded,
                new ImageEncodingParam(ImwriteFlags.JpegQuality, jpegQuality));
            return originalEncoded;
        }

        using var gray = new Mat();
        Cv2.CvtColor(mat, gray, ColorConversionCodes.BGR2GRAY);

        ApplyCorrection(gray, correctionMode);
        Cv2.ImEncode(FileExtensions.Jpg, gray, out var encoded,
            new ImageEncodingParam(ImwriteFlags.JpegQuality, jpegQuality));
        return encoded;
    }

    private static void ApplyCorrection(Mat gray, ImageCorrectionMode correctionMode)
    {
        if (correctionMode == ImageCorrectionMode.ShadowNormalized)
        {
            ShadowNormalize(gray);
            return;
        }

        AutoLevels(gray);
    }

    private static Mat DecodeNormalized(byte[] imageData, int maxLongSide, out bool wasResized)
    {
        var isLargeJpeg = imageData.Length > 7_000_000 && imageData[0] == 0xFF && imageData[1] == 0xD8;
        var decodeMode = isLargeJpeg ? ImreadModes.ReducedColor2 : ImreadModes.Color;
        var src = Cv2.ImDecode(imageData, decodeMode);
        wasResized = isLargeJpeg;
        if (src.Empty())
        {
            return src;
        }

        var maxSide = Math.Max(src.Width, src.Height);
        if (maxSide <= maxLongSide)
        {
            return src;
        }

        var scale = (double)maxLongSide / maxSide;
        var newSize = new Size(Math.Max(1, (int)Math.Round(src.Width * scale)),
            Math.Max(1, (int)Math.Round(src.Height * scale)));
        var resized = new Mat();
        Cv2.Resize(src, resized, newSize, interpolation: InterpolationFlags.Area);
        src.Dispose();
        wasResized = true;
        return resized;
    }

    private static void ShadowNormalize(Mat gray)
    {
        using var background = new Mat();
        var kernel = MakeOdd(Math.Max(gray.Width, gray.Height) / 18);
        Cv2.GaussianBlur(gray, background, new Size(kernel, kernel), 0);

        using var gray32 = new Mat();
        using var background32 = new Mat();
        gray.ConvertTo(gray32, MatType.CV_32F);
        background.ConvertTo(background32, MatType.CV_32F);
        Cv2.Add(background32, Scalar.All(1), background32);
        Cv2.Divide(gray32, background32, gray32, scale: 245);
        gray32.ConvertTo(gray, MatType.CV_8U);
        AutoLevels(gray, skipFraction: 0.003);
    }

    private static Point2f[] ToPixelCorners(CropPoint[] normalizedCorners, int width, int height)
        => [.. normalizedCorners.Select(p => new Point2f((float)(p.X * width), (float)(p.Y * height)))];

    private static async Task WriteCropDecision(string imageFile, string workingDirectoryPath, CroppingMode mode,
        CropStrategy finalStrategy, string reason, OpenCvDetectionResult openCv,
        CancellationToken cancellationToken)
    {
        var artifact = new CropDecisionArtifact
        {
            SourceFile = Path.GetFileName(imageFile),
            Mode = mode,
            FinalStrategy = finalStrategy,
            Reason = reason,
            OpenCv = new OpenCvCropEvidence
            {
                Detected = openCv.Corners is not null,
                Confidence = openCv.Confidence,
                Score = openCv.Score,
                AreaRatio = openCv.AreaRatio,
                Reason = openCv.Reason,
                Corners = openCv.Corners?.Select(p => new CropPoint(p.X, p.Y)).ToArray()
            }
        };

        var fileName = Path.GetFileNameWithoutExtension(imageFile) + FileExtensions.CropDecisionJson;
        var path = Path.Combine(workingDirectoryPath, fileName);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(artifact, s_jsonOptions), cancellationToken);
    }

    private static string FormatCropStatus(OpenCvDetectionResult openCv, CropStrategy strategy, string reason)
    {
        return strategy switch
        {
            CropStrategy.Manual => "Manual crop",
            CropStrategy.OpenCv => $"OpenCV {openCv.Confidence} ({openCv.Score:F2}) -> kept",
            _ => $"NoCrop ({reason})"
        };
    }

    private static void AutoLevels(Mat gray, double skipFraction = 0.005)
    {
        using var hist = new Mat();
        Cv2.CalcHist(new[] { gray }, [0], null, hist, 1, [256], [new[] { 0f, 256f }]);

        var total = gray.Width * gray.Height;
        var skip = (int)(total * skipFraction);

        var minVal = 0;
        var maxVal = 255;
        var sum = 0;
        for (var i = 0; i < 256; i++)
        {
            sum += (int)hist.Get<float>(i);
            if (sum > skip)
            {
                minVal = i;
                break;
            }
        }

        sum = 0;
        for (var i = 255; i >= 0; i--)
        {
            sum += (int)hist.Get<float>(i);
            if (sum > skip)
            {
                maxVal = i;
                break;
            }
        }

        if (maxVal > minVal)
        {
            var scale = 255.0 / (maxVal - minVal);
            gray.ConvertTo(gray, MatType.CV_8UC1, scale, -minVal * scale);
        }
    }

    private static int MakeOdd(int value)
    {
        value = Math.Clamp(value, 51, 301);
        return value % 2 == 1 ? value : value + 1;
    }
}
