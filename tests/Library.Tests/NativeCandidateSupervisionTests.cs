using Xunit;

namespace Library.Tests;

// Pure supervision-contract tests. No native worker, service, filesystem,
// staging publication or catalog action is performed by these fixtures.
public sealed class NativeCandidateSupervisionTests
{
    static readonly DateTimeOffset Now = new(2026,12,31,18,0,0,TimeSpan.Zero);
    const string Worker = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    const string OtherWorker = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    const string GrantId = "cccccccccccccccccccccccccccccccc";
    const string ApprovalId = "dddddddddddddddddddddddddddddddd";
    const string Job = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee";
    const string Ffmpeg = "3256173f3f8bffd7df12227c68adf68025edb1832273a9530688a7bb1ed8edec";
    const string Ffprobe = "f0d36ecbbdd3bcfac3efa078c96c7271c2e68b3810595552ac3b7f17e9a65c52";
    const string Cpu = ReviewedPpsCandidateContract.Cpu;
    const string Gpu = ReviewedPpsCandidateContract.Gpu;
    static string Hash(char c) => new(c,64);
    static readonly IReadOnlySet<string> None = new HashSet<string>(StringComparer.Ordinal);
    sealed record Fixture(ReviewedPpsCandidateCommand Command, NativeCandidateCapability Capability,
        NativeCandidateGrant Grant, NativeCandidateApproval Approval);

    static Fixture Create(string profile = Gpu)
    {
        var source = new WorkerSource("source","invented/movie.mkv",new(123456,1,"volume:12:34"),Hash('1'));
        var review = new AvcUnspecifiedSourceReview(source,11,22,["eng"],[new(1,"eng","main"),new(2,"eng","subtitle")],true);
        var command = new ReviewedPpsCandidateCommand(new(review,ReviewedPpsCandidateContract.SourceAlgorithm),
            Hash('2'),Job,"stage",profile,true);
        var capability = new NativeCandidateCapability(1,Worker,new string('a',40),Ffmpeg,Ffprobe,[Cpu,Gpu],
            [new("source",NativeCandidateSupervision.SourceRole),new("stage",NativeCandidateSupervision.StageRole)]);
        var grant = new NativeCandidateGrant(1,GrantId,Worker,NativeCandidateSupervision.Digest(capability),
            "source","stage",Now.AddHours(-2),Now.AddHours(2));
        var approval = new NativeCandidateApproval(1,ApprovalId,GrantId,NativeCandidateSupervision.Digest(command),
            command.SourceProofSha256,NativeCandidateSupervision.HdrAbsent,NativeCandidateSupervision.NativeEvidence,
            Now.AddHours(-1),Now.AddHours(1),NativeCandidateSupervision.Digest(grant));
        return new(command,capability,grant,approval);
    }
    static Fixture WithCommand(Fixture f, ReviewedPpsCandidateCommand command) => f with
    {
        Command=command,
        Approval=f.Approval with {CommandSha256=NativeCandidateSupervision.Digest(command),SourceProofSha256=command.SourceProofSha256}
    };
    static Fixture WithGrant(Fixture f,NativeCandidateGrant grant) =>
        f with {Grant=grant,Approval=f.Approval with {GrantSha256=NativeCandidateSupervision.Digest(grant)}};
    static Fixture WithCapability(Fixture f, NativeCandidateCapability cap) =>
        WithGrant(f with {Capability=cap},f.Grant with {CapabilitySha256=NativeCandidateSupervision.Digest(cap)});
    static void Validate(Fixture f,DateTimeOffset? now=null) =>
        NativeCandidateSupervision.ValidateApproval(f.Command,f.Capability,f.Grant,f.Approval,now??Now);
    static NativeCandidateQueueState Admit(Fixture f,IReadOnlySet<string>? approvals=null,IReadOnlySet<string>? jobs=null,
        IReadOnlySet<string>? sourceKeys=null,DateTimeOffset? now=null) =>
        NativeCandidateSupervision.Admit(f.Command,f.Capability,f.Grant,f.Approval,now??Now,approvals??None,jobs??None,sourceKeys??None);
    static NativeCandidateQueueState Claim(Fixture f,NativeCandidateQueueState state,long? revision=null,
        DateTimeOffset? now=null,string? worker=null) =>
        NativeCandidateSupervision.Claim(state,revision??state.Revision,f.Command,f.Capability,f.Grant,f.Approval,now??Now,worker??Worker);
    static NativeCandidateQueueState Transition(NativeCandidateQueueState state,string action,long? revision=null) =>
        NativeCandidateSupervision.Transition(state,revision??state.Revision,action);
    static void Refuses(Action action)
    {
        var error=Record.Exception(action);
        Assert.NotNull(error);
        Assert.True(error is IOException or InvalidDataException or ArgumentException, "Unexpected refusal type: "+error.GetType().FullName);
    }
    static ReviewedPpsCandidateCommand EditSource(ReviewedPpsCandidateCommand c,Func<WorkerSource,WorkerSource> edit) =>
        c with {SourceReview=c.SourceReview with {Review=c.SourceReview.Review with {Source=edit(c.SourceReview.Review.Source)}}};

    [Theory]
    [InlineData(Cpu)]
    [InlineData(Gpu)]
    public void ExactApprovedQualifiedProfilesAdmitAndClaimOnlyOncePerStateRevision(string profile)
    {
        var f=Create(profile);
        Validate(f);
        Assert.Equal(ReviewedPpsCandidateContract.Digest(f.Command),f.Approval.CommandSha256);
        Assert.Equal(NativeCandidateSupervision.Digest(f.Capability),f.Grant.CapabilitySha256);
        var queued=Admit(f);
        Assert.Equal(Job,queued.JobId);Assert.Equal(f.Approval.CommandSha256,queued.CommandSha256);
        Assert.Equal(ApprovalId,queued.ApprovalId);Assert.Equal(GrantId,queued.GrantId);Assert.Equal(Worker,queued.WorkerId);
        Assert.Equal(NativeCandidateSupervision.Digest(f.Approval),queued.ApprovalSha256);
        Assert.Equal(NativeCandidateSupervision.Digest(f.Grant),queued.GrantSha256);
        Assert.Equal("queued",queued.Status);Assert.Equal(0,queued.Revision);
        var running=Claim(f,queued);
        Assert.Equal("running",running.Status);Assert.Equal(1,running.Revision);
        Assert.Equal(queued.CommandSha256,running.CommandSha256);Assert.Equal(queued.JobId,running.JobId);
        Refuses(()=>Claim(f,running));
        Refuses(()=>Claim(f,queued,1));
    }

    [Fact]
    public void ExactApprovalCannotBeReusedForAnyChangedCommandOrSourceIdentity()
    {
        var f=Create();var c=f.Command;
        foreach(var changed in new[]
        {
            c with {Profile=Cpu},c with {JobId=new string('f',32)},c with {TargetRootId="other-stage"},
            c with {ConfirmFullTitle=false},c with {SourceProofSha256=Hash('3')},
            c with {DtsDurationPolicy=ReviewedPpsCandidateContract.DtsDurationPolicy},
            c with {SourceReview=c.SourceReview with {EditorialClockPolicy=ReviewedPpsCandidateContract.OptionalEditorialClockPolicy}},
            c with {SourceReview=c.SourceReview with {Review=c.SourceReview.Review with {SourceAssetId=99}}},
            c with {SourceReview=c.SourceReview with {Review=c.SourceReview.Review with {SourceCopyId=99}}},
            c with {SourceReview=c.SourceReview with {Review=c.SourceReview.Review with {OriginalLanguages=["jpn"]}}},
            c with {SourceReview=c.SourceReview with {Review=c.SourceReview.Review with {Tracks=[new(1,"eng","commentary")]}}},
            EditSource(c,s=>s with {RootId="other-source"}),
            EditSource(c,s=>s with {RelativePath="invented/changed.mkv"}),
            EditSource(c,s=>s with {Sha256=Hash('3')}),
            EditSource(c,s=>s with {Observation=s.Observation with {Bytes=123457}}),
            EditSource(c,s=>s with {Observation=s.Observation with {Identity="volume:12:99"}}),
            EditSource(c,s=>s with {Observation=s.Observation with {Ticks=s.Observation.Ticks+1}})
        })
        {
            Assert.NotEqual(f.Approval.CommandSha256,NativeCandidateSupervision.Digest(changed));
            Refuses(()=>Validate(f with {Command=changed}));
        }
        Refuses(()=>Validate(f with {Approval=f.Approval with {CommandSha256=Hash('9')}}));
        Refuses(()=>Validate(f with {Approval=f.Approval with {SourceProofSha256=Hash('9')}}));
        Refuses(()=>Validate(f with {Grant=f.Grant with {CapabilitySha256=Hash('9')}}));
        Refuses(()=>Validate(f with {Approval=f.Approval with {GrantId=new string('f',32)}}));
        Refuses(()=>Validate(f with {Approval=f.Approval with {GrantSha256=Hash('9')}}));
    }

    [Fact]
    public void EvenFreshDigestsCannotAuthorizeUnqualifiedProfileOrUnsafeSourcePath()
    {
        var f=Create();var c=f.Command;
        foreach(var profile in new[]{"protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq25-v1","protected-reviewed-pps-v2-1080-rf22-slow-v1","unknown",""})
            Refuses(()=>Validate(WithCommand(f,c with {Profile=profile})));
        foreach(var path in new[]{"../invented.mkv","invented/../movie.mkv","invented\\movie.mkv","/movie.mkv",
            "C:/movie.mkv","invented//movie.mkv","invented/./movie.mkv","invented/NUL.mkv","invented/movie.mkv.",
            new string('a',1025)+".mkv"})
            Refuses(()=>Validate(WithCommand(f,EditSource(c,s=>s with {RelativePath=path}))));
        foreach(var changed in new[]
        {
            c with {JobId=Job.ToUpperInvariant()},c with {JobId="not-guid"},
            c with {ConfirmFullTitle=false},c with {TargetRootId="source"},
            c with {SourceProofSha256="bad"},
            c with {SourceReview=c.SourceReview with {Algorithm="unqualified"}},
            EditSource(c,s=>s with {Sha256=Hash('A')}),
            EditSource(c,s=>s with {Observation=s.Observation with {Bytes=0}}),
            EditSource(c,s=>s with {Observation=s.Observation with {Identity=""}})
        }) Refuses(()=>Validate(WithCommand(f,changed)));
    }

    [Fact]
    public void FreshApprovalForOptionalEditorialClockIsQualifiedOnlyWithExactGpuProfile()
    {
        var gpu = Create(Gpu);
        var optional = gpu.Command with { SourceReview = gpu.Command.SourceReview with
            { EditorialClockPolicy = ReviewedPpsCandidateContract.OptionalEditorialClockPolicy } };
        var approvedGpu = WithCommand(gpu, optional);
        Assert.Equal("running", Claim(approvedGpu, Admit(approvedGpu)).Status);
        var cpu = WithCommand(Create(Cpu), optional with { Profile = Cpu });
        // Even a freshly constructed exact digest and valid trusted grant cannot
        // extend qualification to the CPU optional editorial-clock combination.
        Assert.Equal(NativeCandidateSupervision.Digest(cpu.Command), cpu.Approval.CommandSha256);
        ReviewedPpsCandidateContract.Validate(cpu.Command); // legacy shape unchanged
        Refuses(() => Validate(cpu));
        Refuses(() => Admit(cpu));
    }

    [Fact]
    public void OnlyWholeTitlePinnedNativeProofOfHdrAbsenceCanAuthorizeEitherProfile()
    {
        foreach(var profile in new[]{Cpu,Gpu})
        {
            var f=Create(profile);
            foreach(var hdr in new[]{"unknown","present","whole-title-proved-present","hdr10+","dolby-vision","static-hdr",
                "absent","whole-title-proved-absent".ToUpperInvariant(),""})
                Refuses(()=>Validate(f with {Approval=f.Approval with {HdrEvidence=hdr}}));
            foreach(var origin in new[]{"synthetic","user-attested","browser","inventory-only","native-pinned-proof".ToUpperInvariant(),""})
                Refuses(()=>Validate(f with {Approval=f.Approval with {EvidenceOrigin=origin}}));
        }
    }

    [Fact]
    public void TrustedCapabilityBindsKnownToolBuildWorkerProfileAndDistinctRootRoles()
    {
        var f=Create();var cap=f.Capability;
        foreach(var changed in new[]
        {
            cap with {Version=2},cap with {WorkerId=OtherWorker},cap with {WorkerId=Worker.ToUpperInvariant()},
            cap with {InstallationCommit=new string('A',40)},cap with {InstallationCommit=new string('a',39)},
            cap with {FfmpegSha256=Hash('3')},cap with {FfprobeSha256=Hash('3')},
            cap with {Profiles=[Cpu]},cap with {Profiles=[Gpu,"unknown"]},cap with {Profiles=[Gpu,Gpu]},
            cap with {Roots=[new("source",NativeCandidateSupervision.StageRole),new("stage",NativeCandidateSupervision.StageRole)]},
            cap with {Roots=[new("source",NativeCandidateSupervision.SourceRole),new("stage",NativeCandidateSupervision.SourceRole)]},
            cap with {Roots=[new("source",NativeCandidateSupervision.SourceRole)]},
            cap with {Roots=[new("source",NativeCandidateSupervision.SourceRole),new("stage",NativeCandidateSupervision.StageRole),new("stage",NativeCandidateSupervision.StageRole)]},
            cap with {Roots=[new("source","library"),new("stage",NativeCandidateSupervision.StageRole)]}
        }) Refuses(()=>Validate(WithCapability(f,changed)));
        Refuses(()=>Validate(WithGrant(f,f.Grant with {WorkerId=OtherWorker})));
        Refuses(()=>Validate(WithGrant(f,f.Grant with {SourceRootId="stage"})));
        Refuses(()=>Validate(WithGrant(f,f.Grant with {TargetRootId="source"})));
        Refuses(()=>Validate(WithGrant(f,f.Grant with {TargetRootId="unapproved-stage"})));
        Refuses(()=>Validate(WithGrant(f,f.Grant with {Version=2})));
        Refuses(()=>Validate(f with {Approval=f.Approval with {Version=2}}));
        Refuses(()=>Validate(f with {Approval=f.Approval with {ApprovalId=ApprovalId.ToUpperInvariant()}}));
        var wrongGrant=f.Grant with {GrantId=GrantId.ToUpperInvariant()};
        Refuses(()=>Validate(WithGrant(f with {Approval=f.Approval with {GrantId=wrongGrant.GrantId}},wrongGrant)));
    }

    [Fact]
    public void GrantAndApprovalMustBeCurrentNestedBoundedAndNotRevokedAtAdmissionOrClaim()
    {
        var f=Create();
        foreach(var grant in new[]
        {
            f.Grant with {Revoked=true},f.Grant with {IssuedUtc=Now.AddMinutes(1)},
            f.Grant with {ExpiresUtc=Now},f.Grant with {ExpiresUtc=f.Grant.IssuedUtc.AddHours(25)},
            f.Grant with {IssuedUtc=f.Grant.IssuedUtc.ToOffset(TimeSpan.FromHours(1))}
        }) Refuses(()=>Admit(WithGrant(f,grant)));
        foreach(var approval in new[]
        {
            f.Approval with {Revoked=true},f.Approval with {IssuedUtc=Now.AddMinutes(1)},
            f.Approval with {ExpiresUtc=Now},f.Approval with {IssuedUtc=f.Grant.IssuedUtc.AddSeconds(-1)},
            f.Approval with {ExpiresUtc=f.Grant.ExpiresUtc.AddSeconds(1)},
            f.Approval with {ExpiresUtc=f.Approval.IssuedUtc.AddHours(25)},
            f.Approval with {ExpiresUtc=f.Approval.ExpiresUtc.ToOffset(TimeSpan.FromHours(-1))}
        }) Refuses(()=>Admit(f with {Approval=approval}));
        Refuses(()=>Validate(f,Now.ToOffset(TimeSpan.FromHours(1))));
        var queued=Admit(f);
        Refuses(()=>Claim(WithGrant(f,f.Grant with {Revoked=true}),queued));
        Refuses(()=>Claim(f with {Approval=f.Approval with {Revoked=true}},queued));
        Refuses(()=>Claim(f,queued,now:f.Approval.ExpiresUtc));
        Refuses(()=>Claim(f,queued,now:f.Grant.ExpiresUtc));
        Refuses(()=>Claim(WithGrant(f,f.Grant with {WorkerId=OtherWorker}),queued));
    }

    [Fact]
    public void AdmissionRejectsReplayedApprovalJobAndAnyAssetCopyOrFileReservation()
    {
        var f=Create();
        Refuses(()=>Admit(f,approvals:new HashSet<string>{ApprovalId}));
        Refuses(()=>Admit(f,jobs:new HashSet<string>{Job}));
        var keys=NativeCandidateSupervision.SourceReservationKeys(f.Command);
        Assert.Equal(3,keys.Distinct(StringComparer.Ordinal).Count());
        foreach(string key in keys) Refuses(()=>Admit(f,sourceKeys:new HashSet<string>{key}));
        var changedPath=EditSource(f.Command,s=>s with {RelativePath="other/movie.mkv",Sha256=Hash('3')});
        var changedKeys=NativeCandidateSupervision.SourceReservationKeys(changedPath);
        Assert.Equal(keys.OrderBy(x=>x,StringComparer.Ordinal),changedKeys.OrderBy(x=>x,StringComparer.Ordinal));
        Refuses(()=>Admit(WithCommand(f,changedPath),sourceKeys:keys.ToHashSet(StringComparer.Ordinal)));
        var newIdentity=EditSource(f.Command,s=>s with {Observation=s.Observation with {Identity="volume:12:99"}});
        var newKeys=NativeCandidateSupervision.SourceReservationKeys(newIdentity);
        Assert.Equal(2,keys.Intersect(newKeys,StringComparer.Ordinal).Count());
        var unrelated=f.Command with {SourceReview=f.Command.SourceReview with {Review=f.Command.SourceReview.Review with {SourceAssetId=33,SourceCopyId=44}}};
        unrelated=EditSource(unrelated,s=>s with {Observation=s.Observation with {Identity="volume:12:99"}});
        Assert.Empty(keys.Intersect(NativeCandidateSupervision.SourceReservationKeys(unrelated),StringComparer.Ordinal));
    }

    [Fact]
    public void ClaimRequiresExactTrustedWorkerPersistedStateCommandAndApproval()
    {
        var f=Create();var q=Admit(f);
        foreach(var state in new[]
        {
            q with {JobId=new string('f',32)},q with {CommandSha256=Hash('9')},
            q with {ApprovalId=new string('f',32)},q with {GrantId=new string('f',32)},
            q with {ApprovalSha256=Hash('9')},q with {GrantSha256=Hash('9')},
            q with {WorkerId=OtherWorker},q with {Status="unknown"},
            q with {Revision=-1},q with {Revision=long.MaxValue}
        }) Refuses(()=>Claim(f,state));
        Refuses(()=>Claim(f,q,worker:OtherWorker));
        Refuses(()=>Claim(f,q,revision:q.Revision+1));
        Refuses(()=>Claim(WithCommand(f,f.Command with {Profile=Cpu}),q));
        Refuses(()=>Claim(f with {Approval=f.Approval with {ApprovalId=new string('f',32)}},q));
        Refuses(()=>Claim(f with {Capability=f.Capability with {InstallationCommit=new string('b',40)}},q));
        // Even a presently active, internally consistent replacement grant
        // using the SAME ID may not alter the exact admitted trust records.
        var renewedGrant=WithGrant(f,f.Grant with {ExpiresUtc=Now.AddHours(3)});
        Validate(renewedGrant);
        Assert.Equal(f.Grant.GrantId,renewedGrant.Grant.GrantId);
        Assert.NotEqual(q.GrantSha256,NativeCandidateSupervision.Digest(renewedGrant.Grant));
        Refuses(()=>Claim(renewedGrant,q));
        // Replacing an existing approval with a different time window under
        // the same ID and exact grant/command is independently refused.
        var renewedApproval=f with {Approval=f.Approval with {ExpiresUtc=Now.AddMinutes(30)}};
        Validate(renewedApproval);
        Assert.Equal(f.Approval.ApprovalId,renewedApproval.Approval.ApprovalId);
        Assert.NotEqual(q.ApprovalSha256,NativeCandidateSupervision.Digest(renewedApproval.Approval));
        Refuses(()=>Claim(renewedApproval,q));
        Refuses(()=>Validate(f with {Grant=renewedGrant.Grant}));
    }

    [Fact]
    public void PendingOnlyPauseResumeCancellationAndUncertainClaimFailClosed()
    {
        var f=Create();var q=Admit(f);
        var paused=Transition(q,"pause");
        Assert.Equal("paused",paused.Status);Assert.Equal(1,paused.Revision);
        Refuses(()=>Claim(f,paused));
        Refuses(()=>Transition(paused,"pause"));
        Refuses(()=>Transition(paused,"resume",0));
        var resumed=Transition(paused,"resume");
        Assert.Equal("queued",resumed.Status);Assert.Equal(2,resumed.Revision);
        var running=Claim(f,resumed);
        Assert.Equal("running",running.Status);Assert.Equal(3,running.Revision);
        Refuses(()=>Transition(running,"pause"));
        Refuses(()=>Transition(running,"resume"));
        Refuses(()=>Transition(running,"retry"));
        var cancel=Transition(running,"cancel");
        Assert.Equal("cancel-requested",cancel.Status);Assert.Equal(4,cancel.Revision);
        Refuses(()=>Claim(f,cancel));
        Refuses(()=>Transition(cancel,"resume"));
        var uncertain=Transition(cancel,"mark-uncertain");
        Assert.Equal("review-required",uncertain.Status);Assert.Equal(5,uncertain.Revision);
        foreach(var action in new[]{"pause","resume","retry","cancel","mark-uncertain"}) Refuses(()=>Transition(uncertain,action));
        Refuses(()=>Claim(f,uncertain));
        var cancelled=Transition(q,"cancel");
        Assert.Equal("cancelled",cancelled.Status);Assert.Equal(1,cancelled.Revision);
        Refuses(()=>Claim(f,cancelled));Refuses(()=>Transition(cancelled,"retry"));Refuses(()=>Transition(cancelled,"resume"));
        Assert.Equal("cancelled",Transition(paused,"cancel").Status);
        Assert.Equal("review-required",Transition(running,"mark-uncertain").Status);
        Refuses(()=>Transition(q,"retry"));Refuses(()=>Transition(q,"mark-uncertain"));
        Refuses(()=>Transition(q with {Revision=long.MaxValue},"pause"));
        Refuses(()=>Transition(q with {Revision=-1},"pause"));
    }
}
