namespace Nightwave;

internal sealed partial class Radio
{
    public readonly Mixer Bus;
    public readonly ListenerInbox Inbox = new();
    public readonly ListenerNames Names = new();
    internal readonly Presence Audience = new();
    public volatile Settings Options;
    public volatile string Status = "Ready";
    public volatile string VoiceState = "";
    public volatile string? Fault, MusicSaveError, VoiceSaveError;
    public volatile Tune? Upcoming;
    public volatile bool DesignFallback;
    public volatile bool Running;
    public volatile bool StoppedByUser;
    public volatile bool Stopping;
    public int Listeners => Bus.Audience(Running && !Stopping);
    // Resolve only current stream subscriptions. No lease, cookie, or chat history is exposed.
    internal string[] TunedIn()=> Bus.AudienceSessions(Running && !Stopping,Names)
        .Select(session=>Names.ListeningName(session)).ToArray();
    readonly HashSet<string> used = [];
    readonly Queue<Tune> recent = [];
    long nextText, nextReaction;
    internal static int ReactionDelay() => Random.Shared.Next(15000,30001);
    internal static int TextDelay() => Random.Shared.Next(35000,60001);
    CancellationTokenSource? life;
    Task? broadcast;
    Task midSpeech = Task.CompletedTask;
    public Radio(Settings settings)
    {
        Options=settings;
        Inbox.MaraOnDuty=()=>Options is { Narrator:true, Host:"Mara" };
        Bus=new(Inbox.Chat);
        Inbox.RequestQueued=Bus.DropStandby;
        Bus.Apply(settings);
    }

    public void Start(bool phoneOnly = false)
    {
        if (Stopping) return;
        StoppedByUser = false;
        if (Running) { if (!phoneOnly) Bus.Pause(false); return; }
        Bus.Apply(Options);
        Bus.Pause(phoneOnly);
        life = new();
        Running = true;
        Fault = null;
        Status = "Starting station";
        broadcast = Task.Run(() => Produce(life.Token));
    }
    public async Task Stop(bool resumeOnOpen=false)
    {
        if (Stopping) return;
        if (!Running)
        {
            if (resumeOnOpen) await Task.Run(Bus.SaveResume);
            Bus.Clear();
            return;
        }
        Stopping = true;
        Bus.ResumeDesktop=resumeOnOpen && !Bus.State.Paused && !Bus.Muted && !Bus.StationPaused;
        Bus.Pause(true);
        life!.Cancel();
        try { await broadcast!; }
        catch (OperationCanceledException) { }
        catch (Exception e) { Paths.Log(e.ToString()); }
        await Task.WhenAll(midSpeech,crowdVoice,setVoice,mixJob,standbyJob);
        life.Dispose();
        life = null;
        if (archive!=null) replay.Record(Bus,closing:true);
        if (resumeOnOpen) await Task.Run(Bus.SaveResume);
        Bus.Clear();
        Inbox.EndProduction();
        Inbox.Chat.EndSession();
        Upcoming = null;
        VoiceState = "";
        Status = "Ready";
        Fault = null;
        Running = false;
        Stopping = false;
    }
    void Remember(Tune t)
    {
        recent.Enqueue(t with { Listener = null });
        while (recent.Count > Host.MusicHistory) recent.Dequeue();
    }
    internal static bool RadioIntro(bool set,Song? from,Song? to) =>
        !set && from is {Deck:null} && to is {Deck:null};

    // One backup by default. A listener can claim the slot *after* that
    // backup without displacing a ready section, even during a long build.
    internal static bool OpenSetSlot(ProgramQueue queue,int lead,bool wish) =>
        queue.Second==null && (wish || queue.Next==null && (queue.Now?.Deck==null || lead<=100));

    internal bool QueueProduction(Song? after,Song rendered,Announcement? voice,StudioMessage? delivered)
    {
        if(delivered!=null) rendered.ChatPost=Inbox.Chat.Find(delivered);
        if(!Bus.Enqueue(after,rendered,voice)) return false;
        if(delivered!=null) Inbox.Delivered(delivered);
        return true;
    }

    string[] Phrasing(string host)=>[..Bus.PreparedWords(host),..Inbox.Chat.RecentLines(host)];

    async Task Produce(CancellationToken ct)
    {
        used.Clear();
        recent.Clear();
        var restored=Bus.Production;
        foreach (var song in new[]{restored.Now,restored.Next,restored.Second})
            if (song!=null) { Remember(song.Track); used.Add(song.Track.Genre); }
        var missed = new HashSet<(int From, int To, string Speaker, bool Explicit)>();
        long lastTopic = 0, nextCheck = 0, nextPoll = 0;
        StudioMessage? reserved = null;
        var attemptedComments = new HashSet<StudioMessage>(ReferenceEqualityComparer.Instance);
        async Task<bool> TryComment(ProgramQueue decks, Settings host, StudioMessage? assigned = null, bool rendering = false)
        {
            if(host.LiveSet || decks.Now?.Deck!=null)
            {
                if(decks.Now!=null && midSpeech.IsCompleted) ConsiderCrowdCall(decks.Now,host,ct);
                return false;
            }
            long now = Environment.TickCount64;
            if (!midSpeech.IsCompleted || !host.Narrator || decks.Now is not { } playing || decks.Next==null || now < nextCheck ||
                now < nextPoll || Bus.CommentWindow(playing,40) is not long window) return false;
            nextPoll = now + 2000;
            StudioChat.Discussion room;
            if (Inbox.MidSongQuestion(assigned,attemptedComments) is { } question)
            {
                attemptedComments.Add(question.Note);
                room = new(0,null,question);
            }
            else
            {
                // An in-flight intro may already cover the room. Its direct
                // request is excluded separately by identity.
                if (rendering) return false;
                room = Inbox.Chat.Recent();
                if (!room.Ready || room.Last == null || room.Through <= lastTopic)
                {
                    if (Audience.Peek() == null) return false;
                    room=default;
                }
                else lastTopic = room.Through;
            }
            nextCheck = now + Random.Shared.Next(35000,55001);
            // Hand CUDA back to the producer as soon as Gemma exits. Vox
            // records on CPU while song two is written and rendered. If ACE
            // is already running, use only CPU and never delay its publication.
            var written = !rendering && decks.Second == null
                ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) : null;
            midSpeech = JoinChat(playing,window,host,room,ct,cpuOnly:rendering,written);
            if (written == null) return true;
            await written.Task;
            if (midSpeech.IsCompleted || Bus.CommentWindow(playing,0) != window || Options != host) return true;
            if (room.Last?.Direct==true) reserved = room.Last.Note;
            return false;
        }
        while (!ct.IsCancellationRequested)
        {
            if (midSpeech != Task.CompletedTask)
            {
                await midSpeech;
                midSpeech = Task.CompletedTask;
                if (Bus.State.Speaking != null) nextText = Math.Max(nextText,Environment.TickCount64+18000);
            }
            Inbox.EndProduction();
            reserved = null;
            // Starting a new job always requires an audience.
            await Bus.WaitForAudience(ct);
            if (archive!=null) replay.Record(Bus);
            var queue = Bus.Production;
            var selected = Options;
            var booking=queue.Guest;
            bool opening=booking?.Opening!=null;
            if(selected.LiveSet) PlanTransition(ct);
            missed.RemoveWhere(x => x.To != queue.Next?.Track.Seed && x.To != queue.Second?.Track.Seed ||
                !selected.Narrator || x.Speaker != selected.Host || x.Explicit != selected.ExplicitBanter);
            // Rebuild only the missing transitions after a host or pool change.
            if (selected.Narrator && (await Repair(queue.Now, queue.Next, queue.HasBreak) ||
                                      await Repair(queue.Next, queue.Second, queue.HasSecondBreak))) continue;
            bool SetJob() => selected.LiveSet && (opening
                ? queue.Second==null && (booking!.Direct || !Bus.RestoringRadio)
                : OpenSetSlot(queue,Bus.ProgramLead,Inbox.Peek(false)!=null));
            bool urgent=SetJob();
            if (!urgent && await TryComment(queue, selected)) continue;
            bool returning=!selected.LiveSet && queue.Next!=null &&
                (queue.Now?.Deck!=null || queue.Next.Deck!=null || Bus.RestoringRadio);
            if (queue.Second != null || selected.LiveSet && !urgent || returning)
            {
                Bus.Refilled();
                Status = "Ready";
                if (selected.Narrator && queue.Now is { } song)
                {
                    var text=Environment.TickCount64>=nextText && Bus.CanType(song)
                        ? Inbox.Chat.Recent(forTyping:true) : default;
                    bool emojiOnly=text is not {Ready:true,Json:not null,Last:not null};
                    if(emojiOnly && Environment.TickCount64>=nextReaction && Bus.CanReact(song))
                        text=Inbox.Chat.Recent(forReactions:true);
                    bool TimeToSpeak() => SetJob() ||
                        !selected.LiveSet && song.Deck==null && Environment.TickCount64 >= nextCheck &&
                        Bus.CommentWindow(song, 40) != null && (Inbox.MidSongQuestion(null,attemptedComments) != null ||
                            Inbox.Chat.Recent() is { Ready: true } fresh && fresh.Through > lastTopic || Audience.Peek()!=null);
                    if(text is {Ready:true,Json:not null,Last:not null} && !TimeToSpeak())
                    {
                        await TypeInChat(song,selected,text,TimeToSpeak,ct,onlyEmoji:emojiOnly);
                        continue;
                    }
                }
                // With the queue full the normal producer sleeps until a handoff.
                // Recheck chat only while a host and a listener are present.
                await Bus.WaitForChange(ct, selected.LiveSet ? 1000 : selected.Narrator ? 3000 : Timeout.Infinite);
                continue;
            }
            var current = queue.Tail;
            async Task<bool> Repair(Song? from, Song? to, bool ready)
            {
                if (ready || from == null || to == null || !RadioIntro(selected.LiveSet,from,to)) return false;
                var key = (from.Track.Seed, to.Track.Seed, selected.Host, selected.ExplicitBanter);
                if (missed.Contains(key)) return false;
                var line = await MakeVoice(from.Track, to.Track, selected.Host, selected.ExplicitBanter, ct);
                if (line == null) missed.Add(key);
                else if (Options.Narrator && Options.Host == line.Host && Options.ExplicitBanter == line.ExplicitBanter)
                {
                    if (Bus.Narrate(line)) RememberVoice(line,to);
                }
                return true;
            }
            bool ordinaryBreak = !selected.LiveSet && current is {Deck:null};
            bool canSpeak = ordinaryBreak && selected.Narrator;
            var note = opening ? null : Inbox.BeginProduction(canSpeak,reserved);
            if (!selected.LiveSet && note==null && current?.Deck!=null && queue.Next==null && standbyJob.IsCompleted)
                standbyJob=PrepareStandby(queue,selected,ct);
            if (!selected.LiveSet && note==null && current?.Deck==null && current!=null && Bus.NeedsRefill && Inbox.Count==0 && archive!=null && selected.KeepMusic)
            {
                Bus.Refilled();
                if (await TryRefill(queue,selected,ct)) continue;
            }
            ListenerIdea? idea = opening ? await booking!.ReadOpening(selected,ct) : null;
            if (note != null)
            {
                Status = "Reading request";
                try
                {
                    idea = await Host.Interpret(note, selected.Host, selected.ExplicitBanter, ct, selected.Mixed, selected.Narrator ? Inbox.Mara : null, Inbox.Chat.Find(note)?.TypedBy(selected.Host),Inbox.Chat.BackgroundFor(note),selected.LiveSet,Phrasing(selected.Host));
                    if (idea.Declined) { Inbox.Decline(note,idea.Reply); continue; }
                    if(!idea.Music && selected.Narrator && (selected.LiveSet || current?.Deck!=null))
                    {
                        Inbox.AnswerInChat(note,selected.Host,idea.Reply);
                        continue;
                    }
                    if (!idea.Music && !canSpeak)
                    {
                        Inbox.HoldForHost(note);
                        idea = null;
                    }
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    // Preserve a direct genre request even if the host model is down.
                    // Never send the raw message to ACE.
                    if (LyricRequest.Read(note.Text) is { } requestedWords)
                        idea=requestedWords.Fallback(note,selected.Host,selected.ExplicitBanter,selected.Mixed);
                    else if (selected.Narrator && note.MusicCommand && Inbox.Mara.Decline(note,selected.Host) is { } declined)
                    { Inbox.Decline(note,declined.Reply); continue; }
                    else if (Genre.DirectRequest(note.Text) is { } requested)
                    {
                        string spoken=ListenerNames.Reading(note.Name)??"";
                        string address = spoken == "" ? "You got it" : $"You got it, {spoken}";
                        idea = new(requested.Name, "", $"{address}! Let's hear some {requested.Name}.", note.Name)
                        { Context = new(note.Text, selected.Host, selected.ExplicitBanter, "request", "", "",Inbox.Mara.IsOwner(note)) };
                    }
                    else if(note.MusicCommand && Tempo.Requested(note.Text) is >0 and var requestedTempo)
                        idea=new("",$"{requestedTempo} BPM","On it.",note.Name)
                        { Context=new(note.Text,selected.Host,selected.ExplicitBanter,"request","","",Inbox.Mara.IsOwner(note)) };
                    Paths.Log("Studio interpretation " + e.GetType().Name);
                }
            }
            // A spare slot is exclusively for a real music wish. In particular
            // a held question or an interpretation retry cannot fill it.
            if(selected.LiveSet && queue.Next!=null && idea?.Music!=true)
            {
                await Bus.WaitForChange(ct,1500);
                continue;
            }
            var activeOptions=Options;
            if(activeOptions.LiveSet!=selected.LiveSet || activeOptions.SetPreset!=selected.SetPreset ||
                !ReferenceEquals(booking,Bus.Production.Guest)) continue;
            selected=activeOptions;
            var style=booking!=null ? booking.Style(selected) :
                selected.LiveSet ? SetStyles.For(selected,current?.Deck?.Song.Track) : null;
            if(style!=null && !opening) idea=style.ArrangeRequest(idea,booking!=null);
            var rotation=style==null?selected:selected with {Genres=style.Genres};
            var draft = booking?.Prepare(idea,selected,current?.Track,used) ??
                ListenerIdea.Prepare(idea, rotation, current?.Track.Genre, used);
            if(booking==null && style!=null)
                draft=LiveDeck.Arrange(draft,selected.EffectiveBpm>0 ? selected.EffectiveBpm : style.Tempo,
                    current?.Deck!=null,current?.Track.SetKey) with {SetAnchor=style.Anchor.Length>0?style.Anchor:draft.Genre};
            else if(style==null) draft=Tempo.Radio(draft);
            var preview=selected.LiveSet ? new TaskCompletionSource<Song>(TaskCreationOptions.RunContinuationsAsynchronously) : null;
            using var job = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var models = Paths.Models;
            Upcoming = draft;
            Fault = null;
            DesignFallback = false;
            Task<Announcement?>? speech = null, dedication = null;
            CancellationTokenSource? voice = null;
            (string Host, bool Explicit)? attempted = null;
            Tune? plan = null;
            // The text worker and ACE take turns on a CUDA card. Once the intro
            // is written, CPU speech synthesis can overlap music generation.
            bool sharesGpu = Host.CudaInstalled;
            var scriptReady = canSpeak && sharesGpu
                ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) : null;
            var rendering = Render(draft, p => Volatile.Write(ref plan, p), scriptReady?.Task, job.Token, preview);
            Song? rendered = null;
            Task reactions=Task.CompletedTask;
            void ReactDuringRender()
            {
                if(rendering.IsCompleted || !reactions.IsCompleted || !midSpeech.IsCompleted ||
                    speech is {IsCompleted:false} || Environment.TickCount64<nextReaction ||
                    !Options.Narrator || Bus.Production is not {Now:{ } song,Next:not null} ||
                    !Bus.CanReact(song)) return;
                if(Inbox.Chat.Recent(forReactions:true) is {Ready:true,Json:not null,Last:not null} batch)
                    reactions=TypeInChat(song,Options,batch,()=>!midSpeech.IsCompleted,job.Token,onlyEmoji:true,cpuOnly:true);
            }
            try
            {
                for (; ; )
                {
                    ct.ThrowIfCancellationRequested();
                    var s = Options;
                    if (s.LiveSet!=selected.LiveSet || !ReferenceEquals(booking,Bus.Production.Guest)) break;
                    if(s.LiveSet) PlanTransition(ct);
                    if ((!s.LiveSet && idea?.Music != true && !s.Genres.Contains(draft.Genre)) || (models != Paths.Models && rendered == null)) break;
                    if (!Bus.AcceptsAfter(current)) break;
                    if (rendered==null && preview?.Task.IsCompletedSuccessfully==true) rendered=await preview.Task;
                    if (rendered == null && rendering.IsCompleted)
                    {
                        rendered = await rendering;
                        Volatile.Write(ref plan, rendered.Track);
                        Status = "Finishing intro";
                    }
                    if (attempted != null && (!s.Narrator || attempted != (s.Host, s.ExplicitBanter)))
                    {
                        voice?.Cancel();
                        if (speech != null) await Discard(speech);
                        voice?.Dispose();
                        speech = null;
                        voice = null;
                        attempted = null;
                        VoiceState = "";
                    }
                    if (!s.Narrator) scriptReady?.TrySetResult();
                    if (s.LiveSet && s.Narrator && dedication==null && Volatile.Read(ref plan) is { } piece &&
                        Host.RequestedSetPiece(piece))
                    {
                        dedication=PrepareDedication(setVoice,piece,s,ct);
                        setVoice=dedication;
                    }
                    // A narrator switched on or changed mid-render needs a new script.
                    // On CUDA, wait until ACE has finished before loading Gemma again.
                    bool canWrite = !sharesGpu || rendering.IsCompleted || scriptReady?.Task.IsCompleted == false;
                    if (ordinaryBreak && canWrite && s.Narrator && current != null && Volatile.Read(ref plan) is { } ready && attempted == null)
                    {
                        attempted = (s.Host, s.ExplicitBanter);
                        voice = CancellationTokenSource.CreateLinkedTokenSource(job.Token);
                        speech = MakeVoice(current.Track, ready, s.Host, s.ExplicitBanter, voice.Token, scriptReady);
                    }
                    // A message may arrive while ACE is rendering the second track.
                    // Leave CUDA to ACE, wait for the intro's CPU voice worker and
                    // never claim the message already assigned to this generation.
                    if (!rendering.IsCompleted && (speech==null || speech.IsCompleted) && midSpeech.IsCompleted && Bus.Production is { } decks &&
                        (decks.Count==1 || decks.Now?.Deck!=null) &&
                        await TryComment(decks,s,note,rendering:true)) continue;
                    ReactDuringRender();
                    if (rendered != null && (speech==null || speech.IsCompleted))
                    {
                        Announcement? audio=null;
                        if(speech?.IsCompleted==true) { audio=await speech; speech=null; }
                        if (audio == null && speech==null && attempted != null && current != null)
                            missed.Add((current.Track.Seed, rendered.Track.Seed, s.Host, s.ExplicitBanter));
                        bool delivered = note != null && idea != null && (idea.Music || audio != null);
                        if(rendered.Deck is { } deck) deck.Dedication=dedication;
                        if (QueueProduction(current, rendered, audio,delivered ? note : null))
                        {
                            if (audio != null) RememberVoice(audio,rendered);
                            Remember(rendered.Track);
                            used.Add(rendered.Track.Genre);
                            if(preview!=null)
                            {
                                // Published PCM is immutable. Keep writing only the tail.
                                while(!ct.IsCancellationRequested && !rendering.IsCompleted)
                                {
                                    PlanTransition(ct);
                                    if(midSpeech.IsCompleted) await TryComment(Bus.Production,Options,note,rendering:true);
                                    ReactDuringRender();
                                    await Task.WhenAny(rendering,Task.Delay(300,ct));
                                }
                                await rendering;
                            }
                            Status = "Ready";
                        }
                        break;
                    }
                    await Task.Delay(145, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e)
            {
                Fault = e.Message.Contains("Hissyfilter") ? "Hissyfilter unavailable" : e.Message.Contains("1 GB") ? "Low disk space" : "ACE unavailable";
                Status = "Retry in 20s";
                Paths.Log("Radio " + e);
                job.Cancel();
                await Task.Delay(TimeSpan.FromSeconds(20), ct);
            }
            finally
            {
                job.Cancel();
                await reactions;
                if (!rendering.IsCompletedSuccessfully)
                {
                    try { await rendering; } catch { }
                }
                if (speech != null) await Discard(speech);
                voice?.Dispose();
                VoiceState = "";
                Upcoming = null;
            }
        }
    }
    internal async Task TypeInChat(Song song, Settings host, StudioChat.Discussion room, Func<bool> timeToSpeak, CancellationToken stop, bool onlyEmoji = false,bool cpuOnly=false)
    {
        // Reuse the production worker. Never run a second GPU model alongside it.
        using var job = CancellationTokenSource.CreateLinkedTokenSource(stop);
        job.CancelAfter(TimeSpan.FromSeconds(cpuOnly?42:30));
        bool Current() => !job.IsCancellationRequested && Options.Host == host.Host && Options.Narrator &&
            Options.ExplicitBanter == host.ExplicitBanter && (onlyEmoji?Bus.CanReact(song):Bus.CanType(song)) && !timeToSpeak() && Inbox.Chat.InWindow(room.Through);
        if (!Current()) return;
        nextReaction = Environment.TickCount64 + 15000;
        if (!onlyEmoji) nextText = nextReaction;
        try
        {
            var reply = Host.TypeReply(room, host.Host, host.ExplicitBanter, job.Token, onlyEmoji, Inbox.Mara,cpuOnly,onlyEmoji?null:Phrasing(host.Host));
            while (!reply.IsCompleted && Current()) await Task.WhenAny(reply, Task.Delay(250, job.Token));
            if (!reply.IsCompleted) job.Cancel();
            var plan = await reply;
            if (!Current()) return;
            job.CancelAfter(Timeout.Infinite);
            // Gemma has exited. Stagger the taps, then allow for typing time.
            // Yield promptly if a new song or voice break needs the worker.
            async Task<bool> Pause(int milliseconds)
            {
                long due = Environment.TickCount64 + milliseconds;
                while (Current())
                {
                    long left = due - Environment.TickCount64;
                    if (left <= 0) return true;
                    await Task.Delay((int)Math.Min(200,left), job.Token);
                }
                return false;
            }
            foreach (var reaction in plan.Reactions)
            {
                if (!await Pause(Random.Shared.Next(450,1901))) return;
                if (Inbox.Chat.InWindow(reaction.Id)) Inbox.Chat.React(reaction, host.Host);
            }
            if(onlyEmoji) Inbox.Chat.FinishReactions(room);
            nextReaction = Environment.TickCount64 + ReactionDelay();
            if (onlyEmoji || plan.RetryText) return;
            if (plan.Reply != null && !await Pause(Random.Shared.Next(1500,5501) + 12 * plan.Reply.Length)) return;
            Inbox.Chat.FinishTyping(room, host.Host, plan.Reply);
            nextText = Environment.TickCount64 + TextDelay();
        }
        catch (Exception) when (job.IsCancellationRequested) { }
        catch (Exception e)
        {
            nextReaction = Environment.TickCount64 + ReactionDelay();
            if (!onlyEmoji) nextText = Environment.TickCount64 + TextDelay();
            Paths.Log("Typing in chat " + e.GetType().Name);
        }
    }

    internal async Task JoinChat(Song song, long window, Settings host, StudioChat.Discussion room, CancellationToken stop, bool cpuOnly = false,
        TaskCompletionSource? written = null)
    {
        using var job = CancellationTokenSource.CreateLinkedTokenSource(stop);
        job.CancelAfter(TimeSpan.FromSeconds(cpuOnly ? 90 : 70));
        var audience=room.Focus==null ? Audience.Peek() : null;
        bool Current() => !job.IsCancellationRequested && Options.Narrator && Options.Host == host.Host &&
            Options.ExplicitBanter == host.ExplicitBanter && Bus.CommentWindow(song, 0) == window &&
            (room.Focus==null ? audience!=null && Audience.Current(audience) :
                room.Focus.Direct ? room.Focus.InChat : Inbox.Chat.InWindow(room.Focus.Id));
        async Task Record()
        {
            VoiceState = "Reading chat";
            HostLine? script = audience!=null
                ? await Host.Greet(audience,host.Host,host.ExplicitBanter,job.Token,cpuOnly)
                : room.Focus!.Direct
                ? await Host.DirectComment(room.Focus.Note,host.Host,host.ExplicitBanter,job.Token,cpuOnly,Inbox.Mara,room.Focus.TypedBy(host.Host),room.Focus.Background,Phrasing(host.Host))
                : await Host.Comment(room.Json!,host.Host,host.ExplicitBanter,job.Token,cpuOnly,
                    Inbox.Mara.Direction(room.Focus.Note,host.Host)+Host.ThreadPrompt(room.Focus.Background,host.Host),room.Focus.TypedBy(host.Host));
            if(script!=null && audience==null && !room.Focus!.Direct &&
                Host.Recycled(script.Text,Phrasing(host.Host),room.Focus.Note.Text)) script=null;
            if (script == null || !Current())
            {
                if (script==null && audience!=null && Current()) Audience.Seen(audience);
                return;
            }
            VoiceState = "Recording";
            written?.TrySetResult();
            var audio = await Host.Speak(script, host.Host, host.ExplicitBanter, song.Track,
                job.Token, Announcement.MaxCommentSeconds);
            var line = new Announcement(song.Track.Seed, song.Track.Seed, host.Host, audio,
                host.ExplicitBanter, script.Text, room.Through);
            if (!Current() || !AirComment(song,window,line,room.Focus)) Array.Clear(audio);
            else if (audience!=null) Audience.Seen(audience);
        }
        try
        {
            if (!Current()) return;
            var work = Record();
            while (!work.IsCompleted && Current())
                await Task.WhenAny(work, Task.Delay(500, job.Token));
            if (!work.IsCompleted) job.Cancel();
            await work;
        }
        catch (Exception) when (job.IsCancellationRequested) { }
        catch (Exception e) { Paths.Log("Chat comment " + e.GetType().Name); }
        finally { VoiceState = ""; written?.TrySetResult(); }
    }

    internal bool AirComment(Song song, long window, Announcement line, StudioChat.Post? post)
    {
        if (post?.Direct==false && !Inbox.Chat.InWindow(post.Id)) return false;
        if (post?.Direct==true && (!post.InChat || !Inbox.Pending().Any(n => ReferenceEquals(n,post.Note)) ||
            post.Note.MusicCommand)) return false;
        // The mixer clears samples after playback. Snapshot before handing them off.
        var recording = Options.KeepNarrator ? line.Data.ToArray() : null;
        if (!Bus.Comment(song,window,line,post)) return false;
        if (post?.Direct==true) Inbox.Delivered(post.Note);
        else Inbox.Chat.Covered(line.ChatThrough);
        if (recording != null) _ = SaveVoice(song.Track,recording,line.Host,owned:true);
        return true;
    }

    public QueueRow[] StudioQueue(TrackFile? audible = null, Guid? browser = null)
    {
        // The phone can still be playing the previous deck after a handoff.
        var decks = Bus.Production;
        var rows = new List<QueueRow>();
        void Add(Song? song)
        {
            if (song?.Track.Listener?.OnAir is { } note) rows.Add(new(note.Text,note.Name));
        }
        if (audible != null && audible != decks.Now?.Download) Add(decks.Now);
        Add(decks.Next);
        Add(decks.Second);
        rows.AddRange(Inbox.Queue(browser));
        return rows.ToArray();
    }

    // Keep one immutable view per playback clock. The phone can trail the
    // speakers, but neither needs to rebuild the archive on every refresh.
    internal sealed record Listing(string Version, PlaylistRow[] Rows);
    sealed record CachedList(PlaylistRow[] Live, object? Archive, bool Enabled, Listing View);
    readonly CachedList?[] lists = new CachedList?[2];

    public PlaylistRow[] Playlist(TrackFile? audible = null) => ListSnapshot(audible).Rows;

    internal Listing ListSnapshot(TrackFile? audible)
    {
        var rows = Bus.Playlist(Upcoming, audible);
        var currentStatus = Status;
        for (int i = 0; i < rows.Length; i++)
            if (rows[i].Id == null)
                rows[i] = rows[i] with { Status = currentStatus.StartsWith("Rendering ") ? currentStatus :
                    currentStatus is "Finishing intro" or "Writing intro" ? currentStatus : "Generating" };
        var available = archive?.Available;
        bool enabled = Options.KeepMusic;
        if (enabled)
            for (int i = 0; i < rows.Length; i++)
                if (rows[i].Id is Guid id)
                {
                    if (preparing.ContainsKey(id)) rows[i] = rows[i] with { Status = "Encoding" };
                    else if (available?.ContainsKey(id)==true) rows[i]=rows[i] with { Status="Ready" };
                }
        lock (lists)
        {
            int index = audible == null ? 0 : 1;
            var cached = lists[index];
            if (cached != null && enabled == cached.Enabled && ReferenceEquals(cached.Archive,available) &&
                rows.SequenceEqual(cached.Live)) return cached.View;
            var visible = new List<PlaylistRow>(rows.Length);
            foreach (var row in rows)
            {
                if (row.Id == null || enabled && (row.Status == "Encoding" || available == null || available.ContainsKey(row.Id.Value)))
                    visible.Add(row);
                else if (row.Section != "Recently played") visible.Add(row with {Status="Off"});
            }
            if (enabled && available != null)
            {
                var ids = visible.Select(row=>row.Id).ToHashSet();
                foreach (var entry in available.Values)
                    if (!ids.Contains(entry.Row!.Id)) visible.Add(entry.Row);
            }
            var view = new Listing(Guid.NewGuid().ToString("N"),visible.ToArray());
            lists[index] = new(rows,available,enabled,view);
            return view;
        }
    }

    public string FirstTrackStatus => Status switch
    {
        "Starting station" => "Starting…",
        "Reading request" => "Reading request",
        "Writing a track" => "Writing first song",
        "Starting ACE Music" => "Starting ACE",
        "Waiting for ACE Music" => "Waiting for ACE",
        var s when s.StartsWith("Rendering ") => s,
        "Retry in 20s" => "Retrying",
        _ => "Preparing audio"
    };

    public string QueueStatus
    {
        get
        {
            var queue = Bus.Production;
            if(queue.Guest is { } order && queue.Now?.Track.GuestSetId!=order.Id) return "Set queued";
            if(queue.Now?.Deck!=null) return Options.LiveSet ? "Live set" : "Leaving set";
            if(Options.LiveSet && queue.Now!=null) return "Starting set";
            if (queue.Second != null) return "2 ready";
            if (queue.Now == null && Running && !Bus.PhoneListening && Bus.Muted && !Bus.State.Paused && !Bus.StationPaused)
                return "Play to unmute";
            if (queue.Next == null) return Status;
            if (Upcoming is not { } draft || draft.Seed == queue.Next.Track.Seed) return "1 ready";
            string status = Status;
            return status.StartsWith("Rendering ") ? "2nd " + status[10..] : "1 ready";
        }
    }
    static async Task Discard(Task<Announcement?> work)
    {
        try { if (await work is { } a) Array.Clear(a.Data); }
        catch (OperationCanceledException) { }
    }

    async Task<Song> Render(Tune draft, Action<Tune> planned, Task? scriptReady, CancellationToken token, TaskCompletionSource<Song>? preview)
    {
        var clock = Stopwatch.StartNew();
        Status = "Writing a track";
        try { draft = await Host.Design(draft, recent.ToArray(), token,preview!=null); }
        catch (Exception e) when (!token.IsCancellationRequested)
        {
            DesignFallback = true;
            draft = await Host.RecoverVocals(draft,token);
            Paths.Log("Local prompt fallback " + e.Message);
        }
        token.ThrowIfCancellationRequested();
        Upcoming = draft;
        if (scriptReady != null)
        {
            Status = "Writing intro";
            planned(draft with { Lyrics = null });
            await scriptReady.WaitAsync(token);
        }
        if (preview!=null)
        {
            var liveDraft=draft with { Prompt=draft.Prompt.Replace("smooth outro","steady drums for mixing")
                .Replace("resolve with a clean outro","leave the groove open") };
            planned(liveDraft with { Lyrics=null });
            var job=Bus.Production;
            int budget=job.Next!=null || job.Now?.Deck==null ? 95 : Math.Clamp(Bus.ProgramLead-18,12,85);
            return await Ace.Create(liveDraft,s=>Status=s,planned,token,preview:song=>preview.TrySetResult(song),
                scoreSeconds:budget);
        }
        byte[]? master = null;
        var song = await Ace.Create(draft, s => Status = s, planned, token, (_, bytes) => master = bytes);
        if (master != null && !token.IsCancellationRequested && Options.KeepMusic)
            _ = SaveMusic(song,master);
        Paths.Log($"Complete including design {clock.Elapsed.TotalSeconds:F1}s");
        return song;
    }
    // Save a committed answer before it airs. A typed follow-up can be
    // written while this introduction is still one or two tracks away.
    internal void RememberVoice(Announcement line,Song target)
    {
        Inbox.Chat.Covered(line.ChatThrough);
        if (line.RoomAnswer is { } room) Inbox.Chat.FindPost(room.Id)?.PrepareVoice(line.Host,room.Text);
        if (line.RequestReply is { } reply) target.ChatPost?.PrepareVoice(line.Host,reply);
    }

    async Task<Announcement?> MakeVoice(Tune now, Tune then, string host, bool banter, CancellationToken ct,
        TaskCompletionSource? scriptReady = null)
    {
        var timer = Stopwatch.StartNew();
        bool fallback = false;
        try
        {
            VoiceState = "Writing";
            HostLine line;
            // Leave an ongoing aside's discussion out of this intro. Fresh
            // posts stay available for the next opportunity.
            var room = midSpeech.IsCompleted ? Inbox.Chat.Recent() : default;
            var audience = midSpeech.IsCompleted ? Audience.Peek() : null;
            try { line = await Host.Write(now, then, host, banter, ct, room.Json, Inbox.Mara.Direction(room.Focus?.Note,host)+Host.ThreadPrompt(room.Focus?.Background,host)+Host.AnswerContext(room.Focus?.TypedBy(host)),audience,Phrasing(host)); }
            catch (Exception e) when (!ct.IsCancellationRequested && then.Listener == null)
            {
                Paths.Log("Local script fallback " + e.Message);
                fallback = true;
                line = new(Host.ShortIntro(now, then, host, banter));
            }
            finally { scriptReady?.TrySetResult(); }
            // ACE can render now. Serialize the two CPU speech jobs only.
            await midSpeech.WaitAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (audience!=null && !Audience.Current(audience))
            {
                line = new(Host.ShortIntro(now,then,host,banter), then.Listener?.Emotion ?? "neutral");
                fallback=true;
            }
            VoiceState = "Recording";
            var data = await Host.Speak(line, host, banter, then, ct,
                secondsLeft: () => Stopping || !Running || !Options.Narrator ? 0 : Bus.SecondsToBreak(now));
            if (!fallback && audience!=null) Audience.Seen(audience);
            ct.ThrowIfCancellationRequested();
            if (Options.KeepNarrator) _ = SaveVoice(then,data,host);
            VoiceState = fallback ? "Short intro" : "Ready";
            Paths.Log($"{host} {data.Length / 48000d:F1}s in {timer.Elapsed.TotalSeconds:F1}s");
            // A studio answer and an unrelated chat aside can share a break.
            // Never give the whole combined script to either listener's follow-up.
            string? aside=then.Listener==null ? line.Text : line.RoomAside;
            return new(now.Seed, then.Seed, host, data, banter, line.Text, fallback ? 0 : room.Through)
            {
                RoomAnswer=!fallback && aside!=null && room.Focus!=null ? (room.Focus.Id,aside) : null,
                RequestReply=line.RequestReply ?? then.Listener?.Reply
            };
        }
        catch (Exception) when (ct.IsCancellationRequested) { return null; }
        catch (Exception e)
        {
            VoiceState = "Unavailable";
            Paths.Log("Voice " + e);
            return null;
        }
    }
}
