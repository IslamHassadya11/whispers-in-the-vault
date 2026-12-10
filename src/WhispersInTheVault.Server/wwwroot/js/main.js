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
  for (let i = 0; i < 5; i++) send({ t: "addBot" });
  send({ t: "start" });
  if (params.get("demo") === "meeting") setTimeout(() => send({ t: "huddle" }), 4200);
  if (params.get("view") === "first") setCamera("first");
}

// -------------------------------------------------------------------- input

const ACTION_KEYS = { q: "arrest", r: "report", h: "huddle", f: "sabotage" };
addEventListener("keydown", (e) => {
  if (e.target.tagName === "INPUT") return;
  const k = e.key.toLowerCase();
  keys.add(k);
  if (e.repeat) return;
  if (ACTION_KEYS[k]) send({ t: ACTION_KEYS[k] });
  if (k === "v" && state && state.phase === "Playing") setCamera(world.mode === "first" ? "third" : "first");
});
addEventListener("keyup", (e) => keys.delete(e.key.toLowerCase()));
addEventListener("blur", () => keys.clear());

document.querySelectorAll("#actions button").forEach((b) => {
  const act = b.dataset.act;
  if (act === "use") {
    b.onpointerdown = () => (useHeld = true);
    b.onpointerup = b.onpointerleave = () => (useHeld = false);
  } else b.onclick = () => send({ t: act });
});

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
  send({ t: "input", x: v.x, y: v.y, use: keys.has("e") || useHeld });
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
  if (s.phase !== "Playing" && document.pointerLockElement) document.exitPointerLock();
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
  $("addBot").disabled = !host || state.players.length >= 10;
  $("start").disabled = !host || state.players.length < 4;
  $("lobbyHint").textContent = host
    ? (state.players.length < 4 ? `You need at least 4 players (${state.players.length}/10). Add bots to fill the crew.` : `${state.players.length} of 10 players. Ready when you are.`)
    : "Waiting for the host to start the heist...";
}

let introTimer;
function showIntro() {
  const cop = state.yourRole === "Cop";
  $("introRole").textContent = cop ? "UNDERCOVER COP" : "ROBBER";
  $("introRole").className = cop ? "cop" : "robber";
  $("introText").textContent = cop
    ? "Blend in. Arrest the crew one by one, and tip off the police when nobody is looking."
    : "Finish your tasks around the bank. One of your crew is secretly a cop.";
  $("intro").classList.remove("hidden");
  clearTimeout(introTimer);
  introTimer = setTimeout(() => $("intro").classList.add("hidden"), 3500);
}

const prevDone = new Map();
function renderHud() {
  const s = state, cop = s.yourRole === "Cop";
  const chip = $("roleChip");
  chip.className = cop ? "cop" : "robber";
  chip.textContent = !s.youAreAlive ? "👻 You were caught. Finish your tasks as a ghost."
    : cop ? "🕵️ UNDERCOVER COP · stop the heist" : "💰 ROBBER · finish your tasks";
  const pct = Math.round(s.taskProgress * 100);
  $("progress").style.width = pct + "%";
  $("progressPct").textContent = pct + "%";
  $("taskTitle").textContent = cop ? "Fake tasks (to blend in)" : "Your tasks";
  $("tasks").innerHTML = s.tasks.map((t) =>
    `<li class="${t.done ? "done" : ""}"><i></i><div>${esc(t.name)}<small>${esc(t.room)}</small>` +
    (!t.done && t.progress > 0 ? `<div class="tbar"><b style="width:${(100 * t.progress) / t.seconds}%"></b></div>` : "") + "</div></li>").join("");
  for (const t of s.tasks) {
    if (t.done && prevDone.get(t.id) === false) toast(`✓ ${t.name}`, true);
    prevDone.set(t.id, t.done);
  }

  $("alarm").classList.toggle("hidden", s.alarmLeft == null);
  if (s.alarmLeft != null) {
    $("alarmText").textContent = `Police arrive in ${Math.ceil(s.alarmLeft)}s. Hold the panel in the Lobby.`;
    $("alarmFix").textContent = s.alarmFix > 0 ? `fixing ${Math.round((100 * s.alarmFix) / 3)}%` : "";
  }
  $("whereami").textContent = "📍 " + s.roomName;
  const events = s.events.slice(-4).map((e) => `<li>${esc(e)}</li>`).join("");
  if ($("events").innerHTML !== events) $("events").innerHTML = events;

  const a = s.actions;
  const set = (act, ready, label) => {
    const b = document.querySelector(`#actions [data-act="${act}"]`);
    b.disabled = !ready;
    b.classList.toggle("ready", !!ready);
    if (label !== undefined) b.querySelector(".lbl").textContent = label;
  };
  set("use", !!a.use, a.use ? a.use.toUpperCase() : "USE");
  set("report", a.report);
  set("huddle", a.huddle);
  document.querySelectorAll("#actions .cop").forEach((b) => b.classList.toggle("hidden", !cop));
  set("arrest", a.arrest, a.arrestCooldown > 0 ? `ARREST ${a.arrestCooldown}s` : "ARREST");
  set("sabotage", a.sabotage, a.sabotageCooldown > 0 ? `TIP OFF ${a.sabotageCooldown}s` : "TIP OFF");
}

function renderMeeting() {
  const m = state.meeting;
  const caller = byId(m.callerId), victim = m.victimId != null ? byId(m.victimId) : null;
  $("meetingKicker").textContent = victim ? "🚨 Handcuffs found" : "🔔 Emergency huddle";
  $("meetingTitle").textContent = victim ? `${caller.name} found ${victim.name} in handcuffs!` : `${caller.name} rang the bell`;
  $("meetingTimer").textContent = Math.ceil(m.timeLeft) + "s";
  const mine = byId(me), canVote = state.youAreAlive && !mine.voted;
  const grid = state.players.map((p) => {
    const out = p.caught || p.ejected;
    return `<button class="vcard ${out ? "out" : ""}" data-vote="${p.id}" ${!canVote || out ? "disabled" : ""}>` +
      `${av(p.color)}<span>${esc(p.name)}${p.id === me ? " (you)" : ""}${out ? " · out" : ""}</span>` +
      `${p.voted ? '<span class="tick">VOTED</span>' : ""}</button>`;
  }).join("");
  if ($("voteGrid").dataset.html !== grid) {
    $("voteGrid").innerHTML = grid;
    $("voteGrid").dataset.html = grid;
    $("voteGrid").querySelectorAll("[data-vote]").forEach((b) => (b.onclick = () => send({ t: "vote", target: +b.dataset.vote })));
  }
  $("skip").disabled = !canVote;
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
  const s = state, iWon = s.winner === s.yourRole;
  $("winner").textContent = (s.winner === "Cop" ? "The cop wins" : "The crew got away") + (iWon ? " 🎉" : "");
  $("winner").style.color = s.winner === "Cop" ? "#9fc0ff" : "var(--gold)";
  $("winReason").textContent = s.winReason + (iWon ? " You won!" : "");
  const html = s.players.map((p, i) =>
    `<li class="${p.role === "Cop" ? "cop" : ""}" style="animation-delay:${i * 60}ms">${av(p.color, "lg")}${esc(p.name)}` +
    `<span class="badge ${p.role === "Cop" ? "cop" : "robber"}">${p.role === "Cop" ? "COP" : "ROBBER"}</span>` +
    `${p.caught ? '<span class="badge">CAUGHT</span>' : ""}${p.ejected ? '<span class="badge">VOTED OUT</span>' : ""}</li>`).join("");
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
