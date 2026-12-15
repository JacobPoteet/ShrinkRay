---
paths:
  - "src/ShrinkRay.App/**"
  - "tests/ShrinkRay.App.Tests/**"
---

# The deck app

`src/ShrinkRay.App` is MVVM without a framework. `MainViewModel` holds the deck's state and
talks to the engine only through `DeckServices`, so `tests/ShrinkRay.App.Tests` drives it
against an in-memory library, a scripted episode runner and a fake gate. `Composition` wires
the real services. Keep logic in Core or the view model; the window's code-behind handles
chrome, drag and drop, the half-second tick and the power-on self-test only.

The window stays at 1440 by 900, the size the deck is drawn for: no resize border, maximize key or
snapping. Keep it that way and design for that one size. On a screen too small for it, `WindowFit`
shrinks the window in the same shape and `DeckScaler` scales the deck to match.

One copy runs per data folder. `SingleInstance` claims it before anything reads it, since a
second copy's recovery would act on the first one's encode. A refused copy brings the first one
forward and exits.

A film is a `ShowScan` too, with `Kind` set to `Film` and its versions as season-0 episodes.
The deck keys shows and films by `ShowScan.Key`: a show's folder name, or `film:` and the film's
name, so a film and a show with one name never share a row, a queue place or a CQ. Old `deck.json`
entries are bare show names and still read as TV. Recovery scans both library roots.

Encode runs the show on the tape, then each show in the queue (`ShowQueue`, saved in
`deck.json`). A queued show is read when its turn comes and gets its own settings snapshot and
engine, so its CQ can change until then. The episode percent and Show left count every step,
weighted by `PhaseRates`, which learn this machine's speeds and are saved in `rates.json`.

Startup order matters: `StartAsync` runs journal recovery, then opens first-run setup or scans
the library, and Encode stays off until recovery ends and while setup or its tour is up. Setup
runs when settings name no library, or when it was quit before the originals choice. The trial
run after it stops after one episode (`EncodeQueue.StopAfterFirst`). Each run takes a snapshot of the settings, so the Quality row and the
service panel lock while an encode runs.
