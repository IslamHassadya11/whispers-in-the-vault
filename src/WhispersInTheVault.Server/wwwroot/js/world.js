// The 3D bank: building, furniture, lighting, effects and the two cameras.
// Map tiles become world units: map (x, y) is world (x, 0, y), with y pointing up.
import * as THREE from "three";
import { Character, makeLabel } from "./characters.js";

const ROOM_FLOORS = {
  "Security": 0x2b3f63,
  "Manager's Office": 0x5b3d63,
  "Vault": 0x6b5520,
  "Lobby": 0x2e5560,
  "Server Room": 0x1f4b5c,
  "Locker Room": 0x5a4a35,
  "Garage": 0x3d434c,
};
const HALL = 0x2a2f3d;
const WALL_LOW = 1.1;   // wall height in the over-the-shoulder view, so walls don't hide players
const WALL_HIGH = 2.6;  // wall height in first person

export class World {
  constructor(canvas) {
    this.renderer = new THREE.WebGLRenderer({ canvas, antialias: true, powerPreference: "high-performance" });
    this.renderer.setPixelRatio(Math.min(devicePixelRatio || 1, 2));
    this.renderer.shadowMap.enabled = true;
    this.renderer.shadowMap.type = THREE.PCFSoftShadowMap;
    this.renderer.toneMapping = THREE.ACESFilmicToneMapping;
    this.renderer.toneMappingExposure = 1.15;
    this.renderer.outputColorSpace = THREE.SRGBColorSpace;

    this.scene = new THREE.Scene();
    this.scene.background = new THREE.Color(0x070a16);
    this.scene.fog = new THREE.Fog(0x070a16, 18, 42);
    this.camera = new THREE.PerspectiveCamera(50, 1, 0.05, 120);
    this.camera.rotation.order = "YXZ";

    this.mode = "third";
    this.yaw = Math.PI;   // first-person look direction; starts facing north
    this.pitch = 0;
    this.zoom = 1;
    this.wallHeight = WALL_LOW;
    this.characters = new Map();
    this.stations = new Map();
    this.markers = new Map();
    this.particles = [];
    this.flashes = [];
    this.camPos = new THREE.Vector3(20, 12, 20);
    this.prevTasks = new Map();
  }

  // ------------------------------------------------------------------ build

  build(map) {
    this.map = map;
    const s = this.scene;

    s.add(new THREE.HemisphereLight(0x9fb7ff, 0x2a1d10, 0.9));
    const sun = new THREE.DirectionalLight(0xfff1dc, 1.6);
    sun.position.set(14, 30, 30);
    sun.target.position.set(20, 0, 13);
    sun.castShadow = true;
    sun.shadow.mapSize.set(2048, 2048);
    Object.assign(sun.shadow.camera, { left: -26, right: 26, top: 22, bottom: -22, near: 5, far: 80 });
    sun.shadow.bias = -0.0005;
    s.add(sun, sun.target);

    // Floors: one tile each, tinted by room, with a soft checker.
    const floorTiles = [];
    for (let y = 0; y < map.height; y++)
      for (let x = 0; x < map.width; x++) if (map.rows[y][x] === ".") floorTiles.push([x, y]);
    const floor = new THREE.InstancedMesh(new THREE.BoxGeometry(1, 0.1, 1),
      new THREE.MeshStandardMaterial({ roughness: 0.8, metalness: 0.05 }), floorTiles.length);
    const m4 = new THREE.Matrix4(), col = new THREE.Color();
    floorTiles.forEach(([x, y], i) => {
      m4.setPosition(x + 0.5, -0.05, y + 0.5);
      floor.setMatrixAt(i, m4);
      const room = this.roomAt(x + 0.5, y + 0.5);
      col.setHex(room ? ROOM_FLOORS[room.name] : HALL);
      if ((x + y) % 2) col.multiplyScalar(1.12);
      floor.setColorAt(i, col);
    });
    floor.receiveShadow = true;
    s.add(floor);

    // Walls: only the wall tiles that touch a floor tile are built.
    const wallTiles = [];
    for (let y = 0; y < map.height; y++)
      for (let x = 0; x < map.width; x++)
        if (map.rows[y][x] === "#" && [[1, 0], [-1, 0], [0, 1], [0, -1], [1, 1], [-1, -1], [1, -1], [-1, 1]]
          .some(([dx, dy]) => map.rows[y + dy]?.[x + dx] === ".")) wallTiles.push([x, y]);
    this.walls = new THREE.InstancedMesh(new THREE.BoxGeometry(1, 1, 1),
      new THREE.MeshStandardMaterial({ color: 0xc9d3ea, roughness: 0.75 }), wallTiles.length);
    this.wallTops = new THREE.InstancedMesh(new THREE.BoxGeometry(1.001, 0.06, 1.001),
      new THREE.MeshStandardMaterial({ color: 0x8796d6, roughness: 0.4, emissive: 0x1c2550 }), wallTiles.length);
    // A dark baseboard along the bottom of every wall.
    const base = new THREE.InstancedMesh(new THREE.BoxGeometry(1.02, 0.22, 1.02),
      new THREE.MeshStandardMaterial({ color: 0x1b2138, roughness: 0.6 }), wallTiles.length);
    wallTiles.forEach(([x, y], i) => base.setMatrixAt(i, new THREE.Matrix4().setPosition(x + 0.5, 0.11, y + 0.5)));
    s.add(base);
    // A ceiling, shown only in first person (it would hide everything from above).
    this.ceiling = new THREE.Mesh(new THREE.PlaneGeometry(map.width, map.height),
      new THREE.MeshStandardMaterial({ color: 0x4a5274, roughness: 0.9, side: THREE.DoubleSide }));
    this.ceiling.rotation.x = Math.PI / 2;
    this.ceiling.position.set(map.width / 2, WALL_HIGH, map.height / 2);
    this.ceiling.visible = false;
    s.add(this.ceiling);
    this.ceilingLights = [];
    for (const r of map.rooms) {
      const panel = new THREE.Mesh(new THREE.PlaneGeometry(Math.min(3, r.width - 2), 0.5),
        new THREE.MeshStandardMaterial({ color: 0xffffff, emissive: 0xfff3d6, emissiveIntensity: 1.6 }));
      panel.rotation.x = Math.PI / 2;
      panel.position.set(r.x + r.width / 2, WALL_HIGH - 0.01, r.y + r.height / 2);
      panel.visible = false;
      s.add(panel);
      this.ceilingLights.push(panel);
    }
    this.wallTiles = wallTiles;
    wallTiles.forEach(([x, y], i) => {
      col.setHSL(0.62, 0.18, 0.72 + ((x * 7 + y * 3) % 5) * 0.012);
      this.walls.setColorAt(i, col);
    });
    this.walls.castShadow = this.walls.receiveShadow = true;
    s.add(this.walls, this.wallTops);
    this.layoutWalls();

    this.signs = [];
    for (const r of map.rooms) {
      const sign = makeLabel(r.name.toUpperCase(), "#ffd66b");
      this.signs.push(sign);
      sign.scale.set(3.2, 0.8, 1);
      sign.position.set(r.x + r.width / 2, 3.2, r.y + 0.6);
      sign.material.depthTest = true;
      sign.material.opacity = 0.9;
      s.add(sign);
    }

    this.buildProps();
    this.buildStations();
    this.buildHeist(map);

    // Alarm lights: two red beams that spin while the alarm rings.
    this.alarmLights = [];
    for (const x of [16, 24]) {
      const spot = new THREE.SpotLight(0xff2030, 0, 22, 0.5, 0.4, 1);
      spot.position.set(x, 3.4, 12.5);
      spot.target.position.set(x, 0, 12.5);
      s.add(spot, spot.target);
      this.alarmLights.push(spot);
    }
    this.alarmGlow = new THREE.PointLight(0xff2030, 0, 40, 1.2);
    this.alarmGlow.position.set(20, 4, 13);
    s.add(this.alarmGlow);
  }

  roomAt(x, y) {
    return this.map.rooms.find((r) => x >= r.x && x < r.x + r.width && y >= r.y && y < r.y + r.height);
  }

  layoutWalls() {
    const m4 = new THREE.Matrix4(), h = this.wallHeight;
    this.wallTiles.forEach(([x, y], i) => {
      m4.makeScale(1, h, 1).setPosition(x + 0.5, h / 2, y + 0.5);
      this.walls.setMatrixAt(i, m4);
      m4.makeScale(1, 1, 1).setPosition(x + 0.5, h + 0.03, y + 0.5);
      this.wallTops.setMatrixAt(i, m4);
    });
    this.walls.instanceMatrix.needsUpdate = true;
    this.wallTops.instanceMatrix.needsUpdate = true;
  }

  // ------------------------------------------------------------- furniture

  box(w, h, d, color, x, z, y = 0, opts = {}) {
    const m = new THREE.Mesh(new THREE.BoxGeometry(w, h, d),
      new THREE.MeshStandardMaterial({ color, roughness: opts.rough ?? 0.6, metalness: opts.metal ?? 0.1,
        emissive: opts.emissive ?? 0x000000, emissiveIntensity: opts.glow ?? 1 }));
    m.position.set(x, y + h / 2, z);
    m.castShadow = m.receiveShadow = true;
    this.scene.add(m);
    return m;
  }

  cyl(r, h, color, x, z, y = 0, opts = {}) {
    const m = new THREE.Mesh(new THREE.CylinderGeometry(opts.top ?? r, r, h, opts.seg ?? 24),
      new THREE.MeshStandardMaterial({ color, roughness: opts.rough ?? 0.5, metalness: opts.metal ?? 0.2,
        emissive: opts.emissive ?? 0x000000 }));
    m.position.set(x, y + h / 2, z);
    m.castShadow = m.receiveShadow = true;
    this.scene.add(m);
    return m;
  }

  plant(x, z) {
    this.cyl(0.22, 0.4, 0xb8643c, x, z, 0, { top: 0.28 });
    const leaves = new THREE.Mesh(new THREE.IcosahedronGeometry(0.42, 1),
      new THREE.MeshStandardMaterial({ color: 0x3fae5a, roughness: 0.8, flatShading: true }));
    leaves.position.set(x, 0.85, z);
    leaves.castShadow = true;
    this.scene.add(leaves);
  }

  lamp(x, z, color, intensity = 6) {
    const l = new THREE.PointLight(color, intensity, 9, 1.6);
    l.position.set(x, 2.4, z);
    this.scene.add(l);
  }

  buildProps() {
    // Security: a desk full of glowing camera monitors, and a camera on the wall.
    this.box(3.6, 0.75, 0.9, 0x39404f, 6.5, 1.6);
    for (const [i, x] of [5.3, 6.5, 7.7].entries()) {
      this.box(1.0, 0.65, 0.08, 0x111111, x, 1.35, 0.85);
      this.box(0.9, 0.55, 0.02, 0x3fc5ff, x, 1.4, 0.9, { emissive: [0x1f7fff, 0x29d3ff, 0x3a6bff][i], glow: 1.4 });
    }
    this.box(0.3, 0.2, 0.4, 0x222222, 11.6, 1.4, 2.1);
    this.plant(1.6, 6.4);
    this.lamp(6, 4, 0x7cb6ff);

    // Manager's Office: desk, bookshelf, sofa and plants.
    this.box(2.4, 0.78, 1.1, 0x7a4a2c, 20, 3.2, 0, { rough: 0.5 });
    this.box(0.9, 0.05, 0.6, 0xdddddd, 19.6, 3.1, 0.78);
    this.box(3, 2.0, 0.5, 0x5a3720, 21.5, 1.3);
    for (let i = 0; i < 12; i++) this.box(0.18, 0.45, 0.3, [0xe74c3c, 0x3498db, 0xf1c40f, 0x2ecc71][i % 4], 20.2 + i * 0.22, 1.45, 1.35 + (i % 2) * 0.55);
    this.box(2.2, 0.5, 0.9, 0x8e44ad, 16.5, 5.9, 0, { rough: 0.9 });
    this.plant(25.4, 1.6);
    this.plant(14.6, 1.6);
    this.lamp(20, 4, 0xffd2a1);

    // Vault: a huge round vault door on a hinge, stacks of gold and a strongbox.
    this.vaultDoor = new THREE.Group();
    this.vaultDoor.position.set(31.75, 0, 1.2);
    this.scene.add(this.vaultDoor);
    const door = new THREE.Mesh(new THREE.CylinderGeometry(1.25, 1.25, 0.35, 40),
      new THREE.MeshStandardMaterial({ color: 0xaab4c4, metalness: 0.9, roughness: 0.25 }));
    door.rotation.x = Math.PI / 2;
    door.position.set(1.25, 1.3, 0);
    door.castShadow = true;
    this.vaultDoor.add(door);
    const wheel = new THREE.Mesh(new THREE.TorusGeometry(0.45, 0.06, 10, 30),
      new THREE.MeshStandardMaterial({ color: 0xffc83d, metalness: 1, roughness: 0.2 }));
    wheel.position.set(1.25, 1.3, 0.22);
    this.vaultDoor.add(wheel);
    this.vaultWheel = wheel;
    // A dark hole behind the door, seen when it swings open.
    const hole = new THREE.Mesh(new THREE.CircleGeometry(1.2, 40), new THREE.MeshBasicMaterial({ color: 0x050505 }));
    hole.position.set(33, 1.3, 1.02);
    this.scene.add(hole);
    for (const [gx, gz] of [[29.4, 1.8], [37.5, 5.8]])
      for (let i = 0; i < 6; i++)
        this.box(0.45, 0.16, 0.22, 0xffc83d, gx + (i % 3) * 0.47 - 0.47, gz + Math.floor(i / 3) * 0.25, Math.floor(i / 3) * 0.16,
          { metal: 1, rough: 0.2, emissive: 0x3a2800 });
    this.lamp(33, 4, 0xffcf5a, 9);

    // Server Room: rows of racks with blinking lights.
    this.leds = [];
    for (const [x, z] of [[1.7, 19.6], [2.9, 19.6], [4.1, 19.6], [5.3, 19.6], [7, 24.4], [8.2, 24.4], [9.4, 24.4], [10.6, 24.4]]) {
      this.box(1.0, 2.0, 0.8, 0x15181f, x, z, 0, { metal: 0.6, rough: 0.4 });
      for (let k = 0; k < 6; k++) {
        const led = this.box(0.7, 0.04, 0.02, 0x00ff99, x, z + (z < 22 ? 0.41 : -0.41), 0.35 + k * 0.27, { emissive: 0x00ff99, glow: 2 });
        this.leds.push(led);
      }
    }
    this.lamp(6, 22, 0x3de0ff, 7);

    // Locker Room: a row of colorful lockers and a bench.
    for (let i = 0; i < 9; i++) this.box(0.62, 1.9, 0.5, [0x2d6cdf, 0x27ae60, 0xe67e22][i % 3], 17.4 + i * 0.66, 24.55, 0, { metal: 0.5, rough: 0.4 });
    this.box(2.6, 0.4, 0.45, 0x8b5a2b, 19.5, 21.8);
    this.lamp(20, 22, 0xffe3b0);

    // Garage: the getaway van, a fuel pump and oil drums.
    this.box(3.4, 1.25, 1.55, 0xf2f2f2, 32.8, 20.6, 0.3, { metal: 0.3, rough: 0.35 });
    this.box(1.1, 0.95, 1.5, 0xf2f2f2, 35.0, 20.6, 0.3, { metal: 0.3, rough: 0.35 });
    this.box(0.05, 0.5, 1.3, 0x8fd3ff, 35.56, 20.6, 0.75, { metal: 0.9, rough: 0.05 });
    this.box(3.42, 0.25, 1.57, 0xe63946, 32.8, 20.6, 0.85);
    for (const [wx, wz] of [[31.6, 19.8], [31.6, 21.4], [34.6, 19.8], [34.6, 21.4]]) {
      const w = this.cyl(0.32, 0.25, 0x15151a, wx, wz, 0.32);
      w.rotation.x = Math.PI / 2;
      w.position.y = 0.32;
    }
    this.box(0.5, 1.4, 0.4, 0xe63946, 37.6, 23.6);
    for (const [dx, dz] of [[28.6, 24.3], [29.3, 24.4]]) this.cyl(0.3, 0.85, 0x2f6fbf, dx, dz, 0, { metal: 0.6 });
    this.lamp(33, 22, 0xfff0d0);

    // Lobby: meeting table with chairs, the alarm panel, plants and a rug.
    const rug = new THREE.Mesh(new THREE.PlaneGeometry(10, 3.2), new THREE.MeshStandardMaterial({ color: 0x8a1c3c, roughness: 1 }));
    rug.rotation.x = -Math.PI / 2;
    rug.position.set(20, 0.006, 13);
    rug.receiveShadow = true;
    this.scene.add(rug);
    const t = this.map.meetingTable;
    this.cyl(1.15, 0.08, 0x8b5a2b, t.x, t.y, 0.72, { rough: 0.4, seg: 40 });
    this.cyl(0.15, 0.72, 0x4a2f18, t.x, t.y);
    const bell = this.cyl(0.18, 0.18, 0xff4d5e, t.x, t.y, 0.8, { top: 0.05, emissive: 0x550000 });
    this.huddleBell = bell;
    const p = this.map.alarmPanel;
    this.box(0.7, 1.2, 0.35, 0x2a2f3d, p.x - 0.5, p.y - 0.25, 0, { metal: 0.6 });
    this.alarmBulb = new THREE.Mesh(new THREE.SphereGeometry(0.16, 16, 12),
      new THREE.MeshStandardMaterial({ color: 0xff3344, emissive: 0x550000, emissiveIntensity: 1 }));
    this.alarmBulb.position.set(p.x - 0.5, 1.4, p.y - 0.25);
    this.scene.add(this.alarmBulb);
    this.plant(13.6, 14.4);
    this.plant(26.4, 14.4);
    this.plant(26.4, 11.6);
    this.lamp(20, 13, 0xffe0b0, 8);
  }

  buildStations() {
    for (const st of this.map.stations) {
      const g = new THREE.Group();
      g.position.set(st.x, 0, st.y);
      const base = new THREE.Mesh(new THREE.BoxGeometry(0.55, 0.85, 0.45),
        new THREE.MeshStandardMaterial({ color: 0x2b3245, metalness: 0.7, roughness: 0.35 }));
      base.position.y = 0.425;
      base.castShadow = true;
      g.add(base);
      const screenMat = new THREE.MeshStandardMaterial({ color: 0x111827, emissive: 0x334155, emissiveIntensity: 1 });
      const screen = new THREE.Mesh(new THREE.BoxGeometry(0.5, 0.04, 0.4), screenMat);
      screen.position.y = 0.87;
      screen.rotation.x = -0.35;
      g.add(screen);
      const ring = new THREE.Mesh(new THREE.RingGeometry(0.55, 0.72, 40),
        new THREE.MeshBasicMaterial({ color: 0xffc83d, transparent: true, opacity: 0, side: THREE.DoubleSide, depthWrite: false }));
      ring.rotation.x = -Math.PI / 2;
      ring.position.y = 0.02;
      g.add(ring);
      const gem = new THREE.Mesh(new THREE.OctahedronGeometry(0.18),
        new THREE.MeshStandardMaterial({ color: 0xffc83d, emissive: 0xffa000, emissiveIntensity: 1.4, metalness: 0.3, roughness: 0.2 }));
      gem.position.y = 1.55;
      gem.visible = false;
      g.add(gem);
      this.scene.add(g);
      this.stations.set(st.id, { group: g, screenMat, ring, gem, pos: new THREE.Vector3(st.x, 0, st.y) });
    }
  }

  // ------------------------------------------------------------ V2 props

  ring(x, z, color, inner = 0.55, outer = 0.72) {
    const r = new THREE.Mesh(new THREE.RingGeometry(inner, outer, 40),
      new THREE.MeshBasicMaterial({ color, transparent: true, opacity: 0.5, side: THREE.DoubleSide, depthWrite: false }));
    r.rotation.x = -Math.PI / 2;
    r.position.set(x, 0.025, z);
    this.scene.add(r);
    return r;
  }

  buildHeist(map) {
    const gold = new THREE.MeshStandardMaterial({ color: 0xffc83d, metalness: 1, roughness: 0.2, emissive: 0x4a3200 });

    // The gold pile in its time-locked cage. The cage sinks into the floor when the vault opens.
    const gp = map.goldPile;
    this.goldPile = new THREE.Group();
    this.goldPile.position.set(gp.x, 0, gp.y);
    for (let layer = 0; layer < 4; layer++)
      for (let i = 0; i < 4 - layer; i++)
        for (let j = 0; j < 3 - Math.min(layer, 2); j++) {
          const bar = new THREE.Mesh(new THREE.BoxGeometry(0.42, 0.15, 0.22), gold);
          bar.position.set((i - (3 - layer) / 2) * 0.44, 0.08 + layer * 0.15, (j - (2 - Math.min(layer, 2)) / 2) * 0.26);
          bar.castShadow = true;
          this.goldPile.add(bar);
        }
    this.goldGlow = new THREE.PointLight(0xffc83d, 0, 5, 1.5);
    this.goldGlow.position.set(0, 1.2, 0);
    this.goldPile.add(this.goldGlow);
    this.scene.add(this.goldPile);
    this.cage = new THREE.Group();
    const barMat = new THREE.MeshStandardMaterial({ color: 0x9aa6b8, metalness: 1, roughness: 0.3 });
    for (let k = 0; k < 16; k++) {
      const side = Math.floor(k / 4), t = (k % 4) / 4 - 0.375;
      const [bx, bz] = [[t * 2, -0.9], [0.9, t * 2], [-t * 2, 0.9], [-0.9, -t * 2]][side];
      const bar = new THREE.Mesh(new THREE.CylinderGeometry(0.035, 0.035, 1.4, 8), barMat);
      bar.position.set(bx, 0.7, bz);
      this.cage.add(bar);
    }
    const lid = new THREE.Mesh(new THREE.BoxGeometry(1.9, 0.06, 1.9), barMat);
    lid.position.y = 1.4;
    this.cage.add(lid);
    this.cage.position.set(gp.x, 0, gp.y);
    this.scene.add(this.cage);
    this.goldRing = this.ring(gp.x, gp.y, 0xffc83d, 1.0, 1.15);

    // The two vault consoles: keypads that both need a hand on them at once.
    this.consoles = map.vaultConsoles.map((c) => {
      this.box(0.5, 1.0, 0.35, 0x2b3245, c.x, c.y + 0.2, 0, { metal: 0.7, rough: 0.3 });
      const screen = this.box(0.42, 0.3, 0.04, 0x111111, c.x, c.y + 0.02, 0.75, { emissive: 0xff3344, glow: 1.4 });
      return { screen, ring: this.ring(c.x, c.y, 0xffc83d) };
    });

    // The van drop behind the getaway van, with delivered bags stacked up.
    const vd = map.vanDrop;
    this.vanRing = this.ring(vd.x, vd.y, 0x3ddc97, 0.6, 0.8);
    this.vanBags = [];
    const sackMat = new THREE.MeshStandardMaterial({ color: 0x6b4a26, roughness: 0.9 });
    for (let i = 0; i < 12; i++) {
      const b = new THREE.Mesh(new THREE.SphereGeometry(0.2, 14, 10), sackMat);
      b.scale.set(1.1, 0.85, 0.9);
      b.position.set(29.6 + (i % 6) * 0.46, 0.18 + Math.floor(i / 6) * 0.3, 22.9 + (Math.floor(i / 6) % 2) * 0.1);
      b.castShadow = true;
      b.visible = false;
      this.scene.add(b);
      this.vanBags.push(b);
    }

    // Security: the CCTV screens and the door log terminal.
    const cc = map.cctvConsole, dl = map.doorLogConsole;
    this.cctvRing = this.ring(cc.x, cc.y, 0x36d6ff);
    this.box(0.6, 1.05, 0.4, 0x2b3245, dl.x, dl.y - 0.55, 0, { metal: 0.7, rough: 0.3 });
    this.box(0.5, 0.36, 0.04, 0x111111, dl.x, dl.y - 0.34, 0.9, { emissive: 0x22ff88, glow: 1.2 });
    this.doorLogRing = this.ring(dl.x, dl.y, 0x36d6ff);

    // The police stash: a loose floor panel in the Locker Room. Only the cop sees it marked.
    const st = map.stash;
    this.box(0.8, 0.03, 0.8, 0x3a2f22, st.x, st.y, 0);
    this.stashRing = this.ring(st.x, st.y, 0x9b6bff);
    this.stashRing.visible = false;

    // Door gates: red laser bars that appear when the cop locks a door.
    this.gates = new Map();
    const laser = new THREE.MeshStandardMaterial({ color: 0xff2030, emissive: 0xff2030, emissiveIntensity: 2.2, transparent: true, opacity: 0.85 });
    for (const d of map.doors) {
      const g = new THREE.Group();
      const horizontal = d.width >= d.height;
      for (let k = 0; k < 5; k++) {
        const bar = new THREE.Mesh(new THREE.BoxGeometry(horizontal ? d.width : 0.05, 0.05, horizontal ? 0.05 : d.height), laser);
        bar.position.y = 0.25 + k * 0.42;
        g.add(bar);
      }
      for (const e of [-0.5, 0.5]) {
        const post = new THREE.Mesh(new THREE.BoxGeometry(0.12, 2.2, 0.12), new THREE.MeshStandardMaterial({ color: 0x222833, metalness: 0.8 }));
        post.position.set(horizontal ? e * d.width : 0, 1.1, horizontal ? 0 : e * d.height);
        g.add(post);
      }
      g.position.set(d.x + d.width / 2, 0, d.y + d.height / 2);
      g.visible = false;
      this.scene.add(g);
      this.gates.set(d.name, g);
    }

    // Darkness for each room, shown when the cop cuts its lights.
    this.darkBoxes = new Map();
    for (const r of map.rooms) {
      const box = new THREE.Mesh(new THREE.BoxGeometry(r.width, 2.7, r.height),
        new THREE.MeshBasicMaterial({ color: 0x000000, transparent: true, opacity: 0.82, depthWrite: false }));
      box.position.set(r.x + r.width / 2, 1.35, r.y + r.height / 2);
      box.renderOrder = 5;
      box.visible = false;
      this.scene.add(box);
      this.darkBoxes.set(r.name, box);
    }

    // The getaway zone: the garage floor lights up green.
    const garage = map.rooms.find((r) => r.name === "Garage");
    this.getawayGlow = new THREE.Mesh(new THREE.PlaneGeometry(garage.width, garage.height),
      new THREE.MeshBasicMaterial({ color: 0x3ddc97, transparent: true, opacity: 0, depthWrite: false }));
    this.getawayGlow.rotation.x = -Math.PI / 2;
    this.getawayGlow.position.set(garage.x + garage.width / 2, 0.02, garage.y + garage.height / 2);
    this.scene.add(this.getawayGlow);
    this.getawaySign = makeLabel("GETAWAY VAN", "#3ddc97");
    this.getawaySign.scale.set(3.4, 0.85, 1);
    this.getawaySign.position.set(33, 3.1, 20.6);
    this.getawaySign.visible = false;
    this.scene.add(this.getawaySign);
    this.vaultOpenness = 0;
    this.lastRaid = null;
  }

  updateHeist(state, time, dt) {
    const h = state.heist;
    // Vault door swings open; the cage sinks; the gold starts to glow.
    const want = h.vaultOpen ? 1 : 0;
    this.vaultOpenness += (want - this.vaultOpenness) * Math.min(1, dt * 1.5);
    this.vaultDoor.rotation.y = -this.vaultOpenness * 1.9;
    this.vaultWheel.rotation.z = h.vaultOpen ? 0 : time * 0.3 + h.vaultProgress * 12;
    this.cage.position.y = -1.45 * this.vaultOpenness;
    this.goldGlow.intensity = h.vaultOpen ? 4 + Math.sin(time * 3) : 0;
    this.goldRing.material.opacity = h.vaultOpen ? 0.35 + 0.25 * Math.sin(time * 4) : 0;
    for (const c of this.consoles) {
      c.screen.material.emissive.setHex(h.vaultOpen ? 0x16c172 : h.vaultProgress > 0 ? (Math.sin(time * 10) > 0 ? 0xffb020 : 0x7a5200) : 0xff3344);
      c.ring.material.opacity = h.vaultOpen ? 0 : 0.35 + 0.25 * Math.sin(time * 4);
    }

    const loot = h.crews.reduce((n, c) => n + c.loot, 0);
    this.vanBags.forEach((b, i) => (b.visible = i < loot));
    this.vanRing.material.opacity = h.vaultOpen ? 0.4 + 0.3 * Math.sin(time * 5) : 0.15;

    const cop = state.yourRole === "Cop";
    this.stashRing.visible = cop && state.phase === "Playing";
    this.stashRing.material.opacity = 0.4 + 0.2 * Math.sin(time * 4);
    this.cctvRing.material.opacity = this.doorLogRing.material.opacity = 0.25 + 0.15 * Math.sin(time * 3);

    const locked = new Set(state.hazards.lockedDoors);
    for (const [name, g] of this.gates) {
      g.visible = locked.has(name);
      if (g.visible) g.children.forEach((b, i) => b.material && i < 5 && (b.material.opacity = 0.6 + 0.35 * Math.sin(time * 20 + i)));
    }

    const dark = new Set(state.hazards.darkRooms);
    const meRoom = state.roomName;
    for (const [name, box] of this.darkBoxes)
      // From inside a dark room the flashlight overlay does the darkening instead.
      box.visible = dark.has(name) && !(name === meRoom) && state.phase === "Playing";

    if (state.hazards.raid && state.hazards.raid !== this.lastRaid) {
      const r = this.map.rooms.find((r) => r.name === state.hazards.raid);
      for (const dx of [-2, 2]) this.flash(new THREE.Vector3(r.x + r.width / 2 + dx, 0, r.y + r.height / 2));
    }
    this.lastRaid = state.hazards.raid;

    const getaway = h.getawayTeam != null;
    this.getawayGlow.material.opacity = getaway ? 0.18 + 0.12 * Math.sin(time * 6) : 0;
    this.getawaySign.visible = getaway && this.mode !== "first";
  }

  // ---------------------------------------------------------------- effects

  burst(pos, color) {
    const n = 60;
    const geo = new THREE.BufferGeometry();
    const positions = new Float32Array(n * 3), vel = [];
    for (let i = 0; i < n; i++) {
      positions.set([pos.x, 1, pos.z], i * 3);
      const a = Math.random() * Math.PI * 2, u = Math.random();
      vel.push(new THREE.Vector3(Math.cos(a) * u * 2.5, 2 + Math.random() * 3, Math.sin(a) * u * 2.5));
    }
    geo.setAttribute("position", new THREE.BufferAttribute(positions, 3));
    const pts = new THREE.Points(geo, new THREE.PointsMaterial({ color, size: 0.12, transparent: true, depthWrite: false,
      blending: THREE.AdditiveBlending }));
    this.scene.add(pts);
    this.particles.push({ pts, vel, life: 1.2 });
  }

  flash(pos) {
    const red = new THREE.PointLight(0xff2244, 0, 10, 1.5), blue = new THREE.PointLight(0x2266ff, 0, 10, 1.5);
    red.position.set(pos.x - 0.4, 2, pos.z);
    blue.position.set(pos.x + 0.4, 2, pos.z);
    this.scene.add(red, blue);
    this.flashes.push({ red, blue, life: 2 });
  }

  // ----------------------------------------------------------------- camera

  setMode(mode) {
    this.mode = mode;
    if (mode === "first") {
      const me = this.characters.get(this.meId);
      if (me) this.yaw = me.rig.rotation.y + Math.PI;
      this.pitch = 0;
    }
  }

  look(dx, dy) {
    this.yaw -= dx * 0.0025;
    this.pitch = Math.max(-1.2, Math.min(1.2, this.pitch - dy * 0.0025));
  }

  /** Converts held keys into a move direction on the map, relative to the camera. */
  moveVector(fwd, right) {
    if (this.mode === "third") return { x: right, y: -fwd };
    const fx = -Math.sin(this.yaw), fz = -Math.cos(this.yaw);
    const rx = Math.cos(this.yaw), rz = -Math.sin(this.yaw);
    return { x: fx * fwd + rx * right, y: fz * fwd + rz * right };
  }

  resize(w, h) {
    this.renderer.setSize(w, h, false);
    this.camera.aspect = w / h;
    this.camera.updateProjectionMatrix();
  }

  // ----------------------------------------------------------------- update

  spawnCharacter(p) {
    const c = new Character(p.color, p.name);
    c.look = p.color + p.name;
    c.pos = new THREE.Vector3(p.x, 0, p.y);
    c.group.position.copy(c.pos);
    this.scene.add(c.group);
    this.characters.set(p.id, c);
    return c;
  }

  update(state, meId, dt, time) {
    this.meId = meId;
    const seen = new Set();
    for (const p of state.players) {
      seen.add(p.id);
      let c = this.characters.get(p.id);
      if (c && c.look !== p.color + p.name) {
        // A disguise (or its end): rebuild the character with the new look, with a puff of smoke.
        this.scene.remove(c.group);
        this.burst(c.pos, 0xbbbbcc);
        const pos = c.pos;
        c = null;
        this.characters.delete(p.id);
        c = this.spawnCharacter(p);
        c.pos.copy(pos);
      }
      if (!c) c = this.spawnCharacter(p);
      const target = new THREE.Vector3(p.x, 0, p.y);
      if (target.distanceTo(c.pos) > 3) c.pos.copy(target);  // teleported (meeting)
      const before = c.pos.clone();
      c.pos.lerp(target, Math.min(1, dt * 14));
      const vel = c.pos.clone().sub(before).divideScalar(Math.max(dt, 1e-3));
      c.setCop(p.role === "Cop");
      c.setGhost((p.caught && !p.detained) || p.ejected);
      c.setCarrying(p.carrying);
      c.setDetained(p.detained, p.rescue);
      c.setTeam(state.rivalCrews ? p.team : null);
      c.animate(dt, vel.length(), vel.x, vel.z, p.working, time);
      c.group.position.copy(c.pos);
      c.group.visible = !(this.mode === "first" && p.id === meId) && !p.escaped;
    }
    for (const [id, c] of this.characters)
      if (!seen.has(id)) {
        this.scene.remove(c.group);
        this.characters.delete(id);
      }

    // Stations: my unfinished tasks glow gold, finished ones turn green.
    const mine = new Map(state.tasks.map((t) => [t.id, t]));
    for (const [id, st] of this.stations) {
      const t = mine.get(id);
      const active = t && !t.done && state.phase === "Playing";
      st.gem.visible = !!active;
      st.gem.position.y = 1.55 + Math.sin(time * 3 + st.pos.x) * 0.1;
      st.gem.rotation.y = time * 2;
      st.ring.material.opacity = active ? 0.45 + 0.3 * Math.sin(time * 4) : 0;
      st.screenMat.emissive.setHex(t?.done ? 0x16c172 : active ? 0xffb020 : 0x334155);
      st.screenMat.emissiveIntensity = active ? 1.2 + Math.sin(time * 6) * 0.3 : 1;
      const was = this.prevTasks.get(id);
      if (t?.done && was === false) this.burst(st.pos, 0x7dffb0);
      this.prevTasks.set(id, t ? t.done : undefined);
    }

    // Handcuffs left where a robber was caught.
    const markerIds = new Set(state.markers.map((m) => m.victimId));
    for (const m of state.markers)
      if (!this.markers.has(m.victimId)) {
        const victim = state.players.find((p) => p.id === m.victimId);
        const g = handcuffs(victim ? victim.color : "#999");
        g.position.set(m.x, 0, m.y);
        this.scene.add(g);
        this.markers.set(m.victimId, g);
        this.flash(g.position);
      }
    for (const [id, g] of this.markers) {
      if (!markerIds.has(id)) {
        this.scene.remove(g);
        this.markers.delete(id);
      } else g.children[0].rotation.y = time;
    }

    // Alarm: spinning red lights, a pulsing glow and a blinking bulb.
    const alarm = state.alarmLeft != null;
    this.alarmLights.forEach((l, i) => {
      l.intensity = alarm ? 60 : 0;
      const a = time * 4 + i * Math.PI;
      l.target.position.set(l.position.x + Math.cos(a) * 6, 0, 12.5 + Math.sin(a) * 6);
    });
    this.alarmGlow.intensity = alarm ? 6 + Math.sin(time * 8) * 5 : 0;
    this.alarmBulb.material.emissive.setHex(alarm && Math.sin(time * 10) > 0 ? 0xff1122 : 0x550000);
    this.scene.fog.color.setHex(alarm ? 0x1a0508 : 0x070a16);
    this.scene.background.copy(this.scene.fog.color);

    this.updateHeist(state, time, dt);
    this.huddleBell.material.emissive.setHex(Math.sin(time * 3) > 0.6 ? 0x991111 : 0x330000);
    if (this.leds) this.leds.forEach((l, i) => l.material.emissiveIntensity = Math.sin(time * 5 + i * 1.7) > -0.2 ? 2 : 0.1);

    for (const p of this.particles) {
      p.life -= dt;
      const a = p.pts.geometry.attributes.position;
      p.vel.forEach((v, i) => {
        v.y -= 6 * dt;
        a.setXYZ(i, a.getX(i) + v.x * dt, Math.max(0.05, a.getY(i) + v.y * dt), a.getZ(i) + v.z * dt);
      });
      a.needsUpdate = true;
      p.pts.material.opacity = Math.max(0, p.life / 1.2);
    }
    this.particles = this.particles.filter((p) => (p.life > 0 ? true : (this.scene.remove(p.pts), false)));
    for (const f of this.flashes) {
      f.life -= dt;
      const on = Math.floor(f.life * 8) % 2 === 0;
      f.red.intensity = on ? 25 : 0;
      f.blue.intensity = on ? 0 : 25;
    }
    this.flashes = this.flashes.filter((f) => (f.life > 0 ? true : (this.scene.remove(f.red, f.blue), false)));

    const first = this.mode === "first";
    this.ceiling.visible = first;
    this.ceilingLights.forEach((l) => (l.visible = first));
    this.signs.forEach((s) => (s.visible = !first));

    // Walls rise in first person and lower in the over-the-shoulder view.
    const wantH = this.mode === "first" ? WALL_HIGH : WALL_LOW;
    if (Math.abs(this.wallHeight - wantH) > 0.01) {
      this.wallHeight += (wantH - this.wallHeight) * Math.min(1, dt * 6);
      this.layoutWalls();
    }

    this.updateCamera(dt);
  }

  updateCamera(dt) {
    const me = this.characters.get(this.meId);
    const focus = me ? me.pos : new THREE.Vector3(20, 0, 13);
    if (this.mode === "first") {
      this.camera.position.set(focus.x, 0.95 + (me ? me.rig.position.y * 0.5 : 0), focus.z);
      this.camera.rotation.set(this.pitch, this.yaw, 0);
      this.camera.fov = 75;
    } else {
      const want = new THREE.Vector3(focus.x, 10.5 * this.zoom, focus.z + 7.2 * this.zoom);
      this.camPos.lerp(want, Math.min(1, dt * 6));
      this.camera.position.copy(this.camPos);
      this.camera.lookAt(focus.x, 0.4, focus.z + 0.4);
      this.camera.fov = 50;
    }
    this.camera.updateProjectionMatrix();
  }

  render() {
    this.renderer.render(this.scene, this.camera);
  }
}

function handcuffs(color) {
  const g = new THREE.Group();
  const spin = new THREE.Group();
  const steel = new THREE.MeshStandardMaterial({ color: 0xdfe6f2, metalness: 1, roughness: 0.2 });
  for (const x of [-0.22, 0.22]) {
    const ring = new THREE.Mesh(new THREE.TorusGeometry(0.17, 0.045, 10, 28), steel);
    ring.position.set(x, 0.3, 0);
    ring.rotation.x = Math.PI / 2.4;
    ring.castShadow = true;
    spin.add(ring);
  }
  const chain = new THREE.Mesh(new THREE.CylinderGeometry(0.025, 0.025, 0.12, 8), steel);
  chain.rotation.z = Math.PI / 2;
  chain.position.y = 0.3;
  spin.add(chain);
  g.add(spin);
  const glow = new THREE.Mesh(new THREE.RingGeometry(0.5, 0.75, 40),
    new THREE.MeshBasicMaterial({ color, transparent: true, opacity: 0.6, side: THREE.DoubleSide, depthWrite: false }));
  glow.rotation.x = -Math.PI / 2;
  glow.position.y = 0.02;
  g.add(glow);
  return g;
}
