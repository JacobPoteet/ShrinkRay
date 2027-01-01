# ShrinkRay

A Windows desktop app that re-encodes a Plex TV library, and optionally a film library, from H.264, MPEG-2 or VC-1 to H.265 on an NVIDIA GPU. It writes each new file back under the original filename, so Plex keeps your metadata and watch history.

The [project page](https://jacobpoteet.github.io/ShrinkRay/) shows the deck at work, the system design, the crash-safe swap, the quality test behind the default setting, and the design. Its source is in `docs/`.

Status: early. Version 0.1 can replace your originals, so start with the trial run that first-run setup offers, which keeps them.

## Install

Download the installer or the zip from the [latest release](https://github.com/JacobPoteet/ShrinkRay/releases/latest). Both include .NET. The installer sets ShrinkRay up for your user with a Start menu shortcut and no admin prompt. The files are unsigned, so Windows SmartScreen may ask you to confirm.

## Build from source

Run it from a checkout:

```powershell
dotnet run --project src/ShrinkRay.App
```

Or build it and install it for your user, over a release install if you have one. Rerun this after you pull to pick up new changes:

```powershell
powershell -ExecutionPolicy Bypass -File tools/install-local.ps1
```

## How it works

- The first start walks you through setup on the deck: it checks for the tools, asks for your library and a scratch folder, asks whether to replace originals or keep them for a trial, gives a three-stop tour, and stops after one episode so you can check it.
- Choose a library folder, local or on a mapped network share, or drop a show folder on the window. Monitor A lists the shows that still have H.264, MPEG-2 or VC-1 episodes.
- Find a show by typing part of its name, or list the shows that would save the most first. Size estimates learn from the episodes ShrinkRay has already replaced.
- Pick a show, set its quality in Setup if the recommended CQ is not what you want, and press Encode. ShrinkRay probes every file first, skips anything already in HEVC, and estimates the space you'll get back.
- HandBrakeCLI encodes each episode with NVENC in a local scratch folder. Interlaced video, such as a 1080i MPEG-2 rip, goes through HandBrake's decomb on the frames it finds combed. ShrinkRay checks duration, streams and a full decode, and replaces the original only when every check passes and the file shrinks by at least 15 percent. If the file in your library changed in the meantime, it stays as it is.
- Line up more shows behind the one in the deck with **Add to queue**, or by right-clicking a show in the library. The queue is saved, and each show can have its own quality.
- Add a film library under **Films** in the service panel, laid out the Plex way: one folder per film, such as `Films\Example Film (1999)\Example Film (1999).mkv`, or loose files at the root. A TV and Film switch then sits over the library list. Each film is one row, and its versions and parts list on the track card, with trailers and other extras left out. Films start at CQ 26 rather than 28, and H.264 with HDR is left alone.
- A run stops itself after three failures in a row, or before an episode your scratch disk has no room for. Windows notifies you when a run ends.
- Lossless audio becomes AAC unless you turn on **Keep lossless tracks** in the service panel.
- **Open the log** in the service panel shows what each run did and why anything failed.
- ShrinkRay also keeps its own errors in `faults.json` in `%LOCALAPPDATA%\ShrinkRay`, and `tools/fault.ps1` prints them. It sends nothing anywhere unless you add `SHRINKRAY_REPORT_TOKEN` to a `.env` file in that folder, which is for whoever maintains the app: a GitHub token that may write issues on this repository. An issue holds the type of error, a tool's version and a count, and never a file, show or folder name.

To see every control in the theme, run the gallery: `dotnet run --project src/ShrinkRay.Gallery`.

Requires Windows 10 or 11, an NVIDIA GPU with HEVC NVENC, HandBrakeCLI, and ffmpeg. Setup shows the `winget install` command for a missing tool.

## License

MIT
