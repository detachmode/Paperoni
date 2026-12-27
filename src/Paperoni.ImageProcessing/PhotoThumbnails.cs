using OpenCvSharp;
using Paperoni.Contract;

namespace Paperoni.ImageProcessing;

public static class PhotoThumbnails
{
    public static string? EnsureThumbnail(string sourcePath, string thumbPath, int maxSide = 720)
    {
        try
        {
            if (File.Exists(thumbPath) &&
                File.GetLastWriteTimeUtc(thumbPath) >= File.GetLastWriteTimeUtc(sourcePath))
            {
                return thumbPath;
            }

            using var src = Cv2.ImRead(sourcePath, ImreadModes.Color);
            if (src.Empty())
            {
                return null;
            }

            var longest = Math.Max(src.Width, src.Height);
            Mat target = src;
            Mat? resized = null;
            if (longest > maxSide)
            {
                var scale = (double)maxSide / longest;
                var width = Math.Max(1, (int)Math.Round(src.Width * scale));
                var height = Math.Max(1, (int)Math.Round(src.Height * scale));
                resized = new Mat();
                Cv2.Resize(src, resized, new Size(width, height), interpolation: InterpolationFlags.Area);
                target = resized;
            }

            try
            {
                var dir = Path.GetDirectoryName(thumbPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var tempPath = thumbPath + "." + Guid.NewGuid().ToString("N") + FileExtensions.Jpg;
                try
                {
                    var ok = Cv2.ImWrite(tempPath, target, new ImageEncodingParam(ImwriteFlags.JpegQuality, 82));
                    if (!ok || !File.Exists(tempPath))
                    {
                        return null;
                    }

                    File.Move(tempPath, thumbPath, overwrite: true);
                    return thumbPath;
                }
                finally
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
            }
            finally
            {
                resized?.Dispose();
            }
        }
        catch (Exception ex) when (ex is OpenCVException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static byte[]? RotateImage(byte[] imageData, string extension, PageRotation rotation)
    {
        var flag = rotation switch
        {
            PageRotation.Clockwise90 => RotateFlags.Rotate90Clockwise,
            PageRotation.Rotate180 => RotateFlags.Rotate180,
            PageRotation.CounterClockwise90 => RotateFlags.Rotate90Counterclockwise,
            _ => (RotateFlags?)null
        };
        if (flag is null)
        {
            return null;
        }

        try
        {
            using var src = Cv2.ImDecode(imageData, ImreadModes.Color);
            if (src.Empty())
            {
                return null;
            }

            using var rotated = new Mat();
            Cv2.Rotate(src, rotated, flag.Value);

            var ext = extension.ToLowerInvariant();
            byte[] encoded;
            if (ext == FileExtensions.Png)
            {
                Cv2.ImEncode(FileExtensions.Png, rotated, out encoded);
            }
            else if (ext == FileExtensions.Webp)
            {
                Cv2.ImEncode(FileExtensions.Webp, rotated, out encoded, new ImageEncodingParam(ImwriteFlags.WebPQuality, 95));
            }
            else
            {
                Cv2.ImEncode(FileExtensions.Jpg, rotated, out encoded, new ImageEncodingParam(ImwriteFlags.JpegQuality, 95));
            }

            return encoded.Length > 0 ? encoded : null;
        }
        catch (OpenCVException)
        {
            return null;
        }
    }
}
