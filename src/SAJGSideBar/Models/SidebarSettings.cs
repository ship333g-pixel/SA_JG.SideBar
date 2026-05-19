namespace SAJGSideBar.Models;

public sealed class SidebarSettings
{
    public double ExpandedWidth { get; set; } = 472;
    public bool AutoHideEnabled { get; set; } = true;
    public bool IsPinned { get; set; }
    public string MonitorDeviceName { get; set; } = "";
    public bool AppliedPermanentRailWidthReduction { get; set; }
}
