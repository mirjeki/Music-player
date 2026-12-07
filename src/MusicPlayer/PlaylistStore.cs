using System.Text;

namespace MusicPlayer;

/// <summary>
/// Playlists are stored as standard .m3u8 files (one file path per line) in the
/// app's private storage, so no database is needed.
/// </summary>
public sealed class PlaylistStore
{
    readonly string folder;

    public PlaylistStore(Android.Content.Context context)
    {
        folder = Path.Combine(context.FilesDir!.AbsolutePath, "playlists");
        Directory.CreateDirectory(folder);
    }

    string PathFor(string name) => Path.Combine(folder, Sanitize(name) + ".m3u8");

    public static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }).ToHashSet();
        var sb = new StringBuilder();
        foreach (var c in name.Trim())
            sb.Append(invalid.Contains(c) || char.IsControl(c) ? '_' : c);
        var s = sb.ToString().Trim('.', ' ');
        return s.Length == 0 ? "Playlist" : s;
    }

    public List<string> Names()
    {
        var names = Directory.GetFiles(folder, "*.m3u8")
            .Select(f => Path.GetFileNameWithoutExtension(f)!)
            .ToList();
        names.Sort(AudioFiles.NaturalCompare);
        return names;
    }

    public bool Exists(string name) => File.Exists(PathFor(name));

    public List<string> Load(string name)
    {
        var path = PathFor(name);
        if (!File.Exists(path)) return new();
        return File.ReadAllLines(path, Encoding.UTF8)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToList();
    }

    public void Save(string name, IEnumerable<string> tracks)
    {
        var lines = new List<string> { "#EXTM3U" };
        lines.AddRange(tracks);
        File.WriteAllLines(PathFor(name), lines, new UTF8Encoding(false));
    }

    /// <summary>Creates an empty playlist; returns the name actually used.</summary>
    public string Create(string name)
    {
        name = Sanitize(name);
        if (!Exists(name)) Save(name, Array.Empty<string>());
        return name;
    }

    public int Add(string name, IEnumerable<string> tracks)
    {
        var list = Load(name);
        int before = list.Count;
        list.AddRange(tracks);
        Save(name, list);
        return list.Count - before;
    }

    public void Delete(string name)
    {
        var path = PathFor(name);
        if (File.Exists(path)) File.Delete(path);
    }

    public bool Rename(string oldName, string newName)
    {
        newName = Sanitize(newName);
        if (newName == oldName) return true;
        if (Exists(newName)) return false;
        File.Move(PathFor(oldName), PathFor(newName));
        return true;
    }
}
