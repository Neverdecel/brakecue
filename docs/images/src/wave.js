// Draws what the pedal plays: level x sin(2 pi hz t), from the engine's ticks. Real time scale, real frequencies.
const COLORS = { Approach: '#ffc247', AtLimit: '#4fd18b', OverLimit: '#ff5d55', EaseOff: '#5db4ff' };
function wavePaths(ticks, x, mid, amp) {
  let out = '', d = '', sig = null, phase = 0;
  const flush = () => { if (d) out += `<path d="${d}" fill="none" stroke="${COLORS[sig]}" stroke-width="${wavePaths.width || 1.6}" stroke-linejoin="round"/>`; d = ''; };
  for (let i = 0; i < ticks.length - 1; i++) {
    const [t, , , , , signal, level, hz] = ticks[i], next = ticks[i + 1][0];
    if (level <= 0) { flush(); sig = null; phase = 0; continue; }
    if (signal !== sig) { flush(); sig = signal; phase = 0; }
    for (let k = 0; k <= 12; k++) {
      const u = t + (next - t) * k / 12, y = mid - amp * level / 100 * Math.sin(phase + 2 * Math.PI * hz * (u - t));
      d += `${d ? 'L' : 'M'}${x(u).toFixed(2)},${y.toFixed(2)}`;
    }
    phase += 2 * Math.PI * hz * (next - t);
  }
  flush();
  return out;
}
// Runs of one signal: [signal, from, to].
function runs(ticks) {
  const r = [];
  for (const t of ticks) {
    const l = r[r.length - 1];
    if (l && l[0] === t[5]) l[2] = t[0]; else { if (l) l[2] = t[0]; r.push([t[5], t[0], t[0]]); }
  }
  return r.filter(q => q[0] !== 'None');
}
