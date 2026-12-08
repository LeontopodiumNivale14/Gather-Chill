using ECommons.Configuration;

namespace GatherChill.ConfigFiles;

public partial class Config
{
    public int ConfigVersion { get; set; } = 1;

    /// <summary>
    /// Saves now. Call from the game thread (UI / Framework.Update). The file itself is written in the background.
    /// </summary>
    public void Save()
    {
        EzConfigExtensions.CancelPending();
        EzConfig.Save();
    }

    public void SaveDebounced()
    {
        EzConfigExtensions.SaveDebounced();
    }
}
