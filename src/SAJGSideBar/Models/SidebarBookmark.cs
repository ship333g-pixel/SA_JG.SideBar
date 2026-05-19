using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace SAJGSideBar.Models;

public sealed class SidebarBookmark : INotifyPropertyChanged
{
    private string _title = "";
    private string _url = "";
    private string _currentUrl = "";
    private string _iconUrl = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title
    {
        get => _title;
        set => SetField(ref _title, value);
    }

    public string Url
    {
        get => _url;
        set => SetField(ref _url, value);
    }

    public string CurrentUrl
    {
        get => _currentUrl;
        set => SetField(ref _currentUrl, value);
    }

    public string IconUrl
    {
        get => _iconUrl;
        set => SetField(ref _iconUrl, value);
    }

    private void SetField(ref string field, string value, [CallerMemberName] string? propertyName = null)
    {
        if (field == value)
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
