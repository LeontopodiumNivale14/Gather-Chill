using ECommons.Configuration;
using ECommons.Logging;
using System.Threading;
using System.Threading.Tasks;

namespace GatherChill.ConfigFiles;

/// <summary>
/// EzConfig.Save() turns the config into JSON on the calling thread, then (with UseDefaultAsyncSave on, set in Load)
/// writes the file on a background thread. Turning the config into JSON has to happen on the game thread,
/// because that's where the UI changes it, so every save here is routed back to the game thread first.
/// </summary>
public static class EzConfigExtensions
{
    private static readonly object _saveLock = new object();
    private static CancellationTokenSource? _saveCts;

    /// <summary>
    /// Saves on the game thread. Safe to call from any thread.
    /// </summary>
    public static Task SaveAsync()
    {
        return Svc.Framework.RunOnFrameworkThread(SaveNow);
    }

    /// <summary>
    /// Waits for delayMs without new save requests, then saves on the game thread.
    /// </summary>
    public static void SaveDebounced(int delayMs = 500)
    {
        CancellationToken token;
        lock (_saveLock)
        {
            _saveCts?.Cancel();
            _saveCts = new CancellationTokenSource();
            token = _saveCts.Token;
        }

        // RunOnTick always runs on the game thread, after the delay
        _ = Svc.Framework.RunOnTick(SaveNow, TimeSpan.FromMilliseconds(delayMs), cancellationToken: token)
            .ContinueWith(t =>
            {
                // Cancelled means a newer save request replaced this one
                if (t.IsFaulted)
                    PluginLog.Error($"Failed to save EzConfig: {t.Exception}");
            }, TaskContinuationOptions.NotOnCanceled);
    }

    /// <summary>
    /// Drops any pending debounced save (an immediate save is about to cover it).
    /// </summary>
    public static void CancelPending()
    {
        lock (_saveLock)
        {
            _saveCts?.Cancel();
            _saveCts = null;
        }
    }

    private static void SaveNow()
    {
        try
        {
            EzConfig.Save();
        }
        catch (Exception ex)
        {
            PluginLog.Error($"Failed to save EzConfig \n{ex}");
        }
    }
}
