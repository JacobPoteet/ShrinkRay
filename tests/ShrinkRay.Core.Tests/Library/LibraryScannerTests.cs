using ShrinkRay.Core.Library;
using ShrinkRay.Core.Media;
using ShrinkRay.Core.Tests.Support;

namespace ShrinkRay.Core.Tests.Library;

public class LibraryScannerTests
{
    private const string Root = @"X:\TV";

    private static (FakeLibraryDisk Disk, CountingProbe Probe, ProbeCache Cache, LibraryScanner Scanner) Rig()
    {
        var disk = new FakeLibraryDisk();
        var probe = new CountingProbe();
        var cache = new ProbeCache();
        return (disk, probe, cache, new LibraryScanner(disk, probe, cache, parallelism: 2));
    }

    private static string Ep(string show, int season, int episode, string ext = ".mkv") =>
        $@"{Root}\{show}\Season {season:00}\{show} - S{season:00}E{episode:00}{ext}";

    [Fact]
    public void Lists_show_folders_by_name_and_skips_system_folders()
    {
        var (disk, _, _, scanner) = Rig();
        disk.AddFile(Ep("Zed Show", 1, 1), 10);
        disk.AddFile(Ep("alpha show", 1, 1), 10);
        disk.AddFile($@"{Root}\@eaDir\thumb.mkv", 10);
        disk.AddFile($@"{Root}\#recycle\old.mkv", 10);
        disk.AddFile($@"{Root}\.hidden\x.mkv", 10);

        var shows = scanner.ListShowFolders(Root).Select(Path.GetFileName);

        Assert.Equal(["alpha show", "Zed Show"], shows);
    }

    [Fact]
    public void A_tv_root_lists_the_shows_in_it()
    {
        var (disk, _, _, scanner) = Rig();
        disk.AddFile(Ep("Show A", 1, 1), 10);
        disk.AddFile($@"{Root}\Show B\Show B - S01E01.mkv", 10);

        Assert.False(LibraryScanner.IsShowFolder(disk, Root));
        Assert.Equal([$@"{Root}\Show A", $@"{Root}\Show B"], scanner.ListShowFolders(Root));
    }

    [Theory]
    [InlineData("Season 01")]
    [InlineData("Season 1")]
    [InlineData("Specials")]
    [InlineData("S01")]
    public void A_show_folder_with_season_folders_is_its_own_one_show(string season)
    {
        var (disk, _, _, scanner) = Rig();
        disk.AddFile($@"{Root}\The Show\{season}\The Show - S01E01.mkv", 10);
        disk.AddFile($@"{Root}\The Show\Featurettes\Making of.mkv", 10);

        Assert.True(LibraryScanner.IsShowFolder(disk, $@"{Root}\The Show"));
        Assert.Equal([$@"{Root}\The Show"], scanner.ListShowFolders($@"{Root}\The Show\"));
    }

    [Fact]
    public async Task A_show_folder_with_loose_episodes_is_its_own_one_show()
    {
        var (disk, probe, _, scanner) = Rig();
        var path = $@"{Root}\Mini Series\Mini Series - S01E02 - Part Two.mkv";
        disk.AddFile(path, 10);
        probe.Results[path] = CountingProbe.H264(path);

        var folders = scanner.ListShowFolders($@"{Root}\Mini Series");
        var scan = await scanner.ScanShowAsync(Assert.Single(folders), default);

        Assert.Equal("Mini Series", scan.Name);
        Assert.Equal("S01E02", Assert.Single(scan.Episodes).Code);
    }

    [Fact]
    public void A_folder_of_unnumbered_videos_is_not_a_show()
    {
        var (disk, _, _, _) = Rig();
        disk.AddFile($@"{Root}\Clips\Holiday.mkv", 10);
        disk.AddFile($@"{Root}\Clips\Extras\Trailer.mkv", 10);

        Assert.False(LibraryScanner.IsShowFolder(disk, $@"{Root}\Clips"));
    }

    [Fact]
    public async Task Scans_episodes_in_season_order_with_probe_details()
    {
        var (disk, probe, _, scanner) = Rig();
        foreach (var (s, e) in new[] { (2, 1), (1, 2), (1, 1) })
        {
            disk.AddFile(Ep("Show", s, e), 1000 * e);
            probe.Results[Ep("Show", s, e)] = CountingProbe.H264(Ep("Show", s, e), duration: 600, fps: 25);
        }

        var scan = await scanner.ScanShowAsync($@"{Root}\Show", default);

        Assert.Equal("Show", scan.Name);
        Assert.Equal(["S01E01", "S01E02", "S02E01"], scan.Episodes.Select(e => e.Code));
        var first = scan.Episodes[0];
        Assert.True(first.IsEligible);
        Assert.Equal("h264", first.VideoCodec);
        Assert.Equal(1000, first.SizeBytes);
        Assert.Equal(15000, first.FrameCount);
    }

    [Fact]
    public async Task Marks_hevc_files_ineligible_and_skips_extras_and_non_video()
    {
        var (disk, probe, _, scanner) = Rig();
        disk.AddFile(Ep("Show", 1, 1), 100);
        probe.Results[Ep("Show", 1, 1)] = CountingProbe.Hevc(Ep("Show", 1, 1));
        disk.AddFile($@"{Root}\Show\Season 01\Show - S01E01.srt", 1);
        disk.AddFile($@"{Root}\Show\Featurettes\Making of.mkv", 1);
        disk.AddFile($@"{Root}\Show\Season 01\Show - S01E02.mkv.shrinkray.tmp", 1);

        var scan = await scanner.ScanShowAsync($@"{Root}\Show", default);

        var only = Assert.Single(scan.Episodes);
        Assert.False(only.IsEligible);
        Assert.True(only.IsEfficientCodec);
        Assert.Equal("Already hevc", only.SkipMessage);
    }

    [Fact]
    public async Task Reuses_cached_probes_until_the_file_changes()
    {
        var (disk, probe, cache, scanner) = Rig();
        var path = Ep("Show", 1, 1);
        disk.AddFile(path, 100);
        probe.Results[path] = CountingProbe.H264(path);

        await scanner.ScanShowAsync($@"{Root}\Show", default);
        await scanner.ScanShowAsync($@"{Root}\Show", default);
        Assert.Single(probe.Calls);
        Assert.Equal(1, cache.Count);

        disk.AddFile(path, 60, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc));
        probe.Results[path] = CountingProbe.Hevc(path);
        var scan = await scanner.ScanShowAsync($@"{Root}\Show", default);

        Assert.Equal(2, probe.Calls.Count);
        Assert.False(scan.Episodes[0].IsEligible);
    }

    [Fact]
    public async Task A_failed_probe_is_skipped_and_not_cached()
    {
        var (disk, probe, cache, scanner) = Rig();
        var path = Ep("Show", 1, 1);
        disk.AddFile(path, 100);

        var scan = await scanner.ScanShowAsync($@"{Root}\Show", default);

        var episode = Assert.Single(scan.Episodes);
        Assert.False(episode.IsEligible);
        Assert.StartsWith("Could not probe", episode.SkipMessage);
        Assert.Equal(0, cache.Count);
        Assert.Single(probe.Calls);
    }

    [Fact]
    public void Probe_cache_survives_a_save_and_load()
    {
        var file = Path.Combine(Path.GetTempPath(), "shrinkray-test-" + Guid.NewGuid().ToString("N"), "cache.json");
        try
        {
            var cache = new ProbeCache();
            var stamp = new FileStamp(100, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            cache.Put(@"X:\TV\A.mkv", new CachedProbe(stamp.Size, stamp.LastWriteUtc, "h264", true, "", 1320, 23.976));
            cache.Save(file);

            var loaded = ProbeCache.Load(file);

            Assert.Equal("h264", loaded.Get(@"x:\tv\a.mkv", stamp)?.VideoCodec);
            Assert.Null(loaded.Get(@"X:\TV\A.mkv", stamp with { Size = 101 }));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
        }
    }

    [Theory]
    [InlineData("mpeg2video", "Unsupported video codec (mpeg2video)", false)]
    [InlineData("vc1", "Unsupported video codec (vc1)", false)]
    [InlineData("mpeg4", "Unsupported video codec (mpeg4)", true)]
    [InlineData("mpeg2video", "Unsupported container", true)]
    public void A_cached_skip_of_a_codec_now_encoded_is_stale(string codec, string skip, bool kept)
    {
        var cache = new ProbeCache();
        var stamp = new FileStamp(100, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        cache.Put(@"X:\Films\A.mkv", new CachedProbe(stamp.Size, stamp.LastWriteUtc, codec, false, skip, 6840, 23.976));

        Assert.Equal(kept, cache.Get(@"X:\Films\A.mkv", stamp) is not null);
    }

    [Fact]
    public void A_corrupt_cache_file_loads_empty()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "{ not json");

            Assert.Equal(0, ProbeCache.Load(file).Count);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private const string Films = @"X:\Films";

    private static MediaInfo Film(string path, int width, int height, string codec = "h264")
    {
        var info = MediaBuilder.Mkv(path).Duration(7920).Video(codec).Audio("dts").Build();
        return info with
        {
            Streams = info.Streams.Select(s => s.Type == StreamType.Video ? s with { Width = width, Height = height, FrameRate = 23.976 } : s).ToList(),
        };
    }

    [Fact]
    public void Lists_film_folders_and_loose_films_by_name()
    {
        var (disk, _, _, scanner) = Rig();
        disk.AddFile($@"{Films}\Zed Film (2004)\Zed Film (2004).mkv", 10);
        disk.AddFile($@"{Films}\Alpha Film (1999)\Alpha Film (1999).mkv", 10);
        disk.AddFile($@"{Films}\Loose Film (2010).mp4", 10);
        disk.AddFile($@"{Films}\Loose Film (2010)-trailer.mp4", 10);
        disk.AddFile($@"{Films}\notes.txt", 10);
        disk.AddFile($@"{Films}\@eaDir\thumb.mkv", 10);

        var films = scanner.ListFilms(Films).Select(Path.GetFileName);

        Assert.Equal(["Alpha Film (1999)", "Loose Film (2010).mp4", "Zed Film (2004)"], films);
    }

    [Fact]
    public async Task A_film_lists_its_versions_biggest_picture_first_without_extras()
    {
        var (disk, probe, _, scanner) = Rig();
        var folder = $@"{Films}\Example Film (1999)";
        var uhd = $@"{folder}\Example Film (1999) - 2160p.mkv";
        var hd = $@"{folder}\Example Film (1999) - 1080p.mkv";
        disk.AddFile(uhd, 50);
        disk.AddFile(hd, 20);
        disk.AddFile($@"{folder}\Example Film (1999)-trailer.mkv", 1);
        disk.AddFile($@"{folder}\Featurettes\Making of.mkv", 1);
        probe.Results[uhd] = Film(uhd, 3840, 1600, "hevc");
        probe.Results[hd] = Film(hd, 1920, 1080);

        var scan = await scanner.ScanFilmAsync(folder, default);

        Assert.Equal(LibraryKind.Film, scan.Kind);
        Assert.Equal("Example Film (1999)", scan.Name);
        Assert.Equal("film:Example Film (1999)", scan.Key);
        Assert.Equal(["2160p", "1080p"], scan.Episodes.Select(e => e.Code));
        Assert.All(scan.Episodes, e => Assert.Equal(0, e.Season));
        Assert.False(scan.Episodes[0].IsEligible);
        Assert.True(scan.Episodes[1].IsEligible);
        Assert.Equal("Example Film (1999)", scan.Episodes[1].Title);
        Assert.Equal(1080, scan.Episodes[1].Height);
        Assert.False(scan.Episodes[1].IsHdr);
    }

    [Fact]
    public async Task A_split_film_lists_its_parts_in_order()
    {
        var (disk, probe, _, scanner) = Rig();
        var folder = $@"{Films}\Long Film (1962)";
        foreach (var part in new[] { 2, 1 })
        {
            var path = $@"{folder}\Long Film (1962) - pt{part}.mkv";
            disk.AddFile(path, 10);
            probe.Results[path] = Film(path, 1920, 1080);
        }

        var scan = await scanner.ScanAsync(LibraryKind.Film, folder, default);

        Assert.Equal([1, 2], scan.Episodes.Select(e => e.Episode));
        Assert.Equal("Long Film (1962) · Part 1", scan.Episodes[0].Title);
    }

    [Fact]
    public async Task A_loose_film_is_one_file_named_after_itself()
    {
        var (disk, probe, _, scanner) = Rig();
        var path = $@"{Films}\Loose Film (2010).mp4";
        disk.AddFile(path, 10);
        probe.Results[path] = Film(path, 1280, 720);

        var scan = await scanner.ScanFilmAsync(path, default);

        Assert.Equal("Loose Film (2010)", scan.Name);
        Assert.Equal(path, scan.Folder);
        Assert.Equal("720p", Assert.Single(scan.Episodes).Code);
    }

    [Fact]
    public async Task A_cached_probe_keeps_the_picture_size()
    {
        var (disk, probe, cache, scanner) = Rig();
        var path = $@"{Films}\Example Film (1999)\Example Film (1999).mkv";
        disk.AddFile(path, 10);
        probe.Results[path] = Film(path, 1920, 800);

        await scanner.ScanFilmAsync($@"{Films}\Example Film (1999)", default);
        var again = await new LibraryScanner(disk, probe, cache).ScanFilmAsync($@"{Films}\Example Film (1999)", default);

        Assert.Single(probe.Calls);
        Assert.Equal("1080p", Assert.Single(again.Episodes).Code);
    }
}
