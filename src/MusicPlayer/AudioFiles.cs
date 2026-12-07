namespace MusicPlayer;

/// <summary>Helpers for finding and naming playable audio files.</summary>
public static class AudioFiles
{
    // Everything Android's built-in MediaPlayer can decode. MIDI is played by the
    // phone's built-in synthesizer, so no extra libraries or soundfonts are needed.
    static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".ogg", ".oga", ".opus", ".mid", ".midi", ".kar", ".rmi",
        ".wav", ".flac", ".m4a", ".aac", ".3gp", ".amr", ".mka", ".xmf", ".imy", ".ota", ".rtttl",
    };

    public static bool IsAudio(string path) => Extensions.Contains(Path.GetExtension(path));

    public static bool IsMidi(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".mid" or ".midi" or ".kar" or ".rmi";
    }

    public static string DisplayName(string path) => Path.GetFileNameWithoutExtension(path);

    public static string TypeLabel(string path) => Path.GetExtension(path).TrimStart('.').ToUpperInvariant();

    /// <summary>Natural sort ("Track 2" before "Track 10"), case-insensitive.</summary>
    public static int NaturalCompare(string? a, string? b)
    {
        a ??= ""; b ??= "";
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                var na = a[si..i].TrimStart('0');
                var nb = b[sj..j].TrimStart('0');
                if (na.Length != nb.Length) return na.Length.CompareTo(nb.Length);
                int c = string.CompareOrdinal(na, nb);
                if (c != 0) return c;
            }
            else
            {
                int c = char.ToLowerInvariant(a[i]).CompareTo(char.ToLowerInvariant(b[j]));
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }

    public static List<string> ListDirectories(string dir)
    {
        try
        {
            var dirs = Directory.GetDirectories(dir)
                .Where(d => !Path.GetFileName(d).StartsWith('.'))
                .ToList();
            dirs.Sort((x, y) => NaturalCompare(Path.GetFileName(x), Path.GetFileName(y)));
            return dirs;
        }
        catch (Exception) { return new(); }
    }

    public static List<string> ListAudio(string dir)
    {
        try
        {
            var files = Directory.GetFiles(dir)
                .Where(f => !Path.GetFileName(f).StartsWith('.') && IsAudio(f))
                .ToList();
            files.Sort((x, y) => NaturalCompare(Path.GetFileName(x), Path.GetFileName(y)));
            return files;
        }
        catch (Exception) { return new(); }
    }

    /// <summary>All audio files in a folder and its subfolders, folder by folder.</summary>
    public static List<string> ListAudioRecursive(string dir, int maxDepth = 12)
    {
        var result = new List<string>();
        void Walk(string d, int depth)
        {
            result.AddRange(ListAudio(d));
            if (depth >= maxDepth) return;
            foreach (var sub in ListDirectories(d)) Walk(sub, depth + 1);
        }
        Walk(dir, 0);
        return result;
    }

    public static string FormatTime(int ms)
    {
        if (ms < 0) ms = 0;
        var t = TimeSpan.FromMilliseconds(ms);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
}
