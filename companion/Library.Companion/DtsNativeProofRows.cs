using System.Globalization;
using System.Text;
using System.Threading.Channels;

namespace Library.Companion;

// Fixed compact row grammar and bounded producer/consumer queue. Each producer
// runs on its own independently pinned read handle, never a shared seek cursor.
internal static class DtsNativeProofRows
{
    internal static string[] Arguments(int index,bool frames) => frames ?
        ["-select_streams",index.ToString(CultureInfo.InvariantCulture),"-show_frames","-show_entries",
         "frame=stream_index,pts_time,pkt_dts_time,best_effort_timestamp_time,nb_samples,sample_fmt,channels,channel_layout:frame_side_data=side_data_type",
         "-of","compact=p=1:nk=0","fd:"] :
        ["-select_streams",index.ToString(CultureInfo.InvariantCulture),"-show_packets","-show_data_hash","sha256","-show_entries",
         "packet=stream_index,pts_time,dts_time,duration_time,size,data_hash,flags:packet_side_data=side_data_type",
         "-of","compact=p=1:nk=0","fd:"];
    static Dictionary<string,string> Parse(string text,string kind,int index,string[] expected)
    {
        var cells=text.Split('|');if(cells[0]!=kind)throw new IOException("Wrong DTS native row type.");
        var fields=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var cell in cells.Skip(1))
        {
            var at=cell.IndexOf('=');
            if(at<=0 || !fields.TryAdd(cell[..at],cell[(at+1)..]))throw new IOException("Malformed or duplicate DTS evidence field.");
        }
        if(fields.Count!=expected.Length+1 || expected.Any(k=>!fields.ContainsKey(k)) ||
            !fields.TryGetValue("stream_index",out var actual) || actual!=index.ToString(CultureInfo.InvariantCulture))
            throw new IOException("Missing, unknown or mismapped DTS evidence field.");
        return fields;
    }
    internal static DtsPacketRow Packet(string row,int index)
    {
        var f=Parse(row,"packet",index,["pts_time","dts_time","duration_time","size","data_hash","flags"]);
        return new(f["pts_time"],f["dts_time"],f["duration_time"],f["size"],f["data_hash"],f["flags"],[]);
    }
    internal static DtsFrameRow Frame(string row,int index)
    {
        var f=Parse(row,"frame",index,["pts_time","pkt_dts_time","best_effort_timestamp_time","nb_samples","sample_fmt","channels","channel_layout","side_datum/avmatrixencoding:side_data_type"]);
        if(f["nb_samples"]!="512" || f["channels"]!="6" || f["side_datum/avmatrixencoding:side_data_type"]!="AVMatrixEncoding")
            throw new IOException("Unqualified decoded DTS audio frame.");
        return new(f["pts_time"],f["pkt_dts_time"],f["best_effort_timestamp_time"],512,
            f["sample_fmt"],6,f["channel_layout"],[f["side_datum/avmatrixencoding:side_data_type"]]);
    }
}

internal sealed class DtsProofRowSink<T>(Func<string,T> parse,CancellationToken cancellation) : Stream
{
    readonly Channel<T> queue=Channel.CreateBounded<T>(new BoundedChannelOptions(128){SingleReader=true,SingleWriter=true,FullMode=BoundedChannelFullMode.Wait});
    readonly byte[] line=new byte[4096];int position;long bytes,rows;
    static readonly UTF8Encoding Utf8=new(false,true);
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken ct=default)
    {
        if(buffer.Length>Rf20CandidatePolicy.EvidenceBytes-bytes)throw new IOException("DTS probe byte budget.");
        bytes+=buffer.Length;
        for(int i=0;i<buffer.Length;i++)
        {
            byte b=buffer.Span[i];
            if(b==10)
            {
                if(position==0 || ++rows>20_000_000)throw new IOException("DTS empty/excess row.");
                int n=position;if(line[n-1]==13)n--;
                if(n<=0)throw new IOException("DTS empty row.");
                var row=parse(Utf8.GetString(line,0,n));position=0;
                await queue.Writer.WriteAsync(row,ct);
            }
            else {if(position==line.Length)throw new IOException("DTS row budget.");line[position++]=b;}
        }
    }
    internal void Complete(Exception? failure=null)
    {
        if(failure==null&&(position!=0||rows==0))failure=new IOException("Incomplete DTS native history.");
        queue.Writer.TryComplete(failure);
    }
    internal IEnumerable<T> ReadRows()
    {
        while(queue.Reader.WaitToReadAsync(cancellation).AsTask().GetAwaiter().GetResult())
            while(queue.Reader.TryRead(out var row)) {cancellation.ThrowIfCancellationRequested();yield return row;}
    }
    public override void Write(byte[] b,int o,int n)=>WriteAsync(b.AsMemory(o,n),cancellation).GetAwaiter().GetResult();
    public override bool CanRead=>false;public override bool CanSeek=>false;public override bool CanWrite=>true;
    public override long Length=>bytes;public override long Position{get=>bytes;set=>throw new NotSupportedException();}
    public override void Flush(){}
    public override int Read(byte[] b,int o,int n)=>throw new NotSupportedException();
    public override long Seek(long o,SeekOrigin s)=>throw new NotSupportedException();
    public override void SetLength(long v)=>throw new NotSupportedException();
}
