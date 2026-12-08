using System.Windows;
using SimPedals.App.Resources;
using SimPedals.App.ViewModels;

namespace SimPedals.App.Views.Services;

/// <summary>Modal dialogs owned by the main window when it is visible (centered on screen and topmost otherwise, e.g. from the tray).</summary>
public sealed class DialogService(Func<Window?> owner) : IDialogService
{
    private readonly Func<Window?> _owner = owner ?? throw new ArgumentNullException(nameof(owner));

    public UnsavedChoice ConfirmUnsaved() =>
        Show(Strings.UnsavedTitle, Strings.UnsavedMessage, [Strings.ButtonSave, Strings.ButtonDiscard, Strings.ButtonCancel], 0, 2).Result switch
        {
            0 => UnsavedChoice.Save,
            1 => UnsavedChoice.Discard,
            _ => UnsavedChoice.Cancel,
        };

    public string? PromptText(string title, string initial)
    {
        var dialog = Show(title, null, [Strings.ButtonOk, Strings.ButtonCancel], 0, 1, initial);
        return dialog.Result == 0 ? dialog.Text : null;
    }

    public bool ConfirmDelete(string name) =>
        Show(Strings.DeleteProfileTitle, string.Format(Strings.DeleteProfileMessageFormat, name), [Strings.ButtonDelete, Strings.ButtonCancel], 1, 1).Result == 0;

    public bool AskRetrySettingsUnavailable(string path) =>
        Show(Strings.SettingsUnavailableTitle, string.Format(Strings.SettingsUnavailableMessageFormat, path), [Strings.ButtonRetry, Strings.ButtonExit], 0, 1).Result == 0;

    public string? PickReportPath(string suggestedFileName)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = suggestedFileName,
            DefaultExt = ".json",
            Filter = Strings.ExportReportFilter,
            AddExtension = true,
            OverwritePrompt = true,
        };
        var owner = _owner();
        var ok = owner is { IsVisible: true } ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return ok == true ? dialog.FileName : null;
    }

    private DialogWindow Show(string title, string? message, IReadOnlyList<string> buttons, int defaultButton, int cancelButton, string? initialText = null)
    {
        var dialog = new DialogWindow(title, message, buttons, defaultButton, cancelButton, initialText);
        if (_owner() is { IsVisible: true } owner)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.Topmost = true;
        }
        dialog.ShowDialog();
        return dialog;
    }
}
