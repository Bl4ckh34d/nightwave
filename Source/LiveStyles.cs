namespace Nightwave;

// Only set programming uses these pools. Settings.Genres remains the user's
// regular radio rotation. Stable display names are also the on-disk values.
internal sealed record SetStyles(string Theme,string[] Genres,string Anchor,int? Tempo)
{
    internal const string Auto="Auto",Open="Open format";
    sealed record Family(string Name,int Bpm,params string[] Members);
    static readonly Family[] groups=[
        new("House",125,"Chicago House","House","Piano House","Tech House","Garage House","Acid House","French House","Bass House"),
        new("Deep House",120,"Deep House","Organic House","Afro House","French House","Progressive House","Garage House"),
        new("Techno",134,"Techno","Detroit Techno","Acid Techno","Hardgroove","Industrial Techno","Minimal Techno"),
        new("Melodic Techno",126,"Melodic Techno","Progressive House","Minimal Techno","Dub Techno","Ambient Techno"),
        new("Hard Techno",149,"Hard Techno","Schranz","Industrial Techno","Hardgroove","Acid Techno"),
        new("Trance",138,"Trance","Uplifting Trance","Acid Trance","Hard Trance","Progressive Trance","Tech Trance"),
        new("Psytrance",145,"Psytrance","Goa Trance","Full-on Psy","Forest Psy","Progressive Psy"),
        new("Drum & Bass",172,"Drum & Bass","Jump Up DnB","Techstep","Neurofunk","Drumfunk","Halfstep DnB","Liquid DnB","Atmospheric DnB","Jungle"),
        new("Liquid DnB",172,"Liquid DnB","Atmospheric DnB","Drum & Bass","Drumfunk"),
        new("Dubstep",140,"Dubstep","Deep Dubstep","Melodic Dubstep","Riddim"),
        new("Breaks",132,"Breakbeat","Progressive Breaks","Psybreaks","Big Beat","Electro"),
        new("Reggae",78,"Reggae","Roots Reggae","Rocksteady","Dub","Lovers Rock","Pacific Reggae"),
        new("Rock",118,"Rock","Classic Rock","Blues Rock","Hard Rock","Garage Rock","Arena Rock","Alternative Rock"),
        new("Post-rock",96,"Post-rock","Instrumental Rock","Shoegaze","Post-metal"),
        new("Downtempo",90,"Downtempo","Trip-hop","Psychill","Psybient","Chillwave","Lo-fi Hip Hop"),
        new("Ambient",85,"Space Ambient","Dark Ambient","Ambient Dub","Drone Ambient","Berlin School")
    ];
    internal static readonly string[] Names=[Auto,..groups.Select(f=>f.Name),Open];
    // A single-genre booking can share a name with a broader family.
    const string Prefix="Only ";
    internal static string Pin(string name)=>Prefix+name;
    internal static string? Pinned(string? preset) =>
        preset?.StartsWith(Prefix,StringComparison.Ordinal)==true && preset.Length<=Prefix.Length+100 &&
        Genre.Resolve(preset[Prefix.Length..]) is { } g && Pin(g.Name)==preset ? g.Name : null;
    internal static string? Initial(string preset)=>Pinned(preset)??
        (preset is Auto or Open ? null : Genre.Resolve(preset)?.Name);
    internal static bool Valid(string? name)=>Names.Contains(name) || Pinned(name)!=null;
    internal static string[] Choices(string current)=>Pinned(current)!=null ? [..Names,current] : Names;

    internal static string Hint(string preset) => preset switch
    {
        Auto=>"Follow the first track in each set.",
        Open=>"Allow any style, including guest requests.",
        _=>"Use this style for sets and guest requests."
    };

    static Family? Match(string name) => groups.FirstOrDefault(f=>f.Name==name)??
        groups.FirstOrDefault(f=>f.Members.Contains(name))??
        groups.Where(f=>Genre.Key(name).EndsWith(" "+Genre.Key(f.Name),StringComparison.Ordinal))
            .MaxBy(f=>f.Name.Length);

    internal static string? FamilyName(string genre)=>Match(genre)?.Name;
    internal static string Rhythm(string genre)=>FamilyName(genre) switch
    {
        "Reggae"=>"Keep a relaxed one-drop groove with the emphasis on beat three, syncopated bass and offbeat chords. Mark each phrase with a bass pickup.",
        "Rock" or "Post-rock"=>"Keep a steady live drum backbeat and guitar riffs. End phrases with a short drum fill or a resolved chord. Leave room between vocal lines.",
        "Dubstep"=>"Hold the full BPM grid under a half-time groove, snare on three. Restore drums and clean sub together on the drop.",
        "Drum & Bass" or "Liquid DnB"=>"Keep a rolling breakbeat at full tempo with a stable snare backbeat and clean sub. Carry the breaks through the handoff.",
        "Breaks"=>"Keep a consistent syncopated breakbeat. Preserve the same snare placement across phrase changes.",
        "Ambient" or "Downtempo"=>"Maintain a flowing pulse, connected textures and a stable tonal centre. No abrupt peaks or silent sections.",
        _=>"Open at full energy with kick and bass on the downbeat. Give the groove a clear bass return."
    };

    static bool Fits(string theme,string anchor,string candidate,int? bpm)
    {
        if(theme==Open || theme==Auto || string.IsNullOrEmpty(candidate) || candidate==anchor) return true;
        var family=groups.FirstOrDefault(f=>f.Name==theme);
        if(family?.Members.Contains(candidate)==true) return true;
        if(theme=="Rock" && FamilyName(candidate) is "Post-rock" or "Reggae") return false;
        var style=Genre.Resolve(candidate);
        if(style==null) return false;
        // Permit close variants from the extended catalogue. Similar BPM
        // alone must never make a radically unrelated genre a match.
        if(bpm is int target && (target<style.Low-10 || target>style.High+10)) return false;
        return Match(candidate)?.Name==theme ||
            Genre.Key(candidate).EndsWith(" "+Genre.Key(anchor),StringComparison.Ordinal);
    }

    internal bool Accepts(string genre,bool owner) => owner || Fits(Theme,Anchor,genre,Tempo);
    // Keep the request's identity, text attribution, lyrics and vocal
    // preferences. Only change the arrangement for this production slot.
    internal ListenerIdea? ArrangeRequest(ListenerIdea? idea,bool booked)
    {
        if(idea==null || !idea.Music || string.IsNullOrEmpty(idea.Genre)) return idea;
        if(booked ? idea.Genre==Anchor : Fits(Theme,Anchor,idea.Genre,Tempo)) return idea;
        string target=booked ? Anchor : Genres.Contains(Anchor) ? Anchor : Genres[Random.Shared.Next(Genres.Length)];
        return idea with {Genre=target,ScoreGenre=idea.Genre};
    }

    // A phone can still be playing the preceding section while the producer
    // is working on the next booking. Key the list by the audible track.
    sealed class Selection
    {
        internal string[]? Pool,Names;
        internal string? Preset;
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Tune,Selection> selections=new();
    internal static string[] Rotation(Settings settings,Tune? track,bool live)
    {
        if(!live || track==null) return settings.Genres;
        var entry=selections.GetValue(track,static _=>new());
        lock(entry)
        {
            if(entry.Pool!=settings.Genres || entry.Preset!=settings.SetPreset)
            {
                entry.Names=track.GuestSetId!=Guid.Empty ? [track.SetAnchor??track.Genre] : For(settings,track).Genres;
                entry.Pool=settings.Genres;
                entry.Preset=settings.SetPreset;
            }
            return entry.Names!;
        }
    }

    internal static SetStyles For(Settings settings,Tune? previous)
    {
        if(Pinned(settings.SetPreset) is { } pinned)
            return new(FamilyName(pinned)??pinned,[pinned],pinned,previous?.Bpm);
        var chosen=groups.FirstOrDefault(f=>f.Name==settings.SetPreset);
        if(chosen!=null)
        {
            string[] members=chosen.Members.Select(Genre.Resolve).OfType<Genre>().Select(g=>g.Name).Distinct().ToArray();
            return new(chosen.Name,members,"",previous?.Bpm??chosen.Bpm);
        }
        if(settings.SetPreset==Open || previous==null)
            return new(settings.SetPreset,settings.Genres,"",previous?.Bpm);
        string anchor=Genre.Resolve(previous.SetAnchor??"")?.Name??previous.Genre;
        string theme=Match(anchor)?.Name??anchor;
        var pool=settings.Genres.Where(g=>Fits(theme,anchor,g,previous.Bpm)).ToArray();
        return new(theme,pool.Length>0?pool:[anchor],anchor,previous.Bpm);
    }
}
