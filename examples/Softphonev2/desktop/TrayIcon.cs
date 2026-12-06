namespace SIPSorcery.Softphone;

/// <summary>
/// The softphone's icon in the notification area, there for as long as the app runs. Closing the
/// window (its ×, or Alt+F4) only hides it, as other softphones do: the phone stays registered
/// and listening, and an incoming call brings the window back (MainForm). Clicking the icon
/// brings it back too; Quit, on the icon's right-click menu, is how the app ends.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu = new();

    /// <summary>Open, or a click on the icon: show the window.</summary>
    public event Action? Open;

    /// <summary>Quit, on the menu: end the app.</summary>
    public event Action? Quit;

    /// <param name="icon">The window's icon. The notification area takes the small size from it.</param>
    /// <param name="text">The icon's tooltip.</param>
    public TrayIcon(Icon icon, string text)
    {
        var open = _menu.Items.Add("Open", null, (_, _) => Open?.Invoke());
        // Bold, as Windows marks the item a click on the icon does.
        open.Font = new Font(open.Font, FontStyle.Bold);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Quit", null, (_, _) => Quit?.Invoke());

        _icon = new NotifyIcon
        {
            Icon = new Icon(icon, SystemInformation.SmallIconSize),
            Text = text.Length > 127 ? text[..127] : text,
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Open?.Invoke(); };
    }

    /// <summary>A notification from the icon: Windows shows it as a toast.</summary>
    public void Notify(string title, string text) => _icon.ShowBalloonTip(0, title, text, ToolTipIcon.Info);

    public void Dispose()
    {
        // Gone at once, rather than left in the notification area until the pointer passes over it.
        _icon.Visible = false;
        _icon.Icon?.Dispose();
        _icon.Dispose();
        _menu.Dispose();
    }
}
