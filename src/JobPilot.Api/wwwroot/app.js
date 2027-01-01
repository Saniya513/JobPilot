const STAGES = ["Saved", "Applied", "Screening", "Interviewing", "Offer", "Accepted", "Rejected", "Withdrawn"];
const $ = (sel, root = document) => root.querySelector(sel);

const state = { apps: [], focusStage: null, resumes: [], resumeId: null, search: "", openId: null, editingId: null, authMode: "signin", resetToken: null };

// On a 401, api() swaps the refresh token for a new pair and retries once.
const auth = {
  get() { try { return JSON.parse(localStorage.getItem("jobpilot.auth")); } catch { return null; } },
  set(value) { try { localStorage.setItem("jobpilot.auth", JSON.stringify(value)); } catch { /* private mode */ } },
  clear() { try { localStorage.removeItem("jobpilot.auth"); } catch { /* ignore */ } },
};
let session = auth.get();

function saveSession(res) {
  session = { token: res.token, refreshToken: res.refreshToken, user: res.user };
  auth.set(session);
}

// Several requests can hit an expired token at once; they all wait for the same single refresh.
let refreshing = null;
function refreshSession() {
  if (!session?.refreshToken) return Promise.resolve(false);
  refreshing ??= fetch("/api/auth/refresh", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ refreshToken: session.refreshToken }),
  })
    .then(async (res) => {
      if (!res.ok) return false;
      saveSession(await res.json());
      return true;
    })
    .catch(() => false)
    .finally(() => { refreshing = null; });
  return refreshing;
}

async function api(path, options = {}, retried = false) {
  const headers = {};
  if (options.body) headers["Content-Type"] = "application/json";
  if (session?.token) headers.Authorization = `Bearer ${session.token}`;
  if (TIME_ZONE) headers["X-Time-Zone"] = TIME_ZONE; // so "overdue" follows the user's date, not the server's
  const res = await fetch(path, { ...options, headers, body: options.body ? JSON.stringify(options.body) : undefined });
  if (res.status === 401 && !path.startsWith("/api/auth/")) {
    if (!retried && await refreshSession()) return api(path, options, true);
    signOut();
    throw new Error("Please sign in again.");
  }
  if (res.status === 204) return null;
  const data = await res.json().catch(() => null);
  if (!res.ok) {
    const msg = data?.detail || (data?.errors && Object.values(data.errors).flat().join(" ")) || data?.title || `Request failed (${res.status})`;
    throw new Error(msg);
  }
  return data;
}

const esc = (v) => String(v ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const TIME_ZONE = (() => { try { return Intl.DateTimeFormat().resolvedOptions().timeZone; } catch { return null; } })();
// Follow-ups are due on a date. The server stores that date at midnight UTC, so show it in UTC to keep the same day.
const fmtDue = (d) => {
  if (!d) return "";
  const [y, m, day] = String(d).slice(0, 10).split("-").map(Number);
  return new Date(Date.UTC(y, m - 1, day)).toLocaleDateString(undefined, { month: "short", day: "numeric", year: "numeric", timeZone: "UTC" });
};
const localToday = () => { const n = new Date(); return `${n.getFullYear()}-${String(n.getMonth() + 1).padStart(2, "0")}-${String(n.getDate()).padStart(2, "0")}`; };
const dueState = (d) => { const day = String(d).slice(0, 10), today = localToday(); return day < today ? "overdue" : day === today ? "today" : ""; };
const fmtDate = (d) => (d ? new Date(d).toLocaleDateString(undefined, { month: "short", day: "numeric", year: "numeric" }) : "");
const scoreClass = (s) => (s >= 70 ? "good" : s >= 40 ? "warn" : "bad");

function toast(msg) {
  const t = $("#toast");
  t.textContent = msg;
  t.hidden = false;
  clearTimeout(toast.timer);
  toast.timer = setTimeout(() => (t.hidden = true), 2600);
}

async function refresh() {
  const q = state.search ? `?search=${encodeURIComponent(state.search)}` : "";
  const [apps, stats, due] = await Promise.all([api(`/api/applications${q}`), api("/api/stats"), api("/api/followups/upcoming?days=7")]);
  state.apps = apps;
  $("#welcome").hidden = stats.total > 0;
  renderStats(stats);
  renderDue(due);
  renderBoard();
}

async function loadResumes() {
  state.resumes = await api("/api/resumes");
}

function renderStats(s) {
  const active = s.byStatus.Applied + s.byStatus.Screening + s.byStatus.Interviewing + s.byStatus.Offer;
  $("#stats").innerHTML = [
    ["Tracked", s.total],
    ["In progress", active],
    ["Interviews", s.byStatus.Interviewing],
    ["Offers", s.byStatus.Offer + s.byStatus.Accepted],
    ["Response rate", `${Math.round(s.responseRate * 100)}%`],
    ["Follow-ups overdue", s.overdueFollowUps, s.overdueFollowUps > 0],
  ].map(([label, value, alert]) => `<div class="stat${alert ? " alert" : ""}"><b>${esc(value)}</b><small>${esc(label)}</small></div>`).join("");
  $("#summary-line").textContent = s.total === 0
    ? "Nothing tracked yet."
    : `${s.total} tracked, ${active} in progress${s.upcomingFollowUps ? `, ${s.upcomingFollowUps} follow-up${s.upcomingFollowUps === 1 ? "" : "s"} coming up` : ""}.`;
}

function renderDue(items) {
  const urgent = items.filter((f) => f.isOverdue || f.isDueToday).length;
  $("#followup-badge").hidden = urgent === 0;
  $("#followup-badge").textContent = urgent;
  const el = $("#due");
  el.hidden = items.length === 0;
  el.innerHTML = `<strong>Follow-ups this week</strong><ul>${items.map((f) =>
    `<li><span class="${f.isOverdue ? "overdue" : ""}">${fmtDue(f.dueAt)}${f.isOverdue ? " (overdue)" : f.isDueToday ? " (today)" : ""}</span> · ${esc(f.title)} · <a href="#" data-open="${f.applicationId}">${esc(f.company)}</a></li>`).join("")}</ul>`;
}

// One column per stage. Clicking a column's header shows only that stage, with roomier cards and tabs to switch
// stages or go back to all of them. Cards can be dragged onto a column or a tab to move them.
function renderBoard() {
  const inStage = (stage) => state.apps.filter((a) => a.status === stage);
  const board = $("#board");
  const focus = state.focusStage;
  board.classList.toggle("focused", Boolean(focus));
  if (focus) {
    const cards = inStage(focus);
    board.innerHTML = `
      <nav class="stage-tabs" aria-label="Stages">
        <button class="stage-tab all" data-focus="">← All stages</button>
        ${STAGES.map((s) => `<button class="stage-tab${s === focus ? " current" : ""}" data-stage="${s}" data-focus="${s}" aria-pressed="${s === focus}">${s}<span class="count">${inStage(s).length}</span></button>`).join("")}
      </nav>
      <section class="lane" data-stage="${focus}">
        <div class="cards">${cards.map(cardHtml).join("") || `<div class="lane-empty">No applications in ${focus}</div>`}</div>
      </section>`;
    return;
  }
  board.innerHTML = STAGES.map((stage) => {
    const cards = inStage(stage);
    return `<section class="lane" data-stage="${stage}">
      <button class="lane-head" data-focus="${stage}" title="Show only ${stage}">${stage}<span class="count">${cards.length}</span></button>
      ${cards.map(cardHtml).join("") || (state.apps.length ? `<div class="lane-empty">None</div>` : "")}
    </section>`;
  }).join("");
}

function focusStage(stage) {
  state.focusStage = stage || null;
  renderBoard();
  $("#board").scrollIntoView({ block: "nearest" });
}

function cardHtml(a) {
  const chips = [];
  if (a.bestMatchScore != null) chips.push(`<span class="chip ${scoreClass(a.bestMatchScore)}">Match ${a.bestMatchScore}%</span>`);
  if (a.nextFollowUpAt) {
    const due = dueState(a.nextFollowUpAt);
    chips.push(`<span class="chip ${due === "overdue" ? "warn" : "followup"}">Follow up ${due === "today" ? "today" : fmtDue(a.nextFollowUpAt)}</span>`);
  }
  if (a.location) chips.push(`<span class="chip">${esc(a.location)}</span>`);
  return `<article class="card" draggable="true" data-id="${a.id}" tabindex="0">
    <div class="co">${esc(a.company)}</div>
    <div class="pos">${esc(a.position)}</div>
    ${chips.length ? `<div class="meta">${chips.join("")}</div>` : ""}
  </article>`;
}

function setupDragAndDrop() {
  const board = $("#board");
  board.addEventListener("dragstart", (e) => {
    const card = e.target.closest(".card");
    if (card) e.dataTransfer.setData("text/plain", card.dataset.id);
  });
  board.addEventListener("dragover", (e) => {
    const col = e.target.closest(".lane, .stage-tab[data-stage]");
    if (!col) return;
    e.preventDefault();
    board.querySelectorAll(".drop").forEach((c) => c !== col && c.classList.remove("drop"));
    col.classList.add("drop");
  });
  board.addEventListener("dragleave", (e) => {
    const col = e.target.closest(".lane, .stage-tab[data-stage]");
    if (col && !col.contains(e.relatedTarget)) col.classList.remove("drop");
  });
  board.addEventListener("drop", async (e) => {
    const col = e.target.closest(".lane, .stage-tab[data-stage]");
    if (!col) return;
    e.preventDefault();
    col.classList.remove("drop");
    const id = Number(e.dataTransfer.getData("text/plain"));
    const app = state.apps.find((a) => a.id === id);
    if (!app || app.status === col.dataset.stage) return;
    await moveTo(id, col.dataset.stage);
  });
  board.addEventListener("click", (e) => {
    const toggle = e.target.closest("[data-focus]");
    if (toggle) return focusStage(toggle.dataset.focus);
    const card = e.target.closest(".card");
    if (card) openDrawer(Number(card.dataset.id));
  });
  board.addEventListener("keydown", (e) => {
    const card = e.target.closest(".card");
    if (card && e.key === "Enter") openDrawer(Number(card.dataset.id));
  });
}

async function moveTo(id, stage, note) {
  try {
    await api(`/api/applications/${id}/status`, { method: "PATCH", body: { status: stage, note: note || null } });
    toast(`Moved to ${stage}`);
    await refresh();
    if (state.openId === id) await openDrawer(id);
  } catch (err) {
    toast(err.message);
  }
}

async function openDrawer(id) {
  state.openId = id;
  const [a, matches, letters] = await Promise.all([
    api(`/api/applications/${id}`), api(`/api/applications/${id}/matches`), api(`/api/applications/${id}/cover-letters`),
  ]);
  if (!state.resumes.length) await loadResumes();
  if (state.openId !== id) return; // another card was opened while this one was loading
  $("#d-title").textContent = `${a.company} · ${a.position}`;
  const resumeOptions = state.resumes.map((r) => `<option value="${r.id}">${esc(r.name)}</option>`).join("");
  const noResumes = !state.resumes.length;
  const noDescription = !a.jobDescription;

  $("#d-body").innerHTML = `
    <p class="sub">${esc(a.location || "")}${a.appliedOn ? ` · Applied ${fmtDate(a.appliedOn)}` : ""}
      ${a.jobUrl ? ` · <a href="${esc(a.jobUrl)}" target="_blank" rel="noopener">Posting</a>` : ""}</p>
    <div class="row">
      <label>Stage <select id="d-stage">${STAGES.map((s) => `<option ${s === a.status ? "selected" : ""}>${s}</option>`).join("")}</select></label>
      <button id="d-edit">Edit details</button>
      <button id="d-delete" class="danger">Delete</button>
    </div>
    ${a.notes ? `<p>${esc(a.notes)}</p>` : ""}

    <h4>Follow-ups</h4>
    <ul class="list">${a.followUps.map((f) => `<li>
        <span class="${f.isCompleted ? "done" : f.isOverdue ? "overdue" : ""}">${fmtDue(f.dueAt)}${f.isOverdue ? " (overdue)" : f.isDueToday ? " (today)" : ""} · ${esc(f.title)}</span>
        ${f.isCompleted ? "" : `<button class="ghost" data-complete="${f.id}">Done</button>`}
      </li>`).join("") || `<li class="empty">No follow-ups yet</li>`}</ul>
    <form id="d-followup" class="row">
      <label>Reminder <input name="title" required maxlength="200" placeholder="Email the recruiter"></label>
      <label>Due <input name="dueAt" type="date" required value="${(() => { const d = new Date(Date.now() + 7 * 864e5); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`; })()}"></label>
      <button type="submit">Add</button>
    </form>

    <h4>Resume match</h4>
    ${noDescription ? `<p class="sub">Add the job description (Edit details) to use matching and cover letters.</p>` : ""}
    ${noResumes ? `<p class="sub">Save a resume first (Resumes, top right).</p>` : ""}
    <div class="row">
      <label>Resume <select id="d-resume" ${noResumes ? "disabled" : ""}>${resumeOptions}</select></label>
      <button id="d-match" data-label="Score match" data-blocked="${noResumes || noDescription ? 1 : 0}">Score match</button>
    </div>
    <p class="sub busy-note" id="match-note" hidden>${BUSY_NOTE}</p>
    <div id="d-match-result">${matches[0] ? matchHtml(matches[0]) : ""}</div>
    ${matches.length > 1 ? `<p class="sub">Earlier scores: ${matches.slice(1).map((m) => `${m.score}% (${fmtDate(m.createdAt)})`).join(", ")}</p>` : ""}

    <h4>Cover letter</h4>
    <p class="sub">A draft is only a starting point. Read every line, fix anything that isn't true, and add your own details before you send it.</p>
    <div class="row">
      <label>Tone <select id="d-tone"><option>professional</option><option>friendly</option><option>concise</option></select></label>
      <label>Your name <input id="d-name" maxlength="200" placeholder="Optional"></label>
      <button id="d-letter" data-label="Draft letter" data-blocked="${noResumes || noDescription ? 1 : 0}">Draft letter</button>
    </div>
    <p class="sub busy-note" id="letter-note" hidden>${BUSY_NOTE}</p>
    <div id="d-letters">${letters.map(letterHtml).join("")}</div>

    <h4>Stage history</h4>
    <ul class="list">${a.stageHistory.map((s) => `<li><span>${s.fromStatus ? `${s.fromStatus} → ` : ""}<b>${s.toStatus}</b>${s.note ? ` · ${esc(s.note)}` : ""}</span><small>${fmtDate(s.changedAt)}</small></li>`).join("")}</ul>
  `;
  $("#drawer").hidden = false;

  $("#d-stage").onchange = (e) => moveTo(id, e.target.value);
  $("#d-edit").onclick = () => openAppForm(a);
  $("#d-delete").onclick = async () => {
    if (!window.confirm(`Delete ${a.company} and everything attached to it?`)) return;
    await api(`/api/applications/${id}`, { method: "DELETE" });
    closeDrawer();
    toast("Deleted");
    refresh();
  };
  $("#d-followup").onsubmit = async (e) => {
    e.preventDefault();
    const f = new FormData(e.target);
    try {
      await api(`/api/applications/${id}/followups`, { method: "POST", body: { title: f.get("title"), dueAt: `${f.get("dueAt")}T00:00:00` } });
      await Promise.all([refresh(), openDrawer(id)]);
    } catch (err) { toast(err.message); }
  };
  $("#d-body").querySelectorAll("[data-complete]").forEach((b) => (b.onclick = async () => {
    await api(`/api/followups/${b.dataset.complete}/complete`, { method: "POST" });
    await Promise.all([refresh(), openDrawer(id)]);
  }));
  $("#d-match").onclick = () => {
    const body = { resumeId: Number($("#d-resume").value) };
    startJob(id, "match", () => api(`/api/applications/${id}/match`, { method: "POST", body }), (m) => {
      if (state.openId === id) $("#d-match-result").innerHTML = matchHtml(m);
      else toast(`Match score ready for ${a.company}`);
      refresh();
    });
  };
  $("#d-letter").onclick = () => {
    const body = { resumeId: Number($("#d-resume").value), tone: $("#d-tone").value, applicantName: $("#d-name").value || null };
    startJob(id, "letter", () => api(`/api/applications/${id}/cover-letter`, { method: "POST", body }), (c) => {
      if (state.openId === id) { $("#d-letters").insertAdjacentHTML("afterbegin", letterHtml(c)); toast("Draft saved"); }
      else toast(`Cover letter ready for ${a.company}. Open its card to see it.`);
    });
  };
  showBusy(id);
  $("#d-letters").onclick = async (e) => {
    const box = e.target.closest("[data-letter]");
    const action = e.target.dataset.action;
    if (!box || !action) return;
    e.preventDefault();
    const letterId = box.dataset.letter;
    const text = $("textarea", box).value;
    try {
      if (action === "save") {
        await api(`/api/cover-letters/${letterId}`, { method: "PUT", body: { text } });
        localStorage.removeItem(editKey(letterId));
        $(".unsaved", box)?.remove();
        toast("Letter saved");
      } else if (action === "copy") {
        await navigator.clipboard?.writeText(text);
        toast("Copied");
      } else if (action === "delete" && window.confirm("Delete this cover letter?")) {
        await api(`/api/cover-letters/${letterId}`, { method: "DELETE" });
        localStorage.removeItem(editKey(letterId));
        box.remove();
      }
    } catch (err) { toast(err.message); }
  };
  // Edits not yet saved are kept in this browser, so closing the panel, moving the card or refreshing doesn't lose them.
  $("#d-letters").oninput = (e) => {
    const box = e.target.closest("[data-letter]");
    if (!box || !e.target.matches("textarea")) return;
    localStorage.setItem(editKey(box.dataset.letter), e.target.value);
    if (!$(".unsaved", box)) $("small", box).insertAdjacentHTML("beforeend", UNSAVED);
  };
}

const editKey = (letterId) => `jobpilot.letter-edit.${letterId}`;
const UNSAVED = ` <span class="unsaved">· unsaved edits, press Save edits to keep them</span>`;

function letterHtml(c) {
  const pending = localStorage.getItem(editKey(c.id));
  const text = pending !== null && pending !== c.text ? pending : c.text;
  return `<div class="result" data-letter="${c.id}">
    <small class="sub">${esc(c.tone)} · ${providerLabel(c.provider)} · ${fmtDate(c.createdAt)}${c.updatedAt !== c.createdAt ? " · edited" : ""}${text !== c.text ? UNSAVED : ""}</small>
    <textarea class="letter-edit" aria-label="Cover letter text">${esc(text)}</textarea>
    <div class="dlg-actions">
      <button class="ghost danger" data-action="delete">Delete</button>
      <button class="ghost" data-action="copy">Copy</button>
      <button data-action="save">Save edits</button>
    </div>
  </div>`;
}

const providerLabel = (p) => ({ template: "fill-in template, no AI", keyword: "keyword match, no AI", claude: "by Claude", ollama: "by local AI (Ollama)", "hosted-ai": "by AI" }[p] ?? `by ${esc(p)}`);

function matchHtml(m) {
  const list = (items) => items.map(esc).join(", ") || "none";
  return `<div class="result">
    <span class="score ${scoreClass(m.score)}">${m.score}%</span> <small class="sub">${providerLabel(m.provider)} · ${fmtDate(m.createdAt)}</small>
    <p>${esc(m.summary)}</p>
    <p><b>Matched:</b> ${list(m.matchedSkills)}</p>
    <p><b>Missing:</b> ${list(m.missingSkills)}</p>
    ${m.suggestions.length ? `<b>Suggestions</b><ul>${m.suggestions.map((s) => `<li>${esc(s)}</li>`).join("")}</ul>` : ""}
  </div>`;
}

// Resume matches and cover letters keep running when the panel is closed or another card is opened.
// Each result is saved on the server and shown on its own application, never on whichever panel happens to be open.
const BUSY_NOTE = "Working on it. With local AI this can take a few minutes. You can close this panel: the result is saved when it's ready.";
const jobs = new Set();

function startJob(appId, kind, run, onDone) {
  const key = `${appId}:${kind}`;
  if (jobs.has(key)) return;
  jobs.add(key);
  showBusy(appId);
  run().then(onDone, (err) => toast(err.message)).finally(() => { jobs.delete(key); showBusy(appId); });
}

function showBusy(appId) {
  if (state.openId !== appId) return;
  for (const kind of ["match", "letter"]) {
    const button = $(`#d-${kind}`);
    if (!button) continue;
    const running = jobs.has(`${appId}:${kind}`);
    button.disabled = running || button.dataset.blocked === "1";
    button.textContent = running ? "Working…" : button.dataset.label;
    $(`#${kind}-note`).hidden = !running;
  }
}

async function busy(button, fn) {
  const label = button.textContent;
  button.disabled = true;
  button.textContent = "Working…";
  const slow = setTimeout(() => (button.textContent = "Still working…"), 6000);
  try { await fn(); } catch (err) { toast(err.message); } finally { clearTimeout(slow); button.disabled = false; button.textContent = label; }
}

function closeDrawer() {
  state.openId = null;
  $("#drawer").hidden = true;
}

function openAppForm(app) {
  const form = $("#form-app");
  form.reset();
  state.editingId = app?.id ?? null;
  $("#form-app-title").textContent = app ? "Edit application" : "New application";
  $("#form-app-error").textContent = "";
  $("#import-row").hidden = !!app;
  $("#import-url").value = "";
  if (app) for (const el of form.elements) if (el.name && app[el.name] != null) el.value = app[el.name];
  $("#dlg-app").showModal();
}

async function saveAppForm(e) {
  e.preventDefault();
  const f = new FormData(e.target);
  const val = (k) => (f.get(k) || "").trim() || null;
  const num = (k) => (f.get(k) ? Number(f.get(k)) : null);
  const body = {
    company: val("company"), position: val("position"), location: val("location"), jobUrl: val("jobUrl"),
    jobDescription: val("jobDescription"), salaryMin: num("salaryMin"), salaryMax: num("salaryMax"), notes: val("notes"),
  };
  try {
    if (state.editingId) {
      const current = state.apps.find((a) => a.id === state.editingId);
      await api(`/api/applications/${state.editingId}`, { method: "PUT", body: { ...body, appliedOn: current?.appliedOn ?? null } });
    } else {
      await api("/api/applications", { method: "POST", body });
    }
    $("#dlg-app").close();
    toast("Saved");
    await refresh();
    if (state.editingId) openDrawer(state.editingId);
  } catch (err) {
    $("#form-app-error").textContent = err.message;
  }
}

async function openResumes() {
  await loadResumes();
  editResume(null);
  renderResumes();
  $("#dlg-resumes").showModal();
}

// Fills the form with a saved resume so it can be read and changed, or clears it to add a new one.
function editResume(r) {
  state.resumeId = r ? r.id : null;
  const form = $("#form-resume");
  form.reset();
  if (r) { form.name.value = r.name; form.content.value = r.content; }
  $("#resume-form-title").textContent = r ? `Editing “${r.name}”` : "Add a resume";
  $("#resume-submit").textContent = r ? "Save changes" : "Save resume";
  $("#resume-new").hidden = !r;
  $("#resume-edit-note").hidden = !r;
}

function renderResumes() {
  $("#resume-list").innerHTML = state.resumes.map((r) =>
    `<li class="${r.id === state.resumeId ? "current" : ""}"><button class="link-btn" data-open-resume="${r.id}" title="Open to read or edit">${esc(r.name)}</button>
      <small class="sub">${fmtDate(r.createdAt)}</small>
      <span class="grow"></span>
      <button class="ghost" data-open-resume="${r.id}">Open</button>
      <button class="ghost danger" data-del-resume="${r.id}">Delete</button></li>`
  ).join("") || `<li class="empty">No resumes saved yet</li>`;
  $("#resume-list").querySelectorAll("[data-open-resume]").forEach((b) => (b.onclick = () => {
    editResume(state.resumes.find((r) => r.id === Number(b.dataset.openResume)));
    renderResumes();
    $("#form-resume [name=content]").focus();
  }));
  $("#resume-list").querySelectorAll("[data-del-resume]").forEach((b) => (b.onclick = async () => {
    if (!window.confirm("Delete this resume?")) return;
    await api(`/api/resumes/${b.dataset.delResume}`, { method: "DELETE" });
    if (state.resumeId === Number(b.dataset.delResume)) editResume(null);
    await loadResumes();
    renderResumes();
  }));
}

function toggleMenu(open) {
  $("#account-menu").hidden = !open;
  $("#account-btn").setAttribute("aria-expanded", String(open));
}

async function openFollowUps() {
  const items = await api("/api/followups/upcoming?days=30").catch((err) => { toast(err.message); return null; });
  if (!items) return;
  $("#followup-list").innerHTML = items.map((f) => `<li>
      <span><span class="${f.isOverdue ? "overdue" : ""}">${fmtDue(f.dueAt)}${f.isOverdue ? " (overdue)" : f.isDueToday ? " (today)" : ""}</span> · ${esc(f.title)}</span>
      <a href="#" data-open="${f.applicationId}">${esc(f.company)}</a>
    </li>`).join("") || `<li class="empty">No open follow-ups. Add one from an application's panel.</li>`;
  $("#dlg-followups").showModal();
}

function showAuth() {
  $("#app").hidden = true;
  $("#drawer").hidden = true;
  $("#auth").hidden = false;
  setAuthMode(state.resetToken ? "reset" : "signin");
}

// The sign-in card has four modes: signin, register, forgot (ask for a reset email) and reset (choose a new password).
function setAuthMode(mode) {
  state.authMode = mode;
  const f = $("#form-auth");
  const show = (id, visible) => {
    $(id).hidden = !visible;
    const input = $("input", $(id));
    if (input) input.required = visible;
  };
  show("#auth-name-row", mode === "register");
  show("#auth-email-row", mode !== "reset");
  show("#auth-password-row", mode !== "forgot");
  $("#auth-forgot-row").hidden = mode !== "signin";
  $("#auth-password-label").textContent = mode === "reset" ? "New password" : "Password";
  $("[name=password]", f).autocomplete = mode === "signin" ? "current-password" : "new-password";
  $("#auth-submit").textContent = { signin: "Sign in", register: "Create account", forgot: "Email me a reset link", reset: "Set new password" }[mode];
  $("#auth-sub").textContent = {
    signin: "Sign in to your job search.",
    register: "Create an account to start tracking applications.",
    forgot: "Enter your email and we'll send you a link to choose a new password.",
    reset: "Choose a new password for your account.",
  }[mode];
  $("#auth-title").textContent = { signin: "Welcome back", register: "Create your account", forgot: "Reset your password", reset: "Choose a new password" }[mode];
  $("#auth-toggle").textContent = mode === "signin" ? "New here? Create an account" : "Back to sign in";
  $("#auth-error").textContent = "";
  $("#auth-notice").textContent = "";
}

async function submitAuth(e) {
  e.preventDefault();
  const f = new FormData(e.target);
  const mode = state.authMode;
  try {
    if (mode === "forgot") {
      const res = await api("/api/auth/forgot-password", { method: "POST", body: { email: f.get("email") } });
      e.target.reset();
      $("#auth-notice").textContent = res?.message || "Check your email for a reset link.";
      return;
    }
    if (mode === "reset") {
      await api("/api/auth/reset-password", { method: "POST", body: { token: state.resetToken, newPassword: f.get("password") } });
      state.resetToken = null;
      e.target.reset();
      setAuthMode("signin");
      $("#auth-notice").textContent = "Password changed. Sign in with your new password.";
      return;
    }
    const body = { email: f.get("email"), password: f.get("password") };
    if (mode === "register") body.displayName = f.get("displayName");
    saveSession(await api(mode === "register" ? "/api/auth/register" : "/api/auth/login", { method: "POST", body }));
    e.target.reset();
    showApp();
  } catch (err) {
    $("#auth-error").textContent = err.message;
  }
}

function signOut() {
  // fire and forget, local sign out works either way
  if (session?.refreshToken) {
    fetch("/api/auth/logout", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ refreshToken: session.refreshToken }) }).catch(() => {});
  }
  session = null;
  auth.clear();
  state.resumes = [];
  state.apps = [];
  showAuth();
}

function showApp() {
  $("#auth").hidden = true;
  $("#app").hidden = false;
  const name = session.user.displayName || session.user.email;
  $("#user-name").textContent = name;
  $("#user-email").textContent = session.user.email || "";
  $("#account-btn").textContent = name.split(/\s+/).filter(Boolean).slice(0, 2).map((w) => w[0].toUpperCase()).join("") || "?";
  refresh().catch((err) => toast(err.message));
}

async function importJob(button) {
  const url = $("#import-url").value.trim();
  if (!url) return toast("Paste the link to the job posting first");
  await busy(button, async () => {
    try {
      const job = await api("/api/applications/import", { method: "POST", body: { url } });
      const form = $("#form-app");
      const fill = (name, value) => { if (value != null && value !== "") form.elements[name].value = value; };
      fill("company", job.company);
      fill("position", job.position);
      fill("location", job.location);
      fill("jobUrl", job.jobUrl);
      fill("jobDescription", job.jobDescription);
      fill("salaryMin", job.salaryMin);
      fill("salaryMax", job.salaryMax);
      $("#form-app-error").textContent = "";
      toast("Imported. Check the details, then Save.");
    } catch (err) {
      $("#form-app-error").textContent = err.message;
    }
  });
}

// A password reset email links to /#reset-password=TOKEN. Take the token, clear it from the address bar,
// and sign out of any current session so the reset form shows.
function takeResetToken() {
  const reset = location.hash.match(/^#reset-password=([\w-]+)$/);
  if (!reset) return false;
  state.resetToken = reset[1];
  history.replaceState(null, "", location.pathname);
  session = null;
  auth.clear();
  return true;
}

function init() {
  $("#form-auth").onsubmit = submitAuth;
  $("#auth-toggle").onclick = (e) => { e.preventDefault(); state.resetToken = null; setAuthMode(state.authMode === "signin" ? "register" : "signin"); };
  $("#auth-forgot").onclick = (e) => { e.preventDefault(); setAuthMode("forgot"); };
  $("#btn-logout").onclick = (e) => { e.preventDefault(); toggleMenu(false); signOut(); };
  $("#btn-import").onclick = (e) => importJob(e.target);
  setupDragAndDrop();
  $("#btn-new").onclick = () => openAppForm(null);
  $("#btn-welcome-new").onclick = () => openAppForm(null);
  $("#nav-resumes").onclick = (e) => { e.preventDefault(); openResumes(); };
  $("#menu-resumes").onclick = () => { toggleMenu(false); openResumes(); };
  $("#nav-board").onclick = (e) => { e.preventDefault(); closeDrawer(); if (state.focusStage) focusStage(null); window.scrollTo({ top: 0, behavior: "smooth" }); };
  $("#nav-followups").onclick = (e) => { e.preventDefault(); openFollowUps(); };
  $("#account-btn").onclick = () => toggleMenu($("#account-menu").hidden);
  document.addEventListener("click", (e) => { if (!e.target.closest(".account")) toggleMenu(false); });
  $("#followup-list").addEventListener("click", (e) => {
    const link = e.target.closest("[data-open]");
    if (link) { e.preventDefault(); $("#dlg-followups").close(); openDrawer(Number(link.dataset.open)); }
  });
  $("#d-close").onclick = closeDrawer;
  $("#form-app").onsubmit = saveAppForm;
  $("#resume-new").onclick = () => { editResume(null); renderResumes(); };
  $("#form-resume").onsubmit = async (e) => {
    e.preventDefault();
    const f = new FormData(e.target);
    try {
      const body = { name: f.get("name"), content: f.get("content") };
      const editing = state.resumeId;
      const saved = editing
        ? await api(`/api/resumes/${editing}`, { method: "PUT", body })
        : await api("/api/resumes", { method: "POST", body });
      await loadResumes();
      editResume(editing ? state.resumes.find((r) => r.id === saved.id) : null);
      renderResumes();
      toast(editing ? "Resume updated" : "Resume saved");
    } catch (err) { toast(err.message); }
  };
  document.querySelectorAll("dialog [data-close]").forEach((b) => (b.onclick = () => b.closest("dialog").close()));
  document.addEventListener("keydown", (e) => { if (e.key === "Escape" && !document.querySelector("dialog[open]")) closeDrawer(); });
  $("#due").addEventListener("click", (e) => {
    const link = e.target.closest("[data-open]");
    if (link) { e.preventDefault(); openDrawer(Number(link.dataset.open)); }
  });
  let timer;
  $("#search").oninput = (e) => {
    clearTimeout(timer);
    timer = setTimeout(() => { state.search = e.target.value.trim(); refresh(); }, 250);
  };
  window.addEventListener("hashchange", () => { if (takeResetToken()) showAuth(); });
  takeResetToken();
  if (session?.token) showApp();
  else showAuth();
}

init();
