namespace ShrinkRay.Core.Media;

/// <summary>Which library a show or film comes from.</summary>
public enum LibraryKind
{
    /// <summary>The TV library: show folders with season folders.</summary>
    Tv,

    /// <summary>The film library: one folder, or one loose file, per film.</summary>
    Film,
}
