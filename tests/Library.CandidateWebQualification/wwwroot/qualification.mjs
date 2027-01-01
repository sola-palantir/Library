import {
  validMode, completedEvidence, statusView, allowedActions, progressView,
  profileLabel, formatBytes, formatDuration
} from "./qualification-state.mjs";

const $ = id => document.getElementById(id);
const make = (tag, cls, text) => {
  const node = document.createElement(tag);
  if (cls) node.className = cls;
  if (text !== undefined && text !== null) node.textContent = String(text);
  return node;
};
const testId = (node, id) => { node.dataset.testid = id; return node; };
const append = (parent, ...children) => { parent.append(...children); return parent; };
const present = value => value !== undefined && value !== null && value !== "";
const displayed = value => present(value) ? String(value) : "Unavailable";
const integer = value => Number.isSafeInteger(value) && value >= 0 ? value.toLocaleString() : "Unavailable";
const utc = value => {
  if (!present(value)) return "Unavailable";
  const time = new Date(value);
  return Number.isFinite(time.valueOf()) ? time.toISOString().replace("T"," ").replace(/\.\d{3}Z$/," UTC") : "Unavailable";
};
const hashNode = value => make("code", "hash", displayed(value));
const actionLabels = { pause: "Pause", resume: "Resume", cancel: "Cancel" };
const reviewReasons = {
  "retained-partial": "Retained partial · operator review required",
  "cancelled-unconfirmed": "Cancellation could not be confirmed",
  disconnected: "Worker disconnected · state requires review",
  "operator-uncertain": "Operator marked this job uncertain",
  "unverified-result-proposal": "Unverified result proposal · not a completed candidate"
};
let state = null;
let online = false;
let busy = false;
let refreshing = false;
let refreshSettled = Promise.resolve();
let loadGeneration = 0;
let stateFingerprint = "";

function facts(entries) {
  const dl = make("dl","facts");
  for (const [label,value,isHash] of entries) {
    const dd = make("dd");
    dd.append(isHash ? hashNode(value) : document.createTextNode(displayed(value)));
    append(dl,make("dt",null,label),dd);
  }
  return dl;
}
function badge(snapshot) {
  const [label,style] = statusView(snapshot);
  return testId(make("span","status-badge "+style,label),"job-status");
}
function metric(label,value,id) {
  const strong = make("strong",null,value);
  if (id) testId(strong,id);
  return append(make("div","metric"),strong,make("span",null,label));
}
function progressBar(label,value,max,id) {
  const bar = make("progress");
  bar.max = max;
  bar.value = value;
  bar.setAttribute("aria-label",label);
  if (id) testId(bar,id);
  return bar;
}
function sectionTitle(text) { return make("h4",null,text); }

function progressPanel(job) {
  const snapshot = job.snapshot || {};
  const queue = snapshot.state || {};
  const status = queue.status;
  const progress = progressView(snapshot);
  const panel = make("section","progress-panel");
  const active = status === "running";
  const label = ({
    queued: "Waiting in queue · no active encoder",
    paused: "Paused in queue · no active encoder",
    cancelled: "Cancelled before claim · no active encoder",
    "cancel-requested": "Cancellation requested · stop not confirmed",
    "review-required": reviewReasons[snapshot.reviewReason] || "Operator review required",
    "candidate-completed": completedEvidence(snapshot) ? "Candidate-only receipt accepted" : "Completion evidence unavailable"
  })[status] || (active ? progress.label || "Claim active · measured progress unavailable" : "No measured progress available");
  append(panel,testId(make("p","phase-label",label),"job-phase"));
  if (progress.label && progress.label !== label)
    append(panel,make("p","progress-caption","Last reported phase: "+progress.label));
  const simulated = state.mode === "invented-queue";
  if (progress.milestones) {
    const { value,max } = progress.milestones;
    append(panel,append(make("div","progress-line"),make("span","muted","Verification milestones"),
      testId(make("strong",null,value+" / "+max),"job-milestones")),
      progressBar("Reported verification milestones",value,max,"job-milestone-bar"),
      make("p","progress-caption", (simulated?"Simulated progress · ":"")+
        "Milestones are reported steps, not elapsed time or overall ETA."));
  } else {
    append(panel,make("p","progress-caption","No milestone measurements reported."));
  }
  if (progress.frames) {
    const { value,max } = progress.frames;
    append(panel,append(make("div","progress-line"),make("span","muted","Encoded frames"),
      testId(make("strong",null,integer(value)+" / "+integer(max)),"job-frames")),
      progressBar("Reported encoded frames",value,max,"job-frame-bar"));
  }
  const metrics = make("div","metrics");
  if (progress.phase === "encoding") {
    append(metrics,metric(active?"Measured FPS":"Last reported FPS",progress.fps === null?"Unavailable":progress.fps.toFixed(1),"job-fps"),
      metric(active?"Encode-only ETA":"Last encode-only ETA",formatDuration(progress.eta),"job-eta"));
  }
  if (progress.bytes) {
    append(metrics,metric("Candidate bytes",formatBytes(progress.bytes.value),"job-candidate-bytes"),
      metric("Source byte limit",formatBytes(progress.bytes.max),"job-source-limit"));
  }
  if (metrics.childNodes.length) append(panel,metrics);
  if (progress.phase === "encoding")
    append(panel,make("p","history-note","Encode ETA excludes verification and publication. Candidate size is a limit, not progress."));
  if (progress.milestones?.value === 11 && !completedEvidence(snapshot))
    append(panel,make("p","history-note","11 / 11 telemetry does not establish a completed receipt."));
  if (!active && progress.phase)
    append(panel,make("p","history-note","Historical telemetry · no active progress claim."));
  const actions = allowedActions(state.mode,snapshot,online&&!busy&&typeof state.controlToken==="string"&&state.controlToken.length>0);
  // Keep controls visible but disabled while an action is pending or state is stale.
  const permitted = allowedActions(state.mode,snapshot,true);
  if (permitted.length) {
    const controls = make("div","controls");
    for (const action of permitted) {
      const button = make("button",action==="cancel"?"danger":action==="resume"?"primary":"",
        action==="cancel"&&status==="running"?"Request cancel":actionLabels[action]);
      button.type="button";
      button.dataset.action=action;
      button.disabled=!actions.includes(action);
      button.addEventListener("click",()=>control(job,action));
      append(controls,button);
    }
    append(panel,controls);
    append(panel,make("p","control-note",status==="running"?
      "Running work cannot pause or resume. Cancellation requests a stop; it does not confirm one.":
      "Queue-only control · does not start an encoder or modify any source."));
  } else {
    append(panel,make("p","control-note",state.mode==="native-evidence"?
      "Read-only native evidence. No controls available.":
      status==="cancel-requested"?"Waiting for confirmed disposition · no retry or active pause":
      status==="review-required"?"Review required · no automatic retry":
      "No queue controls available for this state."));
  }
  return panel;
}

function reviewPanel(job) {
  const snapshot=job.snapshot||{};
  const queue=snapshot.state||{};
  const claim=snapshot.claim;
  const command=job.command||claim?.command;
  const review=command?.sourceReview?.review;
  const panel=make("section","review-panel");
  append(panel,sectionTitle("Immutable review"),facts([
    ["Profile",profileLabel(job.profile)],
    ["Evidence origin",state.mode==="invented-queue"?"Invented structural fixture (not native proof)":"Historical generated native evidence (not fresh media inspection)"],
    ["Revision",integer(queue.revision)],
    ["Last contact",utc(snapshot.lastContactUtc)],
    ["Job ID",job.jobId,true]
  ]));
  const detail=make("details");
  detail.dataset.detail="immutable";
  append(detail,make("summary",null,"Approved command & source digests"),facts([
    ["Source SHA-256",job.sourceSha256,true],
    ["Command SHA-256",job.commandSha256,true],
    ["Source proof SHA-256",job.sourceProofSha256,true],
    ["Exact profile",job.profile,true],
    ["Approval ID",queue.approvalId,true],
    ["Grant ID",queue.grantId,true],
    ["Worker ID",queue.workerId,true]
  ]));
  if (claim) append(detail,facts([
    ["Claim ID",claim.claimId,true],
    ["Claimed",utc(claim.claimedUtc)],
    ["Expires",utc(claim.expiresUtc)]
  ]));
  if (command) append(detail,facts([
    ["Source root",review?.source?.rootId],
    ["Source relative path",review?.source?.relativePath],
    ["Source bytes",formatBytes(review?.source?.observation?.bytes)],
    ["Source identity",review?.source?.observation?.identity,true],
    ["Staging root",command.targetRootId],
    ["Source asset / copy",present(review?.sourceAssetId)&&present(review?.sourceCopyId)?
      review.sourceAssetId+" / "+review.sourceCopyId:"Unavailable"],
    ["Original languages",Array.isArray(review?.originalLanguages)?review.originalLanguages.join(", "):"Unavailable"],
    ["Editorial clock policy",command.sourceReview?.editorialClockPolicy??"Strict · no editorial clock omission"],
    ["DTS duration policy",command.dtsDurationPolicy??"Strict · no duration normalization"]
  ]));
  const tracks=review?.tracks;
  if (Array.isArray(tracks)&&tracks.length) {
    append(detail,make("p","history-note","Reviewed tracks"));
    const list=make("ul","track-list");
    for (const track of tracks) append(list,make("li",null,
      "Stream "+displayed(track.index)+" · "+displayed(track.language)+" · "+displayed(track.role)));
    append(detail,list);
  }
  append(panel,detail);
  return panel;
}
function evidencePanel(job) {
  const snapshot=job.snapshot||{};
  const complete=snapshot.completedCandidate;
  const quarantined=snapshot.quarantinedResult;
  if (completedEvidence(snapshot)) {
    const section=testId(make("section","evidence accepted"),"completed-evidence");
    const candidate=complete.candidate;
    append(section,sectionTitle(state.mode==="native-evidence"?"Accepted native staging evidence":"Invented candidate receipt"),
      make("p",null,state.mode==="native-evidence"?
        "Historical generated candidate-only receipt. This page does not re-inspect current media bytes. Not archive eligible, not catalog media, and no source replacement or deletion authorized.":
        "Invented test receipt. This does not establish an actual encode or media verification."),
      facts([
        ["Candidate relative path",candidate?.relativePath],
        ["Staging root",candidate?.rootId],
        ["Candidate bytes",formatBytes(candidate?.observation?.bytes)],
        ["Candidate SHA-256",candidate?.sha256,true],
        ["Signed receipt SHA-256",complete.signedReceiptSha256,true],
        ["Native result SHA-256",complete.nativeResultSha256,true],
        ["Proposal SHA-256",complete.proposalSha256,true],
        ["Pairing SHA-256",complete.pairingSha256,true],
        ["Authorization SHA-256",complete.authorizationSha256,true],
        ["Accepted",utc(complete.acceptedUtc)],
        ["Archive eligible","False"],["Executable","False"]
      ]));
    return section;
  }
  if (quarantined) {
    const section=testId(make("section","evidence warning"),"quarantined-evidence");
    append(section,sectionTitle("Unverified proposal · review required"),
      make("p",null,"A correlated proposal is not independently accepted native candidate evidence. No source or archive authorization."),
      facts([
        ["Proposal SHA-256",quarantined.proposalSha256,true],
        ["Claimed candidate SHA-256",quarantined.proposal?.candidate?.sha256,true],
        ["Received",utc(quarantined.receivedUtc)]
      ]));
    return section;
  }
  if (snapshot.state?.status==="candidate-completed"||complete) {
    return append(make("section","evidence warning"),sectionTitle("Completion evidence inconsistent"),
      make("p",null,"Do not use this candidate. Valid candidate-only acceptance evidence is unavailable."));
  }
  if (snapshot.reviewReason) {
    return append(make("section","evidence warning"),sectionTitle("Review required"),
      make("p",null,reviewReasons[snapshot.reviewReason]||displayed(snapshot.reviewReason)));
  }
  return null;
}
function jobCard(job) {
  const card=testId(make("article","job-card"),"qualification-job");
  card.dataset.jobId=String(job.jobId);
  const title=append(make("div","job-title"),make("h3",null,displayed(job.sourceLabel)),
    make("p",null,profileLabel(job.profile)));
  append(card,append(make("header"),title,badge(job.snapshot)),
    append(make("div","job-content"),progressPanel(job),reviewPanel(job)));
  const evidence=evidencePanel(job);
  if (evidence) append(card,evidence);
  return card;
}
function showMessage(text,error=false) {
  const node=$("message");
  node.hidden=!text;
  node.textContent=text||"";
  node.classList.toggle("error",error);
}
function render() {
  const refresh=$("refresh");
  refresh.disabled=refreshing||busy;
  $("connection").textContent=online?refreshing?"Refreshing…":"Connected":"Disconnected · last state only";
  $("connection").classList.toggle("offline",!online);
  if (!state) return;
  const native=state.mode==="native-evidence";
  const modeBadge=$("mode-badge");
  modeBadge.textContent=native?"Native evidence · read-only":"Invented queue";
  modeBadge.classList.toggle("native",native);
  $("mode-label").textContent=displayed(state.label);
  const notice=$("mode-notice");
  notice.classList.toggle("native",native);
  notice.replaceChildren(make("strong",null,native?"Read-only native qualification evidence. ":"Invented queue simulation. "),
    document.createTextNode(native?
      "Historical generated staging-only receipt evidence; this page does not inspect current media bytes. No real encode can be launched, and no source, catalog, or archive action is authorized.":
      "Simulated progress and queue controls only. No real encode, source changes, catalog import, or archive authorization."));
  const jobs=state.jobs;
  const pending=jobs.filter(j=>["queued","paused"].includes(j.snapshot?.state?.status)).length;
  const active=jobs.filter(j=>["running","cancel-requested"].includes(j.snapshot?.state?.status)).length;
  const accepted=jobs.filter(j=>completedEvidence(j.snapshot)).length;
  const review=jobs.filter(j=>j.snapshot?.state?.status==="review-required").length;
  const summary=$("summary");
  summary.replaceChildren(...[
    [pending,"Pending / paused"],[active,"Active / cancel requested"],[review,"Review required"],[accepted,native?"Candidate receipts accepted":"Invented receipts"]
  ].map(([count,label])=>append(make("div","summary-tile"),make("span","number",count),make("span","label",label))));
  $("job-count").textContent=jobs.length+" "+(jobs.length===1?"job":"jobs");
  const list=$("job-list");
  // Preserve keyboard location and expanded evidence while polling or refreshing.
  const selected=document.activeElement;
  const focusedCard=selected?.closest?.("[data-job-id]")?.dataset.jobId;
  const focusedAction=selected?.dataset?.action;
  const focusedDetail=selected?.closest?.("details")?.dataset.detail;
  const open=new Set([...list.querySelectorAll("details[open]")].map(d=>d.closest("[data-job-id]").dataset.jobId+":"+d.dataset.detail));
  list.replaceChildren(...(jobs.length?jobs.map(jobCard):[make("p","empty","No candidate jobs reported.")]));
  for (const detail of list.querySelectorAll("details")) {
    if (open.has(detail.closest("[data-job-id]").dataset.jobId+":"+detail.dataset.detail)) detail.open=true;
  }
  if (focusedCard) {
    const card=[...list.querySelectorAll("[data-job-id]")].find(c=>c.dataset.jobId===focusedCard);
    const candidate=focusedAction?[...card?.querySelectorAll("[data-action]")||[]].find(b=>b.dataset.action===focusedAction):
      focusedDetail?[...card?.querySelectorAll("details")||[]].find(d=>d.dataset.detail===focusedDetail)?.querySelector("summary"):null;
    if (candidate&&!candidate.disabled) candidate.focus({preventScroll:true});
  }
}
async function fetchTimed(url,options) {
  const controller=new AbortController();
  const timeout=setTimeout(()=>controller.abort(),12000);
  try { return await fetch(url,{...options,signal:controller.signal,credentials:"same-origin",cache:"no-store"}); }
  finally { clearTimeout(timeout); }
}
function validState(value) {
  return value && validMode(value.mode) && typeof value.label==="string" && Array.isArray(value.jobs) &&
    value.jobs.every(j=>j && typeof j.jobId==="string" && typeof j.sourceLabel==="string" && j.snapshot?.state);
}
async function refreshState({force=false,manual=false}={}) {
  if (refreshing||busy&&!force) return;
  const generation=++loadGeneration;
  refreshing=true;
  let finishRefresh;
  refreshSettled=new Promise(resolve=>{finishRefresh=resolve;});
  $("refresh").disabled=true;
  try {
    const response=await fetchTimed("/api/state",{headers:{Accept:"application/json"}});
    if (!response.ok) throw new Error("HTTP "+response.status);
    const value=await response.json();
    if (!validState(value)) throw new Error("Invalid qualification state");
    if (generation!==loadGeneration) return;
    const fingerprint=JSON.stringify(value);
    const changed=!online||fingerprint!==stateFingerprint;
    state=value; online=true; stateFingerprint=fingerprint;
    if (manual) showMessage("State refreshed.");
    if(changed||force||manual) render();
  } catch {
    if (generation!==loadGeneration) return;
    online=false;
    showMessage("Could not load current qualification state. Queue controls are disabled until a refresh succeeds.",true);
    if (!state) $("job-list").replaceChildren(make("p","empty","Qualification state unavailable. Use Refresh to retry."));
    render();
  } finally {
    refreshing=false;
    finishRefresh();
    $("refresh").disabled=busy;
    $("connection").textContent=online?"Connected":"Disconnected · last state only";
  }
}
async function control(job,action) {
  if(busy)return;
  if(refreshing)await refreshSettled;
  if(busy||!online||!state||state.mode!=="invented-queue"||
    typeof state.controlToken!=="string"||!state.controlToken||
    !allowedActions(state.mode,job.snapshot,true).includes(action))return;
  const current=state.jobs.find(row=>row.jobId===job.jobId);
  if(!current||current.snapshot.state.revision!==job.snapshot.state.revision||
    !allowedActions(state.mode,current.snapshot,true).includes(action)){
    showMessage("Queue state changed during refresh. Review the current status before requesting control.",true);
    return;
  }
  busy=true;
  render();
  let success=false,errorText="";
  try {
    const response=await fetchTimed("/api/jobs/"+encodeURIComponent(job.jobId)+"/control",{
      method:"POST",headers:{Accept:"application/json","Content-Type":"application/json",
        "X-Qualification-Control":state.controlToken},
      body:JSON.stringify({expectedRevision:job.snapshot.state.revision,action})
    });
    if(response.ok) success=true;
    else if(response.status===409) errorText="State changed before the action was applied. Refreshing the current revision.";
    else errorText="Control was refused (HTTP "+response.status+"). Refreshing current state.";
  } catch {
    errorText="Control outcome is unknown. Refreshing current state; no automatic retry.";
  }
  busy=false;
  await refreshState({force:true});
  render();
  if(errorText)showMessage(errorText,true);
  else if(success&&online)showMessage("Queue state refreshed after "+action+" request.");
}
$("refresh").addEventListener("click",()=>refreshState({manual:true}));
void refreshState();
setInterval(()=>{
  if(document.visibilityState!=="hidden"&&state?.mode==="invented-queue"&&!busy&&!refreshing)void refreshState();
},3000);
