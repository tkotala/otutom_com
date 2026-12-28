using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Engine;

namespace NotesOtuTom.App.Views.Notes;

/// <summary>Příprava souboru nebo obrázku pro vložení do poznámky.</summary>
internal static class NoteAttachments
{
    internal sealed class TooLargeException : Exception
    {
        /// <summary>Velikost souboru; 0 = neznámá.</summary>
        public long Size { get; }
        /// <summary>Limit z Nastavení, který soubor překročil; 0 = technický strop.</summary>
        public long Limit { get; }
        public TooLargeException() { }
        public TooLargeException(long size, long limit) { Size = size; Limit = limit; }
        /// <summary>Překročen jen limit z Nastavení – uživatel smí vložit i tak.</summary>
        public bool CanOverride => Limit > 0;
    }
    internal sealed class UnsupportedImageException : Exception { }
    internal sealed class CompressFailedException : Exception { }

    /// <param name="force">Uživatel potvrdil „Vložit i tak?“: limit z Nastavení se pro soubor neuplatní.</param>
    internal static PreparedAttachment Prepare(string sourcePath, bool imageOnly, Prefs prefs,
        bool force = false)
    {
        if (!File.Exists(sourcePath))
            throw new IOException(Lang.T("Soubor neexistuje"));

        string originalName = Path.GetFileName(sourcePath);
        string name = AttachmentStore.SanitizeName(originalName);
        string mime = AttachmentStore.MimeFromName(name);
        bool isImage = AttachmentStore.IsImage(mime, name);
        long declared = new FileInfo(sourcePath).Length;

        if (declared <= 0)
            throw new IOException(Lang.T("Prázdný soubor"));
        if (imageOnly && !isImage)
            throw new UnsupportedImageException();

        long limit = isImage ? prefs.ImageLimit() : prefs.FileLimit();
        if (declared > Protocol.MaxAttachment) throw new TooLargeException(declared, 0);
        if (!isImage && !force && declared > limit) throw new TooLargeException(declared, limit);

        if (declared <= limit || !isImage)
        {
            string tmp = TempFile(".tmp");
            try
            {
                File.Copy(sourcePath, tmp, overwrite: true);
                return new PreparedAttachment(tmp, name, mime, declared);
            }
            catch
            {
                TryDelete(tmp);
                throw;
            }
        }

        // Obrázek nad limit: zmenšit do JPEG pod nastavený strop.
        if (!isImage)
            throw new TooLargeException();

        try
        {
            byte[] best;
            string outName;
            try
            {
                best = CompressToJpeg(sourcePath, limit, out outName, name);
            }
            catch (TooLargeException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new UnsupportedImageException();
            }
            string tmp = TempFile(".jpg");
            try
            {
                File.WriteAllBytes(tmp, best);
                return new PreparedAttachment(tmp, outName, "image/jpeg", best.Length);
            }
            catch
            {
                TryDelete(tmp);
                throw;
            }
        }
        catch (TooLargeException)
        {
            throw new TooLargeException();
        }
        catch (UnsupportedImageException)
        {
            throw;
        }
        catch (Exception)
        {
            throw new CompressFailedException();
        }
    }

    private static byte[] CompressToJpeg(string path, long limit, out string outName,
        string originalName)
    {
        BitmapSource source;
        try
        {
            using FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read);
            var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
                throw new UnsupportedImageException();
            source = decoder.Frames[0];
            if (source.PixelWidth <= 0 || source.PixelHeight <= 0)
                throw new UnsupportedImageException();
        }
        catch (UnsupportedImageException)
        {
            throw;
        }
        catch
        {
            throw new UnsupportedImageException();
        }

        int maxDim = 2600;
        double initialScale = Math.Min(1.0, Math.Min((double)maxDim / source.PixelWidth,
            (double)maxDim / source.PixelHeight));
        BitmapSource oriented = source;
        try
        {
            if (initialScale < 0.999)
                oriented = new TransformedBitmap(source, new ScaleTransform(initialScale, initialScale));
        }
        catch
        {
            oriented = source;
            initialScale = 1.0;
        }

        byte[]? best = null;
        double bestScale = 0;
        double lo = 0.02, hi = 1.0;
        for (int i = 0; i < 10; i++)
        {
            double mid = (lo + hi) / 2.0;
            byte[]? data = EncodeScaled(oriented, mid, 88);
            if (data != null && data.Length <= limit)
            {
                if (best == null || mid > bestScale)
                {
                    best = data;
                    bestScale = mid;
                }
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }
        if (best == null)
        {
            for (double s = 0.05; s > 0.005; s *= 0.5)
            {
                byte[]? data = EncodeScaled(oriented, s, 80);
                if (data != null && data.Length <= limit)
                {
                    best = data;
                    break;
                }
            }
        }
        if (best == null)
            throw new TooLargeException();
        foreach (int q in new[] { 95, 92, 90, 88 })
        {
            byte[]? data = EncodeScaled(oriented, bestScale, q);
            if (data != null && data.Length <= limit)
            {
                best = data;
                break;
            }
        }

        string baseName = originalName;
        int dot = baseName.LastIndexOf('.');
        if (dot > 0) baseName = baseName.Substring(0, dot);
        baseName = AttachmentStore.SanitizeName(baseName);
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "foto";
        outName = baseName + ".jpg";
        return best;
    }

    private static byte[]? EncodeScaled(BitmapSource source, double scale, int quality)
    {
        try
        {
            int w = Math.Max(1, (int)Math.Round(source.PixelWidth * scale));
            int h = Math.Max(1, (int)Math.Round(source.PixelHeight * scale));
            if ((long)w * h > 12_000_000L) return null;
            BitmapSource scaled = source;
            if (scale < 0.999)
                scaled = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            var encoder = new JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(BitmapFrame.Create(scaled));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static string TempFile(string extension) =>
        Path.Combine(Path.GetTempPath(), "notesotutom-note-" + Guid.NewGuid().ToString("N") + extension);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Úklid dočasného souboru nesmí shodit aplikaci.
        }
    }
}
