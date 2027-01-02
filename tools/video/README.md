# Showcase video

A 13 second video of the demo deck: press Encode, one episode shrinks, the savings roll up. The
frames come from the app itself. `shot.js` holds the camera moves, captions, timing and end card.

The frames in `footage/` and the renders in `out/` stay out of git. To draw the frames again, build
the app and run `wpf_frames.py` from Jacob's `product-showcase-video` skill. It opens the demo
window for about 24 minutes:

```powershell
dotnet build src/ShrinkRay.App -c Release -o scratch/showcase
python <skill>/scripts/wpf_frames.py --out tools/video/footage --seconds 19.6 --pace 1200 --press "0.8=Start encoding" -- scratch/showcase/ShrinkRay.exe --demo --pace 72
```

The script prints how many times slower the app's timers must run. Pass that number to the app's own
`--pace`. Then render with any Electron and ffmpeg on the path, which takes about a minute:

```powershell
<electron> tools/video/render.mjs -- --out tools/video/out/shrinkray-showcase.mp4
```

Add `--stills 2,7,9` to write those seconds as pictures instead.

`render.mjs`, `stage.js`, `springs.js`, `clock.js` and `index.html` are the skill's kit. `stage.js`
has one addition: `room` on a cue keeps space under the app for a caption.
