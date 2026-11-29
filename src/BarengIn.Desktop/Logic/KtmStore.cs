namespace BarengIn.Desktop.Logic;

/// <summary>
/// Keeps a local copy of each student's KTM photo so the admin can open it.
/// Files are stored per NIM in the user's app-data folder (override with BARENGIN_KTM_DIR).
/// </summary>
public static class KtmStore
{
    private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif" };

    public static string Folder
    {
        get
        {
            string? overrideDir = Environment.GetEnvironmentVariable("BARENGIN_KTM_DIR");
            if (!string.IsNullOrWhiteSpace(overrideDir))
            {
                return overrideDir;
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BarengIn",
                "ktm");
        }
    }

    public static string SafeName(string nim)
    {
        var chars = (nim ?? string.Empty).Trim().Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray();
        return chars.Length == 0 ? "unknown" : new string(chars);
    }

    /// <summary>Copies the picked KTM photo into the store. Returns the stored path, or null if nothing was saved.</summary>
    public static string? Save(string nim, string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            return null;
        }

        try
        {
            string folder = Folder;
            Directory.CreateDirectory(folder);
            string ext = Path.GetExtension(sourcePath).ToLowerInvariant();
            if (!ImageExtensions.Contains(ext))
            {
                ext = ".png";
            }

            string baseName = SafeName(nim);
            foreach (string oldExt in ImageExtensions)
            {
                string old = Path.Combine(folder, baseName + oldExt);
                if (File.Exists(old))
                {
                    File.Delete(old);
                }
            }

            string dest = Path.Combine(folder, baseName + ext);
            File.Copy(sourcePath, dest, overwrite: true);
            return dest;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Finds the KTM photo for a student, by stored file name or by NIM. Returns null when it is not on this computer.</summary>
    public static string? Find(string nim, string? ktmFile)
    {
        try
        {
            string folder = Folder;
            if (!string.IsNullOrWhiteSpace(ktmFile))
            {
                if (Path.IsPathRooted(ktmFile) && File.Exists(ktmFile))
                {
                    return ktmFile;
                }

                string fileName = Path.GetFileName(ktmFile);
                string inFolder = Path.Combine(folder, fileName);
                if (File.Exists(inFolder))
                {
                    return inFolder;
                }

                if (fileName.Equals("default_ektm_ugm.jpg", StringComparison.OrdinalIgnoreCase))
                {
                    return EnsureDefaultKtmImage(folder);
                }
            }

            if (!string.IsNullOrWhiteSpace(nim))
            {
                string baseName = SafeName(nim);
                foreach (string ext in ImageExtensions)
                {
                    string candidate = Path.Combine(folder, baseName + ext);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
        }
        catch
        {
            // Treat unreadable folders as "no photo".
        }

        return null;
    }

    private static string? EnsureDefaultKtmImage(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            string dest = Path.Combine(folder, "default_ektm_ugm.jpg");
            if (File.Exists(dest))
            {
                return dest;
            }

            var asm = typeof(KtmStore).Assembly;
            string? resName = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("default_ektm_ugm.jpg", StringComparison.OrdinalIgnoreCase));
            if (resName is null)
            {
                return null;
            }

            using Stream? stream = asm.GetManifestResourceStream(resName);
            if (stream is null)
            {
                return null;
            }

            using var fs = File.Create(dest);
            stream.CopyTo(fs);
            return dest;
        }
        catch
        {
            return null;
        }
    }
}
