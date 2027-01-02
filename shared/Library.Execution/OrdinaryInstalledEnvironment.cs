using System.Collections;

namespace Library.Execution;

// Both the retained Manager's independently inspected Docker environment
// and the actual container admin/runtime must have the same ordinary
// catalog-only configuration boundary. Static legacy review grants remain
// available only to their separately isolated previous workflow. The new
// ordinary authority may never sign from alternate configuration providers,
// fixture/sample execution flags, arbitrary roots, or injected bindings.
public static class OrdinaryInstalledEnvironment
{
    static readonly Dictionary<string,string> Allowed=new(StringComparer.Ordinal)
    {
        ["Library__DataPath"]="/data",
        ["Library__ExecutionBackend"]="windows-worker",
        ["Library__FfprobePath"]="/usr/bin/ffprobe",
        ["Library__FfmpegPath"]="/usr/bin/ffmpeg",
        ["LIBRARY_MANAGED_START_PAUSED"]="1",
        ["ASPNETCORE_HTTP_PORTS"]="8080"
    };
    static bool Sensitive(string key)
    {
        if(key.StartsWith("Library__",StringComparison.OrdinalIgnoreCase)||
            key.StartsWith("Library:",StringComparison.OrdinalIgnoreCase)||
            key.StartsWith("LIBRARY_",StringComparison.OrdinalIgnoreCase)||
            key.StartsWith("Kestrel",StringComparison.OrdinalIgnoreCase)||
            key.StartsWith("ASPNETCORE_",StringComparison.OrdinalIgnoreCase)||
            key.StartsWith("ConnectionStrings",StringComparison.OrdinalIgnoreCase))return true;
        return key.Equals("URLS",StringComparison.OrdinalIgnoreCase)||
            key.Equals("HTTP_PORTS",StringComparison.OrdinalIgnoreCase)||key.Equals("HTTPS_PORTS",StringComparison.OrdinalIgnoreCase)||
            key.Equals("AllowedHosts",StringComparison.OrdinalIgnoreCase)||
            new[]{"DOTNET_ENVIRONMENT","DOTNET_CONTENTROOT","DOTNET_APPLICATIONNAME","DOTNET_URLS","DOTNET_HTTP_PORTS","DOTNET_HTTPS_PORTS",
                "DOTNET_STARTUP_HOOKS","DOTNET_ADDITIONAL_DEPS","DOTNET_SHARED_STORE","DOTNET_ROOT"}
                .Contains(key,StringComparer.OrdinalIgnoreCase);
    }
    public static bool IsExact(IEnumerable<KeyValuePair<string,string?>> entries)
    {
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var pair in entries)
        {
            if(string.IsNullOrEmpty(pair.Key))return false;
            if(!Sensitive(pair.Key))continue;
            if(!seen.Add(pair.Key)||!Allowed.TryGetValue(pair.Key,out var expected)||pair.Value!=expected)return false;
        }
        return seen.Contains("Library__DataPath")&&seen.Contains("Library__ExecutionBackend");
    }
    public static bool IsExactDockerInspection(IEnumerable<string> variables)
    {
        var entries=new List<KeyValuePair<string,string?>>();
        foreach(string variable in variables)
        {
            int i=variable.IndexOf('=');
            if(i<=0)return false;
            entries.Add(new(variable[..i],variable[(i+1)..]));
        }
        return IsExact(entries);
    }
    public static bool IsExactCurrent()=>IsExact(Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
        .Select(x=>new KeyValuePair<string,string?>(x.Key.ToString()??"",x.Value?.ToString())));
}
