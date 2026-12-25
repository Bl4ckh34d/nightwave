global using System.IO;
global using System.Diagnostics;
global using System.Text;
global using System.Text.Json;
global using System.Text.Json.Nodes;
global using System.Net.Http;
global using System.Net.Http.Json;
global using System.Globalization;

namespace Nightwave;

internal partial record Genre(string Group, string Name, int Low, int High, string Sound)
{
    static Genre[] Presets() =>
    [
        new("Original eight", "Techno", 126, 140, "hypnotic four-four kick, rolling sub, metallic rides, shifting resonant synth stabs"),
        new("Original eight", "Electro", 116, 132, "syncopated drum machine breaks, rubbery analog bass and crystalline robot funk sequences"),
        new("Original eight", "Post-rock", 76, 108, "delay-soaked electric guitar motifs, live drums, tremolo picking, quiet passages swelling into wide walls of sound"),
        new("Original eight", "Space Ambient", 52, 78, "weightless beatless interstellar drones, deep subharmonics, floating slow chords and distant shimmering harmonics"),
        new("Original eight", "Trance", 130, 142, "driving kick, offbeat bass, luminous arpeggios, sweeping breakdown and an emotional soaring lead"),
        new("Original eight", "Goa Trance", 140, 150, "classic Goa trance, spiralling acid lines, intricate eastern scales and a relentless rolling pulse"),
        new("Original eight", "Drum & Bass", 168, 176, "fast chopped two-step breakbeats, a deep rolling Reese bassline and spacious suspended chords"),
        new("Original eight", "Dubstep", 138, 144, "half-time snare, heavy sub pressure, syncopated wobble bass phrases with dramatic empty spaces"),

        new("Club", "Deep House", 118, 125, "round deep kick, soulful electric piano chords and shuffled closed hats"),
        new("Club", "Tech House", 124, 130, "chunky bouncing bass, tight claps and Latin percussion"),
        new("Club", "Progressive House", 120, 128, "melodic plucks, layered delays, slowly evolving harmonies"),
        new("Club", "Acid House", 118, 128, "squelching resonant 303 bass with classic drum machine grooves"),
        new("Club", "French House", 115, 126, "filter sweeps over disco strings, funky bass and compressed drums"),
        new("Club", "UK Garage", 128, 138, "skippy two-step beats, warm organ stabs and an elastic bassline"),
        new("Club", "Breakbeat", 126, 140, "punchy chopped drum loops, crunchy synth riffs, turntable accents"),
        new("Club", "Minimal Techno", 122, 132, "reduced percussive loops, microtiming, clicks and carefully placed dub echoes"),
        new("Club", "Melodic Techno", 122, 131, "dark cinematic chords, pulsing arpeggios over a tight four-four rhythm"),
        new("Club", "Dub Techno", 112, 128, "hazy tape delays on chord stabs, filtered noise, cavernous sub"),
        new("Club", "Hard Techno", 145, 160, "relentless distorted kicks, rave stabs, rumbling bass and acid"),
        new("Club", "Hardstyle", 148, 158, "pitched reverse bass kicks, bright anthemic synth leads and dramatic breaks"),

        new("Bass & psychedelic", "Psytrance", 139, 149, "staccato galloping bass, psychedelic swirls, intricate effects and precise kicks"),
        new("Bass & psychedelic", "Progressive Psy", 132, 140, "flowing syncopated bass patterns, spacious tribal percussion, psychedelic leads"),
        new("Bass & psychedelic", "Uplifting Trance", 136, 142, "euphoric supersaw chords, orchestral breakdown, rapid repeating bass"),
        new("Bass & psychedelic", "Psybient", 74, 98, "organic percussion, echoing synthetic burbles and spacious meditative textures"),
        new("Bass & psychedelic", "Liquid DnB", 168, 175, "lush jazz chords, flowing fast breaks and a smooth sub bass"),
        new("Bass & psychedelic", "Neurofunk", 170, 176, "intricate racing breaks and sharply modulated mechanical bass design"),
        new("Bass & psychedelic", "Jungle", 153, 169, "sliced fast Amen breaks, dub sirens, round sub and floating pads"),
        new("Bass & psychedelic", "Future Bass", 136, 155, "glittering leads, sidechained chord swells and trap percussion"),

        new("After hours", "Synthwave", 88, 118, "nostalgic eighties analog arpeggios, gated snare and wide synth pads"),
        new("After hours", "Darksynth", 95, 127, "ominous analog leads, distorted bass, pounding electronic drums"),
        new("After hours", "IDM", 92, 141, "intricate glitch rhythms, fragmented bell motifs, asymmetrical harmonies"),
        new("After hours", "Downtempo", 76, 102, "lazy electronic groove, layered acoustic percussion, airy chords"),
        new("After hours", "Trip-hop", 74, 98, "dusty slow breakbeats, cinematic minor strings and a smoky bassline"),
        new("After hours", "Lo-fi Hip Hop", 70, 94, "soft vinyl texture, mellow jazz piano, laid-back boom bap drums"),
        new("After hours", "Chillwave", 80, 110, "dreamy tape-saturated synths and soft syncopated drums"),
        new("After hours", "Dark Ambient", 50, 72, "beatless shadowy soundscape, deep shifting drones, bowed metal and distant rumbles"),
        new("After hours", "Ambient Dub", 72, 96, "deep reggae bass pulses, echoing percussion and drifting washes"),
        new("After hours", "Berlin School", 85, 118, "interlocking analog sequencers, evolving kosmische synth layers, long filter sweeps"),
        new("After hours", "Shoegaze", 86, 122, "fuzzy layered guitar feedback, shimmering delay, steady acoustic drums"),
        new("After hours", "Post-metal", 76, 106, "heavy down-tuned guitar riffs, slow crushing drums, fragile ambient interludes"),

        new("Other frequencies", "Krautrock", 104, 134, "motorik drums, hypnotic electric bass and improvised synth textures"),
        new("Other frequencies", "Math Rock", 106, 146, "clean tapping guitars, irregular time signatures and precise live drums"),
        new("Other frequencies", "Industrial", 100, 133, "mechanical found percussion, distorted synth ostinatos, cold drum machines"),
        new("Other frequencies", "Cinematic", 66, 109, "wide orchestral string ostinatos, brass swells and cinematic percussion"),
        new("Other frequencies", "Neoclassical", 58, 92, "intimate felt piano, small string ensemble, delicate dynamics"),
        new("Other frequencies", "Jazz Fusion", 104, 138, "electric piano improvisation, fretless bass and syncopated live drums"),
        new("Other frequencies", "Funk", 96, 118, "tight slap bass, choppy rhythm guitar, brass stabs and a dry drum kit"),
        new("Other frequencies", "Dub", 64, 86, "deep reggae bass, sparse skanking chords, spring reverb and tape echoes"),

        new("Warehouse", "Acid Techno", 133, 150, "driving warehouse drums, snarling overdriven 303 patterns and rising resonance"),
        new("Warehouse", "Detroit Techno", 124, 138, "soulful machine strings, syncopated 909 rides, propulsive sequenced bass"),
        new("Warehouse", "Industrial Techno", 130, 150, "hammering kick, clanging steel polyrhythms and abrasive distorted drones"),
        new("Warehouse", "Hardgroove", 136, 148, "layered rolling congas, clipped funk loops and a relentless dry kick"),
        new("Warehouse", "Schranz", 148, 160, "pumping compressed drum loops, harsh cymbal washes and clipped kick tails"),
        new("Warehouse", "Gabber", 165, 190, "long buzzing Rotterdam kicks, detuned hoover stabs and abrupt snare rushes"),
        new("Warehouse", "Happy Hardcore", 165, 180, "bounding bass, bright rave piano, high sparkling hooks and rapid kicks"),
        new("Warehouse", "Breakcore", 165, 198, "hyper-edited jungle breaks, sudden silences and melodic sample fragments"),
        new("Warehouse", "EBM", 112, 132, "rigid marching snares, octave sequencer bass and cold brass synth hits"),

        new("House & groove", "Chicago House", 116, 128, "raw jack tracks, analog handclaps, pulsing octave bass and piano riffs"),
        new("House & groove", "Afro House", 114, 124, "interlocking hand drums, warm plucked strings and rolling syncopated bass"),
        new("House & groove", "Organic House", 112, 123, "acoustic mallets, delicate shakers and natural field recordings over soft kicks"),
        new("House & groove", "Piano House", 120, 130, "joyous syncopated piano hooks, organ bass and bouncing open hi-hats"),
        new("House & groove", "Bass House", 124, 130, "short dirty bass growls, four-on-the-floor drums and stop-start drops"),
        new("House & groove", "Garage House", 118, 126, "swung New York drums, gospel organ chords and springy bass"),
        new("House & groove", "Nu Disco", 108, 124, "live disco bass, shimmering strings and modern sidechained synth chords"),
        new("House & groove", "Italo Disco", 108, 125, "steady octave bass, romantic analog lead melodies and vintage tom fills"),
        new("House & groove", "Amapiano", 108, 116, "deep pitched log drums, lingering jazz keys, shakers and patient drops"),

        new("Trance & psychedelia", "Acid Trance", 132, 148, "layered acidic sequences, trance gates and sustained euphoric chords"),
        new("Trance & psychedelia", "Hard Trance", 138, 150, "rasping reverse bass, urgent saw riffs, massive percussion and a gated breakdown"),
        new("Trance & psychedelia", "Progressive Trance", 126, 136, "gradually unfolding plucked motifs, smooth rolling low end and airy builds"),
        new("Trance & psychedelia", "Tech Trance", 133, 145, "percussive techno drive, sharp gated leads and tense filtered buildups"),
        new("Trance & psychedelia", "Full-on Psy", 142, 149, "rapid octave-shifting bass, bright laser leads and cascading psychedelic effects"),
        new("Trance & psychedelia", "Forest Psy", 146, 155, "intricate woody clicks, alien jungle textures and shadowy rolling bass"),
        new("Trance & psychedelia", "Darkpsy", 150, 172, "dense relentless low end, dissonant evolving chirps and haunting atmospheres"),
        new("Trance & psychedelia", "Psybreaks", 125, 140, "broken beats, spiraling resonant arps and an elastic psychedelic bass groove"),
        new("Trance & psychedelia", "Psychill", 82, 110, "slow psychedelic pulses, ethnic flutes, liquid delays and gentle hand percussion"),

        new("Breaks & low end", "Jump Up DnB", 172, 178, "punchy two-step drums, cheeky call-and-response bass hooks and bouncing drops"),
        new("Breaks & low end", "Techstep", 166, 176, "cold sci-fi stabs, stark metallic breaks and a menacing sustained Reese bass"),
        new("Breaks & low end", "Atmospheric DnB", 160, 174, "weightless chord washes, rapid intricate breaks and distant flute motifs"),
        new("Breaks & low end", "Drumfunk", 158, 174, "constantly evolving acoustic break edits, ghost snares and restrained sub bass"),
        new("Breaks & low end", "Halfstep DnB", 164, 176, "spacious half-speed snares, intricate ticking hats and growling sub sweeps"),
        new("Breaks & low end", "Deep Dubstep", 136, 142, "minimal half-time drums, huge sine sub, rim clicks and ominous dub echoes"),
        new("Breaks & low end", "Riddim", 138, 150, "sparse repetitive square wave bass, metallic chops and a lurching half-time groove"),
        new("Breaks & low end", "Melodic Dubstep", 138, 150, "emotional piano, wide supersaw chords, half-time drums and melodic drops"),
        new("Breaks & low end", "UK Bassline", 132, 140, "bouncy organ bass, playful pitch bends, garage shuffles and clipped claps"),
        new("Breaks & low end", "Big Beat", 110, 140, "oversized distorted drum breaks, funky guitar loops and brassy synth hooks"),
        new("Breaks & low end", "Footwork", 155, 165, "rapid off-grid toms, triplet kicks, jarring sample chops and clean subs"),
        new("Breaks & low end", "Glitch Hop", 88, 112, "swung hip hop drums, squelching bass fills and intricate digital edits"),

        new("Slow burn", "Drone Ambient", 50, 65, "long sustained harmonic tones, slow overtone beating and subtle stereo movement"),
        new("Slow burn", "Ambient Techno", 108, 126, "soft muted four-four pulse, evolving pad chords and delicate bleeps"),
        new("Slow burn", "Space Rock", 88, 124, "soaring fuzz guitar solos, cosmic oscillators and hypnotic live drums"),
        new("Slow burn", "Psychedelic Rock", 84, 120, "phased electric guitar, fluid bass lines, swirling organ and loose drum fills"),
        new("Slow burn", "Stoner Rock", 74, 112, "downtuned desert riffs, thick tube fuzz and heavy swinging drums"),
        new("Slow burn", "Dream Pop", 78, 112, "chorused clean guitars, wistful melodic synths and soft drum machine rhythms"),
        new("Slow burn", "Dungeon Synth", 55, 88, "lo-fi medieval synth melodies, distant choral pads and cavernous bells"),
        new("Slow burn", "Vaporwave", 60, 94, "warped lounge keys, slowed drum machines and nostalgic tape flutter"),
        new("Slow burn", "Future Garage", 122, 140, "rainy atmospheres, shuffling two-step percussion, deep subs and spectral keys")
    ];

    public static string[] Defaults => All.Take(8).Select(g => g.Name).ToArray();
    public static string[] Valid(IEnumerable<string>? selected)
    {
        var set = selected?.ToHashSet(StringComparer.Ordinal);
        return All.Where(x => set?.Contains(x.Name) == true).Select(x => x.Name).ToArray();
    }
}

internal static class VisualOptions
{
    // Stable indices shared with the two renderers in Visuals.js.
    public static readonly string[] Names =
    [
        "Solar Bloom", "Event Horizon", "Vector Peaks", "Aurora",
        "Hyperspace", "Prism Tunnel", "Jellyfish", "Double Helix",
        "Crystal Garden", "Lava Lamp", "Arc Reactor", "Torus Knot",
        "Spiral Galaxy", "Mirror Lake", "Plasma Globe", "Kaleidoscope",
        "Neon City", "Silk Waves", "Gravity Well", "Photon Rain",
        "Sea Urchin", "Vortex", "Beat Blocks", "Oscilloscope",
        "Quicksilver", "Cathedral", "Star Forge", "Bioluminescence",
        "Saffron Dunes", "Moiré", "Deep Cut", "Splinter",
        "Midnight Rain", "Nautilus", "Photosphere", "Gyroid",
        "Ripple Tank", "Circuit Run", "Incense", "Cinder Wings",
        "Monolith", "Pop Art", "Crystal Vault", "Ion Storm",
        "Gas Giant", "Infinity Loom", "Disco Ball", "Lotus Engine"
    ];
    public const int PerSong = -1;
    public static readonly int[] Intervals = [0, 15, 30, 60, 120, 300, PerSong];
    public static bool Valid(int visual, int seconds) => visual >= 0 && visual < Names.Length && Intervals.Contains(seconds);
}

internal sealed record PanelPosition(bool Floating, double Left, double Top, double Width, double Height, DockLink? Link = null);

// Value 1 is the rolling limit in 1.11 settings and on the wire.
internal enum Retention { None = 0, Limited = 1, All = 2 }

// Endpoints use seconds in settings and in the private player API.
internal readonly record struct SongRange(int Min, int Max)
{
    internal const int First = 60, Last = 600, Step = 15;
    internal static SongRange Default => new(120, Last);
    internal bool Valid => Min >= First && Max <= Last && Min < Max &&
        Min % Step == 0 && Max % Step == 0;
}

internal record Settings
{
    public int Visual { get; init; }
    public int VisualSeconds { get; init; } = 30;
    public bool LiveSet { get; init; }
    public int SessionBpm { get; init; }
    internal int EffectiveBpm => LiveSet ? SessionBpm : 0;
    public string SetPreset { get; init; } = SetStyles.Auto;
    public bool Mixed { get; init; } = true;
    public Retention NarratorFiles { get; init; }
    public Retention MusicFiles { get; init; }
    internal bool KeepNarrator => NarratorFiles != Retention.None;
    internal bool KeepMusic => MusicFiles != Retention.None;
    public string[] Genres { get; init; } = Genre.Defaults;
    public bool Narrator { get; init; } = true;
    public bool ExplicitBanter { get; init; } = true;
    public bool Male { get; init; }
    public bool Compact { get; init; } = true;
    public PanelPosition? ChatWindow { get; init; }
    public PanelPosition? PlaylistWindow { get; init; }
    public PanelPosition? LyricsWindow { get; init; }
    public PanelPosition? VisualsWindow { get; init; }
    public bool PhoneEnabled { get; init; }
    public string GuestKey { get; init; } = "";
    public int Volume { get; init; } = 45;
    public int RestoreVolume { get; init; } = 15;
    public int Seconds { get; init; } = 165;
    public SongRange RandomRange { get; init; } = SongRange.Default;
    [System.Text.Json.Serialization.JsonIgnore]
    public string Host => Male ? "Miles" : "Mara";
    public static Settings Load()
    {
        try
        {
            if (File.Exists(Paths.SettingsFile))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(Paths.SettingsFile));
                var json = document.RootElement;
                var s = json.Deserialize<Settings>() ?? throw new InvalidDataException("Empty settings.");
                Retention ReadMode(string key, Retention mode, string legacy) =>
                    json.TryGetProperty(key, out _) && Enum.IsDefined(mode) ? mode :
                    json.TryGetProperty(legacy,out var old) && old.ValueKind == JsonValueKind.True ? Retention.All : Retention.None;
                var valid = Genre.Valid(s.Genres);
                return s with
                {
                    MusicFiles = ReadMode(nameof(MusicFiles),s.MusicFiles,"KeepMusic"),
                    NarratorFiles = ReadMode(nameof(NarratorFiles),s.NarratorFiles,"KeepNarrator"),
                    Genres = valid.Length > 0 ? valid : Genre.Defaults,
                    SessionBpm = s.LiveSet && Tempo.Valid(s.SessionBpm) ? s.SessionBpm : 0,
                    SetPreset = SetStyles.Valid(s.SetPreset) ? s.SetPreset : SetStyles.Auto,
                    GuestKey = PhoneServer.ValidInvite(s.GuestKey) ? s.GuestKey : "",
                    Visual = s.Visual >= 0 && s.Visual < VisualOptions.Names.Length ? s.Visual : 0,
                    VisualSeconds = VisualOptions.Intervals.Contains(s.VisualSeconds) ? s.VisualSeconds : 30,
                    Volume = Math.Clamp(s.Volume, 0, 100),
                    RestoreVolume = Math.Clamp(s.RestoreVolume, 1, 100),
                    RandomRange = s.RandomRange.Valid ? s.RandomRange : SongRange.Default,
                    Seconds = s.Seconds is 0 or 120 or 165 or 210 or 270 ? s.Seconds : 165
                };
            }
        }
        catch (Exception e) { Paths.Log(e.Message); }
        return !File.Exists(Paths.SettingsFile) && !Directory.Exists(Paths.Songs)
            ? new() { MusicFiles = Retention.Limited, NarratorFiles = Retention.Limited } : new();
    }

    // An older player still running can rewrite settings on exit. Only apply
    // a staged change after taking the station mutex, for this exact folder.
    internal static void ApplyPendingRetention()
    {
        string flag = Path.Combine(Paths.Data,"last-100.once");
        if (!File.Exists(flag) || !File.Exists(Paths.SettingsFile) ||
            !string.Equals(File.ReadAllText(flag).Trim(),Path.GetFullPath(Paths.Songs),StringComparison.OrdinalIgnoreCase)) return;
        using var doc = JsonDocument.Parse(File.ReadAllText(Paths.SettingsFile));
        if (doc.RootElement.Deserialize<Settings>() == null) return;
        (Load() with { MusicFiles = Retention.Limited, NarratorFiles = Retention.Limited }).Save();
        File.Delete(flag);
    }

    public void Save()
    {
        string path = Paths.SettingsFile;
        File.WriteAllText(path + ".new", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(path + ".new", path, true);
    }
}

internal static class Paths
{
    public static string Songs = Path.Combine(AppContext.BaseDirectory, "Songs");
    public static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nightwave");
    public static string SettingsFile => Path.Combine(Data, "settings.json");
    public static string ModelsFile => Path.Combine(Data, "models.json");
    public static Models Models = new();
    public static string Ace => Models.Ace;
    public static string Vox => Models.Vox;
    public static string VoiceModel => Models.VoiceModel;
    public static string Llama => Models.Llama;
    public static string Gemma => Models.Gemma;
    static readonly object logLock = new();
    public static void Log(string message)
    {
        lock (logLock)
            try
            {
                string path = Path.Combine(Data, "station.log");
                if (File.Exists(path) && new FileInfo(path).Length > 160_000) File.Move(path, path + ".old", true);
                File.AppendAllText(path, $"{DateTime.Now:s} {message}\n");
            }
            catch { }
    }
}

internal record Models
{
    public string InstallFolder { get; init; } = "";
    public bool SophonEnabled { get; init; } = true;
    public string AceRoot { get; init; } = "";
    public string Ffmpeg { get; init; } = "";
    public string Ace { get; init; } = Path.Combine(Paths.Home, ".local", "bin", "acemusic.exe");
    public string Vox { get; init; } = "";
    public string VoiceModel { get; init; } = FindVox();
    public string Llama { get; init; } = "";
    public string Gemma { get; init; } = "";
    static string FindVox()
    {
        try
        {
            string root = Path.Combine(Paths.Home, ".cache", "huggingface", "hub", "models--openbmb--VoxCPM2", "snapshots");
            if (Directory.Exists(root))
                return Directory.GetDirectories(root).FirstOrDefault(x => File.Exists(Path.Combine(x, "model.safetensors")) && File.Exists(Path.Combine(x, "audiovae.pth"))) ?? "";
        }
        catch (IOException) { }
        return "";
    }
    public static Models Load()
    {
        try
        {
            if (File.Exists(Paths.ModelsFile)) return JsonSerializer.Deserialize<Models>(File.ReadAllText(Paths.ModelsFile)) ?? new();
        }
        catch (Exception e) { Paths.Log(e.Message); }
        return new();
    }
    public void Save()
    {
        File.WriteAllText(Paths.ModelsFile + ".new", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(Paths.ModelsFile + ".new", Paths.ModelsFile, true);
    }
}

// Keep the creative choices apart from listener text and ACE's final metadata.
internal sealed record Orchestration(string Theme, string Focus, string Instruments, string Arrangement);

internal record Tune(string Title, string Genre, int Bpm, string Color, string Prompt, int Seed)
{
    public Orchestration? Orchestration { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public ListenerIdea? Listener { get; init; }
    internal string? SetKey { get; init; }
    internal Guid GuestSetId { get; init; }
    internal bool OpensSet { get; init; }
    internal string? SetAnchor { get; init; }
    internal bool LockedTempo { get; init; }
    // Keep lyrics out of the playlist and prompt history. The MP3 and resume file store them separately.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Lyrics { get; init; }
    public bool Vocals { get; init; }
    public string? VocalLanguage { get; init; }
    public string? VocalStyle { get; init; }
    public int Bars { get; init; }
    public int BeatsPerBar { get; init; } = 4;
    public int FramesForBars(int bars) => (int)Math.Round(bars * (double)BeatsPerBar * 60 * Song.Hz / Bpm);

    // Freeze the bounds with the draft. A later settings change must not
    // change the ending of an ACE session that is already rendering.
    internal SongRange Bounds { get; init; } = SongRange.Default;
    int BarSecondsNumerator => BeatsPerBar * 60;
    internal int MinimumBars => (Bounds.Min * Bpm + BarSecondsNumerator - 1) / BarSecondsNumerator;
    int MaximumBars => Bounds.Max * Bpm / BarSecondsNumerator;

    public Tune Arrange(int requestedSeconds, Random rng, SongRange? randomRange = null)
    {
        int beats = Genre == "Math Rock" ? 7 : Genre is "Waltz" or "Slow Waltz" or "Viennese Waltz" or "Mazurka" ? 3 : 4;
        var tune = this with
        {
            BeatsPerBar = beats,
            Bounds = requestedSeconds == 0 && randomRange is { Valid:true } range ? range : SongRange.Default
        };
        int bars = requestedSeconds == 0 ? rng.Next(tune.MinimumBars, tune.MaximumBars + 1) :
            Math.Clamp((int)Math.Round(requestedSeconds * (double)Bpm / tune.BarSecondsNumerator), tune.MinimumBars, tune.MaximumBars);
        return tune with { Bars = bars };
    }

    // Preserve the chosen duration, rounding only once to the new bar grid.
    internal Tune WithTempo(int bpm)
    {
        if (bpm == Bpm || bpm is <= 0 or > 300 || Bars == 0) return this;
        var tune = this with { Bpm = bpm };
        if (tune.MinimumBars > tune.MaximumBars) return this;
        int nearest = (int)Math.Round(Bars * (double)bpm / Bpm);
        return tune with { Bars = Math.Clamp(nearest, tune.MinimumBars, tune.MaximumBars) };
    }

    // ACE Music V1 Flash floors the token budget at 25 tokens/s. Round the budget
    // up, then place the WAV endpoint directly from the rational bar duration.
    public double RenderSeconds() => ((Bars * BeatsPerBar * 60 * 25 + Bpm - 1) / Bpm) / 25d;

    static readonly string[] first = "Silver Velvet Solar Hidden Hollow Blue Last Glass Neon Distant Static Quiet Desert Electric Violet Night Frozen Polar Midnight Crystal Magnetic Soft Northern Burning Amber Dusk Lost Slow Paper Silent Golden Parallel Lunar Scarlet Ghost Liquid Shifting Pale Black Open Inner".Split();
    static readonly string[] last = "Waves Lines Horizon Echo Drift Orbit Current Bloom Signal Meridian Tide Motion Pulse Light Avenue Mirrors Rain Dust Fields Junction Skyline Hours Phase Satellites Trails Gardens Storm Pattern Lines Clouds Distance Transit Gravity Shadow Bridge Reverb Radio Shore Sequence Flow Memory".Split();
    static readonly string[] mood = ["warm and reflective", "eerie and spacious", "optimistic and bright", "tense and nocturnal", "deep and hypnotic", "dreamy and expansive", "cool and restrained", "urgent and restless", "bittersweet and cinematic"];
    static readonly string[] accent = ["a repeating three-note figure", "a rising and falling motif", "subtle call and response", "a slow harmonic shift", "an echo that becomes a second melody", "a syncopated two-bar pattern", "a slowly evolving counterpoint", "a descending bass figure"];
    public static Tune Pick(Settings s, string? previous, HashSet<string> used)
    {
        var selected = s.Genres.ToHashSet(StringComparer.Ordinal);
        var allowed = Nightwave.Genre.All.Where(g => selected.Contains(g.Name)).ToList();
        if (allowed.Count > 1) allowed.RemoveAll(g => g.Name == previous);
        if (allowed.All(g => used.Contains(g.Name))) used.Clear();
        var pool = allowed.Where(g => !used.Contains(g.Name)).ToArray();
        var r = Random.Shared;
        var genre = pool[r.Next(pool.Length)];
        var bpm = r.Next(genre.Low, genre.High + 1);
        var feeling = mood[r.Next(mood.Length)];
        var title = first[r.Next(first.Length)] + " " + last[r.Next(last.Length)];
        var prompt = $"Instrumental {genre.Name}, {bpm} BPM. {genre.Sound}. {feeling} mood, built around {accent[r.Next(accent.Length)]}. Develop the theme through contrasting sections, return with a variation, resolve with a clean outro. Wide detailed stereo studio mix. No vocals or speech.";
        return new(title, genre.Name, bpm, feeling, prompt, r.Next(1, int.MaxValue));
    }
}
