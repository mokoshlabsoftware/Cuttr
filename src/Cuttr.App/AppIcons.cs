using System.Windows.Media;

namespace Cuttr.App;

internal static class AppIcons
{
    internal static readonly FontFamily Family = new(new Uri("pack://application:,,,/Cuttr.App;component/"), "./Assets/#Cuttr Icons");
    internal const string Scissors = "\uE000", Folded = "\uE001", Expanded = "\uE002", Cutout = "\uE003", Merge = "\uE004";
    internal const string FolderClosed = "\uE8B7", FolderOpen = "\uE838", Delete = "\uE74D";
}
