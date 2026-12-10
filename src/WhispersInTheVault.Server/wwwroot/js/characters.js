// The Whispers in the Vault character: a round little robber with a bandit mask, a beanie
// and a loot bag. Everything is built from simple shapes, so there are no model
// files to load. When a cop is revealed, the beanie becomes a police cap.
import * as THREE from "three";

const skin = new THREE.MeshStandardMaterial({ color: 0x111318, roughness: 0.6 });
const white = new THREE.MeshStandardMaterial({ color: 0xffffff, roughness: 0.3, emissive: 0x222222 });
const bagMat = new THREE.MeshStandardMaterial({ color: 0x8a6239, roughness: 0.9 });
const copBlue = new THREE.MeshStandardMaterial({ color: 0x1d4ed8, roughness: 0.5 });
const gold = new THREE.MeshStandardMaterial({ color: 0xffc83d, metalness: 0.8, roughness: 0.25, emissive: 0x332200 });

function mesh(geo, mat, x = 0, y = 0, z = 0) {
  const m = new THREE.Mesh(geo, mat);
  m.position.set(x, y, z);
  m.castShadow = true;
  return m;
}

export function makeLabel(text, color = "#ffffff") {
  const c = document.createElement("canvas");
  c.width = 512;
  c.height = 128;
  const g = c.getContext("2d");
  g.font = "700 56px system-ui, sans-serif";
  const w = Math.min(500, g.measureText(text).width + 60);
  g.fillStyle = "rgba(8,12,28,0.72)";
  g.beginPath();
  g.roundRect((512 - w) / 2, 22, w, 84, 42);
  g.fill();
  g.fillStyle = color;
  g.textAlign = "center";
  g.textBaseline = "middle";
  g.fillText(text, 256, 66);
  const tex = new THREE.CanvasTexture(c);
  tex.colorSpace = THREE.SRGBColorSpace;
  const sprite = new THREE.Sprite(new THREE.SpriteMaterial({ map: tex, transparent: true }));
  sprite.scale.set(1.9, 0.475, 1);
  sprite.renderOrder = 10;
  return sprite;
}

export class Character {
  constructor(color, name) {
    this.group = new THREE.Group();
    this.rig = new THREE.Group();  // everything that bobs and turns
    this.group.add(this.rig);
    this.bodyMat = new THREE.MeshStandardMaterial({ color, roughness: 0.45, metalness: 0.05 });
    this.mats = [this.bodyMat];

    // Body and head are one rounded capsule, like a bean.
    this.body = mesh(new THREE.CapsuleGeometry(0.3, 0.36, 8, 20), this.bodyMat, 0, 0.62, 0);
    this.rig.add(this.body);

    // Bandit mask around the eyes, with two bright eyes on the front.
    this.mask = mesh(new THREE.CylinderGeometry(0.312, 0.312, 0.13, 28, 1, true), skin, 0, 0.74, 0);
    this.mask.material = skin.clone();
    this.mask.material.side = THREE.DoubleSide;
    this.rig.add(this.mask);
    for (const x of [-0.1, 0.1]) this.rig.add(mesh(new THREE.SphereGeometry(0.045, 12, 12), white, x, 0.745, 0.3));

    // Beanie for robbers, police cap for a revealed cop.
    // The beanie is a darker shade of the player's color, so everyone is easy to tell apart from above.
    const hatMat = new THREE.MeshStandardMaterial({ color: new THREE.Color(color).multiplyScalar(0.45), roughness: 0.9 });
    this.beanie = new THREE.Group();
    this.beanie.add(mesh(new THREE.SphereGeometry(0.31, 24, 10, 0, Math.PI * 2, 0, Math.PI * 0.36), hatMat, 0, 0.78, 0));
    const band = mesh(new THREE.TorusGeometry(0.287, 0.038, 8, 28), hatMat, 0, 0.915, 0);
    band.rotation.x = Math.PI / 2;
    this.beanie.add(band);
    this.beanie.add(mesh(new THREE.SphereGeometry(0.075, 10, 10), white, 0, 1.13, 0));
    this.rig.add(this.beanie);

    this.cap = new THREE.Group();
    this.cap.add(mesh(new THREE.CylinderGeometry(0.33, 0.29, 0.16, 24), copBlue, 0, 1.06, 0));
    const brim = mesh(new THREE.CylinderGeometry(0.2, 0.2, 0.03, 20, 1, false, -Math.PI / 2, Math.PI), copBlue, 0, 0.98, 0.18);
    brim.scale.set(1.2, 1, 1);
    this.cap.add(brim);
    this.cap.add(mesh(new THREE.OctahedronGeometry(0.06), gold, 0, 1.08, 0.31));
    this.cap.visible = false;
    this.rig.add(this.cap);

    // Loot bag on the back.
    this.bag = mesh(new THREE.SphereGeometry(0.2, 16, 12), bagMat, 0, 0.62, -0.34);
    this.bag.scale.set(1, 1.15, 0.8);
    this.rig.add(this.bag);
    this.rig.add(mesh(new THREE.TorusGeometry(0.06, 0.02, 6, 12), bagMat, 0, 0.86, -0.34));

    // Arms and legs swing while walking.
    const limb = new THREE.CapsuleGeometry(0.075, 0.18, 4, 10);
    this.armL = this.limb(limb, -0.33, 0.62);
    this.armR = this.limb(limb, 0.33, 0.62);
    this.legL = this.limb(limb, -0.13, 0.26);
    this.legR = this.limb(limb, 0.13, 0.26);

    this.shadow = new THREE.Mesh(new THREE.CircleGeometry(0.34, 24),
      new THREE.MeshBasicMaterial({ color: 0x000000, transparent: true, opacity: 0.28, depthWrite: false }));
    this.shadow.rotation.x = -Math.PI / 2;
    this.shadow.position.y = 0.015;
    this.group.add(this.shadow);

    this.label = makeLabel(name);
    this.label.position.y = 1.62;
    this.group.add(this.label);

    // V2: a sack of gold held in both arms while carrying.
    this.goldSack = new THREE.Group();
    const sack = mesh(new THREE.SphereGeometry(0.2, 16, 12), new THREE.MeshStandardMaterial({ color: 0x6b4a26, roughness: 0.9 }), 0, 0, 0);
    sack.scale.set(1.1, 0.9, 0.9);
    this.goldSack.add(sack);
    const coin = mesh(new THREE.CylinderGeometry(0.11, 0.11, 0.05, 18), gold, 0, 0.17, 0);
    this.goldSack.add(coin);
    const dollar = makeLabel("$", "#ffc83d");
    dollar.scale.set(0.5, 0.125, 1);
    dollar.position.set(0, 0.42, 0);
    this.goldSack.add(dollar);
    this.goldSack.position.set(0, 0.6, 0.36);
    this.goldSack.visible = false;
    this.rig.add(this.goldSack);

    // V2: handcuffs on the wrists while detained, and a ring that fills while a friend frees you.
    this.cuffs = new THREE.Group();
    const steel = new THREE.MeshStandardMaterial({ color: 0xdfe6f2, metalness: 1, roughness: 0.2 });
    for (const x of [-0.09, 0.09]) {
      const r = mesh(new THREE.TorusGeometry(0.075, 0.022, 8, 18), steel, x, 0.42, 0.3);
      this.cuffs.add(r);
    }
    this.cuffs.visible = false;
    this.rig.add(this.cuffs);
    this.rescueRing = new THREE.Mesh(new THREE.RingGeometry(0.5, 0.62, 40, 1, 0, 0.001),
      new THREE.MeshBasicMaterial({ color: 0x3ddc97, side: THREE.DoubleSide, transparent: true, depthWrite: false }));
    this.rescueRing.rotation.x = -Math.PI / 2;
    this.rescueRing.position.y = 0.03;
    this.group.add(this.rescueRing);
    this.rescueFrac = -1;

    // V2: team ring for Rival Crews.
    this.teamRing = new THREE.Mesh(new THREE.RingGeometry(0.38, 0.46, 32),
      new THREE.MeshBasicMaterial({ color: 0xffc83d, side: THREE.DoubleSide, transparent: true, opacity: 0.85, depthWrite: false }));
    this.teamRing.rotation.x = -Math.PI / 2;
    this.teamRing.position.y = 0.02;
    this.teamRing.visible = false;
    this.group.add(this.teamRing);

    this.phase = 0;
    this.heading = 0;
    this.ghost = false;
    this.carrying = false;
    this.detained = false;
  }

  setCarrying(on) {
    this.carrying = on;
    this.goldSack.visible = on;
  }

  setDetained(on, rescue) {
    this.detained = on;
    this.cuffs.visible = on;
    const frac = on && rescue > 0 ? Math.min(1, rescue) : 0;
    if (frac !== this.rescueFrac) {
      this.rescueFrac = frac;
      this.rescueRing.geometry.dispose();
      this.rescueRing.geometry = new THREE.RingGeometry(0.5, 0.62, 40, 1, Math.PI / 2, Math.max(0.001, frac * Math.PI * 2));
    }
    this.rescueRing.visible = frac > 0;
  }

  /** team: null outside Rival Crews, else 0 (gold) or 1 (silver). */
  setTeam(team) {
    this.teamRing.visible = team != null;
    if (team != null) this.teamRing.material.color.setHex(team === 0 ? 0xffc83d : 0xc8d2e6);
  }

  limb(geo, x, y) {
    const pivot = new THREE.Group();
    pivot.position.set(x, y + 0.12, 0);
    const m = mesh(geo, this.bodyMat, 0, -0.12, 0);
    pivot.add(m);
    this.rig.add(pivot);
    return pivot;
  }

  setCop(on) {
    this.cap.visible = on;
    this.beanie.visible = !on;
  }

  setGhost(on) {
    if (this.ghost === on) return;
    this.ghost = on;
    this.group.traverse((o) => {
      if (o.material && o !== this.label) {
        o.material = o.material.clone();
        o.material.transparent = on;
        o.material.opacity = on ? 0.35 : 1;
        o.castShadow = !on;
      }
    });
    this.shadow.visible = !on;
  }

  /** speed: tiles per second right now. working: holding "use" at a station. */
  animate(dt, speed, dirX, dirZ, working, time) {
    if (speed > 0.3) this.heading = Math.atan2(dirX, dirZ);
    // Turn smoothly toward where we're going.
    let d = this.heading - this.rig.rotation.y;
    d = Math.atan2(Math.sin(d), Math.cos(d));
    this.rig.rotation.y += d * Math.min(1, dt * 12);

    const walk = Math.min(1, speed / 3.5);
    this.phase += dt * (6 + 8 * walk) * (walk > 0.05 ? 1 : 0);
    const swing = Math.sin(this.phase) * 0.75 * walk;
    this.legL.rotation.x = swing;
    this.legR.rotation.x = -swing;
    this.armL.rotation.x = -swing * 0.9;
    this.armR.rotation.x = swing * 0.9;
    this.armL.rotation.z = -0.15;
    this.armR.rotation.z = 0.15;

    if (working) {
      // Busy hands: both arms forward, tapping.
      const tap = Math.sin(time * 18) * 0.25;
      this.armL.rotation.x = -1.25 + tap;
      this.armR.rotation.x = -1.25 - tap;
    }
    if (this.carrying) {
      // Hugging the gold sack: both arms forward, a heavier waddle.
      this.armL.rotation.x = -1.05;
      this.armR.rotation.x = -1.05;
      this.armL.rotation.z = 0.35;
      this.armR.rotation.z = -0.35;
    }
    const bob = walk > 0.05 ? Math.abs(Math.sin(this.phase)) * 0.06 : Math.sin(time * 2.2) * 0.012;
    this.rig.position.y = bob + (this.ghost ? 0.25 + Math.sin(time * 2) * 0.08 : 0);
    this.rig.rotation.z = Math.sin(this.phase) * (this.carrying ? 0.12 : 0.06) * walk;
    this.bag.rotation.x = -swing * 0.3;
    if (this.detained) {
      // Kneeling with hands cuffed in front, rocking a little.
      this.rig.position.y = -0.2;
      this.rig.rotation.z = Math.sin(time * 3) * 0.04;
      this.legL.rotation.x = this.legR.rotation.x = -1.4;
      this.armL.rotation.x = this.armR.rotation.x = -0.6;
      this.armL.rotation.z = 0.45;
      this.armR.rotation.z = -0.45;
      this.rescueRing.rotation.z = 0;
    }
  }
}
