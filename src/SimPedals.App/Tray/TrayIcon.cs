using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;
using SimPedals.App.Resources;
using SimPedals.App.ViewModels;

namespace SimPedals.App.Tray;

/// <summary>
/// Notification-area icon. Menu: Open, the profiles (check = active, ★ = default; click switches), Exit.
/// Double-click opens the window. The tooltip shows the active profile.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    /// <summary>Maximum tooltip length accepted by <see cref="NotifyIcon.Text"/>.</summary>
    private const int MaxTooltipLength = 127;

    private readonly MainViewModel _vm;
    private readonly Action _open;
    private readonly Action _exit;
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu = new();
    private readonly Font _boldFont;

    public TrayIcon(MainViewModel vm, Action open, Action exit)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
        _open = open ?? throw new ArgumentNullException(nameof(open));
        _exit = exit ?? throw new ArgumentNullException(nameof(exit));

        _boldFont = new Font(_menu.Font, System.Drawing.FontStyle.Bold);
        _menu.Opening += (_, _) => BuildMenu();
        BuildMenu(); // a non-empty menu, or the first right-click shows nothing
        _icon = new NotifyIcon
        {
            Icon = SystemIcons.Application, // replaced by the app icon when packaging (Task 15)
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _icon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) _open();
        };
        _vm.PropertyChanged += OnViewModelChanged;
        UpdateTooltip();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ProfileHeader)) UpdateTooltip();
    }

    private void UpdateTooltip() => _icon.Text = ToolTipText(_vm.ActiveProfile.DisplayName);

    /// <summary>The tooltip for the active profile, cut to what <see cref="NotifyIcon.Text"/> accepts.</summary>
    internal static string ToolTipText(string profileDisplayName)
    {
        var text = string.Format(Strings.TrayToolTipFormat, profileDisplayName);
        return text.Length <= MaxTooltipLength ? text : text[..MaxTooltipLength];
    }

    private void BuildMenu()
    {
        _menu.Items.Clear();
        _menu.Items.Add(new ToolStripMenuItem(Strings.TrayOpen, null, (_, _) => _open()) { Font = _boldFont });
        _menu.Items.Add(new ToolStripSeparator());
        foreach (var profile in _vm.Profiles)
        {
            var item = new ToolStripMenuItem(profile.DisplayName, null, (_, _) => _vm.SwitchCommand.Execute(profile))
            {
                Checked = profile.IsActive,
                Enabled = _vm.SwitchCommand.CanExecute(profile),
            };
            _menu.Items.Add(item);
        }
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem(Strings.TrayExit, null, (_, _) => _exit()));
    }

    public void Dispose()
    {
        _vm.PropertyChanged -= OnViewModelChanged;
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _boldFont.Dispose();
    }
}
