using Android.Content;
using Android.Media;
using Android.Media.Session;
using Android.OS;
using Android.Widget;

namespace MusicPlayer;

public enum PlayState { Stopped, Playing, Paused }
public enum RepeatMode { Off, All, One }

/// <summary>
/// The single playback engine for the whole app. It owns the Android MediaPlayer
/// (which natively decodes MP3, OGG and MIDI), the play queue, shuffle/repeat,
/// audio focus and the MediaSession used by the notification, lock screen and
/// headset buttons. The UI and the background service both talk to this object.
/// </summary>
public sealed class Player
{
    static Player? instance;
    public static Player Get(Context context) => instance ??= new Player(context.ApplicationContext!);

    const int PreviousRestartThresholdMs = 3000;

    readonly Context ctx;
    readonly AudioManager audio;
    readonly MediaPlayer mp;
    readonly MediaSession session;
    readonly Handler handler = new(Looper.MainLooper!);
    readonly ISharedPreferences prefs;
    readonly AudioAttributes attributes;
    readonly string queueFile;

    List<string> queue = new();
    int[] order = Array.Empty<int>(); // play order: position -> index into queue
    int pos = -1;                     // current position in `order`

    bool prepared, preparing, playWhenReady, resumeOnFocusGain;
    int consecutiveErrors;
    AudioFocusRequestClass? focusRequest;
    NoisyReceiver? noisyReceiver;

    public PlayState State { get; private set; } = PlayState.Stopped;
    public bool Shuffle { get; private set; }
    public RepeatMode Repeat { get; private set; }
    public string? Title { get; private set; }
    public string? Subtitle { get; private set; }

    /// <summary>Raised (on the main thread) whenever the track, state or modes change.</summary>
    public event Action? Changed;

    public IReadOnlyList<string> Queue => queue;
    public int CurrentIndex => pos >= 0 && pos < order.Length ? order[pos] : -1;
    public string? CurrentPath => CurrentIndex >= 0 && CurrentIndex < queue.Count ? queue[CurrentIndex] : null;
    public MediaSession Session => session;
    public int Position => prepared ? SafeGet(() => mp.CurrentPosition) : 0;
    public int Duration => prepared ? SafeGet(() => mp.Duration) : 0;
    public bool IsLoaded => prepared;

    Player(Context context)
    {
        ctx = context;
        audio = (AudioManager)ctx.GetSystemService(Context.AudioService)!;
        prefs = ctx.GetSharedPreferences("player", FileCreationMode.Private)!;
        queueFile = Path.Combine(ctx.FilesDir!.AbsolutePath, "queue.m3u8");

        attributes = new AudioAttributes.Builder()
            .SetUsage(AudioUsageKind.Media)!
            .SetContentType(AudioContentType.Music)!
            .Build()!;

        mp = new MediaPlayer();
        mp.SetAudioAttributes(attributes);
        mp.SetWakeMode(ctx, WakeLockFlags.Partial);
        mp.Prepared += (_, _) => OnPrepared();
        mp.Completion += (_, _) => OnCompletion();
        mp.Error += (_, e) => { e.Handled = true; OnError(); };

        session = new MediaSession(ctx, "MusicPlayer");
        session.SetCallback(new SessionCallback(this));

        Shuffle = prefs.GetBoolean("shuffle", false);
        Repeat = (RepeatMode)prefs.GetInt("repeat", 0);
        RestoreQueue();
    }

    static int SafeGet(Func<int> f)
    {
        try { return Math.Max(0, f()); } catch { return 0; }
    }

    // ---------------------------------------------------------------- queue

    /// <summary>Replace the queue and start playing it.</summary>
    /// <param name="start">Index of the first track, or -1 for "first" (random when shuffling).</param>
    /// <param name="shuffle">Optionally switch shuffle on/off first.</param>
    public void PlayQueue(IEnumerable<string> tracks, int start = -1, bool? shuffle = null)
    {
        queue = tracks.ToList();
        if (queue.Count == 0) return;
        if (shuffle.HasValue && shuffle.Value != Shuffle)
        {
            Shuffle = shuffle.Value;
            prefs.Edit()!.PutBoolean("shuffle", Shuffle)!.Apply();
        }
        if (start < 0 || start >= queue.Count)
            start = Shuffle ? Random.Shared.Next(queue.Count) : 0;
        BuildOrder(start);
        consecutiveErrors = 0;
        LoadCurrent(play: true);
    }

    public void JumpTo(int queueIndex)
    {
        if (queueIndex < 0 || queueIndex >= queue.Count) return;
        pos = Array.IndexOf(order, queueIndex);
        consecutiveErrors = 0;
        LoadCurrent(play: true);
    }

    public void AddToQueue(IEnumerable<string> tracks)
    {
        var added = tracks.ToList();
        if (added.Count == 0) return;
        int first = queue.Count;
        queue.AddRange(added);
        var newIdx = Enumerable.Range(first, added.Count).ToList();
        if (Shuffle) newIdx = newIdx.OrderBy(_ => Random.Shared.Next()).ToList();
        order = order.Concat(newIdx).ToArray();
        if (pos < 0) pos = 0;
        SaveQueue();
        RaiseChanged();
    }

    public void RemoveFromQueue(int queueIndex)
    {
        if (queueIndex < 0 || queueIndex >= queue.Count) return;
        int removedPos = Array.IndexOf(order, queueIndex);
        bool wasCurrent = queueIndex == CurrentIndex;

        queue.RemoveAt(queueIndex);
        order = order.Where(i => i != queueIndex).Select(i => i > queueIndex ? i - 1 : i).ToArray();

        if (queue.Count == 0) { ClearQueue(); return; }
        if (removedPos < pos) pos--;
        if (pos >= order.Length) pos = order.Length - 1;

        if (wasCurrent)
        {
            if (State == PlayState.Stopped) Unload();
            else LoadCurrent(play: State == PlayState.Playing);
        }
        SaveQueue();
        RaiseChanged();
    }

    public void ClearQueue()
    {
        Stop();
        queue.Clear();
        order = Array.Empty<int>();
        pos = -1;
        Title = Subtitle = null;
        SaveQueue();
        RaiseChanged();
    }

    void BuildOrder(int current)
    {
        var idx = Enumerable.Range(0, queue.Count).ToList();
        if (Shuffle)
        {
            idx.Remove(current);
            idx = idx.OrderBy(_ => Random.Shared.Next()).ToList();
            idx.Insert(0, current);
        }
        order = idx.ToArray();
        pos = Array.IndexOf(order, current);
    }

    // ------------------------------------------------------------ controls

    public void TogglePlayPause()
    {
        if (State == PlayState.Playing) Pause(); else Play();
    }

    public void Play()
    {
        if (queue.Count == 0) return;
        if (pos < 0) pos = 0;
        resumeOnFocusGain = false;
        switch (State)
        {
            case PlayState.Playing:
                return;
            case PlayState.Paused when prepared:
                StartPlayback();
                return;
            case PlayState.Paused when preparing:
                playWhenReady = true;
                State = PlayState.Playing;
                AfterStartedPlaying();
                return;
            default:
                LoadCurrent(play: true);
                return;
        }
    }

    public void Pause() => Pause(fromFocusLoss: false);

    void Pause(bool fromFocusLoss)
    {
        if (State != PlayState.Playing) return;
        resumeOnFocusGain = fromFocusLoss;
        playWhenReady = false;
        if (prepared) { try { mp.Pause(); } catch { } }
        State = PlayState.Paused;
        UnregisterNoisy();
        UpdateSession();
        RaiseChanged();
    }

    public void Stop()
    {
        if (State == PlayState.Stopped && !prepared && !preparing) return;
        Unload();
        State = PlayState.Stopped;
        resumeOnFocusGain = false;
        AbandonFocus();
        UnregisterNoisy();
        UpdateSession();
        session.Active = false;
        PlaybackService.StopIfRunning();
        RaiseChanged();
    }

    public void Next() => Advance(userInitiated: true);

    public void Previous()
    {
        if (order.Length == 0) return;
        if (prepared && Position > PreviousRestartThresholdMs)
        {
            SeekTo(0);
            return;
        }
        if (pos > 0) pos--;
        else if (Repeat == RepeatMode.All) pos = order.Length - 1;
        else pos = 0;
        consecutiveErrors = 0;
        MoveToCurrent();
    }

    public void SeekTo(int ms)
    {
        if (!prepared) return;
        try { mp.SeekTo(ms); } catch { }
        UpdateSession();
    }

    public void ToggleShuffle()
    {
        Shuffle = !Shuffle;
        prefs.Edit()!.PutBoolean("shuffle", Shuffle)!.Apply();
        if (queue.Count > 0) BuildOrder(Math.Max(0, CurrentIndex));
        RaiseChanged();
    }

    public void CycleRepeat()
    {
        Repeat = Repeat switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off };
        prefs.Edit()!.PutInt("repeat", (int)Repeat)!.Apply();
        RaiseChanged();
    }

    /// <summary>Moves to the next track. Returns false when the end of the queue was reached.</summary>
    bool Advance(bool userInitiated)
    {
        if (order.Length == 0) return false;
        if (pos < order.Length - 1) pos++;
        else if (Repeat == RepeatMode.All || userInitiated)
        {
            if (Shuffle) BuildOrder(order[Random.Shared.Next(order.Length)]);
            else pos = 0;
        }
        else
        {
            // Reached the end of the queue: stop and rewind to the first track.
            pos = 0;
            Stop();
            ReadMetadata(CurrentPath);
            SaveQueue();
            RaiseChanged();
            return false;
        }
        if (userInitiated) consecutiveErrors = 0;
        MoveToCurrent();
        return true;
    }

    void MoveToCurrent()
    {
        if (State == PlayState.Stopped)
        {
            ReadMetadata(CurrentPath);
            SaveQueue();
            RaiseChanged();
        }
        else LoadCurrent(play: State == PlayState.Playing);
    }

    // ------------------------------------------------------- MediaPlayer

    void Unload()
    {
        prepared = preparing = playWhenReady = false;
        try { mp.Reset(); } catch { }
    }

    void LoadCurrent(bool play)
    {
        var path = CurrentPath;
        Unload();
        if (path == null) { Stop(); return; }

        ReadMetadata(path);
        SaveQueue();
        playWhenReady = play;
        State = play ? PlayState.Playing : PlayState.Paused;
        if (play) AfterStartedPlaying();

        try
        {
            mp.SetDataSource(path);
            preparing = true;
            mp.PrepareAsync();
        }
        catch (Exception)
        {
            preparing = false;
            // Report asynchronously so a run of unreadable files can't recurse deeply.
            handler.Post(OnError);
        }
        UpdateSession();
        RaiseChanged();
    }

    void OnPrepared()
    {
        preparing = false;
        prepared = true;
        consecutiveErrors = 0;
        if (playWhenReady) StartPlayback();
        else { UpdateSession(); RaiseChanged(); }
    }

    void StartPlayback()
    {
        if (!RequestFocus())
        {
            Toast.MakeText(ctx, "Another app is using audio right now", ToastLength.Short)!.Show();
            if (State == PlayState.Playing) State = PlayState.Paused;
            playWhenReady = false;
            RaiseChanged();
            return;
        }
        try { mp.Start(); } catch { OnError(); return; }
        playWhenReady = false;
        State = PlayState.Playing;
        AfterStartedPlaying();
        UpdateSession();
        RaiseChanged();
    }

    void AfterStartedPlaying()
    {
        RequestFocus();
        RegisterNoisy();
        session.Active = true;
        PlaybackService.EnsureRunning(ctx);
    }

    void OnCompletion()
    {
        if (!prepared) return;
        if (Repeat == RepeatMode.One)
        {
            try { mp.SeekTo(0); mp.Start(); } catch { }
            UpdateSession();
            return;
        }
        Advance(userInitiated: false);
    }

    void OnError()
    {
        var failed = CurrentPath;
        Unload();
        if (failed != null)
            Toast.MakeText(ctx, $"Can't play \"{Path.GetFileName(failed)}\"", ToastLength.Short)!.Show();

        consecutiveErrors++;
        if (State == PlayState.Stopped || consecutiveErrors >= queue.Count)
        {
            consecutiveErrors = 0;
            Stop();
            return;
        }
        Advance(userInitiated: false);
    }

    void ReadMetadata(string? path)
    {
        if (path == null) { Title = Subtitle = null; return; }
        Title = AudioFiles.DisplayName(path);
        Subtitle = Path.GetFileName(Path.GetDirectoryName(path));
        if (AudioFiles.IsMidi(path) || !File.Exists(path)) return;

        var r = new MediaMetadataRetriever();
        try
        {
            r.SetDataSource(path);
            var title = r.ExtractMetadata(MetadataKey.Title);
            var artist = r.ExtractMetadata(MetadataKey.Artist);
            var album = r.ExtractMetadata(MetadataKey.Album);
            if (!string.IsNullOrWhiteSpace(title)) Title = title.Trim();
            var parts = new[] { artist, album }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).ToList();
            if (parts.Count > 0) Subtitle = string.Join(" — ", parts);
        }
        catch { /* untagged or unreadable: keep the file name */ }
        finally
        {
            try { r.Release(); } catch { }
        }
    }

    // ------------------------------------------------ focus / noisy / session

    bool RequestFocus()
    {
        focusRequest ??= new AudioFocusRequestClass.Builder(AudioFocus.Gain)
            .SetAudioAttributes(attributes)!
            .SetWillPauseWhenDucked(false)!
            .SetOnAudioFocusChangeListener(new FocusListener(this))!
            .Build()!;
        return audio.RequestAudioFocus(focusRequest) != AudioFocusRequest.Failed;
    }

    void AbandonFocus()
    {
        if (focusRequest != null) audio.AbandonAudioFocusRequest(focusRequest);
    }

    void OnFocusChange(AudioFocus change)
    {
        switch (change)
        {
            case AudioFocus.Loss:
                Pause(fromFocusLoss: false);
                break;
            case AudioFocus.LossTransient:
                if (State == PlayState.Playing) Pause(fromFocusLoss: true);
                break;
            case AudioFocus.Gain:
                if (resumeOnFocusGain && State == PlayState.Paused) Play();
                resumeOnFocusGain = false;
                break;
        }
    }

    void RegisterNoisy()
    {
        if (noisyReceiver != null) return;
        noisyReceiver = new NoisyReceiver(this);
        ctx.RegisterReceiver(noisyReceiver, new IntentFilter(AudioManager.ActionAudioBecomingNoisy));
    }

    void UnregisterNoisy()
    {
        if (noisyReceiver == null) return;
        try { ctx.UnregisterReceiver(noisyReceiver); } catch { }
        noisyReceiver = null;
    }

    void UpdateSession()
    {
        const long actions = PlaybackState.ActionPlay | PlaybackState.ActionPause | PlaybackState.ActionPlayPause
            | PlaybackState.ActionStop | PlaybackState.ActionSkipToNext | PlaybackState.ActionSkipToPrevious
            | PlaybackState.ActionSeekTo;
        var code = State switch
        {
            PlayState.Playing => PlaybackStateCode.Playing,
            PlayState.Paused => PlaybackStateCode.Paused,
            _ => PlaybackStateCode.Stopped,
        };
        session.SetPlaybackState(new PlaybackState.Builder()
            .SetActions(actions)!
            .SetState(code, Position, State == PlayState.Playing && prepared ? 1f : 0f)!
            .Build());
        session.SetMetadata(new MediaMetadata.Builder()
            .PutString(MediaMetadata.MetadataKeyTitle, Title ?? "")!
            .PutString(MediaMetadata.MetadataKeyArtist, Subtitle ?? "")!
            .PutLong(MediaMetadata.MetadataKeyDuration, Duration)!
            .Build());
    }

    void RaiseChanged() => Changed?.Invoke();

    // ------------------------------------------------------- persistence

    void SaveQueue()
    {
        try
        {
            File.WriteAllLines(queueFile, queue);
            prefs.Edit()!.PutInt("current", CurrentIndex)!.Apply();
        }
        catch { }
    }

    void RestoreQueue()
    {
        try
        {
            if (!File.Exists(queueFile)) return;
            queue = File.ReadAllLines(queueFile).Where(l => l.Length > 0).ToList();
            if (queue.Count == 0) return;
            int current = Math.Clamp(prefs.GetInt("current", 0), 0, queue.Count - 1);
            BuildOrder(current);
            ReadMetadata(CurrentPath);
        }
        catch { queue = new(); order = Array.Empty<int>(); pos = -1; }
    }

    // ------------------------------------------------------- Java glue

    sealed class FocusListener : Java.Lang.Object, AudioManager.IOnAudioFocusChangeListener
    {
        readonly Player p;
        public FocusListener(Player p) => this.p = p;
        public void OnAudioFocusChange(AudioFocus focusChange) => p.OnFocusChange(focusChange);
    }

    sealed class NoisyReceiver : BroadcastReceiver
    {
        readonly Player p;
        public NoisyReceiver(Player p) => this.p = p;
        // Headphones unplugged / Bluetooth disconnected: pause instead of blasting the speaker.
        public override void OnReceive(Context? context, Intent? intent) => p.Pause();
    }

    sealed class SessionCallback : MediaSession.Callback
    {
        readonly Player p;
        public SessionCallback(Player p) => this.p = p;
        public override void OnPlay() => p.Play();
        public override void OnPause() => p.Pause();
        public override void OnStop() => p.Stop();
        public override void OnSkipToNext() => p.Next();
        public override void OnSkipToPrevious() => p.Previous();
        public override void OnSeekTo(long pos) => p.SeekTo((int)pos);
    }
}
