"use strict";
const { chromium } = require("playwright-core");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const crypto = require("node:crypto");
const path = require("node:path");
const digest = b => crypto.createHash("sha256").update(b).digest("hex");
const hash = s => /^[a-f0-9]{64}$/.test(s);
const id = s => /^[a-f0-9]{32}$/.test(s);
const ok = (v, label) => assert.ok(v, label);
let phase = "input";
(async () => {
  const raw = fs.readFileSync(0, "utf8");
  ok(raw.length < 8192, "bounded input");
  const a = JSON.parse(raw);
  ok(["selection", "start", "candidate-terminal", "promotion-approve", "promotion-completed", "promotion-cancelled"].includes(a.mode), "mode");
  ok(Number.isInteger(a.port) && a.port > 1024 && a.port <= 65535, "port");
  ok(path.isAbsolute(a.scratch) && /^library-installed-review-access-ci-[a-f0-9]{32}$/.test(path.basename(a.scratch)), "generated scope");
  const origin = "http://127.0.0.1:" + a.port;
  const browser = await chromium.launch({ channel: "chrome", headless: true, chromiumSandbox: true, args: ["--no-proxy-server", "--disable-background-networking"] });
  let result;
  try {
    const context = await browser.newContext({ acceptDownloads: true, viewport: {width: 1440, height: 1000}, locale: "en-US" });
    const page = await context.newPage();
    page.setDefaultTimeout(15000);
    const mutations = [], external = [];
    page.on("request", request => {
      const u = new URL(request.url());
      if (u.protocol === "http:" || u.protocol === "https:") {
        if (u.origin !== origin) external.push(true);
        if (u.origin === origin && u.pathname.startsWith("/api/") && request.method() !== "GET")
          mutations.push({ path: u.pathname, method: request.method(), body: request.postDataJSON() });
      }
    });
    phase = "navigate";
    await page.goto(origin + "/", {waitUntil:"domcontentloaded"});
    ok(new URL(page.url()).origin === origin, "exact origin");
    const responseFor = (route, method = "POST") => page.waitForResponse(r => new URL(r.url()).origin === origin && new URL(r.url()).pathname === route && r.request().method() === method);
    const save = async (locator) => {
      const bytes = await locator.screenshot({animations:"disabled",timeout:15000});
      const file = path.join(a.scratch,a.mode+".png");
      fs.writeFileSync(file,bytes,{flag:"wx"});
      return digest(bytes);
    };
    const download = async (button, expectedName, dest) => {
      const pending = page.waitForEvent("download");
      await button.click();
      const d = await pending;
      ok(d.suggestedFilename() === expectedName, "exact download name");
      const file = await d.path();
      ok(file && !(await d.failure()), "download completed");
      const bytes = fs.readFileSync(file);
      ok(bytes.length > 0 && bytes.length <= 65536, "bounded download");
      fs.copyFileSync(file,path.join(a.scratch,dest),fs.constants.COPYFILE_EXCL);
      return digest(bytes);
    };
    const selectSource = async () => {
      ok(Number.isSafeInteger(a.copyId) && a.copyId > 0, "copy id");
      await page.getByRole("button",{name:"Media review",exact:true}).click();
      const select = page.getByLabel("Catalog file (current page)");
      await select.selectOption(String(a.copyId));
      ok((await select.locator("option:checked").textContent()).trim() === "invented.mkv", "generated source");
    };
    if (a.mode === "selection") {
      phase = "selection";
      await selectSource();
      const inspect = responseFor("/api/review-scan/copies/"+a.copyId,"GET");
      await page.getByRole("button",{name:"Inspect read-only",exact:true}).click();
      const observation = await inspect;
      ok(observation.ok(), "inspect response");
      const data = await observation.json();
      ok(data.evidence.scanId === a.scanId && data.evidence.copyId === a.copyId && data.evidence.assetId === a.assetId && data.evidence.candidateSelectionAvailable, "exact observation");
      await page.getByLabel(/Original language override/).fill("eng");
      await page.getByLabel("Language for stream 1").fill("eng");
      await page.getByLabel("Role for stream 1").selectOption("main");
      await page.getByLabel("Language for stream 2").fill("eng");
      const card = page.getByTestId("candidate-selection-review");
      await card.getByLabel("Full-title profile").selectOption(a.profile);
      await card.getByRole("checkbox").check();
      const selectedResponse = responseFor("/api/media/candidate-selection");
      await card.getByRole("button",{name:"Prepare full-title selection"}).click();
      const selected = await selectedResponse;
      ok(selected.ok(), "selection response");
      const data2 = await selected.json();
      ok(hash(data2.selectionSha256) && data2.selection.eligibility === "whole-title-proof-required" && data2.selection.executable === false && data2.selection.archiveEligible === false, "advisory source selection");
      const resultCard = card.getByTestId("candidate-selection-result");
      await resultCard.getByText(data2.selectionSha256,{exact:true}).waitFor();
      const verify = responseFor("/api/media/candidate-selection/verify");
      const sha = await download(resultCard.getByRole("button",{name:"Download exact selection JSON"}),"library-candidate-selection-"+data2.selectionSha256+".json","rendered-source-selection.json");
      ok((await verify).ok() && sha === data2.selectionSha256 && digest(Buffer.from(data2.selectionJson)) === sha,"exact reverified download");
      ok(mutations.length === 2 && mutations[0].path === "/api/media/candidate-selection" && mutations[1].path === "/api/media/candidate-selection/verify", "exact selection mutations");
      const req=mutations[0].body;
      ok(req.copyId===a.copyId && req.assetId===a.assetId && req.profile===a.profile && req.expectedScanId===a.scanId && req.confirmSourceComplete===true &&
         JSON.stringify(req.originalLanguages)===JSON.stringify(["eng"]) &&
         JSON.stringify(req.tracks)===JSON.stringify([{index:1,language:"eng",role:"main"},{index:2,language:"eng",role:"subtitle"}]), "exact UI-reviewed invented track selection");
      result={selectionSha256:sha,screenshotSha256:await save(card)};
    } else if (a.mode === "start") {
      phase="start";
      ok(id(a.jobId) && hash(a.planSha) && hash(a.commandSha) && hash(a.selectionSha), "candidate ids");
      const card=page.getByTestId("qualification-job"), approval=page.getByTestId("full-title-approval");
      await approval.getByText(a.planSha,{exact:true}).waitFor();
      await approval.getByText(a.selectionSha,{exact:true}).waitFor();
      const button=card.getByRole("button",{name:"Start approved candidate",exact:true});
      await button.waitFor();
      const before=await save(approval);
      const route="/api/native-candidates/"+a.jobId+"/start";
      const posted=responseFor(route);
      await button.click();
      const response=await posted;
      ok(response.status()===202 && mutations.length===1 && mutations[0].path===route && mutations[0].body.commandSha256===a.commandSha && mutations[0].body.expectedRevision===a.revision,"one exact browser Start");
      await page.getByText("Start request accepted. Waiting for observed worker state and receipt.",{exact:true}).waitFor();
      result={screenshotSha256:before,accepted:true};
    } else if (a.mode === "candidate-terminal") {
      phase="candidate-terminal";
      ok(hash(a.receiptSha) && hash(a.candidateSha), "terminal digests");
      const box=page.getByTestId("completed-evidence");
      await box.getByText(a.receiptSha,{exact:true}).waitFor();
      await box.getByText(a.candidateSha,{exact:true}).waitFor();
      const review=page.getByTestId("staging-review-export");
      await review.getByRole("button",{name:"Download staging review JSON"}).waitFor();
      const code=review.locator("code").filter({hasText:/^[a-f0-9]{64}$/});
      const sha=(await code.textContent()).trim();
      ok(hash(sha),"staging review digest");
      const downloaded=await download(review.getByRole("button",{name:"Download staging review JSON"}),"library-staging-review-"+sha+".json","rendered-staging-review.json");
      ok(downloaded===sha && mutations.length===0,"exact read-only staging export");
      result={stagingReviewSha256:sha,screenshotSha256:await save(box)};
    } else {
      phase=a.mode;
      ok(hash(a.planSha),"promotion plan digest");
      await selectSource();
      const card=page.getByTestId("candidate-promotion-review");
      await card.getByText(a.planSha,{exact:true}).waitFor();
      ok((await card.textContent()).includes(a.destination),"exact destination");
      const approve=card.getByRole("button",{name:"Approve this exact promotion plan"});
      if(a.mode==="promotion-approve"){
        const posted=responseFor("/api/media/candidate-promotion/"+a.copyId+"/approve");
        await approve.click();
        const response=await posted;
        ok(response.status()===200 && mutations.length===1 && mutations[0].body.planSha256===a.planSha && mutations[0].body.expectedRevision===0,"one exact browser approval");
        await card.getByTestId("promotion-pending").waitFor();
        await card.getByTestId("promotion-no-start-review").waitFor();
        ok(await card.getByTestId("promotion-completed").count()===0 && await approve.count()===0,"not registered and no retry");
        result={approved:true,screenshotSha256:await save(card)};
      } else if(a.mode==="promotion-completed"){
        const completed=card.getByTestId("promotion-completed");
        await completed.getByText("New library copy registered",{exact:true}).waitFor();
        const dd=await completed.locator("dd").allTextContents();
        ok(dd.length===2 && dd[0]===String(a.outputAssetId) && dd[1]===String(a.outputCopyId),"exact registered asset/copy");
        ok(mutations.length===0 && await approve.count()===0,"read-only terminal");
        result={registered:true,screenshotSha256:await save(card)};
      } else {
        await card.getByTestId("promotion-cancelled-before-start").waitFor();
        ok(await card.getByTestId("promotion-completed").count()===0 && await approve.count()===0 && mutations.length===0,"cancelled with no output or retry");
        result={cancelled:true,screenshotSha256:await save(card)};
      }
    }
    ok(external.length===0,"unexpected external request");
    console.log(JSON.stringify({passed:true,mode:a.mode,mutationCount:mutations.length,...result}));
  } finally {await browser.close();}
})().catch(e=>{console.error("Rendered generated qualification refused: "+phase+" ("+String(e?.name||"Error").replace(/[^A-Za-z]/g,"")+")");process.exitCode=1;});
