using System.Text.RegularExpressions;

namespace Nightwave;

internal static partial class Ace
{
    static string Adaptation(Tune t) =>
        $"{t.Genre}, {t.Bpm} BPM. Reimagine an original {t.Listener!.ScoreGenre} motif over strict {t.Genre} drums and bass. ";

    internal static int LyricBudget(Tune t)
    {
        int used=t.SetKey==null ? Caption(t).Length : LiveCaption(t).Length;
        if(t.Listener?.ScoreGenre!=null) used=Math.Max(used+Adaptation(t).Length,ScoreCaption(t).Length);
        return TextBudget-used;
    }

    // Flash checks caption + lyrics, then adds its own caption/lyric headings
    // and truncates the combined LM prompt at 4096. Protect the final verse.
    internal const int TextBudget=4096-24;
    internal static void FitLyrics(JsonObject options)
    {
        var caption=options["caption"]!.GetValue<string>();
        int remaining=TextBudget-(options["lyrics"]?.GetValue<string>().Length??0);
        if(remaining<1) throw new InvalidDataException("Lyric budget exhausted");
        if(caption.Length<=remaining) return;
        int cut=caption.LastIndexOf(' ',remaining);
        if(cut<remaining*3/4) cut=char.IsHighSurrogate(caption[remaining-1]) ? remaining-1 : remaining;
        options["caption"]=caption[..cut].TrimEnd();
    }

    static string ScoreCaption(Tune track)
    {
        string source=track.Listener!.ScoreGenre!;
        string sound=track.Orchestration?.Arrangement ?? Genre.Resolve(source)?.Sound ?? source;
        return Tempo.Caption($"Original {source}. {sound}. {track.Listener.Theme} Write a distinctive melodic hook and chord progression. " +
            $"{track.Bars} bars, 4/4, {track.Bpm} BPM, {track.SetKey}. Eight-bar phrases. Instrumental first and last eight bars.",track.Bpm);
    }

    // Spend one score pass in the requested idiom, then one audio pass
    // on the actual set deck. Do not transcribe a throwaway recording.
    internal static JsonObject ScoreOptions(Tune track)
    {
        var options=new JsonObject
        {
            ["caption"]=ScoreCaption(track),
            ["lyrics"]=Lyrics(track),["music"]=false,["abc"]=true,["concurrency"]=1,
            ["duration"]=track.RenderSeconds(),["bpm"]=track.Bpm,["keyscale"]=track.SetKey,
            ["timesignature"]="4",["seed"]=track.Seed
        };
        FitLyrics(options);
        return options;
    }

    internal static bool FitsSet(string abc,Tune track)
    {
        if(abc.Length is <32 or >65536 || !abc.Contains('|')) return false;
        // Check every explicit tempo and meter instruction. The Flash
        // score takes precedence over the tempo in the render request.
        static string[] Values(string text,char tag) =>
            Regex.Matches(text,$@"(?:^|\[){tag}:[ \t]*([^%\]\r\n]+)",RegexOptions.Multiline,TimeSpan.FromMilliseconds(75))
                .Select(m=>m.Groups[1].Value.Replace(" ","").Trim()).ToArray();
        var meter=Values(abc,'M');
        var speed=Values(abc,'Q');
        return meter.Length>0 && meter.All(x=>x is "4/4" or "C") &&
            speed.Length>0 && speed.All(x=>x=="1/4="+track.Bpm || x==track.Bpm.ToString());
    }

    static async Task<string?> ComposeScore(Tune track,Action<string> status,int seconds,CancellationToken ct)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        var stop=limit.Token;
        ct.ThrowIfCancellationRequested();
        status("Scoring "+track.Listener!.ScoreGenre);
        var session=await Api("sessions",ScoreOptions(track),CancellationToken.None);
        string id=session["id"]?.ToString()??"";
        if(!Regex.IsMatch(id,"^[a-f0-9]{32}$")) throw new InvalidDataException("Missing score session");
        bool done=false;
        try
        {
            int seq=0;
            string score="";
            while(true)
            {
                var page=await Api($"sessions/{id}/events?since={seq}",null,stop);
                var events=page["events"]!.AsArray();
                foreach(var e in events)
                {
                    seq=e?["seq"]?.GetValue<int>()??(seq+1);
                    if(e?["event"]?.ToString()=="abc") score=e["text"]?.ToString()??score;
                    if(e?["event"]?.ToString()=="error") return null;
                }
                if(events.Count>=256) continue;
                switch(page["status"]?.ToString())
                {
                    case "complete":
                        done=true;
                        return FitsSet(score,track)?score:null;
                    case "failed": case "paused": case "stopped": return null;
                }
                await Task.Delay(580,stop);
            }
        }
        finally { await Release(id,track.Seed,!done); }
    }

    internal static async Task ArrangeCover(Tune track,JsonObject options,Action<string> status,int seconds,CancellationToken ct)
    {
        string? score=null;
        try { score=await ComposeScore(track,status,seconds,ct); }
        catch(Exception e) when(!ct.IsCancellationRequested && e is IOException or HttpRequestException or
            OperationCanceledException or InvalidDataException or JsonException or RegexMatchTimeoutException)
        {
            Paths.Log("Set score fallback "+e.GetType().Name);
        }
        ct.ThrowIfCancellationRequested();
        if(score!=null)
        {
            options["score"]=score;
            status("Arranging "+track.Genre);
        }
        else
        {
            // The request is still attached to this slot if the score
            // pass times out. Keep the locked beat and the listener's idea.
            Direct(track,options,status);
        }
    }

    static void Direct(Tune track,JsonObject options,Action<string> status)
    {
        options.Remove("score");
        options["caption"]=Adaptation(track)+options["caption"]?.ToString();
        FitLyrics(options);
        status("Adapting "+track.Listener!.ScoreGenre);
    }

    internal static async Task<JsonNode> Submit(Tune track,JsonObject options,Action<string> status,
        CancellationToken ct,Func<JsonObject,Task<JsonNode>> send)
    {
        // Flash otherwise writes a second description that can replace the chosen sounds.
        // Keep the full mix / timing directions in caption and only the musical brief in the plan.
        if(track.Orchestration!=null)
        {
            string plan=track.LockedTempo ? Tempo.Caption(track.Prompt,track.Bpm) : track.Prompt;
            if(plan.Length is >0 and <=2048 && !Regex.IsMatch(plan,@"</?think>|<\|[^|]*\|>",RegexOptions.IgnoreCase))
                options["plan_caption"]=plan;
        }
        // Only a definitive rejection before session creation is safe to
        // retry. A timeout could otherwise create a duplicate render.
        while(true)
        {
            try { return await send(options); }
            catch(Local.ResponseError e) when(e.Status is System.Net.HttpStatusCode.BadRequest or
                System.Net.HttpStatusCode.UnprocessableEntity)
            {
                ct.ThrowIfCancellationRequested();
                // Each retry consumes one optional field. An older service can still
                // render Gemma's original caption, including the requested instruments.
                if(e.Message.Contains("plan_caption",StringComparison.OrdinalIgnoreCase) &&
                    options.Remove("plan_caption")) continue;
                if(!options.ContainsKey("score")) throw;
                Direct(track,options,status);
            }
        }
    }
}
