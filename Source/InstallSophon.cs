using System.IO.Compression;

namespace Nightwave;

internal static partial class Install
{
    const string TagUrl="https://huggingface.co/adventists-ai/tag-tts/resolve/"+Sophon.Revision+"/";
    static Download Tag(string name,long size,string hash)=>new(name,TagUrl+name,size,hash);
    internal static readonly Download[] TagFiles=
    [
        Tag("campplus.onnx",28303423,"A6AC6A63997761AE2997373E2EE1C47040854B4B759EA41EC48E4E42DF0F4D73"),
        Tag("cosyvoice3.yaml",6934,"F5A6B2C6F05139D0F18861A1FE506F751E787026B77C05F7E8FEF9F8A4405965"),
        Tag("flow.pt",1329116148,"A6FAB32A7825E5B0BC855DDD948F8DB9370B0A786FBC249CAA4595E95B608E4B"),
        Tag("hift.pt",83202622,"B279D7641EB97AE55B3B540CFBA4F953C26492A2DF758328A89A4D007AB87A65"),
        Tag("LICENSE",11357,"C71D239DF91726FC519C6EB72D318EC65820627232B2F796219E87DCF35D0AB4"),
        Tag("llm.pt",2024669519,"69A34125E6D5AEA60EBBC709823878B45B32524F7C6B3031A34B8494CC90A266"),
        Tag("NOTICE",372,"DB368709718A5FEECC8255E25A878F9E4C4DDEA5E3301CC854408C27CA3C80FC"),
        Tag("speech_tokenizer_v3.onnx",969451503,"23236A74175DBDDA47AFC66DBADD5BCB41303C467A57C261CB8539AD9DB9208D"),
        Tag("CosyVoice-BlankEN/config.json",659,"168AA1BD401ABC3BC262BA15BA4E499627A8B4E006E9D050B47C22DE20660185"),
        Tag("CosyVoice-BlankEN/generation_config.json",242,"E558847A8B4402616F1273797B015104DC266FE4B520056FCA88823BA8F8EBE6"),
        Tag("CosyVoice-BlankEN/merges.txt",1402109,"AC8FF86A72BEE70828FBC1119BC4398C6F3A9A6E490D7B0DBE917BE025478BD0"),
        Tag("CosyVoice-BlankEN/model.safetensors",988097824,"130282AF0DFA9FE5840737CC49A0D339D06075F83C5A315C3372C9A0740D0B96"),
        Tag("CosyVoice-BlankEN/tokenizer_config.json",1287,"482BD979881423375CA5414E4E0D94CD7C5349DBB17FFFD46B4D36D71E62A1BC"),
        Tag("CosyVoice-BlankEN/vocab.json",2776833,"CA10D7E9FB3ED18575DD1E277A2579C16D108E32F27439684AFA0E10B1440910"),
    ];
    internal static readonly Download CosyVoice=new("cosyvoice-074ca6dc.zip",
        "https://codeload.github.com/FunAudioLLM/CosyVoice/zip/074ca6dc9e80a2f424f1f74b48bdd7d3fea531cc",1633232,
        "4E7B1CE909F97ABCC8AFA0A890F92CCF2839FF435C698D4F04A1BA7AA71A022F");
    internal static readonly Download Matcha=new("matcha-dd9105b3.zip",
        "https://codeload.github.com/shivammehta25/Matcha-TTS/zip/dd9105b34bf2be2230f4aa1e4769fb586a3c824e",525858,
        "75701744385A813822B2561B02562E4EFE5E241D0142C21969642FCB15F61C15");
    // CosyVoice and VOX require different versions of transformers and tokenizers.
    internal static readonly string[] SpeechDependencies=[
        "setuptools==80.9.0","numpy==2.4.4","scipy==1.17.1","soundfile==0.14.0","openai-whisper==20250625",
        "onnxruntime==1.30.0","transformers==4.51.3","tokenizers==0.21.4","huggingface-hub==0.36.2",
        "modelscope==1.40.3","HyperPyYAML==1.2.3","PyYAML==6.0.3","inflect==7.6.0","librosa==1.0.1",
        "conformer==0.3.2","diffusers==0.29.0","lightning==2.2.4","hydra-core==1.3.2","omegaconf==2.3.0",
        "rich==15.0.0","gdown==7.0.0","matplotlib==3.11.2","wget==3.2","x-transformers==2.11.24"
    ];

    static async Task Library(Download package,string directory,string root,IProgress<string> log,CancellationToken ct)
    {
        var zip=await Fetch(Client,package,Path.Combine(root,"packages"),log,ct);
        using var files=ZipFile.OpenRead(zip);
        string prefix=files.Entries.First().FullName.Split('/')[0]+"/";
        foreach(var entry in files.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if(!entry.FullName.StartsWith(prefix,StringComparison.Ordinal) || entry.Name.Length==0) continue;
            var relative=entry.FullName[prefix.Length..];
            if(!(relative.StartsWith(package==CosyVoice?"cosyvoice/":"matcha/",StringComparison.Ordinal)
                || relative=="LICENSE")) continue;
            var file=Path.GetFullPath(Path.Combine(directory,relative));
            if(!file.StartsWith(directory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Unexpected Sophon library path.");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            entry.ExtractToFile(file,true);
        }
    }

    internal static async Task PrepareEffects(string root,string uv,IProgress<string> log,CancellationToken ct)
    {
        var home=Path.Combine(root,"sophon");
        var marker=Path.Combine(home,".nightwave-package");
        if(Directory.Exists(home) && (!File.Exists(marker) || File.ReadAllText(marker)!=Sophon.Revision))
            throw new IOException("The Sophon folder is already in use. Choose a new setup folder.");
        Directory.CreateDirectory(home);
        File.WriteAllText(marker,Sophon.Revision);
        string env=Path.Combine(home,"env"), python=Path.Combine(env,"Scripts","python.exe");
        string source=Path.Combine(home,"CosyVoice"), weights=Path.Combine(home,"tag-tts");
        await Library(CosyVoice,source,root,log,ct);
        await Library(Matcha,Path.Combine(source,"third_party","Matcha-TTS"),root,log,ct);
        log.Report("Preparing a separate Python environment for Sophon effects");
        if(!File.Exists(python)) await Run(uv,root,ct,"venv","--managed-python","--python","3.12",env);
        await Run(uv,root,ct,"pip","install","--python",python,"--index","https://download.pytorch.org/whl/cpu",
            "torch==2.10.0+cpu","torchaudio==2.10.0+cpu");
        await Run(uv,root,ct,["pip","install","--python",python,..SpeechDependencies]);
        Directory.CreateDirectory(Path.Combine(weights,"CosyVoice-BlankEN"));
        foreach(var asset in TagFiles) await Fetch(Client,asset,weights,log,ct);
        log.Report("Checking the local Sophon voice engine");
        await Run(python,root,ct,"-I","-B","-c",Encoding.UTF8.GetString(Local.Resource("sophon.py")),source,weights,"--check");
        File.WriteAllText(Path.Combine(home,"ready-"+Sophon.Revision),CosyVoice.Hash);
    }
}
