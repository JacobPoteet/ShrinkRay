// Runs in the page before anything else (render.mjs) and stops time. Date,
// timers, animation frames, CSS animations and Motion's all wait for
// `videoClock.to(ms)`, so each frame of video shows an exact moment however
// long it took to draw. The renderer sets `VIDEO_EPOCH` first.
(() => {
  const RealDate = Date;
  const wait = window.setTimeout.bind(window);
  const { decode } = HTMLImageElement.prototype;
  const ask = window.fetch.bind(window);
  const epoch = window.VIDEO_EPOCH;
  let now = 0;

  class StillDate extends RealDate {
    constructor(...args) {
      if (args.length === 0) super(epoch + now);
      else super(...args);
    }
    static now() {
      return epoch + now;
    }
  }
  window.Date = StillDate;
  performance.now = () => now;

  let ids = 1;
  const timers = new Map();
  const add = (run, ms, args, every) => {
    const id = ids++;
    timers.set(id, { at: now + Math.max(every ? 1 : 0, Number(ms) || 0), run: () => run(...args), every: every ? Math.max(1, Number(ms) || 0) : null });
    return id;
  };
  window.setTimeout = (run, ms, ...args) => add(run, ms, args, false);
  window.setInterval = (run, ms, ...args) => add(run, ms, args, true);
  window.clearTimeout = window.clearInterval = (id) => void timers.delete(id);

  let frames = new Map();
  window.requestAnimationFrame = (run) => {
    const id = ids++;
    frames.set(id, run);
    return id;
  };
  window.cancelAnimationFrame = (id) => void frames.delete(id);

  // Pictures and requests take real time, so the clock holds for them.
  let pending = 0;
  const held = (promise) => {
    pending++;
    const done = () => void pending--;
    promise.then(done, done);
    return promise;
  };
  HTMLImageElement.prototype.decode = function () {
    return held(decode.call(this));
  };
  window.fetch = (...args) => held(ask(...args));

  // A view transition starts once the browser has pictures of both ends.
  const { startViewTransition } = Document.prototype;
  Document.prototype.startViewTransition = function (...args) {
    const transition = startViewTransition.apply(this, args);
    held(transition.ready);
    transition.finished.catch(() => {});
    return transition;
  };

  // Lets promises, React's scheduler and observers catch up.
  const settle = async () => {
    do {
      for (let i = 0; i < 3; i++) await new Promise((done) => wait(done, 0));
    } while (pending > 0);
  };

  const born = new WeakMap();
  // Rolling numbers keep theirs in shadow roots, which the document leaves out.
  const running = () => {
    const inside = [...document.querySelectorAll("*")].flatMap((element) => element.shadowRoot?.getAnimations() ?? []);
    return new Set([...document.getAnimations(), ...inside]);
  };
  const animate = () => {
    for (const animation of running()) {
      if (!born.has(animation)) born.set(animation, now);
      if (animation.playState === "running") animation.pause();
      if (animation.playState !== "paused") continue;
      const at = now - born.get(animation);
      if (at >= animation.effect.getComputedTiming().endTime) animation.finish();
      else animation.currentTime = at;
    }
  };

  const step = async (target) => {
    for (;;) {
      let next = null;
      for (const [id, timer] of timers) if (timer.at <= target && (!next || timer.at < next.timer.at)) next = { id, timer };
      if (!next) break;
      now = Math.max(now, next.timer.at);
      if (next.timer.every === null) timers.delete(next.id);
      else next.timer.at += next.timer.every;
      next.timer.run();
    }
    now = target;
    await settle();
    const due = frames;
    frames = new Map();
    for (const run of due.values()) run(now);
    await settle();
    // Twice: one that ends can start another.
    animate();
    await settle();
    animate();
  };

  const STEP_MS = 1000 / 60;
  window.videoClock = {
    now: () => now,
    to: async (target) => {
      while (target - now > STEP_MS * 1.5) await step(now + STEP_MS);
      await step(target);
    },
    // What the page looks like at two moments must be the same on every run.
    state: () => ({ now, act: document.documentElement.dataset.act ?? "over", theme: document.documentElement.dataset.theme, animations: document.getAnimations().map((a) => `${a.playState} ${a.animationName ?? a.transitionProperty ?? "motion"} ${Math.round(a.currentTime)}`) }),
  };
})();
