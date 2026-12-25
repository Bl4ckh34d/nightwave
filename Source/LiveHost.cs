using System.Text.RegularExpressions;

namespace Nightwave;

internal static partial class Host
{
    internal static async Task<HostLine?> CrowdCall(string host, string genre, string last, CancellationToken stop)
    {
        string prompt=$"""
            You are {host} at the decks of a packed {genre} night. Give the crowd one
            short shout in English, two to five words, only the words to yell.
            Go for physical energy and audience participation. No commentary,
            names, lyrics, songs, chat, instructions to a technician or stage directions.
            Avoid repeating this previous call: {last}
            Return one JSON object with only the string field "shout".
            """;
        var json=await Complete(prompt,true,stop,40,cpuOnly:true);
        var text=JsonNode.Parse(json)?["shout"]?.ToString().Trim();
        if(text==null || text.Length>42 || text==last ||
            !Regex.IsMatch(text,@"^[A-Za-z][A-Za-z'’\-]*(?:[, ]+[\w'’\-]+){1,4}[!?]*$")) return null;
        return new HostLine(text,"excited");
    }
}

internal sealed partial class Radio
{
    Task crowdVoice=Task.CompletedTask;
    Guid considered;
    string lastCall="";
    int quietSections;
    // One roll per section, not per producer tick. Leave at least one full
    // section untouched after a shout. This job never blocks the next render.
    void ConsiderCrowdCall(Song song,Settings host,CancellationToken stop)
    {
        if(!host.LiveSet || !host.Narrator || song.Deck==null || !crowdVoice.IsCompleted || !setVoice.IsCompleted ||
            considered==song.Download.Id || Bus.CommentWindow(song,16) is not long window) return;
        considered=song.Download.Id;
        if(quietSections>0) { quietSections--; return; }
        if(Random.Shared.Next(3)!=0) return;
        crowdVoice=MakeCrowdCall(song,host,window,stop);
    }

    internal async Task MakeCrowdCall(Song song,Settings host,long window,CancellationToken stop)
    {
        using var job=CancellationTokenSource.CreateLinkedTokenSource(stop);
        job.CancelAfter(TimeSpan.FromSeconds(31));
        bool Current() => !job.IsCancellationRequested && Options.LiveSet && Options.Narrator &&
            Options.Host==host.Host && Options.ExplicitBanter==host.ExplicitBanter && Bus.CommentWindow(song,0)==window;
        try
        {
            if(!Current()) return;
            var call=await Host.CrowdCall(host.Host,song.Track.Genre,lastCall,job.Token);
            if(call==null || !Current()) return;
            var pcm=await Host.Speak(call,host.Host,host.ExplicitBanter,song.Track,job.Token,3);
            var line=new Announcement(song.Track.Seed,song.Track.Seed,host.Host,pcm,
                host.ExplicitBanter,call.Text) {Hype=true};
            if(!Current() || !AirComment(song,window,line,null)) {Array.Clear(pcm);return;}
            lastCall=call.Text;
            quietSections=1;
        }
        catch(OperationCanceledException) when(job.IsCancellationRequested) {}
        catch(Exception e) { Paths.Log("Set shout "+e.GetType().Name); }
    }
}
