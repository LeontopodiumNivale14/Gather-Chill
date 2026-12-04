using System;
using System.Collections.Generic;
using ECommons.ExcelServices;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace GatherChill.GrandCompany.Addons;

// I really should start using this more often for class stuff instead of tying out all the class information...
// Nice, compact, simple. Until it's not
public readonly record struct ContentsInfoRow(Job ClassJob, uint ItemId, int RowKey, uint Quantity, uint NqCount, uint HqCount, bool BonusSeals, uint Category)
{
    public uint TotalCount => NqCount + HqCount;
}

public unsafe class ContentsInfoDetail : AddonMasterBase<AtkUnitBase>
{
    private const int MinimumValueCount = 313;

    private const int SupplyIndexCount = 56;
    private const int ProvisionalIndexCount = 57;
    private const int SupplyFirstIndex = 225;
    private const int ProvisionalFirstIndex = 289;
    private const int SupplyMaxRows = 8;
    private const int ProvisionalMaxRows = 3;

    // RowKey is the job's icon id: 62000 + job id (62008 = CRP ... 62018 = FSH).
    // This is really the only way for me to be able to say "Hey, this item is X" without having to go sheet searching
    // Feels kinda dirty? but hey if it works
    private const int JobIconBase = 62000;
    private const int FirstJobId = 8;   // CRP
    private const int LastJobId = 18;   // FSH

    public ContentsInfoDetail(nint addon) : base(addon) { }
    public ContentsInfoDetail(void* addon) : base(addon) { }
    public override string AddonDescription { get; } = "Contents Info detail window";

    /// <summary>
    /// Reads both groups. False if the addon doesn't hold enough values yet.
    /// </summary>
    public bool TryRead(out ContentsInfoRow[] crafters, out ContentsInfoRow[] gatherers)
    {
        crafters = [];
        gatherers = [];

        var values = Addon->AtkValues;
        if (values == null || Addon->AtkValuesCount < MinimumValueCount)
            return false;

        crafters = ReadGroup(values, SupplyIndexCount, SupplyFirstIndex, SupplyMaxRows);
        gatherers = ReadGroup(values, ProvisionalIndexCount, ProvisionalFirstIndex, ProvisionalMaxRows);
        return true;
    }

    // Each field is a block of maxRows consecutive values, one slot per row.
    // Field order: name, itemId, rowKey, quantity, progress, blank, bonus, category.
    // Rows are compacted by the game when a mission is missing, so the job comes
    // from the row key, never from the slot position.
    private static ContentsInfoRow[] ReadGroup(AtkValue* values, int countIndex, int firstIndex, int maxRows)
    {
        var count = Math.Clamp((int)values[countIndex].UInt, 0, maxRows);
        var rows = new List<ContentsInfoRow>(count);

        for (var i = 0; i < count; i++)
        {
            var itemId = values[firstIndex + 1 * maxRows + i].Int;
            if (itemId <= 0)
                continue;

            var rowKey = values[firstIndex + 2 * maxRows + i].Int;
            var jobId = rowKey - JobIconBase;
            if (jobId < FirstJobId || jobId > LastJobId)
                continue;

            var (nq, hq) = ParseProgress(values[firstIndex + 4 * maxRows + i].GetValueAsString());
            rows.Add(new ContentsInfoRow(
                ClassJob: (Job)jobId,
                ItemId: (uint)itemId,
                RowKey: rowKey,
                Quantity: values[firstIndex + 3 * maxRows + i].UInt,
                NqCount: nq,
                HqCount: hq,
                BonusSeals: values[firstIndex + 6 * maxRows + i].Bool,
                Category: values[firstIndex + 7 * maxRows + i].UInt));
        }

        return [.. rows];
    }

    // Crafter rows read "nq/hq". Gatherer rows are a single number with no HQ.
    private static (uint Nq, uint Hq) ParseProgress(string progress)
    {
        if (string.IsNullOrEmpty(progress))
            return (0, 0);

        var parts = progress.Split('/');
        if (!uint.TryParse(parts[0], out var nq))
            return (0, 0);

        if (parts.Length < 2)
            return (nq, 0);

        return uint.TryParse(parts[1], out var hq) ? (nq, hq) : (nq, 0);
    }
}