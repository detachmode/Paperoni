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
}
