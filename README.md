# Nightwave

Nightwave is a private Windows radio station. While a track plays, the local music engine writes the next one. An English-speaking host talks over the crossfade. The player keeps each original song as a stereo WAV.

![Nightwave playing a locally generated track](docs/player.png)

[Download Nightwave for Windows x64](https://github.com/Bl4ckh34d/nightwave/releases/latest/download/Nightwave.exe)

## Start listening

1. Put `Nightwave.exe` in a writable folder. The single-file player includes its .NET runtime and two synthetic voice profiles. The AI models and their engines are separate local installations.
2. Click the wrench, then **Local models**. Choose the five paths below. Save the settings.
3. Open **Station**, choose any of the 48 genres and pick a voice. Press **Play**. On an empty station, the first track takes time to render. On later starts Nightwave plays the newest saved song that matches your selection.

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

- The default rotation covers Techno, Electro, Post-rock, Space Ambient, Trance, Goa Trance, Drum & Bass and Dubstep. The station shuffles the selected pool. Leave a single box checked for a dedicated genre.
- Clear **Enable narrator** for music-only transitions. Switch between Mara and Miles for future voice breaks. The default track length is 2:45. Duration and tempo are generation targets.
- The text model suggests a title, scene, mood, instrumentation, style and arrangement. It receives up to five recent ideas to encourage variety. The host draws on both tracks’ production notes. It does not analyze the finished audio.
- A two-deck mixer lowers both tracks during the announcement. If the voice is late, the music crossfades on its own. If a track is late, a passage from the current song repeats with a short crossfade.
- If the text model is unavailable, randomized local prompts and short scripted introductions keep the station working. An unavailable speech engine leaves music playing. ACE is required to generate new tracks.

## Controls

| Key | Action |
| --- | --- |
| Space | Play or pause |
| Home | Restart the current song |
| N | Crossfade to the next song as soon as it is ready |
| M | Mute or restore the player volume |
| Ctrl+, | Open settings |
| Ctrl+O | Open the Songs folder |

The position bar seeks within the current track. **Stop** ends the station and cancels work in progress. Closing the player saves its volume.

## Files and troubleshooting

- Finished music stays in `Songs` next to the executable. Each file contains the original ACE stereo WAV and a small `nwav` metadata chunk with the title, requested genre, tempo, creative notes and seed. Copy the whole file to keep those notes. The folder grows over time. New rendering pauses below 1 GB of free space on the song drive.
- Narration is mixed in memory and cleared after playback. The two short, reusable synthetic voice profiles are part of the app.
- Settings, machine-specific paths and a bounded log live under `%LOCALAPPDATA%\Nightwave`. Use **Local models → Open local settings and logs** for diagnostics.
- If ACE is unavailable, check its service and model installation. Nightwave retries automatically. An interrupted or failed export can leave a session in ACE for recovery.

## Build and test

Use Windows x64 with a .NET SDK that can build WPF for .NET 8. Run `./build.ps1` in PowerShell from the checkout. It runs the offline checks, publishes `Nightwave.exe` at the root and prints the SHA-256 digest. A first build restores NuGet packages.

```powershell
dotnet run --project Tests/Checks.csproj -c Release
dotnet publish Source/Nightwave.csproj -c Release -o .
```

To exercise a live station with configured models and a muted audio device, run `dotnet run --project Tests/Checks.csproj -- --broadcast ./Songs Miles`. Replace `Miles` with `Mara` or `off`. This generates and keeps real music. The test starts with a matching saved track if available, advances near the end and checks that playback continues after the transition.

See [third-party notices](THIRD-PARTY-NOTICES.txt) for the bundled runtime and audio libraries. External engines and model weights remain subject to their respective terms.
