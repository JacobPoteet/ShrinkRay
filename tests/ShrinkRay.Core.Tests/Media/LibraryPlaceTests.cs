using ShrinkRay.Core.Media;
using ShrinkRay.Core.Settings;

namespace ShrinkRay.Core.Tests.Media;

public class LibraryPlaceTests
{
    private const string Tv = @"X:\TV";
    private const string Films = @"X:\Films";

    [Fact]
    public void A_file_under_the_film_root_belongs_to_its_film_folder()
    {
        var place = LibraryPlace.Locate(@"X:\Films\Example Film (1999)\Example Film (1999).mkv", Tv, Films);

        Assert.Equal(new LibraryPlace(LibraryKind.Film, "Example Film (1999)"), place);
    }

    [Fact]
    public void A_loose_film_is_named_after_its_file()
    {
        var place = LibraryPlace.Locate(@"X:\Films\Example Film (1999).mkv", Tv, Films + @"\");

        Assert.Equal(new LibraryPlace(LibraryKind.Film, "Example Film (1999)"), place);
    }

    [Fact]
    public void A_file_under_the_tv_root_belongs_to_its_show()
    {
        var place = LibraryPlace.Locate(@"X:\TV\Example Show\Season 01\Example Show - S01E01.mkv", Tv, Films);

        Assert.Equal(new LibraryPlace(LibraryKind.Tv, "Example Show"), place);
    }

    [Fact]
    public void Without_a_film_library_everything_is_tv()
    {
        var place = LibraryPlace.Locate(@"X:\Films\Example Film (1999)\Example Film (1999).mkv", Tv, "");

        Assert.Equal(LibraryKind.Tv, place.Kind);
    }

    [Fact]
    public void A_film_root_inside_the_tv_root_wins_for_its_files()
    {
        var place = LibraryPlace.Locate(@"X:\Media\Films\Example Film (1999)\Example Film (1999).mkv", @"X:\Media", @"X:\Media\Films");

        Assert.Equal(new LibraryPlace(LibraryKind.Film, "Example Film (1999)"), place);
    }

    [Fact]
    public void A_film_takes_the_film_cq_and_its_own_override()
    {
        var settings = new ShrinkRaySettings { LibraryRoot = Tv, FilmLibraryRoot = Films };
        settings.ShowCqOverrides["Example Film (1999)"] = 20;

        Assert.Equal(ShrinkRaySettings.DefaultFilmCq, settings.CqForPath(@"X:\Films\Example Film (1999)\Example Film (1999).mkv"));

        settings.FilmCqOverrides["example film (1999)"] = 24;
        Assert.Equal(24, settings.CqForPath(@"X:\Films\Example Film (1999)\Example Film (1999).mkv"));
        Assert.Equal(ShrinkRaySettings.DefaultCq, settings.CqForPath(@"X:\TV\Other Show\Season 01\Other Show - S01E01.mkv"));
    }
}
