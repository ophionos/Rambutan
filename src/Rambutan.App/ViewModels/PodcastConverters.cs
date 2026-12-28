using Avalonia.Data.Converters;
using Rambutan.App.Localization;

namespace Rambutan.App.ViewModels;

public static class PodcastConverters
{
    public static readonly IValueConverter FilterName = new FuncValueConverter<EpisodeFilter, string>(filter => Strings.Get(filter switch
    {
        EpisodeFilter.Unplayed => "podcasts.show.filter.unplayed",
        EpisodeFilter.Downloaded => "podcasts.show.filter.downloaded",
        _ => "podcasts.show.filter.all",
    }));
}
