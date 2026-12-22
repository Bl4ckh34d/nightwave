# Nightwave

Nightwave is a private Windows radio station. While you listen, the local music engine prepares up to two tracks ahead. An English-speaking host talks over the crossfade. The player keeps the music as stereo WAVs. Listen on the PC or open the optional phone player over Tailscale.

![Compact Nightwave player with name and message fields](docs/player.png)

[Download Nightwave for Windows x64](https://github.com/Bl4ckh34d/nightwave/releases/latest/download/Nightwave.exe)

## Start listening

1. Put `Nightwave.exe` in a writable folder. The single-file player includes its .NET runtime and two synthetic voice profiles. The AI models and their engines are separate local installations.
2. Click the wrench, then **Local models**. Choose the five paths below. Save the settings.
3. Open **Station**, choose from 2,240 genres and pick a voice. Press **Play**. On an empty station, the first track takes time to render. On later starts Nightwave plays the newest saved song that matches your selection.

### Listen on Android

The browser receives the same stereo mix, host and crossfades as the PC. A six-second buffer absorbs brief network interruptions. Playback and track information on the phone follow the desktop with that delay. On a cold start, allow about six seconds for the first audio. The phone needs no model files.

1. Install [FFmpeg](https://ffmpeg.org/download.html) with the `libmp3lame` encoder on the PC. Make sure `ffmpeg.exe` is on PATH before starting Nightwave. Connect the PC and phone to the same Tailscale network.
2. Open the wrench, select **Phone → Enable phone player** and save. The player listens only on `127.0.0.1:17864`. You can test it at [the local player](http://127.0.0.1:17864/).
3. Use [Tailscale Serve](https://tailscale.com/docs/reference/tailscale-cli/serve) for private HTTPS. Check `tailscale serve status` first. If HTTPS port 8443 is free, run this once on the PC.

   ```powershell
   tailscale serve --bg --https=8443 http://127.0.0.1:17864
   ```

4. Keep the PC awake and Nightwave open. In **Settings → Phone**, copy the link. Open it in your Android browser and tap **Play**. Bookmark it or add it to the home screen. Anyone with access to that Tailscale address can listen, change tracks and edit the station. There is no additional app login.

The phone wrench opens the same genre pool, length and narrator settings. Changes apply to the station for everyone. Close the settings window on the desktop before saving from a phone. If someone else has edited the station, reload the latest selection first. Model locations, the server switch and desktop volume stay on the PC.

Opening the page shows the station without starting playback. **Play** joins the station at its current position. Phone volume is independent. If the desktop is paused or stopped, starting the stream leaves the PC speakers quiet. The browser offers media controls on supported devices. Up to four streams can run at once, each using a temporary 192 kbps stereo MP3 encoder.

Uncheck **Enable phone player** to close the local listener. To remove only the route created above, run `tailscale serve --https=8443 off`.

### Send a request or talk to the host

Enter an optional **Name** below the player on the PC or phone. Mara or Miles will address you by that name on air. It stays in that window for your next message. Clear it to send without a name. The name can have up to 32 characters.

Type your message in English or German. Press **Enter** or **Send**. Try “Play drum and bass about a frozen space station” or “Hi Miles, greetings from Berlin! Which instrument would you take to a desert island?”

Mara and Miles answer in English before introducing the next track. They have different tastes, improvise stories about their fictional lives and can tease you back. Give them a choice or ask several related questions in one message. Each note stands on its own. The length varies with the conversation. A one-minute audio limit guards against runaway speech synthesis.

Nightwave keeps up to eight messages of 240 characters each in the station inbox. Sending a message does not start playback. The next new generation uses one message. Songs already queued or rendering stay in place.

- A music request can override the rotation once. The local text model picks a genre, translates the theme into an English instrumental prompt and writes a personal response.
- A greeting or question goes to the host. The random music selection is unchanged. Pure studio messages wait when narration is off. With narration enabled, a message can include both a request and a greeting.
- Pending names and messages stay on the PC in `%LOCALAPPDATA%\Nightwave\inbox.json`. Other listeners see only the pending count. Replies, including spoken names, are audible to everyone listening and remain in the announcement archive. Nightwave excludes the name field and original message from song metadata.

### Local engines

| Setting | Tested configuration |
| --- | --- |
| ACE Music executable | [ACE Music V1 Flash](https://github.com/ACE-Music/ACE-Music-V1-Flash) v0.1.2, `acemusic.exe`, with the runtime and model weights already installed. Nightwave reuses the service on `127.0.0.1:23765` or asks the CLI to start it. |
| llama.cpp executable | [llama.cpp](https://github.com/ggml-org/llama.cpp) unified `llama.exe` with the `serve` subcommand and its companion libraries. |
| Text model | Gemma 4 E4B Instruct, a local `Q4_K_M.gguf` file with its chat template. |
| Python executable | A 64-bit Python environment with [VoxCPM](https://github.com/OpenBMB/VoxCPM) 2.0.3, NumPy and PyTorch. Tested with Python 3.12 and PyTorch 2.10 CPU. |
| VoxCPM2 model folder | A local [VoxCPM2](https://huggingface.co/openbmb/VoxCPM2) snapshot with `model.safetensors`, `audiovae.pth`, configuration and tokenizer files. |

Check that `acemusic ps --json` can reach the installed service. The player can start ACE from its executable if the service is offline. Nightwave leaves the shared service available after exiting. The short-lived text and speech workers run on the CPU so the music engine can use the GPU. The app makes local requests over loopback. No cloud account or API key is needed.

## Program the station

![Genre pool and host controls](docs/settings.png)

The offline catalogue combines the original 96 presets with 2,232 names from the [MusicBrainz genre list](https://musicbrainz.org/genres). Overlapping names and aliases share a checkbox, giving you 2,240 choices. Updating keeps your saved selection.

- Search across all pages on either player. Try **dnb** or **jazz**. **Add results** and **Clear results** affect all matching pages and leave other selections alone. **Selected only** shows your current rotation. **Original eight** resets it.
- Each new style gives the music engine a starting tempo and sound. The local text model can refine the tempo and instrumentation. Tracks are instrumental, so results vary for obscure styles and genres defined by vocals.
- The default rotation covers Techno, Electro, Post-rock, Space Ambient, Trance, Goa Trance, Drum & Bass and Dubstep. The station shuffles the selected pool. Leave a single box checked for a dedicated genre.
- Clear **Enable narrator** for music-only transitions. Both Mara and Miles use **Explicit banter** by default. Turn it off for clean scripts.
- Pick a length or choose **Random 2:00–10:00**. At the selected tempo, Nightwave picks a whole number of bars in that range. Fixed lengths round to the nearest allowed bar. The default target is 2:45. Automatic fades and WAV endings use the planned tempo and meter. The model can drift from that grid.
- The text model suggests a title, scene, mood, instrumentation, style and arrangement. It receives up to five recent ideas to encourage variety. The host draws on both tracks’ production notes. It does not analyze the finished audio.
- A two-deck mixer lowers both tracks during the announcement. If the voice is late, the music crossfades on its own. If a track is late, a passage from the current song repeats with a short crossfade.
- While someone is listening, Nightwave fills two upcoming slots, one at a time. Each intro belongs to the transition between its two tracks. **1 ready** means the next song is waiting. **2nd 45%** shows progress on the second track. **2 ready** means production is idle until the next transition. On an empty station the buffer takes time to fill.
- Pause the phone and pause or mute the desktop to hold your place. Nightwave can finish the current production, then sleeps until someone listens again. Changes to the rotation or host may replace upcoming material.
- If the text model is unavailable, randomized local prompts and short scripted introductions keep the station working. An unavailable speech engine leaves music playing. ACE is required to generate new tracks.

## Controls

| Key | Action |
| --- | --- |
| Space | Play or pause |
| Home | Restart the current song |
| P | Go back one saved song. Repeat to step further back |
| N | Crossfade to the next song as soon as it is ready |
| M | Mute or restore the player volume |
| Ctrl+D | Switch between compact and full size, also available by double-clicking the title bar |
| Enter in Name | Move to the message field |
| Enter / Esc in the message field | Send the message / return to playback shortcuts |
| Ctrl+, | Open settings |
| Ctrl+O | Open the Songs folder |

The position bar seeks within the current track for everyone. **Previous** and **Next** work on both players. The phone hears changes after its buffered audio. Previous loads the earlier song, then plays forward through the saved transitions until the live queue resumes. Both upcoming slots stay in place during replay. **Stop** ends all streams and cancels work in progress. Closing the player saves its volume and size.

## Files and troubleshooting

- Finished music stays in `Songs` next to the executable. Each 48 kHz stereo WAV includes a small `nwav` metadata chunk with the title, requested genre, tempo, creative notes and seed. Copy the whole file to keep those notes. The folder grows over time. New rendering pauses below 1 GB of free space on the song drive.
- Nightwave tapers the last half beat to avoid clicks. If ACE finishes slightly early, the player can repeat a few complete bars inside the song to retain its outro. Much earlier endings can shorten a track. Existing WAVs remain unchanged.
- `Songs/Announcements` holds the processed 48 kHz mono voice recordings and small JSON files linking the two songs and the automatic transition frame. Keep the whole folder with the songs. Replay uses the recorded host even if a different host is selected now. Turning off narration silences saved breaks. Clean mode skips old explicit breaks. A manual skip leaves the full track available for later listening.
- Earlier releases saved only music. Songs without a matching recording crossfade without speech. With the phone player enabled, roughly six seconds of stereo stay in RAM, including across pauses. The two reusable synthetic voice profiles are bundled.
- Settings, machine-specific paths and a bounded log live under `%LOCALAPPDATA%\Nightwave`. Use **Local models → Open local settings and logs** for diagnostics.
- If ACE is unavailable, check its service and model installation. Nightwave retries automatically. An interrupted or failed export can leave a session in ACE for recovery.

## Build and test

Use Windows x64 with a .NET SDK that can build WPF for .NET 8. Run `./build.ps1` in PowerShell from the checkout. It runs the offline checks, publishes `Nightwave.exe` at the root and prints the SHA-256 digest. A first build restores NuGet packages.

```powershell
dotnet run --project Tests/Checks.csproj -c Release
python -B Tests/voice_levels.py
dotnet publish Source/Nightwave.csproj -c Release -o .
```

The optional Python audio test uses NumPy. It checks voice level, peak margin and noise attenuation without loading a model.

To check request interpretation, song direction and the host reply with the local LLM, run `dotnet run --project Tests/Checks.csproj -- --listener Mara "Hi Mara, play liquid DnB about a comet" "Alex"`. The final name is optional. This test stops before audio generation and leaves the on-air queue alone.

To exercise a live station with configured models and a muted audio device, run `dotnet run --project Tests/Checks.csproj -- --broadcast ./Songs Miles`. Replace `Miles` with `Mara` or `off`. This generates and keeps real music. The test starts with a matching saved track if available, advances near the end and checks that playback continues after the transition.

See [third-party notices](THIRD-PARTY-NOTICES.txt) for the bundled runtime and audio libraries. External engines and model weights remain subject to their respective terms.
