namespace Nightwave;

// Only the producer sees the request. Drop its text as soon as the first
// published deck has been accepted. Later pieces inherit the genre and tempo.
internal sealed record GuestSet(Guid Id,string Genre,StudioMessage? Opening,Guid Starter=default,bool Direct=false,bool Owner=false)
{
    internal static GuestSet Create(Settings settings,string? genre,string text,string name)
    {
        string[] pool=SetStyles.For(settings,null).Genres;
        string style=genre??pool[Random.Shared.Next(pool.Length)];
        return new(Guid.NewGuid(),style,new(text.Length==0 ? $"Play {style}" : text,name));
    }

    internal async Task<ListenerIdea> ReadOpening(Settings settings,CancellationToken token)
    {
        var request=Opening!;
        ListenerIdea? idea=null;
        if(request.Text!=$"Play {Genre}")
        {
            // Use the studio's music interpreter. The form already fixes
            // the intent, sender and genre, regardless of the model's guess.
            try
            {
                var (fields,_)=await Host.Classify(request with {Text=$"Play {Genre}. {request.Text}"},
                    settings.Host,settings.ExplicitBanter,token,settings.Mixed,cpuOnly:false,memory:null);
                fields["kind"]="music";
                fields["reply"]="On it.";
                idea=Host.ParseNote(fields.ToJsonString(),request.Name);
                if(LyricRequest.Read(request.Text,fields["lyricIntent"]?.ToString(),fields["lyricWords"]?.ToString()) is { } words)
                    idea=words.Apply(idea);
            }
            catch(Exception ex) when(!token.IsCancellationRequested)
            {
                Paths.Log("Set opener interpretation "+ex.GetType().Name);
            }
        }
        return Credit(idea,settings);
    }

    internal ListenerIdea Credit(ListenerIdea? idea,Settings settings)
    {
        var message=Opening!;
        idea??=new ListenerIdea(Genre,"","On it.",message.Name);
        if(idea.Words==null && LyricRequest.Read(message.Text) is { } words) idea=words.Apply(idea);
        return idea with
        {
            Name=message.Name,Genre=Genre,
            Context=new(message.Text,settings.Host,settings.ExplicitBanter,"request","","",Owner)
        };
    }

    internal SetStyles Style(Settings settings)=>new(SetStyles.FamilyName(Genre)??Genre,[Genre],Genre,
        settings.EffectiveBpm>0?settings.EffectiveBpm:null);

    internal Tune Prepare(ListenerIdea? idea,Settings settings,Tune? previous,HashSet<string> used)
    {
        bool first=Opening!=null;
        if(first) idea=Credit(idea,settings);
        else if(idea!=null) idea=idea with {Genre=Genre};
        var draft=ListenerIdea.Prepare(idea,settings with {Genres=[Genre]},previous?.Genre,used);
        int tempo=settings.EffectiveBpm>0 ? settings.EffectiveBpm :
            !first && previous?.GuestSetId==Id ? previous.Bpm : draft.Bpm;
        return LiveDeck.Arrange(draft,tempo,!first,first?null:previous?.SetKey) with
            {GuestSetId=Id,OpensSet=first,SetAnchor=Genre};
    }
}
