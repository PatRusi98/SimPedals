namespace SimPedals.App.ViewModels;

/// <summary>Answer to "you have unsaved changes".</summary>
public enum UnsavedChoice { Save, Discard, Cancel }

/// <summary>Modal questions the view models ask the user; implemented by the views, faked in tests.</summary>
public interface IDialogService
{
    /// <summary>Asks whether to save unsaved changes before continuing.</summary>
    UnsavedChoice ConfirmUnsaved();

    /// <summary>Asks for a line of text; null when cancelled.</summary>
    string? PromptText(string title, string initial);

    /// <summary>Asks whether the profile <paramref name="name"/> should be deleted.</summary>
    bool ConfirmDelete(string name);

    /// <summary>Asks where to save a device report (a Save dialog with <paramref name="suggestedFileName"/>); null when cancelled.</summary>
    string? PickReportPath(string suggestedFileName);

    /// <summary>A settings file at <paramref name="path"/> could not be read: true = Retry, false = Exit.</summary>
    bool AskRetrySettingsUnavailable(string path);
}
