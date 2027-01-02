// ShrinkRay's showcase: press one key and the library gets smaller. Thirteen
// seconds of the demo deck, drawn by the product-showcase-video skill's
// wpf_frames.py at twice the window's size. Window positions are doubled here.
const at2x = (x, y, w, h) => ({ x: x * 2, y: y * 2, w: w * 2, h: h * 2 });

export default {
  seconds: 13,
  source: { kind: "frames", folder: "footage", fps: 60, count: 1176, width: 2880, height: 1800 },
  // [second of video, second of footage]. Encode is pressed at 0.8 of footage and
  // the episode lands at 13.05. The encode between them is hurried; the press, the
  // landing and the totals play at real speed.
  footage: [[0, 0], [1.3, 0.1], [2, 0.8], [2.5, 1.3], [4.5, 12.7], [4.85, 13.05], [11.4, 19.58]],
  look: {
    background: "#171613", ink: "#f3ead6", font: "Barlow",
    fonts: [["Barlow", "BarlowCondensed-SemiBold.ttf"], ["Michroma", "Michroma-Regular.ttf"]],
    margin: 36, radius: 20, shadow: "0 30px 90px rgb(0 0 0 / 0.5)",
    closest: 1.25, captionSize: 60, captionBottom: 3.2, captionBack: "rgb(23 22 19 / 0.92)",
  },
  cues: [
    { at: 0 },
    { at: 1.2, focus: at2x(376, 78, 668, 474), room: 130, caption: "Press Encode", wait: 0.35, until: 3.2 },
    { at: 4.5, focus: at2x(376, 78, 668, 296), room: 130, caption: "Same episode, less than half the size", wait: 0.9 },
    { at: 7.45, focus: at2x(22, 732, 800, 150), room: 120, caption: "And that’s just one episode", wait: 0.3 },
    { at: 9.6, caption: "" },
    { at: 11, card: true },
  ],
  card: { title: "ShrinkRay", line: "Shrinks your Plex library to H.265", font: "Michroma", size: 130, lineSize: 58 },
};
