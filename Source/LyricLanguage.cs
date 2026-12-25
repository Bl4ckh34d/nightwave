using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Nightwave;

// Explicit directions take precedence over a missing or conflicting studio
// field. Leave style adjectives and mixed-language requests to the writer.
internal static class LyricLanguage
{
    const RegexOptions Flags=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
    static readonly Regex Direction=new(
        @"\b(?:(?<name>\p{L}+)(?:[- ]language)?\s+(?:lyrics?|vocals?|verses?|chorus|gesang|liedtext|songtext)|(?:in|auf)\s+(?<name>\p{L}+))\b",Flags);
    static readonly Regex Music=new(
        @"\b(?:sing|sung|singing|vocals?|lyrics?|verses?|chorus|song|track|rap|lied|liedtext|songtext|gesang|singe|gesungen|rappe)\b",Flags);
    static readonly Regex Mixed=new(
        @"\b(?:bilingual|multilingual|zweisprachig\w*|mehrsprachig\w*)\b",Flags);
    static readonly Dictionary<string,CultureInfo> Languages=Names();

    static Dictionary<string,CultureInfo> Names()
    {
        var names=new Dictionary<string,CultureInfo>(StringComparer.OrdinalIgnoreCase);
        foreach(var culture in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
        {
            if(culture.Name.Length!=2) continue;
            names.TryAdd(culture.EnglishName,culture);
            names.TryAdd(culture.NativeName,culture);
        }
        foreach(var (name,code) in new[]{("Deutsch","de"),("Englisch","en"),("Französisch","fr"),
            ("Spanisch","es"),("Italienisch","it"),("Japanisch","ja"),("Portugiesisch","pt"),
            ("Chinesisch","zh"),("Koreanisch","ko"),("Russisch","ru"),("Türkisch","tr")})
            foreach(string suffix in new[]{"","e","en","em","er","es"})
                names[name+suffix]=CultureInfo.GetCultureInfo(code);
        return names;
    }

    internal static string? Requested(string brief)
    {
        if(!Music.IsMatch(brief) || Mixed.IsMatch(brief)) return null;
        string? selected=null;
        foreach(Match match in Direction.Matches(brief))
        {
            if(!Languages.TryGetValue(match.Groups["name"].Value,out var language)) continue;
            if(selected!=null && selected!=language.EnglishName) return null;
            selected=language.EnglishName;
        }
        return selected;
    }

    // The first Windows ELS result is its best BCP-47 match. Exclude headings,
    // listener-supplied hooks and very short fragments from language checks.
    internal static string? Detect(string lyrics,string? hook=null)
    {
        if(!string.IsNullOrEmpty(hook)) lyrics=lyrics.Replace(hook,"",StringComparison.Ordinal);
        var text=Regex.Replace(lyrics,@"(?m)^[ \t]*\[[^\]\r\n]+\][ \t]*$"," ").Trim();
        if(text.Count(char.IsLetter)<36 || !OperatingSystem.IsWindows()) return null;
        try { return WindowsLanguage(text); }
        catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    internal static bool Wrong(string language,string lyrics,string? hook=null) =>
        Languages.TryGetValue(language,out var target) && Detect(lyrics,hook) is {Length:2} code &&
        !target.TwoLetterISOLanguageName.Equals(code,StringComparison.OrdinalIgnoreCase);

    // elscore.h / elssrvc.h. Select only the local Windows language detector.
    [StructLayout(LayoutKind.Sequential)]
    struct Options
    {
        internal nuint Size;
        internal IntPtr Category,Input,Output,InputScript,OutputScript,InputType,OutputType,ServiceId;
        internal uint Flags;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Results
    {
        internal nuint Size;
        internal IntPtr Ranges;
        internal uint Count;
        internal IntPtr ServiceData;
        internal uint ServiceSize;
        internal IntPtr CallerData;
        internal uint CallerSize;
        internal IntPtr Context;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Range
    {
        internal uint Start,End;
        internal IntPtr Description;
        internal uint DescriptionLength;
        internal IntPtr Data;
        internal uint Bytes;
        internal IntPtr ContentType,ActionIds;
        internal uint ActionCount;
        internal IntPtr ActionNames;
    }
    [DllImport("elscore.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int MappingGetServices(ref Options options,out IntPtr services,out uint count);
    [DllImport("elscore.dll",CharSet=CharSet.Unicode,ExactSpelling=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int MappingRecognizeText(IntPtr service,string text,uint length,uint index,IntPtr options,ref Results results);
    [DllImport("elscore.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int MappingFreePropertyBag(ref Results results);
    [DllImport("elscore.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int MappingFreeServices(IntPtr services);

    static string? WindowsLanguage(string text)
    {
        var id=GCHandle.Alloc(new Guid("CF7E00B1-909B-4D95-A8F4-611F7C377702"),GCHandleType.Pinned);
        try
        {
            var options=new Options {Size=(nuint)Marshal.SizeOf<Options>(),ServiceId=id.AddrOfPinnedObject()};
            if(MappingGetServices(ref options,out var services,out var n)<0 || services==IntPtr.Zero) return null;
            try
            {
                var result=new Results {Size=(nuint)Marshal.SizeOf<Results>()};
                if(n==0 || MappingRecognizeText(services,text,(uint)text.Length,0,IntPtr.Zero,ref result)<0) return null;
                try
                {
                    if(result.Count==0 || result.Ranges==IntPtr.Zero) return null;
                    var range=Marshal.PtrToStructure<Range>(result.Ranges);
                    if(range.Data==IntPtr.Zero || range.Bytes<4) return null;
                    return Marshal.PtrToStringUni(range.Data,(int)Math.Min(64,range.Bytes/2))?.Split('\0','-')[0];
                }
                finally { MappingFreePropertyBag(ref result); }
            }
            finally { MappingFreeServices(services); }
        }
        finally { id.Free(); }
    }
}
