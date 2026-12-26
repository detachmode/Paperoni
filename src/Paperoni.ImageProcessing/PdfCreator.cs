using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using Paperoni.Contract;
using static Paperoni.Diagnostics.ActivityExtensions;

namespace Paperoni.ImageProcessing;

public record AutoCorrectImageResult(
    byte[] ImprovedImage,
    string OriginalImagePath
);

internal sealed class PdfCreator(
    ILogger<PdfCreator> logger,
    WorkingDirectory workingDirectory,
    ImageProcessingOptions imageProcessingOptions,
    CroppingOptions croppingOptions,
    ICropLlmDetector llmCropDetector) : IPdfCreator
{
    private static readonly ImageProcessingOptions s_defaultOptions = new();
    private static readonly JsonSerializerOptions s_jsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    static PdfCreator()
    {
        s_jsonOptions.Converters.Add(new JsonStringEnumConverter());
    }

    public async Task CreatePdf(int messageId, Func<string, Task>? statusCallback = null, bool forceLlmCrop = false,
        CancellationToken cancellationToken = default, bool skipCrop = false)
    {
        await Tracer.TraceAsync<PdfCreator>(async scope =>
        {
            var sw = Stopwatch.StartNew();

            var downloadPath = workingDirectory.RequireWorkingDirectory(messageId);
            var aiResult = await workingDirectory.GetData<PipelineResult>(messageId, cancellationToken);
            ArgumentNullException.ThrowIfNull(aiResult);

            var metadata = await workingDirectory.GetData<MetaData>(messageId, cancellationToken);
            var originalImages = GetOriginalPhotoFiles(downloadPath, metadata);
            scope.SetTag("imageCount", originalImages.Count);
            scope.SetTag("title", aiResult.Filename);

            var mode = skipCrop ? CroppingMode.Off : forceLlmCrop ? CroppingMode.ForceLlm : croppingOptions.Mode;
            var correctionMode = metadata?.KeepOriginal == true
                ? ImageCorrectionMode.None
                : imageProcessingOptions.CorrectionMode;
            var processedData = await AutoCorrect(originalImages, downloadPath, statusCallback, mode, correctionMode,
                cancellationToken);

            var pdfBytes = PdfMerger.MergeToPdf(processedData.Select(i => i.ImprovedImage),
                Path.Combine(downloadPath, "preview"));
            var pdfPath = Path.Combine(downloadPath, $"{aiResult.Filename}.pdf");

            await File.WriteAllBytesAsync(pdfPath + ".tmp", pdfBytes, cancellationToken);
            File.Move(pdfPath + ".tmp", pdfPath, overwrite: true);
            sw.Stop();

            scope.SetTag("file", Path.GetFileName(pdfPath));
            scope.SetTag("sizeKb", pdfBytes.Length / 1024);
            scope.SetTag("pages", originalImages.Count);
            scope.SetTag("latencySec", sw.Elapsed.TotalSeconds);

            logger.PdfCreated(Path.GetFileName(pdfPath), pdfBytes.Length / 1024,
                originalImages.Count, sw.Elapsed.TotalSeconds);
        });
    }

    private static List<string> GetOriginalPhotoFiles(string downloadPath, MetaData? metadata)
    {
        if (metadata?.AlbumMessageIds.Count > 0)
        {
            var albumFiles = metadata.AlbumMessageIds
                .SelectMany(id => Directory.GetFiles(downloadPath, $"{id}.*").Where(FileHelpers.IsImageFile))
                .ToList();

            if (albumFiles.Count > 0)
            {
                return albumFiles;
            }
        }

        return Directory.GetFiles(downloadPath).Where(FileHelpers.IsImageFile).OrderBy(Path.GetFileName).ToList();
    }

    public static Task<ProcessedImageResult> AutoCorrect(byte[] imageData, CancellationToken ct = default)
        => AutoCorrect(imageData, s_defaultOptions, ct);

    public async Task<List<AutoCorrectImageResult>> AutoCorrect(List<string> originalImages, string workingDirectoryPath,
        Func<string, Task>? statusCallback, CroppingMode mode, CancellationToken cancellationToken)
        => await AutoCorrect(originalImages, workingDirectoryPath, statusCallback, mode,
            imageProcessingOptions.CorrectionMode, cancellationToken);

    public async Task<List<AutoCorrectImageResult>> AutoCorrect(List<string> originalImages, string workingDirectoryPath,
        Func<string, Task>? statusCallback, CroppingMode mode, ImageCorrectionMode correctionMode,
        CancellationToken cancellationToken)
    {
        using var llmSemaphore = new SemaphoreSlim(Math.Max(1, croppingOptions.LlmMaxConcurrency));

        var tasks = originalImages.Select((imageFile, index) => Tracer.TraceAsync<PdfCreator, AutoCorrectImageResult>(async scope =>
        {
            var fileName = Path.GetFileName(imageFile);
            scope.SetTag("file", fileName);
            scope.SetTag("croppingMode", mode);
            scope.SetTag("correctionMode", correctionMode);

            var imageData = await File.ReadAllBytesAsync(imageFile, cancellationToken);
            var processed = await AutoCorrectWithRouting(imageData, imageFile, workingDirectoryPath, mode,
                correctionMode, llmSemaphore, cancellationToken);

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

            return new AutoCorrectImageResult(processed.ProcessedImage, imageFile);
        })).ToArray();

        return [.. await Task.WhenAll(tasks)];
    }

    public static async Task<ProcessedImageResult> AutoCorrect(byte[] imageData, ImageProcessingOptions options,
        CancellationToken ct = default)
        => await Task.Run(() => ProcessOpenCvOnly(imageData, options), ct);

    private async Task<ProcessedImageResult> AutoCorrectWithRouting(byte[] imageData, string imageFile,
        string workingDirectoryPath, CroppingMode mode, ImageCorrectionMode correctionMode,
        SemaphoreSlim llmSemaphore, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var openCv = DetectOpenCvCrop(imageData, croppingOptions);
        var finalStrategy = CropStrategy.NoCrop;
        var reason = "Cropping disabled";
        LlmCropEvidence? llmEvidence = null;
        byte[] processed;

        if (mode == CroppingMode.Off || File.Exists(Path.ChangeExtension(imageFile, ".full")))
        {
            processed = ApplyNoCrop(imageData, imageProcessingOptions.JpegQuality, correctionMode);
        }
        else if (File.Exists(Path.ChangeExtension(imageFile, ".corners.json")))
        {
            var json = await File.ReadAllTextAsync(Path.ChangeExtension(imageFile, ".corners.json"), cancellationToken);
            var corners = JsonSerializer.Deserialize<CropPoint[]>(json, JsonSerializerOptions.Web)!;
            var pixels = ToPixelCorners(corners, openCv.OriginalWidth, openCv.OriginalHeight);
            processed = ApplyCrop(imageData, pixels, imageProcessingOptions.JpegQuality,
                histogramLevels: true, correctionMode: correctionMode, preserveOrder: true);
            finalStrategy = CropStrategy.Manual;
            reason = "Corners selected in album editor";
        }
        else if (mode == CroppingMode.OpenCvOnly)
        {
            if (openCv.Corners is not null)
            {
                processed = ApplyCrop(imageData, openCv.Corners, imageProcessingOptions.JpegQuality,
                    histogramLevels: true, correctionMode: correctionMode, preserveOrder: true);
                finalStrategy = CropStrategy.OpenCv;
                reason = "OpenCV-only mode";
            }
            else
            {
                processed = ApplyNoCrop(imageData, imageProcessingOptions.JpegQuality, correctionMode);
                reason = openCv.Reason;
            }
        }
        else if (mode == CroppingMode.ForceLlm || openCv.Confidence != CropDetectionConfidence.High)
        {
            var llm = await RunLlmCrop(imageData, imageFile, workingDirectoryPath, llmSemaphore, cancellationToken);
            llmEvidence = llm.Evidence;
            if (llm.Result.Succeeded && llm.Result.NormalizedCorners is not null)
            {
                var pixelCorners = ToPixelCorners(llm.Result.NormalizedCorners, openCv.OriginalWidth, openCv.OriginalHeight);
                try
                {
                    processed = ApplyCrop(imageData, pixelCorners, imageProcessingOptions.JpegQuality,
                        histogramLevels: true,
                        correctionMode: correctionMode,
                        brightness: llm.Result.Adjustments?.Brightness ?? 0,
                        contrast: llm.Result.Adjustments?.Contrast ?? 1.0,
                        gamma: llm.Result.Adjustments?.Gamma ?? 1.0);
                    finalStrategy = CropStrategy.Llm;
                    reason = mode == CroppingMode.ForceLlm ? "Forced LLM crop" : $"OpenCV {openCv.Confidence} confidence";
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
                {
                    processed = ApplyNoCrop(imageData, imageProcessingOptions.JpegQuality, correctionMode);
                    finalStrategy = CropStrategy.NoCrop;
                    reason = $"LLM crop invalid: {ex.Message}";
                    llmEvidence = llm.Evidence with { Succeeded = false, Reason = reason };
                }
            }
            else
            {
                processed = ApplyNoCrop(imageData, imageProcessingOptions.JpegQuality, correctionMode);
                reason = llm.Result.Error ?? "LLM crop failed";
            }
        }
        else
        {
            processed = ApplyCrop(imageData, openCv.Corners!, imageProcessingOptions.JpegQuality,
                histogramLevels: true, correctionMode: correctionMode, preserveOrder: true);
            finalStrategy = CropStrategy.OpenCv;
            reason = "OpenCV high confidence";
        }

        sw.Stop();
        await WriteCropDecision(imageFile, workingDirectoryPath, mode, finalStrategy, reason, openCv, llmEvidence,
            cancellationToken);

        return new ProcessedImageResult
        {
            ProcessedImage = processed,
            DocumentDetected = finalStrategy != CropStrategy.NoCrop,
            ProcessingTime = sw.Elapsed,
            OriginalWidth = openCv.OriginalWidth,
            OriginalHeight = openCv.OriginalHeight,
            CropStrategy = finalStrategy,
            CropConfidence = openCv.Confidence,
            CropScore = openCv.Score,
            CropStatus = FormatCropStatus(openCv, finalStrategy, reason, llmEvidence)
        };
    }

    private async Task<(LlmCropResult Result, LlmCropEvidence Evidence)> RunLlmCrop(byte[] imageData, string imageFile,
        string workingDirectoryPath, SemaphoreSlim semaphore, CancellationToken cancellationToken)
    {
        await semaphore.WaitAsync(cancellationToken);
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(croppingOptions.LlmTimeoutSeconds));

            LlmCropResult result;
            try
            {
                var llmImageData = ResizeForLlmCrop(imageData, croppingOptions.LlmMaxDimension);
                result = await llmCropDetector.DetectAsync(llmImageData, timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                result = new LlmCropResult
                {
                    Succeeded = false,
                    RawResponse = string.Empty,
                    Error = $"LLM crop timed out after {croppingOptions.LlmTimeoutSeconds}s"
                };
            }

            var rawResponseFile = await WriteRawLlmResponse(imageFile, workingDirectoryPath, result.RawResponse,
                cancellationToken);
            var evidence = new LlmCropEvidence
            {
                Attempted = true,
                Succeeded = result.Succeeded,
                Reason = result.Succeeded ? "LLM crop returned valid corners" : result.Error ?? "LLM crop failed",
                Corners = result.NormalizedCorners,
                Adjustments = result.Adjustments,
                RawResponseFile = rawResponseFile
            };

            return (result, evidence);
        }
        finally
        {
            semaphore.Release();
        }
    }

    public static byte[]? RenderSource(byte[] imageData, int rotation = 0, int maxDimension = 1400, int jpegQuality = 88)
    {
        using var src = DecodeResizedRotated(imageData, rotation, maxDimension);
        if (src is null)
        {
            return null;
        }

        Cv2.ImEncode(".jpg", src, out var encoded, new ImageEncodingParam(ImwriteFlags.JpegQuality, jpegQuality));
        return encoded;
    }

    public static byte[]? RenderPreview(byte[] imageData, CropPoint[]? corners, bool full, int rotation,
        ImageCorrectionMode correctionMode, int maxDimension = 1200, int jpegQuality = 85)
    {
        using var src = DecodeResizedRotated(imageData, rotation, maxDimension);
        if (src is null)
        {
            return null;
        }

        using var result = new Mat();
        if (correctionMode == ImageCorrectionMode.None)
        {
            src.CopyTo(result);
        }
        else
        {
            using var gray = new Mat();
            if (src.Channels() == 3)
            {
                Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
            }
            else
            {
                src.CopyTo(gray);
            }

            ApplyCorrection(gray, correctionMode);
            Cv2.CvtColor(gray, result, ColorConversionCodes.GRAY2BGR);
        }

        if (!full && PageCorners.IsValidCrop(corners))
        {
            var pixels = ToPixelCorners(corners!, result.Width, result.Height);
            var poly = pixels.Select(p => new Point((int)Math.Round(p.X), (int)Math.Round(p.Y))).ToArray();

            using var dimmed = new Mat();
            result.ConvertTo(dimmed, -1, 0.55, 0);
            using var mask = new Mat(result.Size(), MatType.CV_8UC1, Scalar.All(0));
            Cv2.FillConvexPoly(mask, poly, Scalar.All(255), LineTypes.AntiAlias);
            result.CopyTo(dimmed, mask);
            dimmed.CopyTo(result);

            var thickness = Math.Max(3, Math.Max(result.Width, result.Height) / 220);
            var accent = new Scalar(74, 107, 255); // #ff6b4a in BGR
            Cv2.Polylines(result, [poly], isClosed: true, accent, thickness, LineTypes.AntiAlias);
            var dotRadius = Math.Max(5, thickness * 2);
            foreach (var pt in poly)
            {
                Cv2.Circle(result, pt, dotRadius, accent, -1, LineTypes.AntiAlias);
            }
        }

        Cv2.ImEncode(".jpg", result, out var encoded,
            new ImageEncodingParam(ImwriteFlags.JpegQuality, jpegQuality));
        return encoded;
    }

    private static Mat? DecodeResizedRotated(byte[] imageData, int rotation, int maxDimension)
    {
        using var decoded = Cv2.ImDecode(imageData, ImreadModes.Color);
        if (decoded.Empty())
        {
            return null;
        }

        Mat sized;
        var longest = Math.Max(decoded.Width, decoded.Height);
        if (maxDimension > 0 && longest > maxDimension)
        {
            var scale = (double)maxDimension / longest;
            sized = new Mat();
            Cv2.Resize(decoded, sized,
                new Size(Math.Max(1, (int)Math.Round(decoded.Width * scale)),
                    Math.Max(1, (int)Math.Round(decoded.Height * scale))),
                interpolation: InterpolationFlags.Area);
        }
        else
        {
            sized = decoded.Clone();
        }

        var normalizedRotation = ((rotation % 360) + 360) % 360;
        if (normalizedRotation is not (90 or 180 or 270))
        {
            return sized;
        }

        var rotated = new Mat();
        var flag = normalizedRotation switch
        {
            90 => RotateFlags.Rotate90Clockwise,
            180 => RotateFlags.Rotate180,
            _ => RotateFlags.Rotate90Counterclockwise
        };
        Cv2.Rotate(sized, rotated, flag);
        sized.Dispose();
        return rotated;
    }

    public static byte[] ApplyCrop(byte[] imageData, Point2f[] corners, int jpegQuality = 85,
        bool histogramLevels = false,
        ImageCorrectionMode correctionMode = ImageCorrectionMode.AutoLevels,
        int? denoiseD = null, double denoiseSigmaColor = 75, double denoiseSigmaSpace = 75,
        double brightness = 0, double contrast = 1.0, double gamma = 1.0, bool preserveOrder = false)
    {
        if (corners.Length != 4)
        {
            throw new ArgumentException("Exactly 4 corners are required", nameof(corners));
        }

        using var src = Cv2.ImDecode(imageData, ImreadModes.Color);

        var ordered = preserveOrder ? corners : OrderCorners(corners);
        var destSize = ComputeDestSize(ordered);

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

        using var transform = Cv2.GetPerspectiveTransform(ordered, dstPoints);
        using var warped = new Mat();
        Cv2.WarpPerspective(src, warped, transform, destSize);

        if (denoiseD.HasValue)
        {
            ApplyBilateralFilter(warped, denoiseD.Value, denoiseSigmaColor, denoiseSigmaSpace);
        }

        if (correctionMode == ImageCorrectionMode.None)
        {
            Cv2.ImEncode(".jpg", warped, out var originalEncoded,
                new ImageEncodingParam(ImwriteFlags.JpegQuality, jpegQuality));
            return originalEncoded;
        }

        ApplyAdjustments(warped, brightness, contrast, gamma);

        using var gray = new Mat();
        if (warped.Channels() == 3)
        {
            Cv2.CvtColor(warped, gray, ColorConversionCodes.BGR2GRAY);
        }
        else
        {
            warped.CopyTo(gray);
        }

        if (histogramLevels)
        {
            ApplyCorrection(gray, correctionMode);
        }

        Cv2.ImEncode(".jpg", gray, out var encoded,
            new ImageEncodingParam(ImwriteFlags.JpegQuality, jpegQuality));

        return encoded;
    }

    private static ProcessedImageResult ProcessOpenCvOnly(byte[] imageData, ImageProcessingOptions options)
    {
        var sw = Stopwatch.StartNew();

        var detection = DetectOpenCvCrop(imageData, new CroppingOptions());
        var documentDetected = detection.Corners is not null;
        var encoded = detection.Corners is { } corners
            ? ApplyCrop(imageData, corners, options.JpegQuality, histogramLevels: true,
                correctionMode: options.CorrectionMode, preserveOrder: true)
            : ApplyNoCrop(imageData, options.JpegQuality, options.CorrectionMode);

        sw.Stop();
        return new ProcessedImageResult
        {
            ProcessedImage = encoded,
            DocumentDetected = documentDetected,
            ProcessingTime = sw.Elapsed,
            OriginalWidth = detection.OriginalWidth,
            OriginalHeight = detection.OriginalHeight,
            CropStrategy = documentDetected ? CropStrategy.OpenCv : CropStrategy.NoCrop,
            CropConfidence = detection.Confidence,
            CropScore = detection.Score,
            CropStatus = documentDetected ? "OpenCV crop" : "NoCrop"
        };
    }

    internal static OpenCvDetectionResult DetectOpenCvCrop(byte[] imageData, CroppingOptions options)
    {
        return DocumentEdgeDetector.DetectBest(imageData, options);
    }

    private static byte[] ApplyNoCrop(byte[] imageData, int jpegQuality, ImageCorrectionMode correctionMode)
    {
        using var src = Cv2.ImDecode(imageData, ImreadModes.Color);
        if (correctionMode == ImageCorrectionMode.None)
        {
            Cv2.ImEncode(".jpg", src, out var originalEncoded,
                new ImageEncodingParam(ImwriteFlags.JpegQuality, jpegQuality));
            return originalEncoded;
        }

        using var gray = new Mat();
        if (src.Channels() == 3)
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
        }
        else
        {
            src.CopyTo(gray);
        }

        ApplyCorrection(gray, correctionMode);
        Cv2.ImEncode(".jpg", gray, out var encoded,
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

    public static void ShadowNormalize(Mat gray)
    {
        using var background = new Mat();
        var kernel = MakeOdd(Math.Max(gray.Width, gray.Height) / 18);
        Cv2.GaussianBlur(gray, background, new Size(kernel, kernel), 0);

        using var gray32 = new Mat();
        using var background32 = new Mat();
        gray.ConvertTo(gray32, MatType.CV_32F);
        background.ConvertTo(background32, MatType.CV_32F);

        using var backgroundPlus = new Mat();
        Cv2.Add(background32, Scalar.All(1), backgroundPlus);

        using var normalized = new Mat();
        Cv2.Divide(gray32, backgroundPlus, normalized, scale: 245);
        normalized.ConvertTo(gray, MatType.CV_8U);
        AutoLevels(gray, skipFraction: 0.003);
    }

    private static Point2f[] ToPixelCorners(CropPoint[] normalizedCorners, int width, int height)
        => [.. normalizedCorners.Select(p => new Point2f((float)(p.X * width), (float)(p.Y * height)))];

    private static async Task WriteCropDecision(string imageFile, string workingDirectoryPath, CroppingMode mode,
        CropStrategy finalStrategy, string reason, OpenCvDetectionResult openCv, LlmCropEvidence? llm,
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
                EdgeMargin = openCv.EdgeMargin,
                Rectangularity = openCv.Rectangularity,
                AspectPlausibility = openCv.AspectPlausibility,
                Reason = openCv.Reason,
                Corners = openCv.Corners?.Select(p => new CropPoint(p.X, p.Y)).ToArray()
            },
            Llm = llm
        };

        var fileName = Path.GetFileNameWithoutExtension(imageFile) + ".cropDecision.json";
        var path = Path.Combine(workingDirectoryPath, fileName);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(artifact, s_jsonOptions), cancellationToken);
    }

    private static async Task<string?> WriteRawLlmResponse(string imageFile, string workingDirectoryPath,
        string rawResponse, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rawResponse))
        {
            return null;
        }

        var fileName = Path.GetFileNameWithoutExtension(imageFile) + ".cropResponse.json";
        await File.WriteAllTextAsync(Path.Combine(workingDirectoryPath, fileName), rawResponse, cancellationToken);
        return fileName;
    }

    private static byte[] ResizeForLlmCrop(byte[] imageData, int maxDimension)
    {
        if (maxDimension <= 0)
        {
            return imageData;
        }

        using var src = Cv2.ImDecode(imageData, ImreadModes.Color);
        var maxSide = Math.Max(src.Width, src.Height);
        if (maxSide <= maxDimension)
        {
            return imageData;
        }

        var scale = (double)maxDimension / maxSide;
        using var resized = new Mat();
        Cv2.Resize(src, resized, new Size((int)(src.Width * scale), (int)(src.Height * scale)));
        Cv2.ImEncode(".jpg", resized, out var encoded,
            new ImageEncodingParam(ImwriteFlags.JpegQuality, 85));
        return encoded;
    }

    private static string FormatCropStatus(OpenCvDetectionResult openCv, CropStrategy strategy, string reason,
        LlmCropEvidence? llm)
    {
        return strategy switch
        {
            CropStrategy.Manual => "Manual crop",
            CropStrategy.OpenCv => $"OpenCV {openCv.Confidence} ({openCv.Score:F2}) -> kept",
            CropStrategy.Llm => $"OpenCV {openCv.Confidence} ({openCv.Score:F2}) -> LLM crop",
            _ when llm?.Attempted == true => $"OpenCV {openCv.Confidence} ({openCv.Score:F2}) -> NoCrop ({reason})",
            _ => $"NoCrop ({reason})"
        };
    }

    private static Point2f[] OrderCorners(Point2f[] corners)
    {
        var centroid = new Point2f(corners.Average(p => p.X), corners.Average(p => p.Y));
        return [.. corners.OrderBy(p => Math.Atan2(p.Y - centroid.Y, p.X - centroid.X))];
    }

    private static Size ComputeDestSize(Point2f[] orderedCorners)
    {
        var (tl, tr, br, bl) = (orderedCorners[0], orderedCorners[1], orderedCorners[2], orderedCorners[3]);
        var maxWidth = Math.Max(Distance(tl, tr), Distance(bl, br));
        var maxHeight = Math.Max(Distance(tl, bl), Distance(tr, br));
        return new Size((int)maxWidth, (int)maxHeight);
    }

    private static double Distance(Point2f a, Point2f b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    public static void AutoLevels(Mat gray, double skipFraction = 0.005)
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

    public static void ApplyClahe(Mat gray, double clipLimit = 2.0, int tileGridSize = 8)
    {
        using var clahe = Cv2.CreateCLAHE(clipLimit, new Size(tileGridSize, tileGridSize));
        clahe.Apply(gray, gray);
    }

    public static void ApplyAdaptiveThreshold(Mat gray, int blockSize = 11, double c = 2.0)
    {
        Cv2.AdaptiveThreshold(gray, gray, 255,
            AdaptiveThresholdTypes.GaussianC, ThresholdTypes.Binary,
            blockSize, c);
    }

    public static void ApplyBilateralFilter(Mat src, int d = 9, double sigmaColor = 75, double sigmaSpace = 75)
    {
        using var temp = new Mat();
        Cv2.BilateralFilter(src, temp, d, sigmaColor, sigmaSpace);
        temp.CopyTo(src);
    }

    private static int MakeOdd(int value)
    {
        value = Math.Clamp(value, 51, 301);
        return value % 2 == 1 ? value : value + 1;
    }

    public static void ApplyAdjustments(Mat gray, double brightness = 0, double contrast = 1.0, double gamma = 1.0)
    {
        if (Math.Abs(gamma - 1.0) > 0.001)
        {
            var lut = new Mat(1, 256, MatType.CV_8UC1);
            var indexer = lut.GetGenericIndexer<byte>();
            for (var i = 0; i < 256; i++)
            {
                indexer[0, i] = (byte)Math.Clamp(255.0 * Math.Pow(i / 255.0, 1.0 / gamma), 0, 255);
            }

            Cv2.LUT(gray, lut, gray);
            lut.Dispose();
        }

        if (Math.Abs(contrast - 1.0) > 0.001 || Math.Abs(brightness) > 0.001)
        {
            gray.ConvertTo(gray, MatType.CV_8UC1, contrast, brightness);
        }
    }
}
