using System.IO.Compression;
using System.Security.Cryptography;

namespace Nightwave;

// Model weights and third-party programs are acquired only after an explicit
// choice in the setup window. These are versioned, upstream Windows x64 files.
internal record Download(string Name, string Url, long Size, string Hash);
internal static partial class Install
{
    const string Releases = "https://github.com/";
    const string VoxUrl = "https://huggingface.co/openbmb/VoxCPM2/resolve/7936080b41163874f38610f46f438e2c0757f9fd/";
    internal static readonly Download VcRuntime = new("VC_redist.x64-14.52.37029.exe",
        "https://download.visualstudio.microsoft.com/download/pr/78d061c5-9ef3-42ab-98ed-3309d1095dc4/9C02C9ED120F671B900E6B9471D890E3B2414117A7E53F4AE2E855466FA2B7C9/VC_redist.x64.exe",18863624,
        "9C02C9ED120F671B900E6B9471D890E3B2414117A7E53F4AE2E855466FA2B7C9");
    internal static readonly Download WebRuntime = new("WebView2-159.0.4402.72.exe",
        "https://msedge.sf.dl.delivery.mp.microsoft.com/filestreamingservice/files/d12b912b-206f-4527-a4ae-0133f69b69e6/MicrosoftEdgeWebView2RuntimeInstallerX64.exe",295136992,
        "6CC7C2C8B4B220AAC1D593AA80B1BEC425933CFC5C57F2A0156409FC13580E01");
    internal static readonly Download Ace = new("acemusic-0.4.1.zip",
        Releases+"ACE-Music/ACE-Music-V1-Flash/releases/download/v0.4.1/acemusic-windows-amd64.zip", 7249325,
        "3b6863b9007d60530636a2204b929ea6eccc04e0d21c31d02df9c6d6369b5a5f");
    internal static readonly Download Llama = new("llama-b11680.zip",
        Releases+"ggml-org/llama.cpp/releases/download/b11680/llama-b11680-bin-win-cpu-x64.zip",19565135,
        "fc9b053c9ba43a166bf193d4965a58f15ea10cb679aa18fd45f9089976dcf281");
    internal static readonly Download Uv = new("uv-0.13.12.zip",
        Releases+"astral-sh/uv/releases/download/0.13.12/uv-x86_64-pc-windows-msvc.zip",15723714,
        "12c4aa5774d2924cbc8b9b7a6b351951f9dfc5d7f11995742ed558434114bd1d");
    internal static readonly Download Ffmpeg = new("ffmpeg-9.1.zip",
        Releases+"GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip",119467219,
        "b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd");
    internal static readonly Download Gemma = new("gemma-4-E4B-it-Q4_K_M.gguf",
        "https://huggingface.co/unsloth/gemma-4-E4B-it-GGUF/resolve/bfc15c382204943c3a8fff0c750b94ae2364d7a3/gemma-4-E4B-it-Q4_K_M.gguf",
        4977171584,"85a896a047553e842f25297ee5b031d64ff30147d9c4af17b1e4b394cd1fab87");
    static Download Voice(string name, long size, string hash) => new(name,VoxUrl+name,size,hash);
    internal static readonly Download[] VoxFiles =
    [
        Voice("config.json",4336,"405F0DCD92F7FEBA6011ED4EAC5C8D4F74CBA9712F07FD5CFA3063BBDD95402C"),
        Voice("special_tokens_map.json",1632,"068594063E37662C02B21ACF42EBB334EF6A74FB810E68A2368F88F08351DE76"),
        Voice("tokenization_voxcpm2.py",2895,"84489EA32B6EE0CAE22ED5480CACB6DF85C46624C3119BE9A2021C3649A12729"),
        Voice("tokenizer_config.json",5059,"E78A3EBB48A0B9437EFD1823B6B726C823DA89E49DD8BCC90C02419D9BAA772B"),
        Voice("tokenizer.json",3676772,"F8984687E4A92A3503D521396D454B7D68E9FDAAB2A0288EB3536C7C1AA4BC20"),
        Voice("audiovae.pth",376951122,"94b5d51e107e0507d4acc976cfdadb64edd6fd06d1f751dadbf2fd1594274bf1"),
        Voice("model.safetensors",4580080592,"f7f964cfa9da23653baec6e6f7750719977ad944ed9f95fe52fe3a620506891d")
    ];
    public static string DefaultFolder => Path.Combine(Paths.Data, "Engines");
    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(3) };

    internal static bool HasVoice(string folder) => !string.IsNullOrEmpty(folder) &&
        VoxFiles.All(f => File.Exists(Path.Combine(folder, f.Name)));
    public static bool Ready(Models m) => File.Exists(m.Gemma) && File.Exists(m.Llama)
        && File.Exists(m.Vox) && HasVoice(m.VoiceModel) && File.Exists(m.Ace) &&
        (string.IsNullOrEmpty(m.AceRoot) || HasMusic(m.AceRoot));
    static bool HasMusic(string root)
    {
        if (string.IsNullOrEmpty(root)) return false;
        string models = Path.Combine(root, "ace-models");
        return File.Exists(Path.Combine(models,"dit","weights.safetensors")) &&
            File.Exists(Path.Combine(models,"decoder","weights.safetensors")) &&
            new[] { "lm", "lm-int4", "lm-int8", "lm-fp8", "lm-mxfp8" }.Any(
                dir => File.Exists(Path.Combine(models,dir,"model.safetensors")));
    }

    public static string Root(string folder)
    {
        if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\") || folder.Contains(';'))
            throw new IOException("Choose a folder on a local drive.");
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (path.Length > 140) throw new IOException("Choose a shorter path so Python packages fit.");
        if (Path.GetPathRoot(path) == path) throw new IOException("Choose a subfolder, not a drive root.");
        return path;
    }
    public static double FreeGiB(string root) => new DriveInfo(Path.GetPathRoot(Root(root))!).AvailableFreeSpace / 1073741824d;
    public static int SpaceEstimate(Models current) =>
        (Ready(current) || HasMusic(current.AceRoot) ? 0 : 26) + (File.Exists(current.Gemma) ? 0 : 5) +
        (HasVoice(current.VoiceModel) ? 0 : 5) + (File.Exists(current.Vox) ? 0 : 6) + 1 +
        (current.SophonEnabled && Sophon.Find(current)==null ? 11 : 0);

    internal static async Task<bool> Verified(string path, Download file, CancellationToken ct)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != file.Size) return false;
        await using var input = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,131072,true);
        return Convert.ToHexString(await SHA256.HashDataAsync(input,ct)).Equals(file.Hash,StringComparison.OrdinalIgnoreCase);
    }

    // A cancelled transfer can continue at the next launch. Never treat a
    // partial file or an HTML login page as an executable or model.
    internal static async Task<string> Fetch(HttpClient http, Download file, string folder, IProgress<string> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder,file.Name);
        string partial = path+".nightwave-part";
        if (File.Exists(path))
        {
            progress.Report("Checking " + file.Name);
            if (await Verified(path,file,ct)) return path;
            throw new IOException($"A different {file.Name} is already here. Choose another folder.");
        }
        long offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        if (offset > file.Size) throw new IOException("The partial download is too large. Choose a new folder.");
        if (offset < file.Size)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,file.Url);
            request.Headers.UserAgent.ParseAdd("Nightwave/1.5");
            if (offset > 0) request.Headers.Range = new(offset,null);
            using var response = await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
                throw new IOException("An HTTPS download was expected.");
            if (response.StatusCode == System.Net.HttpStatusCode.PartialContent)
            {
                if (response.Content.Headers.ContentRange?.From != offset)
                    throw new IOException("Server returned an unexpected range. Retry setup.");
            }
            else offset = 0;
            if (response.Content.Headers.ContentLength is long length && length != file.Size-offset)
                throw new IOException("Unexpected download size for " + file.Name);
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            await using var output = new FileStream(partial,offset == 0 ? FileMode.Create : FileMode.Append,
                FileAccess.Write,FileShare.None,131072,true);
            byte[] buffer = new byte[131072];
            int percent = -1;
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
            while (true)
            {
                idle.CancelAfter(TimeSpan.FromSeconds(90));
                int n = await input.ReadAsync(buffer,idle.Token);
                if (n == 0) break;
                offset += n;
                if (offset > file.Size) throw new IOException("Unexpected data for " + file.Name);
                await output.WriteAsync(buffer.AsMemory(0,n),ct);
                int value = (int)(100*offset/file.Size);
                if (percent != value) progress.Report($"Downloading {file.Name}  {percent = value}%");
            }
        }
        progress.Report("Verifying " + file.Name);
        if (!await Verified(partial,file,ct))
        {
            if (new FileInfo(partial).Length == file.Size) File.Delete(partial);
            throw new IOException("Incomplete or invalid download for " + file.Name + ". Retry setup.");
        }
        File.Move(partial,path);
        return path;
    }

    static async Task<string> Tool(Download asset, string exe, string root, IProgress<string> log, CancellationToken ct)
    {
        string folder = Path.Combine(root,Path.GetFileNameWithoutExtension(asset.Name));
        string marker = Path.Combine(folder,".nightwave-package");
        if (Directory.Exists(folder) && (!File.Exists(marker) || File.ReadAllText(marker) != asset.Hash))
            throw new IOException($"The folder {folder} is already in use. Choose a new setup folder.");
        string zip = await Fetch(Client,asset,Path.Combine(root,"packages"),log,ct);
        Directory.CreateDirectory(folder);
        File.WriteAllText(marker,asset.Hash);
        log.Report("Preparing " + exe);
        using var archive = ZipFile.OpenRead(zip);
        var entry = archive.Entries.Single(e => e.Name.Equals(exe,StringComparison.OrdinalIgnoreCase));
        archive.ExtractToDirectory(folder,overwriteFiles:true);
        return Path.GetFullPath(Path.Combine(folder,entry.FullName));
    }

    internal static void EnvironmentFor(ProcessStartInfo info, string root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            // Upgraded standalone CLI installations can reuse ACE's own uv.
            string uv = Path.Combine(Paths.Home,".local","share","acemusic","uv-0.13.12","uv.exe");
            if (!info.Environment.ContainsKey("ACEMUSIC_UV") && File.Exists(uv))
                info.Environment["ACEMUSIC_UV"] = uv;
            return;
        }
        info.Environment["ACEMUSIC_RUNTIME_DIR"] = Path.Combine(root,"ace-runtime");
        info.Environment["ACEMUSIC_UV"] = Path.Combine(root,"uv-0.13.12","uv.exe");
        info.Environment["UV_CACHE_DIR"] = Path.Combine(root,"uv-cache");
        info.Environment["UV_PYTHON_INSTALL_DIR"] = Path.Combine(root,"python");
        info.Environment["HF_HOME"] = Path.Combine(root,"hf");
        info.Environment["TORCH_HOME"] = Path.Combine(root,"torch");
        info.Environment["PYTHONNOUSERSITE"] = "1";
        info.Environment.Remove("PYTHONHOME");
        info.Environment.Remove("PYTHONPATH");
        info.Environment.Remove("ACEMUSIC_PYTHON");
        info.Environment.Remove("VIRTUAL_ENV");
    }

    static async Task<string> Run(string exe, string root, CancellationToken ct, params string[] args)
    {
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(exe)
        {
            CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = root,
            RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        EnvironmentFor(start,root);
        start.Environment["UV_NO_PROGRESS"] = "1";
        start.Environment["PYTHONUTF8"] = "1";
        using var process = Process.Start(start) ?? throw new IOException("Could not run " + Path.GetFileName(exe));
        process.StandardInput.Close();
        using var cancel = ct.Register(() => Local.End(process));
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        string output = await stdout;
        string errors = await stderr;
        ct.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
            throw new IOException(Path.GetFileName(exe) + " failed. " + Local.Tail(errors.Length == 0 ? output : errors));
        return output.Trim();
    }

    internal static async Task<(string Name, int Total, int Free)?> NvidiaMemory(CancellationToken ct)
    {
        string smi = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
        if (!File.Exists(smi)) smi = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe");
        try
        {
            if (File.Exists(smi))
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                string line = await Run(smi,Paths.Data,timeout.Token,"--query-gpu=name,memory.total,memory.free","--format=csv,noheader,nounits");
                string[] data = line.Split('\n')[0].Split(',',StringSplitOptions.TrimEntries);
                return (data[0], int.Parse(data[1]), int.Parse(data[2]));
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested) { }
        return null;
    }

    public static async Task<string> Hardware(CancellationToken ct)
    {
        if (await NvidiaMemory(ct) is not { } gpu)
            return "NVIDIA memory unavailable. Automatic ACE setup needs a supported NVIDIA card and driver. Other setups can use local files.";
        double total = gpu.Total/1024d, free = gpu.Free/1024d;
        string warning = total < 7.7 ? " Below the 8 GB target. Automatic setup may be unavailable." :
            free < 7.5 ? " Close other GPU apps if music generation runs out of memory." : "";
        return $"{gpu.Name}   {total:0.#} GB VRAM, {free:0.#} GB free.{warning}";
    }

    internal static bool HasVcRuntime => File.Exists(Path.Combine(Environment.SystemDirectory, "vcruntime140_1.dll"))
        && File.Exists(Path.Combine(Environment.SystemDirectory, "msvcp140.dll"));

    static async Task SystemRuntime(Download file, string root, IProgress<string> log, CancellationToken ct)
    {
        var exe = await Fetch(Client,file,Path.Combine(root,"packages"),log,ct);
        ct.ThrowIfCancellationRequested();
        bool vc = file == VcRuntime;
        log.Report(vc ? "Installing Microsoft Visual C++ Runtime. Check for a Windows prompt." :
            "Installing Microsoft Edge WebView2 Runtime for desktop visuals");
        var start = new ProcessStartInfo(exe, vc ? "/install /passive /norestart" : "/silent /install")
            { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! };
        // Let the Windows installer exit cleanly even when setup is cancelled.
        using var process = Process.Start(start) ?? throw new IOException("Could not start " + file.Name);
        await process.WaitForExitAsync();
        ct.ThrowIfCancellationRequested();
        if (process.ExitCode == 3010) throw new IOException("Restart Windows to finish installing the runtime, then retry setup.");
        if (process.ExitCode != 0 || (vc && !HasVcRuntime))
            throw new IOException($"Windows setup for {file.Name} returned {process.ExitCode}. Check the installer and retry.");
    }

    public static async Task<Models> Prepare(Models current, string location, IProgress<string> log, CancellationToken ct,
        bool installWindowsComponents = false, bool needsWebView = false, bool? effects = null)
    {
        var root = Root(location);
        Directory.CreateDirectory(root);
        if (FreeGiB(root) < 1) throw new IOException("This drive has less than 1 GB available. Choose a different drive.");
        using var exclusive = new FileStream(Path.Combine(root, ".nightwave-setup.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite,FileShare.None,4096,FileOptions.DeleteOnClose);
        if (installWindowsComponents)
        {
            if (!HasVcRuntime) await SystemRuntime(VcRuntime,root,log,ct);
            if (needsWebView) await SystemRuntime(WebRuntime,root,log,ct);
        }
        string ace = current.Ace, aceRoot = current.AceRoot, python = current.Vox;
        string gemma = current.Gemma, llama = current.Llama, voice = current.VoiceModel;
        string? ffmpeg = PhoneServer.FindEncoder(current.Ffmpeg);
        string? uv = null;
        if (!File.Exists(ace) || (!string.IsNullOrEmpty(aceRoot) && !HasMusic(aceRoot)) ||
            (!File.Exists(Paths.ModelsFile) && !File.Exists(Path.Combine(Paths.Home, ".local","share","acemusic","models","dit","weights.safetensors"))))
        {
            ace = await Tool(Ace,"acemusic.exe",root,log,ct);
            aceRoot = root;
            log.Report("Checking ACE Music hardware support");
            var plan = JsonNode.Parse(await Run(ace,root,ct,"hardware","--json"))!;
            var gpu = plan["hardware"]?["gpus"]?.AsArray();
            if (plan["recommended"]?["supported"]?.GetValue<bool>() != true ||
                gpu?.Any(item => item?["vendor"]?.ToString() == "nvidia") != true)
                throw new IOException("ACE automatic setup needs a supported NVIDIA GPU and driver. Use Local models for a custom backend.");
            uv = await Tool(Uv,"uv.exe",root,log,ct);
            log.Report("Installing the ACE Python environment, PyTorch and CUDA dependencies");
            await Run(ace,root,ct,"setup","--json");
            string music = Path.Combine(root,"ace-models");
            log.Report("Downloading ACE Music weights for your GPU");
            await Run(ace,root,ct,"download","--models",music,"--json");
            if (!HasMusic(root)) throw new IOException("ACE did not finish installing the music models.");
        }
        if (!File.Exists(llama)) llama = await Tool(Llama,"llama.exe",root,log,ct);
        if (ffmpeg == null) ffmpeg = await Tool(Ffmpeg,"ffmpeg.exe",root,log,ct);
        if (!File.Exists(gemma)) gemma = await Fetch(Client,Gemma,Path.Combine(root,"gemma"),log,ct);
        if (!HasVoice(voice))
        {
            voice = Path.Combine(root,"voxcpm2");
            foreach (var f in VoxFiles) await Fetch(Client,f,voice,log,ct);
        }
        if (!File.Exists(python))
        {
            uv ??= await Tool(Uv,"uv.exe",root,log,ct);
            var venv = Path.Combine(root,"vox-python");
            python = Path.Combine(venv,"Scripts","python.exe");
            log.Report("Preparing a private Python 3.12 for VoxCPM2");
            if (!File.Exists(python))
                await Run(uv,root,ct,"venv","--managed-python","--python","3.12",venv);
            log.Report("Installing PyTorch and torchaudio for CPU narration");
            await Run(uv,root,ct,"pip","install","--python",python,"--index","https://download.pytorch.org/whl/cpu",
                "torch==2.10.0+cpu","torchaudio==2.10.0+cpu");
            log.Report("Installing VoxCPM2 and speech libraries");
            await Run(uv,root,ct,"pip","install","--python",python,"voxcpm==2.0.3","transformers==4.57.6",
                "numpy==2.4.4","torchcodec==1.0.0","soundfile==0.14.0");
        }
        log.Report("Checking music, text, speech and streaming tools");
        var result = current with { Ace = ace, AceRoot = aceRoot, Llama = llama, Gemma = gemma,
            Vox = python, VoiceModel = voice, Ffmpeg = ffmpeg, InstallFolder = root };
        if (!Ready(result)) throw new IOException("Some model files are missing.");
        await Run(ace,root,ct,"--version");
        await Run(llama,root,ct,"--version");
        await Run(ffmpeg,root,ct,"-version");
        await Run(python,root,ct,"-B","-c","import torch, torchaudio, numpy, soundfile; from voxcpm import VoxCPM");
        if(effects.HasValue) result=result with { SophonEnabled=effects.Value };
        if(effects==true && Sophon.Find(result)==null)
        {
            try
            {
                uv ??= await Tool(Uv,"uv.exe",root,log,ct);
                await PrepareEffects(root,uv,log,ct);
                if(Sophon.Find(result)==null) throw new IOException("Sophon validation failed.");
            }
            catch(Exception e) when(!ct.IsCancellationRequested)
            {
                throw new IOException("Sophon setup failed. Uncheck sound effects to continue with VOX, or retry. "+e.Message,e);
            }
        }
        return result;
    }
}
