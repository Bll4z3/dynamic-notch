// Pixel check for the Nib mascots: run in the browser console (or a browser automation tool) on
// docs/mascot/nib-mascot-spec.html. It draws every frame with the spec's own ghost()/drawState() at one pixel per sprite
// pixel and hashes the RGBA bytes (FNV-1a, 32-bit), exactly as `DynamicNotch.exe --mascot-dump <folder>` does for the
// C# port (mascot-hashes.txt). Set FULL = true for one line per frame; by default it returns one hash per sprite group
// (the FNV of that group's 432 frame hashes, joined with "\n"), which scripts/mascot-compare.ps1 compares.
(() => {
  const FULL = false, F = 432, lines = [];
  const fnv = (bytes) => { let h = 0x811c9dc5; for (let i = 0; i < bytes.length; i++) { h ^= bytes[i]; h = Math.imul(h, 16777619) >>> 0; } return h; };
  const hex = (h) => h.toString(16).padStart(8, '0');
  const hash = (ctx) => hex(fnv(ctx.getImageData(0, 0, ctx.canvas.width, ctx.canvas.height).data));
  const mk = (w, h) => { const c = document.createElement('canvas'); c.width = w; c.height = h; const ctx = c.getContext('2d', { willReadFrequently: true }); ctx.S = 1; return ctx; };
  const big = mk(22, 20), small = mk(20, 18), saved = t;
  for (let i = 0; i < 7; i++) for (let tt = 0; tt < F; tt++) {
    t = tt; const r = ROLES[i];
    ghost(big, r.col, { oy: 4, blink: false, outfit: r.outfit }); lines.push(`role ${i} ${tt} ${hash(big)}`);
    ghost(big, r.col, { oy: 3, blink: true, outfit: r.outfit }); lines.push(`rolebl ${i} ${tt} ${hash(big)}`);
    ghost(small, r.col, { oy: 4, blink: false, outfit: r.outfit }); lines.push(`agent ${i} ${tt} ${hash(small)}`);
  }
  for (let i = 0; i < 8; i++) for (let tt = 0; tt < F; tt++) { t = tt; drawState(big, i); lines.push(`state ${i} ${tt} ${hash(big)}`); }
  t = saved;
  if (FULL) return lines.join('\n') + '\n';
  const groups = new Map();
  for (const l of lines) { const [kind, i, , h] = l.split(' '); const k = kind + ' ' + i; if (!groups.has(k)) groups.set(k, []); groups.get(k).push(h); }
  const enc = new TextEncoder();
  return [...groups].map(([k, hs]) => `${k} ${hex(fnv(enc.encode(hs.join('\n'))))}`).sort().join('\n');
})();
