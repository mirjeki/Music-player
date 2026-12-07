using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics.Drawables;
using Android.OS;

namespace MusicPlayer;

/// <summary>
/// Foreground service that keeps music playing while the screen is off or the
/// app is in the background, and shows the playback notification with
/// previous / play-pause / next / stop buttons.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeMediaPlayback)]
public class PlaybackService : Service
{
    const string ChannelId = "playback";
    const int NotificationId = 1;
    const string ActionPlayPause = "com.mirjeki.musicplayer.PLAY_PAUSE";
    const string ActionNext = "com.mirjeki.musicplayer.NEXT";
    const string ActionPrev = "com.mirjeki.musicplayer.PREV";
    const string ActionStop = "com.mirjeki.musicplayer.STOP";

    static PlaybackService? running;
    Player? player;

    public static void EnsureRunning(Context ctx)
    {
        if (running != null) return;
        try
        {
            ctx.StartForegroundService(new Intent(ctx, typeof(PlaybackService)));
        }
        catch (Exception)
        {
            // Android can refuse to start a foreground service while the app is in the
            // background (e.g. a headset button press long after playback stopped).
            // Playback still works; it just isn't protected from being closed.
        }
    }

    public static void StopIfRunning()
    {
        var s = running;
        if (s == null) return;
        running = null;
        s.StopForeground(StopForegroundFlags.Remove);
        s.StopSelf();
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override void OnCreate()
    {
        base.OnCreate();
        running = this;
        player = Player.Get(this);
        player.Changed += OnPlayerChanged;
        CreateChannel();
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        running = this;
        // Must go foreground promptly after StartForegroundService, whatever the action.
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
            StartForeground(NotificationId, BuildNotification(), ForegroundService.TypeMediaPlayback);
        else
            StartForeground(NotificationId, BuildNotification());

        var p = player!;
        switch (intent?.Action)
        {
            case ActionPlayPause: p.TogglePlayPause(); break;
            case ActionNext: p.Next(); break;
            case ActionPrev: p.Previous(); break;
            case ActionStop: p.Stop(); break;
        }
        if (p.State == PlayState.Stopped) StopIfRunning();
        return StartCommandResult.NotSticky;
    }

    public override void OnTaskRemoved(Intent? rootIntent)
    {
        // App swiped away from recents: keep playing if music is on, otherwise shut down.
        if (player?.State != PlayState.Playing) player?.Stop();
        base.OnTaskRemoved(rootIntent);
    }

    public override void OnDestroy()
    {
        if (player != null) player.Changed -= OnPlayerChanged;
        if (running == this) running = null;
        base.OnDestroy();
    }

    void OnPlayerChanged()
    {
        if (running != this || player == null || player.State == PlayState.Stopped) return;
        var nm = (NotificationManager?)GetSystemService(NotificationService);
        nm?.Notify(NotificationId, BuildNotification());
    }

    void CreateChannel()
    {
        var nm = (NotificationManager)GetSystemService(NotificationService)!;
        var channel = new NotificationChannel(ChannelId, "Playback", NotificationImportance.Low)
        {
            Description = "Shows the current track and playback controls",
        };
        channel.SetShowBadge(false);
        nm.CreateNotificationChannel(channel);
    }

    PendingIntent ServiceIntent(string action, int requestCode)
    {
        var intent = new Intent(this, typeof(PlaybackService)).SetAction(action);
        return PendingIntent.GetService(this, requestCode, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;
    }

    Notification.Action MakeAction(int icon, string title, string action, int requestCode) =>
        new Notification.Action.Builder(Icon.CreateWithResource(this, icon), title, ServiceIntent(action, requestCode)).Build()!;

    Notification BuildNotification()
    {
        var p = player ?? Player.Get(this);
        bool playing = p.State == PlayState.Playing;

        var open = new Intent(this, typeof(MainActivity)).SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        var contentIntent = PendingIntent.GetActivity(this, 0, open, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

        var style = new Notification.MediaStyle()
            .SetMediaSession(p.Session.SessionToken)!
            .SetShowActionsInCompactView(0, 1, 2)!;

        return new Notification.Builder(this, ChannelId)
            .SetSmallIcon(Resource.Drawable.ic_notification)!
            .SetContentTitle(p.Title ?? "Music Player")!
            .SetContentText(p.Subtitle ?? "")!
            .SetContentIntent(contentIntent)!
            .SetDeleteIntent(ServiceIntent(ActionStop, 5))!
            .SetVisibility(NotificationVisibility.Public)!
            .SetOnlyAlertOnce(true)!
            .SetShowWhen(false)!
            .SetOngoing(playing)!
            .AddAction(MakeAction(Resource.Drawable.ic_prev, "Previous", ActionPrev, 1))!
            .AddAction(playing
                ? MakeAction(Resource.Drawable.ic_pause, "Pause", ActionPlayPause, 2)
                : MakeAction(Resource.Drawable.ic_play, "Play", ActionPlayPause, 2))!
            .AddAction(MakeAction(Resource.Drawable.ic_next, "Next", ActionNext, 3))!
            .AddAction(MakeAction(Resource.Drawable.ic_stop, "Stop", ActionStop, 4))!
            .SetStyle(style)!
            .Build()!;
    }
}
