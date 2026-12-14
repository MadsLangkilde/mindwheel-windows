using Microsoft.UI.Xaml;

namespace MindWheel.App.Views;

/// <summary>Small functions for x:Bind.</summary>
public static class Ui
{
    public static Visibility VisibleIf(object? value) => value switch
    {
        null => Visibility.Collapsed,
        string s => string.IsNullOrWhiteSpace(s) ? Visibility.Collapsed : Visibility.Visible,
        bool b => b ? Visibility.Visible : Visibility.Collapsed,
        int i => i > 0 ? Visibility.Visible : Visibility.Collapsed,
        System.Collections.ICollection c => c.Count > 0 ? Visibility.Visible : Visibility.Collapsed,
        _ => Visibility.Visible,
    };

    public static Visibility VisibleCount(int count) => count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility VisibleText(string? text) => string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    public static string Str(int value) => value.ToString(System.Globalization.CultureInfo.CurrentCulture);
    public static Visibility Absent(object? value) => value is null ? Visibility.Visible : Visibility.Collapsed;
    public static bool Has(object? value) => value is not null;
    public static Visibility Collapsed(bool value) => value ? Visibility.Collapsed : Visibility.Visible;
    public static bool Not(bool value) => !value;
    public static string Join(IEnumerable<string>? items) => items is null ? "" : string.Join(", ", items);
    public static string Lines(IEnumerable<string>? items) => items is null ? "" : string.Join("\n", items);
    public static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";
    public static double Percent(double? progress) => (progress ?? 0) * 100;
    public static string Rate(double rate) => $"{rate:0.0}×";
}
