// Motion as plain functions of time, so any frame can be drawn on its own.

// Moves `state` ({ at, speed }) toward `to` for some seconds. `pull` is how
// hard it pulls, so higher is snappier. `damping` below 1 goes past and comes
// back: 0.68 suits a camera, 0.5 a thing that pops up.
export function ease(state, to, seconds, pull = 8.5, damping = 0.68) {
  const wave = pull * Math.sqrt(1 - damping ** 2);
  const off = state.at - to;
  const push = (state.speed + damping * pull * off) / wave;
  const left = Math.exp(-damping * pull * seconds);
  const [sin, cos] = [Math.sin(wave * seconds), Math.cos(wave * seconds)];
  return {
    at: to + left * (off * cos + push * sin),
    speed: left * (state.speed * cos - (damping * pull * push + wave * off) * sin),
  };
}

// 0 to 1 with a bounce, some seconds after it began.
export const pop = (seconds, pull = 12, damping = 0.5) => (seconds <= 0 ? 0 : ease({ at: 0, speed: 0 }, 1, seconds, pull, damping).at);

export const fade = (seconds, over) => Math.max(0, Math.min(1, seconds / over));

// A track's value at a second: a smooth curve through its [second, value]
// points that never overshoots them, so footage never stutters or runs back.
export function along(points, at) {
  const n = points.length;
  if (n === 1) return points[0][1] + at - points[0][0];
  const slope = points.slice(1).map(([x, y], i) => (y - points[i][1]) / (x - points[i][0]));
  const tangent = points.map((_, i) => {
    if (i === 0) return slope[0];
    if (i === n - 1) return slope[n - 2];
    const [a, b] = [slope[i - 1], slope[i]];
    return a * b <= 0 ? 0 : (2 * a * b) / (a + b);
  });
  const i = Math.max(0, Math.min(n - 2, points.findLastIndex(([x]) => x <= at)));
  const [[x0, y0], [x1, y1]] = [points[i], points[i + 1]];
  const h = x1 - x0;
  const t = Math.max(0, Math.min(1, (at - x0) / h));
  return (1 + 2 * t) * (1 - t) ** 2 * y0 + t * (1 - t) ** 2 * h * tangent[i] + t * t * (3 - 2 * t) * y1 + t * t * (t - 1) * h * tangent[i + 1];
}
