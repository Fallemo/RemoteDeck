using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace RemoteDeck.Services;

public static class ThemeService
{
    public static bool IsLight { get; private set; } = true;

    public static void ApplyTheme(bool light)
    {
        IsLight = light;
        ApplicationThemeManager.Apply(light ? ApplicationTheme.Light : ApplicationTheme.Dark);

        var res = Application.Current.Resources;
        if (light)
        {
            res["AppBgBrush"] = Brush("#F1F5F9");
            res["SidebarBgBrush"] = Brush("#FFFFFF");
            res["TitleBarBgBrush"] = Brush("#F8FAFC");
            res["CardBgBrush"] = Brush("#FFFFFF");
            res["CardHoverBgBrush"] = Brush("#F8FAFC");
            res["BorderSubtleBrush"] = Brush("#E2E8F0");
            res["TextPrimaryBrush"] = Brush("#0F172A");
            res["TextSecondaryBrush"] = Brush("#475569");
            res["TextMutedBrush"] = Brush("#94A3B8");
            res["SearchBgBrush"] = Brush("#FFFFFF");
            res["TabBarBgBrush"] = Brush("#E2E8F0");
            res["TabActiveBgBrush"] = Brush("#FFFFFF");
            res["TabInactiveBgBrush"] = Brush("#EDF2F7");
            res["FloatingPillBgBrush"] = Brush("#F2FFFFFF");
            res["FloatingPillBorderBrush"] = Brush("#CBD5E1");
            res["FloatingPillTextBrush"] = Brush("#0F172A");
        }
        else
        {
            res["AppBgBrush"] = Brush("#0D0F14");
            res["SidebarBgBrush"] = Brush("#141821");
            res["TitleBarBgBrush"] = Brush("#11151D");
            res["CardBgBrush"] = Brush("#1A202C");
            res["CardHoverBgBrush"] = Brush("#222A3A");
            res["BorderSubtleBrush"] = Brush("#263042");
            res["TextPrimaryBrush"] = Brush("#F8FAFC");
            res["TextSecondaryBrush"] = Brush("#CBD5E1");
            res["TextMutedBrush"] = Brush("#64748B");
            res["SearchBgBrush"] = Brush("#1E2534");
            res["TabBarBgBrush"] = Brush("#11151D");
            res["TabActiveBgBrush"] = Brush("#1F2937");
            res["TabInactiveBgBrush"] = Brush("#161B26");
            res["FloatingPillBgBrush"] = Brush("#E61A1D24");
            res["FloatingPillBorderBrush"] = Brush("#40FFFFFF");
            res["FloatingPillTextBrush"] = Brush("#F1F5F9");
        }
    }

    private static SolidColorBrush Brush(string hex) =>
        (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
}
