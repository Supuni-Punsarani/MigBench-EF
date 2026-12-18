"use strict";
const $ = s => document.querySelector(s);
const $$ = s => [...document.querySelectorAll(s)];
const esc = s => String(s ?? "").replace(/[&<>"]/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));
const GLYPH = { Safe: "✓", LoudFailure: "✕", SilentDataChange: "≈", Unknown: "?" };
const NAME = { Safe: "Safe", LoudFailure: "Will fail", SilentDataChange: "Changes data", Unknown: "Cannot tell" };
const ORDER = ["LoudFailure", "SilentDataChange", "Unknown", "Safe"];
const chip = v => `<span class="chip ${esc(v)}">${GLYPH[v] || ""} ${esc(NAME[v] || v)}</span>`;
const alertBox = (kind, html) => `<div class="alert ${kind}" role="${kind === "error" ? "alert" : "status"}">${html}</div>`;
const when = t => t ? new Date(t).toLocaleString() : "";
const fileName = p => String(p || "").split(/[\\/]/).pop();
const plural = (n, one, many = one + "s") => `${n.toLocaleString()} ${n === 1 ? one : many}`;

async function api(url, opt = {}) {
  const r = await fetch(url, { ...opt, headers: { "X-MigProbe": "1", ...(opt.headers || {}) } });
  if (!r.ok) {
    let text = await r.text();
    if (r.status === 404 && !text) { $("#stale").hidden = false; text = "Restart the MigProbe program, then reload this page."; }
    try { const parsed = JSON.parse(text); if (typeof parsed === "string") text = parsed; } catch { }
    throw new Error(text || r.statusText);
  }
  return r.headers.get("content-type")?.includes("json") ? r.json() : r.text();
}
const post = (url, body) => api(url, { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(body) });

// ================================================================= tabs
const TABS = ["check", "history", "dashboard", "run", "results", "help"];
function show(tab) {
  $$("main > section").forEach(s => s.hidden = s.id !== "tab-" + tab);
  $$("#nav button").forEach(b => b.dataset.tab === tab ? b.setAttribute("aria-current", "page") : b.removeAttribute("aria-current"));
  if (tab === "check") demoLights();
  if (tab === "history") loadHistory();
  if (tab === "dashboard") { loadStatus(); loadDash(); }
  if (tab === "run") loadSets();
  if (tab === "results") loadResults();
  if (location.hash !== "#" + tab) window.history.replaceState(null, "", "#" + tab);
}
$$("#nav button").forEach(b => b.addEventListener("click", () => show(b.dataset.tab)));
window.addEventListener("hashchange", () => show(TABS.includes(location.hash.slice(1)) ? location.hash.slice(1) : "check"));

// ================================================================= check: steps
const state = { step: 1, project: null, request: null, report: null, checking: false };
const saved = (() => { try { return JSON.parse(localStorage.getItem("migprobe-form") || "{}"); } catch { return {}; } })();

function go(step) {
  state.step = step;
  [1, 2, 3].forEach(n => $("#step" + n).hidden = n !== step);
  $("#hero").hidden = $("#features").hidden = step !== 1;
  $$("#stepper li").forEach(li => {
    const n = +li.dataset.step;
    li.className = n === step ? "active" : n < step ? "done" : "";
    li.querySelector("b").textContent = n < step ? "✓" : n;
    li.querySelector("button").disabled = state.checking || (n === 2 && !projectOk()) || (n === 3 && !state.report && step !== 3);
  });
  window.scrollTo({ top: 0 });
}
$$("#stepper li").forEach(li => li.querySelector("button").addEventListener("click", () => go(+li.dataset.step)));
$$("[data-step-back]").forEach(b => b.addEventListener("click", () => go(+b.dataset.stepBack)));
$("#heroStart").addEventListener("click", () => { $("#project").focus(); $("#step1").scrollIntoView({ behavior: "smooth", block: "center" }); });

async function demoLights() {
  try {
    const s = await api("/api/status");
    const light = (ok, name) => `${name}: <b style="color:var(--${ok ? "safe" : "loud"}-ink)">${ok ? "● ready" : "● not running"}</b>`;
    $("#demoNote").innerHTML = `The demo is a small shop database on your Docker containers. ${light(s.sqlServer, "SQL Server")} · ${light(s.postgres, "PostgreSQL")}${s.sqlServer && s.postgres ? "" : " · start Docker Desktop"}`;
  } catch { }
}

// ================================================================= step 1: project
const projectOk = () => !!state.project && !state.project.blocked;
let inspectTimer = 0, inspectCount = 0;

async function inspect(path) {
  const run = ++inspectCount;
  const clean = path.trim().replace(/^"|"$/g, "");
  state.project = null; $("#to2").disabled = true; $("#project").classList.remove("invalid");
  if (!clean) { $("#projectInfo").innerHTML = ""; $("#sum1").textContent = "Which code"; return; }
  $("#projectInfo").innerHTML = `<p class="muted small">Reading the project…</p>`;
  try {
    const p = await api("/api/project-info?path=" + encodeURIComponent(clean));
    if (run !== inspectCount) return;
    p.blocked = p.problems.some(x => x.level === "error");
    state.project = p;
    renderProject();
  } catch (e) {
    if (run !== inspectCount) return;
    $("#project").classList.add("invalid");
    $("#projectInfo").innerHTML = alertBox("error", esc(e.message));
  }
}

function renderProject() {
  const p = state.project;
  const contexts = p.contexts || [];
  const kept = $("#context")?.value;
  const facts = [p.framework, ...(p.providers || []).map(x => x === "SqlServer" ? "SQL Server" : "PostgreSQL"),
    p.migrations.length ? plural(p.migrations.length, "migration") : null].filter(Boolean);
  $("#projectInfo").innerHTML = `
    <div class="project-card">
      <b>${p.blocked ? "⚠" : "✓"} ${esc(p.name)}</b><div class="small muted">${esc(p.path)}</div>
      <div class="facts">${facts.map(f => `<span class="fact">${esc(f)}</span>`).join("")}</div>
      ${contexts.length > 1 ? `<label class="field">This project has several DbContexts. Which one?<select id="context">${contexts.map(c => `<option>${esc(c)}</option>`).join("")}</select></label>` : ""}
      ${p.migrations.length ? `<details style="margin-top:8px"><summary class="small">Show migrations</summary><ul class="migs">${p.migrations.map(m => `<li><code>${esc(m.id)}</code></li>`).join("")}</ul></details>` : ""}
    </div>
    ${p.problems.map(x => alertBox(x.level === "error" ? "error" : x.level === "warning" ? "warn" : "info", esc(x.text))).join("")}
    ${p.blocked ? `<p class="small"><button type="button" class="link" id="anyway">Continue anyway</button></p>` : ""}`;
  if (kept && contexts.includes(kept)) $("#context").value = kept;
  $("#anyway")?.addEventListener("click", () => { p.blocked = false; go(2); });
  $("#to2").disabled = p.blocked;
  $("#sum1").textContent = p.name;
  if (p.providers?.length === 1) setProvider(p.providers[0]);
}

$("#project").addEventListener("input", e => { clearTimeout(inspectTimer); inspectTimer = setTimeout(() => inspect(e.target.value), 500); });
$("#project").addEventListener("keydown", e => { if (e.key === "Enter") { clearTimeout(inspectTimer); inspect(e.target.value); } });
$("#to2").addEventListener("click", () => projectOk() && go(2));

// ---- folder browser
const dlg = $("#browser");
const icon = name => `<svg width="17" height="17"><use href="#i-${name}"/></svg>`;
async function browse(folder) {
  try {
    const r = await api("/api/browse?folder=" + encodeURIComponent(folder || ""));
    $("#browsePath").value = r.folder;
    $("#upBtn").disabled = !r.parent; $("#upBtn").dataset.path = r.parent || "";
    $("#shortcuts").innerHTML = r.shortcuts.map(s => `<button type="button" class="item" data-dir="${esc(s.path)}">${icon(s.name.includes(":") ? "db" : "home")}${esc(s.name)}</button>`).join("");
    $("#entries").innerHTML =
      r.projects.map(p => `<button type="button" class="item proj" data-project="${esc(p.path)}">${icon("file")}${esc(p.name)}${p.hasMigrations ? " · has Migrations" : ""}</button>`).join("") +
      r.folders.map(f => `<button type="button" class="item" data-dir="${esc(f.path)}">${icon("folder")}${esc(f.name)}</button>`).join("") ||
      `<div class="empty">Nothing to show in this folder.</div>`;
    $("#browseNote").innerHTML = r.projects.length ? "Click the project file to choose it." : "Open folders until you see your <code>.csproj</code> file, then click it.";
    $("#entries").scrollTop = 0;
  } catch (e) { $("#browseNote").innerHTML = `<span style="color:var(--loud-ink)">${esc(e.message)}</span>`; }
}
$("#browse").addEventListener("click", () => { dlg.showModal(); browse($("#project").value.trim().replace(/^"|"$/g, "") || saved.folder); });
$("#closeBrowser").addEventListener("click", () => dlg.close());
$("#upBtn").addEventListener("click", e => browse(e.currentTarget.dataset.path));
$("#browsePath").addEventListener("keydown", e => { if (e.key === "Enter") { e.preventDefault(); browse(e.target.value); } });
dlg.addEventListener("click", e => {
  const b = e.target.closest("button.item");
  if (!b) return;
  if (b.dataset.dir !== undefined) return browse(b.dataset.dir);
  $("#project").value = b.dataset.project; saved.folder = $("#browsePath").value; remember(); dlg.close(); inspect(b.dataset.project);
});

// ================================================================= step 2: database
const provider = () => $("input[name=provider]:checked").value;
let mode = saved.mode === "paste" ? "paste" : "form";
let trustTouched = false;
const HINTS = {
  SqlServer: "Server=myserver,1433;Database=MyShop;User ID=…;Password=…;TrustServerCertificate=True",
  PostgreSql: "Host=myserver;Port=5432;Database=myshop;Username=…;Password=…"
};
const FIELDS = ["server", "port", "database", "user"];

function setProvider(value) {
  $(`input[name=provider][value=${value}]`).checked = true;
  updateForm();
}
function updateForm() {
  const sql = provider() === "SqlServer";
  $("#authRow").hidden = $("#trustRow").hidden = !sql;
  const windows = sql && $("#auth").value === "windows";
  $$(".cred").forEach(x => x.hidden = windows);
  $("#port").placeholder = sql ? "e.g. 1433" : "5432";
  $("#portHint").hidden = !(sql && mode === "form" && !$("#port").value.trim() && /^(localhost|127\.0\.0\.1|\.)$/i.test($("#server").value.trim()));
  $("#connHint").textContent = "Example: " + HINTS[provider()];
  $("#modeForm").hidden = mode !== "form"; $("#modePaste").hidden = mode !== "paste";
  $$(".mode button").forEach(b => b.setAttribute("aria-pressed", b.dataset.mode === mode));
  if (!trustTouched) $("#trust").checked = /^(localhost|127\.0\.0\.1|\.|\(local\)|\(localdb\).*)($|[\\,])/i.test($("#server").value.trim());
}
function remember() {
  const data = { project: $("#project").value, folder: saved.folder, provider: provider(), mode };
  FIELDS.forEach(f => data[f] = $("#" + f).value);
  localStorage.setItem("migprobe-form", JSON.stringify(data));
}
const dbChanged = () => { $("#testResult").innerHTML = ""; $("#sum2").textContent = "Which data"; $$(".invalid").forEach(x => x.id !== "project" && x.classList.remove("invalid")); };

$$("input[name=provider]").forEach(r => r.addEventListener("change", () => { dbChanged(); updateForm(); }));
$$(".mode button").forEach(b => b.addEventListener("click", () => { mode = b.dataset.mode; dbChanged(); updateForm(); }));
$("#step2").addEventListener("input", () => { dbChanged(); updateForm(); });
$("#auth").addEventListener("change", updateForm);
$("#trust").addEventListener("change", () => trustTouched = true);
const reveal = (input, button) => $(button).addEventListener("click", e => {
  const on = $(input).type === "password"; $(input).type = on ? "text" : "password"; e.target.textContent = on ? "Hide" : "Show";
});
reveal("#password", "#showPw"); reveal("#conn", "#showConn");

/** The database part of a request, or null after marking what is missing. */
function database() {
  $$("#step2 .invalid").forEach(x => x.classList.remove("invalid"));
  const missing = [];
  const need = (id, label) => { if (!$("#" + id).value.trim()) { $("#" + id).classList.add("invalid"); missing.push(label); } };
  if (mode === "paste") need("conn", "the connection string");
  else {
    need("server", "the server"); need("database", "the database name");
    if (!(provider() === "SqlServer" && $("#auth").value === "windows")) { need("user", "the user name"); need("password", "the password"); }
    if ($("#port").value.trim() && !/^\d{1,5}$/.test($("#port").value.trim())) { $("#port").classList.add("invalid"); missing.push("a port that is a number"); }
  }
  if (missing.length) {
    $("#testResult").innerHTML = alertBox("error", "Still needed: " + esc(missing.join(", ")) + ".");
    $("#step2 .invalid")?.focus();
    return null;
  }
  if (mode === "paste") return { provider: provider(), connection: $("#conn").value };
  return {
    provider: provider(),
    fields: { server: $("#server").value, port: $("#port").value, database: $("#database").value, auth: $("#auth").value,
      user: $("#user").value, password: $("#password").value, trustCertificate: $("#trust").checked }
  };
}

function explain(message) {
  const map = [
    [/Login failed|password authentication failed|28P01|18456/i, "The server refused the user name or password."],
    [/certificate|SSL Provider|trust relationship/i, "The server's certificate is not trusted. For a local or test server, tick “Trust the server certificate”."],
    [/Cannot open database|database .* does not exist|3D000/i, "That database was not found on the server, or this user may not open it."],
    [/network-related|server was not found|actively refused|Connection refused|No such host|Failed to connect|timeout|timed out|not known/i, "The server could not be reached. Check the server name and port, and that it is running."],
    [/no EF Core migrations/i, "This project has no migrations. Choose the project that contains the Migrations folder."],
    [/several contexts/i, "The project has more than one DbContext. Choose which one in step 1."],
    [/constructor that takes DbContextOptions/i, "The DbContext needs a public constructor that takes DbContextOptions<YourContext>."],
    [/did not build/i, "The project did not build. Fix the build errors shown in the technical log, then try again."],
    [/demo database could not be created/i, "The demo database could not be created. Start Docker Desktop and try again."]];
  const hit = map.find(([re]) => re.test(message || ""));
  const local = provider() === "SqlServer" && mode === "form" && !$("#port").value.trim() && /Login failed|18456/i.test(message || "");
  return `<b>${esc(hit ? hit[1] : "That did not work.")}</b><p class="small muted">${esc(message)}</p>` +
    (local ? `<p class="small">With no port, a SQL Server installed on the computer may answer instead of your Docker or remote one. If you use Docker, enter port <b>1433</b>.</p>` : "");
}

function migrationsForContext() {
  const context = $("#context")?.value;
  return (state.project?.migrations || []).filter(m => !context || !m.context || m.context === context).map(m => m.id);
}

$("#testBtn").addEventListener("click", async () => {
  const db = database();
  if (!db) return;
  remember();
  $("#testBtn").disabled = true; $("#testResult").innerHTML = `<p class="muted small">Connecting…</p>`;
  try {
    const r = await post("/api/test-connection", { ...db, migrations: migrationsForContext() });
    if (!r.ok) { $("#testResult").innerHTML = alertBox("error", explain(r.message)); return; }
    const pending = r.pending.length, known = migrationsForContext().length;
    let html = alertBox("ok", `<b>Connected to ${esc(r.database)}</b><p class="small">${esc(r.server)} · ${plural(r.tables, "table")} · ${plural(r.applied, "migration")} already applied</p>` +
      (known ? (pending ? `<p><b>${plural(pending, "pending migration")} to check:</b> ${r.pending.map(x => `<code>${esc(x)}</code>`).join(" ")}</p>`
        : `<p>Nothing is pending: this database already has every migration in the project.</p>`) : ""));
    if (!r.history) html += alertBox("warn", "This database has no EF migration history table, so every migration counts as pending. Check that it is the right database.");
    if (r.canWrite) html += alertBox("warn", "This login is allowed to write. MigProbe only reads, but a read-only login is safer (see Help).");
    $("#testResult").innerHTML = html;
    $("#sum2").textContent = r.database;
  } catch (e) { $("#testResult").innerHTML = alertBox("error", esc(e.message)); }
  finally { $("#testBtn").disabled = false; }
});

$("#step2").addEventListener("submit", e => {
  e.preventDefault();
  const db = database();
  if (!db) return;
  if (!state.project) return go(1);
  remember();
  $("#sum2").textContent = db.fields?.database || "Pasted connection";
  startCheck({ ...db, project: state.project.path, context: $("#context")?.value || null, demo: null });
});

// ================================================================= step 3: run and result
function phase(n) { [1, 2, 3].forEach(i => $("#ph" + i).className = i < n ? "done" : i === n ? "now" : ""); }
function lockButtons(on) { state.checking = on; $$("[data-demo], #checkBtn, #testBtn").forEach(b => b.disabled = on); }

async function startCheck(body) {
  if (state.checking) return;
  state.request = body; state.report = null;
  lockButtons(true); go(3);
  $("#report").innerHTML = ""; $("#checkMsg").innerHTML = "";
  $("#running").hidden = false; $("#logCard").hidden = false; $("#logCard").open = false; $("#checkLog").textContent = "";
  $("#sum3").textContent = "Checking…";
  phase(1);
  try { const r = await post("/api/check", body); follow(r.id, 0); }
  catch (e) { failed(e.message); }
}
function failed(message) {
  lockButtons(false); go(3);
  $("#running").hidden = true; $("#sum3").textContent = "Not completed";
  $("#checkMsg").innerHTML = `<div class="card">${alertBox("error", explain(message))}
    <div class="actions"><button class="btn" id="backBtn">Change the inputs</button><span class="spacer"></span><button class="btn primary" id="retryBtn">Try again</button></div></div>`;
  $("#backBtn").addEventListener("click", () => go(state.request?.demo ? 1 : 2));
  $("#retryBtn").addEventListener("click", () => startCheck(state.request));
}
async function follow(id, from) {
  let job;
  try { job = await api(`/api/jobs/${id}?from=${from}`); }
  catch { return setTimeout(() => follow(id, from), 2000); }
  if (job.lines.length) {
    $("#checkLog").textContent += job.lines.join("\n") + "\n";
    if (job.lines.some(l => l.startsWith("Step 2 of 2") || l.startsWith("Preparing the demo"))) phase(2);
  }
  if (job.status === "running") return setTimeout(() => follow(id, job.next), 700);
  if (job.status === "done" && job.result) { phase(4); lockButtons(false); $("#running").hidden = true; renderReport(job.result); go(3); }
  else failed(job.error);
}
$$("[data-demo]").forEach(b => b.addEventListener("click", () => startCheck({ provider: provider(), demo: b.dataset.demo })));

// ---- the answer
function headline(r) {
  if (!r.migrations?.length) return { verdict: "Safe", title: "Nothing to apply", text: "The database already has every migration in the project." };
  const rows = v => (r.findings || []).filter(f => f.outcome === v).reduce((a, f) => a + (f.rows || 0), 0);
  const n = v => rows(v);
  return {
    Safe: { verdict: "Safe", title: "Safe to apply", text: "Nothing in the current data conflicts with this migration." },
    LoudFailure: { verdict: "LoudFailure", title: "This migration will fail", text: n("LoudFailure") ? `${plural(n("LoudFailure"), "row")} in your data would make the database stop it with an error.` : "The database would stop it with an error." },
    SilentDataChange: { verdict: "SilentDataChange", title: "This migration will change your data", text: `It would succeed without any error, but ${n("SilentDataChange") ? plural(n("SilentDataChange"), "stored value") : "some stored values"} would be altered or lost.` },
    Unknown: { verdict: "Unknown", title: "MigProbe cannot tell", text: "Part of this migration is outside what it can judge. Review that part by hand before applying." }
  }[r.verdict];
}

function finding(f) {
  const cut = f.reason.indexOf(": ");
  const where = cut > 0 ? f.reason.slice(0, cut) : "", detail = cut > 0 ? f.reason.slice(cut + 2) : f.reason;
  return `<article class="card finding ${esc(f.outcome)}" data-outcome="${esc(f.outcome)}">
    <div class="finding-head">${chip(f.outcome)}<h3>${esc(f.title)}</h3>${f.rows ? `<span class="rowcount">${plural(f.rows, "row")}</span>` : ""}</div>
    <div class="where">${where ? `<b>${esc(where)}</b><br>` : ""}${esc(detail)}</div>
    <div class="explain"><div><b>What it means</b>${esc(f.meaning)}</div><div><b>What to do</b>${esc(f.action)}</div></div></article>`;
}

function renderReport(r) {
  state.report = r;
  const none = !r.migrations?.length;
  const h = headline(r);
  const findings = [...(r.findings || [])].sort((a, b) => ORDER.indexOf(a.outcome) - ORDER.indexOf(b.outcome));
  const of = v => findings.filter(f => f.outcome === v);
  const problems = findings.filter(f => f.outcome !== "Safe"), passed = of("Safe");
  const tile = (v, label) => {
    const list = of(v), rows = list.reduce((a, f) => a + (f.rows || 0), 0);
    return `<button type="button" class="tile" data-filter="${v}" aria-pressed="false" ${list.length ? "" : "disabled"}>
      <span class="label"><span class="dot ${v}"></span>${label}</span><b>${list.length}</b><small>${v === "Safe" ? "no problem found" : rows ? plural(rows, "row") + " affected" : list.length ? "see below" : "none"}</small></button>`;
  };
  const steps = [
    of("LoudFailure").length ? `<b>Fix what blocks it</b> (${plural(of("LoudFailure").length, "item")} marked “Will fail”): clean the data or change the migration.` : null,
    of("SilentDataChange").length ? `<b>Decide about changed data</b>: ${plural(of("SilentDataChange").length, "change")} would happen without any error. Keep a backup of those values if they matter.` : null,
    of("Unknown").length ? `<b>Review by hand</b> the parts marked “Cannot tell”, or try them on a copy.` : null,
    problems.length ? `<b>Check again</b>, then apply with your usual process.` : `<b>Apply with your usual process</b>, and keep your normal backup. Check again if the data has changed since.`
  ].filter(Boolean);

  $("#report").innerHTML = `
    <div class="verdict ${h.verdict}" role="status"><div class="icon" aria-hidden="true">${GLYPH[h.verdict]}</div>
      <div><h2>${esc(h.title)}</h2><p>${esc(h.text)}</p></div></div>
    ${findings.length && !none ? `<div class="tiles">${tile("LoudFailure", "Will fail")}${tile("SilentDataChange", "Changes data")}${tile("Unknown", "Cannot tell")}${tile("Safe", "Passed")}</div>` : ""}
    <div id="findings">${problems.map(finding).join("")}
      ${passed.length ? `<details class="card" id="passed"><summary>${plural(passed.length, "check")} found no problem</summary>${passed.map(finding).join("")}</details>` : ""}</div>
    ${none ? "" : `<div class="card next"><h2>What to do next</h2><ol>${steps.map(s => `<li>${s}</li>`).join("")}</ol></div>`}
    ${r.script ? `<details class="card"><summary>The SQL that EF Core would run</summary><pre class="sql">${esc(r.script)}</pre><button type="button" class="btn no-print" id="copySql" style="margin-top:8px">Copy SQL</button></details>` : ""}
    <div class="card no-print"><div class="row">
      <button type="button" class="btn primary" id="dlReport">Download report</button>
      <button type="button" class="btn" id="printBtn">Print or save as PDF</button>
      <button type="button" class="btn" id="dlJson">JSON</button>
      <span class="spacer"></span>
      ${state.request ? `<button type="button" class="btn" id="againBtn">Check again</button>` : ""}
      <button type="button" class="btn" id="newBtn">New check</button></div></div>
    <p class="meta">Checked <b>${esc(r.database)}</b> on ${r.provider === "SqlServer" ? "SQL Server" : "PostgreSQL"} · ${esc(when(r.checkedAt))} · ${((r.milliseconds || 0) / 1000).toFixed(1)} s ·
      SELECT queries only, nothing was changed.<br>${esc(r.project || "")}${r.migrations?.length ? " · pending: " + esc(r.migrations.join(", ")) : ""}<br>
      A prediction from the data as it is now. Research prototype: keep your backups and review.</p>`;

  $$(".tile").forEach(t => t.addEventListener("click", () => {
    const on = t.getAttribute("aria-pressed") !== "true", v = t.dataset.filter;
    $$(".tile").forEach(x => x.setAttribute("aria-pressed", on && x === t));
    $$("#findings .finding").forEach(f => f.hidden = on && f.dataset.outcome !== v);
    if ($("#passed")) { $("#passed").hidden = on && v !== "Safe"; if (on && v === "Safe") $("#passed").open = true; }
  }));
  $("#copySql")?.addEventListener("click", async e => {
    try { await navigator.clipboard.writeText(r.script); e.target.textContent = "Copied"; }
    catch { e.target.textContent = "Select the text above to copy it"; }
  });
  $("#dlJson").addEventListener("click", () => save("migprobe-check.json", "application/json", JSON.stringify(r, null, 2)));
  $("#dlReport").addEventListener("click", downloadReport);
  $("#printBtn").addEventListener("click", () => { $$("#report details").forEach(d => d.open = true); window.print(); });
  $("#againBtn")?.addEventListener("click", () => startCheck(state.request));
  $("#newBtn").addEventListener("click", () => { state.report = null; $("#report").innerHTML = ""; $("#logCard").hidden = true; $("#sum3").textContent = "What happens"; go(1); });
  $("#sum3").textContent = h.title;
}

function save(name, type, text) {
  const a = document.createElement("a");
  a.href = URL.createObjectURL(new Blob([text], { type }));
  a.download = name; a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 1000);
}
async function downloadReport() {
  const css = await (await fetch("app.css")).text();
  const copy = $("#report").cloneNode(true);
  copy.querySelectorAll(".no-print, .tiles").forEach(x => x.remove());
  copy.querySelectorAll("details").forEach(d => d.open = true);
  copy.querySelectorAll("[hidden]").forEach(x => x.hidden = false);
  save("migprobe-report.html", "text/html", `<!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>MigProbe report</title><style>${css}</style></head><body><main class="wrap" style="padding-top:24px"><h1 style="margin-bottom:14px">MigProbe migration report</h1>${copy.innerHTML}</main></body></html>`);
}

// ================================================================= history
let checks = [];
async function loadHistory() {
  try { checks = await api("/api/checks"); drawHistory(); }
  catch (e) { $("#history").innerHTML = `<div class="empty">${esc(e.message)}</div>`; }
}
function drawHistory() {
  const q = $("#histSearch").value.trim().toLowerCase();
  const list = checks.filter(c => !q || `${c.project} ${c.database}`.toLowerCase().includes(q));
  $("#history").innerHTML = list.length
    ? `<table><tr><th>When</th><th>Answer</th><th>Database</th><th>Project</th><th>Rows</th></tr>${list.map(c => `<tr class="click" tabindex="0" data-file="${esc(c.file)}">
        <td>${esc(when(c.checkedAt))}</td><td>${chip(c.verdict)}</td><td>${esc(c.database || "")}<div class="small muted">${esc(c.provider)}</div></td>
        <td>${esc(fileName(c.project))}</td><td>${c.rows ?? "–"}</td></tr>`).join("")}</table>`
    : `<div class="empty">${checks.length ? "Nothing matches the search." : "No checks yet. Finished checks appear here."}</div>`;
  $$("#history tr.click").forEach(row => {
    const open = async () => {
      if (state.checking) return;
      const report = await api("/api/checks/" + row.dataset.file);
      state.request = null; $("#checkMsg").innerHTML = ""; $("#running").hidden = true; $("#logCard").hidden = true;
      show("check"); renderReport(report); go(3);
    };
    row.addEventListener("click", open);
    row.addEventListener("keydown", e => e.key === "Enter" && open());
  });
}
$("#histSearch").addEventListener("input", drawHistory);

// ================================================================= dashboard
async function loadStatus() {
  try {
    const s = await api("/api/status");
    const light = (ok, name, help, yes = "Reachable") => `<div class="card light"><span class="dot" style="background:var(--${ok ? "safe" : "loud"})"></span><div><b>${name}</b><div class="small muted">${ok ? yes : help}</div></div></div>`;
    $("#status").innerHTML =
      light(s.sqlServer, "SQL Server (Docker)", "Not reachable. Start Docker Desktop.") +
      light(s.postgres, "PostgreSQL (Docker)", "Not reachable. Start Docker Desktop.") +
      light(s.freeze.ok, "Frozen version", "Changed or unreadable: " + s.freeze.changed.map(esc).join(", "), `Intact: ${s.freeze.total} files match their recorded hashes.`) +
      light(s.built, "Benchmark runner", "Not built. Restart with dotnet run --project src/MigProbe.Web.", "Built");
  } catch (e) { $("#status").innerHTML = alertBox("error", "Could not read status: " + esc(e.message)); }
}

let dashRuns = [];
async function loadDash() {
  try {
    dashRuns = await api("/api/results");
    if (!dashRuns.length) { $("#dash").innerHTML = `<div class="card muted">No runs yet. Open <b>Benchmark</b> and try a scenario.</div>`; $("#dashRun").innerHTML = ""; return; }
    const keep = $("#dashRun").value;
    $("#dashRun").innerHTML = dashRuns.map(r => `<option value="${esc(r.name)}">${esc(r.name)}</option>`).join("");
    // First visit: show the largest run (the full set), not a one-scenario trial.
    const largest = dashRuns.reduce((m, r) => r.records > m.records ? r : m, dashRuns[0]).name;
    $("#dashRun").value = dashRuns.some(r => r.name === keep) ? keep : largest;
    await drawDash();
  } catch (e) { $("#dash").innerHTML = alertBox("error", "Could not load results: " + esc(e.message)); }
}
$("#dashRun").addEventListener("change", drawDash);
async function drawDash() {
  const name = $("#dashRun").value;
  const R = await api(`/download/${encodeURIComponent(name)}/predictions.json`).then(t => typeof t === "string" ? JSON.parse(t) : t);
  const providers = [...new Set(R.map(r => r.provider))], families = [...new Set(R.map(r => r.family))];
  const VS = ["Safe", "LoudFailure", "SilentDataChange", "Unknown"];
  const pct = (a, b) => b ? (100 * a / b).toFixed(1) + "%" : "–";
  const wrong = R.filter(r => !r.correct);
  const card = p => {
    const set = R.filter(r => r.provider === p), ok = set.filter(r => r.correct).length;
    const errs = set.filter(r => r.rowError != null).map(r => r.rowError), mean = errs.length ? (errs.reduce((a, b) => a + b, 0) / errs.length).toFixed(2) : "–";
    const mix = VS.map(v => ({ v, n: set.filter(r => r.verdict === v).length }));
    return `<div class="card"><div class="small muted"><b>${esc(p)}</b></div>
      <div class="kpi">${pct(ok, set.length)}</div><div class="small muted">${ok} of ${set.length} verdicts correct</div>
      <div class="meter" style="margin:10px 0 4px" aria-hidden="true"><i class="fill" style="width:${set.length ? 100 * ok / set.length : 0}%"></i></div>
      <div class="small">Unknown: <b>${set.filter(r => r.verdict === "Unknown").length}</b> · Not correct: <b>${set.length - ok}</b> · Mean row error: <b>${mean}</b></div>
      <div class="small muted" style="margin-top:12px">Predicted answers</div>
      <div class="meter mix" role="img" aria-label="${mix.map(m => `${NAME[m.v]} ${m.n}`).join(", ")}">${mix.filter(m => m.n).map(m => `<i class="${m.v}" style="width:${100 * m.n / set.length}%" title="${NAME[m.v]}: ${m.n}"></i>`).join("")}</div>
      <div class="small legend">${mix.map(m => `<span>${chip(m.v)} ${m.n}</span>`).join("")}</div></div>`;
  };
  const famRow = f => `<tr><td>${esc(f)}</td>` + providers.map(p => {
    const set = R.filter(r => r.provider === p && r.family === f), ok = set.filter(r => r.correct).length;
    return `<td style="min-width:150px"><div class="row" style="gap:8px;flex-wrap:nowrap"><div class="meter" style="flex:1"><i class="fill" style="width:${set.length ? 100 * ok / set.length : 0}%"></i></div><span class="small">${ok}/${set.length}</span></div></td>`;
  }).join("") + "</tr>";
  $("#dash").innerHTML = `
    <div class="grid">${providers.map(card).join("")}</div>
    <div class="grid" style="grid-template-columns:repeat(auto-fit,minmax(360px,1fr))">
      <div class="card scroll"><h3 style="margin-top:0">Correct per family</h3>
        <table><tr><th>Family</th>${providers.map(p => `<th>${esc(p)}</th>`).join("")}</tr>${families.map(famRow).join("")}</table></div>
      <div class="card scroll"><h3 style="margin-top:0">Where it went wrong or was unsure</h3>
        ${wrong.length ? `<table><tr><th>Case</th><th>Predicted → truth</th></tr>${wrong.slice(0, 8).map(r => `<tr><td>${esc(r.scenario)} ${esc(r.state)}<div class="small muted">${esc(r.provider)}</div></td><td>${chip(r.verdict)} → ${chip(r.truth)}</td></tr>`).join("")}</table>
          ${wrong.length > 8 ? `<div class="small muted">and ${wrong.length - 8} more</div>` : ""}`
          : `<p>None: all ${R.length} predictions match the truth used by the runner.</p>`}
        <p><button type="button" class="btn" id="dashOpen">Open the full report</button></p>
        <p class="small muted">${/dev/i.test(name) ? "Development scenarios: the rules were written with them in view, so this shows fit, not accuracy on unseen cases." : "Truth here is the runner's own: the expected outcome in the scenario file, else what the migration did when run."}</p></div>
    </div>`;
  $("#dashOpen").addEventListener("click", () => { show("results"); openResult(name); });
}

// ================================================================= benchmark
let scenarios = [], current = null, sets = [], running = false;
async function loadSets() {
  if (sets.length) return;
  sets = await api("/api/sets");
  $("#set").innerHTML = sets.map(s => `<option value="${esc(s.path)}">${esc(s.name)}${s.development ? " (development)" : " (held out)"}</option>`).join("");
  const dev = sets.find(s => s.development); if (dev) $("#set").value = dev.path;
  await loadScenarios();
}
const currentSet = () => sets.find(s => s.path === $("#set").value);
$("#set").addEventListener("change", loadScenarios);
async function loadScenarios() {
  const set = currentSet();
  $("#guard").hidden = !set || set.development;
  $("#setNote").textContent = set && !set.development ? "Held-out set: one confirmed run only." : "";
  scenarios = await api("/api/scenarios?set=" + encodeURIComponent(set.path));
  current = null; $("#detail").innerHTML = `<p class="muted">Choose a scenario on the left.</p>`; $("#runOne").disabled = true;
  const families = [...new Set(scenarios.map(s => s.family))];
  $("#scenarioList").innerHTML = families.map(f => `<h4>${esc(f)}</h4>` + scenarios.filter(s => s.family === f).map(s =>
    `<button type="button" class="item" aria-pressed="false" data-id="${esc(s.id)}">${esc(s.id)}<small>${esc(s.title)}</small></button>`).join("")).join("");
  $$("#scenarioList .item").forEach(b => b.addEventListener("click", () => selectScenario(b.dataset.id)));
}
function schemaTable(tables, other) {
  return (tables || []).map(t => {
    const cols = Object.entries(t.columns || {});
    const otherCols = (other.find(o => o.table === t.table)?.columns) || {};
    const extras = [...(t.unique || []).map(u => "unique (" + u.join(", ") + ")"), ...(t.indexes || []).map(u => "index (" + u.join(", ") + ")"),
      ...(t.foreignKeys || []).map(f => `FK ${f.column} → ${f.references}`), ...(t.checks || []).map(c => "check " + c.name)];
    return `<div class="scroll"><table><tr><th colspan="2">${esc(t.table)}</th></tr>` + cols.map(([n, ty]) =>
      `<tr class="${otherCols[n] !== ty ? "changed" : ""}"><td>${esc(n)}</td><td>${esc(ty)}</td></tr>`).join("") +
      extras.map(x => `<tr class="changed"><td colspan="2">${esc(x)}</td></tr>`).join("") + "</table></div>";
  }).join("");
}
function dataTable(data) {
  return Object.entries(data || {}).map(([table, rows]) => {
    if (!rows.length) return `<div class="small"><b>${esc(table)}</b>: no rows</div>`;
    return `<div class="small"><b>${esc(table)}</b>: ` + rows.map(r => {
      const { repeat, ...v } = r;
      return (repeat ? repeat + "× " : "") + "{" + Object.entries(v).map(([k, x]) => `${esc(k)}: ${x === null ? "∅" : esc(String(x).length > 28 ? String(x).slice(0, 25) + "…(" + String(x).length + ")" : x)}`).join(", ") + "}";
    }).join("; ") + "</div>";
  }).join("");
}
function selectScenario(id) {
  current = scenarios.find(s => s.id === id);
  $$("#scenarioList .item").forEach(b => b.setAttribute("aria-pressed", b.dataset.id === id));
  $("#runOne").disabled = running || !currentSet()?.development;
  const exp = current.expected?.SqlServer;
  $("#detail").innerHTML = `<h2>${esc(current.id)}: ${esc(current.title)}</h2><div class="small muted">${esc(current.family)}</div>
    <div class="grid" style="margin-top:10px"><div><h3>Before</h3>${schemaTable(current.before, current.after)}</div><div><h3>After the migration</h3>${schemaTable(current.after, current.before)}</div></div>
    <h3>Data it will be tried on</h3>${["clean", "boundary", "dirty"].map(st => `<p><b>${st}</b>${exp ? " " + chip(exp[st]) + (current.affectedRows ? ` <span class="small muted">${current.affectedRows[st]} row(s)</span>` : "") : ""}${dataTable(current.data?.[st])}</p>`).join("")}
    ${exp ? `<p class="small muted">Labels show the expected outcome from the scenario file (SQL Server).</p>` : ""}`;
}
async function startRun(only) {
  if (running) return;
  const set = currentSet();
  const providers = [...($("#pSql").checked ? ["SqlServer"] : []), ...($("#pPg").checked ? ["PostgreSql"] : [])];
  $("#runMsg").innerHTML = "";
  try {
    const r = await post("/api/run", { set: set.path, only, providers, keep: false,
      name: set.development ? null : $("#folderName").value, confirm: set.development ? null : $("#confirm").value });
    running = true; $("#logBox").hidden = false; $("#log").textContent = ""; $("#after").innerHTML = "";
    $("#runOne").disabled = $("#runAll").disabled = true; followRun(r.id, 0);
  } catch (e) { $("#runMsg").innerHTML = alertBox("error", esc(e.message)); }
}
async function followRun(id, from) {
  let j;
  try { j = await api(`/api/jobs/${id}?from=${from}`); }
  catch { return setTimeout(() => followRun(id, from), 2000); }
  if (j.lines.length) { $("#log").textContent += j.lines.join("\n") + "\n"; $("#log").scrollTop = 1e9; }
  if (j.status === "running") return setTimeout(() => followRun(id, j.next), 1000);
  running = false; $("#runAll").disabled = false; $("#runOne").disabled = !current || !currentSet()?.development;
  $("#after").innerHTML = j.status === "done"
    ? `<p><b>Finished.</b> <button type="button" class="btn primary" id="openResult">Open the results</button></p>`
    : alertBox("error", "<b>The run failed.</b> See the progress log above.");
  $("#openResult")?.addEventListener("click", () => { show("results"); openResult(j.folder); });
}
$("#runOne").addEventListener("click", () => current && startRun(current.id));
$("#runAll").addEventListener("click", () => startRun(null));

// ================================================================= results
async function loadResults() {
  const list = await api("/api/results");
  const shown = $("#resultView iframe")?.dataset.name;
  $("#resultList").innerHTML = list.length ? list.map(r => `<button type="button" class="item" aria-pressed="${r.name === shown}" data-name="${esc(r.name)}">${esc(r.name)}
    <small>${r.correct}/${r.records} correct · ${r.unknown} Unknown · ${esc(when(r.modified))}</small></button>`).join("")
    : `<div class="empty">No runs yet.</div>`;
  $$("#resultList .item").forEach(b => b.addEventListener("click", () => openResult(b.dataset.name)));
}
function openResult(name) {
  $$("#resultList .item").forEach(b => b.setAttribute("aria-pressed", b.dataset.name === name));
  $("#resultView").innerHTML = `<div class="row" style="margin-bottom:8px"><b>${esc(name)}</b>
    ${["predictions.csv", "predictions.json", "summary.md"].map(f => `<a class="small" href="/download/${encodeURIComponent(name)}/${f}">${f}</a>`).join(" · ")}
    <a class="small" href="/report/${encodeURIComponent(name)}" target="_blank" rel="noopener">open in a new tab</a></div>
    <iframe title="Report ${esc(name)}" data-name="${esc(name)}" src="/report/${encodeURIComponent(name)}"></iframe>`;
}

// ================================================================= start
$("#project").value = saved.project || "";
FIELDS.forEach(f => $("#" + f).value = saved[f] || "");
if (saved.provider) $(`input[name=provider][value=${saved.provider}]`).checked = true;
updateForm();
go(1);
show(TABS.includes(location.hash.slice(1)) ? location.hash.slice(1) : "check");
if (saved.project) inspect(saved.project);
