using Nightwave;
using NAudio.Wave;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

internal static class CheckRetention
{
    internal static async Task Run(string temp, Action<bool,string> check)
    {
        var songs = Directory.CreateDirectory(Path.Combine(temp,"Example recordings"));
        var voices = Path.Combine(songs.FullName,"Announcements");
        var oldSongs = Paths.Songs;
        var oldData = Paths.Data;
        var stations = new List<Radio>();
        Radio Start(Settings settings)
        {
            var station = new Radio(settings);
            stations.Add(station);
            station.OpenArchive();
            return station;
        }
        try
        {
            Paths.Songs = Paths.Data = songs.FullName;
            File.WriteAllText(Paths.SettingsFile,"""{"KeepMusic":true,"KeepNarrator":true,"Volume":51}""");
            var all = Settings.Load();
            check(all is { MusicFiles: Retention.All, NarratorFiles: Retention.All, Volume: 51 },
                "legacy keep switches migrate to All");
            var flag = Path.Combine(Paths.Data,"last-100.once");
            File.WriteAllText(flag,Paths.Songs);
            Settings.ApplyPendingRetention();
            var limited = Settings.Load();
            check(!File.Exists(flag) && limited is {MusicFiles: Retention.Limited, NarratorFiles: Retention.Limited, Volume:51},
                "upgrade selects 100 songs and ten voice breaks without resetting volume");
            if (PhoneServer.FindEncoder(Paths.Models.Ffmpeg) == null)
            {
                Console.WriteLine("SKIP recording checks require FFmpeg");
                return;
            }

            var unrelated = Path.Combine(songs.FullName,"20181222-010203-123 - My file - 23.wav");
            File.WriteAllText(unrelated,"Unrelated");
            var manual = Path.Combine(songs.FullName,"download.mp3");
            File.WriteAllText(manual,"Saved by listener");
            var falseMatch = Path.Combine(songs.FullName,"20191222-010203-123 - Private - 23.mp3");
            File.WriteAllText(falseMatch,"ID3 unrelated music");
            using var audio = new MemoryStream();
            using (var writer = new WaveFileWriter(audio,new WaveFormat(48000,24,2)))
                writer.WriteSamples(new float[96000],0,96000);
            byte[] wave = audio.ToArray();
            var tune = new Tune("Pale light","Trance",140,"","Warm pads and a broken beat",201);
            var song = new Song(tune,new float[96000],"");
            var silent = Start(new Settings());
            await silent.SaveMusic(song,wave);
            await silent.SaveVoice(tune,new float[4800],"Miles");
            check(!Directory.Exists(voices) && songs.GetFiles("*.wav").Length==1 && songs.GetFiles("*.mp3").Length==2, "None writes no audio");
            var saved = Start(all);
            await saved.SaveMusic(song,wave);
            await saved.SaveVoice(tune,new float[4800],"Miles");
            string file = Directory.GetFiles(songs.FullName,"*Pale light*.mp3").Single();
            string voice = Directory.GetFiles(voices,"*Miles*.mp3").Single();
            check(Directory.GetFiles(songs.FullName,"*.wav").Length==1 && Directory.GetFiles(voices,"*.wav").Length==0 &&
                song.Download.Audio!.SequenceEqual(File.ReadAllBytes(file)), "music and narrator write only MP3, live and saved music share identical bytes");
            static Mp3Frame FirstFrame(string file)
            {
                using var stream = File.OpenRead(file);
                var header = new byte[10];
                stream.ReadExactly(header);
                stream.Position = 10 + (header[6]<<21) + (header[7]<<14) + (header[8]<<7) + header[9];
                return Mp3Frame.LoadFromStream(stream)!;
            }
            var musicFrame = FirstFrame(file);
            var voiceFrame = FirstFrame(voice);
            check(musicFrame.SampleRate==48000 && musicFrame.ChannelMode!=ChannelMode.Mono && musicFrame.BitRate==320000 &&
                voiceFrame.SampleRate==48000 && voiceFrame.ChannelMode==ChannelMode.Mono && voiceFrame.BitRate==128000,
                "retained MP3s are 48 kHz stereo at 320 kbps and 48 kHz mono at 128 kbps");

            // Simulate a long overnight session with short, genuine MP3 frames.
            for (int i=0;i<103;i++)
            {
                string stem = $"20220101-000000-{i:000} - ";
                File.Copy(file,Path.Combine(songs.FullName,stem + "Pale light - 201.mp3"));
                if (i<12) File.Copy(voice,Path.Combine(voices,stem + "Miles - Pale light - 201.mp3"));
            }
            string legacy = Path.Combine(songs.FullName,"20251010-010203-100 - Old song - 10.wav");
            string oldVoice = Path.Combine(voices,"20251010-010204-200 - Mara - Old song - 10.wav");
            // 1.11 added a private RIFF chunk after the samples. Earlier
            // recordings have no chunk, as in the collision fixture below.
            using (var stream = File.Create(legacy))
            using (var writer = new BinaryWriter(stream))
            {
                var meta = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
                    {Title="Old song", Genre="Goa Trance", Bpm=144, Prompt="Spiralling leads"});
                writer.Write(wave);
                writer.Write("nwpl"u8);
                writer.Write(meta.Length);
                writer.Write(meta);
                if (meta.Length%2==1) writer.Write((byte)0);
                stream.Position=4;
                writer.Write((int)stream.Length-8);
            }
            using (var wavVoice = new WaveFileWriter(oldVoice,new WaveFormat(48000,16,1)))
                wavVoice.WriteSamples(new float[4800],0,4800);
            var reloaded = Start(all);
            await reloaded.Migration;
            check(reloaded.Playlist().Length==105 && !File.Exists(legacy) && !File.Exists(oldVoice) &&
                File.Exists(Path.ChangeExtension(legacy,"mp3")) && File.Exists(Path.ChangeExtension(oldVoice,"mp3")),
                "All converts legacy WAVs to verified MP3 without losing older songs");
            check(reloaded.Playlist().Any(r=>r.Title=="Old song" && r.Bpm==144 && r.Prompt=="Spiralling leads" &&
                r.Genre=="Goa Trance"), "the 1.11 music prompt and tempo survive MP3 conversion");
            string collision = Path.Combine(songs.FullName,"20251010-010203-101 - Protected - 10.wav");
            string occupied = Path.ChangeExtension(collision,"mp3");
            File.WriteAllBytes(collision,wave);
            File.WriteAllText(occupied,"Keep this");
            var guarded = Start(all);
            await guarded.Migration;
            check(File.ReadAllBytes(collision).SequenceEqual(wave) && File.ReadAllText(occupied)=="Keep this" &&
                !Directory.GetFiles(songs.FullName,"*.part").Any(),"failed conversion preserves both files and leaves no partial download");
            File.Delete(occupied);
            File.Delete(collision);

            string invite = PhoneServer.NewInvite();
            limited = limited with {PhoneEnabled=true,GuestKey=invite};
            var next = Start(limited);
            await next.Migration;
            var rows = next.Playlist();
            check(rows.Length==100 && rows[0].Title=="Pale light" && rows[1].Title=="Old song" &&
                rows[0].Prompt==tune.Prompt && rows[0].Bpm==140 && Directory.GetFiles(voices,"*.mp3").Length==10 &&
                File.Exists(Path.Combine(songs.FullName,"20220101-000000-005 - Pale light - 201.mp3")) &&
                !File.Exists(Path.Combine(songs.FullName,"20220101-000000-004 - Pale light - 201.mp3")),
                "restart keeps the latest 100 songs and ten voice breaks, with music prompts");
            var retired = rows[^1].Id!.Value;
            var server = new PhoneServer(next, () => Task.FromResult(false), _ => Task.FromResult(409));
            await using var guest = await server.StartWeb(0,invite);
            await using var owner = await server.StartWeb(0,null);
            using var client = new HttpClient();
            var guestUrl = guest.Urls.Single() + "/listen/" + invite;
            var ownerUrl = owner.Urls.Single();
            var guestList = await client.GetFromJsonAsync<JsonNode>(guestUrl+"/state?playlist=1");
            var privateList = await client.GetFromJsonAsync<JsonNode>(ownerUrl+"/state?playlist=1");
            check(guestList!["playlist"]!.AsArray().Count == 100 &&
                JsonNode.DeepEquals(guestList["playlist"],privateList!["playlist"]) &&
                !guestList.ToJsonString().Contains("Example recordings"), "private and guest playlists expose the same 100 songs without paths");
            var old = await client.GetByteArrayAsync(guestUrl+"/download/"+retired);
            check(old.SequenceEqual(File.ReadAllBytes(file)) && !next.Running, "guest downloads exact archived bytes without playback or transcoding");

            var last = new Song(new Tune("Fresh","Jazz",120,"","piano",23),new float[96000],"");
            await next.SaveMusic(last,wave);
            next.Bus.Load(last);
            await next.SaveVoice(last.Track,new float[4800],"Miles");
            check(next.Playlist().Length == 100 && next.Playlist().Count(r=>r.Id == last.Download.Id)==1 &&
                await next.Download(retired,default)==null && Directory.GetFiles(voices,"*.mp3").Length==10,
                "one new recording rotates the proper file out of both archives");
            check((int)(await client.GetAsync(guestUrl+"/download/"+retired)).StatusCode == 404 &&
                (int)(await client.GetAsync(ownerUrl+"/download/"+retired)).StatusCode == 404,
                "both players reject a retired song URL immediately");
            next.Update(limited with { NarratorFiles=Retention.None });
            check(Directory.GetFiles(voices,"*.mp3").Length==0 && next.Playlist().Length==100,
                "narration cleanup leaves songs available");
            next.Update(limited with { MusicFiles=Retention.None, NarratorFiles=Retention.None });
            check(next.Playlist() is [{Status:"Off"}] && Directory.GetFiles(songs.FullName,"*.mp3").Length==2 &&
                File.ReadAllText(unrelated)=="Unrelated" && File.Exists(manual) && File.Exists(falseMatch),
                "None removes only recognized Nightwave files and disables current downloads");
            silent.Update(all);
            check(silent.Playlist().Length==0, "unrelated files stay private when enabling All");
        }
        finally
        {
            foreach (var station in stations) await station.CloseArchive();
            Paths.Songs = oldSongs;
            Paths.Data = oldData;
            if (Directory.Exists(voices))
            {
                foreach (var file in Directory.GetFiles(voices)) File.Delete(file);
                Directory.Delete(voices);
            }
            foreach (var file in songs.GetFiles()) file.Delete();
            songs.Delete(false);
        }
    }
}
