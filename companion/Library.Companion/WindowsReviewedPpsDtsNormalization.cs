using System.Globalization;
using System.Text.Json;
using Library.Execution;

namespace Library.Companion;

public sealed partial class WindowsHevcUnspecifiedOutputInspector
{
    // The worker's reserved partial or independently pinned final read-only
    // candidate remains held. Do not reopen by path, share duplicated seek
    // cursors across processes, spool audio rows
    // to disk, or release any source/output/tool handle. Each bounded native
    // packet/frame traversal runs to completion on its own existing handle
    // before the next traversal begins.
    private async Task<DtsDurationDiagnostic> CollectDtsNormalizationAsync(
        AvcReviewedPpsSourceReview sourceReview, AvcReviewedPpsSourceProof sourceProof, string sourceProofSha,
        HevcUnspecifiedOutputProof core, CollectedEvidence collected, FileStream original, FileStream candidate,
        Scope tools, CancellationToken ct, Action<string>? phase,
        ReviewedPpsCandidateCommand? finalDtsCommand = null)
    {
        var mapping = ReviewedPpsDtsIntegrationPolicy.SelectMismatch(sourceProof.Core, core.Candidate,
            core.Container, core.Bitstream, core.VideoPackets, core.Frames, core.CopiedPackets);
        var strictDiagnostic = ReviewedPpsDtsIntegrationPolicy.BuildStrictDiagnostic(sourceReview, sourceProof, sourceProofSha, core, finalDtsCommand);
        DtsTrackObservation Track(FileStream file, JsonElement inventory, int index)
        {
            var streams = inventory.GetProperty("streams").EnumerateArray().ToArray();
            if (index < 0 || index >= streams.Length || streams[index].GetProperty("index").GetInt32() != index)
                throw new IOException("Ambiguous DTS track ordering.");
            var stream = streams[index];
            // Derive the exact positive unique TrackNumber from raw TrackEntry
            // ordinal; do not assume ordinal+1 or accept a caller-supplied guess.
            var raw = DtsRawMatroskaTrackReader.Read(file, index);
            string Value(string key) => DerivedMedia.Text(stream, key);
            if (Value("codec_type") != "audio" || Value("sample_rate") != raw.SampleRate.ToString(CultureInfo.InvariantCulture) ||
                Value("channels") != raw.Channels.ToString(CultureInfo.InvariantCulture))
                throw new IOException("Raw DTS metadata and independent inventory differ.");
            return new(raw.Number, raw.TimestampScale, raw.CodecId, raw.DefaultDuration, raw.FlagLacing, raw.SampleRate, raw.Channels,
                raw.RawMetadataSha256, raw.ExplicitTimestampScale, index, Value("codec_name"), Value("profile"),
                Value("channel_layout"), Value("sample_fmt"), Value("time_base"));
        }
        var sourceTrack = Track(original, collected.SourceInventory, mapping.SourceIndex);
        var candidateTrack = Track(candidate, collected.OutputInventory, mapping.CandidateIndex);
        if (sourceTrack.FlagLacing is not null)
            throw new IOException("Only the independently observed source implicit lacing representation is qualified.");
        var review = new DtsDurationReview(DtsDefaultDurationNormalizationProof.Algorithm, core.Source, core.Candidate,
            sourceProofSha, AvcUnspecifiedProofPolicy.Digest(strictDiagnostic), core.FfmpegSha256, core.FfprobeSha256,
            mapping.SourceIndex, mapping.CandidateIndex, sourceTrack.TrackNumber, candidateTrack.TrackNumber);
        var approved = new HashSet<string>(StringComparer.Ordinal) { DtsDefaultDurationNormalizationProof.ReviewDigest(review) };

        async Task ReadRows<T>(FileStream input, int stream, bool frames, Func<string,T> parse, Action<T> consume)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = deadline.Token;
            using var sink = new DtsProofRowSink<T>(parse, token);
            // Single bounded consumer for this traversal only. A refusal must
            // cancel the native producer before it can block on the full queue.
            var consumer = Task.Run(() =>
            {
                try { foreach (var row in sink.ReadRows()) consume(row); }
                catch { deadline.Cancel(); throw; }
            }, token);
            try
            {
                var native = await NativeProcess.RunFullTitle(tools.Resolve("bin/ffprobe.exe"),
                    ["-v","error","-max_alloc","67108864","-threads","2","-protocol_whitelist","fd","-format_whitelist","matroska,webm",
                        ..DtsNativeProofRows.Arguments(stream, frames)], input, sink, Rf20CandidatePolicy.EvidenceBytes, token);
                if (native.ExitCode != 0 || !string.IsNullOrWhiteSpace(native.Stderr))
                    throw new IOException(WindowsRf20CandidateWorker.NativeFailure("DTS normalization",native));
                sink.Complete();
                await consumer;
            }
            catch (Exception error)
            {
                sink.Complete(error); deadline.Cancel();
                try { await consumer; }
                catch (Exception consumerError) when (consumerError is IOException && error is OperationCanceledException)
                { throw new IOException("DTS normalization row validation refused.", consumerError); }
                catch { /* preserve original native error */ }
                throw;
            }
        }

        async Task<DtsSequentialSideEvidence> ReadSide(FileStream file, DtsTrackObservation track,
            Rf20StreamProof strict, bool output)
        {
            using var builder = new DtsSequentialSideBuilder(track, strict, output);
            phase?.Invoke("verify-dts-packets");
            await ReadRows(file,track.StreamIndex,false,s=>DtsNativeProofRows.Packet(s,track.StreamIndex),builder.ObservePacket);
            phase?.Invoke("verify-dts-frames");
            await ReadRows(file,track.StreamIndex,true,s=>DtsNativeProofRows.Frame(s,track.StreamIndex),builder.ObserveFrame);
            return builder.Complete();
        }
        var before = await ReadSide(original,sourceTrack,sourceProof.Core.CopiedPackets[mapping.CopiedPosition],false);
        var after = await ReadSide(candidate,candidateTrack,core.CopiedPackets[mapping.CopiedPosition],true);
        return DtsSequentialNormalizationProof.Compare(review,approved,sourceProof.Core.CopiedPackets[mapping.CopiedPosition],
            core.CopiedPackets[mapping.CopiedPosition],before,after);
    }
}
