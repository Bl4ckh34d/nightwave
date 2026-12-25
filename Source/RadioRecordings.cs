namespace Nightwave;

internal sealed partial class Radio
{
    readonly object storage = new();
    RecordingLibrary? archive;
    readonly CancellationTokenSource converting = new();
    internal Task Migration { get; private set; } = Task.CompletedTask;
    readonly HashSet<Task> saving = [];
    readonly System.Collections.Concurrent.ConcurrentDictionary<Guid,byte> preparing = new();

    // Only the actual player and isolated archive tests open this directory.
    internal void OpenArchive()
    {
        lock (storage)
        {
            if (archive != null) return;
            archive = new RecordingLibrary();
            Bus.NewRecording=bpm=>StartRecording(bpm);
            Bus.ResumeRecording=bookmark=>StartRecording(bookmark.Bpm,bookmark);
            MusicSaveError = archive.Apply(false,Options.MusicFiles,startup:true);
            VoiceSaveError = archive.Apply(true,Options.NarratorFiles,startup:true);
            Migrate();
        }
    }

    internal bool ResumeSession() => Bus.RestoreResume(Options,track=>
        archive?.Available.Values.FirstOrDefault(e=>RecordingLibrary.Matches(e,track))?.Row?.Id);

    public void Update(Settings options,Guid visitor=default,GuestSet? order=null)
    {
        var previous = Options;
        if(order==null) options=ContinueSet(options);
        if(previous.LiveSet && !options.LiveSet) Bus.EndingTempo=previous.SessionBpm;
        Options = options;
        Bus.Apply(options,visitor,order);
        lock (storage)
        {
            if (options.MusicFiles != previous.MusicFiles)
                MusicSaveError = archive?.Apply(false,options.MusicFiles,startup:!previous.KeepMusic);
            if (options.NarratorFiles != previous.NarratorFiles)
                VoiceSaveError = archive?.Apply(true,options.NarratorFiles,startup:!previous.KeepNarrator);
            if (options.KeepMusic && !previous.KeepMusic || options.KeepNarrator && !previous.KeepNarrator)
                Migrate();
        }
    }

    internal async Task CloseArchive()
    {
        converting.Cancel();
        Task[] pending;
        lock (storage) pending = saving.Append(Migration).ToArray();
        await Task.WhenAll(pending);
        await Task.WhenAll(recordings.ToArray());
        converting.Dispose();
    }

    // Convert each retained WAV once, independently of playback. Preserve its
    // original timestamp, playlist ID and prompt. Unfinished work resumes on launch.
    void Migrate()
    {
        if (archive == null || archive.Legacy() is not { Length: > 0 } old) return;
        var previous = Migration;
        var stop = converting.Token;
        Migration = Task.Run(async () =>
        {
            await previous;
            foreach (var item in old)
            {
                if (stop.IsCancellationRequested) return;
                lock (storage) if (!archive.Contains(item)) continue;
                try
                {
                    var track = LegacyTrack(item);
                    await using (var input = RecordingLibrary.Open(item))
                        await track.Encode(input,stop,item.Voice);
                    if (stop.IsCancellationRequested) return;
                    if (track.Audio == null) throw new IOException("Encoder unavailable.");
                    lock (storage)
                    {
                        if (item.Voice ? Options.KeepNarrator : Options.KeepMusic)
                            archive.Replace(item,track.Audio);
                    }
                }
                catch (Exception e)
                {
                    if (item.Voice) VoiceSaveError = "Voice conversion failed";
                    else MusicSaveError = "Music conversion failed";
                    Paths.Log("Kept original recording after conversion error " + e.GetType().Name);
                }
            }
        });
    }

    static TrackFile LegacyTrack(RecordingLibrary.Entry item) => item.Row == null
        ? new TrackFile(new Tune("Nightwave announcement","Speech",0,"","",0),0) : new TrackFile(item.Row);

    internal Task SaveMusic(Song song, byte[] master) =>
        Save(song.Track,song.Download,master,null,null);

    internal Task SaveVoice(Tune track, float[] data, string host, bool owned = false) =>
        Save(track,new TrackFile(new Tune("Nightwave announcement","Speech",0,"","",0),data.Length/Song.Hz),null,owned ? data : data.ToArray(),host);

    // Live exports run independently of the legacy queue and the mixer. The
    // station owns just one MP3 for both the live cache and the permanent file.
    Task Save(Tune tune, TrackFile file, byte[]? master, float[]? speech, string? host)
    {
        bool voice = host != null;
        lock (storage)
        {
            if (voice ? !Options.KeepNarrator : !Options.KeepMusic) return Task.CompletedTask;
            if (!voice) preparing.TryAdd(file.Id,0);
            string path = RecordingLibrary.Destination(tune,host);
            var task = Task.Run(async () =>
            {
                try
                {
                    await file.Encode(master ?? Mp3Recording.VoiceWave(speech!),CancellationToken.None,voice);
                    if (file.Audio == null) throw new IOException("Encoder unavailable.");
                    lock (storage)
                    {
                        if (archive == null || (voice ? !Options.KeepNarrator : !Options.KeepMusic)) return;
                        Mp3Recording.Commit(path,file.Audio,voice);
                        if (voice) VoiceSaveError = archive.Apply(true,Options.NarratorFiles,saved:path);
                        else MusicSaveError = archive.Apply(false,Options.MusicFiles,saved:path,id:file.Id);
                    }
                }
                catch (Exception e)
                {
                    if (voice) VoiceSaveError = "Voice save failed";
                    else MusicSaveError = "Music save failed";
                    Paths.Log("MP3 export " + e.Message);
                }
                finally { if (!voice) preparing.TryRemove(file.Id,out _); }
            });
            saving.RemoveWhere(t=>t.IsCompleted);
            saving.Add(task);
            return task;
        }
    }

    internal string? DownloadStatus(TrackFile? file) => file == null ? null : !Options.KeepMusic ? "Off" :
        file.Live ? "Live mix" : preparing.ContainsKey(file.Id) ? "Encoding" :
        archive == null ? file.Status : archive.Available.ContainsKey(file.Id) ? "Ready" : "Off";

    internal async Task<TrackFile?> Download(Guid id, CancellationToken stop)
    {
        if (!Options.KeepMusic) return null;
        var live = Bus.FindTrack(id);
        if (archive == null) return live?.Audio != null ? live : null;
        if (!archive.Available.TryGetValue(id,out var entry)) return null;
        if (live?.Audio != null) return live;
        if(entry.Size>26_000_000 && !entry.Legacy) return null; // larger sets stream via SavedSet
        try
        {
            var song = new TrackFile(entry.Row!);
            await using var input = RecordingLibrary.Open(entry);
            if (entry.Legacy) await song.Encode(input,stop);
            else await song.ReadSaved(input,stop);
            return song.Audio != null && Options.KeepMusic && archive.Available.ContainsKey(id) ? song : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Paths.Log("Saved song download " + e.GetType().Name);
            return null;
        }
    }
}
