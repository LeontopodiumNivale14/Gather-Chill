using System;
using System.Collections.Generic;
using System.Text;

namespace GatherChill.ConfigFiles;

public partial class Config
{
    public bool RememberItem { get; set; } = true;
    public bool AutoHidden { get; set; } = false;
    public bool PreBuff { get; set; } = true;
    public bool CrystalMode { get; set; } = false;
    public bool BuffWithCollectables { get; set; } = false;
    public bool BuffCollectablesOnce { get; set; } = false;
}
