// Renders the shot in this folder, one exact frame at a time:
//
//   <electron> render.mjs -- [--out out.mp4] [--width 1920 --height 1080] [--stills 0,2,4]
//
// It serves this folder, a hidden Electron window draws each frame, and ffmpeg,
// which has to be on the path, takes it. `--stills` writes those seconds as
// pictures instead, which is the quick way to tune. `--url` uses a server you
// run yourself (such as Vite, for a live page): its page has to offer
// `window.shot` as stage.js does.

import { spawn, spawnSync } from "node:child_process";
import { once } from "node:events";
import { mkdir, readFile, rm, writeFile } from "node:fs/promises";
import { createReadStream, existsSync } from "node:fs";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { dirname, extname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { parseArgs } from "node:util";
import { app, BrowserWindow } from "electron";

const here = fileURLToPath(new URL(".", import.meta.url));
const from = process.argv.indexOf("--");
const { values } = parseArgs({
  args: process.argv.slice(from === -1 ? 2 : from + 1),
  options: {
    out: { type: "string", default: "out/showcase.mp4" },
    stills: { type: "string" },
    width: { type: "string", default: "1920" },
    height: { type: "string", default: "1080" },
    // Drawn on a screen this much larger and scaled down, for finer edges.
    scale: { type: "string", default: "1.2" },
    // How many windows share the drawing. Each plays the whole shot and draws
    // its own stretch, which the stopped clock makes the same in all of them.
    workers: { type: "string", default: "3" },
    // A page of your own to draw, in place of this folder's.
    url: { type: "string" },
    // What a worker is told: its stretch, as 0/3, and where this folder is served.
    part: { type: "string" },
    served: { type: "string" },
    fps: { type: "string", default: "60" },
  },
});
const [width, height, fps] = [Number(values.width), Number(values.height), Number(values.fps)];
const screen = { width: Math.round(width * Number(values.scale)), height: Math.round(height * Number(values.scale)) };

// A step that takes this long is stuck, and the error names it.
const STUCK_MS = 20_000;
const within = async (what, promise) => {
  let id;
  const late = new Promise((_, fail) => {
    id = setTimeout(() => fail(new Error(`Stuck: ${what}`)), STUCK_MS);
  });
  try {
    return await Promise.race([promise, late]);
  } finally {
    clearTimeout(id);
  }
};

app.commandLine.appendSwitch("force-color-profile", "srgb");
// Windows drawing at once would fight over one cache.
app.commandLine.appendSwitch("disable-gpu-shader-disk-cache");
app.setPath("userData", join(tmpdir(), `showcase-video-${(values.part ?? "main").split("/")[0]}`));
app.on("window-all-closed", () => {});

const TYPES = { ".html": "text/html", ".js": "text/javascript", ".css": "text/css", ".json": "application/json", ".jpg": "image/jpeg", ".png": "image/png", ".webp": "image/webp", ".svg": "image/svg+xml", ".ttf": "font/ttf", ".woff2": "font/woff2" };
async function serve() {
  const server = createServer((request, response) => {
    const path = decodeURIComponent(new URL(request.url, "http://localhost").pathname);
    const file = join(here, path === "/" ? "index.html" : path);
    if (!file.startsWith(here) || !existsSync(file)) return response.writeHead(404).end();
    response.setHeader("content-type", TYPES[extname(file)] ?? "application/octet-stream");
    createReadStream(file).pipe(response);
  });
  server.listen(0, "127.0.0.1");
  await once(server, "listening");
  return { url: `http://127.0.0.1:${server.address().port}/`, close: () => server.close() };
}

async function main() {
  const out = resolve(values.out);
  await mkdir(dirname(out), { recursive: true });
  const server = values.url || values.served ? null : await serve();
  const url = values.url ?? values.served ?? server.url;
  if (!values.stills && !values.part) {
    await share(out, url);
    return server?.close();
  }
  const { default: shot } = existsSync(join(here, "shot.js")) ? await import("./shot.js") : { default: {} };
  await within("starting Electron", app.whenReady());
  const window = new BrowserWindow({ show: false, ...screen, useContentSize: true, webPreferences: { offscreen: true, backgroundThrottling: false, partition: "video" } });
  // Windows holds a window to the size of the monitor, and past that Chromium
  // can draw a live page blank. Recorded frames come out fine.
  const [wide, high] = window.getContentSize();
  const page = values.url || shot.source?.kind === "page";
  if (page && (wide < screen.width || high < screen.height)) throw new Error(`This monitor holds ${wide} by ${high}, and the video draws at ${screen.width} by ${screen.height}. Lower --scale, or crop a tall video from a wide drawing`);
  // A picture taller than the monitor is drawn in rows, one under the other.
  const rows = Math.ceil(screen.height / high);
  const row = Math.ceil(screen.height / rows);
  if (wide < screen.width) throw new Error(`This monitor holds ${wide} across, and the video draws at ${screen.width}. Lower --scale`);
  const { webContents } = window;
  // Every worker has the same page, so only the first passes on its warnings.
  webContents.on("console-message", ({ level, message }) => {
    if (message.includes("Electron Security Warning")) return;
    if (level === "error" || (level === "warning" && !(Number(values.part?.split("/")[0]) > 0))) console.error(`page: ${message}`);
  });
  // The debugger answers only once the window holds a page.
  await within("opening the window", window.loadURL("about:blank"));
  const { debugger: cdp } = webContents;
  cdp.attach("1.3");
  await within("attaching the debugger", cdp.sendCommand("Page.enable"));
  await cdp.sendCommand("Emulation.setDeviceMetricsOverride", { width: screen.width, height: row, deviceScaleFactor: 1, mobile: false });
  await cdp.sendCommand("Emulation.setEmulatedMedia", { features: [{ name: "prefers-reduced-motion", value: "no-preference" }] });
  // A live page gets a stopped clock, so its own animations keep to the video's time.
  if (page) {
    const clock = await readFile(join(here, "clock.js"), "utf8");
    await cdp.sendCommand("Page.addScriptToEvaluateOnNewDocument", { source: `window.VIDEO_EPOCH = ${Date.parse(shot.opens ?? "2027-01-04T09:00:00")};\n${clock}` });
  }

  const run = async (expression) => {
    const { result, exceptionDetails } = await cdp.sendCommand("Runtime.evaluate", { expression, awaitPromise: true, returnByValue: true });
    if (exceptionDetails) throw new Error(exceptionDetails.exception?.description ?? exceptionDetails.text);
    return result.value;
  };
  const move = (at) => within(`moving to second ${at}`, run(`shot.show(${at})`));
  const picture = async (at) => {
    const drawn = [];
    for (let i = 0; i < rows; i++) {
      if (rows > 1) await run(`shot.row(${i * row})`);
      // Drawn again for each row, since a canvas can lose its picture once it has been taken.
      await move(at);
      const { data } = await within(`drawing second ${at}`, cdp.sendCommand("Page.captureScreenshot", { format: "png", optimizeForSpeed: true }));
      drawn.push(Buffer.from(data, "base64"));
    }
    return Buffer.concat(drawn);
  };

  await within("loading the scene", window.loadURL(values.url ? url : `${url}?w=${screen.width}&h=${row * rows}`));
  for (let i = 0; !(await run("window.shot !== undefined")); i++) {
    if (i > 300) throw new Error("The scene never started");
    await new Promise((done) => setTimeout(done, 100));
  }

  const { seconds, plays } = await run("({ seconds: shot.seconds, plays: shot.plays !== false })");
  const base = out.replace(/\.mp4$/, "");
  if (values.stills) {
    // Every frame on the way is played, since the camera moves from one to the next.
    let frame = 0;
    for (const at of values.stills.split(",").map(Number)) {
      for (; plays && frame < Math.round(at * fps); frame++) await move(frame / fps);
      const file = `${base}-${at.toFixed(2)}.png`;
      const { status, stderr } = spawnSync("ffmpeg", ["-y", "-v", "error", "-f", "image2pipe", "-c:v", "png", "-i", "-", "-vf", `tile=1x${rows},scale=${width}:${height}:flags=lanczos`, "-frames:v", "1", file], { input: await picture(at) });
      if (status !== 0) throw new Error(`ffmpeg: ${stderr}`);
    }
  } else {
    const [part, parts] = values.part.split("/").map(Number);
    const file = `${base}-${part}.mp4`;
    const ffmpeg = spawn(
      "ffmpeg",
      ["-y", "-v", "error", "-f", "image2pipe", "-c:v", "png", "-framerate", String(fps * rows), "-i", "-", "-vf", `tile=1x${rows},scale=${width}:${height}:flags=lanczos:out_color_matrix=bt709:out_range=tv,format=yuv420p`, "-c:v", "libx264", "-preset", "slow", "-crf", "14", "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-movflags", "+faststart", file],
      { stdio: ["pipe", "inherit", "inherit"] },
    );
    const closed = once(ffmpeg, "close");
    const count = Math.round(seconds * fps);
    const [first, end] = [Math.round((count * part) / parts), Math.round((count * (part + 1)) / parts)];
    for (let i = 0; plays && i < first; i++) await move(i / fps);
    for (let i = first; i < end; i++) {
      if (!ffmpeg.stdin.write(await picture(i / fps))) await once(ffmpeg.stdin, "drain");
      if ((i - first) % fps === 0) console.log(`Part ${part + 1}: ${i - first} of ${end - first} frames`);
    }
    ffmpeg.stdin.end();
    const [code] = await closed;
    if (code !== 0) throw new Error(`ffmpeg stopped with ${code}`);
  }
  server?.close();
}

// Runs the workers and joins what they made.
async function share(out, url) {
  const began = Date.now();
  const parts = Array.from({ length: Number(values.workers) }, (_, i) => i);
  const codes = await Promise.all(
    parts.map(async (i) => {
      const worker = spawn(process.execPath, [fileURLToPath(import.meta.url), "--", ...process.argv.slice(from === -1 ? 2 : from + 1), "--part", `${i}/${parts.length}`, ...(values.url ? [] : ["--served", url])], { stdio: "inherit" });
      return (await once(worker, "close"))[0];
    }),
  );
  if (codes.some((code) => code !== 0)) throw new Error("A worker failed");
  const base = out.replace(/\.mp4$/, "");
  const list = `${base}.txt`;
  const files = parts.map((i) => `${base}-${i}.mp4`);
  await writeFile(list, files.map((file) => `file '${file.replaceAll("\\", "/")}'\n`).join(""));
  const [code] = await once(spawn("ffmpeg", ["-y", "-v", "error", "-f", "concat", "-safe", "0", "-i", list, "-c", "copy", "-movflags", "+faststart", out], { stdio: ["ignore", "inherit", "inherit"] }), "close");
  if (code !== 0) throw new Error(`ffmpeg stopped with ${code}`);
  await Promise.all([list, ...files].map((each) => rm(each)));
  console.log(`Wrote ${out} in ${Math.round((Date.now() - began) / 1000)} s`);
}

main().then(
  () => app.exit(0),
  (error) => {
    console.error(error);
    app.exit(1);
  },
);
