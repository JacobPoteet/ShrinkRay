using ShrinkRay.App.Services;
using ShrinkRay.App.ViewModels;
using ShrinkRay.Core.Library;
using ShrinkRay.Core.Pipeline;
using ShrinkRay.Core.Swap;
using ShrinkRay.Core.Verification;
using ShrinkRay.Theme;
using ShrinkRay.Theme.Controls;

namespace ShrinkRay.App.Tests;

public class MainViewModelTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private static DeckRig Library()
    {
        var rig = new DeckRig();
        rig.Add("Scrubs", 1, 1);
        rig.Add("Scrubs", 1, 2);
        rig.Add("Scrubs", 2, 1, size: 2 * DeckRig.Gigabyte);
        rig.Add("Bluey", 1, 1, size: DeckRig.Gigabyte / 2);
        rig.Add("Severance", 1, 1, codec: "hevc");
        rig.Add("Community", 1, 1, codec: "hevc");
        rig.Ledger.Record(new LedgerEntry(DeckRig.Episode("Community", 1, 1), 2 * DeckRig.Gigabyte, DeckRig.Gigabyte, 28, DateTimeOffset.UnixEpoch));
        return rig;
    }

    // ---- Startup and scan ----

    [Fact]
    public async Task Startup_runs_recovery_before_the_library_scan()
    {
        var rig = Library();
        var vm = rig.Create();

        await vm.StartAsync();

        Assert.Equal("recover", rig.Log.First());
        Assert.NotEmpty(rig.Disk.Listed);
        Assert.Equal("", vm.AttentionDetail);
        Assert.Equal("No show", vm.RunLamp.Label);
    }

    [Fact]
    public async Task Encode_stays_off_until_recovery_finishes()
    {
        var rig = Library();
        var gate = new TaskCompletionSource<IReadOnlyList<RecoveryAction>>();
        var vm = new MainViewModel(new DeckServices
        {
            Disk = rig.Disk,
            Probe = rig.Probe,
            Cache = new ProbeCache(),
            Journal = rig.Journal,
            Ledger = rig.Ledger,
            CreateRunner = _ => rig.Runner,
            Recover = (_, _) => gate.Task,
            DirectoryExists = rig.Disk.DirectoryExists,
        }, rig.Settings, new DeckPreferences { LastShow = "Scrubs" });

        var start = vm.StartAsync();
        Assert.Equal("RECOVERY CHECK...", vm.MonitorMessage);
        Assert.Equal("Recovery check", vm.RunLamp.Label);
        Assert.False(vm.EncodeCommand.CanExecute(null));
        Assert.Empty(rig.Disk.Listed);

        gate.SetResult([new RecoveryAction(@"X:\TV\a.mkv", RecoveryKind.RolledBack, "x"), new RecoveryAction(@"X:\TV\b.mkv", RecoveryKind.NeedsReview, "y")]);
        await start.WaitAsync(Timeout);

        // Recovery that needs a look shows through the header lamp; the fixed file needs no word.
        Assert.Equal("Needs attention", vm.RunLamp.Label);
        Assert.Contains("1 file to review", vm.AttentionDetail);
        Assert.DoesNotContain("fixed", vm.AttentionDetail, StringComparison.OrdinalIgnoreCase);
        Assert.True(vm.EncodeCommand.CanExecute(null));
    }

    [Fact]
    public async Task Monitor_lists_candidates_and_hides_hevc_and_shrunk_shows()
    {
        var vm = Library().Create();

        await vm.StartAsync();

        Assert.Equal(["BLUEY", "SCRUBS"], vm.Shows.Select(s => s.Name));
        Assert.Equal(["X:\\TV", "2 to shrink", "Hidden: 1 already shrunk, 1 already HEVC"], vm.LibraryTooltip.Split('\n'));
        Assert.Equal("", vm.MonitorMessage);
        Assert.Equal("0.5", vm.Shows[0].SizeText);
    }

    [Fact]
    public async Task A_show_row_keeps_its_detail_for_the_tooltip_and_leaves_gb_off_the_pixel_font()
    {
        var vm = Library().Create();
        await vm.StartAsync();

        var row = vm.Shows.Single(s => s.FolderName == "Scrubs");

        var lines = row.Detail.Split('\n');
        Assert.Equal("2 seasons, 3 episodes", lines[0]);
        Assert.StartsWith("H.264, 3 to do", lines[1]);
        Assert.Equal("Saves about 2.6 of 4.0 GB at CQ 28", lines[2]);
        Assert.DoesNotContain("GB", row.SizeText);
        Assert.StartsWith("Scrubs, 4.0 gigabytes. 2 seasons", row.AutomationName);
    }

    [Fact]
    public async Task No_library_says_so_on_the_monitor()
    {
        var rig = Library();
        rig.Settings.LibraryRoot = "";
        rig.Settings.FirstRunCompleted = true; // Past setup, with the library setting cleared.
        var vm = rig.Create();

        await vm.StartAsync();

        Assert.Empty(vm.Shows);
        Assert.Equal("NO LIBRARY. OPEN SETUP", vm.MonitorMessage);
        Assert.Equal(LampState.Off, vm.LibraryLamp.State);
        Assert.Equal("No library", vm.RunLamp.Label);
    }

    [Fact]
    public async Task An_empty_scratch_setting_takes_the_default_folder()
    {
        var rig = Library();
        rig.Settings.ScratchFolder = "";
        var vm = rig.Create();
        var shown = vm.ScratchFolder;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.ScratchFolder))
            {
                shown = vm.ScratchFolder;
            }
        };

        await vm.StartAsync();

        // The window reads the folder before the start, so the default has to announce itself.
        Assert.Equal(@"C:\Default\Scratch", shown);
        Assert.Equal(@"C:\Default\Scratch", rig.Settings.ScratchFolder);
        Assert.True(rig.SettingsSaves > 0);
    }

    // ---- Tape ----

    [Fact]
    public async Task Load_tape_fills_the_deck_seasons_and_track_list()
    {
        var rig = Library();
        var vm = rig.Create();
        await vm.StartAsync();
        Assert.False(vm.IsTapeLoaded);

        vm.SelectedShow = vm.Shows.Single(s => s.FolderName == "Scrubs");

        Assert.True(vm.IsTapeLoaded);
        Assert.Equal("SCRUBS", vm.LabelTitle);
        Assert.Equal("S01E01", vm.LabelEpisode);
        Assert.Equal("Title 1", vm.LabelEpisodeTitle);
        Assert.Equal("H.264", vm.SourceCaption);
        Assert.Equal("HEVC", vm.OutputCaption);
        Assert.Equal("Ready", vm.RunLamp.Label);
        Assert.Equal(["S1", "S2"], vm.Seasons.Select(s => s.Label));
        Assert.True(vm.Seasons[0].IsSelected);
        Assert.Equal(["S01E01", "S01E02"], vm.Tracks.Select(t => t.Code));
        Assert.All(vm.Tracks, t => Assert.Equal("", t.StatusText));
        Assert.Equal("1.00", vm.Tracks[0].SizeText);
        Assert.Equal("*", vm.Shows.Single(s => s.FolderName == "Scrubs").Mark);
        Assert.Equal("Scrubs", rig.SavedPreferences?.LastShow);
        Assert.Equal(1, vm.SourcePack);
    }

    [Fact]
    public async Task Choosing_a_season_chip_swaps_the_track_list()
    {
        var vm = await Library().StartedWith("Scrubs");

        vm.Seasons[1].IsSelected = true;

        Assert.Equal(2, vm.SelectedSeason);
        Assert.Equal(["S02E01"], vm.Tracks.Select(t => t.Code));
        Assert.False(vm.Seasons[0].IsSelected);
    }

    [Fact]
    public async Task Picking_another_show_while_idle_loads_it()
    {
        var rig = Library();
        var vm = await rig.StartedWith("Scrubs");

        vm.SelectedShow = vm.Shows.Single(s => s.FolderName == "Bluey");

        Assert.Equal("Bluey", vm.LoadedName);
        Assert.Equal(["S01E01"], vm.Tracks.Select(t => t.Code));
        Assert.Equal("Bluey", rig.SavedPreferences?.LastShow);
        Assert.False(vm.Shows.Single(s => s.FolderName == "Scrubs").IsLoaded);
    }

    [Fact]
    public async Task Picking_another_show_during_an_encode_leaves_the_deck_alone()
    {
        var rig = Library();
        var first = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.Hold[first] = new TaskCompletionSource();
        var vm = await rig.StartedWith("Scrubs");
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();

        vm.SelectedShow = vm.Shows.Single(s => s.FolderName == "Bluey");

        // The tape stays on Scrubs. The cursor stays on Bluey, which the track list shows for viewing.
        Assert.Equal("Scrubs", vm.LoadedName);
        Assert.Equal("Bluey", vm.SelectedShow?.FolderName);
        Assert.True(vm.IsBrowsing);
        Assert.Equal("Scrubs", rig.SavedPreferences?.LastShow ?? "Scrubs");
        rig.Runner.Hold[first].SetResult();
        await vm.CurrentRun.WaitAsync(Timeout);
    }

    [Fact]
    public async Task Earlier_results_show_on_the_track_list()
    {
        var rig = Library();
        var kept = DeckRig.Episode("Scrubs", 1, 2);
        rig.Journal.Record(kept, SwapState.Queued);
        rig.Journal.Record(kept, SwapState.CopiedToScratch);
        rig.Journal.Record(kept, SwapState.Encoded);
        rig.Journal.Record(kept, SwapState.Verified);
        rig.Journal.Record(kept, SwapState.KeptOriginal, "Saves 9%, below the 15% minimum");

        var vm = await rig.StartedWith("Scrubs");

        var track = vm.Tracks.Single(t => t.Path == kept);
        Assert.Equal(TrackKind.Kept, track.Kind);
        Assert.Equal("Saves 9%, below the 15% minimum", track.Detail);
    }

    [Fact]
    public async Task Turning_replacing_back_on_queues_the_episodes_kept_while_it_was_off()
    {
        var rig = Library();
        rig.Settings.ReplaceOriginals = false;
        var kept = DeckRig.Episode("Scrubs", 1, 2);
        foreach (var state in new[] { SwapState.Queued, SwapState.CopiedToScratch, SwapState.Encoded, SwapState.Verified })
        {
            rig.Journal.Record(kept, state);
        }

        rig.Journal.Record(kept, SwapState.KeptOriginal, EpisodePipeline.ReplaceOffReason + " The verified encode is in scratch.",
            rig.Disk.Stamp(kept));
        var vm = await rig.StartedWith("Scrubs");
        Assert.Equal(TrackKind.Kept, vm.Tracks.Single(t => t.Path == kept).Kind);

        vm.ReplaceOriginals = true;

        Assert.True(vm.Tracks.Single(t => t.Path == kept).IsQueueable);
        Assert.Equal("Scrubs", vm.LoadedName);
    }

    [Fact]
    public async Task A_file_that_changed_during_its_run_reads_changed_and_stays_queued()
    {
        var rig = Library();
        var vm = await rig.StartedWith("Scrubs");
        var changed = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.Results[changed] = new PipelineResult(PipelineOutcome.SourceChanged, SwapExecutor.SourceChangedReason);

        vm.EncodeCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(Timeout);

        // The run ends on the show's last season, so open the first again.
        vm.Seasons.Single(s => s.Number == 1).IsSelected = true;
        var track = vm.Tracks.Single(t => t.Path == changed);
        Assert.Equal(TrackKind.Queued, track.Kind);
        Assert.Equal("CHANGED", track.StatusText);
        Assert.Equal(SwapExecutor.SourceChangedReason, track.Detail);
    }

    [Fact]
    public async Task An_episode_skipped_or_stopped_last_time_reads_queued_not_failed()
    {
        var rig = Library();
        var stopped = DeckRig.Episode("Scrubs", 1, 2);
        rig.Journal.Record(stopped, SwapState.Queued);
        rig.Journal.Record(stopped, SwapState.CopiedToScratch);
        rig.Journal.Record(stopped, SwapState.Encoded);
        rig.Journal.Record(stopped, SwapState.Cancelled, EpisodePipeline.CancelledReason);

        var vm = await rig.StartedWith("Scrubs");

        var track = vm.Tracks.Single(t => t.Path == stopped);
        Assert.Equal(TrackKind.Queued, track.Kind);
        Assert.Equal("", track.StatusText);
        Assert.True(track.IsQueueable);
    }

    // ---- Quality ----

    [Fact]
    public async Task Choosing_a_quality_saves_a_cq_override_for_the_loaded_show()
    {
        var rig = Library();
        var vm = await rig.StartedWith("Scrubs");
        Assert.Equal(28, vm.Cq);
        var saves = rig.SettingsSaves;

        vm.CqChips[MainViewModel.CqDetents.ToList().IndexOf(24)].IsSelected = true;

        Assert.Equal(24, rig.Settings.ShowCqOverrides["scrubs"]);
        Assert.True(rig.SettingsSaves > saves);
        Assert.Equal("Est \u221242% per ep", vm.EstimateText);
        Assert.Equal("Scrubs \u00b7 Est \u221242% per ep", vm.CqCaption);
        Assert.Equal([false, false, true, false, false, false], vm.CqChips.Select(c => c.IsSelected));
        Assert.Contains("CQ 24", vm.Shows.Single(s => s.FolderName == "Scrubs").Detail);

        vm.CqIndex = MainViewModel.CqDetents.ToList().IndexOf(28);
        Assert.False(rig.Settings.ShowCqOverrides.ContainsKey("Scrubs"));
    }

    [Fact]
    public async Task Loading_a_show_selects_its_override_on_the_quality_chips()
    {
        var rig = Library();
        rig.Settings.ShowCqOverrides["Scrubs"] = 25;

        var vm = await rig.StartedWith("Scrubs");

        Assert.Equal(26, vm.Cq);
        Assert.True(vm.CqChips[MainViewModel.CqDetents.ToList().IndexOf(26)].IsSelected);
    }

    [Fact]
    public async Task The_recommended_quality_is_marked_on_its_chip()
    {
        var rig = Library();
        var vm = await rig.StartedWith("Scrubs");
        var recommended = MainViewModel.CqDetents.ToList().IndexOf(ShrinkRay.Core.Settings.ShrinkRaySettings.DefaultCq);

        Assert.Equal(recommended, vm.RecommendedCqIndex);
        Assert.Equal("28 \u00b7 REC", vm.CqChips[recommended].Label);
        Assert.Equal("Quality 28, recommended", vm.CqChips[recommended].AutomationName);
        Assert.Equal(["20", "22", "24", "26", "28 \u00b7 REC", "30"], vm.CqChips.Select(c => c.Label));
        Assert.False(vm.HasCqOverride);

        vm.CqChips[MainViewModel.CqDetents.ToList().IndexOf(26)].IsSelected = true;

        Assert.True(vm.HasCqOverride);
        Assert.Equal("28 \u00b7 REC", vm.CqChips[recommended].Label);
    }

    [Fact]
    public async Task Choosing_the_recommended_quality_clears_the_show_override()
    {
        var rig = Library();
        rig.Settings.ShowCqOverrides["Scrubs"] = 26;
        rig.Settings.ShowCqOverrides["Bluey"] = 22;
        var vm = await rig.StartedWith("Scrubs");
        var saves = rig.SettingsSaves;

        vm.CqChips[vm.RecommendedCqIndex].IsSelected = true;

        Assert.False(rig.Settings.ShowCqOverrides.ContainsKey("Scrubs"));
        Assert.Equal(22, rig.Settings.ShowCqOverrides["Bluey"]);
        Assert.True(rig.SettingsSaves > saves);
        Assert.Equal(28, vm.Cq);
        Assert.False(vm.HasCqOverride);
    }

    [Fact]
    public async Task Quality_is_locked_while_encoding_and_with_no_show_loaded()
    {
        var rig = Library();
        var first = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.Hold[first] = new TaskCompletionSource();
        var idle = rig.Create();
        await idle.StartAsync();
        Assert.False(idle.CanEditQuality);
        Assert.Equal("Pick a show to set its quality", idle.CqCaption);

        var vm = await rig.StartedWith("Scrubs");
        Assert.True(vm.CanEditQuality);
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();

        Assert.False(vm.CanEditQuality);
        rig.Runner.Hold[first].SetResult();
        await vm.CurrentRun.WaitAsync(Timeout);
        Assert.True(vm.CanEditQuality);
    }

    // ---- Encode ----

    [Fact]
    public async Task Encode_runs_every_queued_episode_and_counts_the_space()
    {
        var rig = Library();
        var vm = await rig.StartedWith("Scrubs");

        vm.EncodeCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(Timeout);
        vm.Seasons[0].IsSelected = true;

        Assert.Equal([DeckRig.Episode("Scrubs", 1, 1), DeckRig.Episode("Scrubs", 1, 2), DeckRig.Episode("Scrubs", 2, 1)], rig.Runner.Ran);
        Assert.False(vm.IsEncoding);
        Assert.All(vm.Tracks, t => Assert.Equal(TrackKind.Shrunk, t.Kind));
        Assert.Equal("\u221264%", vm.Tracks[0].StatusText);
        Assert.Equal("0.36", vm.Tracks[0].SizeText);
        Assert.Equal("  2.6", vm.SavedDigits);
        Assert.Equal("4.0 GB \u2192 1.4 GB, 3 of 3 shrunk", vm.SizeCaption);
        Assert.Equal("1.4 GB", vm.SizeAfterText);
        Assert.Equal(0.36, vm.AfterFraction, 3);
        Assert.Equal(640_000_000, rig.Ledger.Get(DeckRig.Episode("Scrubs", 1, 1))!.SavedBytes);
    }

    [Fact]
    public async Task Lifetime_counter_starts_from_the_ledger_and_grows_as_episodes_finish()
    {
        var rig = Library();
        var vm = await rig.StartedWith("Scrubs");
        var changed = new System.Collections.Concurrent.ConcurrentQueue<string?>();
        vm.PropertyChanged += (_, e) => changed.Enqueue(e.PropertyName);

        // Community is already in the ledger at 1 GB saved.
        Assert.Equal(DeckRig.Gigabyte, vm.LifetimeSavedBytes);
        Assert.Equal("  1.0", vm.LifetimeSavedDigits);
        Assert.Equal("GB", vm.LifetimeSavedUnit);

        vm.EncodeCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(Timeout);

        // Scrubs gives back 2.6 GB on top.
        Assert.Equal("  3.6", vm.LifetimeSavedDigits);
        Assert.Equal(3_560_000_000, vm.LifetimeSavedBytes);
        Assert.Contains(nameof(MainViewModel.LifetimeSavedDigits), changed);
    }

    [Fact]
    public async Task Lifetime_counter_does_not_move_when_an_episode_keeps_its_original()
    {
        var rig = Library();
        var vm = await rig.StartedWith("Scrubs");
        var kept = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.Results[kept] = new PipelineResult(PipelineOutcome.KeptOriginal, "Saves 9%");
        var before = vm.LifetimeSavedBytes;

        vm.EncodeCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(Timeout);

        // The other two episodes save 0.64 GB and 1.28 GB; the kept one adds nothing.
        Assert.Equal(before + 1_920_000_000, vm.LifetimeSavedBytes);
    }

    [Fact]
    public async Task Lifetime_counter_switches_to_terabytes_past_a_thousand_gigabytes()
    {
        var rig = Library();
        rig.Ledger.Record(new LedgerEntry(DeckRig.Episode("Gone", 1, 1), 5_000 * DeckRig.Gigabyte, 3_660 * DeckRig.Gigabyte, 24, DateTimeOffset.UnixEpoch));
        var vm = await rig.StartedWith("Scrubs");

        Assert.Equal("TB", vm.LifetimeSavedUnit);
        Assert.Equal(" 1.34", vm.LifetimeSavedDigits);
        Assert.Contains("terabytes", vm.LifetimeSavedName);
    }

    [Fact]
    public async Task Encode_hands_the_runner_a_snapshot_of_the_settings()
    {
        var rig = Library();
        var vm = await rig.StartedWith("Scrubs");
        vm.CqIndex = MainViewModel.CqDetents.ToList().IndexOf(24);

        vm.EncodeCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(Timeout);

        var snapshot = Assert.Single(rig.RunSettings);
        Assert.NotSame(rig.Settings, snapshot);
        Assert.Equal(24, snapshot.CqForShow("Scrubs"));
    }

    [Fact]
    public async Task Kept_and_failed_results_show_on_their_tracks()
    {
        var rig = Library();
        var kept = DeckRig.Episode("Scrubs", 1, 1);
        var failed = DeckRig.Episode("Scrubs", 1, 2);
        rig.Runner.Results[kept] = new PipelineResult(PipelineOutcome.KeptOriginal, "Saves 9%",
            new VerificationResult(VerificationOutcome.KeepOriginal, ["Saves 9%"], 0.09));
        rig.Runner.Results[failed] = new PipelineResult(PipelineOutcome.Failed, "Full decode reported errors");
        var vm = await rig.StartedWith("Scrubs");

        vm.EncodeCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(Timeout);
        vm.Seasons[0].IsSelected = true;

        Assert.Equal("KEPT", vm.Tracks[0].StatusText);
        Assert.Contains("9%", vm.Tracks[0].Detail);
        Assert.Equal("FAILED", vm.Tracks[1].StatusText);
        Assert.Equal("Full decode reported errors", vm.Tracks[1].Detail);
        Assert.Null(rig.Ledger.Get(kept));
    }

    [Fact]
    public async Task A_failure_in_the_run_shows_its_reason_on_the_row_and_the_monitor()
    {
        var rig = Library();
        var failed = DeckRig.Episode("Scrubs", 1, 2);
        rig.Runner.Results[failed] = new PipelineResult(PipelineOutcome.Failed, "Subtitle streams: expected 2, output has 3; Duration missing from the source or the output");
        var vm = await rig.StartedWith("Scrubs");
        Assert.Equal("", vm.LastFailureText);

        vm.EncodeCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(Timeout);
        vm.Seasons[0].IsSelected = true;

        var track = vm.Tracks.Single(t => t.Path == failed);
        Assert.Equal("FAILED", track.StatusText);
        Assert.Equal("Subtitle streams: expected 2, output has 3; Duration missing from the source or the output", track.Detail);
        Assert.Equal("LAST FAIL S01E02 · SUBTITLE STREAMS: EXPECTED 2, OUTPUT HAS 3; DURATION MISSING FROM THE SOURCE OR THE OUTPUT", vm.LastFailureText);
        Assert.StartsWith("S01E02: Subtitle streams", vm.LastFailureDetail);
    }

    [Fact]
    public async Task After_a_restart_failed_episodes_show_the_journal_reason_and_the_latest_one_is_on_the_monitor()
    {
        var rig = Library();
        var older = DeckRig.Episode("Scrubs", 1, 1);
        var newer = DeckRig.Episode("Scrubs", 2, 1);
        rig.Store.Append(new JournalEntry(new DateTimeOffset(2026, 11, 20, 1, 0, 0, TimeSpan.Zero), older, SwapState.Queued));
        rig.Store.Append(new JournalEntry(new DateTimeOffset(2026, 11, 20, 1, 5, 0, TimeSpan.Zero), older, SwapState.Failed, "HandBrakeCLI exited with code 3"));
        rig.Store.Append(new JournalEntry(new DateTimeOffset(2026, 11, 21, 1, 0, 0, TimeSpan.Zero), newer, SwapState.Queued));
        rig.Store.Append(new JournalEntry(new DateTimeOffset(2026, 11, 21, 1, 9, 0, TimeSpan.Zero), newer, SwapState.Failed, "Audio streams: expected 2, output has 1"));
        rig.ReopenJournal();

        var vm = await rig.StartedWith("Scrubs");

        Assert.Equal("FAILED", vm.Tracks.Single(t => t.Path == older).StatusText);
        Assert.Equal("HandBrakeCLI exited with code 3", vm.Tracks.Single(t => t.Path == older).Detail);
        Assert.Equal("LAST FAIL S02E01 · AUDIO STREAMS: EXPECTED 2, OUTPUT HAS 1", vm.LastFailureText);

        // Running the show again clears the line once the failed episodes go through.
        vm.EncodeCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(Timeout);
        Assert.Equal("", vm.LastFailureText);
    }

    [Fact]
    public async Task A_row_leaves_off_everything_it_does_not_need_and_keeps_the_rest_for_screen_readers()
    {
        var rig = Library();
        var kept = DeckRig.Episode("Scrubs", 1, 1);
        var failed = DeckRig.Episode("Scrubs", 1, 2);
        rig.Runner.Results[kept] = new PipelineResult(PipelineOutcome.KeptOriginal, "Saves 9%, below the 15% minimum");
        rig.Runner.Results[failed] = new PipelineResult(PipelineOutcome.Failed, "Full decode reported errors");
        var vm = await rig.StartedWith("Scrubs");
        Assert.Equal("S01E01, Title 1, 1.00 gigabytes, queued", vm.Tracks[0].AutomationName);

        vm.EncodeCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(Timeout);
        vm.Seasons[0].IsSelected = true;
        vm.Seasons[1].IsSelected = true;
        Assert.Equal("\u221264%", vm.Tracks[0].StatusText);
        Assert.Equal("S02E01, Title 1, 0.72 gigabytes, shrunk, \u221264%", vm.Tracks[0].AutomationName);
        vm.Seasons[0].IsSelected = true;

        Assert.Equal("KEPT", vm.Tracks[0].StatusText);
        Assert.Equal("S01E01, Title 1, 1.00 gigabytes, kept the original. Saves 9%, below the 15% minimum", vm.Tracks[0].AutomationName);
        Assert.Equal("FAILED", vm.Tracks[1].StatusText);
        Assert.EndsWith("failed. Full decode reported errors", vm.Tracks[1].AutomationName);
    }

    [Fact]
    public async Task While_encoding_the_deck_shows_the_episode_and_locks_the_tape()
    {
        var rig = Library();
        var first = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.Hold[first] = new TaskCompletionSource();
        var vm = await rig.StartedWith("Scrubs");

        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();

        Assert.True(vm.IsEncoding);
        Assert.True(vm.IsSpinning);
        Assert.Equal("S01E01", vm.EpisodeDigits);
        var percent = ScriptedRunner.Percent(ScriptedRunner.Timing.Fraction(EpisodePhase.Encoding, 0.5));
        Assert.Equal(percent, vm.PercentDigits);
        Assert.Equal("170", vm.FpsDigits);
        Assert.Equal("11:00", vm.TapeTimeDigits);
        Assert.Equal("/ 22:00", vm.TapeTotalText);
        Assert.Equal("S01E01, encoding 50%, 170 frames per second, 11:00 / 22:00", vm.EpisodeDetail);
        Assert.Equal($"Episode {percent.Trim()} percent", vm.EpisodeCounterName);
        Assert.Equal(0.5, vm.SourcePack);
        Assert.Equal(LampState.Red, vm.EncodeLamp);
        Assert.Equal("Encoding", vm.RunLamp.Label);
        Assert.Equal(TrackKind.Encoding, vm.Tracks[0].Kind);

        // The episode readout owns the percent; the row says what it is doing.
        Assert.Equal("ENCODING", vm.Tracks[0].StatusText);
        Assert.Contains("encoding, 39 percent", vm.Tracks[0].AutomationName);
        Assert.Equal(LampState.Active, vm.Seasons[0].Lamp);
        Assert.False(vm.CanEditQuality);

        // The start-of-run figure holds: the fresh estimate is under 3 minutes off, so it does not move.
        Assert.Equal((" 0", "16"), (vm.ShowLeftHourDigits, vm.ShowLeftMinuteDigits));
        Assert.False(vm.DropFolder(DeckRig.Root + @"\Bluey"));

        rig.Runner.Hold[first].SetResult();
        await vm.CurrentRun.WaitAsync(Timeout);
        Assert.Equal("------", vm.EpisodeDigits);
        Assert.False(vm.IsSpinning);
    }

    [Fact]
    public async Task Pause_holds_the_tools_and_encode_resumes()
    {
        var rig = Library();
        var first = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.Hold[first] = new TaskCompletionSource();
        var vm = await rig.StartedWith("Scrubs");
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();

        vm.PauseCommand.Execute(null);
        Assert.True(vm.IsPaused);
        Assert.True(rig.Gate.IsPaused);
        Assert.False(vm.IsSpinning);
        Assert.Equal(LampState.Off, vm.EncodeLamp);
        Assert.Equal("Paused", vm.RunLamp.Label);

        vm.EncodeCommand.Execute(null);
        Assert.False(vm.IsPaused);
        Assert.False(rig.Gate.IsPaused);

        rig.Runner.Hold[first].SetResult();
        await vm.CurrentRun.WaitAsync(Timeout);
    }

    [Fact]
    public async Task Stop_puts_the_episode_back_in_the_queue()
    {
        var rig = Library();
        var first = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.Hold[first] = new TaskCompletionSource();
        var vm = await rig.StartedWith("Scrubs");
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();

        vm.StopCommand.Execute(null);
        vm.StopNowCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(Timeout);

        Assert.Single(rig.Runner.Ran);
        Assert.Equal(TrackKind.Queued, vm.Tracks[0].Kind);
        Assert.False(vm.IsEncoding);
    }

    [Fact]
    public async Task Skip_moves_on_and_marks_the_episode_skipped()
    {
        var rig = Library();
        var first = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.Hold[first] = new TaskCompletionSource();
        var vm = await rig.StartedWith("Scrubs");
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();

        vm.SkipCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(Timeout);
        vm.Seasons[0].IsSelected = true;

        Assert.Equal(3, rig.Runner.Ran.Count);
        Assert.Equal("SKIPPED", vm.Tracks[0].StatusText);
        Assert.Equal(TrackKind.Shrunk, vm.Tracks[1].Kind);
    }

    [Fact]
    public async Task Encode_with_nothing_queued_says_so()
    {
        var rig = Library();
        var vm = await rig.StartedWith("Scrubs");
        vm.EncodeCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(Timeout);

        vm.EncodeCommand.Execute(null);

        Assert.False(vm.IsEncoding);
        Assert.Equal("Nothing left to encode in this show.", vm.Notice);
        Assert.Equal("NOTHING LEFT TO ENCODE IN THIS SHOW.", vm.MonitorNotice);
    }

    [Fact]
    public async Task Tick_reads_the_bitrate_from_the_growing_output_file()
    {
        var rig = Library();
        var first = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.Hold[first] = new TaskCompletionSource();
        var vm = await rig.StartedWith("Scrubs");
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();
        var output = Path.Combine(EpisodePipeline.WorkFolder(@"C:\Scratch", first), "encoded.mkv");

        rig.Sizes[output] = 0;
        vm.Tick();
        Assert.Equal(0, vm.BitrateMbps);

        // Half of a 1320-second episode is 660 seconds; 165 MB over that averages 2 Mbps.
        rig.Sizes[output] = 165_000_000;
        vm.Tick();
        Assert.Equal(2.0, vm.BitrateMbps, 2);

        // A burst far past the scale pins the needle at the top rather than off it.
        rig.Sizes[output] = 2_000_000_000;
        vm.Tick();
        Assert.Equal(MainViewModel.MaxMbps, vm.BitrateMbps);

        rig.Runner.Hold[first].SetResult();
        await vm.CurrentRun.WaitAsync(Timeout);
        Assert.Equal(0, vm.BitrateMbps);
    }

    [Fact]
    public async Task The_run_lamp_follows_the_reported_phase_while_the_percent_counts_the_whole_episode()
    {
        var rig = Library();
        var first = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.Hold[first] = new TaskCompletionSource();
        var vm = await rig.StartedWith("Scrubs");
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();
        var timing = ScriptedRunner.Timing;
        Assert.Equal("Encoding", vm.RunLamp.Label);
        Assert.Equal(ScriptedRunner.Percent(timing.Fraction(EpisodePhase.Encoding, 0.5)), vm.PercentDigits);
        Assert.Equal("ENCODING", vm.Tracks[0].StatusText);
        Assert.Contains("encoding 50%", vm.EpisodeDetail);

        rig.Runner.Report(EpisodePhase.Verifying);
        Assert.Equal("Checking", vm.RunLamp.Label);
        Assert.Equal("  0", vm.FpsDigits);
        Assert.Equal(ScriptedRunner.Percent(timing.Fraction(EpisodePhase.Verifying, 0)), vm.PercentDigits);
        Assert.Equal(0, vm.SourcePack);

        rig.Runner.Report(EpisodePhase.Verifying, 0.5);
        Assert.Equal(ScriptedRunner.Percent(timing.Fraction(EpisodePhase.Verifying, 0.5)), vm.PercentDigits);
        Assert.Contains("checking 50%", vm.EpisodeDetail);

        rig.Runner.Report(EpisodePhase.Uploading);
        Assert.Equal("Uploading", vm.RunLamp.Label);
        rig.Runner.Report(EpisodePhase.Swapping);
        Assert.Equal("Swapping", vm.RunLamp.Label);
        Assert.Equal("99.9", vm.PercentDigits);
        Assert.Contains("encoding, 99 percent", vm.Tracks[0].AutomationName);

        rig.Runner.Hold[first].SetResult();
        await vm.CurrentRun.WaitAsync(Timeout);
        Assert.Equal("Ready", vm.RunLamp.Label);
    }

    [Fact]
    public async Task The_percent_only_moves_forward_from_the_copy_to_the_swap()
    {
        var rig = Library();
        var first = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.HoldAtStart = true;
        rig.Runner.Hold[first] = new TaskCompletionSource();
        var vm = await rig.StartedWith("Scrubs");
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();
        var seen = new List<double> { vm.EpisodeFraction };
        void Note() => seen.Add(vm.EpisodeFraction);

        rig.Runner.Report(EpisodePhase.Copying);
        Note();
        rig.Runner.Report(EpisodePhase.Copying, 0.4);
        Note();

        // The reels, the tape time and the output size wait while the copy counts.
        Assert.Equal(ScriptedRunner.Percent(ScriptedRunner.Timing.Fraction(EpisodePhase.Copying, 0.4)), vm.PercentDigits);
        Assert.Equal(0, vm.OutputPack);
        Assert.Equal(1, vm.SourcePack);
        Assert.Equal(" 0:00", vm.TapeTimeDigits);

        // The row keeps the original's size until the smaller file takes its place.
        Assert.Equal("1.00", vm.Tracks[0].SizeText);
        Assert.EndsWith("0.00 GB so far", vm.OutputDetail);

        rig.Runner.Report(EpisodePhase.Copying, 1);
        Note();
        foreach (var percent in new[] { 0.0, 50, 100 })
        {
            rig.Runner.Report(percent);
            Note();
        }

        var wound = vm.OutputPack;
        var size = vm.Tracks[0].SizeText;
        rig.Runner.Report(EpisodePhase.Verifying);
        Note();
        rig.Runner.Report(EpisodePhase.Verifying, 1);
        Note();
        rig.Runner.Report(EpisodePhase.Uploading);
        Note();
        rig.Runner.Report(EpisodePhase.Uploading, 0.4);
        Note();

        // Past the encode the reels stay wound and the row still shows the original's size.
        Assert.True(wound > 0);
        Assert.Equal(wound, vm.OutputPack);
        Assert.Equal(size, vm.Tracks[0].SizeText);
        Assert.Equal("22:00", vm.TapeTimeDigits);
        rig.Runner.Report(EpisodePhase.Swapping);
        Note();

        Assert.Equal(0, seen[0]);
        Assert.Equal(1, seen[^1]);
        Assert.Equal(seen.Order(), seen);

        rig.Runner.Hold[first].SetResult();
        await vm.CurrentRun.WaitAsync(Timeout);
    }

    [Fact]
    public async Task The_needle_keeps_the_encodes_bitrate_during_the_check_and_upload()
    {
        var rig = Library();
        var first = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.Hold[first] = new TaskCompletionSource();
        var vm = await rig.StartedWith("Scrubs");
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();

        rig.Runner.Report(EpisodePhase.Verifying);
        var encoded = Path.Combine(EpisodePipeline.WorkFolder(@"C:\Scratch", first), "encoded.mkv");
        rig.Sizes[encoded] = 165_000_000;
        vm.Tick();
        Assert.Equal(1.0, vm.BitrateMbps, 2);

        rig.Runner.Report(EpisodePhase.Uploading, 0.4);
        vm.Tick();
        Assert.Equal(1.0, vm.BitrateMbps, 2);

        rig.Runner.Hold[first].SetResult();
        await vm.CurrentRun.WaitAsync(Timeout);
    }

    [Fact]
    public async Task A_finished_episode_teaches_the_rates_and_saves_them()
    {
        var rig = Library();
        var first = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.HoldAtStart = true;
        rig.Runner.Hold[first] = new TaskCompletionSource();
        rig.Runner.Results[first] = new PipelineResult(PipelineOutcome.Replaced, "Replaced",
            new VerificationResult(VerificationOutcome.Pass, [], 0.64));
        var vm = await rig.StartedWith("Scrubs");
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();

        // 33,000 frames encoded in 400 s and checked in 100 s.
        rig.Runner.Report(0.0);
        rig.Now = rig.Now.AddSeconds(400);
        rig.Runner.Report(EpisodePhase.Verifying);
        rig.Now = rig.Now.AddSeconds(100);
        rig.Runner.Hold[first].SetResult();
        await vm.CurrentRun.WaitAsync(Timeout);

        var saved = rig.SavedRates[0];
        Assert.Equal((165 + 82.5) / 2, saved.EncodeFps, 6);
        Assert.Equal((460 + 330.0) / 2, saved.CheckFps, 6);
    }

    [Fact]
    public async Task Show_left_counts_the_copying_checking_and_uploading_too()
    {
        var rig = Library();
        var vm = await rig.StartedWith("Scrubs");
        var other = new[] { 1, 1, 2 }.Sum(gigabytes => EpisodeEstimate.For(33_000, gigabytes * DeckRig.Gigabyte,
            (long)(gigabytes * DeckRig.Gigabyte * SizeEstimate.RatioFor(28)), new PhaseRates()).OtherSeconds);
        var expected = TimeLeftEstimator.RoundForDisplay(SizeEstimate.EncodeTime(99_000) + TimeSpan.FromSeconds(other));

        var shown = (int.Parse(vm.ShowLeftHourDigits.Trim()) * 60) + int.Parse(vm.ShowLeftMinuteDigits);

        Assert.Equal(expected, shown);
        Assert.True(expected > TimeLeftEstimator.RoundForDisplay(SizeEstimate.EncodeTime(99_000)));
    }

    // ---- Closing ----

    [Fact]
    public async Task Closing_while_idle_closes_at_once()
    {
        var rig = Library();
        var vm = await rig.StartedWith("Scrubs");

        Assert.True(vm.RequestClose());
        Assert.False(vm.IsCloseOverlayOpen);
    }

    [Fact]
    public async Task Closing_during_an_encode_asks_and_keep_running_carries_on()
    {
        var rig = Library();
        var first = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.Hold[first] = new TaskCompletionSource();
        var vm = await rig.StartedWith("Scrubs");
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();

        Assert.False(vm.RequestClose());
        Assert.True(vm.IsCloseConfirmOpen);
        Assert.Equal("Stop + close", vm.CloseKeyLabel);
        Assert.Contains("S01E01", vm.CloseText);

        vm.CancelCloseCommand.Execute(null);

        Assert.False(vm.IsCloseOverlayOpen);
        Assert.True(vm.IsEncoding);
        Assert.False(rig.Runner.Tokens[first].IsCancellationRequested);
        Assert.Equal("Encoding", vm.RunLamp.Label);

        // A second close asks again.
        Assert.False(vm.RequestClose());
        Assert.True(vm.IsCloseConfirmOpen);
        vm.CancelCloseCommand.Execute(null);

        rig.Runner.Hold[first].SetResult();
        await vm.CurrentRun.WaitAsync(Timeout);
        Assert.Equal(TrackKind.Shrunk, vm.Tracks[0].Kind);
    }

    [Fact]
    public async Task Confirming_before_the_upload_stops_the_episode_then_closes()
    {
        var rig = Library();
        var first = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.Hold[first] = new TaskCompletionSource();
        var vm = await rig.StartedWith("Scrubs");
        var ready = 0;
        vm.CloseReady += (_, _) => ready++;
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();
        rig.Runner.Report(EpisodePhase.Uploading);

        Assert.False(vm.RequestClose());
        vm.ConfirmCloseCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(Timeout);

        // The Stop path: the episode's token was cancelled, so the real pipeline journals
        // Cancelled and clears scratch, and the track goes back in the queue.
        Assert.True(rig.Runner.Tokens[first].IsCancellationRequested);
        Assert.Single(rig.Runner.Ran);
        Assert.Equal(TrackKind.Queued, vm.Tracks[0].Kind);
        Assert.Equal(1, ready);
        Assert.True(vm.RequestClose());
    }

    [Fact]
    public async Task Confirming_past_the_upload_waits_for_the_swap_then_closes()
    {
        var rig = Library();
        var first = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.Hold[first] = new TaskCompletionSource();
        var vm = await rig.StartedWith("Scrubs");
        var ready = 0;
        vm.CloseReady += (_, _) => ready++;
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();
        rig.Runner.Report(EpisodePhase.Swapping);

        Assert.False(vm.RequestClose());
        Assert.True(vm.IsFinishingSwap);
        Assert.Equal("Finish + close", vm.CloseKeyLabel);
        vm.ConfirmCloseCommand.Execute(null);

        // The swap is left to finish: nothing cancelled it, the deck says so, and the window stays.
        Assert.True(vm.IsClosing);
        Assert.False(rig.Runner.Tokens[first].IsCancellationRequested);
        Assert.Equal("Finishing swap", vm.RunLamp.Label);
        Assert.False(vm.RequestClose());
        Assert.Equal(0, ready);

        rig.Runner.Hold[first].SetResult();
        await vm.CurrentRun.WaitAsync(Timeout);

        Assert.Equal(TrackKind.Shrunk, vm.Tracks[0].Kind);
        Assert.Single(rig.Runner.Ran);
        Assert.Equal(1, ready);
        Assert.True(vm.RequestClose());
    }

    [Fact]
    public async Task A_swap_that_starts_while_the_card_is_open_is_left_to_finish()
    {
        var rig = Library();
        var first = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.Hold[first] = new TaskCompletionSource();
        var vm = await rig.StartedWith("Scrubs");
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();

        Assert.False(vm.RequestClose());
        Assert.Equal("Stop + close", vm.CloseKeyLabel);
        rig.Runner.Report(EpisodePhase.Uploading);
        rig.Runner.Report(EpisodePhase.Swapping);
        Assert.Equal("Finish + close", vm.CloseKeyLabel);

        vm.ConfirmCloseCommand.Execute(null);
        rig.Runner.Hold[first].SetResult();
        await vm.CurrentRun.WaitAsync(Timeout);

        Assert.False(rig.Runner.Tokens[first].IsCancellationRequested);
        Assert.Single(rig.Runner.Ran);
        Assert.True(vm.RequestClose());
    }

    // ---- Encode window ----

    [Fact]
    public async Task Encode_outside_the_window_waits_until_it_opens()
    {
        var rig = Library();
        rig.Settings.EncodeWindowEnabled = true;
        rig.Now = new DateTime(2026, 11, 24, 12, 0, 0);
        var vm = await rig.StartedWith("Scrubs");

        vm.EncodeCommand.Execute(null);
        await WaitForAsync(() => vm.RunLamp.Label == "Waiting for window");
        await Task.Delay(50);
        Assert.Empty(rig.Runner.Ran);

        rig.Now = new DateTime(2026, 11, 24, 23, 0, 0);
        await vm.CurrentRun.WaitAsync(Timeout);

        Assert.Equal(3, rig.Runner.Ran.Count);
    }

    [Fact]
    public async Task A_window_that_closes_mid_episode_finishes_it_and_holds_the_next()
    {
        var rig = Library();
        var first = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.Hold[first] = new TaskCompletionSource();
        rig.Settings.EncodeWindowEnabled = true;
        rig.Now = new DateTime(2026, 11, 24, 6, 50, 0);
        var vm = await rig.StartedWith("Scrubs");
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();

        // 07:00 passes while the first episode encodes. It carries on to its swap.
        rig.Now = new DateTime(2026, 11, 24, 7, 10, 0);
        await Task.Delay(50);
        Assert.Equal(TrackKind.Encoding, vm.Tracks[0].Kind);
        rig.Runner.Hold[first].SetResult();
        await WaitForAsync(() => vm.RunLamp.Label == "Waiting for window");

        Assert.Equal(TrackKind.Shrunk, vm.Tracks[0].Kind);
        Assert.Single(rig.Runner.Ran);

        rig.Now = new DateTime(2026, 11, 24, 23, 0, 0);
        await vm.CurrentRun.WaitAsync(Timeout);
        Assert.Equal(3, rig.Runner.Ran.Count);
    }

    // ---- Settings ----

    [Fact]
    public async Task Replace_originals_saves()
    {
        var rig = Library();
        var vm = await rig.StartedWith("Scrubs");
        var saves = rig.SettingsSaves;

        vm.ReplaceOriginals = false;

        Assert.False(rig.Settings.ReplaceOriginals);
        Assert.False(vm.ReplaceOriginals);
        Assert.True(rig.SettingsSaves > saves);
    }

    [Fact]
    public async Task Window_keys_move_the_times_the_service_panel_shows()
    {
        var rig = Library();
        rig.Settings.EncodeWindowEnabled = true;
        var vm = await rig.StartedWith("Scrubs");
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        var saves = rig.SettingsSaves;

        vm.WindowStartLaterCommand.Execute(null);
        vm.WindowEndEarlierCommand.Execute(null);
        vm.WindowEndEarlierCommand.Execute(null);

        Assert.Equal(new TimeOnly(23, 30), rig.Settings.EncodeWindowStart);
        Assert.Equal(new TimeOnly(6, 0), rig.Settings.EncodeWindowEnd);
        Assert.Equal("23:30", vm.WindowStartText);
        Assert.Equal("06:00", vm.WindowEndText);
        Assert.Equal("23:30 – 06:00", vm.WindowText);
        Assert.Contains(nameof(MainViewModel.WindowStartText), changed);
        Assert.Contains(nameof(MainViewModel.WindowEndText), changed);
        Assert.Contains(nameof(MainViewModel.WindowText), changed);
        Assert.Equal(saves + 3, rig.SettingsSaves);

        for (var i = 0; i < 8; i++)
        {
            vm.WindowEndEarlierCommand.Execute(null);
        }

        Assert.Equal("02:00", vm.WindowEndText);
    }

    [Theory]
    [InlineData("23:00", 1, "23:30")]
    [InlineData("23:30", 1, "00:00")]
    [InlineData("00:00", -1, "23:30")]
    [InlineData("07:00", -1, "06:30")]
    [InlineData("23:10", 1, "23:30")]
    [InlineData("23:10", -1, "23:00")]
    public void Window_times_step_by_half_hours_and_wrap_at_midnight(string from, int direction, string expected)
    {
        var time = TimeOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(expected, MainViewModel.StepTime(time, direction).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Settings_that_shape_a_run_are_locked_while_encoding()
    {
        var rig = Library();
        var first = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.Hold[first] = new TaskCompletionSource();
        var vm = await rig.StartedWith("Scrubs");
        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();

        vm.ReplaceOriginals = false;

        Assert.True(rig.Settings.ReplaceOriginals);
        Assert.False(vm.CanEditSettings);
        Assert.False(vm.ChooseScratchCommand.CanExecute(null));
        Assert.False(vm.WindowStartLaterCommand.CanExecute(null));
        vm.WindowEndLaterCommand.Execute(null);
        Assert.Equal(new TimeOnly(7, 0), rig.Settings.EncodeWindowEnd);
        rig.Runner.Hold[first].SetResult();
        await vm.CurrentRun.WaitAsync(Timeout);
    }

    [Fact]
    public async Task Phosphor_and_chassis_apply_and_persist()
    {
        var rig = Library();
        var vm = rig.Create();
        await vm.StartAsync();

        vm.PhosphorGreen = true;
        vm.ChassisGraphite = true;

        Assert.Equal((Phosphor.Green, Chassis.Graphite), rig.Themes.Last());
        Assert.Equal(Phosphor.Green, rig.SavedPreferences?.Phosphor);
        Assert.Equal(Chassis.Graphite, rig.SavedPreferences?.Chassis);
        Assert.True(vm.PhosphorGreen);
        Assert.False(vm.PhosphorAmber);
    }

    [Fact]
    public async Task Choosing_a_scratch_folder_saves_it()
    {
        var rig = Library();
        var vm = rig.Create();
        await vm.StartAsync();
        rig.PickedFolder = @"D:\Scratch";

        vm.ChooseScratchCommand.Execute(null);

        Assert.Equal(@"D:\Scratch", rig.Settings.ScratchFolder);
        Assert.Equal("Scratch D:", vm.ScratchLamp.Label);
    }

    [Fact]
    public async Task Encode_with_no_scratch_folder_opens_the_service_panel()
    {
        var rig = Library();
        var vm = rig.Create(new DeckPreferences { LastShow = "Scrubs" });
        await vm.StartAsync();
        rig.Settings.ScratchFolder = "";

        vm.EncodeCommand.Execute(null);

        Assert.False(vm.IsEncoding);
        Assert.True(vm.IsSettingsOpen);
        Assert.Empty(rig.Runner.Ran);
    }

    // ---- Header lamp and counters ----

    [Fact]
    public async Task The_header_lamp_names_a_missing_tool_and_the_system_row_lists_every_tool()
    {
        var rig = Library();
        rig.MissingTools.Add(rig.Settings.FfmpegPath);
        var vm = await rig.StartedWith("Scrubs");

        Assert.Equal("ffmpeg missing", vm.RunLamp.Label);
        Assert.Equal(LampState.Active, vm.RunLamp.State);
        Assert.StartsWith("ffmpeg or ffprobe was not found", vm.AttentionDetail);
        Assert.Equal(LampState.Off, vm.FfmpegLamp.State);
        Assert.Equal(LampState.Ok, vm.HandBrakeLamp.State);
        Assert.Equal(5, vm.SystemLamps.Count);
    }

    [Fact]
    public async Task Several_problems_read_needs_attention_and_the_detail_lists_them_all()
    {
        var rig = Library();
        rig.MissingTools.Add(rig.Settings.FfmpegPath);
        rig.MissingTools.Add(rig.Settings.HandBrakeCliPath);
        var vm = await rig.StartedWith("Scrubs");

        Assert.Equal("Needs attention", vm.RunLamp.Label);
        Assert.Equal(2, vm.AttentionDetail.Split('\n').Length);
    }

    [Fact]
    public async Task A_run_overrides_the_attention_word_and_a_finished_run_brings_it_back()
    {
        var rig = Library();
        rig.MissingTools.Add(rig.Settings.FfprobePath);
        var first = DeckRig.Episode("Scrubs", 1, 1);
        rig.Runner.Hold[first] = new TaskCompletionSource();
        var vm = await rig.StartedWith("Scrubs");
        Assert.Equal("ffmpeg missing", vm.RunLamp.Label);

        vm.EncodeCommand.Execute(null);
        await rig.Runner.WaitUntilHeldAsync();
        Assert.Equal("Encoding", vm.RunLamp.Label);
        Assert.Equal(LampState.Red, vm.RunLamp.State);

        rig.Runner.Hold[first].SetResult();
        await vm.CurrentRun.WaitAsync(Timeout);
        Assert.Equal("ffmpeg missing", vm.RunLamp.Label);
    }

    [Fact]
    public async Task The_size_caption_estimates_until_every_episode_is_handled()
    {
        var rig = Library();
        var vm = await rig.StartedWith("Scrubs");

        Assert.Equal("4.0 GB \u2192 ~1.4 GB, 0 of 3 shrunk", vm.SizeCaption);
        Assert.Equal("~1.4 GB", vm.SizeAfterText);
        Assert.Equal(0.36, vm.AfterFraction, 3);
        Assert.Equal("  0.0", vm.SavedDigits);
    }

    [Fact]
    public async Task Show_left_counts_down_the_time_for_the_whole_show()
    {
        var rig = Library();
        var vm = await rig.StartedWith("Scrubs");

        // Three episodes of 33,000 frames at 165 frames per second are 10 minutes of encoding, and
        // copying, checking and uploading them add a little over 5 more.
        Assert.Equal((" 0", "16"), (vm.ShowLeftHourDigits, vm.ShowLeftMinuteDigits));
        Assert.Contains("3 episodes", vm.ShowLeftDetail);

        vm.EncodeCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(Timeout);

        Assert.Equal((" 0", "00"), (vm.ShowLeftHourDigits, vm.ShowLeftMinuteDigits));

        var empty = Library().Create();
        await empty.StartAsync();
        Assert.Equal(("--", "--"), (empty.ShowLeftHourDigits, empty.ShowLeftMinuteDigits));
    }

    // ---- Drag and drop ----

    [Fact]
    public async Task Dropping_a_show_folder_from_the_library_loads_it()
    {
        var vm = Library().Create();
        await vm.StartAsync();

        Assert.True(vm.DropFolder(DeckRig.Root + @"\Bluey"));

        Assert.Equal("Bluey", vm.LoadedName);
    }

    [Fact]
    public async Task Dropping_a_show_from_elsewhere_makes_it_the_library()
    {
        var rig = Library();
        var other = @"Y:\Anime\Frieren\Season 01\Frieren - S01E01 - The Journey's End.mkv";
        rig.Disk.AddFile(other, DeckRig.Gigabyte);
        rig.Probe.Results[other] = rig.Probe.Results[DeckRig.Episode("Scrubs", 1, 1)] with { FileName = other };
        var vm = rig.Create();
        await vm.StartAsync();

        Assert.True(vm.DropFolder(@"Y:\Anime\Frieren\Season 01"));
        await WaitForAsync(() => vm.LoadedName == "Frieren");

        Assert.Equal(@"Y:\Anime\Frieren", rig.Settings.LibraryRoot);
        Assert.Equal(["FRIEREN"], vm.Shows.Select(s => s.Name));
    }

    [Fact]
    public async Task Dropping_a_tv_root_makes_it_the_library()
    {
        var rig = Library();
        rig.Settings.LibraryRoot = "";
        rig.Settings.FirstRunCompleted = true; // Past setup, with the library setting cleared.
        var vm = rig.Create();
        await vm.StartAsync();

        Assert.True(vm.DropFolder(DeckRig.Root));
        await WaitForAsync(() => vm.Shows.Count == 2);

        Assert.Equal(DeckRig.Root, rig.Settings.LibraryRoot);
        Assert.False(vm.IsTapeLoaded);
    }

    // ---- Single show folders ----

    [Fact]
    public async Task Choosing_a_show_folder_lists_and_loads_that_one_show_by_its_name()
    {
        var rig = Library();
        rig.Settings.ShowCqOverrides["Season 01"] = 20;
        var vm = rig.Create();
        await vm.StartAsync();
        rig.PickedFolder = DeckRig.Root + @"\Scrubs\";

        vm.ChooseLibraryCommand.Execute(null);
        await WaitForAsync(() => vm.LoadedName == "Scrubs");

        Assert.Equal(DeckRig.Root + @"\Scrubs", rig.Settings.LibraryRoot);
        Assert.Equal(["SCRUBS"], vm.Shows.Select(s => s.Name));
        Assert.Contains("1 to shrink", vm.LibraryTooltip);
        Assert.Equal("SCRUBS", vm.LabelTitle);
        Assert.Equal("Scrubs", rig.SavedPreferences?.LastShow);

        // A stale override saved under a season folder's name no longer matches anything.
        Assert.Equal(28, vm.Cq);
    }

    [Fact]
    public async Task A_show_folder_library_keys_the_cq_override_by_the_show_for_the_deck_and_the_run()
    {
        var rig = Library();
        rig.Settings.LibraryRoot = DeckRig.Root + @"\Scrubs";
        var vm = await rig.StartedWith("Scrubs");

        vm.CqIndex = MainViewModel.CqDetents.ToList().IndexOf(24);
        vm.EncodeCommand.Execute(null);
        await vm.CurrentRun.WaitAsync(Timeout);

        Assert.Equal(["Scrubs"], rig.Settings.ShowCqOverrides.Keys);
        var snapshot = Assert.Single(rig.RunSettings);
        var show = ShrinkRay.Core.Media.ShowFolder.NameFor(DeckRig.Episode("Scrubs", 2, 1), snapshot.LibraryRoot);
        Assert.Equal("Scrubs", show);
        Assert.Equal(24, snapshot.CqForShow(show));
    }

    [Fact]
    public async Task A_show_folder_with_loose_episodes_loads_as_one_show()
    {
        var rig = Library();
        var loose = DeckRig.Root + @"\Mini Series\Mini Series - S01E02 - Part Two.mkv";
        rig.Disk.AddFile(loose, DeckRig.Gigabyte);
        rig.Probe.Results[loose] = rig.Probe.Results[DeckRig.Episode("Scrubs", 1, 1)] with { FileName = loose };
        rig.Settings.LibraryRoot = "";
        rig.Settings.FirstRunCompleted = true; // Past setup, with the library setting cleared.
        var vm = rig.Create();
        await vm.StartAsync();

        Assert.True(vm.DropFolder(DeckRig.Root + @"\Mini Series"));
        await WaitForAsync(() => vm.LoadedName == "Mini Series");

        Assert.Equal(["MINI SERIES"], vm.Shows.Select(s => s.Name));
        Assert.Equal(["S01E02"], vm.Tracks.Select(t => t.Code));
        Assert.Equal("Mini Series", rig.SavedPreferences?.LastShow);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow + Timeout;
        while (!condition() && DateTime.UtcNow < until)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "The condition did not come true in time.");
    }
}
