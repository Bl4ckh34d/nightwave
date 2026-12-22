using Nightwave;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

static void Check(bool condition, string label)
{
    if (!condition) throw new InvalidDataException(label);
    Console.WriteLine("PASS " + label);
}

if (args is ["--listener", var hostName, var listenerText, ..] && args.Length <= 4)
{
    Paths.Models = Models.Load();
    var start = new Tune("Open Sky", "Space Ambient", 68, "spacious", "Soft gliding pads and sparkling bells", 802);
    var note = new StudioMessage(listenerText, args.Length == 4 ? args[3] : "");
    var idea = await Host.Interpret(note, hostName, true, CancellationToken.None);
    var draft = ListenerIdea.Prepare(idea, new Settings { Genres = ["Funk"], Seconds = 120 }, null, []);
    var song = await Host.Design(draft, [start], CancellationToken.None);
    Console.WriteLine(JsonSerializer.Serialize(idea));
    Console.WriteLine($"{song.Title} / {song.Genre} / {song.Bpm} BPM / {song.Bars} bars");
    Console.WriteLine(song.Prompt);
    Console.WriteLine(await Host.Write(start, song, hostName, true, CancellationToken.None));
    return;
}

if (args is ["--audition", var host] && host is "Mara" or "Miles")
{
    Paths.Models = Models.Load();
    var outgoing = new Tune("Reactor Room", "Techno", 134, "", "A metallic hi-hat riff winding around a distorted kick", 102);
    var incoming = new Tune("Break Point", "Drum & Bass", 174, "", "A chopped breakbeat, rolling snares and a heavy Reese bass drop", host == "Mara" ? 125 : 126);
    var words = await Host.Write(outgoing, incoming, host, true, CancellationToken.None);
    Console.WriteLine(words);
    var pcm = await Host.Speak(words, host, true, incoming, CancellationToken.None);
    // Feed a headphone check through stdout without creating a narration file.
    using var sample = new MemoryStream();
    using (var writer = new WaveFileWriter(sample, new WaveFormat(16000, 16, 1)))
        for (int i = 0; i + 2 < pcm.Length; i += 3)
            writer.WriteSample((pcm[i] + pcm[i + 1] + pcm[i + 2]) / 3);
    Console.WriteLine(Convert.ToBase64String(sample.ToArray()));
    return;
}

if (args is ["--broadcast", var destination, var voice])
{
    Directory.CreateDirectory(Paths.Data);
    Paths.Models = Models.Load();
    Paths.Songs = Path.GetFullPath(destination);
    Directory.CreateDirectory(Paths.Songs);
    var settings = new Settings { Male = voice == "Miles", Narrator = voice != "off", Volume = 45, Seconds = 120 };
    // Include a warm start and a genre change when possible.
    var warm = Song.Library().FirstOrDefault().Track;
    if (warm != null) settings = settings with { Genres = [warm.Genre, warm.Genre == "Techno" ? "Goa Trance" : "Techno"] };
    var station = new Radio(settings);
    var timer = Stopwatch.StartNew();
    using var device = new WaveOutEvent { DesiredLatency = 160, NumberOfBuffers = 4 };
    // Mute the test output downstream. Muting the station itself suspends its clock.
    device.Init(new VolumeSampleProvider(station.Bus) { Volume = 0 }.ToWaveProvider16());
    device.Play();
    station.Start();
    try
    {
        var last = "";
        while (timer.Elapsed.TotalMinutes < 10)
        {
            var v = station.Bus.State;
            var ahead = station.Bus.Production;
            string message = $"{v.Now?.Track.Title} / {station.QueueStatus} / {station.VoiceState} / {v.Next?.Track.Title} / {ahead.Second?.Track.Title}";
            if (message != last) { Console.WriteLine($"{timer.Elapsed.TotalSeconds,5:F1}s {message}"); last = message; }
            if (station.Fault != null || station.VoiceState == "Unavailable") throw new Exception("Check the station log");
            if (ahead.Count == 2 && (!settings.Narrator || (ahead.HasBreak && ahead.HasSecondBreak))) break;
            await Task.Delay(250);
        }
        var snapshot = station.Bus.State;
        Check(snapshot.Now != null && snapshot.Next != null && snapshot.Frame > Song.Hz, "live buffering while WaveOut is playing");
        var queued = station.Bus.Production;
        Check(!station.DesignFallback && queued.Count == 2 && (!settings.Narrator || (queued.HasBreak && queued.HasSecondBreak)),
            "local composition and two queued tracks with their requested intros");
        Check(settings.Genres.Contains(snapshot.Next!.Track.Genre), "selected genre");
        var incoming = snapshot.Next;
        Check(incoming.Track.Bars > 0 && incoming.Frames == incoming.Track.FramesForBars(incoming.Track.Bars), "sample-accurate bar endpoint");
        Console.WriteLine($"{incoming.Track.Bars} bars at {incoming.Track.Bpm} BPM / {incoming.Frames} frames");
        station.Bus.Pause(true);
        var held = station.Bus.State;
        await Task.Delay(2400);
        Check(station.Bus.State == held && station.Bus.Production == queued && station.Status == "Ready", "paused with both upcoming tracks");
        station.Bus.Volume(0);
        station.Bus.Pause(false);
        await Task.Delay(1200);
        Check(station.Bus.State.Frame == held.Frame && station.Bus.State.Next == held.Next, "mute holds the queue");
        station.Bus.Volume(45);
        station.Bus.Seek(.84);
        bool heard = false;
        bool productionStarted = false;
        for (int i = 0; i < 1000; i++)
        {
            var v = station.Bus.State;
            heard |= v.Speaking == voice;
            productionStarted |= v.Now == snapshot.Next && v.Mixing && station.Upcoming != null &&
                station.Upcoming.Seed != snapshot.Next.Track.Seed;
            if (v.Now == snapshot.Next && !v.Mixing) break;
            await Task.Delay(100);
        }
        var done = station.Bus.State;
        Check(done.Now == snapshot.Next && done.Next == queued.Second && !done.Mixing && done.Speaking == null &&
            heard == settings.Narrator, "automatic handoff promotes the second song and releases the first voice");
        Check(productionStarted, "next generation starts during the handoff");
        Check(device.PlaybackState == PlaybackState.Playing, "continuous audio device");
    }
    finally { await station.Stop(); device.Stop(); }
    Check(!station.Running && station.Bus.State.Now == null, "station shutdown");
    return;
}
if (args is ["--mix", var folder, var voiceFile, var target])
{
    Paths.Songs = Path.GetFullPath(folder);
    var pair = Song.Library().Reverse().Take(2).ToArray();
    var a = Song.Open(pair[0].File, pair[0].Track);
    var b = Song.Open(pair[1].File, pair[1].Track);
    using var reader = new WaveFileReader(voiceFile);
    var speech = new float[reader.Length / 4];
    reader.ToSampleProvider().Read(speech, 0, speech.Length);
    var mixer = new Mixer();
    mixer.Volume(90);
    mixer.Load(a); mixer.Load(b);
    mixer.Narrate(new(a.Track.Seed, b.Track.Seed, "Mara", speech));
    mixer.Seek(1 - (speech.Length + 4.0 * Song.Hz) / (a.Frames - Song.Hz));
    var mix = new float[Song.Hz * 2 * 20];
    mixer.Read(mix, 0, mix.Length);
    Check(mixer.State.Now == b && !mixer.State.Mixing && speech.All(x => x == 0), "real crossfade and speech cleared");
    using var writer = new WaveFileWriter(target, mixer.WaveFormat);
    writer.WriteSamples(mix, 0, mix.Length);
    return;
}

var initial = new Settings();
Check(Genre.All.Length == 96 && initial.Genres.Length == 8 && Genre.Valid(initial.Genres).Length == 8, "genre defaults");
Check(Genre.All.Select(g => g.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 96 &&
    Genre.All.All(g => g.Low <= g.High && g.Sound.Length > 20), "96 unique genre presets with tempo and prompt");
Check(initial.Narrator && !initial.Male, "female default");
Check(initial.Compact && initial.ExplicitBanter, "compact, explicit default for existing stations");
var template = new Tune("Test Run", "Techno", 128, "", "", 10);
var rng = new Random(697);
Check(template.Arrange(120, rng).Bars == 64 && template.Arrange(120, rng).RenderSeconds() == 120,
      "128 BPM gives 64 bars in two minutes");
var lengths = new HashSet<int>();
for (int i = 0; i < 5000; i++) lengths.Add(template.Arrange(0, rng).Bars);
Check(lengths.Min() == 64 && lengths.Max() == 320 && lengths.Count == 257, "all legal random lengths including both limits");
foreach (var genre in Genre.All)
    for (int bpm = genre.Low; bpm <= genre.High; bpm++)
        foreach (int requested in new[] { 0, 120, 165, 210, 270 })
        {
            var t = (template with { Genre = genre.Name, Bpm = bpm }).Arrange(requested, rng);
            double exact = 60d * t.BeatsPerBar * t.Bars / t.Bpm;
            if (exact < 120 || exact > 600 || t.RenderSeconds() > 600 ||
                t.RenderSeconds() < exact || t.RenderSeconds() - exact > .040001 ||
                Math.Abs(t.FramesForBars(t.Bars) - exact * Song.Hz) > .500001)
                throw new Exception("Bar alignment " + genre.Name + " at " + bpm);
        }
Check(true, "full bars and ACE budget across all 96 genres");
// Regression: an ACE take finished after 66 bars at 135 BPM (117.33s).
// A two-minute minimum requires 68 bars at that tempo.
var early = (template with { Bpm = 135 }).Arrange(120, rng);
byte[] wav;
using (var tempAudio = new MemoryStream())
{
    using (var w = new WaveFileWriter(tempAudio, new WaveFormat(48000, 24, 2)))
    {
        var block = new byte[6*early.FramesForBars(66)];
        for (int i = 2; i < block.Length; i += 3) block[i] = (byte)(i % 2 == 0 ? 3 : 252);
        w.Write(block,0,block.Length);
    }
    wav = tempAudio.ToArray();
}
// NAudio adds an 18-byte fmt and a 12-byte fact chunk. Repack the same PCM
// into the canonical 44-byte PCM header used by ACE's wave exporter.
var pcmBytes = 6*early.FramesForBars(66);
Buffer.BlockCopy(wav, wav.Length-pcmBytes-8, wav, 36, pcmBytes+8);
Array.Resize(ref wav,44+pcmBytes);
BitConverter.GetBytes(16).CopyTo(wav,16);
BitConverter.GetBytes(wav.Length-8).CopyTo(wav,4);
Song.FinishBar(ref wav, ref early);
using (var w = new WaveFileReader(new MemoryStream(wav)))
{
    Check(early.Bars==68 && w.SampleCount==early.FramesForBars(68) && w.TotalTime.TotalSeconds>=120,
        "early ending still reaches two minutes on the beat");
    Check(wav.AsSpan(wav.Length-6).IndexOfAnyExcept((byte)0)==-1,"WAV ends at zero");
    var grid=new Song(early, new float[2*w.SampleCount], "");
    var span=Mixer.AlignedSpan(grid,6*Song.Hz);
    Check(grid.Frames-span==early.FramesForBars(64),"automatic crossfade starts on a bar");
}
var heavy = template with { Title = "Break Point", Genre = "Drum & Bass", Bpm = 174 };
foreach (string name in new[]{"Mara","Miles"})
{
    string rude=Host.ShortIntro(template,heavy,name,true), clean=Host.ShortIntro(template,heavy,name,false);
    Check(Host.CheckLine(rude,template,heavy,true)=="" && Host.CheckLine(rude,template,heavy,false)!="" &&
        Host.CheckLine(clean,template,heavy,false)=="", name + " tone and clean option");
}
HashSet<string> seen = [];
string? previous = null;
for (int n = 0; n < 24; n++)
{
    var song = Tune.Pick(initial, previous, seen);
    if (previous == song.Genre || !seen.Add(song.Genre) || !initial.Genres.Contains(song.Genre)) throw new Exception("Bad shuffle");
    previous = song.Genre;
}
Check(seen.Count == 8, "three shuffle cycles without repeats");
var everything = initial with { Genres = Genre.All.Select(g => g.Name).ToArray() };
var rotation = new HashSet<string>();
for (int n = 0; n < 96; n++)
{
    var pick = Tune.Pick(everything, previous, rotation);
    if (!rotation.Add(pick.Genre) || pick.Genre == previous) throw new Exception("Full pool shuffle");
    previous = pick.Genre;
}
Check(Genre.Valid(rotation).Length == 96, "all 96 presets appear in one complete rotation");
var solo = initial with { Genres = ["Space Ambient"], Male = true, Narrator = false };
Check(Tune.Pick(solo, "Space Ambient", seen).Genre == "Space Ambient", "single-genre rotation");
const int hz = Song.Hz;
Song Tone(int id, float l, float r)
{
    var pcm = new float[hz * 2 * 40];
    for (int i = 0; i < pcm.Length; i += 2) { pcm[i] = l; pcm[i + 1] = r; }
    return new(new("Song " + id, "Techno", 132, "", "", id), pcm, "");
}
var one = Tone(1, .18f, .14f);
var two = Tone(2, .10f, .22f);
var third = Tone(3, .12f, .19f);
var fourth = Tone(4, .13f, .2f);
var supply = new Mixer();
var firstLine = new Announcement(1, 2, "Mara", Enumerable.Repeat(.1f, hz*4).ToArray());
var secondLine = new Announcement(2, 3, "Mara", Enumerable.Repeat(.2f, hz*7).ToArray());
Check(supply.Enqueue(null, one) && supply.Enqueue(one, two, firstLine) && supply.Enqueue(two, third, secondLine) &&
      !supply.Enqueue(third, fourth), "two upcoming songs and no third advance slot");
var queue = supply.Production;
Check(queue.Now == one && queue.Next == two && queue.Second == third && queue.HasBreak && queue.HasSecondBreak,
      "both queued songs have their own introductions");
var blockAudio = new float[hz * 2];
void TickSupply(int seconds)
{
    for (int n = 0; n < seconds; n++) supply.Read(blockAudio, 0, blockAudio.Length);
}
supply.Pause(true);
var sleeping = supply.WaitForAudience(CancellationToken.None);
TickSupply(15);
Check(!sleeping.IsCompleted && supply.State.Frame == 0, "a paused desktop cannot request another render");
void Joined(byte[] _) {}
supply.PhoneMix += Joined;
await sleeping.WaitAsync(TimeSpan.FromSeconds(1));
TickSupply(35);
Check(supply.State.Now == two && supply.State.Next == third && supply.State.Speaking == "Mara" &&
      supply.State.HasBreak && !supply.State.Waiting, "phone advances into the first song with the second intro intact");
supply.PhoneMix -= Joined;
var sleepingAgain = supply.WaitForAudience(CancellationToken.None);
TickSupply(30);
Check(!sleepingAgain.IsCompleted && supply.State.Frame == hz, "last phone leaving parks the producer and mixer");
supply.Pause(false);
await sleepingAgain.WaitAsync(TimeSpan.FromSeconds(1));
Check(!supply.Enqueue(two, fourth) && supply.Enqueue(third, fourth), "refill only after the real queue tail");
TickSupply(31);
Check(supply.State.Now == third && supply.State.Next == fourth && supply.State.Speaking == "Mara" &&
      !supply.State.Waiting && firstLine.Data.All(x => x == 0) && secondLine.Data[0] == .2f,
      "long render can span a full song without a loop or a swapped voice");
TickSupply(10);
Check(secondLine.Data.All(x => x == 0), "second voice released after its transition");
supply.Clear();
supply.Load(one);
supply.Load(two);
supply.Load(third);
supply.Narrate(new(1, 2, "Mara", new float[hz*4]));
supply.Narrate(new(2, 3, "Mara", new float[hz*4]));
supply.Apply(initial with { Male = true });
Check(supply.Production is { HasBreak: false, HasSecondBreak: false, Count: 2 }, "voice swap invalidates both upcoming clips only");
supply.Apply(solo);
Check(supply.Production.Count == 0 && supply.State.Now == one, "genre change removes both ineligible future songs");
supply.Clear();
var bus = new Mixer();
var audio = new float[hz * 2];
void Run(int seconds)
{
    for (int n = 0; n < seconds; n++)
    {
        bus.Read(audio, 0, audio.Length);
        if (audio.Any(x => !float.IsFinite(x) || Math.Abs(x) > 1)) throw new Exception("Invalid output");
    }
}
bus.Load(one); bus.Load(two);
var wake = bus.WaitForChange(CancellationToken.None);
var line = Enumerable.Repeat(.3f, hz * 6).ToArray();
bus.Narrate(new(1, 2, "Mara", line));
Run(8);
int pos = bus.State.Frame;
bus.Pause(true);
Run(1);
Check(bus.State.Frame == pos && audio.All(x => x == 0), "pause holds the clock");
bus.Pause(false);
bus.Volume(0);
Run(100);
Check(bus.State.Frame==pos && bus.State.Next==two && bus.State.HasBreak && audio.All(x=>x==0), "muted station holds one queued pair");
Check(!wake.IsCompleted,"no refill signal while idle");
byte[] streamed = [];
void Listen(byte[] block) => streamed = block;
bus.Pause(true);
bus.PhoneMix += Listen;
Run(1);
Check(bus.PhoneListening && bus.State.Frame == pos+hz && audio.All(x=>x==0) &&
    BitConverter.ToSingle(streamed,0)==.18f && BitConverter.ToSingle(streamed,4)==.14f, "phone gets stereo while desktop is paused and muted");
bus.PhoneMix -= Listen;
Run(1);
Check(!bus.PhoneListening && bus.State.Frame == pos+hz && !wake.IsCompleted, "last phone leaving freezes the station");
bus.Pause(false);
bus.Volume(45);
Run(25);
Check(bus.State.Now == two && bus.State.Mixing && bus.State.Speaking == "Mara", "narration over two decks");
Check(wake.IsCompletedSuccessfully,"refill signal on the first incoming bar");
Run(7);
Check(!bus.State.Mixing && bus.State.Now == two && line.All(x => x == 0), "voice buffer released");
Run(88);
Check(bus.State.Waiting && audio.Min() > .02f, "extended music on late generation");
bus.Load(one);
Run(11);
Check(bus.State.Now == one && !bus.State.Mixing, "late recovery");
bus.Load(two);
Array.Fill(line, .2f);
bus.Narrate(new(1, 2, "Mara", line));
bus.Apply(initial with { Narrator = false });
Check(!bus.State.HasBreak && line.All(x => x == 0), "narrator off");
bus.Apply(solo);
Check(bus.State.Next == null, "discard deselected queue");
bus.Load(two);
bus.Skip(); Run(3);
Check(bus.State.Now == two && !bus.State.Mixing, "skip without speech");
bus.Clear();
Run(1);
Check(audio.All(x => x == 0), "stop");
Check(!initial.PhoneEnabled, "phone player requires opt-in");
bus.Apply(initial);
bus.Load(one);
bus.Load(two);
bus.Pause(true);
Array.Fill(line, .3f);
bus.Narrate(new(1, 2, "Mara", line));
int otherBlocks = 0;
void AnotherListener(byte[] block) => otherBlocks++;
bus.PhoneMix += Listen;
bus.PhoneMix += AnotherListener;
Run(3);
bus.PhoneMix -= AnotherListener;
bus.Skip();
Run(3);
Check(otherBlocks == 3 && bus.State.Now == two && bus.State.Paused && bus.State.Speaking == "Mara"
    && audio.All(x => x == 0) && BitConverter.ToSingle(streamed, 0) > .30f, "phone-only handoff includes voice and keeps speakers silent");
bus.PhoneMix -= Listen;
var heldBreak = bus.State;
Run(10);
Check(bus.State == heldBreak && line[0] > 0, "phone pause holds a live voice break");
bus.PhoneMix += Listen;
Run(9);
Check(bus.State.Speaking == null && line.All(x => x == 0), "phone resume releases played narration");
bus.PhoneMix -= Listen;
bus.Clear();
// A phone that resumes must receive the audio the desktop clock already
// produced while the browser was six seconds behind. Losing it skips music.
bus.Apply(initial with { PhoneEnabled = true });
var clockTrack = Tone(5, .1f, .2f);
for (int n = 0; n < 40; n++)
    Array.Fill(clockTrack.Pcm, (n + 1) / 100f, n * hz * 2, hz * 2);
bus.Load(clockTrack);
Run(10);
bus.Pause(true);
var backlog = new List<int>();
void Collect(byte[] data) => backlog.Add((int)Math.Round(100 * BitConverter.ToSingle(data, 8000)));
bus.PhoneMix += Collect;
Check(backlog.SequenceEqual(new[] { 5, 6, 7, 8, 9, 10 }), "six seconds of ordered audio ready at phone join");
Run(3);
bus.PhoneMix -= Collect;
Run(10);
backlog.Clear();
bus.PhoneMix += Collect;
Check(backlog.SequenceEqual(new[] { 8, 9, 10, 11, 12, 13 }), "resuming keeps buffered audio across hibernation");
bus.PhoneMix -= Collect;
bus.Seek(.5);
backlog.Clear();
bus.PhoneMix += Collect;
Check(backlog.Count == 0, "seek removes old audio from the phone buffer");
bus.PhoneMix -= Collect;
bus.Clear();
// A short first write starts the browser decoder without a safety margin.
// Later writes must preserve the full stream even across partial pipe reads.
var encoded = new byte[144000 + 4608 * 3 + 77];
new Random(88).NextBytes(encoded);
var received = new List<byte>();
var packets = new List<int>();
await PhoneServer.SendBuffered(new MemoryStream(encoded), (data, ct) =>
{
    packets.Add(data.Length);
    received.AddRange(data.ToArray());
    return ValueTask.CompletedTask;
}, CancellationToken.None);
Check(packets[0] >= 144000 && packets.Skip(1).All(n => n <= 6000), "six seconds sent before live MP3 playback");
Check(received.SequenceEqual(encoded), "MP3 byte order and final partial block preserved");
var onPc = initial with { Volume = 71, PhoneEnabled = true, Compact = false };
var original = PhoneOptions.From(onPc);
var edit = original with { Genres = ["Psychill", "Acid Techno"], Male = true, ExplicitBanter = false, Seconds = 0 };
int ApplyRemote(PhoneOptions options, Settings local, out Settings changed) =>
    new PhoneChange(original, options).Apply(local, out changed);
Check(ApplyRemote(edit, onPc, out var remoteSettings) == 200 && remoteSettings.Male &&
      !remoteSettings.ExplicitBanter && remoteSettings.Seconds == 0 &&
      remoteSettings.Genres.SequenceEqual(new[] { "Acid Techno", "Psychill" }), "phone edits the shared rotation, host and length");
Check(!remoteSettings.Compact && remoteSettings.Volume == 71 && remoteSettings.PhoneEnabled,
    "phone leaves desktop preferences and server alone");
Check(ApplyRemote(edit with { Genres = [] }, onPc, out _) == 400 &&
      ApplyRemote(edit with { Genres = ["Unknown"] }, onPc, out _) == 400 &&
      ApplyRemote(edit with { Genres = ["Techno", "Techno"] }, onPc, out _) == 400 &&
      ApplyRemote(edit with { Seconds = 123 }, onPc, out _) == 400, "reject invalid phone settings");
Check(ApplyRemote(edit, onPc with { Narrator = false }, out _) == 409 &&
      ApplyRemote(edit, onPc with { Volume = 43 }, out var localVolume) == 200 && localVolume.Volume == 43,
      "detect concurrent station edits while allowing volume changes");
var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var request = JsonSerializer.Serialize(new PhoneChange(original, edit), jsonOptions);
var roundTrip = JsonSerializer.Deserialize<PhoneChange>(request, jsonOptions);
Check(!request.Contains("volume") && !request.Contains("phoneEnabled") &&
    roundTrip?.Apply(onPc, out _) == 200, "phone settings JSON round trip");
var temp = Directory.CreateTempSubdirectory("Nightwave-Checks-");
try
{
    Paths.Data = temp.FullName;
    var inbox = new ListenerInbox();
    Check(!inbox.TryAdd("  ") && !inbox.TryAdd(new string('x', 241)), "reject empty and overlong studio messages");
    Check(inbox.TryAdd("  Deep   House ") && inbox.TryAdd("Hallo Mara!") && inbox.Count == 2, "station accepts two messages");
    Check(inbox.Peek() == new StudioMessage("Deep House") && new ListenerInbox().Peek() == inbox.Peek(), "pending request survives a restart");
    inbox.Delivered(new("something else"));
    Check(inbox.Count == 2, "unrelated completion cannot consume a wish");
    inbox.Delivered(new("Deep House"));
    Check(new ListenerInbox().Peek() == new StudioMessage("Hallo Mara!"), "listener messages in order, consumed once");
    inbox.Delivered(new("Hallo Mara!"));
    Check(new ListenerInbox().Count == 0, "fulfilled messages removed");
    File.WriteAllText(Path.Combine(Paths.Data, "inbox.json"), """["Old greeting"]""");
    inbox = new ListenerInbox();
    Check(inbox.Peek() == new StudioMessage("Old greeting") && inbox.TryAdd("Hello!", "  Zoë   Anne  ") &&
          inbox.TryAdd("Hello!", "O’Neil"), "older anonymous inbox can accept names");
    inbox = new ListenerInbox();
    inbox.Delivered(new("Old greeting"));
    var first = new StudioMessage("Hello!", "Zoë Anne");
    var second = new StudioMessage("Hello!", "O’Neil");
    Check(inbox.Peek() == first && inbox.Count == 2, "listener names survive restart and retain accents");
    inbox.HoldForHost(first);
    Check(inbox.Peek(false) == second, "same greeting from another listener is independent");
    inbox.Delivered(second);
    Check(inbox.Peek() == first && inbox.Count == 1, "delivering a matching message keeps the other sender");
    inbox.Delivered(first);
    Check(inbox.TryAdd("Hello", "  ") && inbox.Peek() == new StudioMessage("Hello"), "blank name stays optional");
    inbox.Delivered(new("Hello"));
    Check(!inbox.TryAdd("Test", "bad\nname") && !inbox.TryAdd("Test", "<voice>") &&
          !inbox.TryAdd("Test", new string('N', 33)) && inbox.Count == 0, "invalid names rejected before queueing");
    Check(JsonSerializer.Deserialize<StudioMessage>("""{"text":"Hi"}""", jsonOptions) == new StudioMessage("Hi") &&
          JsonSerializer.Deserialize<StudioMessage>("""{"name":"O’Neil","text":"Hello!"}""", jsonOptions) == second,
          "named and older anonymous phone clients");
    var addressed = Host.ParseNote("""{"kind":"studio","theme":"","genre":"","name":"Sam","reply":"Dance all night, Sam!"}""", "Dan");
    Check(!addressed.Music && addressed.Name == "Dan" && addressed.Reply.Contains("Dan!"),
        "typed sender gets a direct greeting even when a name is a substring of another word");
    var namedWish = Host.ParseNote("""{"kind":"music","genre":"Techno","theme":"","name":"","reply":"You got it, Alex!"}""", "Alex");
    var tuneForAlex = ListenerIdea.Prepare(namedWish, solo, null, []);
    Check(namedWish.Reply == "You got it, Alex!" && tuneForAlex.Genre == "Techno" &&
        !JsonSerializer.Serialize(tuneForAlex).Contains("Alex") && !tuneForAlex.Prompt.Contains("Alex"),
        "one name in the reply, none in the song metadata or music prompt");
    Check(new[]{"Mara", "Miles"}.All(host => Host.ShortIntro(template, tuneForAlex, host, true).Contains("Alex")),
        "both hosts address a named listener even in short introductions");
    var requestIdea = new ListenerIdea("Drum & Bass", "a comet breaking up over Tokyo", "Tokyo, hold on tight!", "Tokyo");
    var requested = ListenerIdea.Prepare(requestIdea, solo, null, []);
    Check(requested.Genre == "Drum & Bass" && requested.Bpm is >= 168 and <= 176 && requested.Bars > 0 &&
        !solo.Genres.Contains(requested.Genre), "one-off request picks appropriate genre and tempo outside rotation");
    var greeting = new ListenerIdea("", "", "Hey Robin, sending love back!", "Robin");
    var question = Host.ParseNote("""{"kind":"studio","genre":"Funk","theme":"a desert island","name":"Sam","reply":"A cello, Sam!"}""");
    Check(!question.Music && question.Reply.Contains("Sam"), "question about instruments is not a music prompt");
    inbox.TryAdd("Hi Miles!");
    inbox.HoldForHost(new("Hi Miles!"));
    Check(inbox.Peek(false) == null && inbox.Peek(true) == new StudioMessage("Hi Miles!"), "greetings wait for the host");
    inbox.Delivered(new("Hi Miles!"));
    var normal = ListenerIdea.Prepare(greeting, solo, null, []);
    Check(normal.Genre == "Space Ambient" && !normal.Prompt.Contains("Robin") &&
        !JsonSerializer.Serialize(normal).Contains("Robin"), "greetings stay out of music prompts and song metadata");
    Check(Host.ShortIntro(template, normal, "Mara", true).Contains("Robin"), "listener response survives script fallback");
    solo = solo with { Seconds=0, Compact=false, ExplicitBanter=false, PhoneEnabled=true };
    solo.Save();
    var read = Settings.Load();
    Check(read.Male && !read.Narrator && read.Genres.SequenceEqual(solo.Genres), "settings persisted");
    Check(read.Seconds==0 && !read.Compact && !read.ExplicitBanter && read.PhoneEnabled, "random length, size, phone and banter persisted");
    Paths.Songs = temp.FullName;
    var replay = new Mixer(recordHistory: true);
    replay.Apply(initial);
    var a = new Song(one.Track, one.Pcm, "a.wav");
    var b = new Song(two.Track, two.Pcm, "b.wav");
    var c = new Song(two.Track with { Seed = 3 }, two.Pcm, "c.wav");
    var d = new Song(one.Track with { Seed = 4 }, one.Pcm, "d.wav");
    var originalPcm = Enumerable.Repeat(.234567f, hz * 6).ToArray();
    var clip = new Announcement(1, 2, "Mara", originalPcm.ToArray());
    VoiceArchive.Save(clip);
    replay.Load(a); replay.Load(b); replay.Narrate(clip);
    void Advance(int seconds)
    {
        for (int n = 0; n < seconds; n++) replay.Read(audio, 0, audio.Length);
    }
    Advance(41);
    await replay.FinishWrites();
    var savedClip = VoiceArchive.Read(1, 2);
    Check(savedClip != null && savedClip.Data.SequenceEqual(originalPcm) && savedClip.Cue == 32 * hz,
        "lossless voice, song pair and automatic cue survive playback");
    Check(VoiceArchive.Read(2, 1) == null, "no narration for a reversed or unrelated pair");
    replay.Load(c);
    Advance(40);
    await replay.FinishWrites();
    replay.Load(d);
    var e = new Song(one.Track with { Seed = 5 }, one.Pcm, "e.wav");
    replay.Load(e);
    replay.Narrate(new(4, 5, "Mara", new float[hz * 5]));
    Check(replay.State.Now == c && replay.CanGoBack, "live program has history");
    Check(await replay.Previous((f,t) => b) && await replay.Previous((f,t) => a) && !replay.CanGoBack,
        "two previous jumps reach the first song");
    Check(replay.State.Now == a && replay.State.Next == b && replay.Production.Now == c &&
        replay.Production.Next == d && replay.Production.Second == e && replay.Production.HasSecondBreak &&
        replay.State.HasBreak, "rewind parks both live slots and the second intro");
    Advance(32);
    Check(replay.State.Now == a && replay.State.Speaking == null,"replay waits for the original sample");
    Advance(1);
    Check(replay.State.Now == b && replay.State.Speaking == "Mara", "same announcement at the same transition");
    await replay.FinishWrites();
    Advance(45);
    Check(replay.State.Now == c && replay.State.Next == d && replay.Production.Second == e &&
        replay.Production.HasSecondBreak && !replay.Replaying, "replay rejoins the complete live queue");
    Check(await replay.Previous((f,t) => b) && await replay.Previous((f,t) => a) &&
        replay.State.HasBreak, "a second rewind keeps the same clip");
    replay.Clear();
    await replay.FinishWrites();
    var fresh = new Mixer();
    fresh.Apply(initial with { Male = true });
    fresh.SeedHistory(VoiceArchive.Earlier([(c.FileName, c.Track), ("unused.wav", d.Track),
        (b.FileName, b.Track), (a.FileName, a.Track)], 0));
    fresh.Load(c);
    Check(await fresh.Previous((f, t) => t == b.Track ? b : throw new Exception()) &&
          await fresh.Previous((f, t) => t == a.Track ? a : throw new Exception()) && fresh.State.HasBreak,
          "startup follows the aired order across unused songs and reloads the recorded voice");
    for (int n = 0; n < 33; n++) fresh.Read(audio, 0, audio.Length);
    Check(fresh.State.Speaking == "Mara", "replay uses the recorded speaker even after changing hosts");
    fresh.Clear();
    await fresh.FinishWrites();
}
finally
{
    var clips = Path.Combine(temp.FullName, "Announcements");
    if (Directory.Exists(clips))
    {
        foreach (var file in Directory.GetFiles(clips)) File.Delete(file);
        Directory.Delete(clips, false);
    }
    if (File.Exists(Paths.SettingsFile)) File.Delete(Paths.SettingsFile);
    var inboxPath = Path.Combine(temp.FullName, "inbox.json");
    if (File.Exists(inboxPath)) File.Delete(inboxPath);
    temp.Delete(false);
}
