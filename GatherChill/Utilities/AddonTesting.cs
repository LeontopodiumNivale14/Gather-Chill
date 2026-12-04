using FFXIVClientStructs.FFXIV.Component.GUI;
using GatherChill.Utilities.Tools;

namespace GatherChill.Utilities;

internal class AddonTesting
{
    public unsafe static void Dump(AtkUnitBase* addon, int start, int end)
    {
        if (addon == null)
        {
            IceLogging.Warning("Addon is null.");
            return;
        }

        var count = addon->AtkValuesCount;
        if (addon->AtkValues == null || count == 0)
        {
            IceLogging.Warning("Addon has no AtkValues.");
            return;
        }

        IceLogging.Info($"AtkValuesCount = {count}, mode [0] = 0x{addon->AtkValues[0].UInt:X}");

        var last = Math.Min(end, count - 1);
        for (var i = start; i <= last; i++)
        {
            ref var value = ref addon->AtkValues[i];
            if (value.Type == 0)
                continue;

            IceLogging.Info($"[{i}] 0x{i:X} {value.Type} = {value.GetValueAsString()}");
        }
    }
}
