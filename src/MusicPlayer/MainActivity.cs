using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Provider;
using Android.Text;
using Android.Views;
using Android.Widget;
using Android.Window;
using Color = Android.Graphics.Color;

namespace MusicPlayer;

[Activity(
    Label = "@string/app_name",
    MainLauncher = true,
    Exported = true,
    LaunchMode = LaunchMode.SingleTop,
    Theme = "@style/AppTheme",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize | ConfigChanges.KeyboardHidden | ConfigChanges.Keyboard
        | ConfigChanges.UiMode | ConfigChanges.Density)]
public class MainActivity : Activity
{
    enum Mode { Browse, Playlists, PlaylistDetail, Queue }
    enum Kind { Root, Folder, File, Playlist, Track }

    sealed record Row(Kind Kind, string Title, string? Subtitle, string Path, int Index = -1, bool Highlight = false);

    const int PermissionRequestCode = 1;

    Player player = null!;
    PlaylistStore store = null!;
    ISharedPreferences prefs = null!;
    readonly Handler handler = new(Looper.MainLooper!);

    Mode mode = Mode.Browse;
    string? currentDir;          // null = list of storage locations
    string? currentPlaylist;
    readonly Dictionary<string, int> scrollPositions = new();
    bool userSeeking;

    ListView list = null!;
    RowAdapter adapter = null!;
    TextView emptyText = null!, headerTitle = null!, nowTitle = null!, nowSubtitle = null!, posText = null!, durText = null!;
    Button tabBrowse = null!, tabPlaylists = null!, tabQueue = null!, headerAction = null!;
    ImageButton btnUp = null!, headerMenu = null!, btnPlay = null!, btnShuffle = null!, btnRepeat = null!;
    SeekBar seek = null!;
    BackCallback? backCallback;
    bool backCallbackRegistered;

    // ================================================================ lifecycle

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetContentView(Resource.Layout.activity_main);

        player = Player.Get(this);
        store = new PlaylistStore(this);
        prefs = GetSharedPreferences("ui", FileCreationMode.Private)!;

        BindViews();
        ApplyWindowInsets();

        var lastDir = prefs.GetString("lastDir", null);
        if (lastDir != null && Directory.Exists(lastDir)) currentDir = lastDir;

        RequestPermissionsIfNeeded();
        ShowMode(Mode.Browse);
    }

    protected override void OnResume()
    {
        base.OnResume();
        player.Changed += OnPlayerChanged;
        OnPlayerChanged();
        handler.Post(Tick);
    }

    protected override void OnPause()
    {
        player.Changed -= OnPlayerChanged;
        handler.RemoveCallbacks(Tick);
        prefs.Edit()!.PutString("lastDir", currentDir)!.Apply();
        base.OnPause();
    }

    void BindViews()
    {
        list = FindViewById<ListView>(Resource.Id.list)!;
        emptyText = FindViewById<TextView>(Resource.Id.emptyText)!;
        headerTitle = FindViewById<TextView>(Resource.Id.headerTitle)!;
        headerAction = FindViewById<Button>(Resource.Id.headerAction)!;
        headerMenu = FindViewById<ImageButton>(Resource.Id.headerMenu)!;
        btnUp = FindViewById<ImageButton>(Resource.Id.btnUp)!;
        tabBrowse = FindViewById<Button>(Resource.Id.tabBrowse)!;
        tabPlaylists = FindViewById<Button>(Resource.Id.tabPlaylists)!;
        tabQueue = FindViewById<Button>(Resource.Id.tabQueue)!;
        nowTitle = FindViewById<TextView>(Resource.Id.nowTitle)!;
        nowSubtitle = FindViewById<TextView>(Resource.Id.nowSubtitle)!;
        posText = FindViewById<TextView>(Resource.Id.posText)!;
        durText = FindViewById<TextView>(Resource.Id.durText)!;
        seek = FindViewById<SeekBar>(Resource.Id.seek)!;
        btnPlay = FindViewById<ImageButton>(Resource.Id.btnPlay)!;
        btnShuffle = FindViewById<ImageButton>(Resource.Id.btnShuffle)!;
        btnRepeat = FindViewById<ImageButton>(Resource.Id.btnRepeat)!;

        adapter = new RowAdapter(this);
        list.Adapter = adapter;
        list.ItemClick += (_, e) => OnRowClick(adapter[e.Position]);
        list.ItemLongClick += (_, e) => OnRowLongClick(adapter[e.Position]);
        emptyText.Click += (_, _) => { if (!HasReadPermission()) RequestPermissionsIfNeeded(force: true); };

        tabBrowse.Click += (_, _) => ShowMode(Mode.Browse);
        tabPlaylists.Click += (_, _) => ShowMode(Mode.Playlists);
        tabQueue.Click += (_, _) => ShowMode(Mode.Queue);
        btnUp.Click += (_, _) => GoBack();
        headerAction.Click += (_, _) => OnHeaderAction();
        headerMenu.Click += (_, _) => OnHeaderMenu();

        FindViewById<ImageButton>(Resource.Id.btnPrev)!.Click += (_, _) => player.Previous();
        FindViewById<ImageButton>(Resource.Id.btnNext)!.Click += (_, _) => player.Next();
        FindViewById<ImageButton>(Resource.Id.btnStop)!.Click += (_, _) => player.Stop();
        btnPlay.Click += (_, _) =>
        {
            if (player.Queue.Count == 0) Toast.MakeText(this, "Pick a song or folder to play", ToastLength.Short)!.Show();
            else player.TogglePlayPause();
        };
        btnShuffle.Click += (_, _) =>
        {
            player.ToggleShuffle();
            Toast.MakeText(this, player.Shuffle ? "Shuffle on" : "Shuffle off", ToastLength.Short)!.Show();
        };
        btnRepeat.Click += (_, _) =>
        {
            player.CycleRepeat();
            var msg = player.Repeat switch { RepeatMode.All => "Repeat all", RepeatMode.One => "Repeat this track", _ => "Repeat off" };
            Toast.MakeText(this, msg, ToastLength.Short)!.Show();
        };

        nowTitle.Selected = true; // enables marquee scrolling for long titles
        seek.ProgressChanged += (_, e) => { if (e.FromUser) posText.Text = AudioFiles.FormatTime(e.Progress); };
        seek.StartTrackingTouch += (_, _) => userSeeking = true;
        seek.StopTrackingTouch += (_, e) =>
        {
            userSeeking = false;
            player.SeekTo(e.SeekBar!.Progress);
        };
    }

    void ApplyWindowInsets()
    {
        // Android 15+ draws apps edge-to-edge; pad the content so nothing sits
        // under the status bar or the navigation bar.
        var root = FindViewById(Resource.Id.root)!;
        root.SetOnApplyWindowInsetsListener(new InsetsListener());
    }

    sealed class InsetsListener : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                var bars = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout());
                v.SetPadding(bars.Left, bars.Top, bars.Right, bars.Bottom);
            }
            else
            {
#pragma warning disable CA1422
                v.SetPadding(insets.SystemWindowInsetLeft, insets.SystemWindowInsetTop,
                    insets.SystemWindowInsetRight, insets.SystemWindowInsetBottom);
#pragma warning restore CA1422
            }
            return insets;
        }
    }

    // ============================================================ permissions

    bool HasReadPermission()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30) && Android.OS.Environment.IsExternalStorageManager) return true;
        var perm = OperatingSystem.IsAndroidVersionAtLeast(33)
            ? Manifest.Permission.ReadMediaAudio
            : Manifest.Permission.ReadExternalStorage;
        return CheckSelfPermission(perm) == Permission.Granted;
    }

    void RequestPermissionsIfNeeded(bool force = false)
    {
        var wanted = new List<string>();
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            wanted.Add(Manifest.Permission.ReadMediaAudio);
            wanted.Add(Manifest.Permission.PostNotifications);
        }
        else wanted.Add(Manifest.Permission.ReadExternalStorage);

        var missing = wanted.Where(p => CheckSelfPermission(p) != Permission.Granted).ToArray();
        if (missing.Length == 0) return;

        if (force && !HasReadPermission() && missing.All(p => !ShouldShowRequestPermissionRationale(p)) && prefs.GetBoolean("askedOnce", false))
        {
            // The user chose "don't ask again" – the only way now is the app's settings page.
            OpenAppSettings();
            return;
        }
        prefs.Edit()!.PutBoolean("askedOnce", true)!.Apply();
        RequestPermissions(missing, PermissionRequestCode);
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (mode == Mode.Browse) Refresh();
    }

    void OpenAppSettings()
    {
        var intent = new Intent(Settings.ActionApplicationDetailsSettings, Android.Net.Uri.Parse("package:" + PackageName));
        StartActivity(intent);
    }

    void OpenAllFilesAccess()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(30)) return;
        try
        {
            StartActivity(new Intent(Settings.ActionManageAppAllFilesAccessPermission, Android.Net.Uri.Parse("package:" + PackageName)));
        }
        catch (ActivityNotFoundException)
        {
            StartActivity(new Intent(Settings.ActionManageAllFilesAccessPermission));
        }
    }

    protected override void OnRestart()
    {
        base.OnRestart();
        if (mode == Mode.Browse) Refresh(); // permissions may have changed in Settings
    }

    // ============================================================ navigation

    void ShowMode(Mode m)
    {
        SaveScroll();
        mode = m;
        var accent = new Color(GetColor(Resource.Color.accent));
        var normal = Color.Argb(200, 255, 255, 255);
        tabBrowse.SetTextColor(m == Mode.Browse ? accent : normal);
        tabPlaylists.SetTextColor(m is Mode.Playlists or Mode.PlaylistDetail ? accent : normal);
        tabQueue.SetTextColor(m == Mode.Queue ? accent : normal);
        Refresh();
        if (m == Mode.Queue && player.CurrentIndex >= 0)
            list.SetSelection(Math.Max(0, player.CurrentIndex - 2));
    }

    bool CanGoBack() => (mode == Mode.Browse && currentDir != null) || mode == Mode.PlaylistDetail;

    void GoBack()
    {
        if (mode == Mode.PlaylistDetail)
        {
            currentPlaylist = null;
            ShowMode(Mode.Playlists);
        }
        else if (mode == Mode.Browse && currentDir != null)
        {
            var parent = ParentWithinRoots(currentDir);
            OpenFolder(parent);
        }
    }

    void OpenFolder(string? dir)
    {
        SaveScroll();
        currentDir = dir;
        Refresh();
    }

    string ScrollKey() => mode switch
    {
        Mode.Browse => "dir:" + (currentDir ?? ""),
        Mode.PlaylistDetail => "pl:" + currentPlaylist,
        _ => mode.ToString(),
    };

    void SaveScroll() => scrollPositions[ScrollKey()] = list.FirstVisiblePosition;

    void RestoreScroll() => list.SetSelection(scrollPositions.TryGetValue(ScrollKey(), out var p) ? p : 0);

#pragma warning disable CS0672, CA1422 // OnBackPressed is used on Android 12 and older
    public override void OnBackPressed()
    {
        if (CanGoBack()) GoBack();
        else base.OnBackPressed();
    }
#pragma warning restore CS0672, CA1422

    /// <summary>On Android 13+ back gestures go through OnBackInvokedDispatcher.</summary>
    void UpdateBackCallback()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return;
        bool want = CanGoBack();
        if (want == backCallbackRegistered) return;
        backCallback ??= new BackCallback(this);
        if (want) OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(0, backCallback);
        else OnBackInvokedDispatcher.UnregisterOnBackInvokedCallback(backCallback);
        backCallbackRegistered = want;
    }

    sealed class BackCallback : Java.Lang.Object, IOnBackInvokedCallback
    {
        readonly MainActivity a;
        public BackCallback(MainActivity a) => this.a = a;
        public void OnBackInvoked() => a.GoBack();
    }

    // ================================================================ storage

    List<(string Label, string Path)> StorageRoots()
    {
        var roots = new List<(string, string)>();
        var seen = new HashSet<string>();
        void Add(string label, string? path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path) || !seen.Add(path)) return;
            roots.Add((label, path));
        }

        var dirs = GetExternalFilesDirs(null) ?? Array.Empty<Java.IO.File>();
        bool first = true;
        foreach (var d in dirs)
        {
            if (d == null) continue;
            var p = d.AbsolutePath;
            int cut = p.IndexOf("/Android/data/", StringComparison.Ordinal);
            if (cut <= 0) continue;
            var rootPath = p[..cut];
            if (first)
            {
                Add("Internal storage", rootPath);
                Add("Music", System.IO.Path.Combine(rootPath, "Music"));
                Add("Download", System.IO.Path.Combine(rootPath, "Download"));
                first = false;
            }
            else Add("SD card (" + System.IO.Path.GetFileName(rootPath) + ")", rootPath);
        }
        if (roots.Count == 0)
            Add("Internal storage", Android.OS.Environment.ExternalStorageDirectory?.AbsolutePath);
        return roots;
    }

    string? ParentWithinRoots(string dir)
    {
        var roots = StorageRoots().Select(r => r.Path).ToList();
        if (roots.Contains(dir)) return null;
        var parent = System.IO.Path.GetDirectoryName(dir);
        if (parent == null || !roots.Any(r => parent == r || parent.StartsWith(r + "/", StringComparison.Ordinal))) return null;
        return parent;
    }

    string PrettyPath(string dir)
    {
        foreach (var (label, path) in StorageRoots().OrderByDescending(r => r.Path.Length))
        {
            if (label is "Music" or "Download") continue;
            if (dir == path) return label;
            if (dir.StartsWith(path + "/", StringComparison.Ordinal)) return label + dir[path.Length..];
        }
        return dir;
    }

    // ================================================================ lists

    void Refresh()
    {
        var rows = new List<Row>();
        string empty = "";
        string? action = null;
        bool menu = true;
        var current = player.CurrentPath;

        switch (mode)
        {
            case Mode.Browse when currentDir == null:
                headerTitle.Text = "Choose a location";
                foreach (var (label, path) in StorageRoots())
                    rows.Add(new Row(Kind.Root, label, path, path));
                if (!HasReadPermission())
                    empty = "Music Player needs permission to read your music files.\n\nTap here to grant it.";
                break;

            case Mode.Browse:
                headerTitle.Text = PrettyPath(currentDir!);
                foreach (var d in AudioFiles.ListDirectories(currentDir!))
                    rows.Add(new Row(Kind.Folder, System.IO.Path.GetFileName(d), null, d));
                var files = AudioFiles.ListAudio(currentDir!);
                for (int i = 0; i < files.Count; i++)
                    rows.Add(new Row(Kind.File, System.IO.Path.GetFileName(files[i]), AudioFiles.TypeLabel(files[i]), files[i], i, files[i] == current));
                if (files.Count > 0) action = "Play all";
                empty = HasReadPermission()
                    ? "No folders or music files here."
                    : "Music Player needs permission to read your music files.\n\nTap here to grant it.";
                break;

            case Mode.Playlists:
                headerTitle.Text = "Your playlists";
                foreach (var name in store.Names())
                {
                    int n = store.Load(name).Count;
                    rows.Add(new Row(Kind.Playlist, name, n == 1 ? "1 track" : $"{n} tracks", name));
                }
                action = "+ New";
                menu = false;
                empty = "No playlists yet.\n\nTap \"+ New\", or long-press a song or folder in Folders and choose \"Add to playlist\".";
                break;

            case Mode.PlaylistDetail:
                headerTitle.Text = currentPlaylist;
                var tracks = store.Load(currentPlaylist!);
                for (int i = 0; i < tracks.Count; i++)
                {
                    var t = tracks[i];
                    var sub = File.Exists(t) ? System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(t)) : "File not found";
                    rows.Add(new Row(Kind.Track, AudioFiles.DisplayName(t), sub, t, i, t == current));
                }
                if (tracks.Count > 0) action = "Play";
                empty = "This playlist is empty.\n\nLong-press songs or folders in Folders to add them.";
                break;

            case Mode.Queue:
                headerTitle.Text = player.Queue.Count == 0 ? "Queue" : $"Queue · {player.Queue.Count} tracks";
                for (int i = 0; i < player.Queue.Count; i++)
                {
                    var t = player.Queue[i];
                    rows.Add(new Row(Kind.Track, AudioFiles.DisplayName(t), System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(t)), t, i, i == player.CurrentIndex));
                }
                if (player.Queue.Count > 0) action = "Save as playlist";
                menu = player.Queue.Count > 0;
                empty = "Nothing queued.\n\nTap a song in Folders or Playlists to start playing.";
                break;
        }

        adapter.Items = rows;
        adapter.NotifyDataSetChanged();
        emptyText.Text = empty;
        emptyText.Visibility = rows.Count == 0 || (mode == Mode.Browse && currentDir == null && !HasReadPermission())
            ? ViewStates.Visible : ViewStates.Gone;
        list.Visibility = emptyText.Visibility == ViewStates.Visible ? ViewStates.Invisible : ViewStates.Visible;

        headerAction.Visibility = action != null ? ViewStates.Visible : ViewStates.Gone;
        headerAction.Text = action ?? "";
        headerMenu.Visibility = menu ? ViewStates.Visible : ViewStates.Gone;
        btnUp.Visibility = CanGoBack() ? ViewStates.Visible : ViewStates.Gone;
        headerTitle.SetPadding(CanGoBack() ? Dp(4) : Dp(16), 0, 0, 0);
        if (mode != Mode.Queue) RestoreScroll();
        UpdateBackCallback();
    }

    /// <summary>Refresh highlights without losing the scroll position.</summary>
    void RefreshHighlights()
    {
        var current = player.CurrentPath;
        var rows = adapter.Items.Select(r => r.Kind switch
        {
            Kind.File => r with { Highlight = r.Path == current },
            Kind.Track when mode == Mode.Queue => r with { Highlight = r.Index == player.CurrentIndex },
            Kind.Track => r with { Highlight = r.Path == current },
            _ => r,
        }).ToList();
        adapter.Items = rows;
        adapter.NotifyDataSetChanged();
    }

    int Dp(int dp) => (int)(dp * Resources!.DisplayMetrics!.Density);

    // ================================================================ actions

    List<string> FolderFiles() => adapter.Items.Where(r => r.Kind == Kind.File).Select(r => r.Path).ToList();

    void OnRowClick(Row row)
    {
        switch (row.Kind)
        {
            case Kind.Root:
            case Kind.Folder:
                OpenFolder(row.Path);
                break;
            case Kind.File:
                player.PlayQueue(FolderFiles(), row.Index);
                break;
            case Kind.Playlist:
                currentPlaylist = row.Path;
                ShowMode(Mode.PlaylistDetail);
                break;
            case Kind.Track when mode == Mode.Queue:
                player.JumpTo(row.Index);
                break;
            case Kind.Track:
                player.PlayQueue(store.Load(currentPlaylist!), row.Index);
                break;
        }
    }

    void OnRowLongClick(Row row)
    {
        switch (row.Kind)
        {
            case Kind.Root:
            case Kind.Folder:
                ShowMenu(row.Title, new()
                {
                    ["Open"] = () => OpenFolder(row.Path),
                    ["Play all (incl. subfolders)"] = () => WithFolderTracks(row.Path, t => player.PlayQueue(t, -1, shuffle: false)),
                    ["Shuffle all (incl. subfolders)"] = () => WithFolderTracks(row.Path, t => player.PlayQueue(t, -1, shuffle: true)),
                    ["Add to queue"] = () => WithFolderTracks(row.Path, AddToQueue),
                    ["Add to playlist…"] = () => WithFolderTracks(row.Path, AddToPlaylist),
                });
                break;

            case Kind.File:
                ShowMenu(row.Title, new()
                {
                    ["Play"] = () => player.PlayQueue(FolderFiles(), row.Index),
                    ["Play only this song"] = () => player.PlayQueue(new[] { row.Path }, 0),
                    ["Add to queue"] = () => AddToQueue(new List<string> { row.Path }),
                    ["Add to playlist…"] = () => AddToPlaylist(new List<string> { row.Path }),
                });
                break;

            case Kind.Playlist:
                ShowMenu(row.Title, new()
                {
                    ["Play"] = () => player.PlayQueue(store.Load(row.Path), -1, shuffle: false),
                    ["Shuffle"] = () => player.PlayQueue(store.Load(row.Path), -1, shuffle: true),
                    ["Add to queue"] = () => AddToQueue(store.Load(row.Path)),
                    ["Rename…"] = () => RenamePlaylist(row.Path),
                    ["Delete"] = () => DeletePlaylist(row.Path),
                });
                break;

            case Kind.Track when mode == Mode.Queue:
                ShowMenu(row.Title, new()
                {
                    ["Play"] = () => player.JumpTo(row.Index),
                    ["Remove from queue"] = () => player.RemoveFromQueue(row.Index),
                    ["Add to playlist…"] = () => AddToPlaylist(new List<string> { row.Path }),
                });
                break;

            case Kind.Track:
                ShowMenu(row.Title, new()
                {
                    ["Play"] = () => player.PlayQueue(store.Load(currentPlaylist!), row.Index),
                    ["Move up"] = () => MoveTrack(row.Index, -1),
                    ["Move down"] = () => MoveTrack(row.Index, +1),
                    ["Add to queue"] = () => AddToQueue(new List<string> { row.Path }),
                    ["Remove from playlist"] = () => RemoveTrack(row.Index),
                });
                break;
        }
    }

    void OnHeaderAction()
    {
        switch (mode)
        {
            case Mode.Browse:
                player.PlayQueue(FolderFiles(), -1);
                break;
            case Mode.Playlists:
                Prompt("New playlist", "", name =>
                {
                    if (store.Exists(PlaylistStore.Sanitize(name))) { Toast.MakeText(this, "That playlist already exists", ToastLength.Short)!.Show(); return; }
                    store.Create(name);
                    Refresh();
                });
                break;
            case Mode.PlaylistDetail:
                player.PlayQueue(store.Load(currentPlaylist!), -1);
                break;
            case Mode.Queue:
                Prompt("Save queue as playlist", "", name =>
                {
                    var n = store.Create(name);
                    int added = store.Add(n, player.Queue);
                    Toast.MakeText(this, $"Saved {added} tracks to \"{n}\"", ToastLength.Short)!.Show();
                });
                break;
        }
    }

    void OnHeaderMenu()
    {
        switch (mode)
        {
            case Mode.Browse when currentDir == null:
            {
                var items = new Dictionary<string, Action>();
                if (OperatingSystem.IsAndroidVersionAtLeast(30) && !Android.OS.Environment.IsExternalStorageManager)
                    items["Allow access to all files…"] = ShowAllFilesExplanation;
                items["App permissions…"] = OpenAppSettings;
                ShowMenu("Options", items);
                break;
            }
            case Mode.Browse:
            {
                var dir = currentDir!;
                var items = new Dictionary<string, Action>
                {
                    ["Play folder + subfolders"] = () => WithFolderTracks(dir, t => player.PlayQueue(t, -1, shuffle: false)),
                    ["Shuffle folder + subfolders"] = () => WithFolderTracks(dir, t => player.PlayQueue(t, -1, shuffle: true)),
                    ["Add folder to queue"] = () => WithFolderTracks(dir, AddToQueue),
                    ["Add folder to playlist…"] = () => WithFolderTracks(dir, AddToPlaylist),
                    ["Refresh"] = Refresh,
                };
                if (OperatingSystem.IsAndroidVersionAtLeast(30) && !Android.OS.Environment.IsExternalStorageManager)
                    items["Allow access to all files…"] = ShowAllFilesExplanation;
                ShowMenu(PrettyPath(dir), items);
                break;
            }
            case Mode.PlaylistDetail:
            {
                var name = currentPlaylist!;
                ShowMenu(name, new()
                {
                    ["Shuffle play"] = () => player.PlayQueue(store.Load(name), -1, shuffle: true),
                    ["Add to queue"] = () => AddToQueue(store.Load(name)),
                    ["Remove missing files"] = () =>
                    {
                        var all = store.Load(name);
                        var kept = all.Where(File.Exists).ToList();
                        store.Save(name, kept);
                        Toast.MakeText(this, $"Removed {all.Count - kept.Count} missing files", ToastLength.Short)!.Show();
                        Refresh();
                    },
                    ["Rename…"] = () => RenamePlaylist(name),
                    ["Delete playlist"] = () => DeletePlaylist(name),
                });
                break;
            }
            case Mode.Queue:
                ShowMenu("Queue", new()
                {
                    ["Clear queue"] = () => player.ClearQueue(),
                });
                break;
        }
    }

    void ShowAllFilesExplanation()
    {
        new AlertDialog.Builder(this)
            .SetTitle("Access to all files")!
            .SetMessage("Normally Music Player can only see audio files. If some of your music files or folders don't show up, you can allow it to see all files on the next screen.")!
            .SetPositiveButton("Continue", (_, _) => OpenAllFilesAccess())!
            .SetNegativeButton("Cancel", (_, _) => { })!
            .Show();
    }

    async void WithFolderTracks(string dir, Action<List<string>> then)
    {
        var tracks = await Task.Run(() => AudioFiles.ListAudioRecursive(dir));
        if (tracks.Count == 0)
        {
            Toast.MakeText(this, "No music files found in this folder", ToastLength.Short)!.Show();
            return;
        }
        then(tracks);
    }

    void AddToQueue(List<string> tracks)
    {
        player.AddToQueue(tracks);
        Toast.MakeText(this, tracks.Count == 1 ? "Added to queue" : $"Added {tracks.Count} tracks to queue", ToastLength.Short)!.Show();
        if (mode == Mode.Queue) Refresh();
    }

    void AddToPlaylist(List<string> tracks)
    {
        var names = store.Names();
        var options = new List<string> { "+ New playlist…" };
        options.AddRange(names);

        void AddTo(string name)
        {
            int added = store.Add(name, tracks);
            Toast.MakeText(this, added == 1 ? $"Added to \"{name}\"" : $"Added {added} tracks to \"{name}\"", ToastLength.Short)!.Show();
            if (mode is Mode.Playlists or Mode.PlaylistDetail) Refresh();
        }

        new AlertDialog.Builder(this)
            .SetTitle("Add to playlist")!
            .SetItems(options.ToArray(), (_, e) =>
            {
                if (e.Which == 0) Prompt("New playlist", "", name => AddTo(store.Create(name)));
                else AddTo(names[e.Which - 1]);
            })!
            .Show();
    }

    void RenamePlaylist(string name)
    {
        Prompt("Rename playlist", name, newName =>
        {
            if (!store.Rename(name, newName)) { Toast.MakeText(this, "A playlist with that name already exists", ToastLength.Short)!.Show(); return; }
            if (currentPlaylist == name) currentPlaylist = PlaylistStore.Sanitize(newName);
            Refresh();
        });
    }

    void DeletePlaylist(string name)
    {
        new AlertDialog.Builder(this)
            .SetTitle("Delete playlist?")!
            .SetMessage($"\"{name}\" will be deleted. Your music files are not affected.")!
            .SetPositiveButton("Delete", (_, _) =>
            {
                store.Delete(name);
                if (mode == Mode.PlaylistDetail) { currentPlaylist = null; ShowMode(Mode.Playlists); }
                else Refresh();
            })!
            .SetNegativeButton("Cancel", (_, _) => { })!
            .Show();
    }

    void MoveTrack(int index, int delta)
    {
        var tracks = store.Load(currentPlaylist!);
        int to = index + delta;
        if (to < 0 || to >= tracks.Count) return;
        (tracks[index], tracks[to]) = (tracks[to], tracks[index]);
        store.Save(currentPlaylist!, tracks);
        SaveScroll();
        Refresh();
    }

    void RemoveTrack(int index)
    {
        var tracks = store.Load(currentPlaylist!);
        if (index < 0 || index >= tracks.Count) return;
        tracks.RemoveAt(index);
        store.Save(currentPlaylist!, tracks);
        SaveScroll();
        Refresh();
    }

    // ================================================================ dialogs

    void ShowMenu(string title, Dictionary<string, Action> items)
    {
        var labels = items.Keys.ToArray();
        new AlertDialog.Builder(this)
            .SetTitle(title)!
            .SetItems(labels, (_, e) => items[labels[e.Which]]())!
            .Show();
    }

    void Prompt(string title, string initial, Action<string> onOk)
    {
        var input = new EditText(this) { Text = initial };
        input.SetSingleLine(true);
        input.InputType = InputTypes.ClassText | InputTypes.TextFlagCapSentences;
        input.SetSelectAllOnFocus(true);
        var frame = new FrameLayout(this);
        frame.SetPadding(Dp(20), Dp(8), Dp(20), 0);
        frame.AddView(input);

        var dialog = new AlertDialog.Builder(this)
            .SetTitle(title)!
            .SetView(frame)!
            .SetPositiveButton("OK", (_, _) =>
            {
                var text = input.Text?.Trim() ?? "";
                if (text.Length > 0) onOk(text);
            })!
            .SetNegativeButton("Cancel", (_, _) => { })!
            .Create()!;
        dialog.Window?.SetSoftInputMode(SoftInput.StateVisible);
        dialog.Show();
        input.RequestFocus();
    }

    // ================================================================ player UI

    void OnPlayerChanged()
    {
        bool hasTrack = player.CurrentPath != null;
        nowTitle.Text = hasTrack ? player.Title : "Nothing playing";
        nowSubtitle.Text = hasTrack ? player.Subtitle : "";
        nowSubtitle.Visibility = string.IsNullOrEmpty(nowSubtitle.Text) ? ViewStates.Gone : ViewStates.Visible;
        btnPlay.SetImageResource(player.State == PlayState.Playing ? Resource.Drawable.ic_pause : Resource.Drawable.ic_play);
        btnPlay.ContentDescription = player.State == PlayState.Playing ? "Pause" : "Play";

        var accent = GetColor(Resource.Color.accent);
        SetToggle(btnShuffle, player.Shuffle, accent);
        btnRepeat.SetImageResource(player.Repeat == RepeatMode.One ? Resource.Drawable.ic_repeat_one : Resource.Drawable.ic_repeat);
        SetToggle(btnRepeat, player.Repeat != RepeatMode.Off, accent);

        if (mode == Mode.Queue && adapter.Items.Count != player.Queue.Count) Refresh();
        else RefreshHighlights();
        UpdateProgress();
    }

    /// <summary>On = accent colour; off = dimmed white.</summary>
    static void SetToggle(ImageButton button, bool on, int accent)
    {
        if (on) button.SetColorFilter(new Color(accent));
        else button.ClearColorFilter();
        button.ImageAlpha = on ? 255 : 90;
    }

    void UpdateProgress()
    {
        int dur = player.Duration;
        seek.Max = Math.Max(dur, 1);
        seek.Enabled = player.IsLoaded;
        durText.Text = AudioFiles.FormatTime(dur);
        if (!userSeeking)
        {
            int p = player.Position;
            seek.Progress = p;
            posText.Text = AudioFiles.FormatTime(p);
        }
    }

    void Tick()
    {
        UpdateProgress();
        handler.PostDelayed(Tick, 500);
    }

    // ================================================================ adapter

    sealed class RowAdapter : BaseAdapter<Row>
    {
        readonly MainActivity a;
        public List<Row> Items = new();
        public RowAdapter(MainActivity a) => this.a = a;

        public override Row this[int position] => Items[position];
        public override int Count => Items.Count;
        public override long GetItemId(int position) => position;

        public override View GetView(int position, View? convertView, ViewGroup? parent)
        {
            var v = convertView ?? a.LayoutInflater.Inflate(Resource.Layout.list_item, parent, false)!;
            var row = Items[position];
            var icon = v.FindViewById<ImageView>(Resource.Id.icon)!;
            var title = v.FindViewById<TextView>(Resource.Id.title)!;
            var subtitle = v.FindViewById<TextView>(Resource.Id.subtitle)!;

            title.Text = row.Title;
            subtitle.Text = row.Subtitle ?? "";
            subtitle.Visibility = string.IsNullOrEmpty(row.Subtitle) ? ViewStates.Gone : ViewStates.Visible;

            int iconRes = row.Highlight
                ? Resource.Drawable.ic_equalizer
                : row.Kind switch
                {
                    Kind.Root => Resource.Drawable.ic_storage,
                    Kind.Folder => Resource.Drawable.ic_folder,
                    Kind.Playlist => Resource.Drawable.ic_playlist,
                    _ => Resource.Drawable.ic_note,
                };
            icon.SetImageResource(iconRes);
            var accent = new Color(a.GetColor(Resource.Color.accent));
            if (row.Highlight || row.Kind is Kind.Folder or Kind.Root or Kind.Playlist) icon.SetColorFilter(accent);
            else icon.SetColorFilter(Color.Argb(180, 255, 255, 255));

            title.SetTextColor(row.Highlight ? accent : Color.White);
            v.SetBackgroundColor(row.Highlight ? new Color(a.GetColor(Resource.Color.highlight)) : Color.Transparent);
            return v;
        }
    }
}
