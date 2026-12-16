using System.Windows;
using MacroFlow.App.Views;
using MessageBox = System.Windows.MessageBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using Application = System.Windows.Application;

namespace MacroFlow.App.Services;

/// <summary>所有用户交互对话框的唯一入口。</summary>
public sealed class DialogService : IDialogService
{
    public bool Confirm(string title, string message)
    {
        return MessageBox.Show(
            Owner,
            message,
            title,
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    public void Info(string title, string message)
    {
        MessageBox.Show(Owner, message, title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    public void Error(string title, string message)
    {
        MessageBox.Show(Owner, message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    public string? Prompt(string title, string message, string defaultValue)
    {
        var dialog = new PromptDialog(title, message, defaultValue) { Owner = Owner };
        return dialog.ShowDialog() == true ? dialog.Value : null;
    }

    public string? OpenFile(string title, string filter)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = filter,
            CheckFileExists = true,
            Multiselect = false
        };

        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    public string? SaveFile(string title, string filter, string defaultFileName, string defaultExtension)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = filter,
            FileName = defaultFileName,
            DefaultExt = defaultExtension,
            AddExtension = true,
            OverwritePrompt = true
        };

        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    private static Window? Owner
    {
        get
        {
            var app = Application.Current;
            if (app is null)
            {
                return null;
            }

            return app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                ?? app.MainWindow;
        }
    }
}
