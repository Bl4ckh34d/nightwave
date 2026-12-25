namespace Nightwave;

internal static class Sophon
{
    internal sealed record Engine(string Python,string Source,string Weights);
    internal const string Revision="3a125cba1a24a14e308f410f0d51bea0ba6a03ce";
    internal static string Cache=>Path.Combine(Paths.Home,".cache","huggingface","hub",
        "models--adventists-ai--tag-tts","snapshots",Revision);

    internal static Engine? Find(Models models)
    {
        if(!models.SophonEnabled) return null;
        try
        {
            if(Path.IsPathFullyQualified(models.InstallFolder))
            {
                var home=Path.Combine(models.InstallFolder,"sophon");
                var installed=new Engine(Path.Combine(home,"env","Scripts","python.exe"),
                    Path.Combine(home,"CosyVoice"),Path.Combine(home,"tag-tts"));
                if(File.Exists(Path.Combine(home,"ready-"+Revision)) && Present(installed)) return installed;
            }
            // Reuse a local pair of VOX / Sophon virtual environments.
            if(!Path.IsPathFullyQualified(models.Vox) ||
                Directory.GetParent(models.Vox)?.Parent?.Parent is not { } tools) return null;
            var folder=Path.Combine(tools.FullName,"sophon");
            var file=Path.Combine(folder,"cosyvoice-root.txt");
            if(!File.Exists(file)) return null;
            var path=File.ReadAllText(file).Trim();
            if(!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\")) return null;
            var local=new Engine(Path.Combine(folder,"Scripts","python.exe"),path,Cache);
            return Present(local)?local:null;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    static bool Present(Engine e)=>File.Exists(e.Python) &&
        File.Exists(Path.Combine(e.Source,"cosyvoice","cli","cosyvoice.py")) &&
        Install.TagFiles.All(f=>File.Exists(Path.Combine(e.Weights,f.Name)));

    // Estimate where the requested clause starts, then require a real interior
    // pause. Never insert into continuous speech just to satisfy the model.
    internal static int Pause(float[] speech,double position)
    {
        if(position<=0 || position>=1 || !double.IsFinite(position)) return -1;
        const int hop=Song.Hz/100;
        int target=(int)(position*speech.Length);
        int radius=Math.Min(Song.Hz*3/2, (int)(speech.Length*.14));
        int start=-1, best=-1;
        double score=double.NegativeInfinity;
        for(int frame=Math.Max(Song.Hz/4,target-radius);frame+hop<=Math.Min(speech.Length-Song.Hz/4,target+radius);frame+=hop)
        {
            double power=0;
            for(int i=frame;i<frame+hop;i++) power+=speech[i]*speech[i];
            if(power<hop*.0036*.0036)
            {
                if(start<0) start=frame;
                if(frame+hop-start>=10*hop)
                {
                    int mid=(frame+hop+start)/2;
                    double rank=Math.Min(frame+hop-start,25*hop)-Math.Abs(target-mid)*.6;
                    if(rank>score) { score=rank; best=mid; }
                }
            }
            else start=-1;
        }
        return best;
    }

    internal static float[] Insert(float[] speech,int at,float[] sound,string cue,int limit)
    {
        if(at<0 || at>=speech.Length || sound.Length<Song.Hz/8 || sound.Length>Song.Hz*23/10 ||
            sound.Length+speech.Length>limit || sound.Any(x=>!float.IsFinite(x))) return speech;
        double rms=Math.Sqrt(sound.Average(x=>(double)x*x));
        if(rms<.001) return speech;
        // VOX delivers normalized mono at .088 RMS. Apply the station's
        // de-esser and limiter once, after insertion.
        double target=cue switch { "breath"=>.014,"giggle"=>.036,_=>.047 };
        float gain=(float)Math.Min(target/rms,.6/sound.Max(x=>Math.Abs(x)));
        float[] joined=new float[speech.Length+sound.Length];
        Array.Copy(speech,joined,at);
        for(int i=0;i<sound.Length;i++) joined[at+i]=sound[i]*gain;
        Array.Copy(speech,at,joined,at+sound.Length,speech.Length-at);
        return joined;
    }

    internal static async Task<float[]> Add(float[] speech,string host,string? cue,double position,
        int maxSeconds,Func<double> secondsLeft,CancellationToken ct)
    {
        const double minRender=45;
        double reserve=speech.Length/(double)Song.Hz+10;
        if(cue is not ("laugh" or "giggle" or "breath") || host is not ("Mara" or "Miles") ||
            speech.Length>maxSeconds*Song.Hz-Song.Hz/4 || secondsLeft()<reserve+minRender) return speech;
        int at=Pause(speech,position);
        if(at<0 || Find(Paths.Models) is not { } engine) return speech;
        ct.ThrowIfCancellationRequested();
        try
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(Math.Min(65,Math.Max(0,secondsLeft()-reserve))));
            var token=deadline.Token;
            using var process=Local.Start(engine.Python,"-I","-B","-c",
                Encoding.UTF8.GetString(Local.Resource("sophon.py")),engine.Source,engine.Weights);
            using var stop=token.Register(()=>Local.End(process));
            try
            {
                var errors=process.StandardError.ReadToEndAsync();
                using var output=new MemoryStream();
                var read=process.StandardOutput.BaseStream.CopyToAsync(output,token);
                var job=new { cue, seed=Random.Shared.Next(1,int.MaxValue), profile=Local.Resource(host+".wav") };
                await process.StandardInput.WriteAsync(JsonSerializer.Serialize(job).AsMemory(),token);
                process.StandardInput.Close();
                var done=Task.WhenAll(read,process.WaitForExitAsync(token),errors);
                while(!done.IsCompleted && !token.IsCancellationRequested)
                {
                    if(secondsLeft()<=reserve) { deadline.Cancel(); break; }
                    await Task.WhenAny(done,Task.Delay(250,token));
                }
                await done;
                if(token.IsCancellationRequested || secondsLeft()<=reserve || process.ExitCode!=0 ||
                    output.Length%4!=0 || output.Length>Song.Hz*4*3) return speech;
                var effect=new float[output.Length/4];
                Buffer.BlockCopy(output.GetBuffer(),0,effect,0,(int)output.Length);
                return Insert(speech,at,effect,cue,maxSeconds*Song.Hz);
            }
            finally { Local.End(process); }
        }
        catch(Exception e) when(!ct.IsCancellationRequested)
        {
            if(e is not OperationCanceledException) Paths.Log("Optional Sophon cue skipped ("+e.GetType().Name+")");
            return speech;
        }
    }
}
