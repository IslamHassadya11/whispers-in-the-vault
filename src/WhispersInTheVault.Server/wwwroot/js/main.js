// Whispers in the Vault client: connects to the C# server, shows the menus and the HUD,
// and sends which keys are held. The server decides everything else.
import * as THREE from "three";
import { World } from "./world.js";
import { Character } from "./characters.js";

const $ = (id) => document.getElementById(id);
const params = new URLSearchParams(location.search);
const canvas = $("stage");
const world = new World(canvas);

let ws = null, me = null, map = null, state = null, lastPhase = null;
const keys = new Set();
let useHeld = false;

// ------------------------------------------------------------------ network

function connect(first) {
  if (ws) return;
  ws = new WebSocket((location.protocol === "https:" ? "wss://" : "ws://") + location.host + "/ws");
  ws.onopen = () => send(first);
  ws.onmessage = (e) => onMessage(JSON.parse(e.data));
  ws.onclose = () => { ws = null; if (me) toast("Disconnected from the server."); };
}
function send(msg) { if (ws && ws.readyState === WebSocket.OPEN) ws.send(JSON.stringify(msg)); }

function onMessage(msg) {
  if (msg.t === "welcome") {
    me = msg.you;
    map = msg.map;
    world.build(map);
    prepareMinimap();
    $("roomCode").textContent = msg.code;
    history.replaceState(null, "", "?room=" + msg.code);
    if (params.get("demo")) startDemo();
  } else if (msg.t === "state") {
    state = msg.s;
    renderUi();
  } else if (msg.t === "error") {
    toast(msg.message);
  } else if (msg.t === "cctv") {
    openCctv(msg.frames);
  } else if (msg.t === "doorlog") {
    openDoorLog(msg.lines);
  }
}

function playerName() {
  const n = $("name").value.trim() || localStorage.getItem("heist-name") || "Player";
  localStorage.setItem("heist-name", n);
  return n;
}

$("name").value = localStorage.getItem("heist-name") || "";
$("code").value = params.get("room") || "";
$("create").onclick = () => connect({ t: "create", name: playerName() });
$("join").onclick = () => connect({ t: "join", name: playerName(), code: $("code").value });
$("code").onkeydown = (e) => { if (e.key === "Enter") $("join").click(); };
$("solo").onclick = () => { params.set("demo", "1"); connect({ t: "create", name: playerName() }); };
$("addBot").onclick = () => send({ t: "addBot" });
$("start").onclick = () => send({ t: "start" });
$("again").onclick = () => send({ t: "lobby" });
$("skip").onclick = () => send({ t: "vote", target: -1 });
$("rival").onchange = () => send({ t: "settings", rival: $("rival").checked });
document.querySelectorAll(".overlay .close").forEach((b) => (b.onclick = () => closeModal(b.closest(".overlay"))));
$("rumorForm").onsubmit = (e) => {
  e.preventDefault();
  send({ t: "rumor", target: +$("rumorWho").value, room: $("rumorRoom").value });
};
$("chatForm").onsubmit = (e) => {
  e.preventDefault();
  const text = $("chatInput").value.trim();
  if (text) send({ t: "chat", text });
  $("chatInput").value = "";
};

let demoStarted = false;
function startDemo() {
  if (demoStarted) return;
  demoStarted = true;
  const rival = params.get("rival") === "1";
  for (let i = 0; i < (rival ? 7 : 5); i++) send({ t: "addBot" });
  if (rival) send({ t: "settings", rival: true });
  send({ t: "start" });
  if (params.get("demo") === "meeting") setTimeout(() => send({ t: "huddle" }), 4200);
  if (params.get("view") === "first") setCamera("first");
}

// -------------------------------------------------------------------- input

// Every action the server offers comes with its key; the buttons are built from that list.
const ICONS = {
  use: '<path d="M8 13V5a2 2 0 1 1 4 0v6m0-1V4a2 2 0 1 1 4 0v7m0-3a2 2 0 1 1 4 0v6a7 7 0 0 1-7 7h-1a7 7 0 0 1-6-3l-3-5a2 2 0 0 1 3-2l2 2"/>',
  report: '<path d="M3 11v2a1 1 0 0 0 1 1h2l5 4V6L6 10H4a1 1 0 0 0-1 1zm13-3a5 5 0 0 1 0 8m3-11a9 9 0 0 1 0 14"/>',
  huddle: '<path d="M12 3a6 6 0 0 0-6 6v4l-2 3h16l-2-3V9a6 6 0 0 0-6-6zm-2 16a2 2 0 0 0 4 0"/>',
  arrest: '<circle cx="7" cy="14" r="4"/><circle cx="17" cy="14" r="4"/><path d="M11 12h2M7 10V6m10 4V6"/>',
  sabotage: '<path d="M7 18v-6a5 5 0 0 1 10 0v6M5 21h14v-3H5zM12 2v2m8 4-1.5 1M4 8l1.5 1"/>',
  scan: '<path d="M12 3a7 7 0 0 0-7 7c0 4 2 6 2 10m5-14a4 4 0 0 0-4 4c0 3 1 5 1 9m3-10v3c0 3 1 5 1 7m3-13a7 7 0 0 1 2 5c0 2 0 3-1 5"/>',
  cctv: '<path d="M3 7h13l3 3v4l-3 3H3zM19 10l3-2v8l-3-2"/><circle cx="9" cy="12" r="2"/>',
  doorlog: '<path d="M6 3h12v18H6zM9 7h6M9 11h6M9 15h4"/>',
  disguise: '<path d="M3 10c3-4 15-4 18 0-1 5-4 7-9 7s-8-2-9-7zm5 1h2m4 0h2"/>',
  swipe: '<path d="M5 12a7 7 0 0 1 14 0v5a3 3 0 0 1-3 3H8a3 3 0 0 1-3-3zM9 8l-2-4h10l-2 4M12 11v6m-2-4h4"/>',
  powercut: '<path d="M9 18h6m-5 3h4M12 3a6 6 0 0 0-3 11v2h6v-2a6 6 0 0 0-3-11zM3 3l18 18"/>',
  lock: '<rect x="5" y="11" width="14" height="10" rx="2"/><path d="M8 11V7a4 4 0 0 1 8 0v4"/>',
  radio: '<rect x="4" y="8" width="16" height="13" rx="2"/><path d="M8 8l8-5M8 14h4m4 0h.01M8 17h4"/>',
  plant: '<path d="M7 11V5a2 2 0 1 1 4 0v5m0-4a2 2 0 1 1 4 0v5m0-3a2 2 0 1 1 4 0v5a7 7 0 0 1-7 7c-3 0-5-1-7-4l-2-4a2 2 0 0 1 3-2"/>',
  wipe: '<path d="M4 7h16M10 11v6m4-6v6M6 7l1 13h10l1-13M9 7V4h6v3"/>',
};
const BLUE = new Set(["scan", "cctv", "doorlog"]);
const COP = new Set(["arrest", "sabotage", "disguise", "swipe", "powercut", "lock", "radio", "plant", "wipe"]);

function doAction(id) {
  if (!state || state.phase !== "Playing") return;
  if (id === "radio") return openRadio();
  send({ t: id });
}

addEventListener("keydown", (e) => {
  if (e.target.tagName === "INPUT" || e.target.tagName === "SELECT") return;
  const k = e.key.toLowerCase();
  if (k === "escape") return document.querySelectorAll(".overlay.modal:not(.hidden)").forEach(closeModal);
  keys.add(k);
  if (e.repeat || !state) return;
  const act = state.actions.find((a) => a.key.toLowerCase() === k);
  if (act) doAction(act.id);
  if (k === "v" && state.phase === "Playing") setCamera(world.mode === "first" ? "third" : "first");
});
addEventListener("keyup", (e) => keys.delete(e.key.toLowerCase()));
addEventListener("blur", () => keys.clear());

function setCamera(mode) {
  world.setMode(mode);
  $("camBtn").firstChild.textContent = mode === "first" ? "Over the shoulder " : "First person ";
  $("crosshair").classList.toggle("hidden", mode !== "first");
  if (mode !== "first" && document.pointerLockElement) document.exitPointerLock();
}
$("camBtn").onclick = () => setCamera(world.mode === "first" ? "third" : "first");
canvas.addEventListener("click", () => {
  if (world.mode === "first" && state?.phase === "Playing") canvas.requestPointerLock?.();
});
addEventListener("mousemove", (e) => { if (document.pointerLockElement === canvas) world.look(e.movementX, e.movementY); });
addEventListener("wheel", (e) => { world.zoom = Math.max(0.55, Math.min(1.6, world.zoom * (e.deltaY > 0 ? 1.08 : 0.92))); }, { passive: true });

setInterval(() => {
  if (!state || state.phase !== "Playing" || window.heist.autopilot) return;
  const fwd = (keys.has("w") || keys.has("arrowup") ? 1 : 0) - (keys.has("s") || keys.has("arrowdown") ? 1 : 0);
  const right = (keys.has("d") || keys.has("arrowright") ? 1 : 0) - (keys.has("a") || keys.has("arrowleft") ? 1 : 0);
  const v = world.moveVector(fwd, right);
  const busy = document.querySelector(".overlay.modal:not(.hidden)");
  send({ t: "input", x: busy ? 0 : v.x, y: busy ? 0 : v.y, use: !busy && (keys.has("e") || useHeld) });
}, 50);

// ---------------------------------------------------------------- screens

const esc = (t) => String(t).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const av = (color, cls = "") => `<span class="av ${cls}" style="background:${color}"></span>`;
const byId = (id) => state.players.find((p) => p.id === id);

function show(id) {
  for (const s of ["home", "lobby", "game"]) $(s).classList.toggle("hidden", s !== id);
  document.body.classList.toggle("playing", id === "game");
}

function renderUi() {
  const s = state;
  if (s.phase === "Lobby") {
    lastPhase = "Lobby";
    return renderLobby();
  }
  show("game");
  if (s.phase === "Playing" && (lastPhase === "Lobby" || lastPhase === null)) showIntro();
  lastPhase = s.phase;
  renderHud();
  $("meeting").classList.toggle("hidden", s.phase !== "Meeting");
  $("result").classList.toggle("hidden", s.phase !== "MeetingResult");
  $("gameover").classList.toggle("hidden", s.phase !== "GameOver");
  if (s.phase === "Meeting") renderMeeting();
  if (s.phase === "MeetingResult") renderResult();
  if (s.phase === "GameOver") renderGameOver();
  if (s.phase !== "Playing") {
    if (document.pointerLockElement) document.exitPointerLock();
    document.querySelectorAll(".overlay.modal:not(.hidden)").forEach(closeModal);
  }
  $("lookHint").classList.toggle("hidden", !(world.mode === "first" && s.phase === "Playing" && !document.pointerLockElement));
}

function renderLobby() {
  show("lobby");
  const host = state.host === me;
  const html = state.players.map((p) =>
    `<li>${av(p.color)}<span>${esc(p.name)}</span>${p.id === me ? '<span class="badge">YOU</span>' : ""}${p.id === state.host ? '<span class="badge">HOST</span>' : ""}` +
    (host && p.isBot ? `<button class="btn x" data-bot="${p.id}">Remove</button>` : "") + "</li>").join("");
  // Only touch the list when it changed, so the entry animation plays once.
  if ($("lobbyPlayers").dataset.html !== html) {
    $("lobbyPlayers").innerHTML = html;
    $("lobbyPlayers").dataset.html = html;
    $("lobbyPlayers").querySelectorAll("[data-bot]").forEach((b) => (b.onclick = () => send({ t: "removeBot", id: +b.dataset.bot })));
  }
  const n = state.players.length, min = state.minPlayers;
  $("addBot").disabled = !host || n >= 10;
  $("start").disabled = !host || n < min;
  $("rival").checked = state.rivalCrews;
  $("rival").disabled = !host;
  $("lobbyHint").textContent = host
    ? (n < min ? `You need at least ${min} players${state.rivalCrews ? " for Rival Crews" : ""} (${n}/10). Add bots to fill the crew.` : `${n} of 10 players. Ready when you are.`)
    : "Waiting for the host to start the heist...";
}

let introTimer;
function showIntro() {
  const cop = state.yourRole === "Cop";
  $("introRole").textContent = cop ? "UNDERCOVER COP" : "ROBBER";
  $("introRole").className = cop ? "cop" : "robber";
  const crew = state.rivalCrews ? ["Gold Crew", "Silver Crew"][state.yourTeam] : null;
  $("introRole").textContent = (cop ? "UNDERCOVER COP" : "ROBBER");
  $("introText").textContent = cop
    ? `Blend in${crew ? " with the " + crew : ""}. Arrest robbers, cut the lights, wear their faces, swipe the gold. Don't get caught on tape.`
    : `${crew ? "You're in the " + crew + ". " : ""}Do your tasks, open the vault with a partner, fill the van with gold and get away. One of you is secretly a cop.`;
  $("intro").classList.remove("hidden");
  clearTimeout(introTimer);
  introTimer = setTimeout(() => $("intro").classList.add("hidden"), 3500);
}

const prevDone = new Map();
let inboxSeen = 0;
function renderHud() {
  const s = state, cop = s.yourRole === "Cop", h = s.heist;
  const chip = $("roleChip");
  chip.className = cop ? "cop" : "robber";
  chip.textContent = s.youEscaped ? "🚐 You're in the van! Wait for the others."
    : s.youAreDetained ? "⛓️ You're in handcuffs. A friend can free you: hold E next to you."
    : !s.youAreAlive ? "👻 You were caught. Finish your tasks as a ghost."
    : s.disguisedAs ? `🎭 Disguised as ${s.disguisedAs}`
    : cop ? "🕵️ UNDERCOVER COP · stop the heist" : "💰 ROBBER · tasks → vault → gold → getaway";

  const crews = h.crews.map((c) => {
    const pct = Math.round(c.taskProgress * 100);
    return `<div class="crew ${c.team === 1 ? "silver" : ""} ${s.rivalCrews && c.team === s.yourTeam ? "mine" : ""}">` +
      `<div class="ptitle"><span>${esc(c.name)} · tasks</span><span>${pct}%</span></div>` +
      `<div class="bar"><div style="width:${pct}%"></div></div>` +
      `<div class="crew-stats"><span>💰 Gold in van <b>${c.loot}/${c.lootTarget}</b></span>${c.ready ? "<span>✅ ready to run</span>" : ""}</div></div>`;
  }).join("");
  if ($("crews").dataset.html !== crews) { $("crews").innerHTML = crews; $("crews").dataset.html = crews; }
  $("vaultBar").style.width = (h.vaultOpen ? 100 : Math.round(h.vaultProgress * 100)) + "%";
  $("vaultBar").classList.toggle("open", h.vaultOpen);
  $("vaultPct").textContent = h.vaultOpen ? "OPEN" : h.vaultProgress > 0 ? Math.round(h.vaultProgress * 100) + "%" : "two people, two keypads";
  $("stash").classList.toggle("hidden", h.stash == null);
  if (h.stash != null) $("stash").textContent = `🕳️ Police stash: ${h.stash}/3 bags (Locker Room)`;

  $("taskTitle").textContent = cop ? "Fake tasks (to blend in)" : "Your tasks";
  const tasks = s.tasks.map((t) =>
    `<li class="${t.done ? "done" : ""}"><i></i><div>${esc(t.name)}<small>${esc(t.room)}</small>` +
    (!t.done && t.progress > 0 ? `<div class="tbar"><b style="width:${(100 * t.progress) / t.seconds}%"></b></div>` : "") + "</div></li>").join("");
  if ($("tasks").dataset.html !== tasks) { $("tasks").innerHTML = tasks; $("tasks").dataset.html = tasks; }
  for (const t of s.tasks) {
    if (t.done && prevDone.get(t.id) === false) toast(`✓ ${t.name}`, true);
    prevDone.set(t.id, t.done);
  }

  $("alarm").classList.toggle("hidden", s.alarmLeft == null);
  if (s.alarmLeft != null) {
    $("alarmText").textContent = `Police arrive in ${Math.ceil(s.alarmLeft)}s. Hold the panel in the Lobby.`;
    $("alarmFix").textContent = s.alarmFix > 0 ? `fixing ${Math.round((100 * s.alarmFix) / 3)}%` : "";
  }
  const run = h.getawayTeam != null;
  $("getaway").classList.toggle("hidden", !run);
  if (run) {
    const crew = h.crews[h.getawayTeam]?.name;
    const mine = !s.rivalCrews || h.getawayTeam === s.yourTeam;
    $("getawayText").textContent = (s.rivalCrews ? `${crew}: ` : "") +
      (cop ? `Stop them! ${Math.ceil(h.getawayLeft)}s` : mine ? `Run to the van in the Garage! ${Math.ceil(h.getawayLeft)}s` : `They're getting away! ${Math.ceil(h.getawayLeft)}s`);
  }
  // Robbers get a flashlight circle in the dark; the cop sees through night-vision goggles.
  $("darkness").classList.toggle("hidden", !(s.inDark && s.phase === "Playing"));
  $("darkness").classList.toggle("cop", cop);
  $("darkness").classList.toggle("first", world.mode === "first");
  $("whereami").textContent = "📍 " + s.roomName + (s.inDark ? " · lights out" : "");
  const events = s.events.slice(-4).map((e) => `<li>${esc(e)}</li>`).join("");
  if ($("events").innerHTML !== events) $("events").innerHTML = events;

  for (const m of s.inbox)
    if (m.seq > inboxSeen) {
      inboxSeen = m.seq;
      const li = document.createElement("li");
      li.textContent = m.text;
      $("inbox").appendChild(li);
      setTimeout(() => li.remove(), 6000);
    }

  renderActions();
}

/** The action buttons: USE first, then whatever the server says this player can do. */
function renderActions() {
  const s = state, list = [{ id: "use", label: s.use ? s.use : "Use", key: "E", ready: !!s.use, cooldown: 0 }, ...s.actions];
  const shape = list.map((a) => a.id).join(",");
  const box = $("actions");
  if (box.dataset.shape !== shape) {
    box.dataset.shape = shape;
    box.innerHTML = list.map((a) =>
      `<button data-act="${a.id}" class="${COP.has(a.id) ? "cop" : BLUE.has(a.id) ? "blue" : ""}">` +
      `<svg viewBox="0 0 24 24">${ICONS[a.id] || ""}</svg><span class="lbl"></span><kbd>${a.key}</kbd><span class="cd"></span></button>`).join("");
    box.querySelectorAll("button").forEach((b) => {
      const act = b.dataset.act;
      if (act === "use") {
        b.onpointerdown = () => (useHeld = true);
        b.onpointerup = b.onpointerleave = () => (useHeld = false);
      } else b.onclick = () => doAction(act);
    });
  }
  list.forEach((a, i) => {
    const b = box.children[i];
    b.disabled = !a.ready;
    b.classList.toggle("ready", a.ready);
    b.title = a.label + " (" + a.key + ")";
    b.querySelector(".lbl").textContent = a.label.toUpperCase();
    b.querySelector(".cd").textContent = a.cooldown > 0 ? a.cooldown + "s" : "";
  });
}

const CHECKS = { confirmed: "✓ ON TAPE", contradicted: "✗ TAPES DISAGREE", missing: "? NOT ON ANY TAPE", wiped: "TAPES WIPED", unchecked: "not checked" };
function renderMeeting() {
  const m = state.meeting;
  const caller = byId(m.callerId), victim = m.victimId != null ? byId(m.victimId) : null;
  $("meetingKicker").textContent = victim ? "🚨 Handcuffs found" : "🔔 Emergency huddle";
  $("meetingTitle").textContent = victim ? `${caller.name} found ${victim.name} in handcuffs${m.crimeRoom ? " in the " + m.crimeRoom : ""}!` : `${caller.name} rang the bell`;
  $("meetingTimer").textContent = Math.ceil(m.timeLeft) + "s";
  const mine = byId(me), canVote = state.youAreAlive && !mine.voted;
  const grid = state.players.map((p) => {
    const out = p.caught || p.ejected;
    const al = m.alibis.find((a) => a.playerId === p.id);
    const said = al?.answer ? `<span class="alibi">said ${esc(al.answer)}<span class="check ${al.check}">${CHECKS[al.check] ?? ""}</span></span>` : "";
    const team = state.rivalCrews ? `<i class="teamdot" style="background:${p.team ? "#c8d2e6" : "#ffc83d"}"></i>` : "";
    return `<button class="vcard ${out ? "out" : ""}" data-vote="${p.id}" ${!canVote || out ? "disabled" : ""}>` +
      `${av(p.color)}<span>${team}${esc(p.name)}${p.id === me ? " (you)" : ""}${out ? " · out" : ""}${said}</span>` +
      `${p.voted ? '<span class="tick">VOTED</span>' : ""}</button>`;
  }).join("");
  if ($("voteGrid").dataset.html !== grid) {
    $("voteGrid").innerHTML = grid;
    $("voteGrid").dataset.html = grid;
    $("voteGrid").querySelectorAll("[data-vote]").forEach((b) => (b.onclick = () => send({ t: "vote", target: +b.dataset.vote })));
  }
  $("skip").disabled = !canVote;

  // Interrogation: answer once; the board shows everyone's answers and what the tapes say.
  const myAlibi = m.alibis.find((a) => a.playerId === me);
  const pending = state.youAreAlive && myAlibi && !myAlibi.answer;
  $("questionText").textContent = !state.youAreAlive ? "Only players still in the game are questioned."
    : pending ? "Where were you 15 seconds ago? The cameras may check your answer."
    : `You said: ${myAlibi?.answer ?? "-"}.`;
  const chips = pending ? map.alibiRooms.map((r) => `<button class="chip" data-room="${esc(r)}">${esc(r)}</button>`).join("") : "";
  if ($("alibiRooms").dataset.html !== chips) {
    $("alibiRooms").innerHTML = chips;
    $("alibiRooms").dataset.html = chips;
    $("alibiRooms").querySelectorAll("[data-room]").forEach((b) => (b.onclick = () => send({ t: "alibi", room: b.dataset.room })));
  }
  const rumors = m.rumors.length ? m.rumors.map((r) => `<li>“${esc(r)}”</li>`).join("") : '<li class="muted">No rumors this time.</li>';
  if ($("rumors").innerHTML !== rumors) $("rumors").innerHTML = rumors;
  $("rumorForm").classList.toggle("hidden", !m.canRumor);
  if (m.canRumor && !$("rumorWho").options.length) {
    $("rumorWho").innerHTML = state.players.filter((p) => p.id !== me && !p.caught && !p.ejected).map((p) => `<option value="${p.id}">${esc(p.name)}</option>`).join("");
    $("rumorRoom").innerHTML = map.alibiRooms.map((r) => `<option>${esc(r)}</option>`).join("");
  }
  if (!m.canRumor) $("rumorWho").innerHTML = "";
  const log = $("chatLog");
  const html = m.chat.map((c) => { const p = byId(c.playerId); return `<li>${av(p.color)}<div class="bubble"><b style="color:${p.color}">${esc(p.name)}</b>${esc(c.text)}</div></li>`; }).join("");
  if (log.dataset.html !== html) { log.innerHTML = html; log.dataset.html = html; log.scrollTop = log.scrollHeight; }
  $("chatInput").disabled = !state.youAreAlive;
}

function renderResult() {
  const v = state.lastVote;
  const p = v && v.ejectedId != null ? byId(v.ejectedId) : null;
  $("resultAvatar").innerHTML = p ? av(p.color, "lg") : "";
  $("resultText").textContent = !p ? "Nobody was voted out." : v.ejectedWasCop ? `${p.name} was the undercover cop!` : `${p.name} was not the cop...`;
  $("resultText").style.color = p && v.ejectedWasCop ? "var(--gold)" : "";
  $("resultDetail").textContent = v ? `Skipped: ${v.skips}` + Object.entries(v.tally).map(([id, n]) => ` · ${byId(+id)?.name}: ${n}`).join("") : "";
}

function renderGameOver() {
  const s = state;
  const iWon = s.winner === s.yourRole && (s.winningTeam == null || s.yourRole === "Cop" || s.winningTeam === s.yourTeam);
  const crewName = s.winningTeam != null ? ["The Gold Crew", "The Silver Crew"][s.winningTeam] : "The crew";
  $("winner").textContent = (s.winner === "Cop" ? "The police win" : `${crewName} got away`) + (iWon ? " 🎉" : "");
  $("winner").style.color = s.winner === "Cop" ? "#9fc0ff" : "var(--gold)";
  $("winReason").textContent = s.winReason + (iWon ? " You won!" : "");
  const html = s.players.map((p, i) =>
    `<li class="${p.role === "Cop" ? "cop" : ""}" style="animation-delay:${i * 60}ms">${av(p.color, "lg")}${esc(p.name)}` +
    `<span class="badge ${p.role === "Cop" ? "cop" : "robber"}">${p.role === "Cop" ? "COP" : "ROBBER"}</span>` +
    `${p.caught ? '<span class="badge">CAUGHT</span>' : ""}${p.ejected ? '<span class="badge">VOTED OUT</span>' : ""}` +
    `${p.escaped ? '<span class="badge">ESCAPED</span>' : ""}${s.rivalCrews && p.role !== "Cop" ? `<span class="badge">${p.team ? "SILVER" : "GOLD"}</span>` : ""}</li>`).join("");
  if ($("reveal").dataset.html !== html) { $("reveal").innerHTML = html; $("reveal").dataset.html = html; }
  $("again").disabled = s.host !== me;
  $("againHint").textContent = s.host === me ? "" : "Waiting for the host...";
}

let toastTimer;
function toast(text, good = false) {
  const t = $("toast");
  t.textContent = text;
  t.className = good ? "good" : "";
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => t.classList.add("hidden"), 2400);
}

// ------------------------------------------------------------ V2 modals

function openModal(id) {
  $(id).classList.remove("hidden");
  $(id).classList.add("modal");
}
function closeModal(el) {
  el.classList.add("hidden");
  if (el.id === "cctv") clearInterval(cctvTimer);
}

function openRadio() {
  const html = map.rooms.map((r) => `<button class="chip" data-room="${esc(r.name)}">${esc(r.name)}</button>`).join("");
  $("radioRooms").innerHTML = html;
  $("radioRooms").querySelectorAll("[data-room]").forEach((b) => (b.onclick = () => {
    send({ t: "radio", room: b.dataset.room });
    closeModal($("radio"));
  }));
  openModal("radio");
}

function openDoorLog(lines) {
  $("doorLines").innerHTML = lines.length
    ? lines.map((l) => `<li>${av(l.color)}<span><b>${esc(l.name)}</b> · ${esc(l.door)}</span><small>${l.ago}s ago</small></li>`).join("")
    : '<li class="muted">Nobody went through a door in the last 30 seconds, or the log was wiped.</li>';
  openModal("doorlog");
}

let cctvTimer, cctvFrames = [], cctvPlaying = true;
function openCctv(frames) {
  cctvFrames = frames.slice().sort((a, b) => b.ago - a.ago);  // oldest first
  const slider = $("cctvSlider");
  slider.max = Math.max(0, cctvFrames.length - 1);
  slider.value = 0;
  cctvPlaying = true;
  $("cctvPlay").textContent = "Pause";
  drawTape();
  clearInterval(cctvTimer);
  cctvTimer = setInterval(() => {
    if (!cctvPlaying) return;
    slider.value = (+slider.value + 1) % (cctvFrames.length || 1);
    drawTape();
  }, 450);
  openModal("cctv");
}
$("cctvSlider").oninput = () => { cctvPlaying = false; $("cctvPlay").textContent = "Play"; drawTape(); };
$("cctvPlay").onclick = () => { cctvPlaying = !cctvPlaying; $("cctvPlay").textContent = cctvPlaying ? "Pause" : "Play"; };

function drawTape() {
  const f = cctvFrames[+$("cctvSlider").value];
  const g = $("cctvCanvas").getContext("2d"), k = 20;
  g.fillStyle = "#000";
  g.fillRect(0, 0, 800, 520);
  if (mapLayer) { g.globalAlpha = 0.85; g.drawImage(mapLayer, 0, 0, 800, 520); g.globalAlpha = 1; }
  $("cctvTime").textContent = f ? `-${f.ago}s` : "";
  $("cctvStatic").classList.toggle("hidden", !(f && f.wiped) && cctvFrames.length > 0);
  if (!f || f.wiped) return;
  g.font = "700 15px system-ui";
  g.textAlign = "center";
  for (const p of f.players) {
    g.fillStyle = p.color;
    g.strokeStyle = "#fff";
    g.lineWidth = 2;
    g.beginPath(); g.arc(p.x * k, p.y * k, 9, 0, 7); g.fill(); g.stroke();
    g.fillStyle = "#fff";
    g.fillText(p.name, p.x * k, p.y * k - 14);
  }
  g.fillStyle = "#ff3344";
  g.beginPath(); g.arc(18, 18, 7, 0, 7); g.fill();
  g.fillStyle = "#fff"; g.textAlign = "left"; g.fillText("REC", 32, 23);
}

// ---------------------------------------------------------------- minimap

let mapLayer = null;
const MINI_COLORS = { "Security": "#3c5a8f", "Manager's Office": "#7a5487", "Vault": "#9b7b2a", "Lobby": "#3f7684",
  "Server Room": "#2c6a80", "Locker Room": "#7d6849", "Garage": "#5a616c" };
function prepareMinimap() {
  mapLayer = document.createElement("canvas");
  mapLayer.width = 400;
  mapLayer.height = 260;
  const g = mapLayer.getContext("2d"), k = 10;
  for (let y = 0; y < map.height; y++)
    for (let x = 0; x < map.width; x++) {
      if (map.rows[y][x] !== ".") continue;
      const r = map.rooms.find((r) => x >= r.x && x < r.x + r.width && y >= r.y && y < r.y + r.height);
      g.fillStyle = r ? MINI_COLORS[r.name] : "#30374a";
      g.fillRect(x * k, y * k, k, k);
    }
}
function drawMinimap(time) {
  if (!mapLayer || !state) return;
  const g = $("minimap").getContext("2d"), k = 10;
  g.clearRect(0, 0, 400, 260);
  g.drawImage(mapLayer, 0, 0);
  for (const t of state.tasks) {
    if (t.done) continue;
    g.fillStyle = "#ffc83d";
    g.beginPath(); g.arc(t.x * k, t.y * k, 6 + Math.sin(time / 200) * 1.5, 0, 7); g.fill();
  }
  for (const name of state.hazards.darkRooms) {
    const r = map.rooms.find((r) => r.name === name);
    g.fillStyle = "rgba(0,0,0,.7)";
    g.fillRect(r.x * k, r.y * k, r.width * k, r.height * k);
  }
  for (const name of state.hazards.lockedDoors) {
    const d = map.doors.find((d) => d.name === name);
    g.fillStyle = "#ff2030";
    g.fillRect(d.x * k, d.y * k, d.width * k, d.height * k);
  }
  const gp = map.goldPile, vd = map.vanDrop;
  g.fillStyle = state.heist.vaultOpen ? "#ffc83d" : "#6b5a2a";
  g.fillRect(gp.x * k - 6, gp.y * k - 6, 12, 12);
  g.strokeStyle = "#3ddc97"; g.lineWidth = 3;
  g.beginPath(); g.arc(vd.x * k, vd.y * k, 8, 0, 7); g.stroke();
  if (state.heist.getawayTeam != null && Math.floor(time / 250) % 2) {
    const r = map.rooms.find((r) => r.name === "Garage");
    g.strokeStyle = "#3ddc97"; g.lineWidth = 4;
    g.strokeRect(r.x * k + 2, r.y * k + 2, r.width * k - 4, r.height * k - 4);
  }
  if (state.alarmLeft != null && Math.floor(time / 300) % 2) {
    g.fillStyle = "#ff3344";
    g.beginPath(); g.arc(map.alarmPanel.x * k, map.alarmPanel.y * k, 9, 0, 7); g.fill();
  }
  const mine = byId(me);
  if (mine) {
    g.fillStyle = mine.color; g.strokeStyle = "#fff"; g.lineWidth = 3;
    g.beginPath(); g.arc(mine.x * k, mine.y * k, 8, 0, 7); g.fill(); g.stroke();
  }
}

// ------------------------------------------------- menu backdrop (3D crew)

class Showcase {
  constructor(renderer) {
    this.renderer = renderer;
    this.scene = new THREE.Scene();
    this.camera = new THREE.PerspectiveCamera(35, 1, 0.1, 100);
    this.camera.position.set(0, 2.6, 9);
    this.camera.lookAt(0, 0.8, 0);
    this.scene.add(new THREE.HemisphereLight(0xaabbff, 0x221133, 1.2));
    const key = new THREE.SpotLight(0xffe2b0, 80, 20, 0.6, 0.5, 1.2);
    key.position.set(2, 6, 4);
    key.castShadow = true;
    this.scene.add(key);
    const rim = new THREE.PointLight(0xff4fa3, 20, 10);
    rim.position.set(-3, 2, -2);
    this.scene.add(rim);
    const rim2 = new THREE.PointLight(0x36d6ff, 20, 10);
    rim2.position.set(3, 2, -2);
    this.scene.add(rim2);
    const floor = new THREE.Mesh(new THREE.CircleGeometry(4.5, 64), new THREE.MeshStandardMaterial({ color: 0x141a36, roughness: 0.4, metalness: 0.5 }));
    floor.rotation.x = -Math.PI / 2;
    floor.receiveShadow = true;
    this.scene.add(floor);
    const ring = new THREE.Mesh(new THREE.RingGeometry(4.3, 4.5, 64), new THREE.MeshBasicMaterial({ color: 0xffc83d }));
    ring.rotation.x = -Math.PI / 2;
    ring.position.y = 0.01;
    this.scene.add(ring);
    this.crew = new Map();
    this.key = "";
  }

  setCrew(list, home = false) {
    const k = home + list.map((p) => p.color + p.name).join("|");
    if (k === this.key) return;
    this.key = k;
    for (const c of this.crew.values()) this.scene.remove(c.group);
    this.crew.clear();
    list.forEach((p, i) => {
      const c = new Character(p.color, p.name);
      const n = list.length, spread = Math.min(1.25, 4.6 / Math.max(n - 1, 1));
      c.label.scale.set(1.3, 0.33, 1);
      c.label.position.y = 1.5;
      // On the home screen the crew stands on both sides of the card.
      const x = home ? [-4.1, -2.7, 2.7, 4.1][i] : (i - (n - 1) / 2) * spread;
      c.group.position.set(x, 0, home ? -Math.abs(x) * 0.15 : -Math.abs(i - (n - 1) / 2) * 0.25);
      c.heading = 0;
      this.scene.add(c.group);
      this.crew.set(i, c);
    });
  }

  render(dt, time, offsetX) {
    let i = 0;
    for (const c of this.crew.values()) {
      c.animate(dt, 0, 0, 1, false, time + i);
      c.rig.rotation.y = Math.sin(time * 0.8 + i) * 0.35;
      c.rig.position.y = Math.abs(Math.sin(time * 2 + i)) * 0.08;
      i++;
    }
    this.camera.position.x = offsetX;
    this.camera.lookAt(offsetX, 0.8, 0);
    this.renderer.render(this.scene, this.camera);
  }
}
const showcase = new Showcase(world.renderer);
const DEMO_CREW = ["#e6194b", "#4363d8", "#3cb44b", "#f58231"].map((c, i) => ({ color: c, name: ["Ava", "Noam", "Omar", "Maya"][i] }));

// --------------------------------------------------------------- main loop

let last = performance.now();
function frame(now) {
  requestAnimationFrame(frame);
  const dt = Math.min(0.1, (now - last) / 1000);
  last = now;
  const w = innerWidth, h = innerHeight;
  if (canvas.width !== Math.floor(w * world.renderer.getPixelRatio())) {
    world.resize(w, h);
    showcase.camera.aspect = w / h;
    showcase.camera.updateProjectionMatrix();
  }
  if (!state || state.phase === "Lobby" || !map) {
    showcase.setCrew(state ? state.players : DEMO_CREW, !state);
    // On the lobby screen the card sits on the right, so the crew stands on the left.
    showcase.render(dt, now / 1000, state ? 1.9 : 0);
    return;
  }
  world.update(state, me, dt, now / 1000);
  world.render();
  drawMinimap(now);
}
requestAnimationFrame(frame);

// For automated tests and screenshots.
window.heist = { send, world, get state() { return state; }, get me() { return me; }, get map() { return map; }, setCamera };

if (params.get("demo")) connect({ t: "create", name: playerName() });
