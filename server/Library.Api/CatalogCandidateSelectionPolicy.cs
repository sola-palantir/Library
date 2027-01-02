using System.Globalization;
using System.Text.Json;
using Library.Execution;

namespace Library.Api;

// Cached native FFprobe metadata is an advisory rejection gate only. It
// cannot establish full-title conformance, absence of HDR, file content SHA,
// native tools, selected-packet preservation or operational eligibility.
internal static class CatalogCandidateSelectionPolicy
{
    static string Text(JsonElement value,string property)=>DerivedMedia.Text(value,property);
    static bool Unspecified(string value)=>value is "" or "unknown" or "unspecified" or "N/A";
    static bool PositiveRatio(string value,char delimiter,double maximum)
    {
        var parts=value.Split(delimiter);
        return parts.Length==2&&long.TryParse(parts[0],NumberStyles.None,CultureInfo.InvariantCulture,out var n)&&
            long.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out var d)&&n>0&&d>0&&(double)n/d<=maximum;
    }
    internal static string[] ProbeBlockers(JsonElement probe,CatalogCandidateSelectionRequest request)
    {
        var errors=new List<string>();
        try
        {
            // Same shared stream-copy track policy used by the native
            // reviewed-PPS source inspector. The boolean SDR is an advisory
            // parser input only, never an assertion of true HDR absence.
            var selected=DerivedMedia.Select(probe,new(request.CopyId,"proof-only",1,request.OriginalLanguages,request.Tracks,
                request.ConfirmSourceComplete,true,"stream-copy"));
            if(selected.Any(x=>x.Type is not ("video" or "audio" or "subtitle")))
                errors.Add("Attachments and other non-video/audio/subtitle streams are outside the strict candidate scope.");
        }
        catch(Exception e) when(e is ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException or JsonException or OverflowException)
        {errors.Add("Cached stream inventory or explicit track review is outside the strict candidate scope.");}
        try
        {
            var streams=probe.GetProperty("streams").EnumerateArray().ToArray();
            if(streams.Any(s=>Text(s,"codec_type") is not ("video" or "audio" or "subtitle"))||
                streams.Count(s=>Text(s,"codec_type")=="video")!=1)
                errors.Add("Exactly one video stream and audio/subtitle streams are required.");
            else
            {
                var v=streams.Single(s=>Text(s,"codec_type")=="video");
                var description=v.GetRawText();
                bool dimensions=int.TryParse(Text(v,"width"),NumberStyles.None,CultureInfo.InvariantCulture,out var width)&&
                    int.TryParse(Text(v,"height"),NumberStyles.None,CultureInfo.InvariantCulture,out var height)&&
                    width is >=16 and <=1920&&height is >=16 and <=1080&&width%2==0&&height%2==0;
                if(Text(v,"codec_name")!="h264"||Text(v,"pix_fmt")!="yuv420p"||Text(v,"field_order")!="progressive"||!dimensions||
                    !PositiveRatio(Text(v,"sample_aspect_ratio"),':',double.MaxValue)||!PositiveRatio(Text(v,"r_frame_rate"),'/',60))
                    errors.Add("Only progressive 8-bit AVC with bounded even dimensions up to 1080p and a known source frame rate is supported.");
                if(!(Text(v,"color_range")=="tv"||Unspecified(Text(v,"color_range")))||
                    new[]{"color_space","color_primaries","color_transfer"}.Any(f=>!Unspecified(Text(v,f)))||
                    new[]{"HDR","Dolby","DOVI","Mastering display","Content light","SMPTE2094","bt2020","smpte2084","arib-std-b67","Display Matrix","Stereo 3D"}
                        .Any(marker=>description.Contains(marker,StringComparison.OrdinalIgnoreCase))||
                    (v.TryGetProperty("side_data_list",out var sides)&&(sides.ValueKind!=JsonValueKind.Array||sides.GetArrayLength()!=0)))
                    errors.Add("Cached color or side data conflicts with the strict limited-range/unspecified-color AVC proof envelope.");
            }
            var format=probe.GetProperty("format");
            if(!double.TryParse(Text(format,"duration"),NumberStyles.Float,CultureInfo.InvariantCulture,out var duration)||
                !double.IsFinite(duration)||duration<=0||duration>21600||
                !probe.TryGetProperty("chapters",out var chapters)||chapters.ValueKind!=JsonValueKind.Array||chapters.GetArrayLength()>4096)
                errors.Add("A bounded source duration and chapter inventory are required.");
        }
        catch(Exception e) when(e is ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException or JsonException or OverflowException)
        {errors.Add("Cached native metadata is incomplete or malformed.");}
        return errors.Distinct(StringComparer.Ordinal).ToArray();
    }
}
