using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using VenueMapper.Models;

namespace VenueMapper.Services;

public enum RuleChange { Same, New, Changed, Removed }

public readonly record struct RuleDiffRow(string Icon, string Text, RuleChange Change);

public static class RuleDiff
{
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant);

    private static string Norm(string? text) => Spaces.Replace(text ?? string.Empty, " ").Trim();

    public static List<RuleDiffRow> Compare(IReadOnlyList<VenueRule> before, IReadOnlyList<VenueRule> after)
    {
        var oldTexts = before.Select(r => Norm(r.Text)).ToList();
        var oldUsed = new bool[before.Count];
        var rows = new List<RuleDiffRow>(after.Count);
        var pending = new List<int>();

        for (var i = 0; i < after.Count; i++)
        {
            var text = Norm(after[i].Text);
            var match = -1;
            for (var j = 0; j < before.Count; j++)
            {
                if (oldUsed[j] || !string.Equals(oldTexts[j], text, StringComparison.Ordinal)) continue;
                match = j;
                break;
            }
            if (match >= 0)
            {
                oldUsed[match] = true;
                rows.Add(new RuleDiffRow(after[i].Icon, after[i].Text, RuleChange.Same));
            }
            else
            {
                rows.Add(new RuleDiffRow(after[i].Icon, after[i].Text, RuleChange.New));
                pending.Add(i);
            }
        }

        foreach (var i in pending)
        {
            if (i < before.Count && !oldUsed[i]
                && string.Equals(Norm(before[i].Icon), Norm(after[i].Icon), StringComparison.OrdinalIgnoreCase))
            {
                oldUsed[i] = true;
                rows[i] = rows[i] with { Change = RuleChange.Changed };
            }
        }

        for (var j = 0; j < before.Count; j++)
        {
            if (!oldUsed[j])
                rows.Add(new RuleDiffRow(before[j].Icon, before[j].Text, RuleChange.Removed));
        }
        return rows;
    }

    public static bool HasChanges(IReadOnlyList<RuleDiffRow> rows) => rows.Any(r => r.Change != RuleChange.Same);
}
