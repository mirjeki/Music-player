# Music Player

A simple, offline music player for Android, written in C# (.NET for Android).

- **No ads, no tracking, no internet.** The app doesn't even request the internet permission, so it physically can't go online.
- **Plays MP3, OGG and MIDI** (plus WAV, FLAC, M4A/AAC and Opus). MIDI files are played by your phone's built-in synthesizer, so nothing extra is needed.
- **Folder browser.** Browse your phone's storage and SD card just like a file manager.
- **Playlists.** Create, rename, reorder and delete playlists.
- **Controls:** play/pause, stop, previous, next, a seek bar, shuffle and repeat (off / all / one).
- Keeps playing with the screen off. Controls also appear in the notification shade, on the lock screen, and work with headset/Bluetooth buttons.
- Pauses automatically when headphones are unplugged or a call comes in.

## Install on your phone

1. On your phone, download **[`apk/MusicPlayer.apk`](apk/MusicPlayer.apk)**. Open it on GitHub, then tap the **Download raw file** button (⤓).
2. Open the downloaded file. Android will ask you to allow installing apps from your browser or file manager ("Install unknown apps"). Allow it, go back, and tap **Install**.
   - Google Play Protect may warn that it doesn't recognise the app. Tap **More details → Install anyway**. It warns about any app that wasn't installed from the Play Store.
3. Open **Music Player** and allow it to access your music/audio when asked.

Requires Android 8.0 or newer.

## How to use

The app has three tabs: **Folders**, **Playlists** and **Now playing**. The player controls are always at the bottom.

**Folders**
- Tap a folder to open it. Use the ← button or your phone's back gesture to go up.
- Tap a song to play it. The rest of the songs in that folder follow it in the queue.
- **Play all** plays every song in the current folder.
- **Long-press** a song or folder for more options: add to a playlist, add to the queue, or play/shuffle a whole folder including its subfolders.
- The **⋮** menu has the same options for the folder you're in.

**Playlists**
- **+ New** creates a playlist. You can also create one from any "Add to playlist…" menu.
- Tap a playlist to see its songs. Tap a song to play the playlist from there.
- Long-press a song in a playlist to move it up or down, or remove it.
- Long-press a playlist (or use **⋮** inside it) to shuffle, rename or delete it. Deleting a playlist never deletes your music files.

**Now playing**
- Shows the play queue. Tap any song to jump to it, or long-press to remove it.
- **Save as playlist** turns the current queue into a playlist.

**Buttons:** 🔀 shuffle · ⏮ previous (restarts the song if it's more than 3 seconds in) · ⏹ stop · ⏯ play/pause · ⏭ next · 🔁 repeat (tap to cycle: off → all → one).

### Some files or folders don't show up?

By default Android only lets the app see audio files. If something is missing, go to the **Folders** tab and tap **⋮ → Allow access to all files…**, then switch the setting on for Music Player.

## Building it yourself

The ready-made APK lives in [`apk/`](apk/). To rebuild it:

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download), then run `dotnet workload install android`.
2. Install the Android SDK (platform 36 and build-tools) and a JDK 17+. Point `ANDROID_HOME` and `JAVA_HOME` at them.
3. Run `./build.sh`. It writes `apk/MusicPlayer.apk`.

You can also open `src/MusicPlayer/MusicPlayer.csproj` in Visual Studio or Rider and deploy straight to a phone over USB.

### Code layout

| File | What it does |
| --- | --- |
| `src/MusicPlayer/MainActivity.cs` | The screen: folder browser, playlists, queue and control bar |
| `src/MusicPlayer/Player.cs` | Playback engine: queue, shuffle/repeat, audio focus, lock-screen/headset controls |
| `src/MusicPlayer/PlaybackService.cs` | Background service and the playback notification |
| `src/MusicPlayer/PlaylistStore.cs` | Saves playlists as `.m3u8` files in the app's private storage |
| `src/MusicPlayer/AudioFiles.cs` | Supported file types, folder listing and sorting |
