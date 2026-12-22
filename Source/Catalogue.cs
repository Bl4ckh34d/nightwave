using System.Text.RegularExpressions;

namespace Nightwave;

internal partial record Genre
{
    // Keep old names as the settings and WAV keys. The complete list of names
    // is a bundled snapshot, not a network dependency at playback time.
    public static readonly Genre[] All;
    static readonly Dictionary<string, Genre> exact = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, Genre> folded = new();
    public string Search { get; private set; } = "";
    public bool Extended { get; private init; }
    public const int PageSize = 96;

    static Genre()
    {
        var presets = Presets();
        var catalogue = new List<Genre>(presets);
        void Index(string label, Genre g)
        {
            exact[label] = g;
            var key = Key(label);
            folded.TryAdd(key, g);
            g.Search += " " + key;
        }
        foreach (var g in presets) Index(g.Name, g);
        void Alias(string to, params string[] names)
        {
            foreach (string label in names) Index(label, exact[to]);
        }
        Alias("Drum & Bass", "drum and bass", "drum n bass", "dnb", "drum'n'bass");
        Alias("Liquid DnB", "liquid funk", "liquid drum and bass");
        Alias("Atmospheric DnB", "atmospheric drum and bass");
        Alias("Jump Up DnB", "jump up", "jump up drum and bass");
        Alias("Halfstep DnB", "halfstep drum and bass");
        Alias("Progressive Psy", "progressive psytrance");
        Alias("Darkpsy", "dark psytrance");
        Alias("Forest Psy", "forest psytrance");
        Alias("Full-on Psy", "full-on", "full-on psytrance");
        Alias("Psytrance", "psychedelic trance");
        Alias("Trip-hop", "trip hop");
        Alias("Italo Disco", "italo-disco");
        Alias("Riddim", "riddim dubstep");
        Alias("UK Bassline", "bassline");
        Alias("Hardgroove", "hardgroove techno");
        Alias("Goa Trance", "goa");
        Alias("UK Garage", "ukg");
        Alias("IDM", "intelligent dance music");
        var labels = Encoding.UTF8.GetString(Local.Resource("Genres.txt"))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var english = CultureInfo.GetCultureInfo("en-US").TextInfo;
        foreach (var label in labels)
        {
            if (exact.ContainsKey(label)) continue;
            var name = Regex.Replace(english.ToTitleCase(label), @"\b(Uk|Us|Edm|Ebm|Idm|R&B|Nrg|Diy|Nwobhm|Bgm|Hi-Nrg|Aor|Vgm|Dsbm|Bdm|Dnb|Ost|Mpb|Italo-Nrg|Ccm|Bpm|Usa)\b",
                m => m.Value.ToUpperInvariant());
            var (low, high, sound) = Palette(label);
            var letter = Key(label).FirstOrDefault();
            var group = char.IsLetter(letter) ? char.ToUpperInvariant(letter).ToString() : "0–9";
            var g = new Genre(group, name, low, high, sound) { Extended = true };
            catalogue.Add(g);
            Index(label, g);
            if (label.Contains("drum and bass")) Index(label.Replace("drum and bass", "dnb"), g);
        }
        Alias("Hip Hop", "hip-hop", "hiphop");
        Alias("R&B", "rnb", "rhythm and blues");
        All = catalogue.ToArray();
        foreach (var g in All)
        {
            string search = g.Search.Trim();
            folded.TryAdd(Key(g.Name).Replace(" ", ""), g);
            g.Search = search + " " + Key(g.Name).Replace(" ", "") +
                (g.Group.Length > 1 ? " " + Key(g.Group) : "");
        }
    }

    public static string Key(string text)
    {
        var letters = text.ToLowerInvariant().Replace("&", " and ").Normalize(NormalizationForm.FormD);
        var result = new StringBuilder(letters.Length);
        foreach (char c in letters)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) result.Append(c);
            else if (result.Length > 0 && result[^1] != ' ') result.Append(' ');
        }
        return result.ToString().TrimEnd();
    }
    public static Genre? Resolve(string value)
    {
        if (exact.TryGetValue(value.Trim(), out var g)) return g;
        return folded.GetValueOrDefault(Key(value));
    }

    // Keep the local model's context available for the listener. Never send
    // thousands of genre names with each question.
    public static string Hints(string text)
    {
        string words = " " + Key(text) + " ";
        return string.Join(", ", folded.Where(pair => words.Contains(" " + pair.Key + " ", StringComparison.Ordinal))
            .OrderByDescending(pair => pair.Key.Length).Select(pair => pair.Value.Name)
            .Concat(Defaults).Distinct().Take(16));
    }

    // A direct request can be phrased as a question. Preserve the longest
    // explicit style, leaving taste questions and ambiguous choices to Gemma.
    internal static Genre? DirectRequest(string text)
    {
        string line = Key(text);
        if (Regex.IsMatch(line, @"\b(no|not|never|don t|dont|kein\w*|nicht|statt|ohne|except|or|oder)\b")) return null;
        var bare = Regex.Replace(line, @"^(?:hey |hi )?(?:mara |miles )?(?:please |bitte )?| (?:please|bitte|next)$", "").Trim();
        if (Resolve(bare) is { } solo) return solo;
        var request = Regex.Match(line, @"\b(?:play|spin|drop|put on|generate|make me|request|wunsch|wunsche mir|spiel|spiele|spielst du|spielen wir|leg mal|mach mir|generiere)\s+");
        if (!request.Success && !Regex.IsMatch(line, @"\b(?:spielen|auflegen|generieren|horen|bitte)$")) return null;
        string words = " " + (request.Success ? line[(request.Index + request.Length)..] : line) + " ";
        return folded.Where(p => words.Contains(" " + p.Key + " ", StringComparison.Ordinal))
            .OrderByDescending(p => p.Key.Length).Select(p => p.Value).FirstOrDefault();
    }

    // These ranges are creative starting points for the instrumental arranger.
    // The local director can refine the tempo of a catalogue entry.
    static (int Low, int High, string Sound) Palette(string style)
    {
        bool Is(params string[] words) => words.Any(w => style.Contains(w, StringComparison.Ordinal));
        if (Is("speedcore", "extratone", "splittercore")) return (190, 240, "hyperfast kick sequences, fractured percussion and abrasive bass");
        if (Is("drum and bass", "jungle", "breakcore", "crossbreed", "drumstep", "darkstep", "sambass"))
            return (164, 180, "rapid broken drums, tight snares and a prominent sub bass line");
        if (Is("hardcore techno", "gabber", "hardstyle", "hard dance", "frenchcore", "hardtek", "hard trance"))
            return (145, 182, "driving distorted kick, hard edged bass and accelerating synth riffs");
        if (Is("trance", "psycore")) return (128, 149, "rolling dance pulse, evolving sequences and expansive synth harmonies");
        if (Is("techno", "schranz", "acidcore")) return (124, 148, "machine rhythms, evolving percussion and a pulsing low end");
        if (Is("house", "amapiano", "gqom", "kwaito")) return (112, 130, "syncopated bass, repeating chords and layered club percussion");
        if (Is("dubstep", "riddim", "future bass", "brostep", "grime", "bassline")) return (134, 150, "syncopated low bass, half-time weight and sharply placed snares");
        if (Is("garage rock", "garage psych", "garage punk")) return (112, 166, "raw electric guitars, rattling drums and live bass");
        if (Is("breaks", "breakbeat", "garage", "2-step", "uk funky")) return (124, 138, "shuffled broken beats, short key stabs and a nimble bass line");
        if (Is("ambient", "drone", "new age", "soundscape", "meditation")) return (48, 84, "long evolving textures and sparse melodic figures with a subtle pulse");
        if (Is("synth", "wave", "electro", "chiptune", "8-bit", "edm", "vapor")) return (94, 132, "synthesizer motifs, evolving signal textures and sequenced rhythm");
        if (Is("disco", "boogie", "funk")) return (96, 124, "syncopated bass guitar, bright chord stabs and tight dance drums");
        if (Is("drill", "trap", "phonk")) return (124, 160, "half-time kicks, tuned sub bass, crisp hi-hat subdivisions");
        if (Is("hip hop", "rap", "boom bap", "lo-fi")) return (76, 104, "instrumental beat, swung drum accents, melodic samples and bass");
        if (Is("soul", "r&b", "quiet storm")) return (68, 106, "rich keyboard voicings, warm bass and laid-back drums");
        if (Is("grindcore", "death metal", "black metal", "thrash", "speed metal")) return (150, 216, "fast distorted riffs, precise double kick and fierce live drums");
        if (Is("doom metal", "sludge", "stoner metal")) return (58, 96, "slow down-tuned guitar riffs and heavy sustaining bass");
        if (Is("metal", "djent", "deathcore")) return (102, 166, "high gain guitars, tightly articulated riffs and forceful drumming");
        if (Is("punk", "hardcore", "screamo", "emo violence")) return (132, 192, "urgent electric guitar downstrokes, quick bass runs and driving drums");
        if (Is("rock", "grunge", "shoegaze", "emo ")) return (88, 148, "electric guitars and live bass with dynamic kit drumming");
        if (Is("bluegrass")) return (110, 168, "rolling banjo, flatpicked acoustic guitar, fiddle and mandolin breaks");
        if (Is("country", "americana", "honky tonk")) return (78, 134, "twangy guitar, pedal steel and upright bass");
        if (Is("blues")) return (68, 116, "expressive bent notes, call and response riffs and shuffling rhythm");
        if (Is("jazz", "bebop", "swing", "ragtime")) return (84, 168, "improvised melodic lines, acoustic bass and detailed jazz harmonies");
        if (Is("waltz", "mazurka")) return (78, 158, "triple meter, lilting accents and graceful melodic turns");
        if (Is("classical", "baroque", "orchestral", "opera", "chamber", "symphon", "concerto", "sonata", "romantic"))
            return (58, 124, "expressive acoustic ensemble, thematic development and dynamic phrasing");
        if (Is("bossa nova")) return (98, 132, "syncopated nylon guitar chords, soft brushed percussion and rounded bass");
        if (Is("tango")) return (102, 132, "bandoneon, expressive violin and sharply accented bass movement");
        if (Is("samba", "salsa", "merengue", "mambo", "rumba", "cha-cha", "cumbia", "bachata", "latin")) return (90, 146, "interlocking hand percussion, syncopated bass and melodic ensemble breaks");
        if (Is("reggaeton", "dembow", "dancehall")) return (82, 110, "syncopated dance groove with punchy low end and bright percussion");
        if (Is("reggae", "dub ", "rocksteady", "ska ")) return (69, 110, "offbeat guitar chords, deep bass and spacious drums");
        if (Is("afrobeat", "highlife", "soukous", "afro-")) return (92, 132, "layered rhythmic patterns and interlocking instrumental lines");
        if (Is("folk", "celtic", "traditional", "polka", "klezmer")) return (76, 146, "regional acoustic instruments and dance rhythms idiomatic to this style");
        if (Is("pop", "idol", "eurodance")) return (92, 136, "clear instrumental hooks, strong chorus melodies and a polished rhythm section");
        return (76, 132, $"instrumental interpretation of {style} using its characteristic instruments, phrasing and rhythmic feel");
    }
}
