#!/usr/bin/env node
// Copies the tower, city and lift cabin out of the three.js Crowd Tower (served at CROWD_TOWER_URL, default the page start.command serves)
// into the files the Unity version loads: Assets/Resources/World/geometry.bytes, layout.json and signs.png.
// usage: node tools/dump_world.mjs
import { writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const out = fileURLToPath(new URL('../Assets/Resources/World/', import.meta.url));
const url = process.env.CROWD_TOWER_URL || 'http://127.0.0.1:4173/';
// needs playwright-core: installed here, or PLAYWRIGHT_CORE set to the folder of one already on this machine
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_CORE || 'playwright-core');

const browser = await chromium.launch({ args: ['--use-angle=metal', '--enable-gpu', '--ignore-gpu-blocklist'] });
try {
  const page = await browser.newPage();
  await page.goto(url);
  const got = await page.evaluate(async () => {
    const THREE = await import('three');
    const oct = await import('/src/oct.js'), { loadModels } = await import('/src/models.js'), W = await import('/src/world.js');
    const scene = new THREE.Scene(), world = W.buildWorld(scene, await loadModels());
    const b64 = a => { const u = new Uint8Array(a.buffer, a.byteOffset, a.byteLength); let s = ''; for (let i = 0; i < u.length; i += 32768) s += String.fromCharCode.apply(null, u.subarray(i, i + 32768)); return btoa(s); };
    // Unity is left handed: z is negated, and each triangle's last two corners swap so its front stays its front.
    // Colours go out as four bytes a corner in sRGB, the form Unity's vertex colours take.
    const srgb = v => Math.round(255 * (v <= 0.0031308 ? v * 12.92 : 1.055 * Math.pow(v, 1 / 2.4) - 0.055));
    const soup = (name, g, uv) => {
      const n = g.attributes.position.count, swap = (o, size) => {
        for (let t = 0; t < n; t += 3) for (let k = 0; k < size; k++) { const i = (t + 1) * size + k, j = (t + 2) * size + k, v = o[i]; o[i] = o[j]; o[j] = v; }
        return o;
      }, mirror = a => { const o = swap(new Float32Array(a.array), 3); for (let i = 2; i < o.length; i += 3) o[i] = -o[i]; return o; };
      console.assert(!g.index && n % 3 === 0, 'expected loose triangles', name);
      let col = null;
      if (g.attributes.color) {
        const c = g.attributes.color.array;
        col = new Uint8Array(n * 4);
        for (let i = 0; i < n; i++) { for (let k = 0; k < 3; k++) col[i * 4 + k] = srgb(c[i * 3 + k]); col[i * 4 + 3] = 255; }
        swap(col, 4);
      }
      return { name, n, pos: b64(mirror(g.attributes.position)), nor: g.attributes.normal ? b64(mirror(g.attributes.normal)) : null,
        col: col && b64(col), uv: uv ? b64(swap(new Float32Array(uv.array), 2)) : null };
    };
    const sections = [], cabin = world.cars[0].mesh;
    let signs = null, city = null;
    for (const m of scene.children) {
      if (!m.isMesh) continue;
      if (m.geometry.isInstancedBufferGeometry) city = m;
      else if (m.material.map) { signs = m.material.map.image.toDataURL('image/png'); sections.push(soup('signs', m.geometry, m.geometry.attributes.uv)); }
      else sections.push(soup(m.material.isMeshLambertMaterial ? 'lit' : 'glow', m.geometry));
    }
    for (const m of cabin.children) sections.push(soup(m.material.isMeshLambertMaterial ? 'car_lit' : 'car_glow', m.geometry));
    // the city: one box per block, written out as triangles, each corner carrying its block's seed for the window pattern
    const box = new THREE.BoxGeometry(1, 1, 1).translate(0, 0.5, 0).toNonIndexed(), c = city.geometry.attributes, k = c.aSeed.count, per = box.attributes.position.count;
    const g = new THREE.BufferGeometry(), P = new Float32Array(k * per * 3), N = new Float32Array(k * per * 3), S = new Float32Array(k * per * 2);
    for (let i = 0; i < k; i++) for (let v = 0; v < per; v++) for (let a = 0; a < 3; a++) {
      P[(i * per + v) * 3 + a] = box.attributes.position.array[v * 3 + a] * c.aSize.array[i * 3 + a] + c.aPos.array[i * 3 + a];
      N[(i * per + v) * 3 + a] = box.attributes.normal.array[v * 3 + a];
      S[(i * per + v) * 2] = c.aSeed.array[i];
    }
    g.setAttribute('position', new THREE.BufferAttribute(P, 3)); g.setAttribute('normal', new THREE.BufferAttribute(N, 3));
    sections.push(soup('city', g, new THREE.BufferAttribute(S, 2)));
    const rgb = v => v.isColor ? [v.r, v.g, v.b] : [v.x, v.y, v.z], u = city.material.uniforms, L = W.LIGHT;
    const layout = {
      H: oct.H, WALK: oct.WALK, plazaEdge: oct.PLAZA.edge, roof: oct.ROOF,
      floors: oct.floors.map((f, level) => ({ ...f, food: W.serves(level) })),
      cars: world.cars.map(c => ({ x: c.x, z: c.z, door: c.door, docks: c.docks.map(d => ({ level: d.level, y: d.y, mouth: d.mouth })) })),
      seats: world.seats,
      sunDir: rgb(L.uSunDir.value), sun: rgb(L.uSun.value), sky: rgb(L.uSky.value), ground: rgb(L.uGround.value),
      haze: rgb(u.uHaze.value), street: rgb(u.uStreet.value), roofing: rgb(u.uRoof.value), wallA: rgb(u.uWallA.value), wallB: rgb(u.uWallB.value),
      glassA: rgb(u.uGlassA.value), glassB: rgb(u.uGlassB.value), lamp: rgb(u.uLamp.value),
    };
    return { sections, signs, layout };
  });
  // geometry.bytes: 'CTW1', section count, then per section a 16 byte name, corner count, flags (1 normals, 2 colours, 4 uv) and the arrays:
  // positions and normals three floats a corner, colours four bytes, uv two floats
  const parts = [Buffer.from('CTW1'), u32(got.sections.length)];
  for (const s of got.sections) {
    const name = Buffer.alloc(16); name.write(s.name);
    parts.push(name, u32(s.n), u32((s.nor ? 1 : 0) | (s.col ? 2 : 0) | (s.uv ? 4 : 0)));
    for (const a of [s.pos, s.nor, s.col, s.uv]) if (a) parts.push(Buffer.from(a, 'base64'));
    console.log(`${s.name}: ${(s.n / 3).toLocaleString()} triangles`);
  }
  writeFileSync(out + 'geometry.bytes', Buffer.concat(parts));
  writeFileSync(out + 'layout.json', JSON.stringify(got.layout));
  writeFileSync(out + 'signs.png', Buffer.from(got.signs.split(',')[1], 'base64'));
  console.log(`wrote ${out}: ${got.layout.floors.length} floors, ${got.layout.cars.length} lifts, ${got.layout.seats.length} seats`);
} finally {
  await browser.close();
}
function u32(v) { const b = Buffer.alloc(4); b.writeUInt32LE(v); return b; }
