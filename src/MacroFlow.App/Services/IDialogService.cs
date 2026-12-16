namespace MacroFlow.App.Services;

public interface IDialogService
{
    bool Confirm(string title, string message);

    void Info(string title, string message);

    void Error(string title, string message);

    string? Prompt(string title, string message, string defaultValue);

    string? OpenFile(string title, string filter);

    string? SaveFile(string title, string filter, string defaultFileName, string defaultExtension);
}
