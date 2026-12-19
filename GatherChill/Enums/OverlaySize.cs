namespace GatherChill.Enums
{
    /// <summary>Size of the run overlay (GatheringOverlay). The header's size button cycles through these in order.</summary>
    public enum OverlaySize
    {
        Full = 0,      // header, item + GP, Up Next (4 rows), run footer
        Minimized = 1, // header, item + GP, one "Next" line
        Super = 2,     // a single line: item, progress, GP, next timer, buttons
    }
}
