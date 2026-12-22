# Nightwave

Nightwave is a private radio station for Windows. Your PC writes and plays new music, with English commentary from Mara or Miles. Listen at your desk or tune in from a phone over Tailscale.

**By default, songs and announcements stay in memory during playback.** Nightwave prepares up to two tracks ahead and keeps the last ten songs as MP3s in memory. Pausing holds your place. Stopping the station or closing the player clears the queue and playlist. The next session starts with a newly generated track. Older recordings from previous versions are left untouched.

![Nightwave desktop player](docs/player.png)

[Download Nightwave for Windows x64](https://github.com/Bl4ckh34d/nightwave/releases/latest/download/Nightwave.exe)

## First start

1. Run `Nightwave.exe`. If you cloned the repository, double-click **Start Nightwave.cmd** to download the release matching the checkout, verify its SHA-256 digest against GitHub and start the player. You can open the downloaded EXE directly after that.
2. Choose a model folder in **Nightwave setup**. Check available storage and VRAM, then click **Install missing tools**. Allow about 43 GB of free space for a fresh setup. The estimate varies with the GPU and installed tools. Keep the PC online during installation. Cancel and retry in the same folder to reuse completed files and resume supported downloads.
3. Press **Play**. Give the station time to generate the first song. Open the wrench to choose genres, song length, singing and a host. To check existing installations, use **Local models → Run setup**. Select **Use local files** to configure your own engines.

Automatic setup targets Windows x64 with a [supported NVIDIA GPU and working driver](https://github.com/ACE-Music/ACE-Music-V1-Flash/blob/v0.1.2/docs/INSTALL.md). The player includes its .NET runtime. Setup checks for Microsoft Visual C++ and Edge WebView2, installs missing runtimes and prepares Python, PyTorch, CUDA libraries and FFmpeg. Windows may ask for permission. Your GPU driver stays unchanged.

## Music and voices

![Genre pool, song length and host controls](docs/settings.png)

- **Random genre pool** has 2,240 choices including the [MusicBrainz genre list](https://musicbrainz.org/genres). Search for `dnb`, `jazz` or a different style. **Selected only** shows your rotation. **Original eight** restores Techno, Electro, Post-rock, Space Ambient, Trance, Goa Trance, Drum & Bass and Dubstep.
- **Mixed** is the default. Each unprompted track has an even chance of singing. The local language model can write original verses and choruses and suggest a language, voice and delivery. [ACE Music](https://github.com/ACE-Music/ACE-Music-V1-Flash/blob/v0.1.2/docs/PROMPTING.md) renders the performance. **Instrumental only** takes priority over requests for singing.
- **Random 2:00–10:00** chooses a whole number of bars in that range. Fixed lengths round to a bar boundary at the planned tempo and meter. The generated performance can drift from the plan.
- **Enable narrator** and **Explicit banter** control the hosts separately from song vocals. Mara and Miles answer in English and can talk about the genre, instruments and change of pace. They use production notes. The music director sees up to five recent ideas to help vary the songs.

### Side panels

Open **Studio chat** and **Playlist** with the player buttons. Drag the title bar of any of the three windows toward the top, bottom, left or right edge of another. A mint outline marks the target. Release to snap. Try stacking the playlist under chat and moving the pair beside the player.

Drag the player to move the whole group. Pull a side panel away to detach it. A panel attached to that panel travels with it. **Shift-drag** moves just the window you grab and disables snapping for that drag. Use an outer edge or a striped corner to resize a side panel.

- **Windows**. Double-click a side panel's title bar or click its mint button to detach it or return it to its original side. Double-click the player title to switch sizes. The app remembers panel sizes and connections on exit. A floating chat window has its own input with the same name and draft.
- **Desktop browser**. Snapping works inside the player page. Double-click a title bar to reset the layout. The layout also resets when you open or close a panel or resize the browser. Double-click a resize handle to reset a panel's size. The mint button still opens a separate browser window. Use it again to dock the panel. Allow pop-ups if prompted and keep the original tab open for audio.
- **Phone**. Tap either button to open a full-height drawer. Close it to return to the player. Your draft stays in the message box.

![Studio chat and the playlist docked beside the player](docs/panels.png)

### Playlist and downloads

![Song downloads](docs/playlist.png)

Open **Playlist** using the list icon beside the download arrow on either player. **Now playing** follows the song you hear, including the phone buffer. **Up next** lists new tracks in broadcast order. **Recently played** holds the last ten, newest first. The playlist updates as the station plays.

Use **Download current song** to save the live title, or the arrow beside any finished track to save that song. The desktop opens a save dialog. The web player downloads to your device. You get the full 48 kHz stereo MP3 at 320 kbps, including sung vocals, without the host or crossfade. Downloading leaves the station and queue alone. It works with both recording switches off. An MP3 takes about 2.4 MB per minute. **Encoding** means FFmpeg is preparing it.

### Save recordings on this PC

Both recording switches are off by default. Change them separately in **Settings → Station** or the private browser player. **Keep music files** writes new 48 kHz stereo PCM24 songs to `Songs` next to the EXE. **Keep narrator files** saves new 48 kHz mono PCM16 voice breaks in `Songs/Announcements`. Use **Open folder** on the PC to find the files.

The switches apply when each recording finishes. Turning one off preserves existing files. The station never loads an archive into the playback queue. A recording can include a spoken listener name or request. If the folder is unwritable or an export would leave less than 1 GB, playback continues and the PC shows a save error.

### Talk to the studio

Enter an optional **Name** and a message on either player. Press **Enter** or **Send**. Everyone with access to the station, including guests, can read the chat.

- **Read along between songs.** Chat shows the host's name, the incoming title and the spoken script when Mara or Miles introduces a track. The browser waits for the transition to reach the buffered stream. Direct replies stay under the original message while it's still in chat. All other introductions get their own post. Only listener messages go back to the hosts for future comments.
- **Chat with other listeners.** Mara and Miles can pick up a shared joke or conversation when they write a voice break. The host gets up to ten fresh messages at once. Ordinary chat stays out of music generation and leaves the request queue free.
- **Look for a typed reply.** With narration on, an active listener and two upcoming songs ready, Mara or Miles can write back in chat. After considering a conversation the host waits a random 75–120 seconds before considering fresh messages again. The host can pass. Typing uses no speech synthesis and leaves the original messages eligible for spoken replies. A new song slot or a chance to speak interrupts typing.
- **Listen for a reply during a song.** With narration on and both upcoming songs ready, the host can briefly join the conversation. If a slot opens during recording, the player cancels the comment and refills the queue first. The music dips for up to two sentences, then returns smoothly. Each song can have one such comment, with up to 12 seconds of speech. The host waits at least 22 seconds into the song, needs time before the next transition and waits 45 seconds between attempts. The host can pass on routine chatter. Nightwave skips late recordings to protect the next transition. The comment appears with the discussion when it airs. Song downloads stay music-only.
- **Address the host.** Tap **@** to add the current host's name, or type “@Mara, chocolate or vanilla? Tell me why.” Clear requests such as “Play liquid DnB” also go directly to the studio. Use **@** for an unusual theme, a message in another language or a question you want answered individually. For example, “@Miles Bitte Bossa Nova mit rauer Frauenstimme auf Französisch über den letzten Zug nach Paris.”
- **To studio** marks a direct request. The current host handles it, even if the host setting changes later. These messages are also visible to everyone.

A song request can use a genre outside your rotation for the **next new generation**. It leaves your checkboxes alone. Songs already rendering or ready to play stay in order. Greetings and questions wait for a host when narration is off. Sending a message keeps an idle station asleep.

The on-air message below the player grows to five lines. Scroll the text to read longer posts while the sender's name stays visible.

The last 50 posts, including host replies and introductions, survive Stop and restart. Anyone with station access can read this history. Right-click the **Studio chat** title bar on Windows and choose **Clear chat history** to clear it for everyone. The separate inbox keeps up to eight pending requests with up to 240 characters and an optional 32-character name. Clearing the chat leaves those requests in the queue. Restarting does not replay old chat as fresh conversation.

**Listeners can see the original message and name below the player when the reply goes on air.** The phone follows its buffered audio.

### Music visuals

Press **V** or click the spectrum on the desktop. Double-click the visual or press **F11** for full screen. **Esc** returns to the window. On your phone, tap the expand button on the visual.

Choose from **48 presets** under **Settings → Visuals**. Turn **Shuffle** off to keep one scene. With Shuffle enabled, use **− / +** for 15, 30, 60, 120 or 300 seconds, or enable **Change on new song**. Song mode gives each incoming track one preset from a shuffled set. The phone follows its buffered copy, so it switches when the track reaches that listener. Pausing and seeking keep the same effect.

The first 24 use Canvas. The next 24 use WebGL 2 shaders with adaptive resolution. If WebGL 2 is unavailable, the canvas visuals continue. The animation follows tempo, playback position, bass attacks, high-frequency transients and signal level. If reduced motion is enabled on the device, the player keeps the image still.

![The original 24 Nightwave effects reacting to music](docs/visuals.jpg)

![The 24 additional WebGL effects from Quicksilver to Lotus Engine](docs/shaders.jpg)

## Listen on Android

1. Connect the PC and phone to the same Tailscale network. Open the wrench on the PC, choose **Phone → Enable phone player** and save. Test the [local player](http://127.0.0.1:17864/) on the PC. Nightwave listens only on loopback.
2. Check `tailscale serve status` first. If HTTPS port 8443 is free, set up [Tailscale Serve](https://tailscale.com/docs/reference/tailscale-cli/serve) on the PC.

   ```powershell
   tailscale serve --bg --https=8443 http://127.0.0.1:17864
   ```

3. Keep the PC awake and Nightwave open. Copy the link from **Settings → Phone**, open it on your phone and tap **Play**. Bookmark the page or add it to your home screen. Reload the page after updating the PC player.

The phone hears the same mix through a six-second buffer. Up to four listeners can connect at 192 kbps stereo MP3 per stream. The timer runs locally between station updates every two seconds. The spectrum and visuals use the existing audio stream.

Anyone who can reach that private address can listen, send messages, skip tracks and change shared station settings. There is no extra login. Volume and pause are local to each listener. Starting from the phone can leave the PC speakers quiet. Close desktop settings before editing from the phone. To disconnect, clear **Enable phone player**. To remove the route above, run `tailscale serve --https=8443 off`.

### Invite friends outside Tailscale

Use the separate guest port. Keep the player on **17864** private. Anyone with the full invitation URL can listen, read the shared chat, download completed songs in the live playlist and send requests, including names that can be heard and displayed on air. The guest player has no access to saved folders or separate voice recordings. Guests have local Play and Pause. Skip and settings are disabled, and the guest service has no routes for station control.

1. Enable the phone player. Review `tailscale serve status` and make sure port 10000 is free. Set up [Tailscale Funnel](https://tailscale.com/docs/features/tailscale-funnel) for **17865**. Follow the one-time account approval if prompted.

   ```powershell
   tailscale funnel --bg --https=10000 http://127.0.0.1:17865
   ```

2. On the PC, reopen **Settings → Phone** and check **Allow guests via Tailscale Funnel**. Choose **Copy invite** beside **Funnel guest link**, save settings and share the entire link privately. A guest needs a browser. The bare hostname does not open the station.
3. **New link** followed by **Save settings** revokes the old invitation. Clear the guest checkbox and save to stop guest access. To remove this Funnel route, run `tailscale funnel --https=10000 off`.

Guests can chat even when the eight-slot studio queue is full. The guest link accepts up to eight ordinary chat messages in five seconds and one direct studio request every five seconds. The four streams are shared between guests and private listeners. While sharing, use **Pause station** on the private web player or Pause on the PC to hold the station for everyone. Audio already buffered may still play briefly. The private web player's regular Play and Pause buttons only affect that device.

## Playback and shortcuts

| Key | Action |
| --- | --- |
| Space | Play or pause |
| Home | Restart the current song |
| N | Crossfade to the next song when ready |
| C | Show or hide studio chat |
| L | Show or hide the playlist |
| Ctrl+S | Download the current song |
| V | Open or close the desktop visualizer |
| M | Mute or restore the PC volume |
| Ctrl+D | Switch between compact and full size, also available by double-clicking the title bar |
| Enter in Name | Move to the message field |
| Enter or Esc in the message field | Send or return to playback shortcuts |
| Ctrl+, | Open settings |

The position bar seeks within the current track for everyone. **Next** is available on both players. The playlist lets you download recent songs without rewinding the broadcast. **Stop** ends all streams and cancels production. Closing the player saves its volume and size.

The listener count covers active web audio connections and one audible PC player. Private listeners and guests see the same total. Multiple devices count separately. Chat, playlists, downloads and inactive tabs without audio add no listeners.

If a stream drops, leave the player page open. The browser automatically tunes back in when the station returns. Pause cancels retries. Desktop Stop keeps automatic listeners waiting until the station starts again. If the browser blocks autoplay, tap Play once.

- **Rendering** shows progress on the first song. The title and tempo can appear while ACE is still producing the audio. Desktop Play restores the last nonzero player volume if muted. Phone playback leaves the PC volume alone.

- **1 ready** means the next track is waiting. **2 ready** means production is idle until a slot opens. When everyone pauses, work already in progress may finish. Production resumes as listeners return and slots open.
- The mixer lowers the music during announcements. Late speech gives way to a music-only crossfade. If a track is late, a section of the current song loops with a short crossfade.
- If the text model is unavailable, the station uses local prompts and scripted intros. If speech fails, the music continues. New songs require ACE.

## Local engines and storage

| Component | Setup configuration |
| --- | --- |
| Music | [ACE Music V1 Flash](https://github.com/ACE-Music/ACE-Music-V1-Flash) v0.1.2 with its own environment and GPU-specific weights. Nightwave starts the service or reuses it on `127.0.0.1:23765`. |
| Text | [llama.cpp](https://github.com/ggml-org/llama.cpp) b11680 with the `llama.exe serve` command and [Gemma 4 E4B Instruct Q4_K_M](https://huggingface.co/unsloth/gemma-4-E4B-it-GGUF). |
| Speech | [VoxCPM2](https://huggingface.co/openbmb/VoxCPM2), VoxCPM 2.0.3, Python 3.12 and PyTorch 2.10 CPU. The two synthetic voice profiles are embedded in the player. |
| Streaming | [FFmpeg](https://ffmpeg.org/download.html) with `libmp3lame`. Setup reuses an installation on PATH or downloads the Windows tools. |

Nightwave uses CUDA for Gemma when the configured llama.cpp includes `ggml-cuda.dll` and NVIDIA reports enough free memory. It fits as many layers as possible while leaving headroom. The text worker exits before ACE starts rendering. Voice synthesis runs on the CPU alongside the music. If GPU loading fails, Nightwave retries on the CPU. The automatic installer supplies a CPU build of llama.cpp. To enable acceleration on a fresh installation, select the CUDA build's `llama.exe` with its runtime libraries under **Settings → Local models**.

Model generation runs locally. The installer checks the size and SHA-256 of its direct downloads. ACE and the Python package managers handle their own dependencies. Keep the engine folder in place after setup.

Settings, the guest link key, engine paths, chat history (`chat.json`), pending messages (`inbox.json`) and a bounded log live under `%LOCALAPPDATA%\Nightwave`. Open **Local models → Open local settings and logs** for diagnostics. Nightwave requests cleanup of its own temporary ACE sessions. If the service is interrupted, a session can remain in ACE. The shared ACE service may keep running after the player closes.

## Build and test

On Windows x64, install the .NET 8 SDK and run `./build.ps1` from the checkout. It runs the offline checks, publishes the self-contained player, copies `Nightwave.exe` to the project root and prints its SHA-256. The first build restores NuGet packages.

```powershell
dotnet run --project Tests/Checks.csproj -c Release
python -B Tests/voice_levels.py
python -B Tests/phone_spectrum.py
python -B Tests/playlist.py
```

The optional audio test needs NumPy. The browser tests use FFmpeg, Python Playwright and Chromium. The playlist test also uses FFprobe. It runs two temporary loopback players with synthetic audio, checks chat, pop-outs, resizing, reconnects and MP3 downloads. The following optional checks use installed engines. The text check compares CPU and CUDA with the same short prompt and requires a CUDA build. The last two checks generate real music.

```powershell
dotnet run --project Tests/Checks.csproj -- --setup-check
dotnet run --project Tests/Checks.csproj -- --text-check
dotnet run --project Tests/Checks.csproj -- --room-check
dotnet run --project Tests/Checks.csproj -- --typing-check
dotnet run --project Tests/Checks.csproj -- --comment-check
dotnet run --project Tests/Checks.csproj -- --listener Mara "Play liquid DnB about a comet" Alex
dotnet run --project Tests/Checks.csproj -- --compare-hosts "C:\Models\candidate.gguf"
dotnet run --project Tests/Checks.csproj -- --vocal-check
dotnet run --project Tests/Checks.csproj -- --broadcast Miles
```

See [third-party notices](THIRD-PARTY-NOTICES.txt) for the bundled runtime and libraries. External programs and model weights are subject to their respective terms.
