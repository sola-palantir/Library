namespace Library.Execution;

// A narrowly bounded comparison of readback timestamps recorded on the
// Windows Manager and Docker guest. This never extends an authorization
// expiry, a freshness maximum, or the normal same-host ordering rules.
public static class CatalogPromotionCrossHostClock
{
    public static readonly TimeSpan MaximumOrderingSkew=TimeSpan.FromSeconds(1);
    static bool Utc(DateTimeOffset value)=>value.Offset==TimeSpan.Zero;
    public static bool Ordered(DateTimeOffset prior,DateTimeOffset later)=>
        Utc(prior)&&Utc(later)&&prior-later<=MaximumOrderingSkew;
    public static bool Fresh(DateTimeOffset observed,DateTimeOffset accepted,TimeSpan maxAge)=>
        maxAge>=TimeSpan.Zero&&Ordered(observed,accepted)&&accepted-observed<=maxAge;
    // On the same host insist on nonnegative wall time and compare against
    // elapsed monotonic time. No timestamp skew accommodation for host edges.
    public static bool HostInterval(DateTimeOffset start,DateTimeOffset end,TimeSpan elapsed)=>
        Utc(start)&&Utc(end)&&end>=start&&elapsed>=TimeSpan.Zero&&
        ((end-start).Ticks>=elapsed.Ticks?(end-start).Ticks-elapsed.Ticks:elapsed.Ticks-(end-start).Ticks)<=MaximumOrderingSkew.Ticks;
}
