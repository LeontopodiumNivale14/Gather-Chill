using GatherChill.Gui.ImGuiTable;
using System;
using System.Collections.Generic;
using System.Text;

namespace GatherChill.Ui.Tables;

internal class Table_Collectables
{
    public class CollectableEntry
    {
        public uint ItemId { get; set; } = 0;
        public CollectableInfo CollectableInfo => CollectableDatabase.Items[ItemId];
        public ItemEntry ItemInfo => Sheet_ItemInfo[ItemId];
    }

    public class CollectableTable : Table<CollectableEntry>, IDisposable
    {
    }

    // public sealed class 
}
