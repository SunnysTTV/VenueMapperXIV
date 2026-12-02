using System;
using System.Linq;
using Dalamud.Bindings.ImGui;
using VenueMapper.Services;

namespace VenueMapper.UI;

public partial class SettingsWindow
{
    private void DrawSeasonSettings(Configuration config)
    {
        var seasons = plugin.Seasons.All;
        var language = config.Language;
        var tip = Lang.SeasonDecoTip;
        if (config.SeasonDeco == SeasonDecoMode.Auto)
        {
            var now = SeasonService.ActiveOn(seasons, DateTime.Now);
            tip += " " + (now != null ? Lang.SeasonNow(now.DisplayName(language)) : Lang.SeasonNone);
        }

        SegmentSetting("##seasonDeco", Lang.SeasonDecoLabel, tip, [Lang.SeasonAuto, Lang.SeasonOff, Lang.SeasonChoose],
            (int)config.SeasonDeco, i => Save(() =>
            {
                config.SeasonDeco = (SeasonDecoMode)i;
                if (config.SeasonDeco == SeasonDecoMode.Choose && seasons.All(s => s.Id != config.SeasonTheme) && seasons.Count > 0)
                    config.SeasonTheme = (SeasonService.ActiveOn(seasons, DateTime.Now) ?? seasons[0]).Id;
            }));

        if (config.SeasonDeco == SeasonDecoMode.Off) return;

        if (config.SeasonDeco == SeasonDecoMode.Choose && seasons.Count > 0)
        {
            var current = seasons.FirstOrDefault(s => s.Id == config.SeasonTheme) ?? seasons[0];
            ComboSetting("##seasonTheme", Lang.SeasonTheme, null, current.DisplayName(language), 190f, () =>
            {
                foreach (var season in seasons)
                    if (ImGui.Selectable($"{season.DisplayName(language)}##season_{season.Id}", season.Id == current.Id))
                    {
                        var id = season.Id;
                        Save(() => config.SeasonTheme = id);
                    }
            }, sub: true);
        }

        SegmentSetting("##seasonMotion", Lang.SeasonMotion, null, [Lang.SeasonAnimated, Lang.SeasonStill],
            config.SeasonAnimated ? 0 : 1, i => Save(() => config.SeasonAnimated = i == 0), sub: true);
    }
}
