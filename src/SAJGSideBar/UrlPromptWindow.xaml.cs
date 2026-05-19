using System.Windows;
using System.Windows.Input;

namespace SAJGSideBar;

public partial class UrlPromptWindow : Window
{
    public string Url { get; private set; } = "";

    public UrlPromptWindow()
    {
        InitializeComponent();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        UrlBox.Focus();
    }

    private void UrlBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Accept();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            DialogResult = false;
        }
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        Accept();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void Accept()
    {
        var url = UrlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        Url = url;
        DialogResult = true;
    }
}
