namespace Nightwave;

// One-time, local, best-effort upgrade from a 1.x player that has no snapshot.
// Use only a local retained original. Never carry old chat or voice text across.
internal static class LegacyHandover
{
    sealed record State(Guid? TrackId, double Seconds, int Visual, PlaylistRow[] Playlist);
    static async Task<State> Live() => await Local.Http.GetFromJsonAsync<State>(PhoneServer.Address+"/state?playlist=1")
        ?? throw new InvalidDataException("No station");
    static PlaylistRow[] Rows(State state)=>state.Playlist.Where(r=>r.Section is "Now playing" or "Up next" &&
        r.Id.HasValue && r.Status=="Ready").Take(3).ToArray();
    internal static async Task Prepare(string folder,bool desktop)
    {
        Paths.Models=Models.Load();
        Paths.Songs=Path.GetFullPath(folder);
        string snapshot=Path.Combine(Paths.Data,"resume.nw");
        if (File.Exists(snapshot)) throw new IOException("An existing resume file must be consumed first");
        var exe=PhoneServer.FindEncoder(Paths.Models.Ffmpeg)??throw new IOException("No decoder");
        var start=await Live();
        var rows=Rows(start);
        if (rows.Length==0 || rows[0].Id!=start.TrackId) throw new IOException("Current song not saved");
        var archive=RecordingLibrary.Scan(false).Where(e=>!e.Legacy).ToList();
        var bus=new Mixer();
        bus.Apply(Settings.Load());
        foreach (var row in rows)
        {
            var file=archive.FirstOrDefault(e=>e.Row is { } meta && meta.Title==row.Title && meta.Bpm==row.Bpm &&
                meta.Genre==row.Genre && Math.Abs(meta.Length-row.Length)<=1 && (meta.Prompt??"")== (row.Prompt??""))
                ??throw new InvalidDataException("No matching original");
            archive.Remove(file);
            string stem=Path.GetFileNameWithoutExtension(file.Path);
            int seed=int.Parse(stem[(stem.LastIndexOf(" - ",StringComparison.Ordinal)+3)..],CultureInfo.InvariantCulture);
            var track=new Tune(row.Title,row.Genre,row.Bpm,"",row.Prompt??"",seed){Vocals=file.Vocals==true};
            bus.Load(new Song(track,await Replay.Decode(exe,file,CancellationToken.None),"",row.Id));
        }
        var end=await Live();
        if (!Rows(end).Select(r=>r.Id).SequenceEqual(rows.Select(r=>r.Id))) throw new IOException("Live queue changed. Try again.");
        var current=bus.Production.Now!;
        current.Scene=end.Visual;
        bus.Seek(end.Seconds/(current.Length-1));
        bus.ResumeDesktop=desktop;
        bus.SaveResume();
        if (!File.Exists(snapshot)) throw new IOException("Snapshot unavailable");
        Console.WriteLine($"Recovered current song at {end.Seconds:F1}s plus {rows.Length-1} finished songs");
    }
}
