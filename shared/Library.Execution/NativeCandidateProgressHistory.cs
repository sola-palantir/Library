namespace Library.Execution;

// Per-claim transport observation history, NOT durable authority or proof.
// The witnessed queue still persists the latest accepted snapshot. A long
// ordered transport is bounded separately from its in-memory presentation
// history: twelve native worker hours at one report per two seconds is
// 21,600 observations, plus a small number of phase boundaries.
public sealed class NativeCandidateProgressHistory(long maximumBytes)
{
    public const int MaximumReports=32768;
    public const int RetentionCapacity=1024;
    readonly Queue<NativeCandidateProgress> tail=new(RetentionCapacity-1);
    NativeCandidateProgress? first;
    public long Count {get;private set;}
    public NativeCandidateProgress? Last {get;private set;}

    // Transport sequences count actual sent reports, not retained array
    // entries. Validate before a controller persists or a worker sends it.
    public void ValidateNext(NativeCandidateProgress progress)
    {
        if(Count>=MaximumReports || progress.Sequence!=Count+1 ||
            (Count==0 && progress.Phase!="hashing-source"))
            throw new InvalidDataException("Native progress exceeds its bounded contiguous transport history or first phase differs.");
        NativeCandidateProgressContract.Validate(progress,Last,maximumBytes);
    }
    public void Append(NativeCandidateProgress progress)
    {
        ValidateNext(progress);
        if(first is null)first=progress;
        else
        {
            if(tail.Count==RetentionCapacity-1)tail.Dequeue();
            tail.Enqueue(progress);
        }
        Last=progress;Count++;
    }

    // First authentic report and newest observations only. Older samples may
    // be omitted here; their sequence is never reused, and a gap in this
    // **retained** presentation history does not imply a transport gap.
    // Short qualification jobs retain exactly the historical full array.
    public NativeCandidateProgress[] Snapshot()=>first is null?[]:[first,..tail];
}
