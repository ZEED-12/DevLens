using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace DevLens.Desktop;

public sealed class SectionVisibility : IValueConverter
{
    public object Convert(object value, Type t, object parameter, CultureInfo c) => (value as string) == (parameter as string) ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}
public sealed class SectionIsChecked : IValueConverter
{
    public object Convert(object value, Type t, object parameter, CultureInfo c) => (value as string) == (parameter as string);
    public object ConvertBack(object value, Type t, object parameter, CultureInfo c) => value is true ? parameter : Binding.DoNothing;
}
public sealed class FileNameConverter : IValueConverter
{
    public object Convert(object value, Type t, object parameter, CultureInfo c) => System.IO.Path.GetFileNameWithoutExtension(value as string ?? "");
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}
public sealed class BoolVisibility : IValueConverter
{
    public object Convert(object value, Type t, object parameter, CultureInfo c) => (value is true) != (parameter as string == "not") ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}
public sealed class PromptWindow : Window
{
    readonly System.Windows.Controls.PasswordBox _pb = new() { Margin = new Thickness(0, 8, 0, 12), Padding = new Thickness(6) };
    public string Value => _pb.Password;
    public PromptWindow(string title, string text)
    {
        Title = title; Width = 420; SizeToContent = SizeToContent.Height; WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize;
        Background = (System.Windows.Media.Brush)Application.Current.FindResource("Bg");
        var sp = new System.Windows.Controls.StackPanel { Margin = new Thickness(16) };
        sp.Children.Add(new System.Windows.Controls.TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        sp.Children.Add(_pb);
        var ok = new System.Windows.Controls.Button { Content = "Save", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0) }; ok.Click += (_, _) => DialogResult = true;
        sp.Children.Add(ok); Content = sp;
    }
}
