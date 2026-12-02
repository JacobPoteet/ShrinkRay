using ShrinkRay.Core.Library;

namespace ShrinkRay.Core.Tests.Library;

public class FilmNameTests
{
    [Theory]
    [InlineData(@"X:\Films\Example Film (1999)\Example Film (1999).mkv", "Example Film", 1999)]
    [InlineData(@"X:\Films\Example.Film.1999.1080p.BluRay.x264.mkv", "Example Film", 1999)]
    [InlineData(@"X:\Films\Example_Film_1999.mkv", "Example Film", 1999)]
    [InlineData(@"X:\Films\Example Film [1999].mp4", "Example Film", null)]
    [InlineData(@"X:\Films\No Year Here.mkv", "No Year Here", null)]
    [InlineData(@"X:\Films\2001 A Space Film (1968).mkv", "2001 A Space Film", 1968)]
    [InlineData(@"X:\Films\1917 (2019).mkv", "1917", 2019)]
    [InlineData(@"X:\Films\1917.mkv", "1917", null)]
    public void Reads_the_title_and_year(string path, string title, int? year)
    {
        var name = FilmName.Parse(path);

        Assert.Equal(title, name.Title);
        Assert.Equal(year, name.Year);
    }

    [Fact]
    public void Reads_a_plex_edition_and_drops_other_tags()
    {
        var name = FilmName.Parse(@"X:\Films\Example Film (1999) {edition-Director's Cut} {imdb-tt0000000}.mkv");

        Assert.Equal("Example Film", name.Title);
        Assert.Equal(1999, name.Year);
        Assert.Equal("Director's Cut", name.Edition);
        Assert.Equal("Example Film (1999) · Director's Cut", name.Display);
    }

    [Theory]
    [InlineData("Example Film (1999) - pt1.mkv", 1)]
    [InlineData("Example Film (1999) - part2.mkv", 2)]
    [InlineData("Example Film (1999) - cd2.mkv", 2)]
    [InlineData("Example.Film.1999.disc1.mkv", 1)]
    public void Reads_the_part_of_a_split_film(string file, int part)
    {
        var name = FilmName.Parse(@"X:\Films\Example Film (1999)\" + file);

        Assert.Equal(part, name.Part);
        Assert.Equal("Example Film", name.Title);
        Assert.Equal($"Example Film (1999) · Part {part}", name.Display);
    }

    [Theory]
    [InlineData("Example Film (1999)-trailer.mkv", true)]
    [InlineData("Example Film (1999)-Featurette.mkv", true)]
    [InlineData("Example Film (1999)-behindthescenes.mp4", true)]
    [InlineData("sample.mkv", true)]
    [InlineData("Example Film (1999)-sample.mkv", true)]
    [InlineData("Example Film (1999).mkv", false)]
    [InlineData("The Trailer (2001).mkv", false)]
    public void Knows_extras_kept_beside_a_film(string file, bool extra)
    {
        Assert.Equal(extra, FilmName.IsExtra(@"X:\Films\Example Film (1999)\" + file));
    }

    [Theory]
    [InlineData(3840, 2160, "2160p")]
    [InlineData(3840, 1600, "2160p")]
    [InlineData(1920, 1080, "1080p")]
    [InlineData(1920, 800, "1080p")]
    [InlineData(1280, 720, "720p")]
    [InlineData(720, 480, "SD")]
    [InlineData(null, null, "")]
    public void Names_the_picture_size_from_the_frame(int? width, int? height, string label)
    {
        Assert.Equal(label, FilmName.Resolution(width, height));
    }
}
