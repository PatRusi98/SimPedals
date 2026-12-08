using SimPedals.App.ViewModels;

namespace SimPedals.App.Tests.Fakes;

/// <summary>Scripted answers; records what was asked.</summary>
internal sealed class FakeDialogService : IDialogService
{
    public UnsavedChoice UnsavedAnswer { get; set; } = UnsavedChoice.Cancel;
    public Queue<string?> TextAnswers { get; } = new();
    public bool DeleteAnswer { get; set; }
    public Queue<bool> RetryAnswers { get; } = new();

    public int ConfirmUnsavedCalls { get; private set; }
    public List<(string Title, string Initial)> Prompts { get; } = [];
    public List<string> DeleteQuestions { get; } = [];
    public List<string> SettingsUnavailablePaths { get; } = [];

    public UnsavedChoice ConfirmUnsaved()
    {
        ConfirmUnsavedCalls++;
        return UnsavedAnswer;
    }

    public string? PromptText(string title, string initial)
    {
        Prompts.Add((title, initial));
        return TextAnswers.Count > 0 ? TextAnswers.Dequeue() : null;
    }

    public bool ConfirmDelete(string name)
    {
        DeleteQuestions.Add(name);
        return DeleteAnswer;
    }

    public string? ReportPathAnswer { get; set; }
    public List<string> ReportFileNames { get; } = [];

    public string? PickReportPath(string suggestedFileName)
    {
        ReportFileNames.Add(suggestedFileName);
        return ReportPathAnswer;
    }

    public bool AskRetrySettingsUnavailable(string path)
    {
        SettingsUnavailablePaths.Add(path);
        return RetryAnswers.Count > 0 && RetryAnswers.Dequeue();
    }
}
