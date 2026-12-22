global using System.IO;
global using System.Diagnostics;
global using System.Text;
global using System.Text.Json;
global using System.Text.Json.Nodes;
global using System.Net.Http;
global using System.Net.Http.Json;
global using System.Globalization;

namespace Nightwave;

internal record Genre(string Group, string Name, int Low, int High, string Sound)
{
    public static readonly Genre[] All =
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
        new("Other frequencies", "Dub", 64, 86, "deep reggae bass, sparse skanking chords, spring reverb and tape echoes")
    ];

    public static string[] Defaults => All.Take(8).Select(g => g.Name).ToArray();
    public static string[] Valid(IEnumerable<string>? selected) =>
        All.Select(x => x.Name).Where(x => selected?.Contains(x) == true).ToArray();
}

internal record Settings
{
    public string[] Genres { get; init; } = Genre.Defaults;
    public bool Narrator { get; init; } = true;
    public bool Male { get; init; }
    public int Volume { get; init; } = 45;
    public int Seconds { get; init; } = 165;
    [System.Text.Json.Serialization.JsonIgnore]
    public string Host => Male ? "Miles" : "Mara";
    public static Settings Load()
    {
        try
        {
            if (File.Exists(Paths.SettingsFile))
            {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(Paths.SettingsFile))!;
                var valid = Genre.Valid(s.Genres);
                return s with
                {
                    Genres = valid.Length > 0 ? valid : Genre.Defaults,
                    Volume = Math.Clamp(s.Volume, 0, 100),
                    Seconds = s.Seconds is 120 or 165 or 210 or 270 ? s.Seconds : 165
                };
            }
        }
        catch (Exception e) { Paths.Log(e.Message); }
        return new();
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

internal record Tune(string Title, string Genre, int Bpm, string Color, string Prompt, int Seed)
{
    static readonly string[] first = "Silver Velvet Solar Hidden Hollow Blue Last Glass Neon Distant Static Quiet Desert Electric Violet Night Frozen Polar Midnight Crystal Magnetic Soft Northern Burning Amber Dusk Lost Slow Paper Silent Golden Parallel Lunar Scarlet Ghost Liquid Shifting Pale Black Open Inner".Split();
    static readonly string[] last = "Waves Lines Horizon Echo Drift Orbit Current Bloom Signal Meridian Tide Motion Pulse Light Avenue Mirrors Rain Dust Fields Junction Skyline Hours Phase Satellites Trails Gardens Storm Pattern Lines Clouds Distance Transit Gravity Shadow Bridge Reverb Radio Shore Sequence Flow Memory".Split();
    static readonly string[] mood = ["warm and reflective", "eerie and spacious", "optimistic and bright", "tense and nocturnal", "deep and hypnotic", "dreamy and expansive", "cool and restrained", "urgent and restless", "bittersweet and cinematic"];
    static readonly string[] accent = ["a repeating three-note figure", "a rising and falling motif", "subtle call and response", "a slow harmonic shift", "an echo that becomes a second melody", "a syncopated two-bar pattern", "a slowly evolving counterpoint", "a descending bass figure"];
    public static Tune Pick(Settings s, string? previous, HashSet<string> used)
    {
        var allowed = Nightwave.Genre.All.Where(g => s.Genres.Contains(g.Name)).ToList();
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
