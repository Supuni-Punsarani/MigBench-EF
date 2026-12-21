"use strict";
const $ = s => document.querySelector(s);
const $$ = s => [...document.querySelectorAll(s)];
const esc = s => String(s ?? "").replace(/[&<>"]/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));
const plural = (n, one, many = one + "s") => `${Number(n).toLocaleString()} ${n === 1 ? one : many}`;

async function api(url, opt = {}) {
  const r = await fetch(url, { ...opt, headers: { "X-MigProbe": "1", ...(opt.headers || {}) } });
  if (!r.ok) {
    let text = await r.text();
    try { const p = JSON.parse(text); if (typeof p === "string") text = p; } catch { }
    throw new Error(text || r.statusText);
  }
  return r.headers.get("content-type")?.includes("json") ? r.json() : r.text();
}
const post = (url, body) => api(url, { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(body) });

// ---------------------------------------------------------------- state
const S = { kind: "none", text: "", sql: "", fileName: "", zip: null, project: null, projects: [], info: null, step: 1, last: null, running: false };

const EXAMPLES = {
  phone: {
    SqlServer: "-- Make phone numbers shorter (10 characters)\nALTER TABLE [Customers] ALTER COLUMN [Phone] nvarchar(10) NULL;\n",
    PostgreSql: "-- Make phone numbers shorter (10 characters)\nALTER TABLE \"Customers\" ALTER COLUMN \"Phone\" TYPE varchar(10);\n"
  },
  trim: {
    SqlServer: "-- Keep only the first 3 letters of every nickname\nUPDATE [Customers] SET [Nickname] = LEFT([Nickname], 3);\n",
    PostgreSql: "-- Keep only the first 3 letters of every nickname\nUPDATE \"Customers\" SET \"Nickname\" = LEFT(\"Nickname\", 3);\n"
  },
  add: {
    SqlServer: "-- Add a notes column to customers\nALTER TABLE [Customers] ADD [Notes] nvarchar(200) NULL;\n",
    PostgreSql: "-- Add a notes column to customers\nALTER TABLE \"Customers\" ADD \"Notes\" varchar(200) NULL;\n"
  }
};

const provider = () => document.querySelector("input[name=prov]:checked").value;
const source = () => document.querySelector("input[name=src]:checked").value;

// ---------------------------------------------------------------- reading what the user gave us
const SQL_WORDS = /\b(alter\s+table|create\s+(unique\s+)?(table|index)|drop\s+(table|column|index|constraint)|update\s+\S+[\s\S]{0,200}?\bset\b|insert\s+into|delete\s+from|exec(ute)?\s+sp_|rename\s+(table|column)|sp_rename|add\s+constraint)\b/i;

function statementsIn(sql) {
  const noComments = sql.replace(/--[^\n]*/g, "").replace(/\/\*[\s\S]*?\*\//g, "");
  return noComments.split(/;|^\s*GO\s*$/gim).map(s => s.trim()).filter(s => s.length > 2).length;
}

function pullSql(text) {
  // Code fences from chat answers or tickets: use the sql ones, or all of them if none is labelled.
  const fences = [...text.matchAll(/```[ \t]*([a-z#+]*)[ \t]*\r?\n([\s\S]*?)```/gi)];
  if (fences.length) {
    const sqlBlocks = fences.filter(f => /^(sql|tsql|t-sql|postgres|postgresql|pgsql|plpgsql|mssql)?$/i.test(f[1]));
    const chosen = sqlBlocks.length ? sqlBlocks : [];
    if (chosen.length) return { sql: chosen.map(f => f[2].trim()).join("\n\n"), blocks: chosen.length, fenced: true };
  }
  return { sql: text, blocks: 0, fenced: false };
}

function classify(text, name = "") {
  const t = text.trim();
  if (!t) return { kind: "none" };
  if (/migrationBuilder\s*\./.test(t) || /:\s*Migration\b/.test(t) && /\bUp\s*\(/.test(t)) return { kind: "csharp" };
  const { sql, blocks, fenced } = pullSql(text);
  if (SQL_WORDS.test(sql) || /\.sql$/i.test(name) && sql.trim().length > 0) return { kind: "sql", sql, blocks, fenced, count: statementsIn(sql) };
  return { kind: "text" };
}

function describe(c) {
  if (c.kind === "none") return "";
  if (c.kind === "zip") return `<div class="seen ok"><span>✓</span><div><b>A zip of a project: ${esc(S.fileName)}</b>MigProbe will look for an EF Core project inside, build it and predict what its pending migrations do to your data. Nothing is run against the data.</div></div>`;
  if (c.kind === "sql") return `<div class="seen ok"><span>✓</span><div><b>This looks like a SQL script · ${plural(c.count, "statement")}${c.fenced ? ` · taken from ${plural(c.blocks, "code block")} in your text` : ""}</b>It will be rehearsed on a copy of your database and then undone, so you see exactly what it would do.</div></div>`;
  if (c.kind === "csharp") return `<div class="seen warn"><span>!</span><div><b>This is a C# migration file</b>One file is not enough, because the answer depends on your model and your data. <b>Zip the project folder</b> (the one with the .csproj and Migrations) and drop the zip here. If the migration has hand-written SQL in <code>migrationBuilder.Sql(...)</code>, you can also paste that SQL by itself.</div></div>`;
  return `<div class="seen bad"><span>✕</span><div><b>No SQL found in this text</b>MigProbe needs a SQL script (ALTER TABLE, UPDATE, CREATE INDEX …) or a zip of your project. If your SQL is inside a longer text, put it in a code block marked <code>sql</code>.</div></div>`;
}

function readInput() {
  const c = S.zip ? { kind: "zip" } : classify(S.text, S.fileName);
  S.kind = c.kind;
  S.sql = c.kind === "sql" ? c.sql : "";
  $("#seen").innerHTML = describe(c);
  $("#next1").disabled = !(c.kind === "sql" || c.kind === "zip");
}

$("#paste").addEventListener("input", e => { S.zip = null; S.fileName = ""; S.text = e.target.value; readInput(); });
$("#clear1").addEventListener("click", () => { S.zip = null; S.fileName = ""; S.text = ""; $("#paste").value = ""; $("#file").value = ""; readInput(); });

async function takeFile(file) {
  if (!file) return;
  S.fileName = file.name;
  if (/\.zip$/i.test(file.name)) {
    S.zip = file; S.text = ""; $("#paste").value = ""; readInput(); return;
  }
  if (file.size > 3_000_000) { $("#seen").innerHTML = `<div class="seen bad"><span>✕</span><div><b>That file is larger than 3 MB</b>A migration script is normally far smaller. Is it the right file?</div></div>`; return; }
  S.zip = null;
  const text = await file.text();
  if (text.includes("\u0000")) { S.text = ""; $("#seen").innerHTML = `<div class="seen bad"><span>✕</span><div><b>That does not look like a text file</b>Drop a .sql or .txt file, or a .zip of your project.</div></div>`; return; }
  S.text = text; $("#paste").value = text; readInput();
}
$("#file").addEventListener("change", e => takeFile(e.target.files[0]));
const drop = $("#drop");
["dragenter", "dragover"].forEach(ev => drop.addEventListener(ev, e => { e.preventDefault(); drop.classList.add("over"); }));
["dragleave", "drop"].forEach(ev => drop.addEventListener(ev, e => { e.preventDefault(); drop.classList.remove("over"); }));
drop.addEventListener("drop", e => takeFile(e.dataTransfer.files[0]));

function loadExample(key, wantDemo = false) {
  S.zip = null; S.fileName = "";
  const prov = provider();
  S.text = EXAMPLES[key][prov];
  $("#paste").value = S.text;
  readInput();
  if (wantDemo) { document.querySelector("input[name=src][value=demo]").checked = true; applyMode(); }
}
$$("[data-ex]").forEach(b => b.addEventListener("click", () => loadExample(b.dataset.ex, true)));
$("#heroExample").addEventListener("click", () => { loadExample("trim", true); $("#try").scrollIntoView(); });

// ---------------------------------------------------------------- stepper
function go(step) {
  S.step = step;
  [1, 2, 3].forEach(i => $("#p" + i).hidden = i !== step);
  $$("#stepper li").forEach((li, i) => li.className = i + 1 < step ? "done" : i + 1 === step ? "now" : "");
  $("#stepper li:nth-child(" + step + ") i").textContent = step;
  $$("#stepper li.done i").forEach(i => i.textContent = "✓");
  $("#try").scrollIntoView();
}
$("#next1").addEventListener("click", async () => {
  if (S.kind === "zip") await openZip(); else { prepareStep2(); go(2); }
});
$("#back2").addEventListener("click", () => go(1));

// ---------------------------------------------------------------- step 2
function applyMode() {
  const zip = S.kind === "zip";
  const demo = !zip && source() === "demo";
  $("#srcChoice").hidden = zip;
  $("#demoBox").hidden = !demo;
  $("#ownBox").hidden = demo;
  $("#projBox").hidden = !zip;
  $("#confirmBox").hidden = zip || demo;
  $("#go").textContent = zip ? "Check my project" : "Rehearse the script";
  const auth = provider() === "SqlServer";
  $("#authRow").hidden = !auth;
  const windows = auth && $("#auth").value === "windows";
  $("#userRow").hidden = $("#passRow").hidden = windows;
  $("#prt").placeholder = auth ? "1433" : "5432";
  $("#srv").placeholder = "localhost";
}
function prepareStep2() {
  const zip = S.kind === "zip";
  $("#p2sub").innerHTML = zip
    ? "Point MigProbe at a <b>copy of the database</b> the project's pending migrations will run on. It only reads from it."
    : "Choose a <b>copy or test database</b> that has your tables and data. The script is run there, measured, and undone.";
  $("#p2msg").innerHTML = ""; $("#testOut").textContent = "";
  applyMode();
}
$$("input[name=src], input[name=prov], #auth").forEach(el => el.addEventListener("change", applyMode));
$$("input[name=prov]").forEach(el => el.addEventListener("change", () => {
  // keep an example script in step with the engine
  const m = S.text.match(/^-- (Make phone|Keep only|Add a notes)/);
  if (m && !S.zip) loadExample(m[1].startsWith("Make") ? "phone" : m[1].startsWith("Keep") ? "trim" : "add");
}));

function fields() {
  const windows = provider() === "SqlServer" && $("#auth").value === "windows";
  return { server: $("#srv").value, port: $("#prt").value, database: $("#dbn").value, auth: windows ? "windows" : "sql", user: $("#usr").value, password: $("#pwd").value, trustCertificate: $("#trust").checked };
}
const pasted = () => $("#cs").value.trim() || null;
const dbBody = () => pasted() ? { provider: provider(), connection: pasted() } : { provider: provider(), fields: fields() };

$("#test").addEventListener("click", async () => {
  const out = $("#testOut"); out.textContent = "Connecting…";
  try {
    const r = await post("/api/test-connection", { ...dbBody(), migrations: S.info?.migrations?.map(m => m.id) });
    out.innerHTML = r.ok
      ? `<b style="color:var(--safe-ink)">✓ Connected</b> to ${esc(r.server)}, database <b>${esc(r.database)}</b> · ${plural(r.tables, "table")}${r.canWrite ? "" : " · <b>read-only login</b> (a script cannot be rehearsed with it)"}`
      : `<b style="color:var(--loud-ink)">✕</b> ${esc(r.message)}`;
  } catch (e) { out.innerHTML = `<b style="color:var(--loud-ink)">✕</b> ${esc(e.message)}`; }
});

async function openZip() {
  $("#next1").disabled = true; $("#next1").textContent = "Unpacking…";
  try {
    const form = new FormData(); form.append("file", S.zip);
    const up = await api("/api/upload-project", { method: "POST", body: form });
    S.projects = up.projects; S.project = (up.projects.find(p => p.hasMigrations) || up.projects[0]).path;
    await pickProject(S.project);
    prepareStep2(); drawProjects(); go(2);
  } catch (e) { $("#seen").innerHTML = `<div class="seen bad"><span>✕</span><div><b>That zip could not be used</b>${esc(e.message)}</div></div>`; }
  finally { $("#next1").disabled = false; $("#next1").textContent = "Continue →"; }
}
async function pickProject(path) {
  S.project = path;
  try { S.info = await api("/api/project-info?path=" + encodeURIComponent(path)); } catch { S.info = null; }
}
function drawProjects() {
  const info = S.info;
  const list = S.projects.length > 1 ? `<label class="f" for="projSel">Which project inside the zip?</label><select id="projSel">${S.projects.map(p => `<option value="${esc(p.path)}" ${p.path === S.project ? "selected" : ""}>${esc(p.name)}${p.hasMigrations ? " (has Migrations)" : ""}</option>`).join("")}</select>` : "";
  const ctx = info?.contexts?.length > 1 ? `<label class="f" for="ctxSel" style="margin-top:10px">Which database context?</label><select id="ctxSel">${info.contexts.map(c => `<option>${esc(c)}</option>`).join("")}</select>` : "";
  const found = info ? `<div class="seen info" style="margin-top:12px"><span>i</span><div><b>${esc(info.name)}</b>${info.framework ? esc(info.framework) + " · " : ""}${plural(info.migrations.length, "migration")} found${info.providers?.length ? " · uses " + esc(info.providers.join(", ")) : ""}.${(info.problems || []).map(p => `<br>${esc(p)}`).join("")}</div></div>` : "";
  $("#projBox").innerHTML = `<div style="margin-bottom:16px">${list}${ctx}${found}</div>`;
  $("#projSel")?.addEventListener("change", async e => { await pickProject(e.target.value); drawProjects(); });
  if (info?.providers?.includes("Npgsql") || info?.providers?.includes("PostgreSql")) document.querySelector("input[name=prov][value=PostgreSql]").checked = true;
  applyMode();
}

// ---------------------------------------------------------------- run
const PHASES = {
  sql: ["Reading every table of the copy", "Running your script in one transaction", "Comparing every value, then rolling back"],
  zip: ["Building your project", "Reading the database (SELECT only)", "Predicting what each migration does"]
};
function phases(kind, n) {
  $("#phases").innerHTML = PHASES[kind].map((t, i) => `<div class="${i < n ? "done" : i === n ? "on" : ""}"><span>${i < n ? "✓" : i === n ? "●" : "○"}</span>${t}</div>`).join("");
}
function failMsg(m) { $("#p2msg").innerHTML = `<div class="seen bad"><span>✕</span><div><b>Not started</b>${esc(m)}</div></div>`; }

$("#go").addEventListener("click", async () => {
  if (S.running) return;
  const zip = S.kind === "zip", demo = !zip && source() === "demo";
  $("#p2msg").innerHTML = "";
  let body, url;
  if (zip) {
    body = { project: S.project, context: $("#ctxSel")?.value, ...dbBody() }; url = "/api/check";
  } else {
    if (!demo && !$("#confirm").checked) return failMsg("Please tick the box to confirm this is a copy or test database, not production.");
    body = demo
      ? { provider: provider(), demo: document.querySelector("input[name=demodata]:checked").value, script: S.sql, source: "Pasted SQL" }
      : { ...dbBody(), script: S.sql, confirmCopy: true, source: S.fileName || "Pasted SQL" };
    url = "/api/trial";
  }
  S.last = { url, body, zip };
  await run();
});

async function run() {
  const { url, body, zip } = S.last;
  S.running = true;
  go(3); $("#result").innerHTML = ""; $("#running").hidden = false; $("#log").textContent = "";
  $("#runTitle").textContent = zip ? "Checking your project…" : "Rehearsing your script…";
  phases(zip ? "zip" : "sql", 0);
  try { const r = await post(url, body); follow(r.id, 0, zip); }
  catch (e) { S.running = false; showProblem(e.message); }
}
async function follow(id, from, zip) {
  let job;
  try { job = await api(`/api/jobs/${id}?from=${from}`); } catch { return setTimeout(() => follow(id, from, zip), 1500); }
  if (job.lines.length) {
    $("#log").textContent += job.lines.join("\n") + "\n";
    const all = $("#log").textContent;
    const n = zip ? (/Step 2 of 2/.test(all) ? 1 : 0) : (/Running your script/.test(all) ? 1 : 0);
    phases(zip ? "zip" : "sql", n);
  }
  if (job.status === "running") return setTimeout(() => follow(id, job.next, zip), 700);
  S.running = false; $("#running").hidden = true;
  if (job.status === "done" && job.result) zip ? showCheck(job.result) : showRehearsal(job.result);
  else showProblem(job.error || "It did not finish.");
}
function showProblem(msg) {
  $("#running").hidden = true; go(3);
  const m = String(msg);
  const tip = /login failed|authentication|password/i.test(m) ? "Check the user name and password, then try again."
    : /cannot open database|does not exist/i.test(m) ? "Check the database name."
    : /network|server was not found|connection refused|timeout|could not be created|Docker/i.test(m) ? "Is the server running, and are the server name and port right? For the demo, Docker must be running."
    : "Go back, check the details, and try again.";
  $("#result").innerHTML = `<div class="card"><div class="verdict Refused" role="alert"><svg class="art" viewBox="0 0 96 96"><circle cx="48" cy="48" r="44" fill="#d03b3b" opacity=".15"/><circle cx="48" cy="48" r="32" fill="#d03b3b"/><path d="M36 36l24 24M60 36L36 60" stroke="#fff" stroke-width="7" stroke-linecap="round"/></svg><div><h2>It could not be completed</h2><p>${esc(m)}</p></div></div><p class="meta">${esc(tip)}</p><div class="nav-row"><button class="btn" id="fixBtn">← Change the details</button><span class="spacer"></span><button class="btn primary" id="againBtn">Try again</button></div></div>`;
  $("#fixBtn").addEventListener("click", () => go(2));
  $("#againBtn").addEventListener("click", run);
}

// ---------------------------------------------------------------- the answer
const ART = {
  Safe: `<svg class="art" viewBox="0 0 96 96"><circle cx="48" cy="48" r="44" fill="#0ca30c" opacity=".15"/><circle cx="48" cy="48" r="32" fill="#0ca30c"/><path d="M34 49l10 10 19-21" fill="none" stroke="#fff" stroke-width="7" stroke-linecap="round" stroke-linejoin="round"/></svg>`,
  LoudFailure: `<svg class="art" viewBox="0 0 96 96"><circle cx="48" cy="48" r="44" fill="#d03b3b" opacity=".15"/><circle cx="48" cy="48" r="32" fill="#d03b3b"/><path d="M36 36l24 24M60 36L36 60" stroke="#fff" stroke-width="7" stroke-linecap="round"/></svg>`,
  SilentDataChange: `<svg class="art" viewBox="0 0 96 96"><circle cx="48" cy="48" r="44" fill="#e39b00" opacity=".18"/><path d="M48 16L82 76H14z" fill="#e39b00"/><path d="M48 38v20M48 66v1" stroke="#fff" stroke-width="7" stroke-linecap="round"/></svg>`,
  Unknown: `<svg class="art" viewBox="0 0 96 96"><circle cx="48" cy="48" r="44" fill="#6b6f85" opacity=".18"/><circle cx="48" cy="48" r="32" fill="#6b6f85"/><path d="M39 41a9 9 0 1117 3c-2 4-8 5-8 10M48 64v.5" fill="none" stroke="#fff" stroke-width="6" stroke-linecap="round"/></svg>`
};
Object.assign(ART, { Refused: ART.LoudFailure });

const JOURNEY = {
  Safe: [["Read the answer", "Done: it is safe on this copy."], ["Fix", "Nothing to fix."], ["Re-check", "If your data has changed since, check again."], ["Back up", "Take your normal backup."], ["Apply", "Run it on the real database."]],
  LoudFailure: [["Read the answer", "See the error and the hint above."], ["Fix", "Clean the data or change the migration."], ["Re-check", "Rehearse again to confirm."], ["Back up", "Take your normal backup."], ["Apply", "Only when the answer is Safe."]],
  SilentDataChange: [["Read the answer", "See which tables lose or change values."], ["Decide", "Is that change intended? If not, change the migration."], ["Re-check", "Rehearse again after the change."], ["Back up", "Save the affected values first."], ["Apply", "Only when you accept the change."]],
  Unknown: [["Read the answer", "See which part could not be judged."], ["Review", "Check that part by hand."], ["Rehearse", "Paste that SQL as a script to measure it."], ["Back up", "Take your normal backup."], ["Apply", "When you are satisfied."]]
};
function journey(v) {
  return `<div class="card res next"><h4>What to do next</h4><div class="journey">${JOURNEY[v].map((s, i) => `<div class="${i === 0 ? "here" : ""}"><i>${i + 1}</i><b>${esc(s[0])}</b>${esc(s[1])}</div>`).join("")}</div></div>`;
}
function actions(extra = "") {
  return `<div class="card res no-print"><div class="nav-row" style="margin:0;flex-wrap:wrap">
    <button class="btn" id="editBtn">← Change the migration</button><button class="btn" id="dbBtn">Change the database</button>${extra}
    <span class="spacer"></span><button class="btn" id="printBtn">Print or save as PDF</button><button class="btn" id="jsonBtn">Download JSON</button><button class="btn primary" id="againBtn">Check again</button></div></div>`;
}
function wire(report) {
  $("#editBtn").addEventListener("click", () => go(1));
  $("#dbBtn").addEventListener("click", () => go(2));
  $("#againBtn").addEventListener("click", run);
  $("#printBtn").addEventListener("click", () => { $$("#result details").forEach(d => d.open = true); window.print(); });
  $("#jsonBtn").addEventListener("click", () => {
    const a = document.createElement("a");
    a.href = URL.createObjectURL(new Blob([JSON.stringify(report, null, 2)], { type: "application/json" }));
    a.download = "migprobe-check.json"; a.click(); URL.revokeObjectURL(a.href);
  });
  $("#newBtn")?.addEventListener("click", () => { $("#clear1").click(); go(1); });
}

function showRehearsal(r) {
  go(3);
  const v = r.verdict;
  if (v === "Refused") {
    $("#result").innerHTML = `<div class="card"><div class="verdict Refused">${ART.Refused}<div><h2>This script cannot be rehearsed</h2><p>${esc(r.refusal)}</p></div></div>
      <p class="meta">Nothing was run. Remove that part and rehearse the rest, or review it by hand.</p></div>${actions()}`;
    return wire(r);
  }
  const title = { Safe: "Safe: it ran cleanly and no value changed", LoudFailure: "This script would fail", SilentDataChange: "It runs, but it changes your data" }[v];
  const text = {
    Safe: `Your script ran on the copy without an error, and every stored value was the same afterwards.`,
    LoudFailure: `The database stopped it with an error, so nothing would be applied.`,
    SilentDataChange: `It succeeds without any error, but ${plural(r.rows, "row")} would hold different values afterwards.`
  }[v];
  const tables = (r.tables || []).filter(t => t.rowsChanged > 0);
  const maxRows = Math.max(1, ...tables.map(t => t.rowsBefore || 1));
  const sc = r.schema || {};
  const schemaBits = [
    ...(sc.newTables || []).map(t => `new table <b>${esc(t)}</b>`), ...(sc.droppedTables || []).map(t => `table <b>${esc(t)}</b> removed`),
    ...(sc.columns || []).flatMap(c => [...c.added.map(x => `column <b>${esc(x)}</b> added to ${esc(c.table)}`), ...c.dropped.map(x => `column <b>${esc(x)}</b> removed from ${esc(c.table)}`)])
  ];
  $("#result").innerHTML = `
    <div class="card"><div class="verdict ${v}" role="status">${ART[v]}<div><h2>${title}</h2><p>${text}</p></div></div>
    ${r.error ? `<div class="res"><h4>Why it failed</h4><div class="errbox"><b>${esc(r.error.code)}</b> · ${esc(r.error.message)}<br><code>${esc(r.error.failedAt)}</code><div class="hint">💡 ${esc(r.error.hint)}</div></div></div>` : ""}
    ${tables.length ? `<div class="res"><h4>Where values changed</h4><table class="t"><thead><tr><th>Table</th><th>Rows changed</th><th></th><th class="n" style="text-align:right">Rows in table</th></tr></thead><tbody>${tables.map(t => `<tr><td>${esc(t.table)}</td><td class="n">${t.rowsChanged.toLocaleString()}</td><td><div class="bar"><i style="width:${Math.min(100, Math.round(100 * t.rowsChanged / Math.max(1, t.rowsBefore)))}%"></i></div></td><td class="n">${(t.rowsBefore ?? 0).toLocaleString()}</td></tr>`).join("")}</tbody></table></div>` : ""}
    ${schemaBits.length ? `<div class="res"><h4>Changes to the structure</h4><ul style="margin:0;padding-left:20px">${schemaBits.map(b => `<li>${b}</li>`).join("")}</ul></div>` : ""}
    ${(r.ignoredStatements || []).length ? `<p class="meta">Left out on purpose: ${r.ignoredStatements.map(x => `<code>${esc(x)}</code>`).join(", ")}. MigProbe supplies its own transaction and always rolls it back.</p>` : ""}
    ${(r.skipped || []).length ? `<p class="meta">Too large to compare value by value, so not included: ${r.skipped.map(esc).join(", ")}.</p>` : ""}
    <details class="res"><summary style="cursor:pointer;font-weight:700">The script that was rehearsed</summary><pre class="sql">${esc(r.scriptText || "")}</pre></details>
    <p class="meta"><span class="pill ${r.rolledBack ? "Safe" : "LoudFailure"}">${r.rolledBack ? "✓ rolled back and verified" : "✕ could not verify the rollback"}</span> · ${esc(r.database)} on ${r.provider === "SqlServer" ? "SQL Server" : "PostgreSQL"} · ${plural(r.statements, "batch", "batches")} · ${((r.milliseconds || 0) / 1000).toFixed(1)} s<br>
    This is what happened on this copy's data, measured, not predicted. Other data can behave differently. A research prototype: keep your backups.</p></div>
    ${journey(v)}${actions(r.demo ? `<button class="btn" id="newBtn">Start over</button>` : "")}`;
  wire(r);
  if (!r.rolledBack) $("#result").insertAdjacentHTML("afterbegin", `<div class="seen bad"><span>!</span><div><b>The copy may not be as it was</b>The table sizes after the rollback do not match the ones before. Inspect or restore this copy before using it.</div></div>`);
}

const GLYPH = { Safe: "✓", LoudFailure: "✕", SilentDataChange: "≈", Unknown: "?" };
const NAME = { Safe: "Safe", LoudFailure: "Will fail", SilentDataChange: "Changes data", Unknown: "Cannot tell" };
function showCheck(r) {
  go(3);
  const findings = r.findings || [];
  const none = !(r.migrations || []).length;
  const rows = v => findings.filter(f => f.outcome === v).reduce((a, f) => a + (f.rows || 0), 0);
  const v = none ? "Safe" : r.verdict;
  const title = none ? "Nothing to apply" : { Safe: "Safe to apply", LoudFailure: "This migration will fail", SilentDataChange: "This migration will change your data", Unknown: "MigProbe cannot tell" }[v];
  const text = none ? "The database already has every migration in the project."
    : { Safe: "Nothing in the current data conflicts with the pending migrations.",
        LoudFailure: rows("LoudFailure") ? `${plural(rows("LoudFailure"), "row")} in your data would make the database stop it with an error.` : "The database would stop it with an error.",
        SilentDataChange: `It would succeed without any error, but ${rows("SilentDataChange") ? plural(rows("SilentDataChange"), "stored value") : "some stored values"} would be altered or lost.`,
        Unknown: "Part of it is outside what MigProbe can judge. Review that part by hand, or paste its SQL as a script and rehearse it on a copy." }[v];
  const order = ["LoudFailure", "SilentDataChange", "Unknown", "Safe"];
  const sorted = [...findings].sort((a, b) => order.indexOf(a.outcome) - order.indexOf(b.outcome));
  const item = f => `<div class="res"><div style="display:flex;gap:10px;align-items:center;flex-wrap:wrap"><span class="pill ${esc(f.outcome)}">${GLYPH[f.outcome]} ${NAME[f.outcome]}</span><b>${esc(f.title)}</b>${f.rows ? `<span class="meta" style="margin:0">${plural(f.rows, "row")}</span>` : ""}</div>
      <p class="meta" style="margin-top:6px">${esc(f.reason)}</p><p style="margin-top:6px;font-size:15px"><b>What it means:</b> ${esc(f.meaning)}<br><b>What to do:</b> ${esc(f.action)}</p></div>`;
  const problems = sorted.filter(f => f.outcome !== "Safe"), passed = sorted.filter(f => f.outcome === "Safe");
  $("#result").innerHTML = `
    <div class="card"><div class="verdict ${v}" role="status">${ART[v]}<div><h2>${esc(title)}</h2><p>${esc(text)}</p></div></div>
    ${problems.map(item).join("")}
    ${passed.length ? `<details class="res"><summary style="cursor:pointer;font-weight:700">${plural(passed.length, "check")} found no problem</summary>${passed.map(item).join("")}</details>` : ""}
    ${r.script ? `<details class="res"><summary style="cursor:pointer;font-weight:700">The SQL that EF Core would run</summary><pre class="sql">${esc(r.script)}</pre></details>` : ""}
    <p class="meta">Checked <b>${esc(r.database)}</b> on ${r.provider === "SqlServer" ? "SQL Server" : "PostgreSQL"} · ${((r.milliseconds || 0) / 1000).toFixed(1)} s · SELECT queries only, nothing was changed.<br>
    ${r.migrations?.length ? "Pending: " + esc(r.migrations.join(", ")) + "<br>" : ""}A prediction from the data as it is now. A research prototype: keep your backups.</p></div>
    ${none ? "" : journey(v)}${actions()}`;
  wire(r);
}

// ---------------------------------------------------------------- remember non-secret form values
const KEEP = ["srv", "prt", "dbn", "usr"];
KEEP.forEach(id => { const v = localStorage.getItem("mp." + id); if (v) $("#" + id).value = v; $("#" + id).addEventListener("change", e => localStorage.setItem("mp." + id, e.target.value)); });
applyMode();
