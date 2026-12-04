using GatherChill.GrandCompany.Addons;
using GatherChill.Utilities;
using System;
using System.Collections.Generic;
using System.Text;

namespace GatherChill.Ui.Tabs_Debug
{
    internal class AddonTestStuff
    {
        public static unsafe void Draw()
        {
            if (GenericHelpers.TryGetAddonMaster<ContentsInfoDetail>(out var contentsInfoDetail) && contentsInfoDetail.IsAddonReady)
            {
            }
        }
    }
}
