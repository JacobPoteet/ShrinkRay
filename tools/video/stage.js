// The camera, the captions and the end card, over recorded frames of an app or
// a live page. render.mjs asks for one second after another. What to show is
// all in shot.js.
import shot from "./shot.js";
import { along, ease, fade, pop } from "./springs.js";

// The picture can be taller than the window that draws it. Then render.mjs asks
// for it a row at a time.
const asked = new URLSearchParams(location.search);
const [W, H] = [Number(asked.get("w") ?? innerWidth), Number(asked.get("h") ?? innerHeight)];
const stage = document.body.appendChild(document.createElement("div"));
const { source, look = {} } = shot;
const unit = Math.min(W, H) / 1080;
const margin = (look.margin ?? 0) * unit;
const size = { w: source.width, h: source.height };

Object.assign(stage.style, { position: "absolute", left: 0, top: 0, width: `${W}px`, height: `${H}px`, overflow: "hidden", background: look.background ?? "#141413", color: look.ink ?? "#faf9f5", fontFamily: look.font ?? "system-ui" });
if (look.fonts) await Promise.all(look.fonts.map(async ([name, file]) => document.fonts.add(await new FontFace(name, `url(${file})`).load())));

// Recorded frames are drawn to a canvas. A live page sits in a frame, on this
// same server, and offers `window.scene.show(second)`.
const live = source.kind === "page";
const element = stage.appendChild(document.createElement(live ? "iframe" : "canvas"));
element.id = "source";
Object.assign(element.style, { width: `${size.w}px`, height: `${size.h}px`, borderRadius: `${look.radius ?? 0}px`, boxShadow: look.shadow ?? "none" });
let draw;
if (live) {
  const started = new Promise((done) => window.addEventListener("scene-ready", done, { once: true }));
  element.src = source.url;
  await started;
  draw = (at) => element.contentWindow.scene.show(at);
} else {
  Object.assign(element, { width: size.w, height: size.h });
  const paint = element.getContext("2d", { alpha: false, willReadFrequently: true });
  draw = async (at) => {
    const frame = Math.max(1, Math.min(source.count, Math.round(along(shot.footage ?? [[0, 0]], at) * source.fps) + 1));
    const picture = new Image();
    picture.src = `${source.folder}/${String(frame).padStart(5, "0")}.${source.type ?? "jpg"}`;
    await picture.decode();
    paint.drawImage(picture, 0, 0, size.w, size.h);
  };
}

// Where the source goes for the camera to look at a place: a rectangle of the
// source in its own pixels, or in a live page a selector. It comes to rest on
// whole pixels, or type shimmers as it settles.
const home = Math.min((W - 2 * margin) / size.w, (H - 2 * margin) / size.h);
// `room` keeps that much clear under the app, for a caption.
function pose({ focus, zoom, room = 0 } = {}) {
  let spot = focus;
  if (typeof focus === "string") {
    const box = element.contentDocument.querySelector(focus)?.getBoundingClientRect();
    if (!box) throw new Error(`Nothing on the page matches ${focus}`);
    spot = { x: box.x, y: box.y, w: box.width, h: box.height };
  }
  const scale = !spot ? home : zoom ? home * zoom : Math.max(home, Math.min((W * 0.86) / spot.w, (H * 0.86) / spot.h, (look.closest ?? 1.6) * unit));
  const place = (screen, whole, middle, under = 0) => {
    const drawn = whole * scale;
    if (drawn + 2 * margin <= screen) return Math.round((screen - drawn) / 2);
    return Math.round(Math.max(screen - margin - under - drawn, Math.min(margin, (screen - under) / 2 - middle * scale)));
  };
  return { scale, x: place(W, size.w, spot ? spot.x + spot.w / 2 : size.w / 2), y: place(H, size.h, spot ? spot.y + spot.h / 2 : size.h / 2, room * unit) };
}

// Place and size move on one spring, so everything on screen travels in a
// straight line. Worked out from the first cue each time, so it needs no
// earlier frame. A selector is looked up once, when its cue comes.
const poses = new Map();
function camera(at) {
  const moves = shot.cues.filter((cue) => cue.at <= at);
  const first = pose();
  let now = Object.fromEntries(Object.entries(first).map(([key, value]) => [key, { at: value, speed: 0 }]));
  moves.forEach((cue, i) => {
    if (!poses.has(cue)) poses.set(cue, pose(cue));
    const to = poses.get(cue);
    const seconds = (moves[i + 1]?.at ?? at) - cue.at;
    now = Object.fromEntries(Object.entries(now).map(([key, value]) => [key, ease(value, to[key], seconds, look.pull, look.damping)]));
    // Come to rest: too little left to see.
    if (Object.entries(now).every(([key, { at: a, speed }]) => Math.abs(a - to[key]) < (key === "scale" ? 0.00005 : 0.04) && Math.abs(speed) < 0.4)) now = Object.fromEntries(Object.entries(to).map(([key, value]) => [key, { at: value, speed: 0 }]));
  });
  return now;
}

const words = (text, style, back) => {
  const line = stage.appendChild(document.createElement("div"));
  line.className = "words";
  const inner = line.appendChild(document.createElement("span"));
  inner.textContent = text;
  if (back) Object.assign(inner.style, { display: "inline-block", padding: "0.32em 0.8em", borderRadius: "0.5em", background: back });
  Object.assign(line.style, style);
  return line;
};
const show = (line, seconds, gone = -1) => {
  const p = pop(seconds);
  line.style.opacity = fade(seconds, 0.14) * (1 - fade(gone, 0.2));
  line.style.transform = `translateY(${(1 - p) * 1.2}em) scale(${0.86 + 0.14 * p})`;
};

const captions = shot.cues.filter((cue) => cue.caption).map((cue) => ({
  from: cue.at + (cue.wait ?? 0),
  to: cue.until ?? shot.cues.find((next) => next.at > cue.at && ("caption" in next || next.card))?.at ?? shot.seconds,
  line: words(cue.caption, { bottom: `${(look.captionBottom ?? 7) * H / 100}px`, fontSize: `${(look.captionSize ?? 52) * unit}px`, fontWeight: 600 }, look.captionBack ?? "rgb(15 15 14 / 0.82)"),
}));
const ends = shot.cues.find((cue) => cue.card);
const card = ends && [
  words(shot.card.title, { top: "50%", marginTop: "-1.15em", fontSize: `${(shot.card.size ?? 170) * unit}px`, lineHeight: 1, fontFamily: shot.card.font ?? "inherit" }),
  words(shot.card.line, { top: "50%", marginTop: "0.9em", fontSize: `${(shot.card.lineSize ?? 46) * unit}px` }),
];

window.shot = {
  seconds: shot.seconds,
  // A live page has a past, so every frame has to be played. Recorded frames do not.
  plays: live,
  row: (top) => void (stage.style.top = `${-top}px`),
  show: async (at) => {
    await draw(at);
    const { x, y, scale } = camera(at);
    const gone = ends ? fade(at - ends.at, 0.4) : 0;
    element.style.opacity = 1 - gone * (1 - (shot.card?.behind ?? 0));
    element.style.transform = `translate(${x.at}px, ${y.at}px) scale(${scale.at * (1 - 0.05 * gone)})`;
    for (const { line, from, to } of captions) show(line, at - from, at - to);
    // The name waits until the app has gone, so the two never overlap.
    card?.forEach((line, i) => show(line, at - ends.at - 0.35 - 0.12 * i));
  },
};

// Zoomed past its own pixels, a recording goes soft. `unit` takes out the
// extra size the renderer draws at.
const sharpest = Math.max(home, ...shot.cues.filter((cue) => cue.focus && typeof cue.focus !== "string").map((cue) => pose(cue).scale)) / unit;
if (!live && sharpest > 1.25) console.warn(`The closest look draws the recording at ${sharpest.toFixed(2)} times its size, so it will look soft. Record larger or zoom less`);
